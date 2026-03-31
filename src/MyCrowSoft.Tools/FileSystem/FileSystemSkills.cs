using System.Text.Json;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Tools.FileSystem;

/// <summary>
/// File read tool — maps to OpenClaw's "read" tool.
/// </summary>
public sealed class FileReadSkill : CrowSkillBase
{
    public override string Name => "read";
    public override string Description => "Read the contents of a file from the local filesystem.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "Absolute or relative file path" },
            "startLine": { "type": "integer", "description": "Start line (1-based, optional)" },
            "endLine": { "type": "integer", "description": "End line (optional)" }
        },
        "required": ["path"]
    }
    """;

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
/// File write tool — maps to OpenClaw's "write" tool.
/// </summary>
public sealed class FileWriteSkill : CrowSkillBase
{
    public override string Name => "write";
    public override string Description => "Write content to a file on the local filesystem.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "File path to write to" },
            "content": { "type": "string", "description": "Content to write" },
            "append": { "type": "boolean", "description": "Append instead of overwrite" }
        },
        "required": ["path", "content"]
    }
    """;

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var path = Path.GetFullPath(doc.RootElement.GetProperty("path").GetString()!);
            var content = doc.RootElement.GetProperty("content").GetString()!;
            var append = doc.RootElement.TryGetProperty("append", out var a) && a.GetBoolean();

            var dir = Path.GetDirectoryName(path);
            if (dir is not null) Directory.CreateDirectory(dir);

            if (append)
                await File.AppendAllTextAsync(path, content, ct);
            else
                await File.WriteAllTextAsync(path, content, ct);

            var info = new FileInfo(path);
            return Ok($"Wrote {info.Length} bytes to {path}");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
        catch (Exception ex)
        {
            return Fail($"Error writing file: {ex.Message}");
        }
    }
}

/// <summary>
/// File edit tool — maps to OpenClaw's "edit" tool.
/// Supports find-and-replace within files.
/// </summary>
public sealed class FileEditSkill : CrowSkillBase
{
    public override string Name => "edit";
    public override string Description => "Edit a file by finding and replacing text.";
    public override string Category => "filesystem";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "path": { "type": "string", "description": "File path to edit" },
            "oldText": { "type": "string", "description": "Text to find (must be unique)" },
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

            if (!File.Exists(path))
                return Fail($"File not found: {path}");

            var content = await File.ReadAllTextAsync(path, ct);
            var count = CountOccurrences(content, oldText);

            if (count == 0) return Fail("Old text not found in file.");
            if (count > 1) return Fail($"Old text found {count} times — must be unique. Add more context.");

            content = content.Replace(oldText, newText);
            await File.WriteAllTextAsync(path, content, ct);

            return Ok($"Edited {path}: replaced {oldText.Length} chars with {newText.Length} chars.");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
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
