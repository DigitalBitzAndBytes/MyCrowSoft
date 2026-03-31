using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Channels;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Channels.WhatsApp
{

/// <summary>
/// WhatsApp channel — maps to OpenClaw's WhatsApp integration (Baileys).
/// Uses whatsapp-web.js or a local WA bridge since there's no clean .NET
/// Baileys equivalent. Communicates via a Node.js sidecar process.
/// 
/// Architecture:
///   MyCrowSoft.Gateway → (stdin/stdout JSON-RPC) → wa-bridge.js → WhatsApp Web
/// 
/// The wa-bridge is a small Node.js script using @whiskeysockets/baileys
/// that MyCrowSoft spawns and communicates with via JSON lines over stdio.
/// </summary>
public sealed class WhatsAppChannel : ICrowChannel
{
    private readonly WhatsAppConfig _config;
    private readonly ILogger<WhatsAppChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private Process? _bridge;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "whatsapp";
    public string DisplayName => "WhatsApp";
    public bool IsConnected => _isConnected;

    public WhatsAppChannel(WhatsAppConfig config, ILogger<WhatsAppChannel> logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("[WhatsApp] Starting WA bridge...");

        var bridgePath = _config.BridgePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wa-bridge", "index.js");

        if (!File.Exists(bridgePath))
        {
            _logger.LogError("[WhatsApp] Bridge not found at {Path}. Run: npm install in wa-bridge/", bridgePath);
            return;
        }

        _bridge = new Process
        {
            StartInfo = new ProcessStartInfo("node", bridgePath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                Environment =
                {
                    ["WA_AUTH_DIR"] = _config.AuthDir ?? Path.Combine(
                        Environment.GetEnvironmentVariable("MYCROWSOFT_HOME") ?? "~/.mycrowsoft",
                        "credentials", "whatsapp"),
                },
            },
        };

        _bridge.Start();

        // Read stdout for incoming messages (JSON lines)
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested && _bridge is { HasExited: false })
                {
                    var line = await _bridge.StandardOutput.ReadLineAsync(ct);
                    if (line is null) break;

                    try
                    {
                        var msg = JsonSerializer.Deserialize<JsonElement>(line);
                        var type = msg.GetProperty("type").GetString();

                        if (type == "qr")
                        {
                            var qr = msg.GetProperty("qr").GetString();
                            _logger.LogInformation("[WhatsApp] Scan QR code to pair:\n{QR}", qr);
                        }
                        else if (type == "connected")
                        {
                            _isConnected = true;
                            _logger.LogInformation("[WhatsApp] Connected as {Name}",
                                msg.GetProperty("name").GetString());
                        }
                        else if (type == "message")
                        {
                            var crow = new CrowMessage
                            {
                                Id = msg.GetProperty("id").GetString()!,
                                ConversationId = msg.GetProperty("chat").GetString()!,
                                SenderId = msg.GetProperty("sender").GetString()!,
                                Channel = "whatsapp",
                                Content = msg.GetProperty("text").GetString() ?? "",
                            };
                            _inbound.Writer.TryWrite(crow);
                        }
                    }
                    catch (JsonException) { }
                }
            }
            catch (OperationCanceledException) { }
        }, ct);

        await Task.Delay(1000, ct); // Give bridge time to start
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_bridge is { HasExited: false })
        {
            _bridge.Kill();
            _bridge.Dispose();
        }
        _isConnected = false;
        return Task.CompletedTask;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        if (_bridge?.StandardInput is null) return;

        var msg = JsonSerializer.Serialize(new { type = "send", chat = conversationId, text = response.Content });
        await _bridge.StandardInput.WriteLineAsync(msg.AsMemory(), ct);
        await _bridge.StandardInput.FlushAsync(ct);
        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async IAsyncEnumerable<CrowMessage> ListenAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var msg in _inbound.Reader.ReadAllAsync(ct))
        {
            _received++;
            _lastMessage = DateTimeOffset.UtcNow;
            yield return msg;
        }
    }

    public async Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        if (_bridge?.StandardInput is null) return;
        var msg = JsonSerializer.Serialize(new { type = "typing", chat = conversationId });
        await _bridge.StandardInput.WriteLineAsync(msg.AsMemory(), ct);
        await _bridge.StandardInput.FlushAsync(ct);
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId, IsConnected = _isConnected,
        MessagesSent = _sent, MessagesReceived = _received, LastMessageAt = _lastMessage,
    };

    public ValueTask DisposeAsync()
    {
        if (_bridge is { HasExited: false }) _bridge.Kill();
        _bridge?.Dispose();
        _inbound.Writer.Complete();
        return default;
    }
}
}

namespace MyCrowSoft.Channels.Signal
{

/// <summary>
/// Signal channel — maps to OpenClaw's Signal integration.
/// Uses signal-cli as a subprocess (JSON-RPC mode).
/// signal-cli must be installed and registered separately.
/// </summary>
public sealed class SignalChannel : ICrowChannel
{
    private readonly SignalConfig _config;
    private readonly ILogger<SignalChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private Process? _daemon;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;

    public string ChannelId => "signal";
    public string DisplayName => "Signal";
    public bool IsConnected => _isConnected;

