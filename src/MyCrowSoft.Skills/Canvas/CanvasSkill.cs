using System.Text.Json;
using MyCrowSoft.Core.Canvas;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Canvas;

/// <summary>
/// Canvas skill — maps to OpenClaw's A2UI (Agent-to-User Interface) and Canvas tools.
/// Lets the agent create, update, list, and delete visual artifacts:
///   - Markdown documents, code snippets, HTML pages
///   - Charts (Mermaid), SVGs, tables
///   - Interactive forms
///
/// Actions:
///   - create  — Create a new canvas artifact
///   - update  — Update an existing artifact's content
///   - list    — List all current artifacts
///   - get     — Get a specific artifact by ID
///   - delete  — Delete an artifact
/// </summary>
public sealed class CanvasSkill : CrowSkillBase
{
    private readonly ICrowCanvas _canvas;

    public override string Name => "canvas";
    public override string Description =>
        "Create and manage visual artifacts (documents, code, charts, HTML) pushed to the user's Canvas surface.";
    public override string Category => "ui";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["create", "update", "list", "get", "delete"],
                "description": "Canvas action"
            },
            "type": {
                "type": "string",
                "enum": ["Markdown", "Code", "Html", "Chart", "Form", "Image", "Table", "Mermaid", "Svg"],
                "description": "Artifact type (for create)"
            },
            "title": { "type": "string", "description": "Artifact title" },
            "content": { "type": "string", "description": "Artifact content" },
            "language": { "type": "string", "description": "Code language (for Code type, e.g., 'csharp', 'python')" },
            "artifactId": { "type": "string", "description": "Artifact ID (for update/get/delete)" }
        },
        "required": ["action"]
    }
    """;

    public CanvasSkill(ICrowCanvas canvas)
    {
        _canvas = canvas;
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
                "create" => await CreateAsync(root, ct),
                "update" => await UpdateAsync(root, ct),
                "list" => ListArtifacts(),
                "get" => GetArtifact(root),
                "delete" => await DeleteAsync(root, ct),
                _ => Fail($"Unknown canvas action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }

    private async Task<SkillResult> CreateAsync(JsonElement root, CancellationToken ct)
    {
        var typeStr = root.GetProperty("type").GetString()!;
        if (!Enum.TryParse<ArtifactType>(typeStr, ignoreCase: true, out var type))
            return Fail($"Invalid artifact type: {typeStr}");

        var title = root.GetProperty("title").GetString()!;
        var content = root.GetProperty("content").GetString()!;
        var language = root.TryGetProperty("language", out var l) ? l.GetString() : null;

        var artifact = await _canvas.CreateArtifactAsync(type, title, content, language, ct);
        return Ok($"Canvas artifact created: [{artifact.Id}] {artifact.Title} ({artifact.Type})");
    }

    private async Task<SkillResult> UpdateAsync(JsonElement root, CancellationToken ct)
    {
        var id = root.GetProperty("artifactId").GetString()!;
        var content = root.GetProperty("content").GetString()!;
        var title = root.TryGetProperty("title", out var t) ? t.GetString() : null;

        var artifact = await _canvas.UpdateArtifactAsync(id, content, title, ct);
        return Ok($"Canvas artifact updated: [{artifact.Id}] {artifact.Title} (v{artifact.Version})");
    }

    private SkillResult ListArtifacts()
    {
        var artifacts = _canvas.Artifacts;
        if (artifacts.Count == 0)
            return Ok("No canvas artifacts.");

        var lines = artifacts.Select(a =>
            $"- [{a.Id}] **{a.Title}** ({a.Type}{(a.Language is not null ? $"/{a.Language}" : "")}, v{a.Version})");
        return Ok($"Canvas artifacts ({artifacts.Count}):\n{string.Join('\n', lines)}");
    }

    private SkillResult GetArtifact(JsonElement root)
    {
        var id = root.GetProperty("artifactId").GetString()!;
        var artifact = _canvas.GetArtifact(id);
        if (artifact is null)
            return Fail($"Artifact '{id}' not found");

        return Ok($"""
            [{artifact.Id}] **{artifact.Title}**
            Type: {artifact.Type}{(artifact.Language is not null ? $" ({artifact.Language})" : "")}
            Version: {artifact.Version}
            Created: {artifact.CreatedAt:yyyy-MM-dd HH:mm}
            Updated: {artifact.UpdatedAt:yyyy-MM-dd HH:mm}

            {artifact.Content}
            """);
    }

    private async Task<SkillResult> DeleteAsync(JsonElement root, CancellationToken ct)
    {
        var id = root.GetProperty("artifactId").GetString()!;
        await _canvas.DeleteArtifactAsync(id, ct);
        return Ok($"Canvas artifact '{id}' deleted.");
    }
}
