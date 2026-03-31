using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Models;
using MyCrowSoft.Core.Security;

namespace MyCrowSoft.Core.Config;

/// <summary>
/// Root configuration — maps to OpenClaw's ~/.openclaw/openclaw.json
/// Supports MYCROWSOFT_HOME env var for overriding the home directory.
/// </summary>
public record MyCrowSoftConfig
{
    /// <summary>Agent configuration.</summary>
    public AgentConfig Agent { get; init; } = new();

    /// <summary>Gateway configuration.</summary>
    public GatewayConfig Gateway { get; init; } = new();

    /// <summary>Channel configurations.</summary>
    public ChannelsConfig Channels { get; init; } = new();

    /// <summary>Browser control configuration.</summary>
    public BrowserConfig Browser { get; init; } = new();

    /// <summary>Sandbox configuration.</summary>
    public SandboxConfig Sandbox { get; init; } = new();

    /// <summary>Home directory (default: ~/.mycrowsoft).</summary>
    public string Home { get; init; } = GetDefaultHome();

    /// <summary>Workspace directory (default: ~/.mycrowsoft/workspace).</summary>
    public string Workspace => Path.Combine(Home, "workspace");

    /// <summary>Credentials directory (default: ~/.mycrowsoft/credentials).</summary>
    public string Credentials => Path.Combine(Home, "credentials");

    private static string GetDefaultHome() =>
        Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");
}

public record AgentConfig
{
    public string Model { get; init; } = "anthropic/claude-opus-4-5";
    public string Name { get; init; } = "Edgar";
    public int MaxTokens { get; init; } = 8192;
    public float Temperature { get; init; } = 0.7f;
    public ThinkingLevel ThinkingLevel { get; init; } = ThinkingLevel.Off;
    public string? FallbackModel { get; init; }
    public string? Workspace { get; init; }
}

public record GatewayConfig
{
    public string Bind { get; init; } = "loopback";
    public int Port { get; init; } = 18789;
    public bool Verbose { get; init; }
    public GatewayAuthConfig Auth { get; init; } = new();
    public TailscaleConfig? Tailscale { get; init; }
}

public record GatewayAuthConfig
{
    public string Mode { get; init; } = "token";
    public string? Token { get; init; }
    public string? Password { get; init; }
    public bool AllowTailscale { get; init; } = true;
}

public record TailscaleConfig
{
    public TailscaleMode Mode { get; init; } = TailscaleMode.Off;
    public bool ResetOnExit { get; init; }
}

public enum TailscaleMode { Off, Serve, Funnel }

public record ChannelsConfig
{
    public TelegramConfig? Telegram { get; init; }
    public DiscordConfig? Discord { get; init; }
    public SlackConfig? Slack { get; init; }
    public WhatsAppConfig? WhatsApp { get; init; }
    public SignalConfig? Signal { get; init; }
    public TeamsConfig? Teams { get; init; }
    public WebChatConfig? WebChat { get; init; }
    public BlueBubblesChannelConfig? BlueBubbles { get; init; }
}

public record TelegramConfig : ChannelConfig
{
    public required string BotToken { get; init; }
    public string? WebhookUrl { get; init; }
}

public record DiscordConfig : ChannelConfig
{
    public required string Token { get; init; }
    public bool NativeCommands { get; init; }
    public bool TextCommands { get; init; } = true;
}

public record SlackConfig : ChannelConfig
{
    public required string BotToken { get; init; }
    public required string AppToken { get; init; }
}

public record WhatsAppConfig : ChannelConfig
{
    public string? BridgePath { get; init; }
    public string? AuthDir { get; init; }
}

public record SignalConfig : ChannelConfig
{
    public string? PhoneNumber { get; init; }
}

public record TeamsConfig : ChannelConfig
{
    public required string AppId { get; init; }
    public required string AppPassword { get; init; }
}

public record WebChatConfig
{
    public bool Enabled { get; init; } = true;
}

public record BlueBubblesChannelConfig : ChannelConfig
{
    public required string ServerUrl { get; init; }
    public required string Password { get; init; }
    public string? WebhookUrl { get; init; }
    public int PollIntervalMs { get; init; } = 3000;
}

public record BrowserConfig
{
    public bool Enabled { get; init; }
    public string? ChromePath { get; init; }
    public string Color { get; init; } = "#7b2ff7";
}
