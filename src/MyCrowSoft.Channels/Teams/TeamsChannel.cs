using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Channels.Teams;

/// <summary>
/// Microsoft Teams channel — uses the Bot Framework SDK.
/// Receives activities via the ASP.NET Core middleware endpoint (POST /api/messages)
/// and sends proactive messages back via the Bot Framework adapter.
/// </summary>
public sealed class TeamsChannel : ICrowChannel
{
    private readonly TeamsConfig _config;
    private readonly ILogger<TeamsChannel> _logger;
    private readonly IBotFrameworkHttpAdapter _adapter;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();

    private readonly Dictionary<string, ConversationReference> _conversationRefs = [];
    private readonly Lock _refsLock = new();

    private bool _isConnected;
    private int _sent;
    private int _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "teams";
    public string DisplayName => "Microsoft Teams";
    public bool IsConnected => _isConnected;

    public TeamsChannel(TeamsConfig config, ILogger<TeamsChannel> logger, IBotFrameworkHttpAdapter adapter)
    {
        _config = config;
        _logger = logger;
        _adapter = adapter;
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("[Teams] Bot Framework adapter ready. App ID: {AppId}", _config.AppId);
        _isConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _isConnected = false;
        _logger.LogInformation("[Teams] Disconnected");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by <see cref="TeamsActivityHandler"/> when an inbound message Activity arrives.
    /// </summary>
    internal void OnActivity(ITurnContext<IMessageActivity> turnContext)
    {
        var activity = turnContext.Activity;

        var convRef = activity.GetConversationReference();
        lock (_refsLock)
        {
            _conversationRefs[activity.Conversation.Id] = convRef;
        }

        var message = new CrowMessage
        {
            Id = activity.Id ?? Guid.NewGuid().ToString("N"),
            Content = activity.Text ?? "",
            SenderId = activity.From?.Id ?? "unknown",
            Channel = ChannelId,
            ConversationId = activity.Conversation.Id,
            Type = CrowMessageType.Text,
            Timestamp = activity.Timestamp ?? DateTimeOffset.UtcNow,
            Attachments = MapAttachments(activity.Attachments),
        };

        _inbound.Writer.TryWrite(message);
        _received++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        ConversationReference? convRef;
        lock (_refsLock)
        {
            _conversationRefs.TryGetValue(conversationId, out convRef);
        }

        if (convRef is null)
        {
            _logger.LogWarning("[Teams] No conversation reference for {ConvId}. Cannot send proactive message", conversationId);
            return;
        }

        _logger.LogDebug("[Teams] Sending to {ConvId}", conversationId);

        var chunks = ChunkMessage(response.Content, 25_000);

        await ((CloudAdapter)_adapter).ContinueConversationAsync(
            _config.AppId, convRef, async (turnCtx, token) =>
            {
                foreach (var chunk in chunks)
                {
                    await turnCtx.SendActivityAsync(MessageFactory.Text(chunk), token);
                }

                if (response.Attachments is { Count: > 0 })
                {
                    foreach (var att in response.Attachments)
                    {
                        var card = new HeroCard { Title = att.FileName, Images = [new(att.Url)] };
                        var cardActivity = MessageFactory.Attachment(card.ToAttachment());
                        await turnCtx.SendActivityAsync(cardActivity, token);
                    }
                }
            }, ct);

        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async IAsyncEnumerable<CrowMessage> ListenAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var msg in _inbound.Reader.ReadAllAsync(ct))
        {
            yield return msg;
        }
    }

    public async Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        ConversationReference? convRef;
        lock (_refsLock)
        {
            _conversationRefs.TryGetValue(conversationId, out convRef);
        }

        if (convRef is null) return;

        _logger.LogDebug("[Teams] Sending typing indicator to {ConvId}", conversationId);

        await ((CloudAdapter)_adapter).ContinueConversationAsync(
            _config.AppId, convRef, async (turnCtx, token) =>
            {
                var typingActivity = Activity.CreateTypingActivity();
                await turnCtx.SendActivityAsync(typingActivity, token);
            }, ct);
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId,
        IsConnected = _isConnected,
        MessagesSent = _sent,
        MessagesReceived = _received,
        LastMessageAt = _lastMessage,
    };

    public ValueTask DisposeAsync()
    {
        _inbound.Writer.Complete();
        return default;
    }

    /// <summary>
    /// Gets a stored conversation reference for proactive messaging.
    /// </summary>
    internal ConversationReference? GetConversationReference(string conversationId)
    {
        lock (_refsLock)
        {
            return _conversationRefs.GetValueOrDefault(conversationId);
        }
    }

    private static List<CrowAttachment> MapAttachments(IList<Microsoft.Bot.Schema.Attachment>? attachments)
    {
        if (attachments is not { Count: > 0 })
            return [];

        return attachments
            .Where(a => a.ContentUrl is not null)
            .Select(a => new CrowAttachment
            {
                FileName = a.Name ?? "attachment",
                Url = a.ContentUrl,
                MimeType = a.ContentType,
            })
            .ToList();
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
