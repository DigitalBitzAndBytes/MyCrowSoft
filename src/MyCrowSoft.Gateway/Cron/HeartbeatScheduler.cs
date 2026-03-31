using Microsoft.Extensions.Logging;
using MyCrowSoft.Core;
using MyCrowSoft.Core.Agents;
using Quartz;

namespace MyCrowSoft.Gateway.Cron;

/// <summary>
/// Heartbeat/cron system — maps to OpenClaw's cron + wakeups.
/// Uses Quartz.NET for scheduling. Supports cron expressions for
/// morning briefings, inbox summaries, proactive check-ins, etc.
/// </summary>
public sealed class HeartbeatScheduler
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IEnumerable<HeartbeatConfig> _heartbeats;
    private readonly ILogger<HeartbeatScheduler> _logger;
    private IScheduler? _scheduler;

    public HeartbeatScheduler(
        ISchedulerFactory schedulerFactory,
        IEnumerable<HeartbeatConfig> heartbeats,
        ILogger<HeartbeatScheduler> logger)
    {
        _schedulerFactory = schedulerFactory;
        _heartbeats = heartbeats;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        _scheduler = await _schedulerFactory.GetScheduler(ct);

        foreach (var hb in _heartbeats)
        {
            var job = JobBuilder.Create<HeartbeatJob>()
                .WithIdentity($"heartbeat-{hb.Description.Replace(' ', '-').ToLower()}")
                .UsingJobData("description", hb.Description)
                .UsingJobData("agentId", hb.AgentId ?? "default")
                .Build();

            var trigger = TriggerBuilder.Create()
                .WithCronSchedule(hb.CronExpression)
                .Build();

            await _scheduler.ScheduleJob(job, trigger, ct);
            _logger.LogInformation("Scheduled heartbeat: {Desc} [{Cron}]", hb.Description, hb.CronExpression);
        }

        await _scheduler.Start(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_scheduler is not null)
            await _scheduler.Shutdown(ct);
    }
}

/// <summary>
/// A single heartbeat job execution.
/// Sends a proactive message to the agent to trigger a check-in.
/// </summary>
public sealed class HeartbeatJob : IJob
{
    private readonly ICrowAgent _agent;
    private readonly ILogger<HeartbeatJob> _logger;

    public HeartbeatJob(ICrowAgent agent, ILogger<HeartbeatJob> logger)
    {
        _agent = agent;
        _logger = logger;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var description = context.MergedJobDataMap.GetString("description") ?? "Heartbeat";
        _logger.LogInformation("🐦‍⬛ Heartbeat firing: {Description}", description);

        var message = new CrowMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ConversationId = "heartbeat",
            SenderId = "system",
            Channel = "cron",
            Content = $"[Heartbeat] {description}. Check in with the user — provide a briefing, reminders, or proactive updates.",
        };

        await _agent.ProcessAsync(message, context.CancellationToken);
    }
}
