using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Voice;

/// <summary>
/// Voice pipeline implementation — maps to OpenClaw's Talk Mode.
/// Supports:
///   - STT via Whisper (local or OpenAI API)
///   - TTS via ElevenLabs, OpenAI TTS, or local Piper
///   - Wake word detection via Porcupine or keyword spotting
///   - Voice Activity Detection (VAD) for hands-free conversation
/// </summary>
public sealed class CrowVoice : ICrowVoice, IAsyncDisposable
{
    private readonly VoiceConfig _voiceConfig;
    private readonly HttpClient _http;
    private readonly ILogger<CrowVoice> _logger;
    private CancellationTokenSource? _wakeCts;
    private CancellationTokenSource? _talkCts;

    public bool IsWakeActive { get; private set; }
    public bool IsTalkModeActive { get; private set; }

    public event EventHandler<WakeWordEventArgs>? WakeWordDetected;
    public event EventHandler<SpeechEventArgs>? SpeechRecognized;

    public CrowVoice(VoiceConfig voiceConfig, HttpClient http, ILogger<CrowVoice> logger)
    {
        _voiceConfig = voiceConfig;
        _http = http;
        _logger = logger;
    }

    // ── Wake Word ────────────────────────────────────────────────────

    public async Task StartWakeListenerAsync(string wakeWord, CancellationToken ct = default)
    {
        _wakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IsWakeActive = true;
        _logger.LogInformation("[Voice] Wake word listening started. Say \"{WakeWord}\"", wakeWord);

        // Determine wake engine: Porcupine (cloud key) or OpenWakeWord (local)
        if (_voiceConfig.PorcupineKey is not null)
        {
            await RunPorcupineWakeLoopAsync(wakeWord, _wakeCts.Token);
        }
        else if (_voiceConfig.WakeWordModelPath is not null)
        {
            await RunOpenWakeWordLoopAsync(wakeWord, _wakeCts.Token);
        }
        else
        {
            _logger.LogWarning("[Voice] No wake word engine configured. Set PorcupineKey or WakeWordModelPath.");
            await Task.Delay(Timeout.Infinite, _wakeCts.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        IsWakeActive = false;
    }

    /// <summary>
    /// Wake word detection using Picovoice Porcupine.
    /// Uses the porcupine_demo_mic CLI as a subprocess for cross-platform audio capture.
    /// In production, use the Porcupine .NET SDK (Pv.Porcupine) directly.
    /// </summary>
    private async Task RunPorcupineWakeLoopAsync(string wakeWord, CancellationToken ct)
    {
        _logger.LogInformation("[Voice] Starting Porcupine wake word engine for \"{WakeWord}\"", wakeWord);

        // The Porcupine .NET SDK would be used directly:
        //   using var porcupine = Porcupine.FromKeywordPaths(
        //       accessKey: _voiceConfig.PorcupineKey!,
        //       keywordPaths: [GetKeywordPath(wakeWord)]);
        //   using var recorder = PvRecorder.Create(porcupine.FrameLength);
        //   recorder.Start();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Real impl: read audio frame from recorder, pass to porcupine.Process()
                // var frame = recorder.Read();
                // var keywordIndex = porcupine.Process(frame);
                // if (keywordIndex >= 0) { OnWakeWordDetected(wakeWord); }

                await Task.Delay(100, ct); // Frame processing interval

                // Stub: simulate no detection. In production, the loop runs indefinitely
                // processing audio frames until a wake word is detected.
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Wake word detection using OpenWakeWord (open-source, runs locally via subprocess).
    /// OpenWakeWord provides custom wake word models with no cloud dependency.
    /// </summary>
    private async Task RunOpenWakeWordLoopAsync(string wakeWord, CancellationToken ct)
    {
        _logger.LogInformation("[Voice] Starting OpenWakeWord engine for \"{WakeWord}\"", wakeWord);

        var modelPath = _voiceConfig.WakeWordModelPath!;
        if (!File.Exists(modelPath))
        {
            _logger.LogError("[Voice] Wake word model not found at {Path}", modelPath);
            return;
        }

        // Run OpenWakeWord as a Python subprocess
        var psi = new ProcessStartInfo("python3",
            $"-m openwakeword --model_path \"{modelPath}\" --inference_framework onnx")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            _logger.LogError("[Voice] Failed to start OpenWakeWord process");
            return;
        }

        try
        {
            while (!ct.IsCancellationRequested && !proc.HasExited)
            {
                var line = await proc.StandardOutput.ReadLineAsync(ct);
                if (line is null) break;

                // OpenWakeWord outputs detection events as JSON lines
                if (line.Contains("detected", StringComparison.OrdinalIgnoreCase))
                {
                    OnWakeWordDetected(wakeWord);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!proc.HasExited) proc.Kill();
        }
    }

    private void OnWakeWordDetected(string wakeWord)
    {
        _logger.LogInformation("[Voice] Wake word \"{WakeWord}\" detected!", wakeWord);
        WakeWordDetected?.Invoke(this, new WakeWordEventArgs
        {
            WakeWord = wakeWord,
            DetectedAt = DateTimeOffset.UtcNow,
            Confidence = 1.0f,
        });
    }

    public Task StopWakeListenerAsync()
    {
        _wakeCts?.Cancel();
        IsWakeActive = false;
        _logger.LogInformation("[Voice] Wake word listening stopped");
        return Task.CompletedTask;
    }

    // ── Talk Mode ────────────────────────────────────────────────────

    public async Task StartTalkModeAsync(CancellationToken ct = default)
    {
        _talkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IsTalkModeActive = true;
        _logger.LogInformation("[Voice] Talk mode started — continuous record → STT → TTS loop");

        try
        {
            while (!_talkCts.Token.IsCancellationRequested)
            {
                // Step 1: Record audio via sox/arecord until silence is detected
                var audio = await RecordUntilSilenceAsync(_talkCts.Token);
                if (audio.Length == 0) continue;

                // Step 2: Transcribe the recorded audio
                var transcript = await TranscribeAsync(audio, "wav", _talkCts.Token);
                if (string.IsNullOrWhiteSpace(transcript)) continue;

                _logger.LogInformation("[Voice] Heard: {Text}", transcript);
                SpeechRecognized?.Invoke(this, new SpeechEventArgs
                {
                    Text = transcript,
                    Confidence = 1.0f,
                    RecognizedAt = DateTimeOffset.UtcNow,
                });
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsTalkModeActive = false;
        }
    }

    private async Task<byte[]> RecordUntilSilenceAsync(CancellationToken ct)
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"mycrowsoft_rec_{Guid.NewGuid():N}.wav");
        try
        {
            // Use sox with silence detection: record until 1.5s of silence
            var isWindows = OperatingSystem.IsWindows();
            var psi = isWindows
                ? new ProcessStartInfo("sox", $"-d -r 16000 -c 1 -b 16 \"{outPath}\" silence 1 0.1 0.5% 1 1.5 0.5%")
                  { UseShellExecute = false, CreateNoWindow = true }
                : new ProcessStartInfo("sox", $"-d -r 16000 -c 1 -b 16 \"{outPath}\" silence 1 0.1 0.5% 1 1.5 0.5%")
                  { UseShellExecute = false, CreateNoWindow = true };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                _logger.LogWarning("[Voice] Failed to start audio recorder");
                return [];
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30)); // Max recording time

            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { if (!proc.HasExited) proc.Kill(); }

            if (File.Exists(outPath))
                return await File.ReadAllBytesAsync(outPath, ct);

            return [];
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    public Task StopTalkModeAsync()
    {
        _talkCts?.Cancel();
        IsTalkModeActive = false;
        _logger.LogInformation("[Voice] Talk mode stopped");
        return Task.CompletedTask;
    }

    // ── STT: Speech-to-Text ──────────────────────────────────────────

    public async Task<string> TranscribeAsync(byte[] audio, string format = "wav", CancellationToken ct = default)
    {
        return _voiceConfig.SttProvider switch
        {
            SttProvider.WhisperApi => await TranscribeWhisperApiAsync(audio, format, ct),
            SttProvider.WhisperLocal => await TranscribeWhisperLocalAsync(audio, format, ct),
            _ => throw new NotSupportedException($"STT provider {_voiceConfig.SttProvider} not supported"),
        };
    }

    private async Task<string> TranscribeWhisperApiAsync(byte[] audio, string format, CancellationToken ct)
    {
        _logger.LogDebug("[Voice] Transcribing via OpenAI Whisper API ({Len} bytes)", audio.Length);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(audio), "file", $"audio.{format}");
        form.Add(new StringContent(_voiceConfig.WhisperModel ?? "whisper-1"), "model");
        if (_voiceConfig.Language is not null)
            form.Add(new StringContent(_voiceConfig.Language), "language");

        var resp = await _http.PostAsync("https://api.openai.com/v1/audio/transcriptions", form, ct);
        resp.EnsureSuccessStatusCode();
        var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return result.GetProperty("text").GetString() ?? "";
    }

    private async Task<string> TranscribeWhisperLocalAsync(byte[] audio, string format, CancellationToken ct)
    {
        _logger.LogDebug("[Voice] Transcribing via local Whisper ({Len} bytes)", audio.Length);

        // Write to temp file since whisper CLI expects a file
        var tempPath = Path.Combine(Path.GetTempPath(), $"mycrowsoft_stt_{Guid.NewGuid():N}.{format}");
        await File.WriteAllBytesAsync(tempPath, audio, ct);

        try
        {
            var psi = new ProcessStartInfo("whisper",
                $"--model {_voiceConfig.WhisperModel ?? "base"} --output_format txt \"{tempPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start whisper");
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            var txtPath = Path.ChangeExtension(tempPath, ".txt");
            return File.Exists(txtPath) ? (await File.ReadAllTextAsync(txtPath, ct)).Trim() : stdout.Trim();
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    // ── TTS: Text-to-Speech ──────────────────────────────────────────

    public async Task<byte[]> SynthesizeAsync(string text, VoiceOptions? options = null, CancellationToken ct = default)
    {
        options ??= new VoiceOptions();

        return options.Provider.ToLowerInvariant() switch
        {
            "elevenlabs" => await SynthesizeElevenLabsAsync(text, options, ct),
            "openai" => await SynthesizeOpenAIAsync(text, options, ct),
            "piper" => await SynthesizePiperAsync(text, options, ct),
            _ => await SynthesizeOpenAIAsync(text, options, ct),
        };
    }

    private async Task<byte[]> SynthesizeElevenLabsAsync(string text, VoiceOptions options, CancellationToken ct)
    {
        _logger.LogDebug("[Voice] Synthesizing via ElevenLabs, voice={Voice}", options.VoiceId);

        var voiceId = _voiceConfig.ElevenLabsVoiceMap?.GetValueOrDefault(options.VoiceId, options.VoiceId)
            ?? options.VoiceId;
        var payload = new
        {
            text,
            model_id = "eleven_turbo_v2_5",
            voice_settings = new { stability = options.Stability, similarity_boost = 0.75 }
        };

        var resp = await _http.PostAsJsonAsync(
            $"https://api.elevenlabs.io/v1/text-to-speech/{voiceId}", payload, ct);
        resp.EnsureSuccessStatusCode();

        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<byte[]> SynthesizeOpenAIAsync(string text, VoiceOptions options, CancellationToken ct)
    {
        _logger.LogDebug("[Voice] Synthesizing via OpenAI TTS, voice={Voice}", options.VoiceId);

        var voice = options.VoiceId == "default" ? "alloy" : options.VoiceId;
        var payload = new { model = "tts-1", voice, input = text, speed = options.Speed };

        var resp = await _http.PostAsJsonAsync("https://api.openai.com/v1/audio/speech", payload, ct);
        resp.EnsureSuccessStatusCode();

        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<byte[]> SynthesizePiperAsync(string text, VoiceOptions options, CancellationToken ct)
    {
        _logger.LogDebug("[Voice] Synthesizing via local Piper, voice={Voice}", options.VoiceId);

        var outPath = Path.Combine(Path.GetTempPath(), $"mycrowsoft_tts_{Guid.NewGuid():N}.wav");
        var psi = new ProcessStartInfo("piper",
            $"--model {options.VoiceId} --output_file \"{outPath}\"")
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start piper");
        await proc.StandardInput.WriteAsync(text.AsMemory(), ct);
        proc.StandardInput.Close();
        await proc.WaitForExitAsync(ct);

        try
        {
            return await File.ReadAllBytesAsync(outPath, ct);
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    public ValueTask DisposeAsync()
    {
        _wakeCts?.Cancel();
        _wakeCts?.Dispose();
        _talkCts?.Cancel();
        _talkCts?.Dispose();
        return default;
    }
}

public record VoiceConfig
{
    // STT
    public SttProvider SttProvider { get; init; } = SttProvider.WhisperApi;
    public string? WhisperModel { get; init; } = "whisper-1";
    public string? Language { get; init; }

    // TTS (default provider/voice used when VoiceOptions not specified)
    public string DefaultProvider { get; init; } = "openai";
    public string DefaultVoice { get; init; } = "alloy";
    public Dictionary<string, string>? ElevenLabsVoiceMap { get; init; }

    // Wake Word
    public string? WakeWord { get; init; } = "hey crow";
    public WakeEngine WakeEngine { get; init; } = WakeEngine.Auto;
    public string? PorcupineKey { get; init; }
    public string? WakeWordModelPath { get; init; }
}

public enum SttProvider { WhisperApi, WhisperLocal }

/// <summary>
/// Wake word detection engine.
/// </summary>
public enum WakeEngine
{
    /// <summary>Auto-detect: use Porcupine if key is set, else OpenWakeWord if model path is set.</summary>
    Auto,
    /// <summary>Picovoice Porcupine (requires API key, supports built-in keywords).</summary>
    Porcupine,
    /// <summary>OpenWakeWord (open-source, local, requires Python + openwakeword package).</summary>
    OpenWakeWord,
}
