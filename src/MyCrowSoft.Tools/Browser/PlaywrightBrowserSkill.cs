using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Tools.Browser;

/// <summary>
/// Full Playwright browser tool — maps to OpenClaw's browser control.
/// Manages a persistent browser instance with page pool.
/// Supports: navigate, click, type, screenshot, extract, evaluate, scroll, select, upload.
/// </summary>
public sealed class PlaywrightBrowserSkill : CrowSkillBase, IAsyncDisposable
{
    private readonly ILogger<PlaywrightBrowserSkill> _logger;
    private readonly BrowserToolConfig _config;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    // Page pool keyed by session
    private readonly Dictionary<string, IPage> _pages = new();

    public override string Name => "browser";
    public override string Description => "Browse the web: navigate, click, type, screenshot, extract text, run JavaScript.";
    public override string Category => "browser";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": ["navigate", "click", "type", "screenshot", "extract", "evaluate", "scroll", "select", "upload", "wait", "back", "forward", "close"],
                "description": "Browser action to perform"
            },
            "url": { "type": "string", "description": "URL to navigate to (for navigate)" },
            "selector": { "type": "string", "description": "CSS/XPath selector for the target element" },
            "text": { "type": "string", "description": "Text to type or value to select" },
            "script": { "type": "string", "description": "JavaScript to evaluate in the page context" },
            "path": { "type": "string", "description": "File path for upload or screenshot save" },
            "direction": { "type": "string", "enum": ["up", "down"], "description": "Scroll direction" },
            "amount": { "type": "integer", "description": "Scroll amount in pixels (default 500)" },
            "timeout": { "type": "integer", "description": "Action timeout in milliseconds (default 10000)" }
        },
        "required": ["action"]
    }
    """;

    public PlaywrightBrowserSkill(BrowserToolConfig config, ILogger<PlaywrightBrowserSkill> logger)
    {
        _config = config;
        _logger = logger;
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            var input = JsonSerializer.Deserialize<JsonElement>(context.Input);
            var action = input.GetProperty("action").GetString()!;
            var timeout = input.TryGetProperty("timeout", out var t) ? t.GetInt32() : 10_000;

            var page = await GetOrCreatePageAsync(context.AgentId, ct);

            return action switch
            {
                "navigate" => await NavigateAsync(page, input, timeout),
                "click" => await ClickAsync(page, input, timeout),
                "type" => await TypeAsync(page, input, timeout),
                "screenshot" => await ScreenshotAsync(page, input),
                "extract" => await ExtractAsync(page, input, timeout),
                "evaluate" => await EvaluateAsync(page, input),
                "scroll" => await ScrollAsync(page, input),
                "select" => await SelectAsync(page, input, timeout),
                "upload" => await UploadAsync(page, input, timeout),
                "wait" => await WaitAsync(page, input, timeout),
                "back" => await BackAsync(page),
                "forward" => await ForwardAsync(page),
                "close" => await ClosePageAsync(context.AgentId),
                _ => Fail($"Unknown browser action: {action}"),
            };
        }
        catch (TimeoutException)
        {
            return Fail("Browser action timed out");
        }
        catch (PlaywrightException ex)
        {
            return Fail($"Browser error: {ex.Message}");
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
    }

    private async Task<IPage> GetOrCreatePageAsync(string sessionId, CancellationToken ct)
    {
        if (_pages.TryGetValue(sessionId, out var existing) && !existing.IsClosed)
            return existing;

        await EnsureBrowserAsync(ct);

        var page = await _browser!.NewPageAsync();
        page.SetDefaultTimeout(_config.DefaultTimeoutMs);
        _pages[sessionId] = page;

        _logger.LogDebug("[Browser] New page created for session {Id}", sessionId);
        return page;
    }

    private async Task EnsureBrowserAsync(CancellationToken ct)
    {
        if (_browser is not null) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_browser is not null) return;

            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = _config.Headless,
                ExecutablePath = _config.ChromePath,
                Args = ["--no-sandbox", "--disable-dev-shm-usage"],
            });

            _logger.LogInformation("[Browser] Chromium launched (headless={Headless})", _config.Headless);
        }
        finally
        {
            _initLock.Release();
        }
    }

    // ── Actions ──────────────────────────────────────────────────────

    private async Task<SkillResult> NavigateAsync(IPage page, JsonElement input, int timeout)
    {
        var url = input.GetProperty("url").GetString()!;
        _logger.LogDebug("[Browser] Navigate → {Url}", url);

        var response = await page.GotoAsync(url, new PageGotoOptions { Timeout = timeout });
        var title = await page.TitleAsync();
        var status = response?.Status ?? 0;

        return Ok($"Navigated to {url}\nTitle: {title}\nStatus: {status}\nURL: {page.Url}");
    }

    private async Task<SkillResult> ClickAsync(IPage page, JsonElement input, int timeout)
    {
        var selector = input.GetProperty("selector").GetString()!;
        await page.ClickAsync(selector, new PageClickOptions { Timeout = timeout });
        return Ok($"Clicked: {selector}");
    }

    private async Task<SkillResult> TypeAsync(IPage page, JsonElement input, int timeout)
    {
        var selector = input.GetProperty("selector").GetString()!;
        var text = input.GetProperty("text").GetString()!;
        await page.FillAsync(selector, text, new PageFillOptions { Timeout = timeout });
        return Ok($"Typed into {selector}: {text}");
    }

    private async Task<SkillResult> ScreenshotAsync(IPage page, JsonElement input)
    {
        var path = input.TryGetProperty("path", out var p)
            ? p.GetString()!
            : Path.Combine(Path.GetTempPath(), $"mycrowsoft_screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Path = path,
            FullPage = true,
            Type = ScreenshotType.Png,
        });

        return new SkillResult
        {
            Success = true,
            Output = $"Screenshot saved to {path}",
            Attachments = [new MyCrowSoft.Core.Agents.CrowAttachment { FileName = Path.GetFileName(path), Url = path, MimeType = "image/png" }],
        };
    }

    private async Task<SkillResult> ExtractAsync(IPage page, JsonElement input, int timeout)
    {
        if (input.TryGetProperty("selector", out var sel))
        {
            var selector = sel.GetString()!;
            var text = await page.Locator(selector).First.InnerTextAsync(new LocatorInnerTextOptions { Timeout = timeout });
            return Ok(text);
        }

        // Extract all visible text
        var bodyText = await page.Locator("body").InnerTextAsync();
        // Truncate to avoid massive outputs
        if (bodyText.Length > 10_000)
            bodyText = bodyText[..10_000] + "\n\n[...truncated, 10k char limit]";
        return Ok(bodyText);
    }

    private async Task<SkillResult> EvaluateAsync(IPage page, JsonElement input)
    {
        var script = input.GetProperty("script").GetString()!;
        var result = await page.EvaluateAsync<JsonElement>(script);
        return Ok(result.ToString());
    }

    private async Task<SkillResult> ScrollAsync(IPage page, JsonElement input)
    {
        var direction = input.TryGetProperty("direction", out var d) ? d.GetString() : "down";
        var amount = input.TryGetProperty("amount", out var a) ? a.GetInt32() : 500;
        var delta = direction == "up" ? -amount : amount;

        await page.Mouse.WheelAsync(0, delta);
        return Ok($"Scrolled {direction} by {amount}px");
    }

    private async Task<SkillResult> SelectAsync(IPage page, JsonElement input, int timeout)
    {
        var selector = input.GetProperty("selector").GetString()!;
        var value = input.GetProperty("text").GetString()!;
        await page.SelectOptionAsync(selector, value, new PageSelectOptionOptions { Timeout = timeout });
        return Ok($"Selected '{value}' in {selector}");
    }

    private async Task<SkillResult> UploadAsync(IPage page, JsonElement input, int timeout)
    {
        var selector = input.GetProperty("selector").GetString()!;
        var path = input.GetProperty("path").GetString()!;
        await page.SetInputFilesAsync(selector, path, new PageSetInputFilesOptions { Timeout = timeout });
        return Ok($"Uploaded {path} to {selector}");
    }

    private async Task<SkillResult> WaitAsync(IPage page, JsonElement input, int timeout)
    {
        if (input.TryGetProperty("selector", out var sel))
        {
            await page.WaitForSelectorAsync(sel.GetString()!, new PageWaitForSelectorOptions { Timeout = timeout });
            return Ok($"Element appeared: {sel.GetString()}");
        }
        var ms = input.TryGetProperty("amount", out var a) ? a.GetInt32() : 1000;
        await Task.Delay(ms);
        return Ok($"Waited {ms}ms");
    }

    private async Task<SkillResult> BackAsync(IPage page)
    {
        await page.GoBackAsync();
        return Ok($"Navigated back. Now at: {page.Url}");
    }

    private async Task<SkillResult> ForwardAsync(IPage page)
    {
        await page.GoForwardAsync();
        return Ok($"Navigated forward. Now at: {page.Url}");
    }

    private Task<SkillResult> ClosePageAsync(string sessionId)
    {
        if (_pages.TryGetValue(sessionId, out var page))
        {
            _pages.Remove(sessionId);
            return page.CloseAsync().ContinueWith(_ => Ok("Page closed"));
        }
        return Task.FromResult(Ok("No page to close"));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var page in _pages.Values)
        {
            try { await page.CloseAsync(); } catch { }
        }
        _pages.Clear();

        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        _initLock.Dispose();
    }
}

public record BrowserToolConfig
{
    public bool Headless { get; init; } = true;
    public string? ChromePath { get; init; }
    public int DefaultTimeoutMs { get; init; } = 10_000;
}

public record SkillAttachment
{
    public string FileName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string MimeType { get; init; } = "application/octet-stream";
}
