using AGUI.Abstractions;
using FWO.Ai.Harness.Hosting;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests <see cref="RunErrorCode"/>: a run that failed because the AI provider sent no usable answer ends with RUN_ERROR of
/// the code <see cref="AiRunErrorCodes.kProviderAnswerInvalid"/>, without details of the failure, while every other failed
/// run keeps the code of the AG-UI server of the SDK; directly and through the AG-UI endpoint.
/// </summary>
[TestFixture]
internal class HarnessRunErrorCodeTest
{
    private const string kThreadId = "thread-1";
    private const string kQuestion = "Which roles do I have?";
    private const string kSdkErrorCode = "StreamingError";
    private const string kSdkErrorMessage = "An error occurred while streaming the agent response.";
    private const string kInvalidAnswerDetails = "The AI provider OpenAi ended its streamed answer for the model secret-model without content and without finish reason";
    private const string kOtherFailure = "provider unavailable";
    private const string kTypeProperty = "type";
    private const string kCodeProperty = "code";
    private const string kMessageProperty = "message";
    private const int kChainLongerThanSearched = 12;

    /// <summary>
    /// Verifies the error code of a failure: that of an invalid answer, also as inner exception, none for other failures.
    /// </summary>
    [Test]
    public void GetCode_KnowsTheInvalidAnswerAlsoAsInnerException()
    {
        AiProviderInvalidAnswerException invalidAnswer = new(kInvalidAnswerDetails);

        Assert.Multiple(() =>
        {
            Assert.That(RunErrorCode.GetCode(invalidAnswer), Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(RunErrorCode.GetCode(new InvalidOperationException(kOtherFailure, invalidAnswer)), Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(RunErrorCode.GetCode(new InvalidOperationException(kOtherFailure)), Is.Null);
        });
    }

    /// <summary>
    /// Verifies that the search for the reason of a failure is bounded.
    /// </summary>
    [Test]
    public void GetCode_SearchesABoundedNumberOfInnerExceptions()
    {
        Exception exception = new AiProviderInvalidAnswerException(kInvalidAnswerDetails);
        for (int depth = 0; depth < kChainLongerThanSearched; depth++)
        {
            exception = new InvalidOperationException(kOtherFailure, exception);
        }

        Assert.That(RunErrorCode.GetCode(exception), Is.Null);
    }

    /// <summary>
    /// Verifies that the code of a failure of the updates is set on the RUN_ERROR, and that the failure passes unchanged.
    /// </summary>
    [Test]
    public async Task RecordAndApply_InvalidAnswer_SetsItsCodeOnTheRunError()
    {
        RunErrorCode runErrorCode = new();
        AiProviderInvalidAnswerException invalidAnswer = new(kInvalidAnswerDetails);

        Exception? failure = await CatchFailureAsync(runErrorCode, invalidAnswer);
        RunErrorEvent runError = await ApplyToRunErrorAsync(runErrorCode);

        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.SameAs(invalidAnswer));
            Assert.That(runErrorCode.Code, Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(runError.Code, Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(runError.Message, Is.EqualTo(kSdkErrorMessage));
        });
    }

    /// <summary>
    /// Verifies that the RUN_ERROR of any other failure, or of a run that did not fail, keeps the code of the SDK.
    /// </summary>
    [Test]
    public async Task RecordAndApply_OtherFailureOrNone_KeepsTheCodeOfTheSdk()
    {
        RunErrorCode afterOtherFailure = new();
        await CatchFailureAsync(afterOtherFailure, new InvalidOperationException(kOtherFailure));
        RunErrorCode withoutFailure = new();

        RunErrorEvent otherRunError = await ApplyToRunErrorAsync(afterOtherFailure);
        RunErrorEvent runErrorWithoutFailure = await ApplyToRunErrorAsync(withoutFailure);

        Assert.Multiple(() =>
        {
            Assert.That(afterOtherFailure.Code, Is.Null);
            Assert.That(otherRunError.Code, Is.EqualTo(kSdkErrorCode));
            Assert.That(runErrorWithoutFailure.Code, Is.EqualTo(kSdkErrorCode));
        });
    }

    /// <summary>
    /// Verifies through the AG-UI endpoint that a run whose provider sent no usable answer ends with RUN_ERROR of its own
    /// code and without the details of the failure, while another failure keeps the code of the SDK.
    /// </summary>
    [Test]
    public async Task Run_WhenProviderAnswerIsInvalid_EndsWithItsCodeWithoutDetails()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient()
            .Respond((_, _, _) => Task.FromException<ChatResponse>(new AiProviderInvalidAnswerException(kInvalidAnswerDetails)))
            .Respond((_, _, _) => Task.FromException<ChatResponse>(new InvalidOperationException(kOtherFailure)));
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        JsonElement invalidAnswerError = GetRunError(await HarnessTestServer.RunAsync(httpClient, accessToken, kThreadId, kQuestion));
        JsonElement otherError = GetRunError(await HarnessTestServer.RunAsync(httpClient, accessToken, kThreadId, kQuestion));

        Assert.Multiple(() =>
        {
            Assert.That(invalidAnswerError.GetProperty(kCodeProperty).GetString(), Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(invalidAnswerError.GetProperty(kMessageProperty).GetString(), Does.Not.Contain(kInvalidAnswerDetails));
            Assert.That(otherError.GetProperty(kCodeProperty).GetString(), Is.EqualTo(kSdkErrorCode));
        });
    }

    /// <summary>
    /// Reads updates that fail with the given exception through the recorder and returns the failure passed on.
    /// </summary>
    private static async Task<Exception?> CatchFailureAsync(RunErrorCode runErrorCode, Exception failure)
    {
        try
        {
            await foreach (AgentResponseUpdate _ in runErrorCode.RecordAsync(FailingUpdates(failure), CancellationToken.None))
            {
                // the updates fail before the first one
            }
        }
        catch (Exception exception)
        {
            return exception;
        }
        return null;
    }

    /// <summary>
    /// Passes the events the AG-UI server of the SDK sends for a failed run through the recorder and returns its RUN_ERROR.
    /// </summary>
    private static async Task<RunErrorEvent> ApplyToRunErrorAsync(RunErrorCode runErrorCode)
    {
        List<BaseEvent> events = [];
        await foreach (BaseEvent aguiEvent in runErrorCode.ApplyAsync(FailedRunEvents(), CancellationToken.None))
        {
            events.Add(aguiEvent);
        }
        return events.OfType<RunErrorEvent>().Single();
    }

    /// <summary>
    /// Returns the RUN_ERROR event of the events of a run.
    /// </summary>
    private static JsonElement GetRunError(List<JsonElement> events)
    {
        return events.Single(aguiEvent => aguiEvent.GetProperty(kTypeProperty).GetString() == HarnessTestServer.kRunError);
    }

    /// <summary>
    /// Updates of a run that fail with the given exception before the first update.
    /// </summary>
    private static async IAsyncEnumerable<AgentResponseUpdate> FailingUpdates(Exception failure, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        ExceptionDispatchInfo.Throw(failure);
        yield break;
    }

    /// <summary>
    /// Events the AG-UI server of the SDK sends for a failed run.
    /// </summary>
    private static async IAsyncEnumerable<BaseEvent> FailedRunEvents()
    {
        await Task.Yield();
        yield return new RunStartedEvent { ThreadId = kThreadId, RunId = "run-1" };
        yield return new RunErrorEvent { Code = kSdkErrorCode, Message = kSdkErrorMessage };
    }
}
