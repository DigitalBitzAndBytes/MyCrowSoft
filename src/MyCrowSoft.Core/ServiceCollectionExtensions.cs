using Microsoft.Extensions.DependencyInjection;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Memory;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Security;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Core;

/// <summary>
/// DI extension methods — the .NET way to wire up MyCrowSoft.
/// 
/// Usage:
///   builder.Services
///     .AddMyCrowSoft(config => {
///         config.Model = "anthropic/claude-opus-4-5";
///         config.Memory = new SqliteMemoryConfig("crow.db");
///     })
///     .AddChannel&lt;TelegramChannel&gt;()
///     .AddChannel&lt;DiscordChannel&gt;()
///     .AddSkill&lt;GmailSkill&gt;()
///     .AddSkill&lt;CalendarSkill&gt;()
///     .AddSkill&lt;BrowserSkill&gt;()
///     .AddHeartbeat("0 8 * * *", "Morning briefing");
/// </summary>
public static class ServiceCollectionExtensions
{
    public static MyCrowSoftBuilder AddMyCrowSoft(
        this IServiceCollection services,
        Action<MyCrowSoftConfig>? configure = null)
    {
        var config = new MyCrowSoftConfig();
        configure?.Invoke(config);

        services.AddSingleton(config);
        services.AddSingleton<ISessionManager, SessionManager>();
        services.AddSingleton<ICrowSecurity, CrowSecurity>();
        services.AddSingleton<ISkillRegistry, SkillRegistry>();
        services.AddSingleton<UsageTracker>();

        // Register memory
        services.AddSingleton<ICrowMemory>(sp =>
            new SqliteMemory(Path.Combine(config.Home, "crow.db")));

        return new MyCrowSoftBuilder(services, config);
    }
}

public sealed class MyCrowSoftBuilder
{
    private readonly IServiceCollection _services;
    private readonly MyCrowSoftConfig _config;

    internal MyCrowSoftBuilder(IServiceCollection services, MyCrowSoftConfig config)
    {
        _services = services;
        _config = config;
    }

    /// <summary>Register a messaging channel.</summary>
    public MyCrowSoftBuilder AddChannel<TChannel>() where TChannel : class, ICrowChannel
    {
        _services.AddSingleton<ICrowChannel, TChannel>();
        return this;
    }

    /// <summary>Register a messaging channel with configuration.</summary>
    public MyCrowSoftBuilder AddChannel<TChannel>(Action<ChannelConfig> configure)
        where TChannel : class, ICrowChannel
    {
        _services.AddSingleton<ICrowChannel, TChannel>();
        return this;
    }

    /// <summary>Register a skill.</summary>
    public MyCrowSoftBuilder AddSkill<TSkill>() where TSkill : class, ICrowSkill
    {
        _services.AddSingleton<ICrowSkill, TSkill>();
        return this;
    }

    /// <summary>Register a skill instance.</summary>
    public MyCrowSoftBuilder AddSkill(ICrowSkill skill)
    {
        _services.AddSingleton(skill);
        return this;
    }

    /// <summary>Register a model provider.</summary>
    public MyCrowSoftBuilder AddModelProvider<TProvider>() where TProvider : class, IModelProvider
    {
        _services.AddSingleton<IModelProvider, TProvider>();
        return this;
    }

    /// <summary>Register a cron heartbeat (maps to OpenClaw's cron + wakeups).</summary>
    public MyCrowSoftBuilder AddHeartbeat(string cronExpression, string description)
    {
        _services.AddSingleton(new HeartbeatConfig
        {
            CronExpression = cronExpression,
            Description = description,
        });
        return this;
    }

    /// <summary>Register a webhook handler.</summary>
    public MyCrowSoftBuilder AddWebhook(string path, Func<string, Task<string>> handler)
    {
        _services.AddSingleton(new WebhookConfig { Path = path, Handler = handler });
        return this;
    }
}

public record HeartbeatConfig
{
    public required string CronExpression { get; init; }
    public required string Description { get; init; }
    public string? AgentId { get; init; }
}

public record WebhookConfig
{
    public required string Path { get; init; }
    public required Func<string, Task<string>> Handler { get; init; }
}

/// <summary>
/// Default skill registry implementation.
/// </summary>
internal sealed class SkillRegistry : ISkillRegistry
{
    private readonly Dictionary<string, ICrowSkill> _skills = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ICrowSkill> Skills => _skills.Values.ToList();

    public void Register(ICrowSkill skill)
    {
        _skills[skill.Name] = skill;
    }

    public bool Unregister(string name) => _skills.Remove(name);

    public ICrowSkill? Get(string name) =>
        _skills.GetValueOrDefault(name);

    public Task<ICrowSkill> InstallFromHubAsync(string skillId, CancellationToken ct = default)
    {
        // Real impl would download from CrowHub registry
        throw new NotImplementedException("CrowHub integration coming soon");
    }

    public Task LoadWorkspaceSkillsAsync(string workspacePath, CancellationToken ct = default)
    {
        // Real impl would scan workspace/skills/ for SKILL.md + handler.cs files
        var skillsDir = Path.Combine(workspacePath, "skills");
        if (!Directory.Exists(skillsDir)) return Task.CompletedTask;

        foreach (var dir in Directory.GetDirectories(skillsDir))
        {
            var skillMd = Path.Combine(dir, "SKILL.md");
            if (File.Exists(skillMd))
            {
                // Would compile and register the skill dynamically
            }
        }
        return Task.CompletedTask;
    }
}
