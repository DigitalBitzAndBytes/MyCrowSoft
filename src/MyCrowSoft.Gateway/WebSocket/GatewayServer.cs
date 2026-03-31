using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Sessions;

namespace MyCrowSoft.Gateway.WebSocket;

/// <summary>
/// Gateway WebSocket server — maps to OpenClaw's single WS control plane.
/// Handles sessions, channels, tools, events, presence, and typing indicators.
/// Binds to ws://127.0.0.1:18789 by default.
/// </summary>
public sealed class GatewayServer : IAsyncDisposable
{
    private readonly MyCrowSoftConfig _config;
    private readonly ISessionManager _sessions;
    private readonly IEnumerable<ICrowChannel> _channels;
    private readonly ILogger<GatewayServer> _logger;
    private readonly ConcurrentDictionary<string, GatewayClient> _clients = new();
    private readonly CancellationTokenSource _cts = new();

    public GatewayServer(
        MyCrowSoftConfig config,
        ISessionManager sessions,
        IEnumerable<ICrowChannel> channels,
        ILogger<GatewayServer> logger)
    {
        _config = config;
        _sessions = sessions;
        _channels = channels;
        _logger = logger;
    }

    /// <summary>Handle a new WebSocket connection.</summary>
    public async Task HandleConnectionAsync(System.Net.WebSockets.WebSocket ws, string clientId, CancellationToken ct)
    {
        var client = new GatewayClient(clientId, ws);
        _clients.TryAdd(clientId, client);
        _logger.LogInformation("Gateway client connected: {ClientId}", clientId);

        try
        {
            var buffer = new byte[8192];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
                await HandleMessageAsync(client, json, ct);
            }
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            _logger.LogInformation("Gateway client disconnected: {ClientId}", clientId);
        }
    }

    private async Task HandleMessageAsync(GatewayClient client, string json, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var method = doc.RootElement.GetProperty("method").GetString();

            switch (method)
            {
                case "sessions.list":
                    await SendAsync(client, new { method = "sessions.list.result", sessions = _sessions.ListSessions().Select(s => new { s.SessionId, s.Type, s.IsMain }) });
                    break;

                case "sessions.patch":
                    // Update session settings (thinkingLevel, verboseLevel, model, etc.)
                    break;

                case "channels.status":
                    var statuses = _channels.Select(c => c.GetStatus());
                    await SendAsync(client, new { method = "channels.status.result", channels = statuses });
                    break;

                case "presence.update":
                    // Broadcast presence to all clients
                    await BroadcastAsync(new { method = "presence.changed", clientId = client.ClientId });
                    break;

                case "typing.start":
                case "typing.stop":
                    await BroadcastAsync(new { method, clientId = client.ClientId });
                    break;

                case "node.list":
                    // List connected device nodes (macOS, iOS, Android)
                    break;

                case "node.invoke":
                    // Execute a local action on a device node
                    break;

                default:
                    _logger.LogWarning("Unknown gateway method: {Method}", method);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling gateway message");
        }
    }

    private async Task SendAsync(GatewayClient client, object message)
    {
        var json = JsonSerializer.Serialize(message);
        var bytes = Encoding.UTF8.GetBytes(json);
        await client.WebSocket.SendAsync(bytes, WebSocketMessageType.Text, true, _cts.Token);
    }

    private async Task BroadcastAsync(object message)
    {
        foreach (var client in _clients.Values)
        {
            await SendAsync(client, message);
        }
    }

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _cts.Dispose();
        return default;
    }
}

internal sealed record GatewayClient(string ClientId, System.Net.WebSockets.WebSocket WebSocket);
