using System.Text.Json;
using MyCrowSoft.Core;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills;

/// <summary>
/// Gmail skill — read, search, send, and manage emails.
/// Maps to OpenClaw's Gmail Pub/Sub integration.
/// Real implementation requires Google.Apis.Gmail.v1 NuGet package
/// and OAuth credentials at ~/.mycrowsoft/credentials/gmail.json.
/// </summary>
public sealed class GmailSkill : CrowSkillBase
{
    public override string Name => "gmail";
    public override string Description => "Read, search, send, and manage Gmail messages. Can unsubscribe from mailing lists.";
    public override string Category => "communication";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["search", "read", "send", "reply", "unsubscribe", "label"],
                "description": "Gmail action"
            },
            "query": { "type": "string", "description": "Search query (Gmail syntax: from:, to:, subject:, has:attachment, etc.)" },
            "messageId": { "type": "string", "description": "Message ID for read/reply/label" },
            "to": { "type": "string", "description": "Recipient email" },
            "subject": { "type": "string", "description": "Email subject" },
            "body": { "type": "string", "description": "Email body" },
            "label": { "type": "string", "description": "Label to apply" },
            "maxResults": { "type": "integer", "description": "Max results for search (default: 10)" }
        },
        "required": ["action"]
    }
    """;

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var action = doc.RootElement.GetProperty("action").GetString()!;

            // Real impl: use Google.Apis.Gmail.v1 with OAuth from credentials
            // var service = new GmailService(new BaseClientService.Initializer { ... });
            return Task.FromResult(action switch
            {
                "search" => Ok("Gmail search requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                "read" => Ok("Gmail read requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                "send" => Ok("Gmail send requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                "reply" => Ok("Gmail reply requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                "unsubscribe" => Ok("Gmail unsubscribe requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                "label" => Ok("Gmail label requires Google.Apis.Gmail.v1. Configure OAuth at ~/.mycrowsoft/credentials/gmail.json"),
                _ => Fail($"Unknown Gmail action: {action}"),
            });
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Fail($"Invalid input: {ex.Message}"));
        }
    }
}

/// <summary>
/// Calendar skill — create, read, update events.
/// Real implementation requires Google.Apis.Calendar.v3 NuGet package.
/// </summary>
public sealed class CalendarSkill : CrowSkillBase
{
    public override string Name => "calendar";
    public override string Description => "Manage calendar events — create, read, update, delete, check availability.";
    public override string Category => "productivity";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["list", "create", "update", "delete", "availability"],
                "description": "Calendar action"
            },
            "date": { "type": "string", "description": "Date (YYYY-MM-DD)" },
            "title": { "type": "string", "description": "Event title" },
            "startTime": { "type": "string", "description": "Start time (HH:MM)" },
            "endTime": { "type": "string", "description": "End time (HH:MM)" },
            "description": { "type": "string", "description": "Event description" },
            "eventId": { "type": "string", "description": "Event ID (for update/delete)" }
        },
        "required": ["action"]
    }
    """;

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var action = doc.RootElement.GetProperty("action").GetString()!;

            return Task.FromResult(action switch
            {
                "list" => Ok("Calendar list requires Google.Apis.Calendar.v3. Configure OAuth at ~/.mycrowsoft/credentials/google.json"),
                "create" => Ok("Calendar create requires Google.Apis.Calendar.v3. Configure OAuth at ~/.mycrowsoft/credentials/google.json"),
                "update" => Ok("Calendar update requires Google.Apis.Calendar.v3. Configure OAuth at ~/.mycrowsoft/credentials/google.json"),
                "delete" => Ok("Calendar delete requires Google.Apis.Calendar.v3. Configure OAuth at ~/.mycrowsoft/credentials/google.json"),
                "availability" => Ok("Calendar availability requires Google.Apis.Calendar.v3. Configure OAuth at ~/.mycrowsoft/credentials/google.json"),
                _ => Fail($"Unknown calendar action: {action}"),
            });
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Fail($"Invalid input: {ex.Message}"));
        }
    }
}

/// <summary>
/// Sessions list skill — backed by ISessionManager.
/// Maps to OpenClaw's sessions_list tool.
/// </summary>
public sealed class SessionsListSkill : CrowSkillBase
{
    private readonly ISessionManager _sessions;

    public override string Name => "sessions_list";
    public override string Description => "List active sessions (agents) and their metadata.";
    public override string Category => "system";

    protected override string InputSchema => """
    { "type": "object", "properties": {} }
    """;

    public SessionsListSkill(ISessionManager sessions)
    {
        _sessions = sessions;
    }

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        var sessions = _sessions.ListSessions();
        if (sessions.Count == 0)
            return Task.FromResult(Ok("No active sessions."));

