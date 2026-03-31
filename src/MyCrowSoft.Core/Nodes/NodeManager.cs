using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Nodes;

/// <summary>
/// Node manager — maps to OpenClaw's node system.
/// Nodes are devices (macOS, iOS, Android, Linux) that connect to the Gateway
/// and expose capabilities (clipboard, notifications, screenshots, apps, files).
/// The agent can invoke node actions to control devices remotely.
/// 
/// Protocol: nodes connect via WebSocket and register their capabilities.
/// The agent calls node.invoke to execute actions on a specific node.
/// </summary>
public sealed class NodeManager : INodeManager, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, CrowNode> _nodes = new();
    private readonly ILogger<NodeManager> _logger;

    public NodeManager(ILogger<NodeManager> logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<CrowNode> ListNodes() => [.. _nodes.Values];

    public CrowNode? GetNode(string nodeId) =>
        _nodes.GetValueOrDefault(nodeId);

    public CrowNode? GetNodeByType(NodePlatform type) =>
        _nodes.Values.FirstOrDefault(n => n.Type == type && n.IsConnected);

    public async Task<NodeInvokeResult> InvokeAsync(
        string nodeId, string action, JsonElement? parameters = null, CancellationToken ct = default)
    {
        if (!_nodes.TryGetValue(nodeId, out var node))
            return new NodeInvokeResult { Success = false, Error = $"Node '{nodeId}' not found" };

        if (!node.IsConnected || node.WebSocket is null)
            return new NodeInvokeResult { Success = false, Error = $"Node '{nodeId}' is disconnected" };

        if (!node.Capabilities.Contains(action))
            return new NodeInvokeResult { Success = false, Error = $"Node '{nodeId}' does not support action '{action}'" };

        _logger.LogDebug("[Node] Invoking {Action} on {NodeId}", action, nodeId);

        var requestId = Guid.NewGuid().ToString("N")[..8];
        var message = JsonSerializer.Serialize(new
        {
            type = "node.invoke",
            id = requestId,
            action,
            parameters,
        });

        var bytes = Encoding.UTF8.GetBytes(message);
        await node.WebSocket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);

        // Wait for response (with timeout)
        var tcs = new TaskCompletionSource<NodeInvokeResult>();
        node.PendingInvokes[requestId] = tcs;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        try
        {
            linked.Token.Register(() => tcs.TrySetCanceled());
            return await tcs.Task;
        }
        catch (OperationCanceledException)
        {
            node.PendingInvokes.TryRemove(requestId, out _);
            return new NodeInvokeResult { Success = false, Error = "Invoke timed out (30s)" };
        }
    }

    /// <summary>Called by the Gateway when a node connects via WebSocket.</summary>
    public async Task HandleNodeConnectionAsync(
        WebSocket ws, string nodeId, NodePlatform type, string[] capabilities, CancellationToken ct)
    {
        var node = new CrowNode
        {
            NodeId = nodeId,
            Type = type,
            Capabilities = capabilities,
            IsConnected = true,
            ConnectedAt = DateTimeOffset.UtcNow,
            WebSocket = ws,
        };

        _nodes[nodeId] = node;
        _logger.LogInformation("[Node] {Type} node '{Id}' connected with capabilities: {Caps}",
            type, nodeId, string.Join(", ", capabilities));

        try
        {
            var buffer = new byte[4096];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                HandleNodeMessage(node, text);
            }
        }
        catch (WebSocketException) { }
        finally
        {
            node.IsConnected = false;
            _nodes.TryRemove(nodeId, out _);
            _logger.LogInformation("[Node] Node '{Id}' disconnected", nodeId);
        }
    }

    private void HandleNodeMessage(CrowNode node, string message)
    {
        try
        {
            var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();

            switch (type)
            {
                case "node.invoke.result":
                    var id = root.GetProperty("id").GetString()!;
                    if (node.PendingInvokes.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(new NodeInvokeResult
                        {
                            Success = root.GetProperty("success").GetBoolean(),
                            Data = root.TryGetProperty("data", out var data) ? data.ToString() : null,
                            Error = root.TryGetProperty("error", out var err) ? err.GetString() : null,
                        });
                    }
                    break;

                case "node.heartbeat":
                    node.LastHeartbeat = DateTimeOffset.UtcNow;
                    break;

                case "node.capabilities.update":
                    if (root.TryGetProperty("capabilities", out var caps))
                    {
                        node.Capabilities = caps.EnumerateArray()
                            .Select(c => c.GetString()!)
                            .ToArray();
                    }
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("[Node] Failed to parse message from {Id}: {Error}", node.NodeId, ex.Message);
        }
    }

    public ValueTask DisposeAsync()
    {
        foreach (var node in _nodes.Values)
        {
            node.WebSocket?.Abort();
        }
        _nodes.Clear();
        return default;
    }
}

public sealed class CrowNode
{
    public required string NodeId { get; init; }
    public required NodePlatform Type { get; init; }
    public string[] Capabilities { get; set; } = [];
    public bool IsConnected { get; set; }
    public DateTimeOffset ConnectedAt { get; init; }
    public DateTimeOffset? LastHeartbeat { get; set; }
    public WebSocket? WebSocket { get; init; }

    internal ConcurrentDictionary<string, TaskCompletionSource<NodeInvokeResult>> PendingInvokes { get; } = new();
}

public record NodeInvokeResult
{
    public bool Success { get; init; }
    public string? Data { get; init; }
    public string? Error { get; init; }
}
