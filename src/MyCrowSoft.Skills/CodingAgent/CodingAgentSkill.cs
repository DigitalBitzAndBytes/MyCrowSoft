using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.CodingAgent;

/// <summary>
/// Coding Agent skill — maps to OpenClaw's coding-agent skill.
/// An autonomous coding sub-agent that can plan, implement, and verify code changes.
///
/// The coding agent operates in a loop:
///   1. Understand the task (read relevant files, explore the project)
///   2. Plan changes
///   3. Implement (write/edit files)
///   4. Verify (run build, tests, lint)
///   5. Iterate if errors remain
///
/// Actions:
///   - plan          — Analyze task and produce a step-by-step plan
///   - explore       — List files/directories in the workspace
///   - read          — Read a file (with optional line range)
///   - write         — Write content to a file
///   - edit          — Find-and-replace within a file
///   - bash          — Execute a shell command (build, test, lint, git)
///   - search        — Grep/ripgrep for patterns across the workspace
///   - done          — Signal that the task is complete with a summary
///
/// This skill is designed to be invoked by the main agent when the user
/// requests code changes. The main agent delegates to the coding agent
/// with a task description, and the coding agent drives the implementation.
/// </summary>
public sealed class CodingAgentSkill : CrowSkillBase
{
    private readonly ILogger<CodingAgentSkill>? _logger;
    private readonly string _workspacePath;
    private readonly int _commandTimeoutSeconds;

