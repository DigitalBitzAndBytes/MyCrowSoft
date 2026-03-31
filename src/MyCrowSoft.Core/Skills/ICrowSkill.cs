using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Memory;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Sessions;

namespace MyCrowSoft.Core.Skills;

/// <summary>
/// Skill interface — maps to OpenClaw's skills platform.
/// Bundled, managed, and workspace skills with hot-reload.
/// Skills are the agent's hands — they let it interact with the world.
/// </summary>
public interface ICrowSkill
{
    /// <summary>Skill name (used in tool calls).</summary>
    string Name { get; }

    /// <summary>Human-readable description.</summary>
    string Description { get; }

    /// <summary>Skill category (e.g., "communication", "filesystem", "browser").</summary>
    string Category { get; }

    /// <summary>Whether this skill is enabled.</summary>
    bool IsEnabled { get; }

    /// <summary>Execute the skill with the given context.</summary>
    Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default);

    /// <summary>Convert to model tool definition for the LLM.</summary>
    ModelToolDefinition ToToolDefinition();
}

public record SkillContext
{
    public required string AgentId { get; init; }
    public required string Input { get; init; }
    public required CrowMessage Message { get; init; }
    public required ICrowSession Session { get; init; }
    public required ICrowMemory Memory { get; init; }
    public IReadOnlyDictionary<string, string>? Parameters { get; init; }
}

public record SkillResult
{
    public required string Output { get; init; }
    public bool Success { get; init; } = true;
    public IReadOnlyList<CrowAttachment>? Attachments { get; init; }
    public IReadOnlyDictionary<string, object>? Metadata { get; init; }
}

/// <summary>
/// Skill registry — manages skill discovery, installation, and hot-reload.
/// Maps to OpenClaw's ClawdHub skill registry.
/// </summary>
public interface ISkillRegistry
{
    /// <summary>All registered skills.</summary>
    IReadOnlyList<ICrowSkill> Skills { get; }

    /// <summary>Register a skill.</summary>
    void Register(ICrowSkill skill);

    /// <summary>Unregister a skill by name.</summary>
    bool Unregister(string name);

    /// <summary>Get a skill by name.</summary>
    ICrowSkill? Get(string name);

    /// <summary>Install a skill from CrowHub (the skill registry).</summary>
    Task<ICrowSkill> InstallFromHubAsync(string skillId, CancellationToken ct = default);

    /// <summary>Load workspace skills from disk (~/.mycrowsoft/workspace/skills/).</summary>
    Task LoadWorkspaceSkillsAsync(string workspacePath, CancellationToken ct = default);
}

/// <summary>
/// Base class for implementing skills with common patterns.
/// </summary>
public abstract class CrowSkillBase : ICrowSkill
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public virtual string Category => "general";
    public virtual bool IsEnabled => true;

    /// <summary>JSON schema for the tool input.</summary>
    protected abstract string InputSchema { get; }

    public abstract Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default);

    public ModelToolDefinition ToToolDefinition() => new()
    {
        Name = Name,
        Description = Description,
        InputSchema = InputSchema,
    };

    protected static SkillResult Ok(string output) => new() { Output = output, Success = true };
    protected static SkillResult Fail(string error) => new() { Output = error, Success = false };
}
