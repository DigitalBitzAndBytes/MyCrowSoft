using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Models.Anthropic;

/// <summary>
/// Anthropic model provider — real HTTP client for the Claude Messages API.
/// Supports Claude Opus 4.5, Sonnet 4.5, Haiku 4.5.
/// Handles tool use, extended thinking, streaming, and OAuth/API key auth.
/// </summary>
public sealed class AnthropicProvider : IModelProvider, IDisposable
{
    private const string BaseUrl = "https://api.anthropic.com/v1";
    private const string ApiVersion = "2023-06-01";

    private readonly HttpClient _http;
    private readonly ILogger<AnthropicProvider> _logger;
    private readonly AnthropicOptions _options;

    public string ProviderId => "anthropic";

    public AnthropicProvider(AnthropicOptions options, ILogger<AnthropicProvider> logger)
    {
        _options = options;
        _logger = logger;
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        _http.DefaultRequestHeaders.Add("x-api-key", options.ApiKey);
        _http.DefaultRequestHeaders.Add("anthropic-version", ApiVersion);

        if (options.EnableBetaFeatures)
            _http.DefaultRequestHeaders.Add("anthropic-beta", "extended-thinking-2025-04-11");
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default)
    {
        var body = BuildRequestBody(request, stream: false);

        _logger.LogDebug("[Anthropic] Sending request to {Model}", request.Config.Model);

        var httpResponse = await _http.PostAsJsonAsync("/v1/messages", body, ct);
        httpResponse.EnsureSuccessStatusCode();

        var json = await httpResponse.Content.ReadAsStringAsync(ct);
        var response = JsonSerializer.Deserialize<AnthropicMessagesResponse>(json, JsonOpts);

        if (response is null)
            throw new InvalidOperationException("Empty response from Anthropic API");

        return MapResponse(response);
    }

    public async IAsyncEnumerable<ModelStreamEvent> CompleteStreamingAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = BuildRequestBody(request, stream: true);
        var jsonBody = JsonSerializer.Serialize(body, JsonOpts);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/messages")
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
            if (data == "[DONE]") break;

            ModelStreamEvent? evt = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var type = doc.RootElement.GetProperty("type").GetString();

