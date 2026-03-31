using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace MyCrowSoft.Channels.Telegram;

/// <summary>
/// Telegram channel — uses Telegram.Bot SDK for polling/webhook,
/// message sending with HTML formatting, typing indicators, and media.
/// </summary>
public sealed class TelegramChannel : ICrowChannel
{
    private readonly TelegramConfig _config;
    private readonly ILogger<TelegramChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private TelegramBotClient? _client;
    private CancellationTokenSource? _cts;
    private bool _isConnected;
    private int _sent;
    private int _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "telegram";
    public string DisplayName => "Telegram";
    public bool IsConnected => _isConnected;

    public TelegramChannel(TelegramConfig config, ILogger<TelegramChannel> logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _logger.LogInformation("[Telegram] Connecting with bot token...");

        _client = new TelegramBotClient(_config.BotToken);

        if (_config.WebhookUrl is not null)
        {
            await _client.SetWebhook(_config.WebhookUrl, cancellationToken: ct);
            _logger.LogInformation("[Telegram] Webhook set to {Url}", _config.WebhookUrl);
        }
        else
        {
            var receiverOptions = new ReceiverOptions
            {
                AllowedUpdates = [UpdateType.Message],
            };
            _client.StartReceiving(
                updateHandler: HandleUpdateAsync,
                errorHandler: HandleErrorAsync,
                receiverOptions: receiverOptions,
                cancellationToken: _cts.Token);
            _logger.LogInformation("[Telegram] Polling started");
        }

        _isConnected = true;
        _logger.LogInformation("[Telegram] Connected");
    }

    private Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
    {
        if (update.Message is { Text: not null } msg)
        {
            var crowMessage = new CrowMessage
            {
                Id = msg.MessageId.ToString(),
                ConversationId = msg.Chat.Id.ToString(),
                SenderId = msg.From?.Id.ToString() ?? "unknown",
                Channel = ChannelId,
                Content = msg.Text,
                Type = CrowMessageType.Text,
                Timestamp = msg.Date,
            };
            _inbound.Writer.TryWrite(crowMessage);
        }
        else if (update.Message is { Document: not null } docMsg)
        {
            var crowMessage = new CrowMessage
            {
                Id = docMsg.MessageId.ToString(),
                ConversationId = docMsg.Chat.Id.ToString(),
                SenderId = docMsg.From?.Id.ToString() ?? "unknown",
                Channel = ChannelId,
                Content = docMsg.Caption ?? "[document]",
                Type = CrowMessageType.Text,
                Timestamp = docMsg.Date,
                Attachments = [new CrowAttachment
                {
                    FileName = docMsg.Document.FileName ?? "file",
                    Url = $"tg://file/{docMsg.Document.FileId}",
                    MimeType = docMsg.Document.MimeType,
                }],
            };
            _inbound.Writer.TryWrite(crowMessage);
        }

        return Task.CompletedTask;
    }

    private Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, CancellationToken ct)
    {
        _logger.LogError(exception, "[Telegram] Polling error");
        return Task.CompletedTask;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_client is not null && _config.WebhookUrl is not null)
        {
            try { await _client.DeleteWebhook(cancellationToken: ct); }
            catch { /* best effort */ }
        }

        _cts?.Cancel();
        _isConnected = false;
        _logger.LogInformation("[Telegram] Disconnected");
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        if (_client is null) return;

        var chatId = new ChatId(long.Parse(conversationId));
        _logger.LogDebug("[Telegram] Sending to {Id}", conversationId);

        var chunks = ChunkMessage(response.Content, 4096);
        foreach (var chunk in chunks)
        {
            await _client.SendMessage(chatId, chunk, parseMode: ParseMode.Html, cancellationToken: ct);
            _logger.LogDebug("[Telegram] Sent chunk ({Len} chars)", chunk.Length);
        }

        if (response.Attachments is { Count: > 0 })
        {
            foreach (var att in response.Attachments)
            {
                if (att.Url is not null)
                {
                    await _client.SendDocument(chatId,
                        InputFile.FromUri(att.Url),
                        caption: att.FileName,
                        cancellationToken: ct);
                    _logger.LogDebug("[Telegram] Sent attachment: {Name}", att.FileName);
                }
            }
        }

        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async IAsyncEnumerable<CrowMessage> ListenAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var msg in _inbound.Reader.ReadAllAsync(ct))
        {
            _received++;
            _lastMessage = DateTimeOffset.UtcNow;
            yield return msg;
        }
    }

    public async Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        if (_client is null) return;
        _logger.LogDebug("[Telegram] Sending typing indicator to {Id}", conversationId);
        await _client.SendChatAction(new ChatId(long.Parse(conversationId)), ChatAction.Typing, cancellationToken: ct);
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId,
        IsConnected = _isConnected,
        MessagesSent = _sent,
        MessagesReceived = _received,
        LastMessageAt = _lastMessage,
    };

    /// <summary>Enqueue a message from an external webhook handler.</summary>
    internal void EnqueueMessage(CrowMessage message) =>
        _inbound.Writer.TryWrite(message);

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _inbound.Writer.Complete();
        return default;
    }

    private static List<string> ChunkMessage(string text, int maxLen)
    {
        if (text.Length <= maxLen) return [text];
        var chunks = new List<string>();
        for (var i = 0; i < text.Length; i += maxLen)
            chunks.Add(text.Substring(i, Math.Min(maxLen, text.Length - i)));
        return chunks;
    }
}
