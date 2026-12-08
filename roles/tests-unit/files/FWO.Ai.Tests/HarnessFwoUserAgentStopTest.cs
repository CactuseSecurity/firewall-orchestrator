using FWO.Ai.Harness.Agent;
using FWO.Basics;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests a run of the user agent that the user stops: only the step of the AI going on is discarded (an answer, a
/// summary of the history), a tool call going on keeps the result it finishes within the grace period and is cancelled
/// through MCP after it, the agent loop does not ask the model again, and the run ends without failure with the user's
/// input, the finished steps and the note for the model. The tool calls of one step run at the same time.
/// </summary>
[TestFixture]
internal class HarnessFwoUserAgentStopTest
{
    private const string kQuestion = "Which roles do I have?";
    private const string kPartialAnswer = "You are a rep";
    private const string kAnswer = "You are a reporter.";
    private const string kCallId = "call-wait";
    private const string kSecondCallId = "call-wait-second";
    private const string kCurrentUserCallId = "call-user";
    private const int kLongGraceSeconds = 60;
    private const int kWaitTimeoutSeconds = 30;
    private const int kFirstRequest = 0;
    private const int kSecondRequest = 1;
    private const int kTwoCalls = 2;
    private const int kOneRequest = 1;
    private const int kMessageCharacters = 400;
    private const int kHistoryMessages = 8;
    private const int kCompactionContextWindowTokens = 1000;
    private const int kCompactionReserveTokens = 250;

    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(kWaitTimeoutSeconds);
    private static readonly List<string> kQuestionAndStopNote = [kQuestion, ConversationSnapshot.kStopNote];
    private static readonly List<ChatRole> kQuestionAndStopNoteRoles = [ChatRole.User, ChatRole.User];
    private static readonly List<ChatRole> kToolStepAndStopNoteRoles = [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User];
    private static readonly List<string> kCurrentUserCallIds = [kCurrentUserCallId];
    private static readonly List<string> kBothCallIds = [kCallId, kSecondCallId];

    /// <summary>
    /// Verifies that a stop while the model writes its answer discards the partial answer and ends the run without
    /// failure with the question and the note for the model.
    /// </summary>
    [Test]
    public async Task Run_StoppedWhileTheModelAnswers_KeepsTheQuestionWithStopNote()
    {
        await using WebApplication app = await McpTestServer.Start();
        PartialAnswerChatClient providerClient = new(new ScriptedChatClient(), kFirstRequest, kPartialAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        using RunStop runStop = new(kLongGrace);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, kQuestion);
        await providerClient.Started.WaitAsync(kWaitTimeout);
        runStop.RequestStop();
        List<AgentResponseUpdate> updates = await run.WaitAsync(kWaitTimeout);
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(updates);

        Assert.That(HarnessTestSetup.GetTexts(snapshot), Is.EqualTo(kQuestionAndStopNote));
        Assert.That(snapshot.Select(message => message.Role), Is.EqualTo(kQuestionAndStopNoteRoles));
        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that a stop before the run starts ends it with the question and the note, without asking the model.
    /// </summary>
    [Test]
    public async Task Run_StoppedBeforeItStarts_KeepsTheQuestionWithStopNote()
    {
        await using WebApplication app = await McpTestServer.Start();
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithText(kAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        using RunStop runStop = new(kLongGrace);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);
        runStop.RequestStop();

        List<AgentResponseUpdate> updates = await HarnessTestSetup.RunStreamingAsync(agent, kQuestion);

        Assert.That(HarnessTestSetup.GetTexts(HarnessTestSetup.GetSnapshot(updates)), Is.EqualTo(kQuestionAndStopNote));
        Assert.That(providerClient.ReceivedMessages, Is.Empty);
        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that a tool call going on at the stop keeps the result it finishes within the grace period, and that the
    /// model is not asked again.
    /// </summary>
    [Test]
    public async Task Run_StoppedDuringToolCall_KeepsResultFinishedWithinGracePeriod()
    {
        McpTestToolGate gate = new();
        await using WebApplication app = await McpTestServer.StartWith(mcpServer => McpTestWaitingTools.Register(mcpServer, gate));
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithFunctionCall(kCallId, McpTestWaitingTools.kWaitTool)
            .RespondWithText(kAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        using RunStop runStop = new(kLongGrace);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, kQuestion);
        Assert.That(await gate.WaitForStartedCallsAsync(1, kWaitTimeout), Is.True);
        runStop.RequestStop();
        gate.Release();
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(await run.WaitAsync(kWaitTimeout));

        Assert.That(snapshot.Select(message => message.Role), Is.EqualTo(kToolStepAndStopNoteRoles));
        Assert.That(GetResult(snapshot, kCallId), Does.Contain(McpTestWaitingTools.kReleasedResult));
        Assert.That(snapshot[^1].Text, Is.EqualTo(ConversationSnapshot.kStopNote));
        Assert.That(providerClient.ReceivedMessages, Has.Count.EqualTo(kOneRequest));
        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that a tool call still going on after the grace period is cancelled through MCP, so that the tool on the
    /// MCP server sees the cancellation, and that its result tells the model that it may have partially run.
    /// </summary>
    [Test]
    public async Task Run_StoppedDuringToolCall_CancelsTheMcpToolAfterGracePeriod()
    {
        McpTestToolGate gate = new();
        await using WebApplication app = await McpTestServer.StartWith(mcpServer => McpTestWaitingTools.Register(mcpServer, gate));
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithFunctionCall(kCallId, McpTestWaitingTools.kWaitTool)
            .RespondWithText(kAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        using RunStop runStop = new(TimeSpan.Zero);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, kQuestion);
        Assert.That(await gate.WaitForStartedCallsAsync(1, kWaitTimeout), Is.True);
        runStop.RequestStop();
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(await run.WaitAsync(kWaitTimeout));
        await gate.FirstCancelled.WaitAsync(kWaitTimeout);

        Assert.That(snapshot.Select(message => message.Role), Is.EqualTo(kToolStepAndStopNoteRoles));
        Assert.That(GetResult(snapshot, kCallId), Is.EqualTo(StoppableTool.kStoppedResult));
        Assert.That(providerClient.ReceivedMessages, Has.Count.EqualTo(kOneRequest));
    }

    /// <summary>
    /// Verifies that a stop while the model writes the answer after a finished tool step keeps the tool step and
    /// discards only the partial answer.
    /// </summary>
    [Test]
    public async Task Run_StoppedWhileTheModelAnswersAfterAToolStep_KeepsTheToolStep()
    {
        await using WebApplication app = await McpTestServer.Start();
        ScriptedChatClient scriptedClient = new ScriptedChatClient().RespondWithFunctionCall(kCurrentUserCallId, HarnessTestSetup.kCurrentUserTool);
        PartialAnswerChatClient providerClient = new(scriptedClient, kSecondRequest, kPartialAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        using RunStop runStop = new(kLongGrace);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, kQuestion);
        await providerClient.Started.WaitAsync(kWaitTimeout);
        runStop.RequestStop();
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(await run.WaitAsync(kWaitTimeout));

        Assert.That(snapshot.Select(message => message.Role), Is.EqualTo(kToolStepAndStopNoteRoles));
        Assert.That(HarnessTestSetup.GetCallIds(snapshot), Is.EqualTo(kCurrentUserCallIds));
        Assert.That(HarnessTestSetup.GetTexts(snapshot), Has.None.Contains(kPartialAnswer));
        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that a stop while the history is summarized keeps the history as the client sent it, without summary.
    /// </summary>
    [Test]
    public async Task Run_StoppedWhileTheHistoryIsCompacted_KeepsTheHistoryWithoutSummary()
    {
        await using WebApplication app = await McpTestServer.Start();
        BlockingAnswer summary = new();
        ScriptedChatClient providerClient = new ScriptedChatClient().Respond(summary.AnswerAsync).RespondWithText(kAnswer);
        AgentSettings agentSettings = new() { CompactionReserveTokens = kCompactionReserveTokens, ChatEnabled = true };
        using FwoAgentFactory factory = new(providerClient, kCompactionContextWindowTokens, agentSettings,
            mcpHandlerFactory: () => app.GetTestServer().CreateHandler());
        using RunStop runStop = new(kLongGrace);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, runStop, Roles.Reporter);
        List<ChatMessage> history = CreateLongHistory();
        List<ChatMessage> messages = [.. history, new ChatMessage(ChatRole.User, kQuestion)];

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, messages);
        await summary.Started.WaitAsync(kWaitTimeout);
        runStop.RequestStop();
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(await run.WaitAsync(kWaitTimeout));

        List<string> expectedTexts = [.. HarnessTestSetup.GetTexts(history), kQuestion, ConversationSnapshot.kStopNote];
        Assert.That(HarnessTestSetup.GetTexts(snapshot), Is.EqualTo(expectedTexts));
        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that the tool calls the model asks for in one step run at the same time.
    /// </summary>
    [Test]
    public async Task Run_ToolCallsOfOneStep_RunAtTheSameTime()
    {
        McpTestToolGate gate = new();
        await using WebApplication app = await McpTestServer.StartWith(mcpServer => McpTestWaitingTools.Register(mcpServer, gate));
        List<AIContent> calls = [new FunctionCallContent(kCallId, McpTestWaitingTools.kWaitTool), new FunctionCallContent(kSecondCallId, McpTestWaitingTools.kWaitTool)];
        ChatResponse twoCalls = new(new ChatMessage(ChatRole.Assistant, calls));
        ScriptedChatClient providerClient = new ScriptedChatClient().Respond((_, _, _) => Task.FromResult(twoCalls)).RespondWithText(kAnswer);
        using FwoAgentFactory factory = HarnessTestSetup.CreateFactory(app, providerClient);
        FwoUserAgent agent = HarnessTestSetup.CreateUserAgent(factory, Roles.Reporter);

        Task<List<AgentResponseUpdate>> run = HarnessTestSetup.RunStreamingAsync(agent, kQuestion);
        bool bothStarted = await gate.WaitForStartedCallsAsync(kTwoCalls, kWaitTimeout);
        gate.Release();
        List<ChatMessage> snapshot = HarnessTestSetup.GetSnapshot(await run.WaitAsync(kWaitTimeout));

        Assert.That(bothStarted, Is.True);
        Assert.That(HarnessTestSetup.GetResultCallIds(snapshot), Is.EquivalentTo(kBothCallIds));
        Assert.That(snapshot[^1].Text, Is.EqualTo(kAnswer));
    }

    /// <summary>
    /// Returns the result of the tool call with the given id.
    /// </summary>
    private static string? GetResult(List<ChatMessage> messages, string callId)
    {
        FunctionResultContent result = HarnessTestSetup.GetContents<FunctionResultContent>(messages).Single(content => content.CallId == callId);
        return result.Result?.ToString();
    }

    /// <summary>
    /// Creates a history above the compaction threshold of the small context window.
    /// </summary>
    private static List<ChatMessage> CreateLongHistory()
    {
        List<ChatMessage> history = [];
        for (int index = 0; index < kHistoryMessages; index++)
        {
            ChatRole role = index % 2 == 0 ? ChatRole.User : ChatRole.Assistant;
            history.Add(new ChatMessage(role, $"{index}:" + new string('x', kMessageCharacters)));
        }
        return history;
    }
}
