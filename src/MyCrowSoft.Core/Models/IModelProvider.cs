namespace MyCrowSoft.Core.Models;

/// <summary>
/// Model provider — maps to OpenClaw's model system.
/// Supports Anthropic, OpenAI, Ollama, and any OpenAI-compatible endpoint.
/// Includes failover, auth rotation (OAuth vs API keys), and streaming.
/// </summary>
public interface IModelProvider
{
    /// <summary>Provider name (e.g., "anthropic", "openai", "ollama").</summary>
    string ProviderId { get; }

    /// <summary>Complete a request (non-streaming).</summary>
    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default);

    /// <summary>Complete a request with streaming.</summary>
    IAsyncEnumerable<ModelStreamEvent> CompleteStreamingAsync(ModelRequest request, CancellationToken ct = default);

    /// <summary>List available models for this provider.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default);
}

public record ModelConfig
{
    /// <summary>Model identifier (e.g., "anthropic/claude-opus-4-5", "openai/gpt-5.2").</summary>
    public required string Model { get; init; }

    /// <summary>Maximum output tokens.</summary>
    public int MaxTokens { get; init; } = 8192;

    /// <summary>Temperature (0.0 - 1.0).</summary>
    public float Temperature { get; init; } = 0.7f;

    /// <summary>Thinking level: off, minimal, low, medium, high, xhigh.</summary>
    public ThinkingLevel ThinkingLevel { get; init; } = ThinkingLevel.Off;

    /// <summary>Fallback model if primary fails.</summary>
    public string? FallbackModel { get; init; }
}

public enum ThinkingLevel { Off, Minimal, Low, Medium, High, XHigh }

public record ModelRequest
{
    public required string SystemPrompt { get; init; }
    public required IReadOnlyList<ModelMessage> Messages { get; init; }
    public IReadOnlyList<ModelToolDefinition>? Tools { get; init; }
    public required ModelConfig Config { get; init; }
}

public record ModelMessage(string Role, string Content);

public record ModelToolDefinition
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string InputSchema { get; init; } // JSON Schema
}

public record ModelResponse
{
    public required string Content { get; init; }
    public IReadOnlyList<ModelToolCall>? ToolCalls { get; init; }
    public ModelUsage? Usage { get; init; }
    public string? StopReason { get; init; }
}

public record ModelToolCall
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Input { get; init; }
}

public record ModelUsage
{
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public decimal? CostUsd { get; init; }
}

public record ModelStreamEvent
{
    public required ModelStreamEventType Type { get; init; }
    public string? Delta { get; init; }
    public ModelToolCall? ToolCall { get; init; }
    public ModelUsage? Usage { get; init; }
}

public enum ModelStreamEventType { TextDelta, ToolUseStart, ToolUseDelta, ToolUseEnd, MessageEnd }

/// <summary>
/// Model failover — maps to OpenClaw's model failover system.
/// Rotates between auth profiles (OAuth vs API keys) and falls back to alternate models.
/// </summary>
public sealed class FailoverModelProvider : IModelProvider
{
    private readonly IReadOnlyList<IModelProvider> _providers;
    private int _currentIndex;

    public string ProviderId => "failover";

    public FailoverModelProvider(IEnumerable<IModelProvider> providers)
    {
        _providers = providers.ToList();
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default)
    {
        Exception? lastException = null;

        for (int i = 0; i < _providers.Count; i++)
        {
            var idx = (_currentIndex + i) % _providers.Count;
            try
            {
                var result = await _providers[idx].CompleteAsync(request, ct);
                _currentIndex = idx;
                return result;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }
        }

        throw new InvalidOperationException("All model providers failed", lastException);
    }

    public IAsyncEnumerable<ModelStreamEvent> CompleteStreamingAsync(ModelRequest request, CancellationToken ct = default)
        => _providers[_currentIndex].CompleteStreamingAsync(request, ct);

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
        => _providers[_currentIndex].ListModelsAsync(ct);
}
