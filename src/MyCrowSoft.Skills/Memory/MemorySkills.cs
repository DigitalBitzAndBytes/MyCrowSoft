using System.Text.Json;
using MyCrowSoft.Core.Memory;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Memory;

/// <summary>
/// Memory store skill — maps to OpenClaw's memory_store tool.
/// Lets the agent explicitly store facts, notes, and user preferences
/// to persistent memory for recall across sessions.
/// </summary>
public sealed class MemoryStoreSkill : CrowSkillBase
{
    private readonly ICrowMemory _memory;

    public override string Name => "memory_store";
    public override string Description =>
        "Store a fact, note, or user preference to persistent memory for recall across sessions.";
    public override string Category => "memory";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "key": { "type": "string", "description": "Unique key for the memory entry (e.g., 'user_name', 'project_api_key')" },
            "content": { "type": "string", "description": "The content to remember" },
            "tags": {
                "type": "object",
                "additionalProperties": { "type": "string" },
                "description": "Optional tags for categorization (e.g., {\"type\": \"preference\", \"topic\": \"coding\"})"
            }
        },
        "required": ["key", "content"]
    }
    """;

    public MemoryStoreSkill(ICrowMemory memory)
    {
        _memory = memory;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;

            var key = root.GetProperty("key").GetString()!;
            var content = root.GetProperty("content").GetString()!;

            Dictionary<string, string>? tags = null;
            if (root.TryGetProperty("tags", out var tagsEl))
            {
                tags = [];
                foreach (var prop in tagsEl.EnumerateObject())
                    tags[prop.Name] = prop.Value.GetString() ?? "";
            }

            var entry = new MemoryEntry
            {
                Key = key,
                Content = content,
                Tags = tags,
            };

            await _memory.StoreAsync(entry, ct);
            return Ok($"Stored memory: '{key}'");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }
}

/// <summary>
/// Memory search/recall skill — maps to OpenClaw's memory_search tool.
/// Lets the agent search and recall stored memories using semantic or keyword search.
/// </summary>
public sealed class MemorySearchSkill : CrowSkillBase
{
    private readonly ICrowMemory _memory;

    public override string Name => "memory_search";
    public override string Description =>
        "Search persistent memory for stored facts, notes, and preferences. Supports keyword and semantic search.";
    public override string Category => "memory";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "query": { "type": "string", "description": "Search query" },
            "limit": { "type": "integer", "description": "Max results to return (default: 10)" }
        },
        "required": ["query"]
    }
    """;

    public MemorySearchSkill(ICrowMemory memory)
    {
        _memory = memory;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;

            var query = root.GetProperty("query").GetString()!;
            var limit = root.TryGetProperty("limit", out var l) ? l.GetInt32() : 10;

            var results = await _memory.RecallAsync(query, limit, ct);

            if (results.Count == 0)
                return Ok("No memories found matching the query.");

            var lines = results.Select(r =>
            {
                var tagStr = r.Tags is { Count: > 0 }
                    ? $" [{string.Join(", ", r.Tags.Select(t => $"{t.Key}={t.Value}"))}]"
                    : "";
                var relevance = r.Relevance.HasValue ? $" (relevance: {r.Relevance:F2})" : "";
                return $"- **{r.Key}**{tagStr}{relevance}: {r.Content}";
            });

            return Ok($"Found {results.Count} memor{(results.Count == 1 ? "y" : "ies")}:\n{string.Join('\n', lines)}");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }
}
