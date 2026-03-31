using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;

namespace MyCrowSoft.Gateway.Webhooks;

/// <summary>
/// Webhook receiver — maps to OpenClaw's webhook surface.
/// Receives external triggers (Gmail Pub/Sub, Sentry, GitHub, custom hooks)
/// and routes them to the agent as messages.
/// </summary>
public sealed class WebhookRouter
{
    private readonly Dictionary<string, WebhookHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<WebhookRouter> _logger;

    public WebhookRouter(ILogger<WebhookRouter> logger)
    {
        _logger = logger;
    }

    public void Register(string path, WebhookHandler handler)
    {
        _handlers[path.TrimStart('/')] = handler;
        _logger.LogInformation("[Webhook] Registered: /{Path}", path);
    }

    public async Task<WebhookResult> HandleAsync(string path, string body, string? contentType,
        IReadOnlyDictionary<string, string>? headers, CancellationToken ct = default)
    {
        if (!_handlers.TryGetValue(path.TrimStart('/'), out var handler))
        {
            _logger.LogWarning("[Webhook] No handler for /{Path}", path);
            return new WebhookResult { StatusCode = 404, Body = "Not found" };
        }

        try
        {
            var context = new WebhookContext
            {
                Path = path,
                Body = body,
                ContentType = contentType,
                Headers = headers ?? new Dictionary<string, string>(),
            };

            return await handler(context, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Webhook] Error handling /{Path}", path);
            return new WebhookResult { StatusCode = 500, Body = "Internal error" };
        }
    }
}

public delegate Task<WebhookResult> WebhookHandler(WebhookContext context, CancellationToken ct);

public record WebhookContext
{
    public required string Path { get; init; }
    public required string Body { get; init; }
    public string? ContentType { get; init; }
    public required IReadOnlyDictionary<string, string> Headers { get; init; }
}

public record WebhookResult
{
    public int StatusCode { get; init; } = 200;
    public string Body { get; init; } = "OK";
}

/// <summary>
/// Gmail Pub/Sub webhook handler — maps to OpenClaw's Gmail Pub/Sub integration.
/// Receives push notifications from Gmail when new emails arrive,
/// then forwards to the agent for processing.
/// </summary>
public static class GmailPubSubHandler
{
    public static WebhookHandler Create(ICrowAgent agent, ILogger logger)
    {
        return async (context, ct) =>
        {
            try
            {
                // Gmail Pub/Sub sends a Pub/Sub message wrapper
                using var doc = JsonDocument.Parse(context.Body);
                var message = doc.RootElement.GetProperty("message");
                var data = message.GetProperty("data").GetString();

                if (data is null)
                    return new WebhookResult { StatusCode = 400, Body = "Missing data" };

                // Data is base64-encoded JSON with historyId and emailAddress
                var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(data));
                using var payload = JsonDocument.Parse(decoded);
                var email = payload.RootElement.GetProperty("emailAddress").GetString();
                var historyId = payload.RootElement.GetProperty("historyId").GetString();

                logger.LogInformation("[Gmail] New email notification for {Email}, historyId={Id}", email, historyId);

                // Send to agent for processing
                var agentMessage = new CrowMessage
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ConversationId = "gmail-pubsub",
                    SenderId = "gmail",
                    Channel = "webhook",
                    Content = $"[Gmail notification] New email activity for {email}. History ID: {historyId}. " +
                              "Please check for new messages and summarize any important ones.",
                };

                await agent.ProcessAsync(agentMessage, ct);

                return new WebhookResult { StatusCode = 200, Body = "OK" };
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[Gmail] Error processing Pub/Sub notification");
                return new WebhookResult { StatusCode = 200, Body = "OK" }; // Always 200 to ack
            }
        };
    }
}

/// <summary>
/// Sentry webhook handler — receives error notifications.
/// </summary>
public static class SentryWebhookHandler
{
    public static WebhookHandler Create(ICrowAgent agent, ILogger logger)
    {
        return async (context, ct) =>
        {
            using var doc = JsonDocument.Parse(context.Body);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() : "unknown";
            var title = doc.RootElement.TryGetProperty("data", out var d) &&
                        d.TryGetProperty("issue", out var issue) &&
                        issue.TryGetProperty("title", out var t) ? t.GetString() : "Unknown error";

            logger.LogInformation("[Sentry] {Action}: {Title}", action, title);

            var agentMessage = new CrowMessage
            {
                Id = Guid.NewGuid().ToString("N"),
                ConversationId = "sentry-webhook",
                SenderId = "sentry",
                Channel = "webhook",
                Content = $"[Sentry alert] {action}: {title}. Please investigate and create a GitHub issue if needed.",
            };

            await agent.ProcessAsync(agentMessage, ct);
            return new WebhookResult();
        };
    }
}
