using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Models.OpenAI;

/// <summary>
/// OpenAI model provider — real HTTP client for the Chat Completions API.
/// Supports GPT-4o, GPT-5.2, o-series reasoning models, and any OpenAI-compatible endpoint.
/// </summary>
public sealed class OpenAIProvider : IModelProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly ILogger<OpenAIProvider> _logger;
    private readonly OpenAIOptions _options;

    public string ProviderId => "openai";

    public OpenAIProvider(OpenAIOptions options, ILogger<OpenAIProvider> logger)
    {
        _options = options;
        _logger = logger;
        _http = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {options.ApiKey}");

        if (options.Organization is not null)
            _http.DefaultRequestHeaders.Add("OpenAI-Organization", options.Organization);
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default)
    {
        var body = BuildRequestBody(request, stream: false);
        _logger.LogDebug("[OpenAI] Sending request to {Model}", request.Config.Model);

        var httpResponse = await _http.PostAsJsonAsync("/v1/chat/completions", body, ct);
        httpResponse.EnsureSuccessStatusCode();

        var json = await httpResponse.Content.ReadAsStringAsync(ct);
        var response = JsonSerializer.Deserialize<OpenAIChatResponse>(json, JsonOpts);

        if (response is null)
            throw new InvalidOperationException("Empty response from OpenAI API");

        return MapResponse(response);
    }

    public async IAsyncEnumerable<ModelStreamEvent> CompleteStreamingAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = BuildRequestBody(request, stream: true);
        var jsonBody = JsonSerializer.Serialize(body, JsonOpts);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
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
            if (line is null) break;
            if (!line.StartsWith("data: ")) continue;

            var data = line["data: ".Length..];
            if (data == "[DONE]")
            {
                yield return new ModelStreamEvent { Type = ModelStreamEventType.MessageEnd };
                break;
            }

            ModelStreamEvent? evt = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var choices = doc.RootElement.GetProperty("choices");
                if (choices.GetArrayLength() == 0) continue;

                var delta = choices[0].GetProperty("delta");

                if (delta.TryGetProperty("content", out var content) && content.GetString() is { } text)
                {
                    evt = new ModelStreamEvent
                    {
                        Type = ModelStreamEventType.TextDelta,
                        Delta = text
                    };
                }
                else if (delta.TryGetProperty("tool_calls", out var toolCalls))
                {
                    var tc = toolCalls[0];
                    if (tc.TryGetProperty("function", out var fn))
                    {
                        if (fn.TryGetProperty("arguments", out var args))
                        {
                            evt = new ModelStreamEvent
                            {
                                Type = ModelStreamEventType.ToolUseDelta,
                                Delta = args.GetString()
                            };
                        }
                    }
                }
            }
            catch { /* skip malformed SSE */ }

            if (evt is not null)
                yield return evt;
        }
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<string> models =
        [
            "gpt-4o",
            "gpt-4o-mini",
            "gpt-5.2",
            "o3",
            "o4-mini",
        ];
        return Task.FromResult(models);
    }

    private object BuildRequestBody(ModelRequest request, bool stream)
    {
        var modelId = ResolveModel(request.Config.Model);

        var messages = new List<object>();

        // System message
        messages.Add(new { role = "system", content = request.SystemPrompt });

        // Conversation messages
        foreach (var m in request.Messages)
        {
            messages.Add(new { role = m.Role, content = m.Content });
        }

        var body = new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["messages"] = messages,
            ["max_completion_tokens"] = request.Config.MaxTokens,
        };

        if (stream)
            body["stream"] = true;

        if (request.Config.Temperature is >= 0 and <= 2)
            body["temperature"] = request.Config.Temperature;

        // Tool definitions (OpenAI function calling format)
        if (request.Tools is { Count: > 0 })
        {
            body["tools"] = request.Tools.Select(t => new
            {
                type = "function",
                function = new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = JsonSerializer.Deserialize<JsonElement>(t.InputSchema),
                }
            }).ToList();
        }

        // Reasoning effort for o-series models
        if (modelId.StartsWith("o") && request.Config.ThinkingLevel != ThinkingLevel.Off)
        {
            body["reasoning_effort"] = request.Config.ThinkingLevel switch
            {
                ThinkingLevel.Minimal or ThinkingLevel.Low => "low",
                ThinkingLevel.Medium => "medium",
                _ => "high",
            };
        }

        return body;
    }

    private static ModelResponse MapResponse(OpenAIChatResponse response)
    {
        var choice = response.Choices?.FirstOrDefault();
        var message = choice?.Message;

        var toolCalls = message?.ToolCalls?.Select(tc => new ModelToolCall
        {
            Id = tc.Id ?? Guid.NewGuid().ToString(),
            Name = tc.Function?.Name ?? "",
            Input = tc.Function?.Arguments ?? "{}",
        }).ToList();

        return new ModelResponse
        {
            Content = message?.Content ?? "",
            ToolCalls = toolCalls?.Count > 0 ? toolCalls : null,
            StopReason = choice?.FinishReason,
            Usage = new ModelUsage
            {
                InputTokens = response.Usage?.PromptTokens ?? 0,
                OutputTokens = response.Usage?.CompletionTokens ?? 0,
                CostUsd = EstimateCost(response.Model, response.Usage),
            }
        };
    }

    private static string ResolveModel(string model)
    {
        var slash = model.IndexOf('/');
        return slash >= 0 ? model[(slash + 1)..] : model;
    }

    private static decimal? EstimateCost(string? model, OpenAIUsage? usage)
    {
        if (usage is null || model is null) return null;

        var (inputCost, outputCost) = model switch
        {
            var m when m.Contains("gpt-5") => (5.0m, 15.0m),
            var m when m.Contains("gpt-4o-mini") => (0.15m, 0.60m),
            var m when m.Contains("gpt-4o") => (2.50m, 10.0m),
            var m when m.StartsWith("o3") => (10.0m, 40.0m),
            var m when m.StartsWith("o4-mini") => (1.10m, 4.40m),
            _ => (2.50m, 10.0m),
        };

        return (usage.PromptTokens * inputCost / 1_000_000m)
             + (usage.CompletionTokens * outputCost / 1_000_000m);
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Dispose() => _http.Dispose();
}

public record OpenAIOptions
{
    public required string ApiKey { get; init; }
    public string BaseUrl { get; init; } = "https://api.openai.com";
    public string? Organization { get; init; }
}

// --- Response types ---

internal record OpenAIChatResponse
{
    public string? Id { get; init; }
    public string? Model { get; init; }
    public List<OpenAIChoice>? Choices { get; init; }
    public OpenAIUsage? Usage { get; init; }
}

internal record OpenAIChoice
{
    public int Index { get; init; }
    public OpenAIChatMessage? Message { get; init; }
    public string? FinishReason { get; init; }
}

internal record OpenAIChatMessage
{
    public string? Role { get; init; }
    public string? Content { get; init; }
    public List<OpenAIToolCall>? ToolCalls { get; init; }
}

internal record OpenAIToolCall
{
    public string? Id { get; init; }
    public string? Type { get; init; }
    public OpenAIFunctionCall? Function { get; init; }
}

internal record OpenAIFunctionCall
{
    public string? Name { get; init; }
    public string? Arguments { get; init; }
}

internal record OpenAIUsage
{
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    public int TotalTokens { get; init; }
}
