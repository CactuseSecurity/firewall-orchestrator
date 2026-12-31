using FWO.Ai.Client;
using FWO.Ai.Client.ReasonChecks;
using FWO.Ai.Harness.Hosting;
using FWO.Ai.Harness.Settings;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.Net;
using System.Text;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the chat client of the UI (FWO.Ai.Client) against the AG-UI endpoint of the stateless harness server on a test
/// server, with a scripted chat client instead of an AI provider and the MCP server pipeline on another test server:
/// prompts, conversations sent again with every run, tool approval through interrupts and resume entries, run errors
/// and refused runs.
/// </summary>
[TestFixture]
internal class ClientHarnessTest
{
    private const string kThreadId = "thread-client";
    private const string kQuestion = "Which roles do I have?";
    private const string kNextQuestion = "And now?";
    private const string kAnswer = "Verdict: GENUINE\nCriteria:\nPurpose: met";
    private const string kNextAnswer = "Still a reporter.";
    private const string kReason = "Der Applikationsserver liest Kundendaten für die Auftragsprüfung aus der Datenbank.";
    private const string kConnectionName = "Kundendaten lesen";
    private const string kGerman = "German";
    private const string kGivenLanguageInstruction = "in the language \"German\"";
    private const string kInterfaceHint = "interface the app offers to other apps";
    private const string kCallId = "call-store";
    private const string kValue = "value-approved";
    private const string kProviderFailure = "provider unavailable";
    private const string kInvalidToken = "not-a-jwt";
    private const char kLongContextCharacter = 'x';
    private const int kSingleRunPerMinute = 1;
    private const int kContextOverLimit = ReasonCheckLimits.kMaxContextLength + 500;
    private const int kShortKeepAliveIntervalMilliseconds = 30;
    private const int kShortIdleTimeoutMilliseconds = 500;
    private const int kIdleTimeoutsOfSlowModel = 3;
    private const int kSnapshotsAfterApprovedCall = 2;
    private const int kSnapshotsWithoutApprovedCall = 1;
    private const int kStopWaitTimeoutSeconds = 30;
    private const int kFirstRequest = 0;
    private const string kPartialAnswer = "You are a rep";
    private const string kUiPage = "networkmodelling/12";
    private const string kPageNoteStart = "\n\n<ui_page>The user sent this message from the page \"/";
    private const string kPageNoteEnd = "\" of the Firewall Orchestrator user interface. It may or may not be related to the message.</ui_page>";

    private static readonly Uri kTestServerUri = new("http://localhost/");
    private static readonly TimeSpan kShortKeepAliveInterval = TimeSpan.FromMilliseconds(kShortKeepAliveIntervalMilliseconds);
    private static readonly TimeSpan kShortIdleTimeout = TimeSpan.FromMilliseconds(kShortIdleTimeoutMilliseconds);
    private static readonly List<string> kApprovedValues = [kValue];
    private static readonly List<string> kNoValues = [];
    private static readonly List<string> kCallIds = [kCallId];
    private static readonly List<string> kFirstAndSecondTurn = [kQuestion, kAnswer, kNextQuestion];
    private static readonly List<string> kBothTurns = [kQuestion, kAnswer, kNextQuestion, kNextAnswer];
    private static readonly List<string> kQuestionOnly = [kQuestion];
    private static readonly List<ChatRole> kPromptAndAnswerRoles = [ChatRole.User, ChatRole.Assistant];
    private static readonly List<ChatRole> kToolTurnRoles = [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant];
    private static readonly List<ChatRole> kToolCallRoles = [ChatRole.User, ChatRole.Assistant, ChatRole.Tool];
    private static readonly List<ChatMessage> kNoMessages = [];
    private static readonly List<ChatMessage> kQuestionMessages = [new(ChatRole.User, kQuestion)];
    private static readonly List<string> kQuestionAndStopNote = [kQuestion, FWO.Ai.Harness.Agent.ConversationSnapshot.kStopNote];
    private static readonly TimeSpan kStopWaitTimeout = TimeSpan.FromSeconds(kStopWaitTimeoutSeconds);

