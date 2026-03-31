using System.Text.Json;
using MyCrowSoft.Core.Nodes;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Nodes;

/// <summary>
/// Node invoke skill — maps to OpenClaw's node.invoke / node.list / node.describe tools.
/// Lets the agent invoke commands on connected device nodes:
///   - system.run    — Execute a command on a remote macOS/Linux node
///   - system.notify — Send a push notification to a device
///   - camera.snap   — Take a photo from a device camera
///   - camera.clip   — Record a short video clip
///   - screen.record — Record the device screen
///   - location.get  — Get the device's current location
///   - canvas.*      — Push/reset/snapshot/eval canvas on a device
///
/// Actions:
///   - list    — List connected nodes and their capabilities
///   - invoke  — Invoke an action on a specific node
///   - describe — Describe a node's capabilities and permissions
/// </summary>
public sealed class NodeInvokeSkill : CrowSkillBase
{
    private readonly INodeManager _nodes;

    public override string Name => "node_invoke";
    public override string Description =>
        "List connected device nodes and invoke actions on them (commands, camera, screen, notifications, location).";
    public override string Category => "nodes";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["list", "invoke", "describe"],
                "description": "Node action"
            },
            "nodeId": { "type": "string", "description": "Target node ID" },
            "command": {
                "type": "string",
                "description": "Node command (e.g., 'system.run', 'camera.snap', 'screen.record', 'location.get', 'system.notify')"
            },
            "parameters": {
                "type": "object",
                "additionalProperties": true,
                "description": "Command parameters as JSON"
            }
        },
        "required": ["action"]
    }
    """;

    public NodeInvokeSkill(INodeManager nodes)
    {
        _nodes = nodes;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()!;

            return action switch
            {
                "list" => ListNodes(),
                "describe" => DescribeNode(root),
                "invoke" => await InvokeAsync(root, ct),
                _ => Fail($"Unknown node action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }

    private SkillResult ListNodes()
    {
        var nodes = _nodes.ListNodes();
        if (nodes.Count == 0)
            return Ok("No device nodes connected. Pair a device with `mycrowsoft pairing`.");

        var lines = nodes.Select(n =>
            $"- **{n.NodeId}** ({n.Type}, {(n.IsConnected ? "?? connected" : "?? disconnected")}) — {n.Capabilities.Length} capabilities");
        return Ok($"Connected nodes ({nodes.Count}):\n{string.Join('\n', lines)}");
    }

    private SkillResult DescribeNode(JsonElement root)
    {
        var nodeId = root.GetProperty("nodeId").GetString()!;
        var node = _nodes.GetNode(nodeId);
        if (node is null)
            return Fail($"Node '{nodeId}' not found");

        var caps = node.Capabilities.Select(c => $"  - {c}");

        return Ok($"""
            **{node.NodeId}**
            Platform: {node.Type}
            Status: {(node.IsConnected ? "?? Connected" : "?? Disconnected")}
            Connected: {node.ConnectedAt:yyyy-MM-dd HH:mm}
            Last heartbeat: {node.LastHeartbeat?.ToString("yyyy-MM-dd HH:mm") ?? "—"}

            Capabilities:
            {string.Join('\n', caps)}
            """);
    }

    private async Task<SkillResult> InvokeAsync(JsonElement root, CancellationToken ct)
    {
        var nodeId = root.GetProperty("nodeId").GetString()!;
        var command = root.GetProperty("command").GetString()!;
        JsonElement? parameters = root.TryGetProperty("parameters", out var p) ? p : null;

        var result = await _nodes.InvokeAsync(nodeId, command, parameters, ct);

        return result.Success
            ? Ok($"Node command '{command}' succeeded on '{nodeId}':\n{result.Data ?? "(no output)"}")
            : Fail($"Node command '{command}' failed on '{nodeId}': {result.Error ?? "unknown error"}");
    }
}
