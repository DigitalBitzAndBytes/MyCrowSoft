using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Models;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Sessions;

/// <summary>
/// Session compactor — maps to OpenClaw's /compact command and auto-compaction.
/// When a session's context window is getting full, the compactor summarizes
/// older messages into a condensed "memory" block, preserving key facts
/// while freeing up token budget for new conversation.
/// 
/// Strategy (matches OpenClaw):
///   1. Take the oldest N messages (keeping the most recent ones intact)
///   2. Ask the model to produce a structured summary
///   3. Replace old messages with a single "[Compacted summary]" system message
///   4. Store extracted facts in long-term memory
/// </summary>
public sealed class SessionCompactor
{
    private readonly IModelProvider _model;
    private readonly ILogger<SessionCompactor> _logger;

    // Compaction triggers when history exceeds this many tokens (estimated)
    private const int CompactionThresholdTokens = 80_000;
    private const int TargetTokensAfterCompaction = 20_000;
    private const double CharsPerToken = 3.5;

    public SessionCompactor(IModelProvider model, ILogger<SessionCompactor> logger)
    {
        _model = model;
        _logger = logger;
    }

    /// <summary>
    /// Check if a session needs compaction based on estimated token usage.
    /// </summary>
    public bool NeedsCompaction(ICrowSession session)
    {
        var history = session.GetHistory();
        var estimatedTokens = history.Sum(m => m.Content.Length / CharsPerToken);
        return estimatedTokens > CompactionThresholdTokens;
    }

    /// <summary>
    /// Compact a session's history by summarizing older messages.
    /// Returns the number of messages compacted and extracted facts.
    /// </summary>
    public async Task<CompactionResult> CompactAsync(ICrowSession session, CancellationToken ct = default)
    {
        var history = session.GetHistory();
        if (history.Count < 10)
        {
            return new CompactionResult { MessagesCompacted = 0, Summary = "", ExtractedFacts = [] };
        }

        // Keep the most recent messages, compact the rest
        var totalChars = history.Sum(m => m.Content.Length);
        var targetKeepChars = (int)(TargetTokensAfterCompaction * CharsPerToken);

        // Walk backwards to find how many recent messages to keep
        var keepCount = 0;
        var keptChars = 0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            keptChars += history[i].Content.Length;
            if (keptChars > targetKeepChars) break;
            keepCount++;
        }
        keepCount = Math.Max(keepCount, 5); // Keep at least 5 recent messages

        var compactCount = history.Count - keepCount;
        if (compactCount < 5)
        {
            return new CompactionResult { MessagesCompacted = 0, Summary = "", ExtractedFacts = [] };
        }

        var toCompact = history.Take(compactCount).ToList();

        _logger.LogInformation("[Compactor] Compacting {Count} messages from session {Id}",
            compactCount, session.SessionId);

        // Build the compaction prompt
        var conversationText = string.Join("\n\n", toCompact.Select(m =>
            $"[{m.SenderId}] {m.Content}"));

        var prompt = $"""
            You are summarizing a conversation to save context window space.
            
            Produce TWO sections:
            
            ## Summary
            A concise summary of the conversation so far (2-4 paragraphs). Include:
            - Key topics discussed
            - Decisions made
            - Action items or commitments
            - Current state of any ongoing tasks
            
            ## Facts
            A list of specific facts learned about the user or situation, one per line,
            prefixed with "- ". These will be stored in long-term memory.
            
            Here is the conversation to summarize:
            
            {conversationText}
            """;

        var response = await _model.CompleteAsync(new ModelRequest
        {
            SystemPrompt = "You are a precise conversation summarizer. Be thorough but concise.",
            Messages = [new ModelMessage("user", prompt)],
            Config = new ModelConfig { Model = "anthropic/claude-sonnet-4-20250514", MaxTokens = 2000 },
        }, ct);

        var responseText = response.Content;

        // Parse out summary and facts
        var summary = ExtractSection(responseText, "## Summary", "## Facts");
        var factsSection = ExtractSection(responseText, "## Facts", null);
        var facts = factsSection
            .Split('\n')
            .Where(l => l.TrimStart().StartsWith("- "))
            .Select(l => l.TrimStart()[2..].Trim())
            .Where(f => f.Length > 0)
            .ToList();

        // Replace the compacted messages with a summary
        await session.CompactAsync(compactCount, $"""
            [Compacted conversation summary — {compactCount} messages condensed]
            
            {summary}
            
            Key facts extracted:
            {string.Join("\n", facts.Select(f => $"• {f}"))}
            """);

        _logger.LogInformation("[Compactor] Compacted {Count} messages → {FactCount} facts extracted",
            compactCount, facts.Count);

        return new CompactionResult
        {
            MessagesCompacted = compactCount,
            Summary = summary,
            ExtractedFacts = facts,
            TokensSaved = (int)(toCompact.Sum(m => m.Content.Length) / CharsPerToken),
        };
    }

    private static string ExtractSection(string text, string startMarker, string? endMarker)
    {
        var startIdx = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (startIdx < 0) return text;

        startIdx += startMarker.Length;

        if (endMarker is not null)
        {
            var endIdx = text.IndexOf(endMarker, startIdx, StringComparison.Ordinal);
            return endIdx >= 0 ? text[startIdx..endIdx].Trim() : text[startIdx..].Trim();
        }

        return text[startIdx..].Trim();
    }
}

public record CompactionResult
{
    public int MessagesCompacted { get; init; }
    public string Summary { get; init; } = "";
    public IReadOnlyList<string> ExtractedFacts { get; init; } = [];
    public int TokensSaved { get; init; }
}
