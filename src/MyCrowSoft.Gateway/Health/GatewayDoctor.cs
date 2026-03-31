using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Security;

namespace MyCrowSoft.Gateway.Health;

/// <summary>
/// Health check / doctor — maps to OpenClaw's `openclaw doctor` command.
/// Surfaces risky configs, misconfigured DM policies, and connectivity issues.
/// </summary>
public sealed class GatewayDoctor
{
    private readonly MyCrowSoftConfig _config;
    private readonly IEnumerable<ICrowChannel> _channels;

    public GatewayDoctor(MyCrowSoftConfig config, IEnumerable<ICrowChannel> channels)
    {
        _config = config;
        _channels = channels;
    }

    public Task<DoctorReport> DiagnoseAsync(CancellationToken ct = default)
    {
        var checks = new List<DoctorCheck>();

        // Check home directory
        checks.Add(new DoctorCheck
        {
            Name = "Home directory",
            Status = Directory.Exists(_config.Home) ? CheckStatus.Pass : CheckStatus.Fail,
            Details = _config.Home,
        });

        // Check workspace
        checks.Add(new DoctorCheck
        {
            Name = "Workspace directory",
            Status = Directory.Exists(_config.Workspace) ? CheckStatus.Pass : CheckStatus.Warn,
            Details = _config.Workspace,
        });

        // Check DM policies
        if (_config.Channels.Telegram is not null)
        {
            checks.Add(CheckDmPolicy("Telegram", _config.Channels.Telegram));
        }
        if (_config.Channels.Discord is not null)
        {
            checks.Add(CheckDmPolicy("Discord", _config.Channels.Discord));
        }
        if (_config.Channels.WhatsApp is not null)
        {
            checks.Add(CheckDmPolicy("WhatsApp", _config.Channels.WhatsApp));
        }

        // Check channel connectivity
        foreach (var channel in _channels)
        {
            var status = channel.GetStatus();
            checks.Add(new DoctorCheck
            {
                Name = $"Channel: {channel.DisplayName}",
                Status = status.IsConnected ? CheckStatus.Pass : CheckStatus.Fail,
                Details = status.Error ?? "Connected",
            });
        }

        // Check sandbox config
        if (_config.Sandbox.Mode == SandboxMode.None)
        {
            checks.Add(new DoctorCheck
            {
                Name = "Sandbox mode",
                Status = CheckStatus.Warn,
                Details = "Sandbox is disabled. Non-main sessions have full host access.",
            });
        }

        return Task.FromResult(new DoctorReport { Checks = checks });
    }

    private static DoctorCheck CheckDmPolicy(string channel, ChannelConfig config)
    {
        if (config.DmPolicy == DmPolicy.Open && config.AllowFrom.Contains("*"))
        {
            return new DoctorCheck
            {
                Name = $"{channel} DM policy",
                Status = CheckStatus.Warn,
                Details = "DM policy is 'open' with wildcard allowlist. Anyone can message the bot.",
            };
        }

        return new DoctorCheck
        {
            Name = $"{channel} DM policy",
            Status = CheckStatus.Pass,
            Details = $"Policy: {config.DmPolicy}",
        };
    }
}

public record DoctorReport
{
    public required IReadOnlyList<DoctorCheck> Checks { get; init; }
    public bool AllPassed => Checks.All(c => c.Status == CheckStatus.Pass);
    public int FailCount => Checks.Count(c => c.Status == CheckStatus.Fail);
    public int WarnCount => Checks.Count(c => c.Status == CheckStatus.Warn);
}

public record DoctorCheck
{
    public required string Name { get; init; }
    public required CheckStatus Status { get; init; }
    public string? Details { get; init; }
}

public enum CheckStatus { Pass, Warn, Fail }
