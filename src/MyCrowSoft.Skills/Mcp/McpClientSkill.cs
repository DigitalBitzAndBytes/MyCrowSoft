using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Mcp;

/// <summary>
/// MCP Client skill — maps to OpenClaw's MCP (Model Context Protocol) integration.
/// Connects to MCP servers (stdio or SSE), discovers their tools, and invokes them.
/// This enables the agent to use any MCP-compatible tool server as a skill source.
///
/// Actions:
///   - list_servers  — List configured MCP servers and their status
///   - connect       — Connect to an MCP server
///   - list_tools    — List available tools on a connected server
///   - invoke_tool   — Invoke a tool on a connected server
///   - disconnect    — Disconnect from an MCP server
/// </summary>
public sealed class McpClientSkill : CrowSkillBase
{
    private readonly McpServerRegistry _registry;

    public override string Name => "mcp_client";
    public override string Description =>
        "Connect to MCP (Model Context Protocol) servers and invoke their tools.";
    public override string Category => "integration";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["list_servers", "connect", "list_tools", "invoke_tool", "disconnect"],
                "description": "MCP action"
            },
            "serverId": {
                "type": "string",
                "description": "Server identifier"
            },
            "toolName": {
                "type": "string",
                "description": "Tool name to invoke"
            },
            "arguments": {
                "type": "object",
                "additionalProperties": true,
                "description": "Tool arguments as JSON"
            }
        },
        "required": ["action"]
    }
    """;

    public McpClientSkill(McpServerRegistry registry)
    {
        _registry = registry;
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
                "list_servers" => ListServers(),
                "connect" => await ConnectAsync(root, ct),
                "list_tools" => ListTools(root),
                "invoke_tool" => await InvokeToolAsync(root, ct),
                "disconnect" => await DisconnectAsync(root, ct),
                _ => Fail($"Unknown MCP action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }

    private SkillResult ListServers()
    {
        var servers = _registry.GetServers();
        if (servers.Count == 0)
            return Ok("No MCP servers configured. Add servers to ~/.mycrowsoft/mycrowsoft.json under `mcp.servers`.");

        var lines = servers.Select(s =>
            $"- **{s.Id}** ({s.Transport}) — {(s.IsConnected ? "?? connected" : "? disconnected")} — {s.Command ?? s.Url ?? "no endpoint"}");
        return Ok($"MCP servers ({servers.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> ConnectAsync(JsonElement root, CancellationToken ct)
    {
        var serverId = root.GetProperty("serverId").GetString()!;
        var server = _registry.GetServer(serverId);
        if (server is null)
            return Fail($"MCP server '{serverId}' not found in configuration.");

        if (server.IsConnected)
            return Ok($"MCP server '{serverId}' is already connected.");

        await server.ConnectAsync(ct);
        return Ok($"Connected to MCP server '{serverId}'. {server.Tools.Count} tools available.");
    }

    private SkillResult ListTools(JsonElement root)
    {
        var serverId = root.GetProperty("serverId").GetString()!;
        var server = _registry.GetServer(serverId);
        if (server is null)
            return Fail($"MCP server '{serverId}' not found.");
        if (!server.IsConnected)
            return Fail($"MCP server '{serverId}' is not connected. Call connect first.");

        if (server.Tools.Count == 0)
            return Ok($"MCP server '{serverId}' has no tools.");

        var lines = server.Tools.Select(t =>
            $"- **{t.Name}**: {t.Description}");
        return Ok($"Tools on '{serverId}' ({server.Tools.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> InvokeToolAsync(JsonElement root, CancellationToken ct)
    {
        var serverId = root.GetProperty("serverId").GetString()!;
        var toolName = root.GetProperty("toolName").GetString()!;
        JsonElement? arguments = root.TryGetProperty("arguments", out var a) ? a : null;

        var server = _registry.GetServer(serverId);
        if (server is null)
            return Fail($"MCP server '{serverId}' not found.");
        if (!server.IsConnected)
            return Fail($"MCP server '{serverId}' is not connected.");

        var result = await server.InvokeToolAsync(toolName, arguments, ct);
        return result.IsError
            ? Fail($"MCP tool '{toolName}' failed: {result.Content}")
            : Ok($"MCP tool '{toolName}' result:\n{result.Content}");
    }

    private async Task<SkillResult> DisconnectAsync(JsonElement root, CancellationToken ct)
    {
        var serverId = root.GetProperty("serverId").GetString()!;
        var server = _registry.GetServer(serverId);
        if (server is null)
            return Fail($"MCP server '{serverId}' not found.");

        await server.DisconnectAsync(ct);
        return Ok($"Disconnected from MCP server '{serverId}'.");
    }
}

/// <summary>
/// Registry of configured MCP servers. Servers are defined in mycrowsoft.json.
/// </summary>
public sealed class McpServerRegistry
{
    private readonly Dictionary<string, McpServerConnection> _servers = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<McpServerConnection> GetServers() => _servers.Values.ToList();

    public McpServerConnection? GetServer(string id) =>
        _servers.GetValueOrDefault(id);

    public void Register(McpServerConnection server) =>
        _servers[server.Id] = server;
}

/// <summary>
/// Represents a connection to an MCP server (stdio or SSE transport).
/// </summary>
public sealed class McpServerConnection : IAsyncDisposable
{
    private Process? _process;
    private readonly List<McpTool> _tools = [];

    public required string Id { get; init; }
    public required McpTransport Transport { get; init; }

    /// <summary>For stdio transport: the command to execute.</summary>
    public string? Command { get; init; }

    /// <summary>For stdio transport: command arguments.</summary>
    public string[]? Args { get; init; }

    /// <summary>For SSE transport: the server URL.</summary>
    public string? Url { get; init; }

    /// <summary>Environment variables to pass to the server process.</summary>
    public Dictionary<string, string>? Env { get; init; }

    public bool IsConnected { get; private set; }
    public IReadOnlyList<McpTool> Tools => _tools;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (Transport == McpTransport.Stdio)
        {
            await ConnectStdioAsync(ct);
        }
        else
        {
            await ConnectSseAsync(ct);
        }
    }

    private async Task ConnectStdioAsync(CancellationToken ct)
    {
        if (Command is null)
            throw new InvalidOperationException("Stdio transport requires a command.");

        var psi = new ProcessStartInfo(Command, string.Join(' ', Args ?? []))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        if (Env is not null)
        {
            foreach (var (key, value) in Env)
                psi.Environment[key] = value;
        }

        _process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start MCP server: {Command}");

        // Initialize: send JSON-RPC initialize request
        var initRequest = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "MyCrowSoft", version = "1.0.0" },
            }
        });

        await _process.StandardInput.WriteLineAsync(initRequest.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);

        // Read initialize response
        var responseLine = await _process.StandardOutput.ReadLineAsync(ct);
        if (responseLine is not null)
        {
            // Parse initialize result (simplified — real impl handles full JSON-RPC)
        }

        // Send initialized notification
        var initializedNotification = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "notifications/initialized",
        });
        await _process.StandardInput.WriteLineAsync(initializedNotification.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);

        // Discover tools
        await DiscoverToolsAsync(ct);
        IsConnected = true;
    }

    private async Task ConnectSseAsync(CancellationToken ct)
    {
        if (Url is null)
            throw new InvalidOperationException("SSE transport requires a URL.");

        // SSE transport: POST JSON-RPC requests to the server's HTTP endpoint
        // and receive responses via Server-Sent Events
        var http = new HttpClient { BaseAddress = new Uri(Url) };

        var initRequest = new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "MyCrowSoft", version = "1.0.0" },
            }
        };

        var resp = await http.PostAsJsonAsync("/", initRequest, ct);
        resp.EnsureSuccessStatusCode();

        // Send initialized notification
        var initializedNotification = new { jsonrpc = "2.0", method = "notifications/initialized" };
        await http.PostAsJsonAsync("/", initializedNotification, ct);

        // Discover tools via HTTP
        var listRequest = new { jsonrpc = "2.0", id = 2, method = "tools/list" };
        var listResp = await http.PostAsJsonAsync("/", listRequest, ct);
        listResp.EnsureSuccessStatusCode();

        var listJson = await listResp.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(listJson);
            var result = doc.RootElement.GetProperty("result");
            if (result.TryGetProperty("tools", out var toolsArray))
            {
                foreach (var tool in toolsArray.EnumerateArray())
                {
                    _tools.Add(new McpTool
                    {
                        Name = tool.GetProperty("name").GetString() ?? "",
                        Description = tool.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                        InputSchema = tool.TryGetProperty("inputSchema", out var s) ? s.GetRawText() : "{}",
                    });
                }
            }
        }
        catch { /* Partial parse OK */ }

        IsConnected = true;
    }

    private async Task DiscoverToolsAsync(CancellationToken ct)
    {
        if (_process?.StandardInput is null) return;

        var listRequest = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/list",
        });

        await _process.StandardInput.WriteLineAsync(listRequest.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);

        var responseLine = await _process.StandardOutput.ReadLineAsync(ct);
        if (responseLine is null) return;

        try
        {
            using var doc = JsonDocument.Parse(responseLine);
            var result = doc.RootElement.GetProperty("result");
            if (result.TryGetProperty("tools", out var toolsArray))
            {
                foreach (var tool in toolsArray.EnumerateArray())
                {
                    _tools.Add(new McpTool
                    {
                        Name = tool.GetProperty("name").GetString()!,
                        Description = tool.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                        InputSchema = tool.TryGetProperty("inputSchema", out var s) ? s.GetRawText() : "{}",
                    });
                }
            }
        }
        catch (JsonException)
        {
            // Failed to parse tools response
        }
    }

    public async Task<McpToolResult> InvokeToolAsync(string toolName, JsonElement? arguments, CancellationToken ct)
    {
        if (!IsConnected)
            return new McpToolResult { Content = "Server not connected", IsError = true };

        if (Transport == McpTransport.Sse)
            return await InvokeToolSseAsync(toolName, arguments, ct);

        return await InvokeToolStdioAsync(toolName, arguments, ct);
    }

    private async Task<McpToolResult> InvokeToolSseAsync(string toolName, JsonElement? arguments, CancellationToken ct)
    {
        if (Url is null)
            return new McpToolResult { Content = "SSE URL not configured", IsError = true };

        using var http = new HttpClient { BaseAddress = new Uri(Url) };
        var callRequest = new
        {
            jsonrpc = "2.0",
            id = 3,
            method = "tools/call",
            @params = new
            {
                name = toolName,
                arguments,
            }
        };

        var resp = await http.PostAsJsonAsync("/", callRequest, ct);
        resp.EnsureSuccessStatusCode();

        var responseLine = await resp.Content.ReadAsStringAsync(ct);
        return ParseToolCallResponse(responseLine);
    }

    private async Task<McpToolResult> InvokeToolStdioAsync(string toolName, JsonElement? arguments, CancellationToken ct)
    {
        if (_process?.StandardInput is null)
            return new McpToolResult { Content = "Server not connected", IsError = true };

        var callRequest = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 3,
            method = "tools/call",
            @params = new
            {
                name = toolName,
                arguments,
            }
        });

        await _process.StandardInput.WriteLineAsync(callRequest.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);

        var responseLine = await _process.StandardOutput.ReadLineAsync(ct);
        if (responseLine is null)
            return new McpToolResult { Content = "No response from server", IsError = true };

        return ParseToolCallResponse(responseLine);
    }

    private static McpToolResult ParseToolCallResponse(string responseLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseLine);

            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                var errorMsg = error.TryGetProperty("message", out var m) ? m.GetString() ?? "Unknown error" : "Unknown error";
                return new McpToolResult { Content = errorMsg, IsError = true };
            }

            var result = doc.RootElement.GetProperty("result");
            var isError = result.TryGetProperty("isError", out var ie) && ie.GetBoolean();

            var content = "";
            if (result.TryGetProperty("content", out var contentArray))
            {
                var texts = contentArray.EnumerateArray()
                    .Where(c => c.TryGetProperty("type", out var t) && t.GetString() == "text")
                    .Select(c => c.GetProperty("text").GetString() ?? "");
                content = string.Join('\n', texts);
            }

            return new McpToolResult { Content = content, IsError = isError };
        }
        catch (JsonException ex)
        {
            return new McpToolResult { Content = $"Failed to parse response: {ex.Message}", IsError = true };
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_process is { HasExited: false })
        {
            _process.Kill();
            await _process.WaitForExitAsync(ct);
        }
        _process?.Dispose();
        _process = null;
        _tools.Clear();
        IsConnected = false;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }
}

public record McpTool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string InputSchema { get; init; } = "{}";
}

public record McpToolResult
{
    public required string Content { get; init; }
    public bool IsError { get; init; }
}

public enum McpTransport
{
    Stdio,
    Sse,
}
