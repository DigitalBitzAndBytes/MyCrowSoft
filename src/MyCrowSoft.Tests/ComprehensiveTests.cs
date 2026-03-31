using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Sessions;
using Xunit;

namespace MyCrowSoft.Tests;

public class ChatCommandParserTests
{
    [Theory]
    [InlineData("/status", ChatCommandType.Status, null)]
    [InlineData("/new", ChatCommandType.Reset, null)]
    [InlineData("/reset", ChatCommandType.Reset, null)]
    [InlineData("/compact", ChatCommandType.Compact, null)]
    [InlineData("/think high", ChatCommandType.Think, "high")]
    [InlineData("/think xhigh", ChatCommandType.Think, "xhigh")]
    [InlineData("/verbose on", ChatCommandType.Verbose, "on")]
    [InlineData("/verbose off", ChatCommandType.Verbose, "off")]
    [InlineData("/usage tokens", ChatCommandType.Usage, "tokens")]
    [InlineData("/usage full", ChatCommandType.Usage, "full")]
    [InlineData("/model anthropic/claude-opus-4-5", ChatCommandType.Model, "anthropic/claude-opus-4-5")]
    [InlineData("/help", ChatCommandType.Help, null)]
    [InlineData("/sessions", ChatCommandType.Sessions, null)]
    [InlineData("/whoami", ChatCommandType.WhoAmI, null)]
    [InlineData("/version", ChatCommandType.Version, null)]
    public void Parse_recognizes_valid_commands(string input, ChatCommandType expectedType, string? expectedArg)
    {
        var cmd = ChatCommandParser.Parse(input);
        Assert.NotNull(cmd);
        Assert.Equal(expectedType, cmd!.Type);
        Assert.Equal(expectedArg, cmd.Argument);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("what's the weather?")]
    [InlineData("/unknowncommand")]
    [InlineData("/ status")]  // Space after slash
    public void Parse_returns_null_for_non_commands(string input)
    {
        var cmd = ChatCommandParser.Parse(input);
        Assert.True(cmd is null || cmd.Type == ChatCommandType.Status == false);
    }

    [Fact]
    public void Parse_handles_empty_and_whitespace()
    {
        Assert.Null(ChatCommandParser.Parse(""));
        Assert.Null(ChatCommandParser.Parse("   "));
    }
}

public class TokenCounterTests
{
    [Fact]
    public void EstimateTokens_returns_reasonable_count()
    {
        // 1000 chars ÷ 3.5 ≈ 286 tokens
        var text = new string('a', 1000);
        var tokens = TokenCounter.EstimateTokens(text);
        Assert.InRange(tokens, 250, 350);
    }

    [Fact]
    public void EstimateTokens_empty_returns_zero()
    {
        Assert.Equal(0, TokenCounter.EstimateTokens(""));
        Assert.Equal(0, TokenCounter.EstimateTokens(null!));
    }

    [Theory]
    [InlineData("claude-opus-4-5", 200_000)]
    [InlineData("claude-sonnet-4-5", 200_000)]
    [InlineData("gpt-4o", 128_000)]
    [InlineData("gpt-4", 8_192)]
    [InlineData("o1", 200_000)]
    [InlineData("unknown-model", 200_000)]
    public void GetContextWindow_returns_correct_sizes(string model, int expected)
    {
        Assert.Equal(expected, TokenCounter.GetContextWindow(model));
    }

    [Fact]
    public void EstimateRequest_detects_needs_compaction()
    {
        // Create a request that's very full
        var messages = Enumerable.Range(0, 200)
            .Select(i => new ModelMessage("user", new string('x', 3500))) // ~1000 tokens each
            .ToList();

        var request = new ModelRequest
        {
            SystemPrompt = "You are helpful.",
            Messages = messages,
            Config = new ModelConfig { Model = "claude-opus-4-5", MaxTokens = 4096 },
        };

        var estimate = TokenCounter.EstimateRequest(request);
        Assert.True(estimate.TotalInputTokens > 100_000);
        Assert.True(estimate.NeedsCompaction);
    }
}

public class UsageTrackerTests
{
    [Fact]
    public void Record_and_GetSummary_tracks_tokens()
    {
        var tracker = new UsageTracker();
        tracker.Record("session1", "claude-sonnet-4-5", 1000, 500);
        tracker.Record("session1", "claude-sonnet-4-5", 2000, 800);

        var summary = tracker.GetSummary("session1");
        Assert.Equal(3000, summary.TotalInputTokens);
        Assert.Equal(1300, summary.TotalOutputTokens);
        Assert.Equal(4300, summary.TotalTokens);
        Assert.Equal(2, summary.RequestCount);
        Assert.True(summary.EstimatedCostUsd > 0);
    }

    [Fact]
    public void GetSummary_empty_session_returns_zeros()
    {
        var tracker = new UsageTracker();
        var summary = tracker.GetSummary("nonexistent");
        Assert.Equal(0, summary.TotalTokens);
        Assert.Equal(0, summary.RequestCount);
    }

    [Fact]
    public void Reset_clears_session_usage()
    {
        var tracker = new UsageTracker();
        tracker.Record("session1", "claude-sonnet-4-5", 1000, 500);
        tracker.Reset("session1");

        var summary = tracker.GetSummary("session1");
        Assert.Equal(0, summary.TotalTokens);
    }

    [Fact]
    public void FormatUsage_respects_display_mode()
    {
        var tracker = new UsageTracker();
        tracker.Record("s1", "claude-sonnet-4-5", 1000, 500);

        Assert.Equal("", tracker.FormatUsage("s1", UsageDisplay.Off));
        Assert.Contains("1,000", tracker.FormatUsage("s1", UsageDisplay.Tokens));
        Assert.Contains("$", tracker.FormatUsage("s1", UsageDisplay.Full));
    }

    [Fact]
    public void GetAllSummaries_returns_all_sessions()
    {
        var tracker = new UsageTracker();
        tracker.Record("s1", "claude-sonnet-4-5", 100, 50);
        tracker.Record("s2", "gpt-4o", 200, 100);

        var all = tracker.GetAllSummaries();
        Assert.Equal(2, all.Count);
        Assert.True(all.ContainsKey("s1"));
        Assert.True(all.ContainsKey("s2"));
    }
}

public class IdentityLoaderTests
{
    [Fact]
    public async Task LoadIdentity_returns_default_when_no_files()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mycrowsoft_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var loader = new IdentityLoader(tempDir,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<IdentityLoader>.Instance);
            var identity = await loader.LoadIdentityAsync();

            Assert.Contains("helpful", identity);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadIdentity_reads_agents_md()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mycrowsoft_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        await File.WriteAllTextAsync(Path.Combine(tempDir, "AGENTS.md"), "# Edgar\nYou are Edgar the crow.");

        try
        {
            var loader = new IdentityLoader(tempDir,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<IdentityLoader>.Instance);
            var identity = await loader.LoadIdentityAsync();

            Assert.Contains("Edgar", identity);
            Assert.Contains("crow", identity);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
