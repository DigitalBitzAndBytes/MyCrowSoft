using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Models.Ollama;

/// <summary>
/// Ollama provider — local model execution.
/// Speaks the Ollama API (OpenAI-compatible /v1/chat/completions).
/// Supports llama, mistral, deepseek, gemma, etc.
/// </summary>
public sealed class OllamaProvider : IModelProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly ILogger<OllamaProvider> _logger;

    public string ProviderId => "ollama";

    public OllamaProvider(OllamaOptions options, ILogger<OllamaProvider> logger)
    {
        _logger = logger;
        _http = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default)
    {
        var modelId = request.Config.Model.Replace("ollama/", "");
        _logger.LogDebug("[Ollama] Sending to local model {Model}", modelId);

        var messages = new List<object>
        {
            new { role = "system", content = request.SystemPrompt }
        };
        messages.AddRange(request.Messages.Select(m => (object)new { role = m.Role, content = m.Content }));

        var body = new
        {
            model = modelId,
            messages,
            stream = false,
            options = new { temperature = request.Config.Temperature, num_predict = request.Config.MaxTokens },
        };

        var httpResponse = await _http.PostAsJsonAsync("/api/chat", body, ct);
        httpResponse.EnsureSuccessStatusCode();

        var json = await httpResponse.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var content = doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";

        int evalCount = 0, promptCount = 0;
        if (doc.RootElement.TryGetProperty("eval_count", out var ec)) evalCount = ec.GetInt32();
        if (doc.RootElement.TryGetProperty("prompt_eval_count", out var pc)) promptCount = pc.GetInt32();

        return new ModelResponse
        {
            Content = content,
            StopReason = "stop",
            Usage = new ModelUsage { InputTokens = promptCount, OutputTokens = evalCount },
        };
    }

    public async IAsyncEnumerable<ModelStreamEvent> CompleteStreamingAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var modelId = request.Config.Model.Replace("ollama/", "");

        var messages = new List<object>
        {
            new { role = "system", content = request.SystemPrompt }
        };
        messages.AddRange(request.Messages.Select(m => (object)new { role = m.Role, content = m.Content }));

        var body = new { model = modelId, messages, stream = true };
        var jsonBody = JsonSerializer.Serialize(body);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };

        using var httpResponse = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        httpResponse.EnsureSuccessStatusCode();

        using var stream = await httpResponse.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrEmpty(line)) continue;

            using var doc = JsonDocument.Parse(line);
            var done = doc.RootElement.TryGetProperty("done", out var d) && d.GetBoolean();

            if (doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                var text = content.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    yield return new ModelStreamEvent
                    {
                        Type = ModelStreamEventType.TextDelta,
                        Delta = text
                    };
                }
            }

            if (done)
            {
                yield return new ModelStreamEvent { Type = ModelStreamEventType.MessageEnd };
                break;
            }
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        try
        {
            var httpResponse = await _http.GetAsync("/api/tags", ct);
            httpResponse.EnsureSuccessStatusCode();
            var json = await httpResponse.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            return doc.RootElement.GetProperty("models")
                .EnumerateArray()
                .Select(m => m.GetProperty("name").GetString() ?? "")
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public void Dispose() => _http.Dispose();
}

public record OllamaOptions
{
    public string BaseUrl { get; init; } = "http://localhost:11434";
}
