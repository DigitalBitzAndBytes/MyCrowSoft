using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Security;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Tools.Process;

/// <summary>
/// Real bash execution tool with permission checks, timeouts, and output capture.
/// Maps to OpenClaw's bash tool with sandbox awareness.
/// </summary>
public sealed class BashExecutor : CrowSkillBase
{
    private readonly ICrowPermission? _permissions;
    private readonly ILogger<BashExecutor> _logger;
    private readonly int _defaultTimeoutSeconds;

    public override string Name => "bash";
    public override string Description => "Execute a shell command and return stdout, stderr, and exit code.";
    public override string Category => "system";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "command": { "type": "string", "description": "Shell command to execute" },
            "timeout": { "type": "integer", "description": "Timeout in seconds (default: 30)" },
            "workingDirectory": { "type": "string", "description": "Working directory (optional)" }
        },
        "required": ["command"]
    }
    """;

    public BashExecutor(ILogger<BashExecutor> logger, ICrowPermission? permissions = null, int defaultTimeoutSeconds = 30)
    {
        _logger = logger;
        _permissions = permissions;
        _defaultTimeoutSeconds = defaultTimeoutSeconds;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        // Parse input
        string command;
        int timeout;
        string? workDir = null;

        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            command = doc.RootElement.GetProperty("command").GetString()
                ?? throw new ArgumentException("Missing command");
            timeout = doc.RootElement.TryGetProperty("timeout", out var t) ? t.GetInt32() : _defaultTimeoutSeconds;
            if (doc.RootElement.TryGetProperty("workingDirectory", out var wd))
                workDir = wd.GetString();
        }
        catch (JsonException)
        {
            // Allow plain string input
            command = context.Input.Trim('"');
            timeout = _defaultTimeoutSeconds;
        }

        // Permission check
        if (_permissions is not null && !_permissions.IsBashAllowed(context.Session))
        {
            return Fail("Bash execution is not permitted in this session. Use /elevated on to enable.");
        }

        _logger.LogInformation("[Bash] Executing: {Command}", command);

        try
        {
            var isWindows = OperatingSystem.IsWindows();
            var psi = new ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "/bin/bash",
                Arguments = isWindows ? $"/c {command}" : $"-c {command}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workDir ?? Environment.CurrentDirectory,
            };

            using var process = new System.Diagnostics.Process { StartInfo = psi };

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeout));

            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return Fail($"Command timed out after {timeout}s");
            }

            var output = new StringBuilder();
            if (stdout.Length > 0) output.AppendLine(stdout.ToString().TrimEnd());
            if (stderr.Length > 0) output.AppendLine($"[stderr]\n{stderr.ToString().TrimEnd()}");
            output.AppendLine($"[exit code: {process.ExitCode}]");

            _logger.LogDebug("[Bash] Exit code: {Code}, stdout: {Len} chars",
                process.ExitCode, stdout.Length);

            return new SkillResult
            {
                Output = output.ToString(),
                Success = process.ExitCode == 0,
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Bash] Execution failed");
            return Fail($"Execution failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Real file read tool with path validation and permission checks.
/// </summary>
public sealed class FileReadExecutor : CrowSkillBase
{
    private readonly ICrowPermission? _permissions;

    public override string Name => "read";
    public override string Description => "Read file contents from the filesystem.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "File path to read" },
            "startLine": { "type": "integer", "description": "Start line (1-based)" },
            "endLine": { "type": "integer", "description": "End line (inclusive)" }
        },
        "required": ["path"]
    }
    """;

    public FileReadExecutor(ICrowPermission? permissions = null) => _permissions = permissions;

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        string path;
        int? startLine = null, endLine = null;

        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            path = doc.RootElement.GetProperty("path").GetString()!;
            if (doc.RootElement.TryGetProperty("startLine", out var sl)) startLine = sl.GetInt32();
            if (doc.RootElement.TryGetProperty("endLine", out var el)) endLine = el.GetInt32();
        }
        catch (JsonException)
        {
            path = context.Input.Trim('"');
        }

        // Permission check
        if (_permissions is not null && !_permissions.IsFileAccessAllowed(path, FileAccessMode.Read, context.Session))
            return Fail($"Read access denied for: {path}");

        // Resolve path
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
            return Fail($"File not found: {path}");

        try
        {
            if (startLine.HasValue || endLine.HasValue)
            {
                var lines = await File.ReadAllLinesAsync(path, ct);
                var start = Math.Max(0, (startLine ?? 1) - 1);
                var end = Math.Min(lines.Length, endLine ?? lines.Length);
                var selected = lines.Skip(start).Take(end - start);

                var numbered = selected.Select((line, i) => $"{start + i + 1,5} | {line}");
                return Ok(string.Join("\n", numbered));
            }

            var content = await File.ReadAllTextAsync(path, ct);

            // Truncate very large files
            if (content.Length > 100_000)
            {
                content = content[..50_000] + $"\n\n... [truncated, {content.Length} total chars] ...\n\n" + content[^5_000..];
            }

            return Ok(content);
        }
        catch (Exception ex)
        {
            return Fail($"Error reading file: {ex.Message}");
        }
    }
}

