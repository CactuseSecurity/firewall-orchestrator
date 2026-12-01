using AGUI.Abstractions;
using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Agents.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// Error code of the RUN_ERROR of one run: the AG-UI server of the SDK sends the same code and the same generic message
/// for every failed run. A run that failed for a reason the client can explain to its user gets the code of that reason
/// instead (see <see cref="AiRunErrorCodes"/>), so that the client can show its own message. The message stays the generic
/// one of the SDK, so that no details of the failure reach the client; the agent logs them (see
/// <see cref="Agent.FwoUserAgent"/>).
/// </summary>
internal sealed class RunErrorCode
{
    /// <summary>Maximum number of inner exceptions searched for the reason of a failure.</summary>
    private const int kMaxInnerExceptionDepth = 10;

    private string? code;

    /// <summary>The error code for the RUN_ERROR of the run; null while the run has not failed for a known reason.</summary>
    internal string? Code => code;

    /// <summary>
    /// Returns the error code of a failure: that of the first known reason in the exception or its inner exceptions; null
    /// if it has none, so that the code of the SDK stays.
    /// </summary>
    /// <param name="exception">Why the run failed</param>
    internal static string? GetCode(Exception exception)
    {
        Exception? current = exception;
        for (int depth = 0; current != null && depth <= kMaxInnerExceptionDepth; depth++)
        {
            if (current is AiProviderInvalidAnswerException)
            {
                return AiRunErrorCodes.kProviderAnswerInvalid;
            }
            current = current.InnerException;
        }
        return null;
    }

    /// <summary>
    /// Returns the updates of the run, recording the error code of a failure before it is passed on.
    /// </summary>
    /// <param name="updates">Updates of the run</param>
    /// <param name="cancellationToken">Cancelled when the request ends</param>
    internal async IAsyncEnumerable<AgentResponseUpdate> RecordAsync(IAsyncEnumerable<AgentResponseUpdate> updates,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator(cancellationToken);
        while (await MoveNextRecordingAsync(enumerator))
        {
            yield return enumerator.Current;
        }
    }

    /// <summary>
    /// Returns the events of the run, with the recorded error code set on its RUN_ERROR. The SDK makes the RUN_ERROR after
    /// the failure passed <see cref="RecordAsync"/>, so the code is known by then.
    /// </summary>
    /// <param name="events">Events of the run</param>
    /// <param name="cancellationToken">Cancelled when the request ends</param>
    internal async IAsyncEnumerable<BaseEvent> ApplyAsync(IAsyncEnumerable<BaseEvent> events, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (BaseEvent aguiEvent in events.WithCancellation(cancellationToken))
        {
            if (aguiEvent is RunErrorEvent runError && code != null)
            {
                runError.Code = code;
            }
            yield return aguiEvent;
        }
    }

    /// <summary>
    /// Moves to the next update; a failure records its error code and is passed on unchanged.
    /// </summary>
    private async Task<bool> MoveNextRecordingAsync(IAsyncEnumerator<AgentResponseUpdate> enumerator)
    {
        try
        {
            return await enumerator.MoveNextAsync();
        }
        catch (Exception exception)
        {
            code = GetCode(exception);
            throw;
        }
    }
}
