namespace MyCrowSoft.Core.Memory;

/// <summary>
/// Persistent memory store — maps to OpenClaw's persistent memory system.
/// Stores and recalls context across sessions. Supports semantic search
/// via embeddings (Voyage/OpenAI) and keyword search.
/// </summary>
public interface ICrowMemory
{
    /// <summary>Store a memory entry.</summary>
    Task StoreAsync(MemoryEntry entry, CancellationToken ct = default);

    /// <summary>Recall relevant memories using semantic search.</summary>
    Task<IReadOnlyList<MemoryEntry>> RecallAsync(string query, int limit = 10, CancellationToken ct = default);

    /// <summary>Delete a specific memory.</summary>
    Task DeleteAsync(string key, CancellationToken ct = default);

    /// <summary>List all memories (paginated).</summary>
    Task<IReadOnlyList<MemoryEntry>> ListAsync(int offset = 0, int limit = 50, CancellationToken ct = default);

    /// <summary>Compact/summarize old memories to save context.</summary>
    Task CompactAsync(CancellationToken ct = default);

    /// <summary>Clear all memories.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

public record MemoryEntry
{
    public required string Key { get; init; }
    public required string Content { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyDictionary<string, string>? Tags { get; init; }
    public float[]? Embedding { get; init; }
    public float? Relevance { get; init; }
}

/// <summary>
/// SQLite-backed memory implementation.
/// Maps to OpenClaw's local-first storage approach.
/// </summary>
public sealed class SqliteMemory : ICrowMemory
{
    private readonly string _dbPath;
    private readonly List<MemoryEntry> _entries = []; // In-memory for demo; real impl uses SQLite + FTS5

    public SqliteMemory(string dbPath)
    {
        _dbPath = dbPath;
    }

    public Task StoreAsync(MemoryEntry entry, CancellationToken ct = default)
    {
        _entries.RemoveAll(e => e.Key == entry.Key);
        _entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MemoryEntry>> RecallAsync(string query, int limit = 10, CancellationToken ct = default)
    {
        // Simple keyword matching; real impl would use embeddings + cosine similarity
        var queryLower = query.ToLowerInvariant();
        var results = _entries
            .Select(e => new { Entry = e, Score = ComputeRelevance(e.Content, queryLower) })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(limit)
            .Select(x => x.Entry with { Relevance = x.Score })
            .ToList();

        return Task.FromResult<IReadOnlyList<MemoryEntry>>(results);
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        _entries.RemoveAll(e => e.Key == key);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MemoryEntry>> ListAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        var results = _entries
            .OrderByDescending(e => e.Timestamp)
            .Skip(offset).Take(limit)
            .ToList();
        return Task.FromResult<IReadOnlyList<MemoryEntry>>(results);
    }

    public Task CompactAsync(CancellationToken ct = default)
    {
        // Real impl would summarize old entries using the model
        if (_entries.Count > 1000)
        {
            var cutoff = _entries.Count - 500;
            _entries.RemoveRange(0, cutoff);
        }
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default)
    {
        _entries.Clear();
        return Task.CompletedTask;
    }

    private static float ComputeRelevance(string content, string query)
    {
        var contentLower = content.ToLowerInvariant();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        var matches = words.Count(w => contentLower.Contains(w));
        return (float)matches / words.Length;
    }
}
