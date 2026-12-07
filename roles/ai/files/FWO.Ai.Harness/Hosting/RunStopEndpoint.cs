using Microsoft.AspNetCore.Mvc;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// Body of a stop request, see <see cref="RunStopEndpoint"/>.
/// </summary>
public sealed class RunStopRequest
{
    /// <summary>
    /// Run id of the run to stop, as sent in its AG-UI input; not blank, at most <see cref="RunRegistry.kMaxRunIdLength"/>
    /// characters, without control characters.
    /// </summary>
    public string? RunId { get; set; }
}

/// <summary>
/// Stop request of the harness server at <see cref="HarnessServerSetup.kStopPath"/>, next to the AG-UI endpoint. AG-UI
/// defines no request of a client to stop a run, and dropping the connection cancels a tool call going on at once. With
/// the stop request, a run ends early with what it finished (see <see cref="Agent.RunStop"/>): its event stream ends with
/// the snapshot of the conversation and RUN_FINISHED with the outcome cancelled. Users can stop only their own runs. The
/// request answers at once: the run ends on its own event stream.
/// </summary>
internal static class RunStopEndpoint
{
    /// <summary>Maximum request body size of a stop request; it only names a run.</summary>
    internal const long kMaxRequestBodyBytes = 1024;

    /// <summary>
    /// Stops the run of the calling user named by the request.
    /// </summary>
    /// <returns>202 if the run was going on and stops; 404 if the user runs no run with this id (it has ended, or never
    /// was the user's); 400 if the request names no valid run id.</returns>
    internal static IResult Stop([FromBody] RunStopRequest? request, HttpContext context)
    {
        if (request == null || !RunRegistry.IsValidRunId(request.RunId))
        {
            return Results.BadRequest();
        }
        RunRegistry runRegistry = context.RequestServices.GetRequiredService<RunRegistry>();
        string userKey = HarnessRateLimiting.GetPartitionKey(context.User);
        return runRegistry.TryRequestStop(userKey, request.RunId) ? Results.Accepted() : Results.NotFound();
    }
}