                evt = type switch
                {
                    "content_block_delta" => ParseContentDelta(doc.RootElement),
                    "message_delta" => ParseMessageDelta(doc.RootElement),
                    "message_stop" => new ModelStreamEvent { Type = ModelStreamEventType.MessageEnd },
                    _ => null
                };
            }
            catch { /* skip malformed SSE events */ }

            if (evt is not null)
                yield return evt;
        }
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<string> models =
        [
            "claude-opus-4-6",
            "claude-opus-4-5-20250929",
            "claude-sonnet-4-5-20250929",
            "claude-haiku-4-5-20251001",
        ];
        return Task.FromResult(models);
    }

    private object BuildRequestBody(ModelRequest request, bool stream)
    {
        var modelId = ResolveModel(request.Config.Model);

        var messages = request.Messages.Select(m => new
        {
            role = m.Role == "tool" ? "user" : m.Role,
            content = m.Content,
        }).ToList();

        var body = new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["max_tokens"] = request.Config.MaxTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = messages,
        };

        if (stream)
            body["stream"] = true;

        if (request.Config.Temperature is >= 0 and <= 1)
            body["temperature"] = request.Config.Temperature;

        // Tool definitions
        if (request.Tools is { Count: > 0 })
        {
            body["tools"] = request.Tools.Select(t => new
            {
                name = t.Name,
                description = t.Description,
                input_schema = JsonSerializer.Deserialize<JsonElement>(t.InputSchema),
            }).ToList();
        }

        // Extended thinking
        if (request.Config.ThinkingLevel != ThinkingLevel.Off)
        {
            var budget = request.Config.ThinkingLevel switch
            {
                ThinkingLevel.Minimal => 1024,
                ThinkingLevel.Low => 4096,
                ThinkingLevel.Medium => 8192,
                ThinkingLevel.High => 16384,
                ThinkingLevel.XHigh => 32768,
                _ => 0,
            };

            if (budget > 0)
            {
                body["thinking"] = new { type = "enabled", budget_tokens = budget };
                // Extended thinking requires temperature = 1
                body["temperature"] = 1.0f;
            }
        }

        return body;
    }

    private static ModelResponse MapResponse(AnthropicMessagesResponse response)
    {
        var textBlocks = response.Content?
            .Where(b => b.Type == "text")
            .Select(b => b.Text ?? "")
            .ToList() ?? [];

        var toolCalls = response.Content?
            .Where(b => b.Type == "tool_use")
            .Select(b => new ModelToolCall
            {
                Id = b.Id ?? Guid.NewGuid().ToString(),
                Name = b.Name ?? "",
                Input = b.Input?.GetRawText() ?? "{}",
            })
            .ToList();

        return new ModelResponse
        {
            Content = string.Join("\n", textBlocks),
            ToolCalls = toolCalls?.Count > 0 ? toolCalls : null,
            StopReason = response.StopReason,
            Usage = new ModelUsage
            {
                InputTokens = response.Usage?.InputTokens ?? 0,
                OutputTokens = response.Usage?.OutputTokens ?? 0,
                CostUsd = EstimateCost(response.Model, response.Usage),
            }
        };
    }

    private static ModelStreamEvent? ParseContentDelta(JsonElement root)
    {
        var delta = root.GetProperty("delta");
        var type = delta.GetProperty("type").GetString();

        return type switch
        {
            "text_delta" => new ModelStreamEvent
            {
                Type = ModelStreamEventType.TextDelta,
                Delta = delta.GetProperty("text").GetString()
            },
            "input_json_delta" => new ModelStreamEvent
            {
                Type = ModelStreamEventType.ToolUseDelta,
                Delta = delta.GetProperty("partial_json").GetString()
            },
            _ => null
        };
    }

    private static ModelStreamEvent? ParseMessageDelta(JsonElement root)
    {
        var delta = root.GetProperty("delta");
        var usage = root.TryGetProperty("usage", out var u) ? new ModelUsage
        {
            OutputTokens = u.TryGetProperty("output_tokens", out var ot) ? ot.GetInt32() : 0,
        } : null;

        return new ModelStreamEvent
        {
            Type = ModelStreamEventType.MessageEnd,
            Usage = usage,
        };
    }

    private static string ResolveModel(string model)
    {
        // Strip provider prefix: "anthropic/claude-opus-4-5" → "claude-opus-4-5"
        var slash = model.IndexOf('/');
        var id = slash >= 0 ? model[(slash + 1)..] : model;

        // Map aliases to actual model strings
        return id switch
        {
            "claude-opus-4-5" or "claude-opus-4.5" => "claude-opus-4-5-20250929",
            "claude-sonnet-4-5" or "claude-sonnet-4.5" => "claude-sonnet-4-5-20250929",
            "claude-haiku-4-5" or "claude-haiku-4.5" => "claude-haiku-4-5-20251001",
            _ => id,
        };
    }

    private static decimal? EstimateCost(string? model, AnthropicUsage? usage)
    {
        if (usage is null || model is null) return null;

        // Approximate pricing per 1M tokens (input/output)
        var (inputCost, outputCost) = model switch
        {
            var m when m.Contains("opus") => (15.0m, 75.0m),
            var m when m.Contains("sonnet") => (3.0m, 15.0m),
            var m when m.Contains("haiku") => (0.80m, 4.0m),
            _ => (3.0m, 15.0m),
        };

        return (usage.InputTokens * inputCost / 1_000_000m)
             + (usage.OutputTokens * outputCost / 1_000_000m);
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Dispose() => _http.Dispose();
}

public record AnthropicOptions
{
    public required string ApiKey { get; init; }
    public bool EnableBetaFeatures { get; init; }
}

// --- API response types ---

internal record AnthropicMessagesResponse
{
    public string? Id { get; init; }
    public string? Type { get; init; }
    public string? Role { get; init; }
    public string? Model { get; init; }
    public List<AnthropicContentBlock>? Content { get; init; }
    public string? StopReason { get; init; }
    public AnthropicUsage? Usage { get; init; }
}

internal record AnthropicContentBlock
{
    public string? Type { get; init; }
    public string? Text { get; init; }
    public string? Id { get; init; }
    public string? Name { get; init; }
    public JsonElement? Input { get; init; }
}

internal record AnthropicUsage
{
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int? CacheCreationInputTokens { get; init; }
    public int? CacheReadInputTokens { get; init; }
}
