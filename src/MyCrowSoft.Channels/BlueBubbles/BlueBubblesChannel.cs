using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Channels.BlueBubbles;

/// <summary>
/// BlueBubbles channel — maps to OpenClaw's BlueBubbles integration.
/// BlueBubbles is a self-hosted iMessage bridge that runs on a Mac and
/// exposes a REST + WebSocket API for sending/receiving iMessages.
///
/// Architecture:
///   MyCrowSoft.Gateway ? (REST + WebSocket) ? BlueBubbles Server (Mac) ? Messages.app
///
/// Setup:
///   1. Install BlueBubbles Server on a Mac (https://bluebubbles.app)
///   2. Configure server URL and password in mycrowsoft.json
///   3. Set up a webhook URL or use polling
///
/// Unlike the raw iMessage channel (which requires running on macOS and polling
/// the Messages SQLite DB), BlueBubbles works from any platform via its API.
/// </summary>
public sealed class BlueBubblesChannel : ICrowChannel
{
    private readonly BlueBubblesConfig _config;
    private readonly HttpClient _http;
    private readonly ILogger<BlueBubblesChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private CancellationTokenSource? _cts;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "bluebubbles";
    public string DisplayName => "BlueBubbles (iMessage)";
    public bool IsConnected => _isConnected;

    public BlueBubblesChannel(BlueBubblesConfig config, HttpClient http, ILogger<BlueBubblesChannel> logger)
    {
        _config = config;
        _http = http;
        _logger = logger;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _cts?.Cancel();
        _isConnected = false;
        _logger.LogInformation("[BlueBubbles] Disconnected");
        return Task.CompletedTask;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        _http.BaseAddress = new Uri(_config.ServerUrl.TrimEnd('/'));

        _logger.LogInformation("[BlueBubbles] Connecting to {Url}...", _config.ServerUrl);

        // Verify connectivity by hitting the server info endpoint
        try
        {
            var resp = await _http.GetAsync($"/api/v1/server?password={_config.Password}", ct);
            resp.EnsureSuccessStatusCode();
            var info = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);

            var version = info.TryGetProperty("data", out var data)
                && data.TryGetProperty("os_version", out var v) ? v.GetString() : "unknown";

            _logger.LogInformation("[BlueBubbles] Connected — macOS {Version}", version);
            _isConnected = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[BlueBubbles] Failed to connect to {Url}", _config.ServerUrl);
            return;
        }

        // Start polling for new messages (alternative to webhooks)
        if (_config.WebhookUrl is null)
        {
            _ = PollMessagesAsync(_cts.Token);
        }

