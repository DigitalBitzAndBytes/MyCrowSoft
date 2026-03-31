using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Channels.Slack;

/// <summary>
/// Slack channel — uses Slack Bot Token + App Token for Socket Mode.
/// Socket Mode connects via WebSocket (no public URL needed).
/// Sends messages via HTTP chat.postMessage with the Bot Token.
/// Supports threads, reactions, file uploads, and slash commands.
/// </summary>
public sealed class SlackChannel : ICrowChannel
{
    private readonly SlackConfig _config;
    private readonly ILogger<SlackChannel> _logger;
    private readonly HttpClient _http;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private CancellationTokenSource? _cts;
    private System.Net.WebSockets.ClientWebSocket? _ws;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "slack";
    public string DisplayName => "Slack";
    public bool IsConnected => _isConnected;

    public SlackChannel(SlackConfig config, ILogger<SlackChannel> logger)
    {
        _config = config;
        _logger = logger;
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.BotToken);
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _logger.LogInformation("[Slack] Connecting via Socket Mode...");

        // Step 1: Open a Socket Mode connection
        using var appHttp = new HttpClient();
        appHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.AppToken);

        var openResp = await appHttp.PostAsync("https://slack.com/api/apps.connections.open", null, ct);
        openResp.EnsureSuccessStatusCode();
        var openJson = await openResp.Content.ReadFromJsonAsync<JsonElement>(ct);

        if (!openJson.GetProperty("ok").GetBoolean())
        {
            var error = openJson.TryGetProperty("error", out var e) ? e.GetString() : "unknown";
            throw new InvalidOperationException($"Slack apps.connections.open failed: {error}");
        }

        var wssUrl = openJson.GetProperty("url").GetString()!;
        _ws = new System.Net.WebSockets.ClientWebSocket();
        await _ws.ConnectAsync(new Uri(wssUrl), ct);

        _isConnected = true;
        _logger.LogInformation("[Slack] Connected via Socket Mode");

        // Start the WebSocket receive loop in the background
        _ = RunSocketModeLoopAsync(_cts.Token);
    }

    private async Task RunSocketModeLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        try
        {
            while (_ws is not null && _ws.State == System.Net.WebSockets.WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await _ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) break;
                if (result.MessageType != System.Net.WebSockets.WebSocketMessageType.Text) continue;

                var json = System.Text.Encoding.UTF8.GetString(buffer, 0, result.Count);
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    // Socket Mode wraps events in an envelope with an envelope_id
                    if (root.TryGetProperty("envelope_id", out var envId))
                    {
                        // Acknowledge the envelope immediately
                        var ack = JsonSerializer.Serialize(new { envelope_id = envId.GetString() });
                        await _ws.SendAsync(
                            System.Text.Encoding.UTF8.GetBytes(ack),
                            System.Net.WebSockets.WebSocketMessageType.Text,
                            true, ct);
                    }

                    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

                    if (type == "events_api")
                    {
                        HandleEventPayload(root);
                    }
                    else if (type == "slash_commands")
                    {
                        if (root.TryGetProperty("payload", out var payload))
                            HandleSlashCommand(payload);
                    }
                    else if (type == "interactive")
                    {
                        if (root.TryGetProperty("payload", out var payload))
                            HandleInteraction(payload);
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "[Slack] Failed to parse Socket Mode message");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Slack] Socket Mode loop error");
        }
        finally
        {
            _isConnected = false;
            _logger.LogInformation("[Slack] Socket Mode disconnected");
        }
    }

    private void HandleEventPayload(JsonElement root)
    {
        if (!root.TryGetProperty("payload", out var payload)) return;
        if (!payload.TryGetProperty("event", out var evt)) return;

        var eventType = evt.TryGetProperty("type", out var et) ? et.GetString() : null;
        if (eventType != "message") return;

        // Skip bot messages to avoid loops
        if (evt.TryGetProperty("bot_id", out _)) return;
        if (evt.TryGetProperty("subtype", out _)) return;

        var text = evt.TryGetProperty("text", out var txt) ? txt.GetString() ?? "" : "";
        var userId = evt.TryGetProperty("user", out var u) ? u.GetString() ?? "unknown" : "unknown";
        var channelId = evt.TryGetProperty("channel", out var ch) ? ch.GetString() ?? "" : "";
        var ts = evt.TryGetProperty("ts", out var tsv) ? tsv.GetString() : null;

        var message = new CrowMessage
        {
            Id = ts ?? Guid.NewGuid().ToString("N"),
            ConversationId = channelId,
            SenderId = userId,
            Channel = ChannelId,
            Content = text,
            Type = CrowMessageType.Text,
        };

        _inbound.Writer.TryWrite(message);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _cts?.Cancel();
        _isConnected = false;
        return Task.CompletedTask;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        _logger.LogDebug("[Slack] Sending to {Channel}", conversationId);

        var payload = new
        {
            channel = conversationId,
            text = response.Content,
            mrkdwn = true,
        };

        var resp = await _http.PostAsJsonAsync("https://slack.com/api/chat.postMessage", payload, ct);
        resp.EnsureSuccessStatusCode();

        var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!result.GetProperty("ok").GetBoolean())
        {
            var error = result.TryGetProperty("error", out var e) ? e.GetString() : "unknown";
            _logger.LogWarning("[Slack] chat.postMessage failed: {Error}", error);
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

    /// <summary>
    /// Handle an incoming Slack slash command payload.
    /// Called from a webhook endpoint (POST /slack/commands) or Socket Mode event.
    /// </summary>
    public void HandleSlashCommand(JsonElement payload)
    {
        var command = payload.TryGetProperty("command", out var c) ? c.GetString() ?? "" : "";
        var text = payload.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        var userId = payload.TryGetProperty("user_id", out var u) ? u.GetString() ?? "unknown" : "unknown";
        var channelId = payload.TryGetProperty("channel_id", out var ch) ? ch.GetString() ?? "" : "";
        var triggerId = payload.TryGetProperty("trigger_id", out var tr) ? tr.GetString() : null;

        _logger.LogInformation("[Slack] Slash command: {Command} from {User} in {Channel}", command, userId, channelId);

        var content = command.TrimStart('/') switch
        {
            "ask" => text,
            "status" => "/status",
            "clear" => "/clear",
            "talk" => "/talk",
            _ => $"{command} {text}".Trim(),
        };

        var message = new CrowMessage
        {
            Id = triggerId ?? Guid.NewGuid().ToString("N"),
            ConversationId = channelId,
            SenderId = userId,
            Channel = ChannelId,
            Content = content,
            Type = CrowMessageType.Text,
        };

        _inbound.Writer.TryWrite(message);
    }

    /// <summary>
    /// Handle an interactive payload (button click, modal submit, etc.).
    /// </summary>
    public void HandleInteraction(JsonElement payload)
    {
        var type = payload.TryGetProperty("type", out var t) ? t.GetString() : null;
        _logger.LogDebug("[Slack] Interactive payload: {Type}", type);

        var userId = "unknown";
        var channelId = "";

        if (payload.TryGetProperty("user", out var user) && user.TryGetProperty("id", out var uid))
            userId = uid.GetString() ?? "unknown";
        if (payload.TryGetProperty("channel", out var channel) && channel.TryGetProperty("id", out var cid))
            channelId = cid.GetString() ?? "";

        var message = new CrowMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ConversationId = channelId,
            SenderId = userId,
            Channel = ChannelId,
            Content = $"[interaction:{type}] {payload.GetRawText()}",
            Type = CrowMessageType.Text,
        };

        _inbound.Writer.TryWrite(message);
    }

    public Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        _logger.LogDebug("[Slack] Sending typing indicator to {Id}", conversationId);
        // Slack doesn't have a native typing indicator API for bots.
        return Task.CompletedTask;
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
        _cts?.Cancel();
        _cts?.Dispose();
        _ws?.Dispose();
        _http.Dispose();
        _inbound.Writer.Complete();
        return default;
    }
}
