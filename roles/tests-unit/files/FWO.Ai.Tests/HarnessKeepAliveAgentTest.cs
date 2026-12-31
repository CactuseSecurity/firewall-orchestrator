using AGUI.Abstractions;
using FWO.Ai.Harness.Hosting;
using FWO.Basics;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the keep-alive of the AG-UI event stream: updates arriving in time pass without keep-alive, a silent run gets a
/// keep-alive CUSTOM event after each interval, failures and the cancellation are passed on, and the harness server
/// starts the response of a silent run with RUN_STARTED and a keep-alive, followed by the answer once the model answers.
/// </summary>
[TestFixture]
internal class HarnessKeepAliveAgentTest
{
    private const string kThreadId = "thread-keepalive";
    private const string kQuestion = "Which roles do I have?";
    private const string kAnswer = "You are a reporter.";
    private const string kFirstText = "first";
    private const string kSecondText = "second";
    private const string kFailure = "provider unavailable";
    private const string kEventStreamMediaType = "text/event-stream";
    private const int kShortIntervalMilliseconds = 20;
    private const int kKeepAlivesBeforeRelease = 2;

    private static readonly TimeSpan kShortInterval = TimeSpan.FromMilliseconds(kShortIntervalMilliseconds);
    private static readonly TimeSpan kLongInterval = TimeSpan.FromMinutes(10);
    private static readonly List<string> kBothTexts = [kFirstText, kSecondText];
    private static readonly List<string> kFirstTextOnly = [kFirstText];
    private static readonly List<string> kSecondTextOnly = [kSecondText];
    private static readonly List<string> kStartAndKeepAlive = [HarnessTestServer.kRunStarted, HarnessTestServer.kCustom];
    private static readonly List<string> kQuestionAndAnswer = [kQuestion, kAnswer];

    /// <summary>
    /// Verifies that updates arriving within the interval are passed on unchanged and in order, without keep-alive.
    /// </summary>
    [Test]
    public async Task Updates_ArrivingInTime_PassWithoutKeepAlive()
    {
        IAsyncEnumerable<AgentResponseUpdate> updates = KeepAliveAgent.WithKeepAliveAsync(TextsAsync(kBothTexts), kLongInterval, CancellationToken.None);

        List<AgentResponseUpdate> received = await CollectAsync(updates);

        Assert.That(received.Select(GetText), Is.EqualTo(kBothTexts));
        Assert.That(received.Where(IsKeepAlive), Is.Empty);
    }

    /// <summary>
    /// Verifies that a run sending nothing gets a keep-alive after each interval until its next update, which is passed
    /// on once it arrives.
    /// </summary>
    [Test]
    public async Task SilentRun_GetsKeepAliveAfterEachInterval()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IAsyncEnumerable<AgentResponseUpdate> updates = KeepAliveAgent.WithKeepAliveAsync(TextAfterAsync(release.Task, kSecondText), kShortInterval, CancellationToken.None);
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator();
        List<AgentResponseUpdate> beforeRelease = [];

        for (int keepAlive = 0; keepAlive < kKeepAlivesBeforeRelease; keepAlive++)
        {
            Assert.That(await enumerator.MoveNextAsync(), Is.True);
            beforeRelease.Add(enumerator.Current);
        }
        release.SetResult();
        List<AgentResponseUpdate> afterRelease = await CollectRestAsync(enumerator);