    public SignalChannel(SignalConfig config, ILogger<SignalChannel> logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("[Signal] Starting signal-cli daemon...");

        _daemon = new Process
        {
            StartInfo = new ProcessStartInfo("signal-cli",
                $"-u {_config.PhoneNumber} daemon --json")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };

        _daemon.Start();

        // Read JSON lines from signal-cli daemon
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested && _daemon is { HasExited: false })
                {
                    var line = await _daemon.StandardOutput.ReadLineAsync(ct);
                    if (line is null) break;

                    try
                    {
                        var msg = JsonSerializer.Deserialize<JsonElement>(line);
                        if (msg.TryGetProperty("envelope", out var envelope))
                        {
                            var dataMsg = envelope.GetProperty("dataMessage");
                            var crow = new CrowMessage
                            {
                                Id = Guid.NewGuid().ToString("N")[..12],
                                ConversationId = envelope.GetProperty("source").GetString()!,
                                SenderId = envelope.GetProperty("source").GetString()!,
                                Channel = "signal",
                                Content = dataMsg.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "",
                            };
                            _inbound.Writer.TryWrite(crow);
                        }
                    }
                    catch (JsonException) { }
                }
            }
            catch (OperationCanceledException) { }
        }, ct);

        _isConnected = true;
        await Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_daemon is { HasExited: false }) _daemon.Kill();
        _daemon?.Dispose();
        _isConnected = false;
        return Task.CompletedTask;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        // Use signal-cli send command
        var psi = new ProcessStartInfo("signal-cli",
            $"-u {_config.PhoneNumber} send -m \"{response.Content.Replace("\"", "\\\"")}\" {conversationId}")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };

        using var proc = Process.Start(psi);
        if (proc is not null) await proc.WaitForExitAsync(ct);
        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async IAsyncEnumerable<CrowMessage> ListenAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var msg in _inbound.Reader.ReadAllAsync(ct))
        {
            _received++;
            _lastMessage = DateTimeOffset.UtcNow;
            yield return msg;
        }
    }

    public Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        // signal-cli doesn't support typing indicators
        return Task.CompletedTask;
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId, IsConnected = _isConnected,
        MessagesSent = _sent, MessagesReceived = _received, LastMessageAt = _lastMessage,
    };

    public ValueTask DisposeAsync()
    {
        if (_daemon is { HasExited: false }) _daemon.Kill();
        _daemon?.Dispose();
        _inbound.Writer.Complete();
        return default;
    }
}
}

namespace MyCrowSoft.Channels.IMessage
{

/// <summary>
/// iMessage channel — macOS only. Uses AppleScript/JXA to send and receive.
/// Maps to OpenClaw's iMessage integration.
/// 
/// NOTE: This only works on macOS with Messages.app configured.
/// Receiving requires polling the Messages SQLite database.
/// </summary>
public sealed class IMessageChannel : ICrowChannel
{
    private readonly ILogger<IMessageChannel> _logger;
    private readonly Channel<CrowMessage> _inbound = Channel.CreateUnbounded<CrowMessage>();
    private CancellationTokenSource? _cts;
    private bool _isConnected;
    private int _sent, _received;
    private DateTimeOffset? _lastMessage;
    private long _lastRowId;

    public string ChannelId => "imessage";
    public string DisplayName => "iMessage";
    public bool IsConnected => _isConnected;

    public IMessageChannel(ILogger<IMessageChannel> logger)
    {
        _logger = logger;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsMacOS())
        {
            _logger.LogWarning("[iMessage] Only supported on macOS");
            return;
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _isConnected = true;

        // Poll Messages SQLite DB for new messages
        _ = Task.Run(async () =>
        {
            var dbPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Messages", "chat.db");

            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, _cts.Token);

                    // Real impl would use Microsoft.Data.Sqlite:
                    // SELECT ROWID, text, handle_id, date FROM message WHERE ROWID > @lastRowId ORDER BY ROWID ASC
                    // For each new row → _inbound.Writer.TryWrite(crowMsg)
                    // Update _lastRowId
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[iMessage] Poll error");
                    await Task.Delay(10_000, _cts.Token);
                }
            }
        }, _cts.Token);

        _logger.LogInformation("[iMessage] Connected — polling Messages.db");
        await Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _cts?.Cancel();
        _isConnected = false;
        return Task.CompletedTask;
    }

    public async Task SendAsync(string conversationId, CrowResponse response, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsMacOS()) return;

        // Send via AppleScript
        var escapedText = response.Content.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var script = $"""
            tell application "Messages"
                set targetBuddy to buddy "{conversationId}" of service "iMessage"
                send "{escapedText}" to targetBuddy
            end tell
            """;

        var psi = new ProcessStartInfo("osascript", $"-e '{script}'")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };

        using var proc = Process.Start(psi);
        if (proc is not null) await proc.WaitForExitAsync(ct);
        _sent++;
        _lastMessage = DateTimeOffset.UtcNow;
    }

    public async IAsyncEnumerable<CrowMessage> ListenAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var msg in _inbound.Reader.ReadAllAsync(ct))
        {
            _received++;
            _lastMessage = DateTimeOffset.UtcNow;
            yield return msg;
        }
    }

    public Task SendTypingAsync(string conversationId, CancellationToken ct = default)
    {
        // iMessage doesn't support typing indicators from automated scripts
        return Task.CompletedTask;
    }

    public ChannelStatus GetStatus() => new()
    {
        ChannelId = ChannelId, IsConnected = _isConnected,
        MessagesSent = _sent, MessagesReceived = _received, LastMessageAt = _lastMessage,
    };

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _inbound.Writer.Complete();
        return default;
    }
}
}