        var lines = sessions.Select(s =>
            $"- **{s.SessionId}** [{s.Type}]{(s.IsMain ? " ⭐ main" : "")} — channel: {s.ChannelId ?? "direct"}, conversation: {s.ConversationId ?? "—"}");

        return Task.FromResult(Ok($"Active sessions ({sessions.Count}):\n{string.Join('\n', lines)}"));
    }
}

/// <summary>
/// Sessions send skill — backed by ISessionManager.
/// Maps to OpenClaw's sessions_send tool.
/// </summary>
public sealed class SessionsSendSkill : CrowSkillBase
{
    private readonly ISessionManager _sessions;

    public override string Name => "sessions_send";
    public override string Description => "Send a message to another session for agent-to-agent coordination.";
    public override string Category => "system";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "targetSessionId": { "type": "string", "description": "Target session ID" },
            "message": { "type": "string", "description": "Message to send" },
            "replyBack": { "type": "boolean", "description": "Expect a reply" }
        },
        "required": ["targetSessionId", "message"]
    }
    """;

    public SessionsSendSkill(ISessionManager sessions)
    {
        _sessions = sessions;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var targetId = root.GetProperty("targetSessionId").GetString()!;
            var messageText = root.GetProperty("message").GetString()!;

            var target = _sessions.GetSession(targetId);
            if (target is null)
                return Fail($"Session '{targetId}' not found.");

            var msg = new CrowMessage
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Content = messageText,
                SenderId = context.AgentId,
                Channel = "sessions",
                ConversationId = targetId,
            };

            await _sessions.SendToSessionAsync(targetId, msg, ct);
            return Ok($"Message sent to session '{targetId}'.");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }
}

/// <summary>
/// Cron management skill — backed by HeartbeatConfig registry.
/// Maps to OpenClaw's cron + wakeups system.
/// </summary>
public sealed class CronSkill : CrowSkillBase
{
    private readonly IEnumerable<HeartbeatConfig> _heartbeats;
    private readonly List<HeartbeatConfig> _dynamicTasks = [];

    public override string Name => "cron";
    public override string Description => "Manage scheduled tasks — create, list, delete heartbeats and cron jobs.";
    public override string Category => "automation";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["list", "create", "delete"],
                "description": "Cron action"
            },
            "expression": { "type": "string", "description": "Cron expression (e.g., '0 8 * * *')" },
            "description": { "type": "string", "description": "Task description" },
            "taskId": { "type": "string", "description": "Task ID (for delete)" }
        },
        "required": ["action"]
    }
    """;

    public CronSkill(IEnumerable<HeartbeatConfig> heartbeats)
    {
        _heartbeats = heartbeats;
    }

    public override Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()!;

            return Task.FromResult(action switch
            {
                "list" => ListTasks(),
                "create" => CreateTask(root),
                "delete" => DeleteTask(root),
                _ => Fail($"Unknown cron action: {action}"),
            });
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Fail($"Invalid input: {ex.Message}"));
        }
    }

    private SkillResult ListTasks()
    {
        var all = _heartbeats.Concat(_dynamicTasks).ToList();
        if (all.Count == 0)
            return Ok("No scheduled tasks configured.");

        var lines = all.Select((h, i) =>
            $"- [{i}] `{h.CronExpression}` — {h.Description}{(h.AgentId is not null ? $" (agent: {h.AgentId})" : "")}");
        return Ok($"Scheduled tasks ({all.Count}):\n{string.Join('\n', lines)}");
    }

    private SkillResult CreateTask(JsonElement root)
    {
        var expression = root.TryGetProperty("expression", out var e) ? e.GetString() : null;
        var description = root.TryGetProperty("description", out var d) ? d.GetString() : null;

        if (string.IsNullOrWhiteSpace(expression))
            return Fail("Missing cron expression.");
        if (string.IsNullOrWhiteSpace(description))
            return Fail("Missing task description.");

        _dynamicTasks.Add(new HeartbeatConfig
        {
            CronExpression = expression,
            Description = description,
        });

        return Ok($"Cron task created: `{expression}` — {description}");
    }

    private SkillResult DeleteTask(JsonElement root)
    {
        var taskId = root.TryGetProperty("taskId", out var t) ? t.GetString() : null;
        if (taskId is null || !int.TryParse(taskId, out var idx))
            return Fail("Invalid or missing taskId.");

        var staticCount = _heartbeats.Count();
        if (idx < staticCount)
            return Fail($"Cannot delete static heartbeat [{idx}]. Only dynamically created tasks can be deleted.");

        var dynamicIdx = idx - staticCount;
        if (dynamicIdx < 0 || dynamicIdx >= _dynamicTasks.Count)
            return Fail($"Task [{idx}] not found.");

        var removed = _dynamicTasks[dynamicIdx];
        _dynamicTasks.RemoveAt(dynamicIdx);
        return Ok($"Deleted task [{idx}]: `{removed.CronExpression}` — {removed.Description}");
    }
}