        Assert.That(beforeRelease, Has.All.Matches<AgentResponseUpdate>(update => update is not null && IsKeepAlive(update)));
        Assert.That(afterRelease.Where(update => !IsKeepAlive(update)).Select(GetText), Is.EqualTo(kSecondTextOnly));
    }

    /// <summary>
    /// Verifies that a keep-alive is an update without contents whose raw representation is the CUSTOM event, which the
    /// AG-UI hosting sends as it is.
    /// </summary>
    [Test]
    public void CreateUpdate_IsCustomEventWithoutContents()
    {
        ChatResponseUpdate update = KeepAliveAgent.CreateUpdate().AsChatResponseUpdate();

        CustomEvent? customEvent = update.RawRepresentation as CustomEvent;
        Assert.That(customEvent?.Name, Is.EqualTo(KeepAliveAgent.kEventName));
        Assert.That(customEvent?.Type, Is.EqualTo(HarnessTestServer.kCustom));
        Assert.That(update.Contents, Is.Empty);
    }

    /// <summary>
    /// Verifies that a failure of the run is passed on after the updates before it.
    /// </summary>
    [Test]
    public async Task Failure_IsPassedOnAfterPreviousUpdates()
    {
        List<AgentResponseUpdate> received = [];
        IAsyncEnumerable<AgentResponseUpdate> updates = KeepAliveAgent.WithKeepAliveAsync(TextThenFailureAsync(kFirstText), kLongInterval, CancellationToken.None);

        InvalidOperationException? exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (AgentResponseUpdate update in updates)
            {
                received.Add(update);
            }
        });

        Assert.That(exception?.Message, Is.EqualTo(kFailure));
        Assert.That(received.Select(GetText), Is.EqualTo(kFirstTextOnly));
    }

    /// <summary>
    /// Verifies that the cancellation of a run waiting for its next update ends it and disposes the updates of the run.
    /// </summary>
    [Test]
    public async Task Cancellation_WhileWaiting_EndsRunAndDisposesUpdates()
    {
        using CancellationTokenSource cancellation = new();
        DisposalTracker tracker = new();
        IAsyncEnumerable<AgentResponseUpdate> updates = KeepAliveAgent.WithKeepAliveAsync(WaitForCancellationAsync(tracker), kLongInterval, cancellation.Token);
        IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator();
        ValueTask<bool> pendingMove = enumerator.MoveNextAsync();

        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await pendingMove);
        await enumerator.DisposeAsync();
        Assert.That(tracker.Disposed, Is.True);
    }

    /// <summary>
    /// Verifies that the agent refuses an interval that is not positive.
    /// </summary>
    [Test]
    public void Constructor_WithNonPositiveInterval_Throws()
    {
        using ScriptedChatClient chatClient = new();
        ChatClientAgent innerAgent = new(chatClient);

        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new KeepAliveAgent(innerAgent, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new KeepAliveAgent(innerAgent, -kShortInterval));
        Assert.DoesNotThrow(() => _ = new KeepAliveAgent(innerAgent, kShortInterval));
    }

    /// <summary>
    /// Verifies that the harness server starts the response of a run whose model sends nothing with RUN_STARTED and a
    /// keep-alive, and streams the answer and the snapshot without keep-alive once the model answers.
    /// </summary>
    [Test]
    public async Task Run_WhileModelIsSilent_StreamsKeepAliveBeforeAnswer()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        BlockingAnswer blockingAnswer = new();
        ScriptedChatClient chatClient = new ScriptedChatClient().Respond(blockingAnswer.AnswerAsync);
        HarnessSettings settings = new() { McpEndpoint = HarnessTestSetup.kTestMcpEndpoint, KeepAliveInterval = kShortInterval };
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient, settings);
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        using HttpResponseMessage response = await HarnessTestServer.PostRun(app.GetTestClient(), accessToken, HarnessTestServer.CreateRunBody(kThreadId, kQuestion));
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync());
        List<JsonElement> eventsBeforeAnswer = await ReadUntilKeepAliveAsync(reader);
        blockingAnswer.Release(kAnswer);
        List<JsonElement> eventsAfterKeepAlive = HarnessTestServer.ParseEvents(await reader.ReadToEndAsync());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo(kEventStreamMediaType));
        Assert.That(HarnessTestServer.GetEventTypes(eventsBeforeAnswer), Is.EqualTo(kStartAndKeepAlive));
        Assert.That(eventsBeforeAnswer[^1].GetProperty("name").GetString(), Is.EqualTo(KeepAliveAgent.kEventName));
        Assert.That(HarnessTestServer.GetText(eventsAfterKeepAlive), Is.EqualTo(kAnswer));
        Assert.That(HarnessTestServer.GetSnapshotTexts(eventsAfterKeepAlive), Is.EqualTo(kQuestionAndAnswer));
        Assert.That(HarnessTestServer.GetEventTypes(eventsAfterKeepAlive)[^1], Is.EqualTo(HarnessTestServer.kRunFinished));
    }

    /// <summary>
    /// Reads the events of the response up to and including the first keep-alive.
    /// </summary>
    private static async Task<List<JsonElement>> ReadUntilKeepAliveAsync(StreamReader reader)
    {
        List<JsonElement> events = [];
        while (await reader.ReadLineAsync() is string line)
        {
            events.AddRange(HarnessTestServer.ParseEvents(line));
            if (events.Count > 0 && HarnessTestServer.GetEventTypes(events)[^1] == HarnessTestServer.kCustom)
            {
                return events;
            }
        }
        return events;
    }

    /// <summary>
    /// Returns whether the update is a keep-alive.
    /// </summary>
    private static bool IsKeepAlive(AgentResponseUpdate update)
    {
        return update.AsChatResponseUpdate().RawRepresentation is CustomEvent { Name: KeepAliveAgent.kEventName };
    }

    /// <summary>
    /// Returns the text of the update.
    /// </summary>
    private static string GetText(AgentResponseUpdate update)
    {
        return update.AsChatResponseUpdate().Text;
    }

    /// <summary>
    /// Creates an update holding the text of the assistant.
    /// </summary>
    private static AgentResponseUpdate CreateTextUpdate(string text)
    {
        return new AgentResponseUpdate(new ChatResponseUpdate(ChatRole.Assistant, text));
    }

    /// <summary>
    /// Returns updates holding the texts at once.
    /// </summary>
    private static async IAsyncEnumerable<AgentResponseUpdate> TextsAsync(IEnumerable<string> texts)
    {
        foreach (string text in texts)
        {
            await Task.Yield();
            yield return CreateTextUpdate(text);
        }
    }

    /// <summary>
    /// Returns an update holding the text once the gate is open.
    /// </summary>
    private static async IAsyncEnumerable<AgentResponseUpdate> TextAfterAsync(Task gate, string text)
    {
        await gate;
        yield return CreateTextUpdate(text);
    }

    /// <summary>
    /// Returns an update holding the text and then fails.
    /// </summary>
    private static async IAsyncEnumerable<AgentResponseUpdate> TextThenFailureAsync(string text)
    {
        yield return CreateTextUpdate(text);
        await Task.Yield();
        throw new InvalidOperationException(kFailure);
    }

    /// <summary>
    /// Waits for the cancellation of the run, noting that the updates were disposed.
    /// </summary>
    private static async IAsyncEnumerable<AgentResponseUpdate> WaitForCancellationAsync(DisposalTracker tracker,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            yield return CreateTextUpdate(kFirstText);
        }
        finally
        {
            tracker.Disposed = true;
        }
    }

    /// <summary>
    /// Reads all updates.
    /// </summary>
    private static async Task<List<AgentResponseUpdate>> CollectAsync(IAsyncEnumerable<AgentResponseUpdate> updates)
    {
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator();
        return await CollectRestAsync(enumerator);
    }

    /// <summary>
    /// Reads the remaining updates of the enumerator.
    /// </summary>
    private static async Task<List<AgentResponseUpdate>> CollectRestAsync(IAsyncEnumerator<AgentResponseUpdate> enumerator)
    {
        List<AgentResponseUpdate> updates = [];
        while (await enumerator.MoveNextAsync())
        {
            updates.Add(enumerator.Current);
        }
        return updates;
    }

    /// <summary>
    /// Notes whether the updates of a run were disposed.
    /// </summary>
    private sealed class DisposalTracker
    {
        /// <summary>Whether the updates were disposed.</summary>
        internal bool Disposed { get; set; }
    }
}
