using System.Runtime.CompilerServices;
using System.Threading.Channels;
using global::Discord;
using global::Discord.Net;
using global::Discord.WebSocket;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;

using DiscordConfig = MyCrowSoft.Core.Config.DiscordConfig;

namespace MyCrowSoft.Channels.Discord;

/// <summary>
/// Discord channel — uses Discord.Net DiscordSocketClient.
/// Supports slash commands, text messages, DM pairing, guild routing,
/// thread management, and media uploads.
/// </summary>
public sealed class DiscordChannel : ICrowChannel
{
    private readonly DiscordConfig _config;
    private readonly ILogger<DiscordChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private DiscordSocketClient? _client;
    private CancellationTokenSource? _cts;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "discord";
    public string DisplayName => "Discord";
    public bool IsConnected => _isConnected;

    /// <summary>Registered slash command definitions.</summary>
    public IReadOnlyList<DiscordSlashCommand> SlashCommands { get; } =
    [
        new() { Name = "ask",    Description = "Ask the agent a question",       HasPromptOption = true },
        new() { Name = "status", Description = "Show agent and channel status",  HasPromptOption = false },
        new() { Name = "clear",  Description = "Clear conversation history",     HasPromptOption = false },
        new() { Name = "talk",   Description = "Toggle talk mode (voice)",       HasPromptOption = false },
    ];

    public DiscordChannel(DiscordConfig config, ILogger<DiscordChannel> logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _logger.LogInformation("[Discord] Connecting...");

        _client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = GatewayIntents.Guilds
                           | GatewayIntents.GuildMessages
                           | GatewayIntents.DirectMessages
                           | GatewayIntents.MessageContent,
        });

        _client.MessageReceived += OnMessageReceived;
        _client.SlashCommandExecuted += OnSlashCommandExecuted;
        _client.Ready += OnClientReady;
        _client.Log += msg =>
        {
            _logger.LogDebug("[Discord.Net] {Message}", msg.Message);
            return Task.CompletedTask;
        };

        await _client.LoginAsync(TokenType.Bot, _config.Token);
        await _client.StartAsync();

        _isConnected = true;
        _logger.LogInformation("[Discord] Connected");
    }

    private async Task OnClientReady()
    {
        if (_config.NativeCommands)
        {
            await RegisterSlashCommandsAsync();
        }
    }

    /// <summary>Register slash commands with the Discord API.</summary>
    private async Task RegisterSlashCommandsAsync()
    {
        if (_client is null) return;
        _logger.LogInformation("[Discord] Registering {Count} slash commands...", SlashCommands.Count);

        foreach (var cmd in SlashCommands)
        {
            var builder = new SlashCommandBuilder()
                .WithName(cmd.Name)
                .WithDescription(cmd.Description);

            if (cmd.HasPromptOption)
                builder.AddOption("prompt", ApplicationCommandOptionType.String, "Your message", isRequired: true);

            try
            {
                await _client.CreateGlobalApplicationCommandAsync(builder.Build());
            }
            catch (HttpException ex)
            {
                _logger.LogWarning(ex, "[Discord] Failed to register slash command '{Name}'", cmd.Name);
            }
        }

        _logger.LogInformation("[Discord] Slash commands registered");
    }

    private Task OnSlashCommandExecuted(SocketSlashCommand command)
    {
        var prompt = command.Data.Options.FirstOrDefault()?.Value?.ToString();

        var content = command.Data.Name switch
        {
            "ask" => prompt ?? "",
            "status" => "/status",
            "clear" => "/clear",
            "talk" => "/talk",
            _ => $"/{command.Data.Name} {prompt}".Trim(),
        };

        var message = new CrowMessage
        {
            Id = command.Id.ToString(),
            ConversationId = command.Channel.Id.ToString(),
            SenderId = command.User.Id.ToString(),
            Channel = ChannelId,
            Content = content,
            Type = CrowMessageType.Text,
        };

        _inbound.Writer.TryWrite(message);

        // Acknowledge the interaction so Discord doesn't show "interaction failed"
        _ = command.DeferAsync();

        return Task.CompletedTask;
    }

    /// <summary>Handle an incoming slash command interaction (manual route).</summary>
    internal void OnSlashCommand(string commandName, string? prompt, string userId, string channelId)
    {
        var content = commandName switch
        {
            "ask" => prompt ?? "",
            "status" => "/status",
            "clear" => "/clear",
            "talk" => "/talk",
            _ => $"/{commandName} {prompt}".Trim(),
        };

        var message = new CrowMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ConversationId = channelId,
            SenderId = userId,
            Channel = ChannelId,
            Content = content,
            Type = CrowMessageType.Text,
        };

        _inbound.Writer.TryWrite(message);
    }

    private Task OnMessageReceived(SocketMessage rawMessage)
    {
        if (rawMessage is not SocketUserMessage msg) return Task.CompletedTask;
        if (msg.Author.IsBot) return Task.CompletedTask;

        // Only process DMs or @mentions if TextCommands is enabled
        if (!_config.TextCommands) return Task.CompletedTask;

        var isDm = msg.Channel is IDMChannel;
        var isMention = _client is not null && msg.MentionedUsers.Any(u => u.Id == _client.CurrentUser.Id);

        if (!isDm && !isMention) return Task.CompletedTask;

        var content = msg.Content;
        // Strip the bot mention from the message
        if (isMention && _client is not null)
            content = content.Replace($"<@{_client.CurrentUser.Id}>", "").Trim();

        var crowMessage = new CrowMessage
        {
            Id = msg.Id.ToString(),
            ConversationId = msg.Channel.Id.ToString(),
            SenderId = msg.Author.Id.ToString(),
            Channel = ChannelId,
            Content = content,
            Type = CrowMessageType.Text,
            Timestamp = msg.CreatedAt,
        };

        _inbound.Writer.TryWrite(crowMessage);
        return Task.CompletedTask;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_client is not null)
        {
            await _client.StopAsync();
            await _client.DisposeAsync();
            _client = null;
        }
        _cts?.Cancel();
        _isConnected = false;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        if (_client is null) return;

        var channel = await _client.GetChannelAsync(ulong.Parse(conversationId));
        if (channel is not IMessageChannel msgChannel) return;

        var chunks = ChunkMessage(response.Content, 2000);
        foreach (var chunk in chunks)
        {
            _logger.LogDebug("[Discord] Sending to {Id} ({Len} chars)", conversationId, chunk.Length);
            await msgChannel.SendMessageAsync(chunk);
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
        _logger.LogDebug("[Discord] Sending typing indicator to {Id}", conversationId);
        var channel = await _client.GetChannelAsync(ulong.Parse(conversationId));
        if (channel is IMessageChannel msgChannel)
            await msgChannel.TriggerTypingAsync();
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId,
        IsConnected = _isConnected,
        MessagesSent = _sent,
        MessagesReceived = _received,
        LastMessageAt = _lastMessage,
    };

    internal void EnqueueMessage(CrowMessage message) =>
        _inbound.Writer.TryWrite(message);

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _inbound.Writer.Complete();
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }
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

/// <summary>
/// Defines a Discord slash command registered by the bot.
/// </summary>
public record DiscordSlashCommand
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool HasPromptOption { get; init; }
}
