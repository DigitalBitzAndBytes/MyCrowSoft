using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;

namespace MyCrowSoft.Core.Security;

/// <summary>
/// Security model — maps to OpenClaw's security defaults.
/// DM pairing, allowlists, sandboxing, and permission gating.
/// </summary>
public interface ICrowSecurity
{
    /// <summary>Check if a sender is authorized on a channel.</summary>
    Task<AuthResult> AuthorizeAsync(CrowMessage message, ChannelConfig config, CancellationToken ct = default);

    /// <summary>Approve a pairing code.</summary>
    Task<bool> ApprovePairingAsync(string channel, string code, CancellationToken ct = default);

    /// <summary>Get current allowlist for a channel.</summary>
    Task<IReadOnlyList<string>> GetAllowlistAsync(string channelId, CancellationToken ct = default);

    /// <summary>Add a sender to the allowlist.</summary>
    Task AllowSenderAsync(string channelId, string senderId, CancellationToken ct = default);
}

public record AuthResult
{
    public required bool Authorized { get; init; }
    public string? PairingCode { get; init; }
    public string? DenialReason { get; init; }
}

/// <summary>
/// Permission model for tools and system access.
/// Maps to OpenClaw's sandbox config (allowlist/denylist per session type).
/// </summary>
public interface ICrowPermission
{
    /// <summary>Check if a tool is allowed in the current session context.</summary>
    bool IsToolAllowed(string toolName, Sessions.ICrowSession session);

    /// <summary>Check if bash execution is allowed (elevated mode).</summary>
    bool IsBashAllowed(Sessions.ICrowSession session);

    /// <summary>Check if file access is allowed for a given path.</summary>
    bool IsFileAccessAllowed(string path, FileAccessMode mode, Sessions.ICrowSession session);
}

public enum FileAccessMode { Read, Write, Execute }

/// <summary>
/// Sandbox configuration — maps to OpenClaw's sandbox modes.
/// - "none": tools run on host (default for main session).
/// - "non-main": non-main sessions run in Docker sandboxes.
/// - "all": all sessions sandboxed.
/// </summary>
public record SandboxConfig
{
    public SandboxMode Mode { get; init; } = SandboxMode.None;
    public int MemoryLimitMb { get; init; } = 512;
    public double CpuLimit { get; init; } = 1.0;
    public int PidsLimit { get; init; } = 256;
    public bool AllowNetwork { get; init; } = false;
    public string? WorkspacePath { get; init; }
    public string? Image { get; init; }
    public IReadOnlyList<string> AllowedTools { get; init; } =
    [
        "bash", "process", "read", "write", "edit",
        "sessions_list", "sessions_history", "sessions_send", "sessions_spawn"
    ];
    public IReadOnlyList<string> DeniedTools { get; init; } =
    [
        "browser", "canvas", "nodes", "cron", "discord", "gateway"
    ];
}

public enum SandboxMode { None, NonMain, All }

/// <summary>
/// Default security implementation with pairing and allowlists.
/// </summary>
public sealed class CrowSecurity : ICrowSecurity
{
    private readonly Dictionary<string, HashSet<string>> _allowlists = new();
    private readonly Dictionary<string, string> _pairingCodes = new(); // code -> channelId:senderId

    public Task<AuthResult> AuthorizeAsync(CrowMessage message, ChannelConfig config, CancellationToken ct = default)
    {
        // Open policy — everyone allowed
        if (config.DmPolicy == DmPolicy.Open)
            return Task.FromResult(new AuthResult { Authorized = true });

        // Closed policy — only allowlisted
        if (config.DmPolicy == DmPolicy.Closed)
        {
            var allowed = IsAllowed(message.Channel, message.SenderId, config);
            return Task.FromResult(new AuthResult
            {
                Authorized = allowed,
                DenialReason = allowed ? null : "Sender not in allowlist"
            });
        }

        // Pairing policy — check allowlist first, then issue pairing code
        if (IsAllowed(message.Channel, message.SenderId, config))
            return Task.FromResult(new AuthResult { Authorized = true });

        var code = GeneratePairingCode();
        var key = $"{message.Channel}:{message.SenderId}";
        _pairingCodes[code] = key;

        return Task.FromResult(new AuthResult
        {
            Authorized = false,
            PairingCode = code
        });
    }

    public Task<bool> ApprovePairingAsync(string channel, string code, CancellationToken ct = default)
    {
        if (!_pairingCodes.TryGetValue(code, out var key))
            return Task.FromResult(false);

        var parts = key.Split(':');
        if (parts.Length != 2 || parts[0] != channel)
            return Task.FromResult(false);

        var senderId = parts[1];
        if (!_allowlists.ContainsKey(channel))
            _allowlists[channel] = new HashSet<string>();
        _allowlists[channel].Add(senderId);
        _pairingCodes.Remove(code);

        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> GetAllowlistAsync(string channelId, CancellationToken ct = default)
    {
        var list = _allowlists.TryGetValue(channelId, out var set)
            ? set.ToList()
            : new List<string>();
        return Task.FromResult<IReadOnlyList<string>>(list);
    }

    public Task AllowSenderAsync(string channelId, string senderId, CancellationToken ct = default)
    {
        if (!_allowlists.ContainsKey(channelId))
            _allowlists[channelId] = new HashSet<string>();
        _allowlists[channelId].Add(senderId);
        return Task.CompletedTask;
    }

    private bool IsAllowed(string channel, string senderId, ChannelConfig config)
    {
        if (config.AllowFrom.Contains("*")) return true;
        if (config.AllowFrom.Contains(senderId)) return true;
        if (_allowlists.TryGetValue(channel, out var set) && set.Contains(senderId)) return true;
        return false;
    }

    private static string GeneratePairingCode() =>
        Random.Shared.Next(100000, 999999).ToString();
}
