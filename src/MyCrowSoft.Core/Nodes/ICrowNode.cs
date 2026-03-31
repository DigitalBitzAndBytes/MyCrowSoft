namespace MyCrowSoft.Core.Nodes;

/// <summary>
/// Device node system — maps to OpenClaw's node architecture.
/// Nodes are remote devices (macOS, iOS, Android) that expose local capabilities
/// (camera, screen recording, notifications, system.run) via the Gateway WebSocket.
/// The Gateway dispatches node.invoke commands; the node executes locally and returns results.
/// </summary>
public interface ICrowNode
{
    string NodeId { get; }
    string DeviceName { get; }
    NodePlatform Platform { get; }
    bool IsConnected { get; }

    /// <summary>Capabilities this node exposes.</summary>
    IReadOnlyList<NodeCapability> Capabilities { get; }

    /// <summary>Permission status for TCC-controlled capabilities (macOS).</summary>
    IReadOnlyDictionary<string, PermissionStatus> Permissions { get; }

    /// <summary>Invoke a command on this node.</summary>
    Task<NodeResult> InvokeAsync(NodeCommand command, CancellationToken ct = default);
}

public enum NodePlatform { MacOS, IOS, Android, Linux, Windows }

public record NodeCapability
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public bool RequiresPermission { get; init; }
}

public enum PermissionStatus { Granted, Denied, NotDetermined, Restricted }

public record NodeCommand
{
    public required string Action { get; init; } // "system.run", "camera.snap", "screen.record", etc.
    public IReadOnlyDictionary<string, string>? Parameters { get; init; }
}

public record NodeResult
{
    public bool Success { get; init; }
    public string? Output { get; init; }
    public string? Error { get; init; }
    public byte[]? Data { get; init; } // For binary results (images, recordings)
    public string? MimeType { get; init; }
}

/// <summary>
/// Node manager — tracks connected device nodes.
/// Maps to OpenClaw's node.list / node.describe / node.invoke protocol.
/// </summary>
public interface INodeManager
{
    IReadOnlyList<CrowNode> ListNodes();
    CrowNode? GetNode(string nodeId);
    CrowNode? GetNodeByType(NodePlatform type);
    Task<NodeInvokeResult> InvokeAsync(string nodeId, string action, System.Text.Json.JsonElement? parameters = null, CancellationToken ct = default);
    Task HandleNodeConnectionAsync(System.Net.WebSockets.WebSocket ws, string nodeId, NodePlatform type, string[] capabilities, CancellationToken ct);
}

/// <summary>
/// Node capability constants — maps to OpenClaw's node actions.
/// </summary>
public static class NodeActions
{
    public const string SystemRun = "system.run";
    public const string SystemNotify = "system.notify";
    public const string CameraSnap = "camera.snap";
    public const string CameraClip = "camera.clip";
    public const string ScreenRecord = "screen.record";
    public const string LocationGet = "location.get";
    public const string CanvasPush = "canvas.push";
    public const string CanvasReset = "canvas.reset";
    public const string CanvasSnapshot = "canvas.snapshot";
    public const string CanvasEval = "canvas.eval";
}
