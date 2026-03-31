using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.ImageGen;

/// <summary>
/// Image generation skill — maps to OpenClaw's image generation capabilities.
/// Uses OpenAI's DALL-E API (or compatible) to generate, edit, and create
/// variations of images from natural language descriptions.
///
/// Actions:
///   - generate   — Generate an image from a text prompt
///   - edit       — Edit an image with a prompt (inpainting)
///   - variations — Create variations of an existing image
/// </summary>
public sealed class ImageGenSkill : CrowSkillBase
{
    private readonly HttpClient _http;
    private readonly ILogger<ImageGenSkill> _logger;

    public override string Name => "image_gen";
    public override string Description =>
        "Generate, edit, or create variations of images using AI (DALL-E / OpenAI Images API).";
    public override string Category => "media";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["generate", "edit", "variations"],
                "description": "Image generation action"
            },
            "prompt": {
                "type": "string",
                "description": "Text description of the desired image"
            },
            "size": {
                "type": "string",
                "enum": ["1024x1024", "1792x1024", "1024x1792", "256x256", "512x512"],
                "description": "Image size (default: 1024x1024)"
            },
            "quality": {
                "type": "string",
                "enum": ["standard", "hd"],
                "description": "Image quality (default: standard)"
            },
            "style": {
                "type": "string",
                "enum": ["natural", "vivid"],
                "description": "Image style (default: vivid)"
            },
            "model": {
                "type": "string",
                "description": "Model to use (default: dall-e-3)"
            },
            "n": {
                "type": "integer",
                "description": "Number of images to generate (default: 1, max: 4)"
            },
            "imageUrl": {
                "type": "string",
                "description": "URL of source image for edit/variations"
            }
        },
        "required": ["action", "prompt"]
    }
    """;

    public ImageGenSkill(HttpClient http, ILogger<ImageGenSkill> logger)
    {
        _http = http;
        _logger = logger;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()!;

            return action switch
            {
                "generate" => await GenerateAsync(root, ct),
                "edit" => await EditAsync(root, ct),
                "variations" => await VariationsAsync(root, ct),
                _ => Fail($"Unknown image_gen action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Fail($"API error: {ex.Message}");
        }
    }

    private async Task<SkillResult> GenerateAsync(JsonElement root, CancellationToken ct)
    {
        var prompt = root.GetProperty("prompt").GetString()!;
        var model = root.TryGetProperty("model", out var m) ? m.GetString() ?? "dall-e-3" : "dall-e-3";
        var size = root.TryGetProperty("size", out var s) ? s.GetString() ?? "1024x1024" : "1024x1024";
        var quality = root.TryGetProperty("quality", out var q) ? q.GetString() ?? "standard" : "standard";
        var style = root.TryGetProperty("style", out var st) ? st.GetString() ?? "vivid" : "vivid";
        var n = root.TryGetProperty("n", out var nc) ? nc.GetInt32() : 1;

        _logger.LogInformation("[ImageGen] Generating {N} image(s): \"{Prompt}\" ({Model}, {Size})", n, prompt, model, size);

        var payload = new
        {
            model,
            prompt,
            n = Math.Clamp(n, 1, 4),
            size,
            quality,
            style,
            response_format = "url",
        };

        var resp = await _http.PostAsJsonAsync("https://api.openai.com/v1/images/generations", payload, ct);
        resp.EnsureSuccessStatusCode();

        var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return FormatImageResponse(result, prompt);
    }

    private async Task<SkillResult> EditAsync(JsonElement root, CancellationToken ct)
    {
        var prompt = root.GetProperty("prompt").GetString()!;
        var imageUrl = root.TryGetProperty("imageUrl", out var u) ? u.GetString() : null;

        if (imageUrl is null)
            return Fail("Image edit requires an 'imageUrl' parameter.");

        _logger.LogInformation("[ImageGen] Editing image with prompt: \"{Prompt}\"", prompt);

        // Download the source image
        var imageBytes = await _http.GetByteArrayAsync(imageUrl, ct);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(imageBytes), "image", "image.png");
        form.Add(new StringContent(prompt), "prompt");
        form.Add(new StringContent("dall-e-2"), "model"); // edit only supports dall-e-2
        var size = root.TryGetProperty("size", out var s) ? s.GetString() ?? "1024x1024" : "1024x1024";
        form.Add(new StringContent(size), "size");

        var resp = await _http.PostAsync("https://api.openai.com/v1/images/edits", form, ct);
        resp.EnsureSuccessStatusCode();

        var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return FormatImageResponse(result, prompt);
    }

    private async Task<SkillResult> VariationsAsync(JsonElement root, CancellationToken ct)
    {
        var imageUrl = root.TryGetProperty("imageUrl", out var u) ? u.GetString() : null;

        if (imageUrl is null)
            return Fail("Variations requires an 'imageUrl' parameter.");

        var n = root.TryGetProperty("n", out var nc) ? nc.GetInt32() : 1;

        _logger.LogInformation("[ImageGen] Creating {N} variation(s)", n);

        var imageBytes = await _http.GetByteArrayAsync(imageUrl, ct);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(imageBytes), "image", "image.png");
        form.Add(new StringContent("dall-e-2"), "model");
        form.Add(new StringContent(Math.Clamp(n, 1, 4).ToString()), "n");
        var size = root.TryGetProperty("size", out var s) ? s.GetString() ?? "1024x1024" : "1024x1024";
        form.Add(new StringContent(size), "size");

        var resp = await _http.PostAsync("https://api.openai.com/v1/images/variations", form, ct);
        resp.EnsureSuccessStatusCode();

        var result = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return FormatImageResponse(result, root.TryGetProperty("prompt", out var p) ? p.GetString() ?? "variation" : "variation");
    }

    private static SkillResult FormatImageResponse(JsonElement result, string prompt)
    {
        if (!result.TryGetProperty("data", out var data))
            return Fail("No image data in API response.");

        var images = data.EnumerateArray().ToList();
        if (images.Count == 0)
            return Fail("API returned no images.");

        var lines = images.Select((img, i) =>
        {
            var url = img.TryGetProperty("url", out var u) ? u.GetString() : null;
            var revisedPrompt = img.TryGetProperty("revised_prompt", out var rp) ? rp.GetString() : null;
            var label = images.Count > 1 ? $"Image {i + 1}" : "Image";
            var line = $"- **{label}**: {url}";
            if (revisedPrompt is not null && revisedPrompt != prompt)
                line += $"\n  _Revised prompt: {revisedPrompt}_";
            return line;
        });

        return Ok($"Generated {images.Count} image(s) for \"{prompt}\":\n{string.Join('\n', lines)}");
    }
}
