using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Security;

namespace MyCrowSoft.Core.Sandbox;

/// <summary>
/// Docker sandbox — maps to OpenClaw's per-session container isolation.
/// When sandbox mode is enabled (non-main or all), tool invocations from
/// non-trusted sessions run inside ephemeral Docker containers.
/// 
/// Each session gets its own container with:
///   - Isolated filesystem (bind-mounted workspace readonly)
///   - No network by default (unless explicitly allowed)
///   - CPU/memory limits
///   - Auto-cleanup on session end
/// 
/// This prevents untrusted users (e.g., group chat participants) from
/// accessing the host filesystem or running dangerous commands.
/// </summary>
public sealed class DockerSandbox : IAsyncDisposable
{
    private readonly SandboxConfig _config;
    private readonly ILogger<DockerSandbox> _logger;
    private readonly Dictionary<string, SandboxContainer> _containers = new();
    private readonly SemaphoreSlim _lock = new(1, 1);

    public DockerSandbox(SandboxConfig config, ILogger<DockerSandbox> logger)
    {
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Check if a session should be sandboxed based on config.
    /// </summary>
    public bool ShouldSandbox(string sessionId, bool isMainSession)
    {
        return _config.Mode switch
        {
            SandboxMode.None => false,
            SandboxMode.NonMain => !isMainSession,
            SandboxMode.All => true,
            _ => false,
        };
    }

    /// <summary>
    /// Get or create a sandbox container for a session.
    /// </summary>
    public async Task<SandboxContainer> GetOrCreateAsync(string sessionId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_containers.TryGetValue(sessionId, out var existing) && existing.IsRunning)
                return existing;

            var containerName = $"mycrowsoft-sandbox-{sessionId[..Math.Min(12, sessionId.Length)]}";
            _logger.LogInformation("[Sandbox] Creating container for session {Id}", sessionId);

            // Build docker run command
            var args = new StringBuilder();
            args.Append($"run -d --name {containerName}");

            // Resource limits
            args.Append($" --memory={_config.MemoryLimitMb}m");
            args.Append($" --cpus={_config.CpuLimit}");
            args.Append($" --pids-limit={_config.PidsLimit}");

            // Network isolation
            if (!_config.AllowNetwork)
                args.Append(" --network=none");

            // Read-only root filesystem
            args.Append(" --read-only");
            args.Append(" --tmpfs /tmp:rw,noexec,nosuid,size=256m");

            // Bind mount workspace (read-only)
            if (_config.WorkspacePath is not null)
                args.Append($" -v {_config.WorkspacePath}:/workspace:ro");

            // Writable output directory
            var outputDir = Path.Combine(Path.GetTempPath(), $"mycrowsoft-sandbox-{sessionId}");
            Directory.CreateDirectory(outputDir);
            args.Append($" -v {outputDir}:/output:rw");

            // Security options
            args.Append(" --security-opt=no-new-privileges");
            args.Append(" --cap-drop=ALL");

            // Image
            args.Append($" {_config.Image ?? "mcr.microsoft.com/dotnet/runtime:9.0"}");

            // Keep alive with tail
            args.Append(" tail -f /dev/null");

            var (exitCode, stdout, stderr) = await RunDockerAsync(args.ToString(), ct);

            if (exitCode != 0)
            {
                _logger.LogError("[Sandbox] Failed to create container: {Error}", stderr);
                throw new InvalidOperationException($"Docker sandbox creation failed: {stderr}");
            }

            var containerId = stdout.Trim();
            var container = new SandboxContainer
            {
                ContainerId = containerId,
                ContainerName = containerName,
                SessionId = sessionId,
                OutputDir = outputDir,
                IsRunning = true,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            _containers[sessionId] = container;
            _logger.LogInformation("[Sandbox] Container {Name} created for session {Id}", containerName, sessionId);

            return container;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Execute a command inside a sandbox container.
    /// </summary>
    public async Task<SandboxExecResult> ExecAsync(
        string sessionId, string command, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        var container = await GetOrCreateAsync(sessionId, ct);

        _logger.LogDebug("[Sandbox] Exec in {Container}: {Command}", container.ContainerName, command);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var escapedCommand = command.Replace("\"", "\\\"");
        var (exitCode, stdout, stderr) = await RunDockerAsync(
            $"exec {container.ContainerId} bash -c \"{escapedCommand}\"", cts.Token);

        return new SandboxExecResult
        {
            ExitCode = exitCode,
            Stdout = stdout,
            Stderr = stderr,
            TimedOut = cts.IsCancellationRequested && !ct.IsCancellationRequested,
        };
    }

    /// <summary>
    /// Write a file into a sandbox container.
    /// </summary>
    public async Task WriteFileAsync(string sessionId, string containerPath, string content, CancellationToken ct = default)
    {
        var container = await GetOrCreateAsync(sessionId, ct);

        // Write to temp file, then docker cp
        var tempFile = Path.GetTempFileName();
        await File.WriteAllTextAsync(tempFile, content, ct);

        try
        {
            await RunDockerAsync($"cp {tempFile} {container.ContainerId}:{containerPath}", ct);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    /// <summary>
    /// Destroy a sandbox container and clean up.
    /// </summary>
    public async Task DestroyAsync(string sessionId, CancellationToken ct = default)
    {
        if (!_containers.TryGetValue(sessionId, out var container))
            return;

        _logger.LogInformation("[Sandbox] Destroying container for session {Id}", sessionId);

        await RunDockerAsync($"rm -f {container.ContainerId}", ct);
        _containers.Remove(sessionId);

        // Clean up output directory
        if (Directory.Exists(container.OutputDir))
        {
            try { Directory.Delete(container.OutputDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunDockerAsync(
        string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("docker", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start docker process");

        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        return (proc.ExitCode, stdout, stderr);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var sessionId in _containers.Keys.ToList())
        {
            await DestroyAsync(sessionId);
        }
        _lock.Dispose();
    }
}

public sealed class SandboxContainer
{
    public required string ContainerId { get; init; }
    public required string ContainerName { get; init; }
    public required string SessionId { get; init; }
    public required string OutputDir { get; init; }
    public bool IsRunning { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public record SandboxExecResult
{
    public int ExitCode { get; init; }
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public bool TimedOut { get; init; }
    public bool Success => ExitCode == 0 && !TimedOut;
}
