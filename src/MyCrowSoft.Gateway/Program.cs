using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using MyCrowSoft.Channels.BlueBubbles;
using MyCrowSoft.Channels.Discord;
using MyCrowSoft.Channels.Slack;
using MyCrowSoft.Channels.Teams;
using MyCrowSoft.Channels.Telegram;
using MyCrowSoft.Channels.WebChat;
using MyCrowSoft.Core;
using MyCrowSoft.Core.Canvas;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Core.Nodes;
using MyCrowSoft.Gateway.Cron;
using MyCrowSoft.Gateway.Health;
using MyCrowSoft.Gateway.WebSocket;
using MyCrowSoft.Skills;
using MyCrowSoft.Skills.Canvas;
using MyCrowSoft.Skills.CodingAgent;
using MyCrowSoft.Skills.GitHub;
using MyCrowSoft.Skills.ImageGen;
using MyCrowSoft.Skills.Mcp;
using MyCrowSoft.Skills.Memory;
using MyCrowSoft.Skills.Nodes;
using MyCrowSoft.Skills.Sessions;
using MyCrowSoft.Skills.Web;
using MyCrowSoft.Tools.FileSystem;
using MyCrowSoft.Tools.Process;
using Serilog;

namespace MyCrowSoft.Gateway;

/// <summary>
/// Gateway entry point — maps to OpenClaw's gateway process.
/// Starts the WebSocket control plane, connects channels, and runs the agent loop.
/// </summary>
public class Program
{
    public static async Task Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console(outputTemplate:
                "[{Timestamp:HH:mm:ss} {Level:u3}] 🐦‍⬛ {Message:lj}{NewLine}{Exception}")
            .MinimumLevel.Information()
            .CreateLogger();

        try
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Host.UseSerilog();

            // Load config from ~/.mycrowsoft/mycrowsoft.json
            var config = LoadConfig();

            // Register MyCrowSoft services
            builder.Services
                .AddMyCrowSoft(c =>
                {
                    // Config is loaded from file; this is for overrides
                })

                // Channels
                .AddChannel<TelegramChannel>()
                .AddChannel<DiscordChannel>()
                .AddChannel<SlackChannel>()
                .AddChannel<TeamsChannel>()
                .AddChannel<WebChatChannel>()
                .AddChannel<BlueBubblesChannel>()

                // Skills — bundled
                .AddSkill<GmailSkill>()
                .AddSkill<CalendarSkill>()
                .AddSkill<SessionsListSkill>()
                .AddSkill<SessionsSendSkill>()
                .AddSkill<CronSkill>()

                // Skills — memory
                .AddSkill<MemoryStoreSkill>()
                .AddSkill<MemorySearchSkill>()

                // Skills — canvas
                .AddSkill<CanvasSkill>()

                // Skills — nodes
                .AddSkill<NodeInvokeSkill>()

                // Skills — web
                .AddSkill<WebSearchSkill>()
                .AddSkill<WebFetchSkill>()

                // Skills — sessions (advanced)
                .AddSkill<SessionsHistorySkill>()
                .AddSkill<SessionsSpawnSkill>()

                // Skills — development
                .AddSkill<GitHubSkill>()
                .AddSkill<CodingAgentSkill>()

                // Skills — MCP
                .AddSkill<McpClientSkill>()

                // Skills — media
                .AddSkill<ImageGenSkill>()

                // Tools — filesystem & process
                .AddSkill<FileReadSkill>()
                .AddSkill<FileWriteSkill>()
                .AddSkill<FileEditSkill>()
                .AddSkill<BashExecutor>()

                // Cron heartbeats
                .AddHeartbeat("0 8 * * *", "Morning briefing")
                .AddHeartbeat("0 18 * * *", "Evening wrap-up");

            // Gateway services
            builder.Services.AddSingleton<GatewayServer>();
            builder.Services.AddSingleton<GatewayDoctor>();
            builder.Services.AddSingleton<HeartbeatScheduler>();
            builder.Services.AddSingleton<ICrowCanvas, CrowCanvas>();
            builder.Services.AddSingleton<McpServerRegistry>();
            builder.Services.AddHttpClient<WebSearchSkill>();
            builder.Services.AddHttpClient<WebFetchSkill>();
            builder.Services.AddHttpClient<ImageGenSkill>();
            builder.Services.AddHttpClient<BlueBubblesChannel>();

