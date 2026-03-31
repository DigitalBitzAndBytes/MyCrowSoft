using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;

namespace MyCrowSoft.Channels.WebChat;

/// <summary>
/// WebChat channel — maps to OpenClaw's WebChat served directly from the Gateway.
/// Uses the Gateway WebSocket; no separate port needed.
/// </summary>
public sealed class WebChatChannel : ICrowChannel
{
    private readonly ILogger<WebChatChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "webchat";
    public string DisplayName => "WebChat";
    public bool IsConnected => _isConnected;

    public WebChatChannel(ILogger<WebChatChannel> logger)
    {
        _logger = logger;
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _isConnected = true;
        _logger.LogInformation("[WebChat] Ready — served from Gateway WS");
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _isConnected = false;
        return Task.CompletedTask;
    }

    public Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
        // Responses are pushed via the Gateway WebSocket to the web UI
        return Task.CompletedTask;
    }

    public Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        // WebChat typing indicators are sent via the Gateway WebSocket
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

    internal void EnqueueMessage(CrowMessage message) =>
        _inbound.Writer.TryWrite(message);

    public ValueTask DisposeAsync()
    {
        _inbound.Writer.Complete();
        return default;
    }
}