    /// <summary>
    /// Verifies that a connection reason check runs the MCP prompt with the reason and the language through the harness,
    /// streams the answer, names the thread of the run, and ends with the conversation: the expanded prompt and the answer.
    /// </summary>
    [Test]
    public async Task RunPrompt_WithConnectionReasonCheck_StreamsAnswerAndReturnsConversation()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }.RespondWithText(kAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Modeller));
        ConnectionReasonCheck check = new() { Reason = kReason, Kind = ConnectionReasonKind.Interface, Name = kConnectionName, Language = kGerman };

        ClientRun run = await ClientRun.RunAsync(client, kNoMessages, check.ToPromptRequest().ToChatOptions());

        Assert.That(run.Text, Is.EqualTo(kAnswer));
        Assert.That(run.ThreadId, Is.Not.Null.And.Not.Empty);
        Assert.That(run.Errors, Is.Empty);
        Assert.That(ReasonVerdictParser.Parse(run.Text), Is.EqualTo(ReasonVerdict.Genuine));
        string sentPrompt = chatClient.ReceivedMessages.Single().Single().Text;
        Assert.That(sentPrompt, Does.Contain(kReason));
        Assert.That(sentPrompt, Does.Contain(kConnectionName));
        Assert.That(sentPrompt, Does.Contain(kInterfaceHint));
        Assert.That(sentPrompt, Does.Contain(kGivenLanguageInstruction));
        Assert.That(run.Conversation?.Select(message => message.Role), Is.EqualTo(kPromptAndAnswerRoles));
        Assert.That(run.Conversation?[0].Text, Is.EqualTo(sentPrompt));
        Assert.That(run.Conversation?[1].Text, Is.EqualTo(kAnswer));
    }

    /// <summary>
    /// Verifies that the MCP server accepts a reason check whose arguments are at the limits of the client, so that the
    /// limits of the client and the server are in step.
    /// </summary>
    [Test]
    public async Task RunPrompt_WithArgumentsAtClientLimits_IsAccepted()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }.RespondWithText(kAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Modeller));
        string longContext = new(kLongContextCharacter, kContextOverLimit);
        ConnectionReasonCheck check = new()
        {
            Reason = new string('r', ReasonCheckLimits.kMaxReasonLength),
            Name = longContext,
            App = longContext,
            Source = longContext,
            Destination = longContext,
            Service = longContext,
            Language = new string('l', ReasonCheckLimits.kMaxLanguageLength)
        };

        ChatResponse response = await client.GetResponseAsync(kNoMessages, check.ToPromptRequest().ToChatOptions());

        Assert.That(response.Text, Is.EqualTo(kAnswer));
        Assert.That(AgentConversation.TryGetSnapshot(response, out List<ChatMessage>? conversation), Is.True);
        Assert.That(conversation, Has.Count.EqualTo(kPromptAndAnswerRoles.Count));
        Assert.That(chatClient.ReceivedMessages.Single().Single().Text, Does.Contain(ConnectionReasonCheck.kCutMarker));
    }

    /// <summary>
    /// Verifies that a run sending the conversation of the previous run followed by a new question continues that
    /// conversation, although the harness keeps none, and ends with the conversation of both turns.
    /// </summary>
    [Test]
    public async Task Run_WithConversationOfPreviousRun_ContinuesConversation()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }.RespondWithText(kAnswer).RespondWithText(kNextAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> firstMessages = [new ChatMessage(ChatRole.User, kQuestion)];

        ClientRun first = await ClientRun.RunAsync(client, firstMessages, new ChatOptions());
        List<ChatMessage> secondMessages = [.. first.Conversation!, new ChatMessage(ChatRole.User, kNextQuestion)];
        ClientRun second = await ClientRun.RunAsync(client, secondMessages, new ChatOptions { ConversationId = first.ThreadId });

        Assert.That(first.Text, Is.EqualTo(kAnswer));
        Assert.That(second.Text, Is.EqualTo(kNextAnswer));
        Assert.That(second.ThreadId, Is.EqualTo(first.ThreadId));
        Assert.That(HarnessTestSetup.GetTexts(chatClient.ReceivedMessages[^1]), Is.EqualTo(kFirstAndSecondTurn));
        Assert.That(HarnessTestSetup.GetTexts(second.Conversation!), Is.EqualTo(kBothTurns));
    }

    /// <summary>
    /// Verifies that the page of the UI the client sends with a run (forwardedProps.page) reaches the model as note on
    /// the user message and comes back in the conversation, so that client and harness agree on the property and the
    /// note survives the AG-UI snapshot.
    /// </summary>
    [Test]
    public async Task Run_WithPageOfTheUi_SendsThePageAsNoteOnTheUserMessage()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }.RespondWithText(kAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        ChatOptions options = AgentConversation.CreateRunOptions(kThreadId, AgentConversation.CreateRunId(), kUiPage);

        ClientRun run = await ClientRun.RunAsync(client, kQuestionMessages, options);

        string expectedUserText = kQuestion + kPageNoteStart + kUiPage + kPageNoteEnd;
        Assert.That(run.Text, Is.EqualTo(kAnswer));
        Assert.That(chatClient.ReceivedMessages.Single().Single().Text, Is.EqualTo(expectedUserText));
        Assert.That(chatClient.ReceivedOptions.Single()?.Instructions, Is.EqualTo(HarnessTestSetup.kInstructions));
        Assert.That(run.Conversation?.First().Text, Is.EqualTo(expectedUserText));
    }

    /// <summary>
    /// Verifies the approval of a tool that is not read-only: the run is interrupted with the approval request naming
    /// the tool call, and resuming it with the conversation of the interrupted run and the answer runs the tool only if
    /// approved. The conversation of the resumed run holds the tool call and its result, and a provider accepts it as
    /// history of the next run.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Resume_AfterInterrupt_RunsToolOnlyIfApproved(bool approved)
    {
        McpTestToolCalls toolCalls = new();
        await using WebApplication mcpApp = await McpTestServer.StartWith(mcpServer => McpTestWriteTools.Register(mcpServer, toolCalls));
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCallId, McpTestWriteTools.kStoreValueTool, CreateArguments(kValue))
            .RespondWithText(kAnswer)
            .RespondWithText(kNextAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> questionMessages = [new ChatMessage(ChatRole.User, kQuestion)];

        ClientRun interrupted = await ClientRun.RunAsync(client, questionMessages, new ChatOptions { ConversationId = kThreadId });

        ToolApprovalRequestContent request = interrupted.ApprovalRequests.Single();
        FunctionCallContent? requestedCall = request.ToolCall as FunctionCallContent;
        Assert.That(request.RequestId, Is.Not.Empty);
        Assert.That(requestedCall?.CallId, Is.EqualTo(kCallId));
        Assert.That(requestedCall?.Name, Is.EqualTo(McpTestWriteTools.kStoreValueTool));
        Assert.That(GetStringArgument(requestedCall, McpTestWriteTools.kValueArgument), Is.EqualTo(kValue));
        Assert.That(HarnessTestSetup.GetTexts(interrupted.Conversation!), Is.EqualTo(kQuestionOnly));
        Assert.That(toolCalls.StoredValues, Is.Empty);

        List<AIContent> approvalAnswer = [request.CreateResponse(approved)];
        List<ChatMessage> resumeMessages = [.. interrupted.Conversation!, new ChatMessage(ChatRole.User, approvalAnswer)];
        ClientRun resumed = await ClientRun.RunAsync(client, resumeMessages, new ChatOptions { ConversationId = kThreadId });

        Assert.That(resumed.Text, Is.EqualTo(kAnswer));
        Assert.That(toolCalls.StoredValues, Is.EqualTo(approved ? kApprovedValues : kNoValues));
        Assert.That(resumed.SnapshotCount, Is.EqualTo(approved ? kSnapshotsAfterApprovedCall : kSnapshotsWithoutApprovedCall));
        Assert.That(resumed.Conversation?.Select(message => message.Role), Is.EqualTo(kToolTurnRoles));
        Assert.That(HarnessTestSetup.GetCallIds(resumed.Conversation!), Is.EqualTo(kCallIds));
        Assert.That(HarnessTestSetup.GetResultCallIds(resumed.Conversation!), Is.EqualTo(kCallIds));

        List<ChatMessage> nextMessages = [.. resumed.Conversation!, new ChatMessage(ChatRole.User, kNextQuestion)];
        ClientRun next = await ClientRun.RunAsync(client, nextMessages, new ChatOptions { ConversationId = kThreadId });

        Assert.That(next.Text, Is.EqualTo(kNextAnswer));
        Assert.That(chatClient.Rejections, Is.Empty);
    }

    /// <summary>
    /// Verifies that a resumed run failing after the approved tool ran ends with an error and with the conversation up
    /// to the tool result, so that the client keeps the call that was made.
    /// </summary>
    [Test]
    public async Task Resume_WhenProviderFailsAfterApprovedToolRan_ReturnsErrorAndConversationWithToolCall()
    {
        McpTestToolCalls toolCalls = new();
        await using WebApplication mcpApp = await McpTestServer.StartWith(mcpServer => McpTestWriteTools.Register(mcpServer, toolCalls));
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCallId, McpTestWriteTools.kStoreValueTool, CreateArguments(kValue))
            .Respond((_, _, _) => Task.FromException<ChatResponse>(new InvalidOperationException(kProviderFailure)));
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> questionMessages = [new ChatMessage(ChatRole.User, kQuestion)];
        ClientRun interrupted = await ClientRun.RunAsync(client, questionMessages, new ChatOptions { ConversationId = kThreadId });
        ToolApprovalRequestContent request = interrupted.ApprovalRequests.Single();
        List<AIContent> approvalAnswer = [request.CreateResponse(true)];
        List<ChatMessage> resumeMessages = [.. interrupted.Conversation!, new ChatMessage(ChatRole.User, approvalAnswer)];

        ClientRun resumed = await ClientRun.RunAsync(client, resumeMessages, new ChatOptions { ConversationId = kThreadId });

        Assert.That(resumed.Errors, Has.Count.EqualTo(1));
        Assert.That(resumed.Errors.Single().Message, Does.Not.Contain(kProviderFailure));
        Assert.That(resumed.Conversation?.Select(message => message.Role), Is.EqualTo(kToolCallRoles));
        Assert.That(HarnessTestSetup.GetCallIds(resumed.Conversation!), Is.EqualTo(kCallIds));
        Assert.That(HarnessTestSetup.GetResultCallIds(resumed.Conversation!), Is.EqualTo(kCallIds));
        Assert.That(toolCalls.StoredValues, Is.EqualTo(kApprovedValues));
    }

    /// <summary>
    /// Verifies that a resumed run sends the conversation up to the result of the approved tool call right after the
    /// tool ran, while the model is still working on the answer, so that a client cancelling the run then keeps the
    /// call that was made, and that a provider accepts that conversation as history of the next run.
    /// </summary>
    [Test]
    public async Task Resume_CancelledAfterApprovedToolRan_HasSentConversationWithToolCall()
    {
        McpTestToolCalls toolCalls = new();
        await using WebApplication mcpApp = await McpTestServer.StartWith(mcpServer => McpTestWriteTools.Register(mcpServer, toolCalls));
        BlockingAnswer blockingAnswer = new();
        ScriptedChatClient chatClient = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCallId, McpTestWriteTools.kStoreValueTool, CreateArguments(kValue))
            .Respond(blockingAnswer.AnswerAsync)
            .RespondWithText(kNextAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> questionMessages = [new ChatMessage(ChatRole.User, kQuestion)];
        ClientRun interrupted = await ClientRun.RunAsync(client, questionMessages, new ChatOptions { ConversationId = kThreadId });
        ToolApprovalRequestContent request = interrupted.ApprovalRequests.Single();
        List<AIContent> approvalAnswer = [request.CreateResponse(true)];
        List<ChatMessage> resumeMessages = [.. interrupted.Conversation!, new ChatMessage(ChatRole.User, approvalAnswer)];

        List<ChatMessage>? conversation = await ReadUntilSnapshotThenCancelAsync(client, resumeMessages, blockingAnswer.Started);
        blockingAnswer.Release(kAnswer);

        Assert.That(toolCalls.StoredValues, Is.EqualTo(kApprovedValues));
        Assert.That(conversation?.Select(message => message.Role), Is.EqualTo(kToolCallRoles));
        Assert.That(HarnessTestSetup.GetCallIds(conversation!), Is.EqualTo(kCallIds));
        Assert.That(HarnessTestSetup.GetResultCallIds(conversation!), Is.EqualTo(kCallIds));
        List<ChatMessage> nextMessages = [.. conversation!, new ChatMessage(ChatRole.User, kNextQuestion)];
        ClientRun next = await ClientRun.RunAsync(client, nextMessages, new ChatOptions { ConversationId = kThreadId });
        Assert.That(next.Text, Is.EqualTo(kNextAnswer));
        Assert.That(chatClient.Rejections, Is.Empty);
    }

    /// <summary>
    /// Verifies that a run failing in the harness ends with an error, without the details of the failure and without
    /// a conversation, so that the client keeps the conversation it sent.
    /// </summary>
    [Test]
    public async Task Run_WhenProviderFails_ReturnsErrorWithoutConversation()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient()
            .Respond((_, _, _) => Task.FromException<ChatResponse>(new InvalidOperationException(kProviderFailure)));
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> messages = [new ChatMessage(ChatRole.User, kQuestion)];

        ClientRun run = await ClientRun.RunAsync(client, messages, new ChatOptions());

        ErrorContent error = run.Errors.Single();
        Assert.That(error.Message, Is.Not.Empty);
        Assert.That(error.Message, Does.Not.Contain(kProviderFailure));
        Assert.That(run.Conversation, Is.Null);
    }

    /// <summary>
    /// Verifies that a run whose AI provider sent no usable answer ends with an error of its own code, which the UI shows
    /// its own message for, without the details of the failure.
    /// </summary>
    [Test]
    public async Task Run_WhenProviderAnswerIsInvalid_ReturnsErrorWithItsCode()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient()
            .Respond((_, _, _) => Task.FromException<ChatResponse>(new AiProviderInvalidAnswerException(kProviderFailure)));
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        List<ChatMessage> messages = [new ChatMessage(ChatRole.User, kQuestion)];

        ClientRun run = await ClientRun.RunAsync(client, messages, new ChatOptions());

        ErrorContent error = run.Errors.Single();
        Assert.Multiple(() =>
        {
            Assert.That(error.ErrorCode, Is.EqualTo(AiRunErrorCodes.kProviderAnswerInvalid));
            Assert.That(error.Message, Does.Not.Contain(kProviderFailure));
            Assert.That(run.Conversation, Is.Null);
        });
    }

    /// <summary>
    /// Verifies that a run with an invalid token is refused as unauthorized, without the token in the message.
    /// </summary>
    [Test]
    public async Task Run_WithInvalidToken_ThrowsUnauthorized()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new();
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, kInvalidToken);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => client.GetResponseAsync(kQuestion));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Unauthorized));
        Assert.That(exception?.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(exception?.Message, Does.Not.Contain(kInvalidToken));
        Assert.That(chatClient.ReceivedMessages, Is.Empty);
    }

    /// <summary>
    /// Verifies that a run of a user without an FWO user role is refused as forbidden.
    /// </summary>
    [Test]
    public async Task Run_WithAnonymousRole_ThrowsForbidden()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new();
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Anonymous));

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => client.GetResponseAsync(kQuestion));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Forbidden));
        Assert.That(chatClient.ReceivedMessages, Is.Empty);
    }

    /// <summary>
    /// Verifies that a run beyond the runs per minute of the user is refused as rate limited, with the time to wait.
    /// </summary>
    [Test]
    public async Task Run_BeyondRunsPerMinute_ThrowsRateLimited()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        ScriptedChatClient chatClient = new ScriptedChatClient().RespondWithText(kAnswer);
        HarnessSettings settings = new() { McpEndpoint = HarnessTestSetup.kTestMcpEndpoint, RunsPerMinute = kSingleRunPerMinute };
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient, settings);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        await client.GetResponseAsync(kQuestion);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => client.GetResponseAsync(kNextQuestion));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.RateLimited));
        Assert.That(exception?.RetryAfter, Is.EqualTo(TimeSpan.FromSeconds(HarnessRateLimiting.kRetryAfterSeconds)));
    }

    /// <summary>
    /// Verifies that a run whose model takes several idle timeouts of the client completes, as the keep-alive events of
    /// the harness restart the idle timeout while the model sends nothing.
    /// </summary>
    [Test]
    public async Task Run_WithModelSlowerThanIdleTimeout_CompletesThroughKeepAlive()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        BlockingAnswer blockingAnswer = new();
        ScriptedChatClient chatClient = new ScriptedChatClient().Respond(blockingAnswer.AnswerAsync);
        HarnessSettings settings = new() { McpEndpoint = HarnessTestSetup.kTestMcpEndpoint, KeepAliveInterval = kShortKeepAliveInterval };
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient, settings);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri, kShortIdleTimeout);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        Task<ChatResponse> running = client.GetResponseAsync(kQuestion);
        await blockingAnswer.Started;

        await Task.Delay(kShortIdleTimeout * kIdleTimeoutsOfSlowModel);
        blockingAnswer.Release(kNextAnswer);
        ChatResponse response = await running;

        Assert.That(response.Text, Is.EqualTo(kNextAnswer));
    }

    /// <summary>
    /// Verifies that a run whose harness sends nothing for the idle timeout of the client, as its keep-alive interval is
    /// longer, ends as timeout.
    /// </summary>
    [Test]
    public async Task Run_WithHarnessSilentForIdleTimeout_ThrowsTimeout()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        BlockingAnswer blockingAnswer = new();
        ScriptedChatClient chatClient = new ScriptedChatClient().Respond(blockingAnswer.AnswerAsync);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, chatClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri, kShortIdleTimeout);
        using IChatClient client = CreateClient(factory, McpTestServer.CreateMiddlewareToken(Roles.Reporter));

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => client.GetResponseAsync(kQuestion));
        blockingAnswer.Release(kAnswer);

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Timeout));
    }

    /// <summary>
    /// Verifies that a run sent with a run id of its own can be stopped through the factory: the harness ends it as
    /// stopped, with a conversation of the question and the note for the model but without the partial answer, and a
    /// stop request for a run that is not going on reports so.
    /// </summary>
    [Test]
    public async Task StopRun_OfRunGoingOn_EndsItAsStoppedWithTheQuestion()
    {
        await using WebApplication mcpApp = await McpTestServer.Start();
        PartialAnswerChatClient providerClient = new(new ScriptedChatClient(), kFirstRequest, kPartialAnswer);
        await using WebApplication app = await HarnessTestServer.Start(mcpApp, providerClient);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);
        using IChatClient client = CreateClient(factory, accessToken);
        string runId = AgentConversation.CreateRunId();

        Task<ClientRun> run = ClientRun.RunAsync(client, kQuestionMessages, AgentConversation.CreateRunOptions(kThreadId, runId));
        await providerClient.Started.WaitAsync(kStopWaitTimeout);
        bool stopping = await factory.StopRunAsync(runId, _ => Task.FromResult<string?>(accessToken));
        ClientRun stoppedRun = await run.WaitAsync(kStopWaitTimeout);
        bool stoppingUnknownRun = await factory.StopRunAsync(AgentConversation.CreateRunId(), _ => Task.FromResult<string?>(accessToken));

        Assert.That(stopping, Is.True);
        Assert.That(stoppedRun.Stopped, Is.True);
        Assert.That(stoppedRun.Text, Is.EqualTo(kPartialAnswer));
        Assert.That(stoppedRun.Errors, Is.Empty);
        Assert.That(stoppedRun.Conversation?.Select(message => message.Text), Is.EqualTo(kQuestionAndStopNote));
        Assert.That(stoppingUnknownRun, Is.False);
    }

    /// <summary>
    /// Verifies that the settings refresh of the client gets the state of the settings the harness read for an admin,
    /// and that the harness refuses it for other users.
    /// </summary>
    [Test]
    public async Task RefreshSettings_AsAdmin_GetsStateOfHarnessAndOtherUsersAreRefused()
    {
        FakeAiSettingsSource source = new() { Settings = new AiRuntimeSettings(new AiSettings()) };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(new HarnessSettings(), source);
        using HttpClient httpClient = app.GetTestClient();
        using FwoAgentChatClientFactory factory = new(httpClient, kTestServerUri);
        string adminToken = McpTestServer.CreateMiddlewareToken(Roles.Admin);
        string reporterToken = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        AiSettingsApplyResult result = await factory.RefreshSettingsAsync(_ => Task.FromResult<string?>(adminToken)).WaitAsync(kStopWaitTimeout);
        AgentClientException? refusal = await Assert.ThrowsAsync<AgentClientException>(() =>
            factory.RefreshSettingsAsync(_ => Task.FromResult<string?>(reporterToken)));

        Assert.That(result.Status, Is.EqualTo(AiSettingsApplyStatus.NotConfigured));
        Assert.That(refusal?.Failure, Is.EqualTo(AgentClientFailure.Forbidden));
    }

    /// <summary>
    /// Creates a chat client sending its runs to the harness on the test server with the given token.
    /// </summary>
    private static IChatClient CreateClient(FwoAgentChatClientFactory factory, string accessToken)
    {
        return factory.CreateChatClient(_ => Task.FromResult<string?>(accessToken));
    }

    /// <summary>
    /// Streams a run until the harness sent a conversation, waits until the model has been asked for the answer, and
    /// cancels the run, as a user cancelling while the model works.
    /// </summary>
    /// <returns>The conversation the harness sent; null if it sent none.</returns>
    private static async Task<List<ChatMessage>?> ReadUntilSnapshotThenCancelAsync(IChatClient client, List<ChatMessage> messages, Task modelAsked)
    {
        using CancellationTokenSource cancellation = new();
        List<ChatMessage>? conversation = null;
        await Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            ChatOptions options = new() { ConversationId = kThreadId };
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options, cancellation.Token))
            {
                if (AgentConversation.TryGetSnapshot(update, out List<ChatMessage>? snapshot))
                {
                    conversation = snapshot;
                    await modelAsked;
                    await cancellation.CancelAsync();
                }
            }
        });
        return conversation;
    }

    /// <summary>
    /// Creates the arguments of a call of the test tool storing the given value.
    /// </summary>
    private static Dictionary<string, object?> CreateArguments(string value)
    {
        return new Dictionary<string, object?> { [McpTestWriteTools.kValueArgument] = value };
    }

    /// <summary>
    /// Returns the value of a string argument of a tool call, which the AG-UI chat client reads as JSON.
    /// </summary>
    private static string? GetStringArgument(FunctionCallContent? call, string name)
    {
        object? value = null;
        call?.Arguments?.TryGetValue(name, out value);
        return value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : value?.ToString();
    }

    /// <summary>
    /// What a streamed run returned: the text of the answer, the thread, the tool approval requests, the errors and the
    /// conversation the harness sent at the end of the run.
    /// </summary>
    private sealed class ClientRun
    {
        private readonly StringBuilder text = new();

        /// <summary>Text of the answer of the run.</summary>
        internal string Text => text.ToString();

        /// <summary>Thread of the run, named by RUN_STARTED.</summary>
        internal string? ThreadId { get; private set; }

        /// <summary>Conversation the harness sent at the end of the run; null if it sent none.</summary>
        internal List<ChatMessage>? Conversation { get; private set; }

        /// <summary>Number of conversations the harness sent in the run.</summary>
        internal int SnapshotCount { get; private set; }

        /// <summary>Tool approval requests that interrupted the run.</summary>
        internal List<ToolApprovalRequestContent> ApprovalRequests { get; } = [];

        /// <summary>Errors the run ended with.</summary>
        internal List<ErrorContent> Errors { get; } = [];

        /// <summary>Whether the harness ended the run as stopped by the user.</summary>
        internal bool Stopped { get; private set; }

        /// <summary>
        /// Sends a run with the given messages and options and collects its updates.
        /// </summary>
        internal static async Task<ClientRun> RunAsync(IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions options)
        {
            ClientRun run = new();
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options))
            {
                run.Apply(update);
            }
            return run;
        }

        /// <summary>
        /// Collects an update of the run.
        /// </summary>
        private void Apply(ChatResponseUpdate update)
        {
            if (AgentConversation.TryGetThreadId(update, out string? threadId))
            {
                ThreadId = threadId;
            }
            if (AgentConversation.TryGetSnapshot(update, out List<ChatMessage>? conversation))
            {
                Conversation = conversation;
                SnapshotCount++;
            }
            if (update.Role == ChatRole.Assistant || update.Role == null)
            {
                text.Append(update.Text);
            }
            Stopped = Stopped || AgentConversation.IsStopped(update);
            ApprovalRequests.AddRange(update.Contents.OfType<ToolApprovalRequestContent>());
            Errors.AddRange(update.Contents.OfType<ErrorContent>());
        }
    }
}
