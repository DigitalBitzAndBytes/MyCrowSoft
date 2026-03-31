using MyCrowSoft.Core.Agents;

namespace MyCrowSoft.Core.Channels;

/// <summary>
/// A messaging channel — maps to OpenClaw's multi-channel inbox.
/// WhatsApp, Telegram, Discord, Slack, Signal, iMessage, Teams, WebChat, etc.
/// Each channel can listen for messages and send responses.
/// </summary>
public interface ICrowChannel : IAsyncDisposable
{
    /// <summary>Channel identifier (e.g., "telegram", "discord", "whatsapp").</summary>
    string ChannelId { get; }

    /// <summary>Human-readable channel name.</summary>
    string DisplayName { get; }

    /// <summary>Whether this channel is currently connected and healthy.</summary>
    bool IsConnected { get; }

    /// <summary>Connect/authenticate the channel.</summary>
    Task ConnectAsync(CancellationToken ct = default);

    /// <summary>Disconnect gracefully.</summary>
    Task DisconnectAsync(CancellationToken ct = default);

    /// <summary>Send a response back to a conversation.</summary>
    Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default);

    /// <summary>Listen for inbound messages (infinite async stream).</summary>
    IAsyncEnumerable<CrowMessage> ListenAsync(CancellationToken ct = default);

    /// <summary>Send a typing indicator to a conversation.</summary>
    Task SendTypingAsync(string conversationId, CancellationToken ct = default);

    /// <summary>Get connection status with details.</summary>
    ChannelStatus GetStatus();
}

/// <summary>
/// Channel configuration for DM policies, allowlists, and group routing.
/// Maps to OpenClaw's security defaults (dmPolicy, allowFrom, group routing).
/// </summary>
public record ChannelConfig
{
    /// <summary>DM access policy: "pairing" (default), "open", or "closed".</summary>
    public DmPolicy DmPolicy { get; init; } = DmPolicy.Pairing;

    /// <summary>Allowlisted sender IDs. Use "*" for open access.</summary>
    public IReadOnlyList<string> AllowFrom { get; init; } = [];

    /// <summary>Group allowlist. Null = all groups blocked. Use "*" for all groups.</summary>
    public IReadOnlyList<string>? Groups { get; init; }

    /// <summary>Whether mentions are required in groups.</summary>
    public bool RequireMentionInGroups { get; init; } = true;

    /// <summary>Maximum media size in MB.</summary>
    public int MediaMaxMb { get; init; } = 25;
}

public enum DmPolicy
{
    /// <summary>Unknown senders get a pairing code. Owner approves.</summary>
    Pairing,
    /// <summary>Anyone can DM the bot.</summary>
    Open,
    /// <summary>Only allowlisted senders can DM.</summary>
    Closed
}

public record ChannelStatus
{
    public required string ChannelId { get; init; }
    public required bool IsConnected { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset? LastMessageAt { get; init; }
    public int MessagesSent { get; init; }
    public int MessagesReceived { get; init; }
}

/// <summary>
/// Channel routing — maps to OpenClaw's multi-agent routing.
/// Routes inbound channels/accounts/peers to isolated agents.
/// </summary>
public interface IChannelRouter
{
    /// <summary>Route an inbound message to the correct agent.</summary>
    Task<ICrowAgent> RouteAsync(CrowMessage message, CancellationToken ct = default);

    /// <summary>Register a routing rule.</summary>
    void AddRoute(ChannelRoute route);
}

public record ChannelRoute
{
    public required string ChannelId { get; init; }
    public string? SenderId { get; init; }
    public string? GroupId { get; init; }
    public required string AgentId { get; init; }
}
