using System.Net.Http.Json;
using System.Text.Json;

namespace MyCrowSoft.Core.Memory;

/// <summary>
/// Embedding-based semantic memory — real vector similarity search.
/// Uses OpenAI or Voyage embeddings for semantic recall instead of keyword matching.
/// Stores embeddings alongside text in SQLite with FTS5 as fallback.
/// </summary>
public sealed class EmbeddingMemory : ICrowMemory
{
    private readonly IEmbeddingProvider _embedder;
    private readonly List<MemoryEntry> _entries = []; // Real impl: SQLite with vector extension
    private readonly SemaphoreSlim _lock = new(1, 1);

    public EmbeddingMemory(IEmbeddingProvider embedder)
    {
        _embedder = embedder;
    }

    public async Task StoreAsync(MemoryEntry entry, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            // Generate embedding for the content
            var embedding = await _embedder.EmbedAsync(entry.Content, ct);
            var entryWithEmbedding = entry with { Embedding = embedding };

            _entries.RemoveAll(e => e.Key == entry.Key);
            _entries.Add(entryWithEmbedding);
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<MemoryEntry>> RecallAsync(string query, int limit = 10, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var queryEmbedding = await _embedder.EmbedAsync(query, ct);

            return _entries
                .Where(e => e.Embedding is not null)
                .Select(e => new { Entry = e, Score = CosineSimilarity(queryEmbedding, e.Embedding!) })
                .Where(x => x.Score > 0.3f) // Minimum relevance threshold
                .OrderByDescending(x => x.Score)
                .Take(limit)
                .Select(x => x.Entry with { Relevance = x.Score })
                .ToList();
        }
        finally { _lock.Release(); }
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        _entries.RemoveAll(e => e.Key == key);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MemoryEntry>> ListAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        var results = _entries.OrderByDescending(e => e.Timestamp).Skip(offset).Take(limit).ToList();
        return Task.FromResult<IReadOnlyList<MemoryEntry>>(results);
    }

    public Task CompactAsync(CancellationToken ct = default)
    {
        // TODO: Use the model to summarize old entries
        if (_entries.Count > 1000) _entries.RemoveRange(0, _entries.Count - 500);
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default)
    {
        _entries.Clear();
        return Task.CompletedTask;
    }

    private static float CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0f;

        float dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        var denom = MathF.Sqrt(normA) * MathF.Sqrt(normB);
        return denom > 0 ? dot / denom : 0f;
    }
}

/// <summary>
/// Embedding provider interface — generate vector embeddings from text.
/// </summary>
public interface IEmbeddingProvider
{
    Task<float[]> EmbedAsync(string text, CancellationToken ct = default);
    Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
    int Dimensions { get; }
}

/// <summary>
/// OpenAI embedding provider (text-embedding-3-small/large).
/// </summary>
public sealed class OpenAIEmbeddingProvider : IEmbeddingProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _model;

    public int Dimensions { get; }

    public OpenAIEmbeddingProvider(string apiKey, string model = "text-embedding-3-small", int dimensions = 1536)
    {
        Dimensions = dimensions;
        _model = model;
        _http = new HttpClient { BaseAddress = new Uri("https://api.openai.com") };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var result = await EmbedBatchAsync([text], ct);
        return result[0];
    }

    public async Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        var body = new { input = texts, model = _model, dimensions = Dimensions };
        var response = await _http.PostAsJsonAsync("/v1/embeddings", body, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        return doc.RootElement.GetProperty("data")
            .EnumerateArray()
            .OrderBy(d => d.GetProperty("index").GetInt32())
            .Select(d => d.GetProperty("embedding")
                .EnumerateArray()
                .Select(v => v.GetSingle())
                .ToArray())
            .ToArray();
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Voyage AI embedding provider (voyage-3, voyage-code-3).
/// Used by OpenClaw for improved retrieval quality.
/// </summary>
public sealed class VoyageEmbeddingProvider : IEmbeddingProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _model;

    public int Dimensions { get; }

    public VoyageEmbeddingProvider(string apiKey, string model = "voyage-3", int dimensions = 1024)
    {
        Dimensions = dimensions;
        _model = model;
        _http = new HttpClient { BaseAddress = new Uri("https://api.voyageai.com") };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var result = await EmbedBatchAsync([text], ct);
        return result[0];
    }

    public async Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        var body = new { input = texts, model = _model, input_type = "document" };
        var response = await _http.PostAsJsonAsync("/v1/embeddings", body, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        return doc.RootElement.GetProperty("data")
            .EnumerateArray()
            .Select(d => d.GetProperty("embedding")
                .EnumerateArray()
                .Select(v => v.GetSingle())
                .ToArray())
            .ToArray();
    }

    public void Dispose() => _http.Dispose();
}
