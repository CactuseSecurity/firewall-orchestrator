using AGUI.Abstractions;
using AGUI.Server;
using FWO.Ai.Harness.Agent;
using FWO.Ai.Harness.Mcp;
using Microsoft.Agents.AI;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// AG-UI endpoint of the harness server at <see cref="HarnessServerSetup.kAgUiPath"/>: a client posts a run (AG-UI
/// RunAgentInput) and receives its events as server-sent events. It does what the AG-UI hosting of Microsoft Agent
/// Framework does for a stateless server (no session store), and in addition registers the run so that its user can stop
/// it (see <see cref="RunStopEndpoint"/>): a run the user stopped ends with RUN_FINISHED of the outcome cancelled, as
/// AG-UI 1.0 expects of a producer ending a run early. The AG-UI hosting cannot send that outcome. The events are made by
/// the AG-UI server of the SDK, which also closes a text message still open before RUN_FINISHED. A run that failed for a
/// reason the client can explain to its user ends with RUN_ERROR of the code of that reason (see <see cref="RunErrorCode"/>).
/// </summary>
internal static class AgUiRunEndpoint
{
    /// <summary>
    /// Runs the agent of the calling user with the AG-UI input and returns its event stream.
    /// </summary>
    /// <returns>The event stream; 400 without input or without valid run id (see <see cref="RunRegistry.IsValidRunId"/>),
    /// 404 without bearer token, 409 if the user already runs a run with the same run id.</returns>
    /// <exception cref="InvalidOperationException">No AI settings are in effect, see <see cref="AgentFactoryHolder.UnavailableReason"/>.</exception>
    internal static async Task<IResult> RunAsync([FromBody] RunAgentInput? input, HttpContext context, CancellationToken cancellationToken)
    {
        if (input == null || !RunRegistry.IsValidRunId(input.RunId))
        {
            return Results.BadRequest();
        }
        IServiceProvider services = context.RequestServices;
        HarnessSettings settings = services.GetRequiredService<HarnessSettings>();
        RunStop runStop = new(TimeSpan.FromSeconds(settings.ToolStopGraceSeconds), cancellationToken);
        context.Response.RegisterForDispose(runStop);
        string userId = HarnessRateLimiting.GetPartitionKey(context.User);
        IDisposable? registration = services.GetRequiredService<RunRegistry>().TryRegister(userId, input.RunId, runStop);
        if (registration == null)
        {
            return Results.Conflict();
        }
        context.Response.RegisterForDispose(registration);
        ChatRequestContext requestContext = input.ToChatRequestContext(services.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions);
        if (string.IsNullOrWhiteSpace(requestContext.Input.ThreadId))
        {
            requestContext.Input.ThreadId = Guid.NewGuid().ToString("N");
        }
        ToolApprovalScope approvals = new(services.GetRequiredService<ToolApprovalStore>(), new ToolApprovalOwner(userId, requestContext.Input.ThreadId));
        ExternalMcpRun externalMcp = new(services.GetRequiredService<ExternalMcpServers>());
        context.Response.RegisterForDisposeAsync(externalMcp);
        AIAgent? agent = HarnessServerSetup.SelectUserAgent(context, services.GetRequiredService<AgentFactoryHolder>(), settings, runStop, approvals, externalMcp);
        if (agent == null)
        {
            return Results.NotFound();
        }
        AgentSession session = await agent.CreateSessionAsync(cancellationToken);
        ChatClientAgentRunOptions runOptions = new() { ChatOptions = requestContext.ChatOptions };
        RunErrorCode runErrorCode = new();
        IAsyncEnumerable<AgentResponseUpdate> updates = runErrorCode.RecordAsync(
            agent.RunStreamingAsync(requestContext.Messages, session, runOptions, cancellationToken), cancellationToken);
        IAsyncEnumerable<BaseEvent> events = updates.AsChatResponseUpdatesAsync().AsAGUIEventStreamAsync(requestContext, cancellationToken);
        IAsyncEnumerable<BaseEvent> eventsWithErrorCode = runErrorCode.ApplyAsync(events, cancellationToken);
        return TypedResults.ServerSentEvents(WithStopOutcomeAsync(eventsWithErrorCode, runStop, cancellationToken));
    }

    /// <summary>
    /// Returns the events of a run, with the outcome of its RUN_FINISHED set to cancelled if the agent ended the run
    /// because its user stopped it (see <see cref="RunStop.EndedByStop"/>). A run ending with an interrupt keeps it.
    /// </summary>
    /// <param name="events">Events of the run</param>
    /// <param name="runStop">Stop of the run</param>
    /// <param name="cancellationToken">Cancelled when the request ends</param>
    internal static async IAsyncEnumerable<BaseEvent> WithStopOutcomeAsync(IAsyncEnumerable<BaseEvent> events, RunStop runStop,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (BaseEvent aguiEvent in events.WithCancellation(cancellationToken))
        {
            if (aguiEvent is RunFinishedEvent { Outcome: null or RunFinishedSuccessOutcome } runFinished && runStop.EndedByStop)
            {
                runFinished.Outcome = new RunFinishedCancelledOutcome();
            }
            yield return aguiEvent;
        }
    }
}
