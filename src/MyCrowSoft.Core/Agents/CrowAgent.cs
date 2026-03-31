using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Memory;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Skills;

namespace MyCrowSoft.Core.Agents;

/// <summary>
/// Default agent implementation.
/// Maps to OpenClaw's Pi agent runtime — processes messages through the model
/// with tool routing, session context, and memory injection.
/// </summary>
public sealed class CrowAgent : ICrowAgent
{
    private readonly IModelProvider _model;
    private readonly ILogger<CrowAgent> _logger;
    private readonly IEnumerable<ICrowChannel> _channels;
    private readonly List<ICrowSkill> _skills = [];

    public string AgentId { get; }
    public string Name { get; }
    public ICrowMemory Memory { get; }
    public ICrowSession Session { get; }
    public ModelConfig ModelConfig { get; }

    IReadOnlyList<ICrowSkill> ICrowAgent.Skills => _skills.AsReadOnly();

    public CrowAgent(
        string agentId,
        string name,
        IModelProvider model,
        ICrowMemory memory,
        ICrowSession session,
        ModelConfig modelConfig,
        IEnumerable<ICrowSkill>? skills,
        IEnumerable<ICrowChannel>? channels,
        ILogger<CrowAgent> logger)
    {
        AgentId = agentId;
        Name = name;
        _model = model;
        Memory = memory;
        Session = session;
        ModelConfig = modelConfig;
        _logger = logger;
        _channels = channels ?? [];
        if (skills is not null) _skills.AddRange(skills);
    }

    public async Task<CrowResponse> ProcessAsync(CrowMessage message, CancellationToken ct = default)
    {
        _logger.LogInformation("[{Agent}] Processing message from {Channel}/{Sender}",
            Name, message.Channel, message.SenderId);

        // 1. Add message to session history
        Session.AddMessage(message);

        // 2. Recall relevant memories
        var memories = await Memory.RecallAsync(message.Content, limit: 10, ct);

        // 3. Build system prompt with agent identity + skills + memories
        var systemPrompt = BuildSystemPrompt(memories);

        // 4. Build conversation from session history
        var conversation = Session.GetHistory()
            .Select(m => new ModelMessage(m.SenderId == AgentId ? "assistant" : "user", m.Content))
            .ToList();

        // 5. Build tool definitions from skills
        var tools = _skills.Select(s => s.ToToolDefinition()).ToList();

        // 5.5 Send typing indicator to the originating channel
        await SendTypingAsync(message.Channel, message.ConversationId);

        // 6. Call the model
        var modelResponse = await _model.CompleteAsync(new ModelRequest
        {
            SystemPrompt = systemPrompt,
            Messages = conversation,
            Tools = tools,
            Config = ModelConfig,
        }, ct);

        // 7. Execute any tool calls (agent loop)
        var blocks = new List<CrowResponseBlock>();
        var finalText = modelResponse.Content;

        if (modelResponse.ToolCalls is { Count: > 0 })
        {
            foreach (var toolCall in modelResponse.ToolCalls)
            {
                var skill = _skills.FirstOrDefault(s =>
                    s.Name.Equals(toolCall.Name, StringComparison.OrdinalIgnoreCase));

                if (skill is null)
                {
                    blocks.Add(new CrowResponseBlock
                    {
                        Type = CrowBlockType.Error,
                        Text = $"Unknown tool: {toolCall.Name}"
                    });
                    continue;
                }

                blocks.Add(new CrowResponseBlock
                {
                    Type = CrowBlockType.ToolUse,
                    ToolName = toolCall.Name,
                    ToolInput = toolCall.Input
                });

                var result = await skill.ExecuteAsync(new SkillContext
                {
                    AgentId = AgentId,
                    Input = toolCall.Input,
                    Message = message,
                    Session = Session,
                    Memory = Memory,
                }, ct);

                blocks.Add(new CrowResponseBlock
                {
                    Type = CrowBlockType.ToolResult,
                    ToolName = toolCall.Name,
                    ToolResult = result.Output
                });
            }

            // Re-call model with tool results for final answer
            conversation.Add(new ModelMessage("assistant", modelResponse.Content));
            foreach (var block in blocks.Where(b => b.Type == CrowBlockType.ToolResult))
            {
                conversation.Add(new ModelMessage("tool", $"[{block.ToolName}]: {block.ToolResult}"));
            }

            var finalResponse = await _model.CompleteAsync(new ModelRequest
            {
                SystemPrompt = systemPrompt,
                Messages = conversation,
                Tools = tools,
                Config = ModelConfig,
            }, ct);

            finalText = finalResponse.Content;
        }

        blocks.Insert(0, new CrowResponseBlock { Type = CrowBlockType.Text, Text = finalText });

        // 8. Store memory from this interaction
        await Memory.StoreAsync(new MemoryEntry
        {
            Key = $"conv:{message.ConversationId}:{message.Id}",
            Content = $"User: {message.Content}\nAssistant: {finalText}",
            Timestamp = DateTimeOffset.UtcNow,
        }, ct);

        var response = new CrowResponse
        {
            Id = Guid.NewGuid().ToString("N"),
            Content = finalText ?? "",
            Blocks = blocks,
            Usage = new CrowUsage
            {
                InputTokens = modelResponse.Usage?.InputTokens ?? 0,
                OutputTokens = modelResponse.Usage?.OutputTokens ?? 0,
                CostUsd = modelResponse.Usage?.CostUsd,
            }
        };

        // 9. Add response to session
        Session.AddMessage(new CrowMessage
        {
            Id = response.Id,
            ConversationId = message.ConversationId,
            SenderId = AgentId,
            Channel = message.Channel,
            Content = response.Content,
        });

        return response;
    }

