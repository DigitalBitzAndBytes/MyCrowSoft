using System.Collections.Concurrent;
using MyCrowSoft.Core.Sessions;

namespace MyCrowSoft.Core.Models;

/// <summary>
/// Usage tracker — maps to OpenClaw's per-session usage tracking.
/// Tracks input/output tokens and estimated cost for each session.
/// Used by /status and /usage commands and the usage display footer.
/// </summary>
public sealed class UsageTracker
{
    private readonly ConcurrentDictionary<string, SessionUsage> _usage = new();

    /// <summary>Record usage from a model response.</summary>
    public void Record(string sessionId, string model, int inputTokens, int outputTokens)
    {
        var usage = _usage.GetOrAdd(sessionId, _ => new SessionUsage());

        Interlocked.Add(ref usage._totalInputTokens, inputTokens);
        Interlocked.Add(ref usage._totalOutputTokens, outputTokens);
        Interlocked.Increment(ref usage._requestCount);

        var cost = EstimateCost(model, inputTokens, outputTokens);
        var currentCost = usage._totalCostMicrocents;
        while (true)
        {
            var newCost = currentCost + (long)(cost * 1_000_000);
            if (Interlocked.CompareExchange(ref usage._totalCostMicrocents, newCost, currentCost) == currentCost)
                break;
            currentCost = usage._totalCostMicrocents;
        }
    }

    /// <summary>Get usage summary for a session.</summary>
    public UsageSummary GetSummary(string sessionId)
    {
        if (!_usage.TryGetValue(sessionId, out var usage))
            return new UsageSummary();

        return new UsageSummary
        {
            TotalInputTokens = usage._totalInputTokens,
            TotalOutputTokens = usage._totalOutputTokens,
            TotalTokens = usage._totalInputTokens + usage._totalOutputTokens,
            RequestCount = usage._requestCount,
            EstimatedCostUsd = usage._totalCostMicrocents / 1_000_000.0,
        };
    }

    /// <summary>Format usage for display in a message footer.</summary>
    public string FormatUsage(string sessionId, UsageDisplay display)
    {
        if (display == UsageDisplay.Off) return "";

        var summary = GetSummary(sessionId);
        if (summary.RequestCount == 0) return "";

        return display switch
        {
            UsageDisplay.Tokens => $"[{summary.TotalInputTokens:N0}→{summary.TotalOutputTokens:N0} tokens]",
            UsageDisplay.Full => $"[{summary.TotalInputTokens:N0}→{summary.TotalOutputTokens:N0} tokens | ${summary.EstimatedCostUsd:F4} | {summary.RequestCount} calls]",
            _ => "",
        };
    }

    /// <summary>Reset usage for a session (on /reset).</summary>
    public void Reset(string sessionId) => _usage.TryRemove(sessionId, out _);

    /// <summary>Get all session usage summaries.</summary>
    public IReadOnlyDictionary<string, UsageSummary> GetAllSummaries() =>
        _usage.ToDictionary(kv => kv.Key, kv => GetSummary(kv.Key));

    private static double EstimateCost(string model, int input, int output)
    {
        // Pricing per 1M tokens (approximate, Feb 2026)
        var (inputPer1M, outputPer1M) = model.ToLowerInvariant() switch
        {
            var m when m.Contains("opus") => (15.0, 75.0),
            var m when m.Contains("sonnet") => (3.0, 15.0),
            var m when m.Contains("haiku") => (0.25, 1.25),
            var m when m.Contains("gpt-4o") => (2.5, 10.0),
            var m when m.Contains("gpt-4") => (30.0, 60.0),
            var m when m.Contains("gpt-3.5") => (0.5, 1.5),
            var m when m.Contains("o1") => (15.0, 60.0),
            var m when m.Contains("ollama") => (0.0, 0.0), // Local
            _ => (3.0, 15.0), // Default to Sonnet pricing
        };

        return (input * inputPer1M / 1_000_000) + (output * outputPer1M / 1_000_000);
    }
}

internal sealed class SessionUsage
{
    public int _totalInputTokens;
    public int _totalOutputTokens;
    public int _requestCount;
    public long _totalCostMicrocents;
}

public record UsageSummary
{
    public int TotalInputTokens { get; init; }
    public int TotalOutputTokens { get; init; }
    public int TotalTokens { get; init; }
    public int RequestCount { get; init; }
    public double EstimatedCostUsd { get; init; }
}