        await Task.CompletedTask;
    }

    /// <summary>
    /// Handle a webhook callback from BlueBubbles Server.
    /// Register webhook URL at: BlueBubbles Settings ? API ? Webhooks.
    /// </summary>
    public void HandleWebhook(JsonElement payload)
    {
        var type = payload.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type != "new-message") return;

        if (!payload.TryGetProperty("data", out var data)) return;

        var message = ParseMessage(data);
        if (message is not null)
        {
            _inbound.Writer.TryWrite(message);
        }
    }

    private async Task PollMessagesAsync(CancellationToken ct)
    {
        var lastTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_config.PollIntervalMs, ct);

                var resp = await _http.GetAsync(
                    $"/api/v1/message?password={_config.Password}&after={lastTimestamp}&sort=asc&limit=50", ct);

                if (!resp.IsSuccessStatusCode) continue;

                var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
                if (!result.TryGetProperty("data", out var messages)) continue;

                foreach (var msgData in messages.EnumerateArray())
                {
                    var isFromMe = msgData.TryGetProperty("is_from_me", out var fromMe) && fromMe.GetBoolean();
                    if (isFromMe) continue; // Skip our own messages

                    var message = ParseMessage(msgData);
                    if (message is not null)
                    {
                        _inbound.Writer.TryWrite(message);
                        _received++;
                    }

                    // Update timestamp
                    if (msgData.TryGetProperty("date_created", out var dc))
                    {
                        var ts = dc.GetInt64();
                        if (ts > lastTimestamp) lastTimestamp = ts;
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[BlueBubbles] Poll error");
                await Task.Delay(10_000, ct);
            }
        }
    }

    private CrowMessage? ParseMessage(JsonElement msgData)
    {
        var text = msgData.TryGetProperty("text", out var t) ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(text)) return null;

        var guid = msgData.TryGetProperty("guid", out var g) ? g.GetString() ?? "" : Guid.NewGuid().ToString("N");

        // Get the chat GUID (conversation identifier)
        var chatGuid = "";
        if (msgData.TryGetProperty("chats", out var chats))
        {
            foreach (var chat in chats.EnumerateArray())
            {
                chatGuid = chat.TryGetProperty("guid", out var cg) ? cg.GetString() ?? "" : "";
                break;
            }
        }

        // Get sender handle
        var handle = "";
        if (msgData.TryGetProperty("handle", out var h))
        {
            handle = h.TryGetProperty("address", out var addr) ? addr.GetString() ?? "" : "";
        }

        var attachments = new List<CrowAttachment>();
        if (msgData.TryGetProperty("attachments", out var atts))
        {
            foreach (var att in atts.EnumerateArray())
            {
                var transferName = att.TryGetProperty("transfer_name", out var tn) ? tn.GetString() : null;
                var mimeType = att.TryGetProperty("mime_type", out var mt) ? mt.GetString() : null;
                var attGuid = att.TryGetProperty("guid", out var ag) ? ag.GetString() : null;

                if (transferName is not null)
                {
                    attachments.Add(new CrowAttachment
                    {
                        FileName = transferName,
                        MimeType = mimeType,
                        Url = attGuid is not null
                            ? $"{_config.ServerUrl}/api/v1/attachment/{attGuid}/download?password={_config.Password}"
                            : "",
                    });
                }
            }
        }

        return new CrowMessage
        {
            Id = guid,
            ConversationId = chatGuid,
            SenderId = handle,
            Channel = ChannelId,
            Content = text,
            Type = CrowMessageType.Text,
            Attachments = attachments,
        };
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        _logger.LogDebug("[BlueBubbles] Sending to {ChatGuid}", conversationId);

        var payload = new
        {
            chatGuid = conversationId,
            message = response.Content,
            method = "apple-script", // or "private-api" if enabled
        };

        var resp = await _http.PostAsJsonAsync(
            $"/api/v1/message/text?password={_config.Password}", payload, ct);

        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("[BlueBubbles] Send failed: {Status}", resp.StatusCode);
        }

        // Send attachments
        if (response.Attachments is { Count: > 0 })
        {
            foreach (var att in response.Attachments)
            {
                _logger.LogDebug("[BlueBubbles] Sending attachment: {Name}", att.FileName);
                // Real impl: POST /api/v1/message/attachment with multipart form data
            }
        }

        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        // BlueBubbles doesn't support typing indicators via API
        return Task.CompletedTask;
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
        _inbound.Writer.Complete();
        return default;
    }
}

/// <summary>
/// Configuration for the BlueBubbles channel.
/// </summary>
public record BlueBubblesConfig : ChannelConfig
{
    /// <summary>BlueBubbles Server URL (e.g., "http://192.168.1.100:1234").</summary>
    public required string ServerUrl { get; init; }

    /// <summary>Server password (set in BlueBubbles Server settings).</summary>
    public required string Password { get; init; }

    /// <summary>Optional webhook URL for push notifications instead of polling.</summary>
    public string? WebhookUrl { get; init; }

    /// <summary>Poll interval in milliseconds (default: 3000). Only used when WebhookUrl is null.</summary>
    public int PollIntervalMs { get; init; } = 3000;
}
