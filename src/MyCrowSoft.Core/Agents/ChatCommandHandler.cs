using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Sessions;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Agents;

/// <summary>
/// Chat command handler — executes parsed slash commands.
/// Returns a response string to send back to the user, or null
/// if the command mutated state silently.
/// </summary>
public sealed class ChatCommandHandler
{
    private readonly ISessionManager _sessionManager;
    private readonly SessionCompactor _compactor;
    private readonly MyCrowSoftConfig _config;
    private readonly ILogger<ChatCommandHandler> _logger;

    public ChatCommandHandler(
        ISessionManager sessionManager,
        SessionCompactor compactor,
        MyCrowSoftConfig config,
        ILogger<ChatCommandHandler> logger)
    {
        _sessionManager = sessionManager;
        _compactor = compactor;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Execute a chat command. Returns the response message to send back.
    /// </summary>
    public async Task<string> ExecuteAsync(ChatCommand cmd, ICrowSession session, CancellationToken ct = default)
    {
        return cmd.Type switch
        {
            ChatCommandType.Status => HandleStatus(session),
            ChatCommandType.Reset => HandleReset(session),
            ChatCommandType.Compact => await HandleCompactAsync(session, ct),
            ChatCommandType.Think => HandleThink(cmd, session),
            ChatCommandType.Verbose => HandleVerbose(cmd, session),
            ChatCommandType.Usage => HandleUsage(cmd, session),
            ChatCommandType.Model => HandleModel(cmd, session),
            ChatCommandType.Help => HandleHelp(),
            ChatCommandType.Sessions => HandleSessions(),
            ChatCommandType.WhoAmI => HandleWhoAmI(session),
            ChatCommandType.Version => HandleVersion(),
            _ => "Unknown command. Type /help for available commands.",
        };
    }

    private string HandleStatus(ICrowSession session)
    {
        var history = session.GetHistory();
        var estimatedTokens = history.Sum(m => m.Content.Length) / 3.5;

        return $"""
            🐦‍⬛ Session Status
            ━━━━━━━━━━━━━━━━━━
            Session: {session.SessionId}
            Type: {session.Type}
            Model: {session.Settings.ModelOverride ?? _config.Agent.Model}
            Thinking: {session.Settings.ThinkingLevel}
            Messages: {history.Count}
            Est. tokens: ~{(int)estimatedTokens:N0}
            Verbose: {(session.Settings.Verbose ? "on" : "off")}
            Usage display: {session.Settings.UsageDisplay}
            """;
    }

    private string HandleReset(ICrowSession session)
    {
        session.Reset();
        _logger.LogInformation("[Command] Session {Id} reset", session.SessionId);
        return "🐦‍⬛ Session cleared. Fresh start!";
    }

    private async Task<string> HandleCompactAsync(ICrowSession session, CancellationToken ct)
    {
        var result = await _compactor.CompactAsync(session, ct);
        if (result.MessagesCompacted == 0)
            return "🐦‍⬛ Nothing to compact — conversation is already short.";

        return $"""
            🐦‍⬛ Compacted
            ━━━━━━━━━━━━
            Messages compacted: {result.MessagesCompacted}
            Facts extracted: {result.ExtractedFacts.Count}
            Tokens saved: ~{result.TokensSaved:N0}
            """;
    }

    private string HandleThink(ChatCommand cmd, ICrowSession session)
    {
        if (cmd.Argument is null)
            return $"🐦‍⬛ Current thinking level: {session.Settings.ThinkingLevel}\nUsage: /think off|minimal|low|medium|high|xhigh";

        if (Enum.TryParse<ThinkingLevel>(cmd.Argument, ignoreCase: true, out var level))
        {
            session.Settings.ThinkingLevel = level;
            return $"🐦‍⬛ Thinking level set to: {level}";
        }

        return "🐦‍⬛ Invalid level. Options: off, minimal, low, medium, high, xhigh";
    }

    private string HandleVerbose(ChatCommand cmd, ICrowSession session)
    {
        if (cmd.Argument is "on" or "true")
        {
            session.Settings.Verbose = true;
            return "🐦‍⬛ Verbose mode: ON — tool calls and thinking will be shown.";
        }
        if (cmd.Argument is "off" or "false")
        {
            session.Settings.Verbose = false;
            return "🐦‍⬛ Verbose mode: OFF";
        }
        return $"🐦‍⬛ Verbose is {(session.Settings.Verbose ? "on" : "off")}. Usage: /verbose on|off";
    }

    private string HandleUsage(ChatCommand cmd, ICrowSession session)
    {
        if (cmd.Argument is not null && Enum.TryParse<Sessions.UsageDisplay>(cmd.Argument, ignoreCase: true, out var display))
        {
            session.Settings.UsageDisplay = display;
            return $"🐦‍⬛ Usage display set to: {display}";
        }
        return $"🐦‍⬛ Usage display is {session.Settings.UsageDisplay}. Options: off, tokens, full";
    }

    private string HandleModel(ChatCommand cmd, ICrowSession session)
    {
        if (cmd.Argument is null)
            return $"🐦‍⬛ Current model: {session.Settings.ModelOverride ?? _config.Agent.Model}\nUsage: /model <provider/model>";

        session.Settings.ModelOverride = cmd.Argument;
        return $"🐦‍⬛ Model override set to: {cmd.Argument}";
    }

    private static string HandleHelp()
    {
        return """
            🐦‍⬛ Available Commands
            ━━━━━━━━━━━━━━━━━━━━━
            /status        — Session info (model, tokens, settings)
            /new or /reset — Clear conversation history
            /compact       — Compress older messages to save context
            /think <level> — Set thinking: off|minimal|low|medium|high|xhigh
            /verbose on|off — Show/hide tool calls and thinking
            /usage <mode>  — Token display: off|tokens|full
            /model <name>  — Override model for this session
            /sessions      — List all active sessions
            /whoami        — Show your sender info
            /version       — MyCrowSoft version
            /help          — This message
            """;
    }

    private string HandleSessions()
    {
        var sessions = _sessionManager.ListSessions();
        if (sessions.Count == 0)
            return "🐦‍⬛ No active sessions.";

        var lines = sessions.Select(s =>
            $"  {(s.IsMain ? "★" : " ")} {s.SessionId} ({s.Type}) — {s.GetHistory().Count} messages");

        return $"🐦‍⬛ Active Sessions ({sessions.Count})\n" + string.Join("\n", lines);
    }

    private static string HandleWhoAmI(ICrowSession session)
    {
        return $"""
            🐦‍⬛ Session Identity
            ━━━━━━━━━━━━━━━━━━
            Session: {session.SessionId}
            Type: {session.Type}
            Main: {(session.IsMain ? "yes" : "no")}
            """;
    }

    private static string HandleVersion()
    {
        var version = typeof(ChatCommandHandler).Assembly.GetName().Version?.ToString() ?? "0.1.0-dev";
        return $"🐦‍⬛ MyCrowSoft v{version}";
    }
}