    public override string Name => "coding_agent";
    public override string Description =>
        "Autonomous coding sub-agent — reads, writes, edits files, runs builds/tests, and iterates until the task is complete. " +
        "Delegate coding tasks to this agent with a clear description of what needs to be done.";
    public override string Category => "development";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["plan", "explore", "read", "write", "edit", "bash", "search", "done"],
                "description": "Coding agent action"
            },
            "task": { "type": "string", "description": "Task description (for plan action)" },
            "path": { "type": "string", "description": "File or directory path" },
            "content": { "type": "string", "description": "File content to write" },
            "oldText": { "type": "string", "description": "Text to find (for edit action)" },
            "newText": { "type": "string", "description": "Replacement text (for edit action)" },
            "command": { "type": "string", "description": "Shell command to execute" },
            "pattern": { "type": "string", "description": "Search pattern (regex)" },
            "startLine": { "type": "integer", "description": "Start line for read (1-based)" },
            "endLine": { "type": "integer", "description": "End line for read" },
            "summary": { "type": "string", "description": "Summary of changes made (for done action)" },
            "timeout": { "type": "integer", "description": "Command timeout in seconds" }
        },
        "required": ["action"]
    }
    """;

    public CodingAgentSkill(string? workspacePath = null, ILogger<CodingAgentSkill>? logger = null,
        int commandTimeoutSeconds = 60)
    {
        _workspacePath = workspacePath
            ?? Path.Combine(
                Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft"),
                "workspace");
        _logger = logger;
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()!;

            return action switch
            {
                "plan" => Plan(root),
                "explore" => Explore(root),
                "read" => await ReadFileAsync(root, ct),
                "write" => await WriteFileAsync(root, ct),
                "edit" => await EditFileAsync(root, ct),
                "bash" => await BashAsync(root, ct),
                "search" => await SearchAsync(root, ct),
                "done" => Done(root),
                _ => Fail($"Unknown coding agent action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }

    // ?? Plan ???????????????????????????????????????????????

    private SkillResult Plan(JsonElement root)
    {
        var task = GetOptional(root, "task") ?? "No task description provided";
        _logger?.LogInformation("[CodingAgent] Planning task: {Task}", task);

        return Ok($"""
            Task received: {task}

            I'll work through this systematically:
            1. Explore the workspace structure to understand the project
            2. Read relevant files to understand existing code
            3. Plan the specific changes needed
            4. Implement changes (write/edit files)
            5. Run build and tests to verify
            6. Iterate if there are errors

            Use the explore, read, write, edit, bash, and search actions to proceed.
            Call done when the task is complete.
            """);
    }

    // ?? Explore ????????????????????????????????????????????

    private SkillResult Explore(JsonElement root)
    {
        var path = ResolvePath(GetOptional(root, "path") ?? ".");

        if (!Directory.Exists(path))
            return Fail($"Directory not found: {path}");

        var sb = new StringBuilder();
        sb.AppendLine($"Contents of {path}:");

        var dirs = Directory.GetDirectories(path)
            .Select(Path.GetFileName)
            .Where(d => d is not (".git" or "node_modules" or "bin" or "obj" or ".vs"))
            .Order();

        foreach (var dir in dirs)
            sb.AppendLine($"  ?? {dir}/");

        var files = Directory.GetFiles(path)
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name);

        foreach (var file in files)
            sb.AppendLine($"  ?? {file.Name} ({FormatSize(file.Length)})");

        return Ok(sb.ToString());
    }

    // ?? Read ???????????????????????????????????????????????

    private async Task<SkillResult> ReadFileAsync(JsonElement root, CancellationToken ct)
    {
        var path = ResolvePath(root.GetProperty("path").GetString()!);

        if (!File.Exists(path))
            return Fail($"File not found: {path}");

        var lines = await File.ReadAllLinesAsync(path, ct);

        var startLine = root.TryGetProperty("startLine", out var sl) ? sl.GetInt32() : 1;
        var endLine = root.TryGetProperty("endLine", out var el) ? el.GetInt32() : lines.Length;

        startLine = Math.Max(1, startLine);
        endLine = Math.Min(lines.Length, endLine);

        var sb = new StringBuilder();
        sb.AppendLine($"File: {path} ({lines.Length} lines total, showing {startLine}-{endLine}):");

        for (var i = startLine - 1; i < endLine; i++)
            sb.AppendLine($"{i + 1,5}: {lines[i]}");

        return Ok(sb.ToString());
    }

    // ?? Write ??????????????????????????????????????????????

    private async Task<SkillResult> WriteFileAsync(JsonElement root, CancellationToken ct)
    {
        var path = ResolvePath(root.GetProperty("path").GetString()!);
        var content = root.GetProperty("content").GetString()!;

        var dir = Path.GetDirectoryName(path);
        if (dir is not null)
            Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(path, content, ct);
        _logger?.LogInformation("[CodingAgent] Wrote file: {Path} ({Len} chars)", path, content.Length);

        return Ok($"File written: {path} ({content.Length} chars)");
    }

    // ?? Edit ???????????????????????????????????????????????

    private async Task<SkillResult> EditFileAsync(JsonElement root, CancellationToken ct)
    {
        var path = ResolvePath(root.GetProperty("path").GetString()!);
        var oldText = root.GetProperty("oldText").GetString()!;
        var newText = root.GetProperty("newText").GetString()!;

        if (!File.Exists(path))
            return Fail($"File not found: {path}");

        var content = await File.ReadAllTextAsync(path, ct);
        var count = CountOccurrences(content, oldText);

        if (count == 0)
            return Fail($"Text not found in {path}. The oldText must match exactly (including whitespace).");
        if (count > 1)
            return Fail($"Found {count} occurrences in {path}. Include more context to make the match unique.");

        var updated = content.Replace(oldText, newText);
        await File.WriteAllTextAsync(path, updated, ct);
        _logger?.LogInformation("[CodingAgent] Edited file: {Path}", path);

        return Ok($"File edited: {path} (1 replacement made)");
    }

    // ?? Bash ???????????????????????????????????????????????

    private async Task<SkillResult> BashAsync(JsonElement root, CancellationToken ct)
    {
        var command = root.GetProperty("command").GetString()!;
        var timeout = root.TryGetProperty("timeout", out var t) ? t.GetInt32() : _commandTimeoutSeconds;

        _logger?.LogInformation("[CodingAgent] Executing: {Command}", command);

        var isWindows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "cmd.exe" : "/bin/bash",
            Arguments = isWindows ? $"/c {command}" : $"-c {command}",
            WorkingDirectory = _workspacePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start process");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeout));

        var stdout = await process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = await process.StandardError.ReadToEndAsync(cts.Token);

        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            return Fail($"Command timed out after {timeout}s.\nPartial stdout:\n{Truncate(stdout, 2000)}");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Exit code: {process.ExitCode}");

        if (!string.IsNullOrWhiteSpace(stdout))
            sb.AppendLine($"stdout:\n{Truncate(stdout, 4000)}");
        if (!string.IsNullOrWhiteSpace(stderr))
            sb.AppendLine($"stderr:\n{Truncate(stderr, 2000)}");

        return process.ExitCode == 0
            ? Ok(sb.ToString())
            : new SkillResult { Output = sb.ToString(), Success = false };
    }

    // ?? Search ?????????????????????????????????????????????

    private async Task<SkillResult> SearchAsync(JsonElement root, CancellationToken ct)
    {
        var pattern = root.GetProperty("pattern").GetString()!;
        var searchPath = ResolvePath(GetOptional(root, "path") ?? ".");

        // Try ripgrep first, fall back to grep / findstr
        string command;
        if (await CommandExistsAsync("rg", ct))
            command = $"rg --max-count=20 --line-number --no-heading \"{pattern}\" \"{searchPath}\"";
        else if (!OperatingSystem.IsWindows())
            command = $"grep -rn --max-count=20 \"{pattern}\" \"{searchPath}\"";
        else
            command = $"findstr /s /n \"{pattern}\" \"{searchPath}\\*\"";

        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash",
            Arguments = OperatingSystem.IsWindows() ? $"/c {command}" : $"-c {command}",
            WorkingDirectory = _workspacePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start search process");

        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return string.IsNullOrWhiteSpace(output)
            ? Ok($"No matches found for pattern: {pattern}")
            : Ok($"Search results for '{pattern}':\n{Truncate(output, 4000)}");
    }

    // ?? Done ???????????????????????????????????????????????

    private SkillResult Done(JsonElement root)
    {
        var summary = GetOptional(root, "summary") ?? "Task completed.";
        _logger?.LogInformation("[CodingAgent] Task completed: {Summary}", summary);
        return Ok($"? Coding task complete.\n\n{summary}");
    }

    // ?? Helpers ????????????????????????????????????????????

    private string ResolvePath(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            return relativePath;
        return Path.GetFullPath(Path.Combine(_workspacePath, relativePath));
    }

    private static string? GetOptional(JsonElement root, string property) =>
        root.TryGetProperty(property, out var val) ? val.GetString() : null;

    private static int CountOccurrences(string text, string search)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(search, idx, StringComparison.Ordinal)) != -1)
        {
            count++;
            idx += search.Length;
        }
        return count;
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..maxLen] + "\n... (truncated)";

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):F1} MB",
    };

    private static async Task<bool> CommandExistsAsync(string command, CancellationToken ct)
    {
        try
        {
            var which = OperatingSystem.IsWindows() ? "where" : "which";
            var psi = new ProcessStartInfo(which, command)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
