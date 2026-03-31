using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Skills;

/// <summary>
/// CrowHub client — maps to OpenClaw's ClawdHub registry.
/// CrowHub is a community skill registry where users can publish and discover skills.
/// This client handles:
///   - Browsing available skills
///   - Installing skills by name or URL
///   - Checking for skill updates
///   - Publishing skills
/// 
/// Skills are installed to ~/.mycrowsoft/workspace/skills/hub/
/// </summary>
public sealed class CrowHubClient
{
    private readonly HttpClient _http;
    private readonly string _hubBaseUrl;
    private readonly string _installDir;
    private readonly ISkillRegistry _registry;
    private readonly ILogger<CrowHubClient> _logger;

    public CrowHubClient(
        HttpClient http, string hubBaseUrl, string installDir,
        ISkillRegistry registry, ILogger<CrowHubClient> logger)
    {
        _http = http;
        _hubBaseUrl = hubBaseUrl.TrimEnd('/');
        _installDir = installDir;
        _registry = registry;
        _logger = logger;

        Directory.CreateDirectory(installDir);
    }

    /// <summary>Search for skills on CrowHub.</summary>
    public async Task<IReadOnlyList<HubSkillInfo>> SearchAsync(
        string? query = null, string? category = null, CancellationToken ct = default)
    {
        var url = $"{_hubBaseUrl}/api/v1/skills?";
        if (query is not null) url += $"q={Uri.EscapeDataString(query)}&";
        if (category is not null) url += $"category={Uri.EscapeDataString(category)}&";

        _logger.LogDebug("[CrowHub] Searching: {Url}", url);

        var response = await _http.GetFromJsonAsync<HubSearchResult>(url, ct);
        return response?.Skills ?? [];
    }

    /// <summary>Get details for a specific skill.</summary>
    public async Task<HubSkillInfo?> GetSkillInfoAsync(string skillName, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<HubSkillInfo>(
                $"{_hubBaseUrl}/api/v1/skills/{Uri.EscapeDataString(skillName)}", ct);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>Install a skill from CrowHub.</summary>
    public async Task<bool> InstallAsync(string skillName, string? version = null, CancellationToken ct = default)
    {
        _logger.LogInformation("[CrowHub] Installing skill: {Name}", skillName);

        var info = await GetSkillInfoAsync(skillName, ct);
        if (info is null)
        {
            _logger.LogError("[CrowHub] Skill '{Name}' not found on CrowHub", skillName);
            return false;
        }

        var targetVersion = version ?? info.LatestVersion;
        var downloadUrl = $"{_hubBaseUrl}/api/v1/skills/{Uri.EscapeDataString(skillName)}/download?version={targetVersion}";

        var response = await _http.GetAsync(downloadUrl, ct);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("[CrowHub] Failed to download {Name}@{Version}: {Status}",
                skillName, targetVersion, response.StatusCode);
            return false;
        }

        // Install to hub directory
        var skillDir = Path.Combine(_installDir, skillName);
        Directory.CreateDirectory(skillDir);

        var content = await response.Content.ReadAsStringAsync(ct);

        // Handle different package formats
        if (info.Format == "single-file")
        {
            var filePath = Path.Combine(skillDir, $"{skillName}.cs");
            await File.WriteAllTextAsync(filePath, content, ct);
        }
        else
        {
            // Multi-file: content is a JSON manifest with files
            var manifest = JsonSerializer.Deserialize<HubSkillManifest>(content);
            if (manifest?.Files is not null)
            {
                foreach (var file in manifest.Files)
                {
                    var filePath = Path.Combine(skillDir, file.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                    await File.WriteAllTextAsync(filePath, file.Value, ct);
                }
            }
        }

        // Write version metadata
        await File.WriteAllTextAsync(
            Path.Combine(skillDir, ".crowhub.json"),
            JsonSerializer.Serialize(new
            {
                name = skillName,
                version = targetVersion,
                installedAt = DateTimeOffset.UtcNow,
                source = _hubBaseUrl,
            }),
            ct);

        _logger.LogInformation("[CrowHub] ✅ Installed {Name}@{Version} to {Dir}",
            skillName, targetVersion, skillDir);

        // The SkillCompiler's FileSystemWatcher will pick up the new files
        // and compile/register them automatically
        return true;
    }

    /// <summary>Check for updates to installed hub skills.</summary>
    public async Task<IReadOnlyList<SkillUpdateInfo>> CheckUpdatesAsync(CancellationToken ct = default)
    {
        var updates = new List<SkillUpdateInfo>();

        if (!Directory.Exists(_installDir)) return updates;

        foreach (var skillDir in Directory.GetDirectories(_installDir))
        {
            var metaPath = Path.Combine(skillDir, ".crowhub.json");
            if (!File.Exists(metaPath)) continue;

            var meta = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(metaPath, ct));
            var name = meta.GetProperty("name").GetString()!;
            var currentVersion = meta.GetProperty("version").GetString()!;

            var info = await GetSkillInfoAsync(name, ct);
            if (info is not null && info.LatestVersion != currentVersion)
            {
                updates.Add(new SkillUpdateInfo
                {
                    Name = name,
                    CurrentVersion = currentVersion,
                    LatestVersion = info.LatestVersion,
                });
            }
        }

        return updates;
    }

    /// <summary>Uninstall a hub skill.</summary>
    public Task<bool> UninstallAsync(string skillName, CancellationToken ct = default)
    {
        var skillDir = Path.Combine(_installDir, skillName);
        if (!Directory.Exists(skillDir))
        {
            _logger.LogWarning("[CrowHub] Skill '{Name}' not installed", skillName);
            return Task.FromResult(false);
        }

        // Unregister from skill registry
        _registry.Unregister(skillName);

        Directory.Delete(skillDir, recursive: true);
        _logger.LogInformation("[CrowHub] Uninstalled {Name}", skillName);
        return Task.FromResult(true);
    }
}

// ── Hub API Models ───────────────────────────────────────────────────

public record HubSearchResult
{
    public IReadOnlyList<HubSkillInfo> Skills { get; init; } = [];
    public int TotalCount { get; init; }
}

public record HubSkillInfo
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
    public string Category { get; init; } = "";
    public string LatestVersion { get; init; } = "1.0.0";
    public string Format { get; init; } = "single-file";
    public int Downloads { get; init; }
    public float Rating { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public string[] Tags { get; init; } = [];
}

public record HubSkillManifest
{
    public Dictionary<string, string> Files { get; init; } = new();
    public string EntryPoint { get; init; } = "";
}

public record SkillUpdateInfo
{
    public string Name { get; init; } = "";
    public string CurrentVersion { get; init; } = "";
    public string LatestVersion { get; init; } = "";
}
