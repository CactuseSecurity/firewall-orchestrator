using AGUI.Abstractions;
using FWO.Ai.Harness.Agent;
using FWO.Ai.Harness.Hosting;
using FWO.Basics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using NUnit.Framework;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the stop request of the harness server and the end of a stopped run on its event stream: users stop only their
/// own runs, the run ends with the snapshot and RUN_FINISHED of the outcome cancelled after its open text message was
/// closed, run ids are checked and used once per user at a time, and stop requests count against the rate budget of runs.
/// </summary>
[TestFixture]
internal class HarnessRunStopEndpointTest
{
    private const string kThreadId = "thread-stop";
    private const string kQuestion = "Which roles do I have?";
    private const string kPartialAnswer = "You are a rep";
    private const string kAnswer = "You are a reporter.";
    private const string kOtherUserName = "other-user";
    private const string kUnknownRunId = "run_unknown";
    private const string kCancelledOutcome = "cancelled";
    private const string kSuccessOutcome = "success";
    private const string kInvalidJson = "{";
    private const int kFirstRequest = 0;
    private const int kSingleRequestPerMinute = 1;
    private const int kWaitTimeoutSeconds = 30;
    private const int kLongGraceSeconds = 60;

    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(kWaitTimeoutSeconds);
    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly List<string> kQuestionAndStopNote = [kQuestion, ConversationSnapshot.kStopNote];