/// <summary>
/// Real file write tool.
/// </summary>
public sealed class FileWriteExecutor : CrowSkillBase
{
    private readonly ICrowPermission? _permissions;

    public override string Name => "write";
    public override string Description => "Write content to a file.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "File path" },
            "content": { "type": "string", "description": "Content to write" },
            "append": { "type": "boolean", "description": "Append mode (default: overwrite)" }
        },
        "required": ["path", "content"]
    }
    """;

    public FileWriteExecutor(ICrowPermission? permissions = null) => _permissions = permissions;

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var path = Path.GetFullPath(doc.RootElement.GetProperty("path").GetString()!);
            var content = doc.RootElement.GetProperty("content").GetString()!;
            var append = doc.RootElement.TryGetProperty("append", out var a) && a.GetBoolean();

            if (_permissions is not null && !_permissions.IsFileAccessAllowed(path, FileAccessMode.Write, context.Session))
                return Fail($"Write access denied for: {path}");

            // Ensure directory exists
            var dir = Path.GetDirectoryName(path);
            if (dir is not null) Directory.CreateDirectory(dir);

            if (append)
                await File.AppendAllTextAsync(path, content, ct);
            else
                await File.WriteAllTextAsync(path, content, ct);

            var info = new FileInfo(path);
            return Ok($"Wrote {info.Length} bytes to {path}");
        }
        catch (Exception ex)
        {
            return Fail($"Error writing file: {ex.Message}");
        }
    }
}

/// <summary>
/// Real file edit tool — find and replace within files.
/// </summary>
public sealed class FileEditExecutor : CrowSkillBase
{
    public override string Name => "edit";
    public override string Description => "Edit a file by replacing a unique string with new content.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "File path" },
            "oldText": { "type": "string", "description": "Exact text to find (must be unique in file)" },
            "newText": { "type": "string", "description": "Replacement text" }
        },
        "required": ["path", "oldText", "newText"]
    }
    """;

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var path = Path.GetFullPath(doc.RootElement.GetProperty("path").GetString()!);
            var oldText = doc.RootElement.GetProperty("oldText").GetString()!;
            var newText = doc.RootElement.GetProperty("newText").GetString()!;

            if (!File.Exists(path)) return Fail($"File not found: {path}");

            var content = await File.ReadAllTextAsync(path, ct);
            var count = CountOccurrences(content, oldText);

            if (count == 0) return Fail("Old text not found in file");
            if (count > 1) return Fail($"Old text found {count} times — must be unique. Add more context.");

            content = content.Replace(oldText, newText);
            await File.WriteAllTextAsync(path, content, ct);

            return Ok($"Edited {path}: replaced {oldText.Length} chars with {newText.Length} chars");
        }
        catch (Exception ex)
        {
            return Fail($"Error editing file: {ex.Message}");
        }
    }

    private static int CountOccurrences(string text, string search)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(search, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += search.Length;
        }
        return count;
    }
}
