using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Skills.Web;

/// <summary>
/// Web search skill — maps to OpenClaw's web search capabilities.
/// Searches the web using Brave Search API, Bing Search API, or SearXNG.
///
/// Auth: BRAVE_API_KEY or BING_API_KEY env var, or falls back to SearXNG instance.
/// </summary>
public sealed class WebSearchSkill : CrowSkillBase
{
    private readonly HttpClient _http;
    private readonly ILogger<WebSearchSkill>? _logger;

    public override string Name => "web_search";
    public override string Description =>
        "Search the web and return results. Uses Brave Search, Bing, or SearXNG.";
    public override string Category => "web";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "query": { "type": "string", "description": "Search query" },
            "count": { "type": "integer", "description": "Number of results (default: 5, max: 10)" }
        },
        "required": ["query"]
    }
    """;

    public WebSearchSkill(HttpClient? http = null, ILogger<WebSearchSkill>? logger = null)
    {
        _http = http ?? new HttpClient();
        _logger = logger;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var query = root.GetProperty("query").GetString()!;
            var count = root.TryGetProperty("count", out var c) ? Math.Clamp(c.GetInt32(), 1, 10) : 5;

            // Try Brave Search first, then Bing, then SearXNG
            var braveKey = Environment.GetEnvironmentVariable("BRAVE_API_KEY");
            if (braveKey is not null)
                return await BraveSearchAsync(query, count, braveKey, ct);

            var bingKey = Environment.GetEnvironmentVariable("BING_API_KEY");
            if (bingKey is not null)
                return await BingSearchAsync(query, count, bingKey, ct);

            var searxUrl = Environment.GetEnvironmentVariable("SEARXNG_URL");
            if (searxUrl is not null)
                return await SearXNGSearchAsync(query, count, searxUrl, ct);

            return Fail("No search API configured. Set BRAVE_API_KEY, BING_API_KEY, or SEARXNG_URL environment variable.");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Fail($"Search request failed: {ex.Message}");
        }
    }

    private async Task<SkillResult> BraveSearchAsync(string query, int count, string apiKey, CancellationToken ct)
    {
        var url = $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(query)}&count={count}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Subscription-Token", apiKey);
        request.Headers.Add("Accept", "application/json");

        var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var results = json.GetProperty("web").GetProperty("results");

        var lines = new List<string>();
        foreach (var r in results.EnumerateArray().Take(count))
        {
            var title = r.GetProperty("title").GetString();
            var resultUrl = r.GetProperty("url").GetString();
            var desc = r.TryGetProperty("description", out var d) ? d.GetString() : "";
            lines.Add($"- **{title}**\n  {resultUrl}\n  {desc}");
        }

        return Ok($"Search results for '{query}':\n\n{string.Join("\n\n", lines)}");
    }

    private async Task<SkillResult> BingSearchAsync(string query, int count, string apiKey, CancellationToken ct)
    {
        var url = $"https://api.bing.microsoft.com/v7.0/search?q={Uri.EscapeDataString(query)}&count={count}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Ocp-Apim-Subscription-Key", apiKey);

        var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        var lines = new List<string>();
        if (json.TryGetProperty("webPages", out var pages))
        {
            foreach (var r in pages.GetProperty("value").EnumerateArray().Take(count))
            {
                var title = r.GetProperty("name").GetString();
                var resultUrl = r.GetProperty("url").GetString();
                var snippet = r.TryGetProperty("snippet", out var s) ? s.GetString() : "";
                lines.Add($"- **{title}**\n  {resultUrl}\n  {snippet}");
            }
        }

        return Ok(lines.Count > 0
            ? $"Search results for '{query}':\n\n{string.Join("\n\n", lines)}"
            : $"No results found for '{query}'.");
    }

    private async Task<SkillResult> SearXNGSearchAsync(string query, int count, string baseUrl, CancellationToken ct)
    {
        var url = $"{baseUrl.TrimEnd('/')}/search?q={Uri.EscapeDataString(query)}&format=json&categories=general";

        var response = await _http.GetFromJsonAsync<JsonElement>(url, ct);
        var results = response.GetProperty("results");

        var lines = new List<string>();
        foreach (var r in results.EnumerateArray().Take(count))
        {
            var title = r.GetProperty("title").GetString();
            var resultUrl = r.GetProperty("url").GetString();
            var content = r.TryGetProperty("content", out var c) ? c.GetString() : "";
            lines.Add($"- **{title}**\n  {resultUrl}\n  {content}");
        }

        return Ok(lines.Count > 0
            ? $"Search results for '{query}':\n\n{string.Join("\n\n", lines)}"
            : $"No results found for '{query}'.");
    }
}

/// <summary>
/// Web fetch skill — maps to OpenClaw's web fetch / URL scraping capability.
/// Fetches a URL and returns the content as cleaned text/markdown.
/// </summary>
public sealed class WebFetchSkill : CrowSkillBase
{
    private readonly HttpClient _http;

    public override string Name => "web_fetch";
    public override string Description =>
        "Fetch a web page URL and return its content as cleaned text. Useful for reading articles, docs, or API responses.";
    public override string Category => "web";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "url": { "type": "string", "description": "URL to fetch" },
            "maxLength": { "type": "integer", "description": "Max content length to return (default: 8000)" }
        },
        "required": ["url"]
    }
    """;

    public WebFetchSkill(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MyCrowSoft/1.0");
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var url = root.GetProperty("url").GetString()!;
            var maxLength = root.TryGetProperty("maxLength", out var ml) ? ml.GetInt32() : 8000;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                return Fail("Invalid URL. Must be an absolute HTTP or HTTPS URL.");

            using var response = await _http.GetAsync(uri, ct);
            response.EnsureSuccessStatusCode();

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            var body = await response.Content.ReadAsStringAsync(ct);

            string content;
            if (contentType.Contains("json"))
            {
                // Pretty-print JSON
                try
                {
                    var jsonDoc = JsonDocument.Parse(body);
                    content = JsonSerializer.Serialize(jsonDoc, new JsonSerializerOptions { WriteIndented = true });
                }
                catch
                {
                    content = body;
                }
            }
            else if (contentType.Contains("html"))
            {
                content = StripHtml(body);
            }
            else
            {
                content = body;
            }

            if (content.Length > maxLength)
                content = content[..maxLength] + "\n\n... (truncated)";

            return Ok($"Content from {url} ({contentType}, {body.Length} chars):\n\n{content}");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Fail($"Fetch failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return Fail("Request timed out.");
        }
    }

    private static string StripHtml(string html)
    {
        // Remove script/style blocks
        html = Regex.Replace(html, @"<(script|style)[^>]*>[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
        // Remove HTML tags
        html = Regex.Replace(html, @"<[^>]+>", " ");
        // Decode common entities
        html = html.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
                    .Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&nbsp;", " ");
        // Collapse whitespace
        html = Regex.Replace(html, @"\s+", " ");
        // Collapse blank lines
        html = Regex.Replace(html, @"\n{3,}", "\n\n");
        return html.Trim();
    }
}
