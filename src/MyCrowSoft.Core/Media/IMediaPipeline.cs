namespace MyCrowSoft.Core.Media;

/// <summary>
/// Media pipeline — maps to OpenClaw's media pipeline.
/// Handles images, audio, video, transcription, size caps, temp file lifecycle.
/// </summary>
public interface IMediaPipeline
{
    /// <summary>Process an inbound media attachment.</summary>
    Task<MediaResult> ProcessAsync(MediaInput input, CancellationToken ct = default);

    /// <summary>Transcribe audio/video to text.</summary>
    Task<string> TranscribeAsync(string filePath, CancellationToken ct = default);

    /// <summary>Generate TTS audio from text.</summary>
    Task<string> SynthesizeSpeechAsync(string text, string voice = "default", CancellationToken ct = default);
}

public record MediaInput
{
    public required string FilePath { get; init; }
    public required string MimeType { get; init; }
    public long SizeBytes { get; init; }
    public string? SourceUrl { get; init; }
}

public record MediaResult
{
    public required string ProcessedPath { get; init; }
    public string? TranscriptionText { get; init; }
    public MediaMetadata? Metadata { get; init; }
    public bool Success { get; init; } = true;
    public string? Error { get; init; }
}

public record MediaMetadata
{
    public int? Width { get; init; }
    public int? Height { get; init; }
    public TimeSpan? Duration { get; init; }
    public string? Format { get; init; }
}
