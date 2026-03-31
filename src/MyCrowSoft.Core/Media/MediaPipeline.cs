using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Media;

/// <summary>
/// Media pipeline implementation — handles image/audio/video processing.
/// Maps to OpenClaw's media handling for channel attachments.
/// Uses ffmpeg for audio/video and ffprobe for metadata.
/// </summary>
public sealed class MediaPipeline : IMediaPipeline
{
    private readonly ILogger<MediaPipeline> _logger;
    private readonly string _tempDir;
    private readonly bool _ffmpegAvailable;

    public MediaPipeline(ILogger<MediaPipeline> logger)
    {
        _logger = logger;
        _tempDir = Path.Combine(Path.GetTempPath(), "mycrowsoft_media");
        Directory.CreateDirectory(_tempDir);
        _ffmpegAvailable = CheckTool("ffmpeg");

        if (!_ffmpegAvailable)
            _logger.LogWarning("[Media] ffmpeg not found — audio/video processing will be limited");
    }

    public async Task<MediaResult> ProcessAsync(MediaInput input, CancellationToken ct = default)
    {
        _logger.LogDebug("[Media] Processing {Mime} ({Size} bytes): {Path}",
            input.MimeType, input.SizeBytes, input.FilePath);

        try
        {
            if (input.MimeType.StartsWith("image/"))
                return await ProcessImageAsync(input, ct);
            if (input.MimeType.StartsWith("audio/"))
                return await ProcessAudioAsync(input, ct);
            if (input.MimeType.StartsWith("video/"))
                return await ProcessVideoAsync(input, ct);

            // Pass through for documents and other types
            return new MediaResult
            {
                ProcessedPath = input.FilePath,
                Metadata = new MediaMetadata { Format = input.MimeType },
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Media] Failed to process {Path}", input.FilePath);
            return new MediaResult
            {
                ProcessedPath = input.FilePath,
                Success = false,
                Error = ex.Message,
            };
        }
    }