    public async IAsyncEnumerable<CrowResponseBlock> ProcessStreamingAsync(
        CrowMessage message,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        _logger.LogInformation("[{Agent}] Streaming message from {Channel}/{Sender}",
            Name, message.Channel, message.SenderId);

        Session.AddMessage(message);

        var memories = await Memory.RecallAsync(message.Content, limit: 10, ct);
        var systemPrompt = BuildSystemPrompt(memories);
        var conversation = Session.GetHistory()
            .Select(m => new ModelMessage(m.SenderId == AgentId ? "assistant" : "user", m.Content))
            .ToList();
        var tools = _skills.Select(s => s.ToToolDefinition()).ToList();

        await SendTypingAsync(message.Channel, message.ConversationId);

        var textBuilder = new System.Text.StringBuilder();

        await foreach (var evt in _model.CompleteStreamingAsync(new ModelRequest
        {
            SystemPrompt = systemPrompt,
            Messages = conversation,
            Tools = tools,
            Config = ModelConfig,
        }, ct))
        {
            switch (evt.Type)
            {
                case ModelStreamEventType.TextDelta:
                    textBuilder.Append(evt.Delta);
                    yield return new CrowResponseBlock { Type = CrowBlockType.Text, Text = evt.Delta };
                    break;

                case ModelStreamEventType.ToolUseStart when evt.ToolCall is not null:
                    yield return new CrowResponseBlock
                    {
                        Type = CrowBlockType.ToolUse,
                        ToolName = evt.ToolCall.Name,
                        ToolInput = evt.ToolCall.Input,
                    };
                    break;

                case ModelStreamEventType.ToolUseEnd when evt.ToolCall is not null:
                    var skill = _skills.FirstOrDefault(s =>
                        s.Name.Equals(evt.ToolCall.Name, StringComparison.OrdinalIgnoreCase));
                    if (skill is not null)
                    {
                        var result = await skill.ExecuteAsync(new SkillContext
                        {
                            AgentId = AgentId,
                            Input = evt.ToolCall.Input,
                            Message = message,
                            Session = Session,
                            Memory = Memory,
                        }, ct);

                        yield return new CrowResponseBlock
                        {
                            Type = CrowBlockType.ToolResult,
                            ToolName = evt.ToolCall.Name,
                            ToolResult = result.Output,
                        };
                    }
                    break;

                case ModelStreamEventType.MessageEnd:
                    break;
            }
        }

        var finalText = textBuilder.ToString();

        await Memory.StoreAsync(new MemoryEntry
        {
            Key = $"conv:{message.ConversationId}:{message.Id}",
            Content = $"User: {message.Content}\nAssistant: {finalText}",
            Timestamp = DateTimeOffset.UtcNow,
        }, ct);

        Session.AddMessage(new CrowMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ConversationId = message.ConversationId,
            SenderId = AgentId,
            Channel = message.Channel,
            Content = finalText,
        });
    }

    private string BuildSystemPrompt(IReadOnlyList<MemoryEntry> memories)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"You are {Name}, a personal AI assistant powered by MyCrowSoft.");
        sb.AppendLine("You run on the user's machine and have access to tools and skills.");
        sb.AppendLine();

        if (memories.Count > 0)
        {
            sb.AppendLine("## Relevant Memories");
            foreach (var mem in memories)
            {
                sb.AppendLine($"- [{mem.Timestamp:g}] {mem.Content}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Available Skills");
        foreach (var skill in _skills)
        {
            sb.AppendLine($"- **{skill.Name}**: {skill.Description}");
        }

        return sb.ToString();
    }

    public void RegisterSkill(ICrowSkill skill) => _skills.Add(skill);

    private async Task SendTypingAsync(string channelId, string conversationId)
    {
        var channel = _channels.FirstOrDefault(c =>
            c.ChannelId.Equals(channelId, StringComparison.OrdinalIgnoreCase));
        if (channel is null) return;

        try
        {
            await channel.SendTypingAsync(conversationId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to send typing indicator to {Channel}/{Conv}", channelId, conversationId);
        }
    }
}
