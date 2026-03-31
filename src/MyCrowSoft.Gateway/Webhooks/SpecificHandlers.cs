using System.Text.Json;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Sessions;

namespace MyCrowSoft.Gateway.Webhooks;

/// <summary>
/// Gmail Pub/Sub webhook handler — maps to OpenClaw's Gmail integration.
/// Receives push notifications from Google Pub/Sub when new emails arrive.
/// Routes notifications to the agent for processing.
/// 
/// Setup flow:
///   1. User authenticates via OAuth (Google API)
///   2. Gateway sets up a Pub/Sub watch on the user's inbox
///   3. Google pushes to our webhook endpoint
///   4. We fetch the new message and route to agent
/// 
/// Endpoint: POST /webhook/gmail
/// </summary>
public sealed class GmailWebhookHandler
{
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<GmailWebhookHandler> _logger;

    public GmailWebhookHandler(ISessionManager sessionManager, ILogger<GmailWebhookHandler> logger)
    {
        _sessionManager = sessionManager;
        _logger = logger;
    }

    public async Task<WebhookHandlerResult> HandleAsync(string body, CancellationToken ct = default)
    {
        try
        {
            var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Google Pub/Sub message format
            if (!root.TryGetProperty("message", out var message))
                return new WebhookHandlerResult { Handled = false, Reason = "Missing 'message' field" };

            var data = message.GetProperty("data").GetString();
            if (data is null)
                return new WebhookHandlerResult { Handled = false, Reason = "Missing 'data' field" };

            // Decode base64 data
            var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(data));
            var notification = JsonSerializer.Deserialize<JsonElement>(decoded);

            var emailAddress = notification.GetProperty("emailAddress").GetString();
            var historyId = notification.GetProperty("historyId").GetUInt64();

            _logger.LogInformation("[Gmail] Notification for {Email}, historyId={HistoryId}",
                emailAddress, historyId);

            // Route to the main session as a system event
            var session = _sessionManager.GetSession("main");
            if (session is not null)
            {
                var crowMsg = new CrowMessage
                {
                    Id = $"gmail_{historyId}",
                    ConversationId = "main",
                    SenderId = "system:gmail",
                    Channel = "webhook:gmail",
                    Content = $"[Gmail notification] New email activity for {emailAddress}. History ID: {historyId}. Use the gmail tool to check for new messages.",
                    Type = CrowMessageType.Command,
                };

                session.AddMessage(crowMsg);

                // Could also trigger the agent proactively here
                // via ICrowAgent.ProcessAsync(crowMsg)
            }

            return new WebhookHandlerResult { Handled = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Gmail] Failed to handle webhook");
            return new WebhookHandlerResult { Handled = false, Reason = ex.Message };
        }
    }
}

/// <summary>
/// GitHub webhook handler — receives push events, PR notifications, etc.
/// </summary>
public sealed class GitHubWebhookHandler
{
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<GitHubWebhookHandler> _logger;

    public GitHubWebhookHandler(ISessionManager sessionManager, ILogger<GitHubWebhookHandler> logger)
    {
        _sessionManager = sessionManager;
        _logger = logger;
    }

    public async Task<WebhookHandlerResult> HandleAsync(string body, Dictionary<string, string> headers, CancellationToken ct = default)
    {
        try
        {
            var eventType = headers.GetValueOrDefault("X-GitHub-Event") ?? "unknown";
            var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var summary = eventType switch
            {
                "push" => FormatPushEvent(root),
                "pull_request" => FormatPREvent(root),
                "issues" => FormatIssueEvent(root),
                "star" => FormatStarEvent(root),
                _ => $"GitHub event: {eventType}",
            };

            _logger.LogInformation("[GitHub] {Event}: {Summary}", eventType, summary);

            var session = _sessionManager.GetSession("main");
            if (session is not null)
            {
                session.AddMessage(new CrowMessage
                {
                    Id = $"github_{Guid.NewGuid():N}"[..16],
                    ConversationId = "main",
                    SenderId = "system:github",
                    Channel = "webhook:github",
                    Content = $"[GitHub {eventType}] {summary}",
                    Type = CrowMessageType.Command,
                });
            }

            return new WebhookHandlerResult { Handled = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GitHub] Failed to handle webhook");
            return new WebhookHandlerResult { Handled = false, Reason = ex.Message };
        }
    }

    private static string FormatPushEvent(JsonElement root)
    {
        var repo = root.GetProperty("repository").GetProperty("full_name").GetString();
        var branch = root.GetProperty("ref").GetString()?.Replace("refs/heads/", "");
        var commits = root.GetProperty("commits").GetArrayLength();
        var pusher = root.GetProperty("pusher").GetProperty("name").GetString();
        return $"{pusher} pushed {commits} commit(s) to {repo}/{branch}";
    }

    private static string FormatPREvent(JsonElement root)
    {
        var action = root.GetProperty("action").GetString();
        var pr = root.GetProperty("pull_request");
        var title = pr.GetProperty("title").GetString();
        var number = pr.GetProperty("number").GetInt32();
        var user = pr.GetProperty("user").GetProperty("login").GetString();
        return $"PR #{number} {action} by {user}: {title}";
    }

    private static string FormatIssueEvent(JsonElement root)
    {
        var action = root.GetProperty("action").GetString();
        var issue = root.GetProperty("issue");
        var title = issue.GetProperty("title").GetString();
        var number = issue.GetProperty("number").GetInt32();
        return $"Issue #{number} {action}: {title}";
    }

    private static string FormatStarEvent(JsonElement root)
    {
        var action = root.GetProperty("action").GetString();
        var repo = root.GetProperty("repository").GetProperty("full_name").GetString();
        var stars = root.GetProperty("repository").GetProperty("stargazers_count").GetInt32();
        return $"{repo} {action} star (total: {stars})";
    }
}

public record WebhookHandlerResult
{
    public bool Handled { get; init; }
    public string? Reason { get; init; }
}
