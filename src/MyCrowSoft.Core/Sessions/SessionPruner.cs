using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Sessions;

/// <summary>
/// Session pruner — auto-cleanup of stale sessions.
/// Runs periodically (via Quartz heartbeat) to remove sessions that
/// haven't received messages in a configurable time window.
/// Keeps the main session forever.
/// </summary>
public sealed class SessionPruner
{
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<SessionPruner> _logger;
    private readonly TimeSpan _maxIdleTime;

    public SessionPruner(ISessionManager sessionManager, ILogger<SessionPruner> logger, TimeSpan? maxIdleTime = null)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _maxIdleTime = maxIdleTime ?? TimeSpan.FromHours(24);
    }

    /// <summary>Prune stale sessions. Returns count of sessions removed.</summary>
    public int Prune()
    {
        var sessions = _sessionManager.ListSessions();
        var cutoff = DateTimeOffset.UtcNow - _maxIdleTime;
        var pruned = 0;

        foreach (var session in sessions)
        {
            // Never prune main session
            if (session.IsMain) continue;

            var history = session.GetHistory();
            if (history.Count == 0) continue;

            var lastMessage = history.Max(m => m.Timestamp);
            if (lastMessage < cutoff)
            {
                _logger.LogInformation("[Pruner] Removing stale session {Id} (last message: {Last})",
                    session.SessionId, lastMessage);
                // SessionManager would need a Remove method; for now just reset
                session.Reset();
                pruned++;
            }
        }

        if (pruned > 0)
            _logger.LogInformation("[Pruner] Pruned {Count} stale sessions", pruned);

        return pruned;
    }
}
