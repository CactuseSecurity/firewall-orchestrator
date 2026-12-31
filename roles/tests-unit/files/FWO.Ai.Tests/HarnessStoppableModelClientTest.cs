using FWO.Ai.Harness.Agent;
using Microsoft.Extensions.AI;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the client stopping the model requests of a run: a request after the stop is not sent, a request going on is
/// cancelled at the stop, also if the provider ends its stream instead of failing, and the shared provider client is not
/// disposed with it.
/// </summary>
[TestFixture]
[Parallelizable]
internal class HarnessStoppableModelClientTest
{
    private const string kQuestion = "Which roles do I have?";
    private const string kAnswer = "You are a reporter.";
    private const int kLongGraceSeconds = 60;

    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly List<ChatMessage> kQuestionMessages = [new(ChatRole.User, kQuestion)];

    /// <summary>
    /// Verifies that requests of a run that was not stopped are passed on.
    /// </summary>
    [Test]
    public async Task Requests_WithoutStop_ArePassedOn()
    {
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithText(kAnswer).RespondWithText(kAnswer);
        using RunStop runStop = new(kLongGrace);
        using StoppableModelClient client = new(providerClient, runStop);

        ChatResponse response = await client.GetResponseAsync(kQuestionMessages);
        ChatResponse streamedResponse = await client.GetStreamingResponseAsync(kQuestionMessages).ToChatResponseAsync();

        Assert.That(response.Text, Is.EqualTo(kAnswer));
        Assert.That(streamedResponse.Text, Is.EqualTo(kAnswer));
    }

    /// <summary>
    /// Verifies that no request is sent once the run was stopped.
    /// </summary>
    [Test]
    public async Task Requests_AfterStop_AreNotSent()
    {
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithText(kAnswer);
        using RunStop runStop = new(kLongGrace);
        using StoppableModelClient client = new(providerClient, runStop);
        runStop.RequestStop();

        await Assert.CatchAsync<OperationCanceledException>(async () => await client.GetResponseAsync(kQuestionMessages));
        await Assert.CatchAsync<OperationCanceledException>(async () => await client.GetStreamingResponseAsync(kQuestionMessages).ToChatResponseAsync());
        Assert.That(providerClient.ReceivedMessages, Is.Empty);
    }

    /// <summary>
    /// Verifies that the stop cancels a request going on.
    /// </summary>
    [Test]
    public async Task StreamingRequest_StoppedWhileGoingOn_IsCancelled()
    {
        BlockingAnswer answer = new();
        ScriptedChatClient providerClient = new ScriptedChatClient().Respond(answer.AnswerAsync);
        using RunStop runStop = new(kLongGrace);
        using StoppableModelClient client = new(providerClient, runStop);

        Task<ChatResponse> request = client.GetStreamingResponseAsync(kQuestionMessages).ToChatResponseAsync();
        await answer.Started;
        runStop.RequestStop();

        await Assert.CatchAsync<OperationCanceledException>(async () => await request);
    }

    /// <summary>
    /// Verifies that a request whose answer the provider ended at the stop is discarded, as it is not complete.
    /// </summary>
    [Test]
    public async Task Request_StoppedWhileTheProviderAnswers_IsDiscarded()
    {
        using RunStop runStop = new(kLongGrace);
        ScriptedChatClient providerClient = new ScriptedChatClient().Respond((_, _, _) =>
        {
            runStop.RequestStop();
            return Task.FromResult(ScriptedChatClient.CreateTextResponse(kAnswer));
        });
        using StoppableModelClient client = new(providerClient, runStop);

        await Assert.CatchAsync<OperationCanceledException>(async () => await client.GetResponseAsync(kQuestionMessages));
    }

    /// <summary>
    /// Verifies that disposing the client of a run leaves the provider client, which all runs share.
    /// </summary>
    [Test]
    public void Dispose_KeepsTheProviderClient()
    {
        ScriptedChatClient providerClient = new();
        using RunStop runStop = new(kLongGrace);
        StoppableModelClient client = new(providerClient, runStop);

        client.Dispose();

        Assert.That(providerClient.DisposeCount, Is.Zero);
    }
}
