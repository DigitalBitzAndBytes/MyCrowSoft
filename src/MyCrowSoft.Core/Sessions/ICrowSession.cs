using MyCrowSoft.Core.Agents;

namespace MyCrowSoft.Core.Sessions;

/// <summary>
/// Session model — maps to OpenClaw's session system.
/// Main session for direct chats, group isolation, activation modes, queue modes, reply-back.
/// Sessions track conversation history, thinking level, verbose mode, model overrides.
/// </summary>
public interface ICrowSession
{
    string SessionId { get; }
    SessionType Type { get; }
    string? ChannelId { get; }
    string? ConversationId { get; }
    bool IsMain { get; }

    /// <summary>Add a message to session history.</summary>
    void AddMessage(CrowMessage message);

    /// <summary>Get conversation history.</summary>
    IReadOnlyList<CrowMessage> GetHistory(int? limit = null);

    /// <summary>Reset/clear the session.</summary>
    void Reset();

    /// <summary>Compact session context (summarize old messages).</summary>
    Task CompactAsync(CancellationToken ct = default);

    /// <summary>Replace the oldest messages with a compacted summary.</summary>
    Task CompactAsync(int messageCount, string summary, CancellationToken ct = default);

    /// <summary>Session-level settings.</summary>
    SessionSettings Settings { get; }
}

public enum SessionType { Main, Group, Channel, Spawned }

public record SessionSettings
{
    public Models.ThinkingLevel ThinkingLevel { get; set; } = Models.ThinkingLevel.Off;
    public bool Verbose { get; set; }
    public UsageDisplay UsageDisplay { get; set; } = UsageDisplay.Off;
    public string? ModelOverride { get; set; }
    public SendPolicy SendPolicy { get; set; } = SendPolicy.Immediate;
    public GroupActivation GroupActivation { get; set; } = GroupActivation.Mention;
    public bool ElevatedBash { get; set; }
}

public enum UsageDisplay { Off, Tokens, Full }
public enum SendPolicy { Immediate, Queued }
public enum GroupActivation { Mention, Always }

/// <summary>
/// Default in-memory session implementation.
/// </summary>
public sealed class CrowSession : ICrowSession
{
    private readonly List<CrowMessage> _history = [];
    private readonly object _lock = new();

    public string SessionId { get; }
    public SessionType Type { get; }
    public string? ChannelId { get; }
    public string? ConversationId { get; }
    public bool IsMain { get; }
    public SessionSettings Settings { get; } = new();

    public CrowSession(string sessionId, SessionType type, bool isMain = false,
        string? channelId = null, string? conversationId = null)
    {
        SessionId = sessionId;
        Type = type;
        IsMain = isMain;
        ChannelId = channelId;
        ConversationId = conversationId;
    }

    public void AddMessage(CrowMessage message)
    {
        lock (_lock) { _history.Add(message); }
    }

    public IReadOnlyList<CrowMessage> GetHistory(int? limit = null)
    {
        lock (_lock)
        {
            if (limit.HasValue)
                return _history.TakeLast(limit.Value).ToList();
            return _history.ToList();
        }
    }

    public void Reset()
    {
        lock (_lock) { _history.Clear(); }
    }

    public Task CompactAsync(CancellationToken ct = default)
    {
        // Real impl would summarize old messages using the model
        lock (_lock)
        {
            if (_history.Count > 100)
            {
                var toRemove = _history.Count - 50;
                _history.RemoveRange(0, toRemove);
            }
        }
        return Task.CompletedTask;
    }

    public Task CompactAsync(int messageCount, string summary, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var count = Math.Min(messageCount, _history.Count);
            _history.RemoveRange(0, count);
            _history.Insert(0, new Agents.CrowMessage
            {
                Id = $"compact-{Guid.NewGuid():N}",
                ConversationId = ConversationId ?? SessionId,
                SenderId = "system",
                Channel = ChannelId ?? "internal",
                Content = summary,
                Timestamp = DateTimeOffset.UtcNow,
            });
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Agent-to-agent session tools — maps to OpenClaw's sessions_* tools.
/// sessions_list, sessions_history, sessions_send.
/// </summary>
public interface ISessionManager
{
    IReadOnlyList<ICrowSession> ListSessions();
    ICrowSession? GetSession(string sessionId);
    ICrowSession CreateSession(string channelId, string conversationId, SessionType type);
    Task SendToSessionAsync(string targetSessionId, CrowMessage message, CancellationToken ct = default);
}

public sealed class SessionManager : ISessionManager
{
    private readonly Dictionary<string, ICrowSession> _sessions = new();
    private readonly object _lock = new();

    public IReadOnlyList<ICrowSession> ListSessions()
    {
        lock (_lock) { return _sessions.Values.ToList(); }
    }

    public ICrowSession? GetSession(string sessionId)
    {
        lock (_lock) { return _sessions.GetValueOrDefault(sessionId); }
    }

    public ICrowSession CreateSession(string channelId, string conversationId, SessionType type)
    {
        var id = $"{channelId}:{conversationId}";
        lock (_lock)
        {
            if (_sessions.TryGetValue(id, out var existing)) return existing;
            var session = new CrowSession(id, type, type == SessionType.Main, channelId, conversationId);
            _sessions[id] = session;
            return session;
        }
    }

    public Task SendToSessionAsync(string targetSessionId, CrowMessage message, CancellationToken ct = default)
    {
        var session = GetSession(targetSessionId);
        session?.AddMessage(message);
        return Task.CompletedTask;
    }
}
