using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Agents;

/// <summary>
/// Identity loader — maps to OpenClaw's AGENTS.md / identity file system.
/// Loads the agent's persona, instructions, and behavioral guidelines from:
///   1. ~/.mycrowsoft/workspace/AGENTS.md (primary identity file)
///   2. ~/.mycrowsoft/workspace/.agents/*.md (supplementary instructions)
///   3. Config-based identity overrides
/// 
/// The identity is injected into the system prompt for every model call.
/// </summary>
public sealed class IdentityLoader
{
    private readonly string _workspacePath;
    private readonly ILogger<IdentityLoader> _logger;
    private string? _cachedIdentity;
    private DateTime _cacheTime;

    public IdentityLoader(string workspacePath, ILogger<IdentityLoader> logger)
    {
        _workspacePath = workspacePath;
        _logger = logger;
    }

    /// <summary>Load the full identity prompt from workspace files.</summary>
    public async Task<string> LoadIdentityAsync(CancellationToken ct = default)
    {
        // Cache for 30 seconds to avoid re-reading on every message
        if (_cachedIdentity is not null && DateTime.UtcNow - _cacheTime < TimeSpan.FromSeconds(30))
            return _cachedIdentity;

        var parts = new List<string>();

        // Primary: AGENTS.md
        var agentsPath = Path.Combine(_workspacePath, "AGENTS.md");
        if (File.Exists(agentsPath))
        {
            var content = await File.ReadAllTextAsync(agentsPath, ct);
            parts.Add(content.Trim());
            _logger.LogDebug("[Identity] Loaded AGENTS.md ({Len} chars)", content.Length);
        }

        // Supplementary: .agents/*.md
        var agentsDir = Path.Combine(_workspacePath, ".agents");
        if (Directory.Exists(agentsDir))
        {
            foreach (var file in Directory.GetFiles(agentsDir, "*.md").OrderBy(f => f))
            {
                var content = await File.ReadAllTextAsync(file, ct);
                parts.Add($"<!-- {Path.GetFileName(file)} -->\n{content.Trim()}");
                _logger.LogDebug("[Identity] Loaded supplementary: {File}", Path.GetFileName(file));
            }
        }

        _cachedIdentity = parts.Count > 0
            ? string.Join("\n\n---\n\n", parts)
            : "You are a helpful personal AI assistant powered by MyCrowSoft.";

        _cacheTime = DateTime.UtcNow;
        return _cachedIdentity;
    }

    /// <summary>Invalidate the identity cache (call after editing AGENTS.md).</summary>
    public void InvalidateCache() => _cachedIdentity = null;
}

/// <summary>
/// Chat command parser — maps to OpenClaw's in-message slash commands.
/// Parses commands like /status, /new, /compact, /think, /verbose, /usage
/// from incoming messages before they reach the agent.
/// </summary>
public static class ChatCommandParser
{
    private static readonly Regex CommandPattern = new(@"^/([\w]+)(?:\s+(.*))?$", RegexOptions.Compiled);

    /// <summary>Try to parse a chat command from a message. Returns null if not a command.</summary>
    public static ChatCommand? Parse(string message)
    {
        var trimmed = message.Trim();
        var match = CommandPattern.Match(trimmed);
        if (!match.Success) return null;

        var name = match.Groups[1].Value.ToLowerInvariant();
        var args = match.Groups[2].Success ? match.Groups[2].Value.Trim() : null;

        return name switch
        {
            "status" => new ChatCommand(ChatCommandType.Status),
            "new" or "reset" => new ChatCommand(ChatCommandType.Reset),
            "compact" => new ChatCommand(ChatCommandType.Compact),
            "think" => new ChatCommand(ChatCommandType.Think, args),
            "verbose" => new ChatCommand(ChatCommandType.Verbose, args),
            "usage" => new ChatCommand(ChatCommandType.Usage, args),
            "model" => new ChatCommand(ChatCommandType.Model, args),
            "help" => new ChatCommand(ChatCommandType.Help),
            "sessions" => new ChatCommand(ChatCommandType.Sessions),
            "whoami" => new ChatCommand(ChatCommandType.WhoAmI),
            "version" => new ChatCommand(ChatCommandType.Version),
            _ => null, // Unknown command, pass through to agent
        };
    }
}

public record ChatCommand(ChatCommandType Type, string? Argument = null);

public enum ChatCommandType
{
    Status,     // /status — show model, tokens, session info
    Reset,      // /new or /reset — clear session history
    Compact,    // /compact — summarize and compress history
    Think,      // /think <level> — set thinking level
    Verbose,    // /verbose on|off — toggle verbose mode
    Usage,      // /usage off|tokens|full — token usage display
    Model,      // /model <name> — override model for this session
    Help,       // /help — show available commands
    Sessions,   // /sessions — list all active sessions
    WhoAmI,     // /whoami — show sender info
    Version,    // /version — show MyCrowSoft version
}
