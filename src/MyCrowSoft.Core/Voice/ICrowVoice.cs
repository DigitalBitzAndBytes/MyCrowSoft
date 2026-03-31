using System.Net.Http.Json;

namespace MyCrowSoft.Core.Voice;

/// <summary>
/// Voice system — maps to OpenClaw's Voice Wake + Talk Mode.
/// Voice Wake: always-on wake word detection ("Hey Edgar", "Hey Crow").
/// Talk Mode: continuous conversation with ElevenLabs TTS + Whisper STT.
/// </summary>
public interface ICrowVoice
{
    /// <summary>Whether voice wake is currently active.</summary>
    bool IsWakeActive { get; }

    /// <summary>Whether talk mode (continuous conversation) is active.</summary>
    bool IsTalkModeActive { get; }

    /// <summary>Start listening for the wake word.</summary>
    Task StartWakeListenerAsync(string wakeWord, CancellationToken ct = default);

    /// <summary>Stop wake word listener.</summary>
    Task StopWakeListenerAsync();

    /// <summary>Start talk mode (continuous STT → agent → TTS loop).</summary>
    Task StartTalkModeAsync(CancellationToken ct = default);

    /// <summary>Stop talk mode.</summary>
    Task StopTalkModeAsync();

    /// <summary>Speech-to-text: transcribe audio to text.</summary>
    Task<string> TranscribeAsync(byte[] audio, string format = "wav", CancellationToken ct = default);

    /// <summary>Text-to-speech: synthesize text to audio.</summary>
    Task<byte[]> SynthesizeAsync(string text, VoiceOptions? options = null, CancellationToken ct = default);

    /// <summary>Fired when wake word is detected.</summary>
    event EventHandler<WakeWordEventArgs>? WakeWordDetected;

    /// <summary>Fired when speech is recognized in talk mode.</summary>
    event EventHandler<SpeechEventArgs>? SpeechRecognized;
}

public record VoiceOptions
{
    public string VoiceId { get; init; } = "default";
    public string Provider { get; init; } = "elevenlabs"; // elevenlabs, azure, system
    public float Speed { get; init; } = 1.0f;
    public float Stability { get; init; } = 0.5f;
    public string OutputFormat { get; init; } = "mp3";
}

public class WakeWordEventArgs : EventArgs
{
    public required string WakeWord { get; init; }
    public required DateTimeOffset DetectedAt { get; init; }
    public float Confidence { get; init; }
}

public class SpeechEventArgs : EventArgs
{
    public required string Text { get; init; }
    public required DateTimeOffset RecognizedAt { get; init; }
    public float Confidence { get; init; }
    public bool IsFinal { get; init; }
}

/// <summary>
/// ElevenLabs TTS provider.
/// </summary>
public sealed class ElevenLabsVoice : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _apiKey;

    public ElevenLabsVoice(string apiKey)
    {
        _apiKey = apiKey;
        _http = new HttpClient { BaseAddress = new Uri("https://api.elevenlabs.io") };
        _http.DefaultRequestHeaders.Add("xi-api-key", apiKey);
    }

    public async Task<byte[]> SynthesizeAsync(string text, string voiceId = "21m00Tcm4TlvDq8ikWAM",
        CancellationToken ct = default)
    {
        var body = new
        {
            text,
            model_id = "eleven_turbo_v2_5",
            voice_settings = new { stability = 0.5, similarity_boost = 0.75 }
        };

        var response = await _http.PostAsJsonAsync($"/v1/text-to-speech/{voiceId}", body, ct);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Whisper STT provider (via OpenAI API).
/// </summary>
public sealed class WhisperStt : IDisposable
{
    private readonly HttpClient _http;

    public WhisperStt(string apiKey)
    {
        _http = new HttpClient { BaseAddress = new Uri("https://api.openai.com") };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
    }

    public async Task<string> TranscribeAsync(byte[] audio, string format = "wav",
        CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(audio), "file", $"audio.{format}");
        content.Add(new StringContent("whisper-1"), "model");

        var response = await _http.PostAsync("/v1/audio/transcriptions", content, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("text").GetString() ?? "";
    }

    public void Dispose() => _http.Dispose();
}