            // Teams Bot Framework adapter
            builder.Services.AddSingleton<TeamsChannel>();
            builder.Services.AddSingleton<IBotFrameworkHttpAdapter, CloudAdapter>();
            builder.Services.AddSingleton<IBot, MyCrowSoftTeamsActivityHandler>();

            var app = builder.Build();

            // WebSocket endpoint for the gateway control plane
            app.UseWebSockets();
            app.Map("/ws", async (HttpContext ctx, GatewayServer gateway) =>
            {
                if (!ctx.WebSockets.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 400;
                    return;
                }

                var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                var clientId = ctx.Connection.Id;
                await gateway.HandleConnectionAsync(ws, clientId, ctx.RequestAborted);
            });

            // Health endpoint
            app.MapGet("/health", (GatewayDoctor doctor) => doctor.DiagnoseAsync());

            // API endpoints
            app.MapGet("/api/sessions", (Core.Sessions.ISessionManager sm) =>
                sm.ListSessions().Select(s => new { s.SessionId, s.Type, s.IsMain }));

            app.MapGet("/api/channels", (IEnumerable<Core.Channels.ICrowChannel> channels) =>
                channels.Select(c => c.GetStatus()));

            // Webhook receiver
            app.MapPost("/webhook/{path}", async (string path, HttpContext ctx) =>
            {
                using var reader = new StreamReader(ctx.Request.Body);
                var body = await reader.ReadToEndAsync();
                // Route to registered webhook handlers
                return Results.Ok(new { received = true, path });
            });

            // Teams Bot Framework endpoint
            app.MapPost("/api/messages", async (HttpContext ctx, IBotFrameworkHttpAdapter adapter, IBot bot) =>
            {
                await adapter.ProcessAsync(ctx.Request, ctx.Response, bot);
            });

            // Slack slash commands endpoint (Slack sends form-encoded, not JSON)
            app.MapPost("/slack/commands", async (HttpContext ctx) =>
            {
                var form = await ctx.Request.ReadFormAsync();
                var slackChannel = app.Services.GetService<MyCrowSoft.Channels.Slack.SlackChannel>();
                if (slackChannel is not null)
                {
                    var dict = new Dictionary<string, string>();
                    foreach (var key in form.Keys)
                        dict[key] = form[key].ToString();
                    var payload = System.Text.Json.JsonSerializer.SerializeToElement(dict);
                    slackChannel.HandleSlashCommand(payload);
                }
                return Results.Ok();
            });

            // BlueBubbles webhook endpoint
            app.MapPost("/webhook/bluebubbles", async (HttpContext ctx) =>
            {
                using var reader = new StreamReader(ctx.Request.Body);
                var body = await reader.ReadToEndAsync();
                var bbChannel = app.Services.GetService<BlueBubblesChannel>();
                if (bbChannel is not null)
                {
                    var payload = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(body);
                    bbChannel.HandleWebhook(payload);
                }
                return Results.Ok(new { received = true });
            });

            Log.Information("🐦‍⬛ MyCrowSoft Gateway starting on port {Port}", config.Gateway.Port);
            Log.Information("  Home: {Home}", config.Home);
            Log.Information("  Model: {Model}", config.Agent.Model);
            Log.Information("  Agent: {Name}", config.Agent.Name);

            await app.RunAsync($"http://127.0.0.1:{config.Gateway.Port}");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "🐦‍⬛ Gateway crashed");
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    private static MyCrowSoftConfig LoadConfig()
    {
        var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");

        var configPath = Path.Combine(home, "mycrowsoft.json");

        if (File.Exists(configPath))
        {
            var json = File.ReadAllText(configPath);
            return System.Text.Json.JsonSerializer.Deserialize<MyCrowSoftConfig>(json)
                ?? new MyCrowSoftConfig();
        }

        return new MyCrowSoftConfig();
    }
}
