using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Dashboard;

/// <summary>
/// Shared state service for the Blazor dashboard.
/// Bridges MyCrowSoft services to the UI.
/// </summary>
public sealed class DashboardState
{
    private readonly ISessionManager _sessions;
    private readonly IEnumerable<ICrowChannel> _channels;
    private readonly ISkillRegistry _skills;
    private readonly UsageTracker _usage;
    private readonly MyCrowSoftConfig _config;

    public event Action? OnChange;

    public DashboardState(
        ISessionManager sessions,
        IEnumerable<ICrowChannel> channels,
        ISkillRegistry skills,
        UsageTracker usage,
        MyCrowSoftConfig config)
    {
        _sessions = sessions;
        _channels = channels;
        _skills = skills;
        _usage = usage;
        _config = config;
    }

    public MyCrowSoftConfig Config => _config;

    public IReadOnlyList<ICrowSession> GetSessions() => _sessions.ListSessions();

    public IReadOnlyList<ChannelStatus> GetChannelStatuses() =>
        _channels.Select(c => c.GetStatus()).ToList();

    public IReadOnlyList<ICrowSkill> GetSkills() => _skills.Skills;

    public UsageSummary GetUsage(string sessionId) => _usage.GetSummary(sessionId);

    public IReadOnlyDictionary<string, UsageSummary> GetAllUsage() => _usage.GetAllSummaries();

    public void NotifyStateChanged() => OnChange?.Invoke();
}