    public async Task<string> TranscribeAsync(string filePath, CancellationToken ct = default)
    {
        // Convert to 16kHz WAV if not already (Whisper prefers this)
        if (!_ffmpegAvailable)
            return filePath; // Caller will pass raw file to CrowVoice

        if (filePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            return filePath;

        var wavPath = Path.Combine(_tempDir, $"transcribe_{Guid.NewGuid():N}.wav");
        await RunFfmpegAsync($"-i \"{filePath}\" -ar 16000 -ac 1 -f wav \"{wavPath}\"", ct);

        _logger.LogDebug("[Media] Converted {In} → {Out} for transcription", filePath, wavPath);
        return wavPath;
    }

    public Task<string> SynthesizeSpeechAsync(string text, string voice = "default", CancellationToken ct = default)
    {
        // Voice synthesis is delegated to CrowVoice — this is a convenience passthrough.
        // In practice, the agent calls CrowVoice.SynthesizeAsync directly.
        throw new NotSupportedException("Use CrowVoice.SynthesizeAsync for TTS. MediaPipeline handles format conversion only.");
    }

    // ── Image Processing ─────────────────────────────────────────────

    private async Task<MediaResult> ProcessImageAsync(MediaInput input, CancellationToken ct)
    {
        var metadata = await GetProbeMetadataAsync(input.FilePath, ct);

        // If image is very large, resize it (>5MB or >4096px)
        var fileSize = input.SizeBytes > 0 ? input.SizeBytes : new FileInfo(input.FilePath).Length;
        var needsResize = fileSize > 5_000_000
            || (metadata.Width.HasValue && metadata.Width > 4096)
            || (metadata.Height.HasValue && metadata.Height > 4096);

        if (needsResize && _ffmpegAvailable)
        {
            var outPath = Path.Combine(_tempDir, $"resized_{Guid.NewGuid():N}.jpg");
            await RunFfmpegAsync(
                $"-i \"{input.FilePath}\" -vf \"scale='min(2048,iw)':'min(2048,ih)':force_original_aspect_ratio=decrease\" -q:v 85 \"{outPath}\"",
                ct);

            _logger.LogDebug("[Media] Resized image {In} → {Out}", input.FilePath, outPath);
            return new MediaResult { ProcessedPath = outPath, Metadata = metadata };
        }

        return new MediaResult { ProcessedPath = input.FilePath, Metadata = metadata };
    }

    // ── Audio Processing ─────────────────────────────────────────────

    private async Task<MediaResult> ProcessAudioAsync(MediaInput input, CancellationToken ct)
    {
        var metadata = await GetProbeMetadataAsync(input.FilePath, ct);

        // Convert exotic formats to mp3 for broader compatibility
        var ext = Path.GetExtension(input.FilePath).ToLowerInvariant();
        if (_ffmpegAvailable && ext is not ".mp3" and not ".m4a" and not ".wav")
        {
            var outPath = Path.Combine(_tempDir, $"audio_{Guid.NewGuid():N}.mp3");
            await RunFfmpegAsync($"-i \"{input.FilePath}\" -c:a libmp3lame -q:a 4 \"{outPath}\"", ct);
            return new MediaResult { ProcessedPath = outPath, Metadata = metadata };
        }

        return new MediaResult { ProcessedPath = input.FilePath, Metadata = metadata };
    }

    // ── Video Processing ─────────────────────────────────────────────

    private async Task<MediaResult> ProcessVideoAsync(MediaInput input, CancellationToken ct)
    {
        var metadata = await GetProbeMetadataAsync(input.FilePath, ct);

        // Extract a transcription-ready audio track
        string? transcriptionText = null;
        if (_ffmpegAvailable)
        {
            var audioPath = Path.Combine(_tempDir, $"extracted_{Guid.NewGuid():N}.wav");
            await RunFfmpegAsync(
                $"-i \"{input.FilePath}\" -vn -ar 16000 -ac 1 -f wav \"{audioPath}\"", ct);
            // Caller can pass audioPath to TranscribeAsync
        }

        return new MediaResult
        {
            ProcessedPath = input.FilePath,
            Metadata = metadata,
            TranscriptionText = transcriptionText,
        };
    }

    // ── Metadata via ffprobe ─────────────────────────────────────────

    private async Task<MediaMetadata> GetProbeMetadataAsync(string path, CancellationToken ct)
    {
        if (!CheckTool("ffprobe"))
            return new MediaMetadata { Format = Path.GetExtension(path).TrimStart('.') };

        try
        {
            var (_, stdout, _) = await RunProcessAsync("ffprobe",
                $"-v quiet -print_format json -show_streams -show_format \"{path}\"", ct);

            var doc = System.Text.Json.JsonDocument.Parse(stdout);

            int? width = null, height = null;
            TimeSpan? duration = null;
            string? format = null;

            if (doc.RootElement.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (stream.TryGetProperty("width", out var w)) width = w.GetInt32();
                    if (stream.TryGetProperty("height", out var h)) height = h.GetInt32();
                    if (width.HasValue) break; // Got video stream
                }
            }

            if (doc.RootElement.TryGetProperty("format", out var fmt))
            {
                if (fmt.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), out var secs))
                    duration = TimeSpan.FromSeconds(secs);
                if (fmt.TryGetProperty("format_name", out var f))
                    format = f.GetString();
            }

            return new MediaMetadata { Width = width, Height = height, Duration = duration, Format = format };
        }
        catch
        {
            return new MediaMetadata { Format = Path.GetExtension(path).TrimStart('.') };
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private async Task RunFfmpegAsync(string args, CancellationToken ct)
    {
        var (exitCode, _, stderr) = await RunProcessAsync("ffmpeg", $"-y {args}", ct);
        if (exitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed (exit {exitCode}): {stderr.Trim()[..Math.Min(200, stderr.Trim().Length)]}");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string command, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(command, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {command}");

        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        return (proc.ExitCode, stdout, stderr);
    }

    private static bool CheckTool(string name)
    {
        try
        {
            var psi = new ProcessStartInfo(name, "-version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(2000);
            return proc?.ExitCode == 0;
        }
        catch { return false; }
    }
}
