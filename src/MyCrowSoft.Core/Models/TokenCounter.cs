namespace MyCrowSoft.Core.Models;

/// <summary>
/// Token counter — estimates token counts for context window management.
/// Uses a character-based heuristic with model-specific adjustments.
/// Supports checking whether a request will fit in the model's context window
/// and triggers auto-compaction when approaching limits.
/// 
/// For production use, this would integrate with tiktoken-sharp or
/// the Anthropic token counting API, but character estimation is
/// surprisingly accurate (within ~10%) for planning purposes.
/// </summary>
public static class TokenCounter
{
    // Average chars per token by model family
    private static readonly Dictionary<string, double> CharsPerToken = new()
    {
        ["claude"] = 3.5,
        ["gpt"] = 3.3,
        ["o1"] = 3.3,
        ["llama"] = 3.8,
        ["mistral"] = 3.6,
        ["default"] = 3.5,
    };

    // Context window sizes by model
    private static readonly Dictionary<string, int> ContextWindows = new()
    {
        // Anthropic
        ["claude-opus-4-5"] = 200_000,
        ["claude-sonnet-4-5"] = 200_000,
        ["claude-haiku-4-5"] = 200_000,
        // OpenAI
        ["gpt-4o"] = 128_000,
        ["gpt-4o-mini"] = 128_000,
        ["gpt-4-turbo"] = 128_000,
        ["gpt-4"] = 8_192,
        ["o1"] = 200_000,
        ["o1-mini"] = 128_000,
        // Local
        ["llama-3.1-70b"] = 128_000,
        ["llama-3.1-8b"] = 128_000,
        ["mistral-large"] = 128_000,
    };

    /// <summary>Estimate the token count for a string.</summary>
    public static int EstimateTokens(string text, string? model = null)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var ratio = GetCharsPerToken(model);
        return (int)Math.Ceiling(text.Length / ratio);
    }

    /// <summary>Estimate tokens for a full model request.</summary>
    public static TokenEstimate EstimateRequest(ModelRequest request)
    {
        var model = request.Config?.Model;
        var ratio = GetCharsPerToken(model);

        var systemTokens = EstimateTokens(request.SystemPrompt ?? "", model);

        var messageTokens = 0;
        foreach (var msg in request.Messages)
        {
            messageTokens += EstimateTokens(msg.Content, model);
            messageTokens += 4; // Per-message overhead (role, etc.)
        }

        var toolTokens = 0;
        if (request.Tools is not null)
        {
            foreach (var tool in request.Tools)
            {
                toolTokens += EstimateTokens(tool.Name, model);
                toolTokens += EstimateTokens(tool.Description, model);
                toolTokens += EstimateTokens(tool.InputSchema, model);
            }
        }

        var total = systemTokens + messageTokens + toolTokens;
        var contextWindow = GetContextWindow(model);
        var maxOutput = request.Config?.MaxTokens ?? 4096;
        var available = contextWindow - total - maxOutput;

        return new TokenEstimate
        {
            SystemTokens = systemTokens,
            MessageTokens = messageTokens,
            ToolTokens = toolTokens,
            TotalInputTokens = total,
            ContextWindow = contextWindow,
            MaxOutputTokens = maxOutput,
            AvailableTokens = Math.Max(0, available),
            UtilizationPercent = contextWindow > 0 ? (double)total / contextWindow * 100 : 0,
            FitsInContext = available > 0,
            NeedsCompaction = available < contextWindow * 0.1, // Less than 10% headroom
        };
    }

    /// <summary>Get context window size for a model.</summary>
    public static int GetContextWindow(string? model)
    {
        if (model is null) return 200_000;

        // Strip provider prefix
        var modelName = model.Contains('/') ? model.Split('/')[1] : model;

        if (ContextWindows.TryGetValue(modelName, out var window))
            return window;

        // Fuzzy match
        foreach (var (key, value) in ContextWindows)
        {
            if (modelName.Contains(key, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        return 200_000; // Default to largest
    }

    private static double GetCharsPerToken(string? model)
    {
        if (model is null) return CharsPerToken["default"];

        foreach (var (key, value) in CharsPerToken)
        {
            if (model.Contains(key, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        return CharsPerToken["default"];
    }
}

public record TokenEstimate
{
    public int SystemTokens { get; init; }
    public int MessageTokens { get; init; }
    public int ToolTokens { get; init; }
    public int TotalInputTokens { get; init; }
    public int ContextWindow { get; init; }
    public int MaxOutputTokens { get; init; }
    public int AvailableTokens { get; init; }
    public double UtilizationPercent { get; init; }
    public bool FitsInContext { get; init; }
    public bool NeedsCompaction { get; init; }
}
