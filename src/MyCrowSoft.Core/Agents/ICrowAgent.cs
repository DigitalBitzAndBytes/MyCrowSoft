namespace MyCrowSoft.Core.Agents;

/// <summary>
/// The core agent interface — the soul of your crow.
/// Maps to OpenClaw's Pi agent runtime (RPC mode with tool streaming).
/// Each agent has its own session, memory, skills, and model config.
/// </summary>
public interface ICrowAgent
{
    /// <summary>Unique agent identifier.</summary>
    string AgentId { get; }

    /// <summary>Display name (e.g., "Edgar", "Nevermore").</summary>
    string Name { get; }

    /// <summary>Process an inbound message and produce a response.</summary>
    Task<CrowResponse> ProcessAsync(CrowMessage message, CancellationToken ct = default);

    /// <summary>Process with streaming block output (maps to OpenClaw block streaming).</summary>
    IAsyncEnumerable<CrowResponseBlock> ProcessStreamingAsync(CrowMessage message, CancellationToken ct = default);

    /// <summary>Registered skills for this agent.</summary>
    IReadOnlyList<Skills.ICrowSkill> Skills { get; }

    /// <summary>Agent-scoped memory store.</summary>
    Memory.ICrowMemory Memory { get; }

    /// <summary>Active session for this agent.</summary>
    Sessions.ICrowSession Session { get; }

    /// <summary>The model configuration driving this agent.</summary>
    Models.ModelConfig ModelConfig { get; }
}

/// <summary>
/// Inbound message from any channel.
/// Maps to OpenClaw's unified message envelope across WhatsApp/Telegram/Discord/etc.
/// </summary>
public record CrowMessage
{
    public required string Id { get; init; }
    public required string ConversationId { get; init; }
    public required string SenderId { get; init; }
    public required string Channel { get; init; }
    public required string Content { get; init; }
    public CrowMessageType Type { get; init; } = CrowMessageType.Text;
    public IReadOnlyList<CrowAttachment>? Attachments { get; init; }
    public CrowMessage? ReplyTo { get; init; }
    public bool IsGroup { get; init; }
    public string? GroupId { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

public enum CrowMessageType { Text, Image, Audio, Video, Document, Location, Sticker, Command }

public record CrowAttachment
{
    public required string FileName { get; init; }
    public required string MimeType { get; init; }
    public required string Url { get; init; }
    public long? SizeBytes { get; init; }
    public string? TranscriptionText { get; init; }
}

/// <summary>
/// Agent response — can contain text, tool calls, thinking blocks, etc.
/// Maps to OpenClaw's response with block streaming.
/// </summary>
public record CrowResponse
{
    public required string Id { get; init; }
    public required string Content { get; init; }
    public IReadOnlyList<CrowResponseBlock> Blocks { get; init; } = [];
    public IReadOnlyList<CrowAttachment>? Attachments { get; init; }
    public CrowUsage? Usage { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A single block in a streaming response.
/// Maps to OpenClaw's block streaming output.
/// </summary>
public record CrowResponseBlock
{
    public required CrowBlockType Type { get; init; }
    public string? Text { get; init; }
    public string? ToolName { get; init; }
    public string? ToolInput { get; init; }
    public string? ToolResult { get; init; }
    public string? ThinkingContent { get; init; }
}

public enum CrowBlockType { Text, ToolUse, ToolResult, Thinking, Error }

public record CrowUsage
{
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public decimal? CostUsd { get; init; }
}