    /// <summary>
    /// Verifies that the user of a run can stop it, and that its event stream then closes the partial answer and ends
    /// with the snapshot holding the question and the note, and with RUN_FINISHED of the outcome cancelled.
    /// </summary>
    [Test]
    public async Task Stop_OfOwnRun_EndsItsStreamWithSnapshotAndCancelledOutcome()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        PartialAnswerChatClient providerClient = new(new ScriptedChatClient(), kFirstRequest, kPartialAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, providerClient);
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);
        JsonObject runInput = HarnessTestServer.CreateRunInput(kThreadId, kQuestion);

        Task<HttpResponseMessage> run = HarnessTestServer.PostRun(httpClient, accessToken, runInput.ToJsonString());
        await providerClient.Started.WaitAsync(kWaitTimeout);
        using HttpResponseMessage stop = await HarnessTestServer.PostStop(httpClient, accessToken,
            HarnessTestServer.CreateStopBody(HarnessTestServer.GetRunId(runInput)));
        using HttpResponseMessage runResponse = await run.WaitAsync(kWaitTimeout);
        List<JsonElement> events = await HarnessTestServer.ReadEventsAsync(runResponse).WaitAsync(kWaitTimeout);
        List<string> eventTypes = HarnessTestServer.GetEventTypes(events.Where(IsNoKeepAlive));

        Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(HarnessTestServer.GetText(events), Is.EqualTo(kPartialAnswer));
        Assert.That(eventTypes[^1], Is.EqualTo(HarnessTestServer.kRunFinished));
        Assert.That(eventTypes.IndexOf(HarnessTestServer.kTextMessageEnd), Is.LessThan(eventTypes.Count - 1));
        Assert.That(eventTypes, Does.Contain(HarnessTestServer.kMessagesSnapshot));
        Assert.That(GetOutcome(events), Is.EqualTo(kCancelledOutcome));
        Assert.That(HarnessTestServer.GetSnapshotTexts(events), Is.EqualTo(kQuestionAndStopNote));
    }

    /// <summary>
    /// Verifies that another user cannot stop a run, also knowing its run id, and that the run goes on to its answer.
    /// </summary>
    [Test]
    public async Task Stop_OfOtherUsersRun_IsNotFoundAndTheRunGoesOn()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        BlockingAnswer answer = new();
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, new ScriptedChatClient().Respond(answer.AnswerAsync));
        using HttpClient httpClient = app.GetTestClient();
        JsonObject runInput = HarnessTestServer.CreateRunInput(kThreadId, kQuestion);

        Task<HttpResponseMessage> run = HarnessTestServer.PostRun(httpClient, McpTestServer.CreateMiddlewareToken(Roles.Reporter), runInput.ToJsonString());
        await answer.Started.WaitAsync(kWaitTimeout);
        using HttpResponseMessage stop = await HarnessTestServer.PostStop(httpClient, McpTestServer.CreateUserToken(kOtherUserName, Roles.Reporter),
            HarnessTestServer.CreateStopBody(HarnessTestServer.GetRunId(runInput)));
        answer.Release(kAnswer);
        using HttpResponseMessage runResponse = await run.WaitAsync(kWaitTimeout);
        List<JsonElement> events = await HarnessTestServer.ReadEventsAsync(runResponse).WaitAsync(kWaitTimeout);

        Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(HarnessTestServer.GetText(events), Is.EqualTo(kAnswer));
        Assert.That(GetOutcome(events), Is.EqualTo(kSuccessOutcome));
    }

    /// <summary>
    /// Verifies that a stop request needs a token, a valid run id and a run going on.
    /// </summary>
    [Test]
    public async Task Stop_WithoutTokenValidRunIdOrRun_IsRefused()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, new ScriptedChatClient());
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        using HttpResponseMessage withoutToken = await HarnessTestServer.PostStop(httpClient, null, HarnessTestServer.CreateStopBody(kUnknownRunId));
        using HttpResponseMessage unknownRun = await HarnessTestServer.PostStop(httpClient, accessToken, HarnessTestServer.CreateStopBody(kUnknownRunId));
        using HttpResponseMessage blankRunId = await HarnessTestServer.PostStop(httpClient, accessToken, HarnessTestServer.CreateStopBody(" "));
        using HttpResponseMessage tooLongRunId = await HarnessTestServer.PostStop(httpClient, accessToken,
            HarnessTestServer.CreateStopBody(new string('r', RunRegistry.kMaxRunIdLength + 1)));
        using HttpResponseMessage invalidJson = await HarnessTestServer.PostStop(httpClient, accessToken, kInvalidJson);

        Assert.That(withoutToken.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(unknownRun.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(blankRunId.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(tooLongRunId.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(invalidJson.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>
    /// Verifies that a run needs a valid run id, and that a user cannot start a second run with the run id of a run going
    /// on, which would make the first one unstoppable.
    /// </summary>
    [Test]
    public async Task Run_WithoutValidOrWithUsedRunId_IsRefused()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        BlockingAnswer answer = new();
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, new ScriptedChatClient().Respond(answer.AnswerAsync));
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);
        JsonObject runInput = HarnessTestServer.CreateRunInput(kThreadId, kQuestion);
        JsonObject inputWithoutRunId = HarnessTestServer.CreateRunInput(kThreadId, kQuestion);
        inputWithoutRunId["runId"] = "";

        Task<HttpResponseMessage> run = HarnessTestServer.PostRun(httpClient, accessToken, runInput.ToJsonString());
        await answer.Started.WaitAsync(kWaitTimeout);
        using HttpResponseMessage sameRunId = await HarnessTestServer.PostRun(httpClient, accessToken, runInput.ToJsonString());
        using HttpResponseMessage withoutRunId = await HarnessTestServer.PostRun(httpClient, accessToken, inputWithoutRunId.ToJsonString());
        answer.Release(kAnswer);
        using HttpResponseMessage runResponse = await run.WaitAsync(kWaitTimeout);
        await HarnessTestServer.ReadEventsAsync(runResponse).WaitAsync(kWaitTimeout);

        Assert.That(sameRunId.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(withoutRunId.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>
    /// Verifies that stop requests count against the same budget per user and minute as runs: a stop request uses up the
    /// budget of a run, and once it is used up, stop requests are refused like runs.
    /// </summary>
    [Test]
    public async Task StopRequests_CountAgainstTheBudgetOfTheRuns()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        HarnessSettings settings = new() { McpEndpoint = HarnessTestSetup.kTestMcpEndpoint, RunsPerMinute = kSingleRequestPerMinute };
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithText(kAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, providerClient, settings);
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        using HttpResponseMessage firstStop = await HarnessTestServer.PostStop(httpClient, accessToken, HarnessTestServer.CreateStopBody(kUnknownRunId));
        using HttpResponseMessage run = await HarnessTestServer.PostRun(httpClient, accessToken, HarnessTestServer.CreateRunBody(kThreadId, kQuestion));
        using HttpResponseMessage secondStop = await HarnessTestServer.PostStop(httpClient, accessToken, HarnessTestServer.CreateStopBody(kUnknownRunId));

        Assert.That(firstStop.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(run.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(secondStop.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    /// <summary>
    /// Verifies that only RUN_FINISHED of a run the agent ended because of the stop gets the outcome cancelled, and that
    /// a run ending with an interrupt keeps it.
    /// </summary>
    [Test]
    public async Task WithStopOutcome_SetsCancelledOnlyForRunEndedByStop()
    {
        using RunStop notEndedByStop = new(kLongGrace);
        using RunStop endedByStop = new(kLongGrace);
        endedByStop.MarkEndedByStop();

        RunFinishedEvent keptSuccess = await GetLastEventAsync(new RunFinishedEvent { Outcome = new RunFinishedSuccessOutcome() }, notEndedByStop);
        RunFinishedEvent stopped = await GetLastEventAsync(new RunFinishedEvent { Outcome = new RunFinishedSuccessOutcome() }, endedByStop);
        RunFinishedEvent keptInterrupt = await GetLastEventAsync(new RunFinishedEvent { Outcome = new RunFinishedInterruptOutcome() }, endedByStop);

        Assert.That(keptSuccess.Outcome, Is.InstanceOf<RunFinishedSuccessOutcome>());
        Assert.That(stopped.Outcome, Is.InstanceOf<RunFinishedCancelledOutcome>());
        Assert.That(keptInterrupt.Outcome, Is.InstanceOf<RunFinishedInterruptOutcome>());
    }

    /// <summary>
    /// Passes the event through the outcome of the stop and returns it.
    /// </summary>
    private static async Task<RunFinishedEvent> GetLastEventAsync(RunFinishedEvent runFinished, RunStop runStop)
    {
        List<BaseEvent> events = [runFinished];
        BaseEvent lastEvent = (await AgUiRunEndpoint.WithStopOutcomeAsync(events.ToAsyncEnumerable(), runStop, CancellationToken.None).ToListAsync())[^1];
        return (RunFinishedEvent)lastEvent;
    }

    /// <summary>
    /// Returns the type of the outcome of the run's RUN_FINISHED.
    /// </summary>
    private static string? GetOutcome(List<JsonElement> events)
    {
        JsonElement runFinished = events.Single(aguiEvent => aguiEvent.GetProperty("type").GetString() == HarnessTestServer.kRunFinished);
        return runFinished.GetProperty("outcome").GetProperty("type").GetString();
    }

    /// <summary>
    /// Tells whether an event is no keep-alive event of the harness.
    /// </summary>
    private static bool IsNoKeepAlive(JsonElement aguiEvent)
    {
        return aguiEvent.GetProperty("type").GetString() != HarnessTestServer.kCustom;
    }
}
