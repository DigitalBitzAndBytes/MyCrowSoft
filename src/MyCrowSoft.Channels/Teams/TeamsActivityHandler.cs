using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Teams;
using Microsoft.Bot.Schema;
using Microsoft.Bot.Schema.Teams;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Channels.Teams;

/// <summary>
/// Bot Framework activity handler for Microsoft Teams.
/// Routes inbound Activities from the /api/messages endpoint into the
/// <see cref="TeamsChannel"/> inbound queue.
///
/// Register in DI:
///   services.AddSingleton&lt;IBot, MyCrowSoftTeamsActivityHandler&gt;();
///
/// Map the endpoint in the gateway:
///   app.MapPost("/api/messages", async (HttpContext ctx, IBotFrameworkHttpAdapter adapter, IBot bot) =>
///       await adapter.ProcessAsync(ctx.Request, ctx.Response, bot));
/// </summary>
public sealed class MyCrowSoftTeamsActivityHandler : TeamsActivityHandler
{
    private readonly TeamsChannel _channel;
    private readonly ILogger<MyCrowSoftTeamsActivityHandler> _logger;

    public MyCrowSoftTeamsActivityHandler(TeamsChannel channel, ILogger<MyCrowSoftTeamsActivityHandler> logger)
    {
        _channel = channel;
        _logger = logger;
    }

    protected override Task OnMessageActivityAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken)
    {
        _logger.LogDebug("[Teams] Message from {From}: {Text}",
            turnContext.Activity.From?.Name, turnContext.Activity.Text);

        _channel.OnActivity(turnContext);
        return Task.CompletedTask;
    }

    protected override Task OnMembersAddedAsync(
        IList<ChannelAccount> membersAdded,
        ITurnContext<IConversationUpdateActivity> turnContext,
        CancellationToken cancellationToken)
    {
        foreach (var member in membersAdded)
        {
            if (member.Id != turnContext.Activity.Recipient.Id)
            {
                _logger.LogInformation("[Teams] Member added: {Name}", member.Name);
            }
        }

        return Task.CompletedTask;
    }

    protected override Task OnTeamsChannelCreatedAsync(
        ChannelInfo channelInfo,
        TeamInfo teamInfo,
        ITurnContext<IConversationUpdateActivity> turnContext,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("[Teams] Channel created: {Channel} in team {Team}",
            channelInfo.Name, teamInfo.Name);
        return Task.CompletedTask;
    }
}
