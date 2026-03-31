using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Gateway.Tailscale;

/// <summary>
/// Tailscale integration — maps to OpenClaw's Tailscale Serve/Funnel support.
/// Allows exposing the Gateway to:
///   - Tailscale network only (Serve) — accessible from your tailnet
///   - Public internet (Funnel) — accessible from anywhere via a tailscale.ts.net URL
/// 
/// This is useful for:
///   - Receiving webhooks (Gmail Pub/Sub, GitHub, etc.)
///   - Accessing WebChat UI remotely
///   - Channel webhook endpoints
/// </summary>
public sealed class TailscaleManager
{
    private readonly TailscaleConfig _config;
    private readonly ILogger<TailscaleManager> _logger;
    private Process? _serveProcess;

    public bool IsServing { get; private set; }
    public string? PublicUrl { get; private set; }

    public TailscaleManager(TailscaleConfig config, ILogger<TailscaleManager> logger)
    {
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Start Tailscale Serve or Funnel to expose the Gateway.
    /// </summary>
    public async Task StartAsync(int localPort, CancellationToken ct = default)
    {
        if (_config.Mode == TailscaleMode.Off)
        {
            _logger.LogDebug("[Tailscale] Mode is Off, skipping");
            return;
        }

        // Check if Tailscale is available
        if (!await IsTailscaleInstalledAsync(ct))
        {
            _logger.LogWarning("[Tailscale] Tailscale CLI not found. Install from https://tailscale.com/download");
            return;
        }

        // Check if logged in
        var status = await GetStatusAsync(ct);
        if (status is null || !status.Value.TryGetProperty("Self", out _))
        {
            _logger.LogWarning("[Tailscale] Not logged in. Run 'tailscale up' first.");
            return;
        }

        var hostname = status.Value.GetProperty("Self").GetProperty("HostName").GetString();
        var command = _config.Mode switch
        {
            TailscaleMode.Serve => $"serve --bg https+insecure://localhost:{localPort}",
            TailscaleMode.Funnel => $"funnel --bg https+insecure://localhost:{localPort}",
            _ => throw new InvalidOperationException($"Unsupported Tailscale mode: {_config.Mode}"),
        };

        var (exitCode, stdout, stderr) = await RunTailscaleAsync(command, ct);

        if (exitCode == 0)
        {
            IsServing = true;
            PublicUrl = _config.Mode == TailscaleMode.Funnel
                ? $"https://{hostname}.tail-scale.ts.net/"
                : $"https://{hostname}:{localPort}/";

            _logger.LogInformation("[Tailscale] {Mode} active at {Url}",
                _config.Mode, PublicUrl);
        }
        else
        {
            _logger.LogError("[Tailscale] Failed to start {Mode}: {Error}", _config.Mode, stderr);
        }
    }

    /// <summary>Stop Tailscale Serve/Funnel.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!IsServing) return;

        var command = _config.Mode switch
        {
            TailscaleMode.Serve => "serve --remove /",
            TailscaleMode.Funnel => "funnel --remove /",
            _ => "serve --remove /",
        };

        await RunTailscaleAsync(command, ct);
        IsServing = false;
        PublicUrl = null;

        _logger.LogInformation("[Tailscale] Stopped");
    }

    /// <summary>Get Tailscale authentication info for the Gateway.</summary>
    public async Task<TailscaleAuthInfo?> GetAuthInfoAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct);
        if (status is null) return null;

        var self = status.Value.GetProperty("Self");
        return new TailscaleAuthInfo
        {
            HostName = self.GetProperty("HostName").GetString() ?? "",
            TailscaleIP = self.GetProperty("TailscaleIPs").EnumerateArray()
                .FirstOrDefault().GetString() ?? "",
            UserName = status.Value.TryGetProperty("User", out var user)
                ? user.EnumerateObject().FirstOrDefault().Value.GetProperty("LoginName").GetString() ?? ""
                : "",
            IsOnline = self.GetProperty("Online").GetBoolean(),
        };
    }

    private async Task<bool> IsTailscaleInstalledAsync(CancellationToken ct)
    {
        try
        {
            var (exitCode, _, _) = await RunTailscaleAsync("version", ct);
            return exitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<JsonElement?> GetStatusAsync(CancellationToken ct)
    {
        var (exitCode, stdout, _) = await RunTailscaleAsync("status --json", ct);
        if (exitCode != 0) return null;
        return JsonSerializer.Deserialize<JsonElement>(stdout);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunTailscaleAsync(
        string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("tailscale", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start tailscale");

        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        return (proc.ExitCode, stdout, stderr);
    }
}

public record TailscaleAuthInfo
{
    public string HostName { get; init; } = "";
    public string TailscaleIP { get; init; } = "";
    public string UserName { get; init; } = "";
    public bool IsOnline { get; init; }
}

// TailscaleConfig and TailscaleMode are defined in MyCrowSoft.Core.Config
