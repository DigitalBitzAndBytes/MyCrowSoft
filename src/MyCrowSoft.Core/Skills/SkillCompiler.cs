using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Core.Skills;

/// <summary>
/// Hot-reload skill compiler — maps to OpenClaw's workspace skill loading.
/// Watches ~/.mycrowsoft/workspace/skills/ for .cs files and compiles them
/// on-the-fly using Roslyn. Skills are loaded into an isolated AssemblyLoadContext
/// so they can be unloaded and reloaded without restarting the gateway.
/// 
/// Workspace skill format:
///   ~/.mycrowsoft/workspace/skills/MySkill.cs
///   - Must contain a class that extends CrowSkillBase
///   - Can reference MyCrowSoft.Core types
///   - Hot-reloaded on file change
/// </summary>
public sealed class SkillCompiler : IDisposable
{
    private readonly string _skillsDir;
    private readonly ISkillRegistry _registry;
    private readonly ILogger<SkillCompiler> _logger;
    private readonly FileSystemWatcher? _watcher;
    private readonly Dictionary<string, SkillLoadContext> _loadedContexts = new();
    private readonly SemaphoreSlim _compileLock = new(1, 1);

    // Reference assemblies needed for compilation
    private readonly MetadataReference[] _references;

    public SkillCompiler(string skillsDir, ISkillRegistry registry, ILogger<SkillCompiler> logger)
    {
        _skillsDir = skillsDir;
        _registry = registry;
        _logger = logger;

        // Collect references from current runtime
        _references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToArray();

        // Set up file watcher if directory exists
        if (Directory.Exists(skillsDir))
        {
            _watcher = new FileSystemWatcher(skillsDir, "*.cs")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                IncludeSubdirectories = true,
            };
            _watcher.Changed += OnSkillFileChanged;
            _watcher.Created += OnSkillFileChanged;
            _watcher.Deleted += OnSkillFileDeleted;
            _watcher.EnableRaisingEvents = true;

            _logger.LogInformation("[SkillCompiler] Watching {Dir} for workspace skills", skillsDir);
        }
    }

    /// <summary>Load all workspace skills from the skills directory.</summary>
    public async Task LoadAllAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(_skillsDir))
        {
            _logger.LogDebug("[SkillCompiler] Skills directory not found: {Dir}", _skillsDir);
            return;
        }

        var files = Directory.GetFiles(_skillsDir, "*.cs", SearchOption.AllDirectories);
        _logger.LogInformation("[SkillCompiler] Found {Count} workspace skill files", files.Length);

        foreach (var file in files)
        {
            await CompileAndRegisterAsync(file, ct);
        }
    }

    /// <summary>Compile a single .cs file and register any CrowSkillBase types found.</summary>
    public async Task CompileAndRegisterAsync(string filePath, CancellationToken ct = default)
    {
        await _compileLock.WaitAsync(ct);
        try
        {
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            _logger.LogDebug("[SkillCompiler] Compiling {File}", filePath);

            // Unload previous version if exists
            if (_loadedContexts.TryGetValue(fileName, out var oldCtx))
            {
                foreach (var skill in oldCtx.LoadedSkills)
                    _registry.Unregister(skill.Name);
                oldCtx.Unload();
                _loadedContexts.Remove(fileName);
            }

            var sourceCode = await File.ReadAllTextAsync(filePath, ct);

            var syntaxTree = CSharpSyntaxTree.ParseText(sourceCode, new CSharpParseOptions(LanguageVersion.CSharp13));
            var compilation = CSharpCompilation.Create(
                assemblyName: $"WorkspaceSkill_{fileName}_{Guid.NewGuid():N}"[..32],
                syntaxTrees: [syntaxTree],
                references: _references,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using var ms = new MemoryStream();
            var emitResult = compilation.Emit(ms);

            if (!emitResult.Success)
            {
                var errors = emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.GetMessage());
                _logger.LogError("[SkillCompiler] Failed to compile {File}:\n  {Errors}",
                    filePath, string.Join("\n  ", errors));
                return;
            }

            // Load into isolated context
            ms.Seek(0, SeekOrigin.Begin);
            var loadContext = new SkillLoadContext(fileName);
            var assembly = loadContext.LoadFromStream(ms);

            // Find and instantiate CrowSkillBase types
            var skillTypes = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && t.IsAssignableTo(typeof(CrowSkillBase)));

            var loaded = new List<ICrowSkill>();
            foreach (var type in skillTypes)
            {
                if (Activator.CreateInstance(type) is ICrowSkill skill)
                {
                    _registry.Register(skill);
                    loaded.Add(skill);
                    _logger.LogInformation("[SkillCompiler] ✅ Loaded workspace skill: {Name} from {File}",
                        skill.Name, Path.GetFileName(filePath));
                }
            }

            if (loaded.Count == 0)
            {
                _logger.LogWarning("[SkillCompiler] No CrowSkillBase types found in {File}", filePath);
                loadContext.Unload();
            }
            else
            {
                loadContext.LoadedSkills = loaded;
                _loadedContexts[fileName] = loadContext;
            }
        }
        finally
        {
            _compileLock.Release();
        }
    }

    private async void OnSkillFileChanged(object sender, FileSystemEventArgs e)
    {
        // Debounce: wait a bit for file write to complete
        await Task.Delay(500);
        try
        {
            _logger.LogInformation("[SkillCompiler] Skill file changed: {File} — reloading", e.Name);
            await CompileAndRegisterAsync(e.FullPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SkillCompiler] Error reloading skill {File}", e.Name);
        }
    }

    private void OnSkillFileDeleted(object sender, FileSystemEventArgs e)
    {
        var fileName = Path.GetFileNameWithoutExtension(e.FullPath);
        if (_loadedContexts.TryGetValue(fileName, out var ctx))
        {
            foreach (var skill in ctx.LoadedSkills)
                _registry.Unregister(skill.Name);
            ctx.Unload();
            _loadedContexts.Remove(fileName);
            _logger.LogInformation("[SkillCompiler] Unloaded skill from deleted file: {File}", e.Name);
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _compileLock.Dispose();
        foreach (var ctx in _loadedContexts.Values)
            ctx.Unload();
        _loadedContexts.Clear();
    }
}

/// <summary>
/// Isolated AssemblyLoadContext for workspace skills.
/// Enables unloading/reloading without restarting the process.
/// </summary>
internal sealed class SkillLoadContext : AssemblyLoadContext
{
    public List<ICrowSkill> LoadedSkills { get; set; } = [];

    public SkillLoadContext(string name) : base(name, isCollectible: true) { }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Fall through to default context for MyCrowSoft.Core and BCL types
        return null;
    }
}
