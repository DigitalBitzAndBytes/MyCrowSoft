using System.Collections.Concurrent;
using System.Text.Json;

namespace MyCrowSoft.Core.Canvas;

/// <summary>
/// Canvas — maps to OpenClaw's A2UI (Agent-to-User Interface) and Canvas system.
/// Allows the agent to create, update, and manage visual artifacts:
///   - Documents (markdown, code, HTML)
///   - Charts and visualizations
///   - Interactive forms
///   - File previews
///   - Progress trackers
/// 
/// Artifacts are pushed to connected clients via the Gateway WebSocket.
/// Each artifact has a unique ID and can be versioned.
/// </summary>
public sealed class CrowCanvas : ICrowCanvas
{
    private readonly ConcurrentDictionary<string, CanvasArtifact> _artifacts = new();
    private readonly List<Func<CanvasEvent, Task>> _listeners = [];
    private readonly object _listenerLock = new();

    public IReadOnlyList<CanvasArtifact> Artifacts => [.. _artifacts.Values.OrderBy(a => a.CreatedAt)];

    public async Task<CanvasArtifact> CreateArtifactAsync(
        ArtifactType type, string title, string content, string? language = null, CancellationToken ct = default)
    {
        var artifact = new CanvasArtifact
        {
            Id = $"art_{Guid.NewGuid():N}"[..12],
            Type = type,
            Title = title,
            Content = content,
            Language = language,
            Version = 1,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        _artifacts[artifact.Id] = artifact;
        await NotifyAsync(new CanvasEvent
        {
            EventType = CanvasEventType.Created,
            ArtifactId = artifact.Id,
            Artifact = artifact,
        });

        return artifact;
    }

    public async Task<CanvasArtifact> UpdateArtifactAsync(
        string artifactId, string content, string? title = null, CancellationToken ct = default)
    {
        if (!_artifacts.TryGetValue(artifactId, out var existing))
            throw new KeyNotFoundException($"Artifact '{artifactId}' not found");

        var updated = existing with
        {
            Content = content,
            Title = title ?? existing.Title,
            Version = existing.Version + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        _artifacts[artifactId] = updated;
        await NotifyAsync(new CanvasEvent
        {
            EventType = CanvasEventType.Updated,
            ArtifactId = artifactId,
            Artifact = updated,
        });

        return updated;
    }

    public async Task DeleteArtifactAsync(string artifactId, CancellationToken ct = default)
    {
        if (_artifacts.TryRemove(artifactId, out _))
        {
            await NotifyAsync(new CanvasEvent
            {
                EventType = CanvasEventType.Deleted,
                ArtifactId = artifactId,
            });
        }
    }

    public CanvasArtifact? GetArtifact(string artifactId) =>
        _artifacts.GetValueOrDefault(artifactId);

    public void OnCanvasEvent(Func<CanvasEvent, Task> handler)
    {
        lock (_listenerLock) { _listeners.Add(handler); }
    }

    private async Task NotifyAsync(CanvasEvent evt)
    {
        List<Func<CanvasEvent, Task>> snapshot;
        lock (_listenerLock) { snapshot = [.. _listeners]; }
        foreach (var handler in snapshot)
        {
            try { await handler(evt); }
            catch { /* swallow listener errors */ }
        }
    }
}

public interface ICrowCanvas
{
    IReadOnlyList<CanvasArtifact> Artifacts { get; }
    Task<CanvasArtifact> CreateArtifactAsync(ArtifactType type, string title, string content, string? language = null, CancellationToken ct = default);
    Task<CanvasArtifact> UpdateArtifactAsync(string artifactId, string content, string? title = null, CancellationToken ct = default);
    Task DeleteArtifactAsync(string artifactId, CancellationToken ct = default);
    CanvasArtifact? GetArtifact(string artifactId);
    void OnCanvasEvent(Func<CanvasEvent, Task> handler);
}

public record CanvasArtifact
{
    public required string Id { get; init; }
    public required ArtifactType Type { get; init; }
    public required string Title { get; init; }
    public required string Content { get; init; }
    public string? Language { get; init; }
    public int Version { get; init; } = 1;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public record CanvasEvent
{
    public required CanvasEventType EventType { get; init; }
    public required string ArtifactId { get; init; }
    public CanvasArtifact? Artifact { get; init; }
}

public enum ArtifactType
{
    Markdown,
    Code,
    Html,
    Chart,
    Form,
    Image,
    Table,
    Mermaid,
    Svg,
}

public enum CanvasEventType { Created, Updated, Deleted }
