using System.Text.Json;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Sessions;

/// <summary>
/// Sessions history skill — maps to OpenClaw's sessions_history tool.
/// Lets the agent fetch transcript logs for any session.
/// </summary>
public sealed class SessionsHistorySkill : CrowSkillBase
{
    private readonly ISessionManager _sessions;

    public override string Name => "sessions_history";
    public override string Description =>
        "Fetch the conversation transcript/history for a session. Useful for agent-to-agent coordination.";
    public override string Category => "system";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "sessionId": { "type": "string", "description": "Session ID to fetch history for" },
            "limit": { "type": "integer", "description": "Max messages to return (default: 20)" }
        },
        "required": ["sessionId"]
    }
    """;

    public SessionsHistorySkill(ISessionManager sessions)
    {
        _sessions = sessions;
    }

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var sessionId = root.GetProperty("sessionId").GetString()!;
            var limit = root.TryGetProperty("limit", out var l) ? l.GetInt32() : 20;

            var session = _sessions.GetSession(sessionId);
            if (session is null)
                return Task.FromResult(Fail($"Session '{sessionId}' not found."));

            var history = session.GetHistory(limit);
            if (history.Count == 0)
                return Task.FromResult(Ok($"Session '{sessionId}' has no messages."));

            var lines = history.Select(m =>
                $"[{m.Timestamp:HH:mm:ss}] {m.SenderId}: {(m.Content.Length > 200 ? m.Content[..200] + "..." : m.Content)}");

            return Task.FromResult(Ok(
                $"History for session '{sessionId}' ({history.Count} messages):\n{string.Join('\n', lines)}"));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Fail($"Invalid input: {ex.Message}"));
        }
    }
}

/// <summary>
/// Sessions spawn skill — maps to OpenClaw's sessions_spawn tool.
/// Lets the agent create a new isolated session for sub-task delegation.
/// </summary>
public sealed class SessionsSpawnSkill : CrowSkillBase
{
    private readonly ISessionManager _sessions;

    public override string Name => "sessions_spawn";
    public override string Description =>
        "Spawn a new isolated session for delegating sub-tasks to a separate agent context.";
    public override string Category => "system";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "type": { "type": "string", "description": "Session type (e.g., 'task', 'research', 'coding')" },
            "description": { "type": "string", "description": "Description of what this session is for" }
        },
        "required": ["type"]
    }
    """;

    public SessionsSpawnSkill(ISessionManager sessions)
    {
        _sessions = sessions;
    }

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString()!;
            var description = root.TryGetProperty("description", out var d) ? d.GetString() : null;

            var session = _sessions.CreateSession(type, $"spawn-{Guid.NewGuid():N}"[..16], SessionType.Spawned);

            return Task.FromResult(Ok(
                $"Session spawned: {session.SessionId} (type: {type}){(description is not null ? $"\nDescription: {description}" : "")}"));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Fail($"Invalid input: {ex.Message}"));
        }
    }
}
