using FWO.Ai.Harness.Mcp;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// Agent of one FWO user for one request, created by <see cref="FwoAgentFactory.CreateUserAgent"/>. Each run
/// connects to the MCP server with the user's JWT, gets the instructions from it (naming the language of the user, see
/// <see cref="UiLanguage"/>), offers the model the tools this user
/// may call for this run only, and closes the connection when the run ends. The harness is stateless: a run takes the
/// conversation the client sends (see <see cref="TurnInput"/>), compacts its history once it exceeds the context
/// window, and ends with the conversation for the next run (see <see cref="ConversationSnapshot"/>). A tool not marked read-only
/// runs only once its <see cref="ToolApprovalRequestContent"/> has been answered. A turn of an AI function that is switched
/// off or not allowed for the roles of the user is refused before it reaches the MCP server or the AI provider, and a
/// turn of the reason check is offered no tools (see <see cref="AgentFeatureGate"/>). The user can stop a run (see
/// <see cref="RunStop"/>): it then ends early with what it finished.
/// </summary>
public sealed class FwoUserAgent : DelegatingAIAgent
{
    /// <summary>
    /// Name of the MCP prompt holding the instructions (system prompt) of the agent. The MCP server offers it
    /// (FWO.Ai.Mcp, AgentPrompts.kAgentInstructionsPromptName), keep both in step.
    /// </summary>
    internal const string kInstructionsPromptName = "fwo_agent_instructions";

    /// <summary>
    /// Argument of the instructions prompt naming the language the user has chosen in the UI (see <see cref="UiLanguage"/>).
    /// The MCP server takes it by this name (FWO.Ai.Mcp, AgentPrompts.kLanguageArgumentName), keep both in step.
    /// </summary>
    internal const string kInstructionsLanguageArgument = "language";

    private static readonly List<AgentResponseUpdate> kNoResponseUpdates = [];

    private readonly IChatReducer historyReducer;
    private readonly AgentSettings agentSettings;
    private readonly IReadOnlyCollection<string> userRoles;
    private readonly McpConnectionSettings userConnection;
    private readonly RunStop runStop;
    private readonly Func<HttpMessageHandler>? mcpHandlerFactory;
    private readonly ILoggerFactory? loggerFactory;
    private readonly ILogger logger;

    private readonly ToolApprovalScope approvalScope;
    private readonly ExternalMcpRun? externalMcp;

    /// <summary>
    /// Creates the user agent, see <see cref="FwoAgentFactory.CreateUserAgent"/>.
    /// </summary>
    /// <param name="runAgent">Agent running the turn of this request; it keeps no history</param>
    /// <param name="historyReducer">Compacts the history of a run, see <see cref="HistoryCompaction"/></param>
    /// <param name="agentSettings">Settings of the factory, deciding which AI functions the user may run; not changed later</param>
    /// <param name="userRun">Roles of the user, MCP connection with the user's JWT and stop of the run</param>
    /// <param name="mcpHandlerFactory">Creates the handler sending the MCP requests of a run, e.g. of a test server;
    /// a new <see cref="SocketsHttpHandler"/> per run if null</param>
    /// <param name="loggerFactory">Logger factory of the MCP clients and of failed runs</param>
    internal FwoUserAgent(AIAgent runAgent, IChatReducer historyReducer, AgentSettings agentSettings, UserRunContext userRun,
        Func<HttpMessageHandler>? mcpHandlerFactory, ILoggerFactory? loggerFactory)
        : base(runAgent)
    {
        this.historyReducer = historyReducer;
        this.agentSettings = agentSettings;
        userRoles = userRun.UserRoles;
        userConnection = userRun.UserConnection;
        runStop = userRun.RunStop;
        approvalScope = userRun.ApprovalScope;
        externalMcp = userRun.ExternalMcp;
        this.mcpHandlerFactory = mcpHandlerFactory;
        this.loggerFactory = loggerFactory;
        logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<FwoUserAgent>();
    }

    /// <summary>
    /// Runs a turn with the tools of the user; see <see cref="RunCoreStreamingAsync"/>.
    /// </summary>
    protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null,
        AgentRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        return RunCoreStreamingAsync(messages, session, options, cancellationToken).ToAgentResponseAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a streaming turn with the tools of the user. The run options are not passed on: the agent only takes the
    /// conversation, the prompt and the page of the FWO UI from them and offers the user's tools, so neither the AG-UI
    /// input nor options of the client reach the AI provider, except the checked page path in a note of the harness on
    /// the new user message (see <see cref="UiPage"/>). The last update holds the snapshot of the conversation. A failed
    /// run is logged, as the AG-UI hosting reports it to the client without details.
    /// </summary>
    /// <exception cref="ArgumentException">The run has no valid new user input, see <see cref="TurnInput.Read"/>, a
    /// malformed page, or a run of the reason check sends messages besides its prompt.</exception>
    /// <exception cref="NotSupportedException">The AG-UI input declares client tools.</exception>
    /// <exception cref="AgentFeatureDisabledException">The AI function of the run is switched off.</exception>
    /// <exception cref="AgentFeatureNotPermittedException">The AI function of the run is not allowed for the roles of the user.</exception>
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session = null, AgentRunOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IAsyncEnumerable<AgentResponseUpdate> updates = RunTurnAsync(messages, session, options, cancellationToken);
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator(cancellationToken);
        while (await MoveNextLoggingFailureAsync(enumerator, cancellationToken))
        {
            yield return enumerator.Current;
        }
    }

    /// <summary>
    /// Reads the turn input, refuses it if its AI function is switched off or not allowed for the roles of the user,
    /// prepares the turn (see <see cref="PrepareTurnUnlessStoppedAsync"/>), runs it on the agent of the run with the
    /// history and the new input, and returns the conversation for the next run. A turn stopped while it is prepared
    /// ends with the conversation the client sent, without a summary of a compaction that had not finished.
    /// </summary>
    private async IAsyncEnumerable<AgentResponseUpdate> RunTurnAsync(IEnumerable<ChatMessage> messages, AgentSession? session,
        AgentRunOptions? options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        TurnInput turnInput = TurnInput.Read(messages, options);
        AgentFeature feature = AgentFeatureGate.EnsureAllowed(turnInput, agentSettings, userRoles);
        RunToolApprovals approvals = new(approvalScope, externalMcp);
        await using PreparedTurn? turn = await PrepareTurnUnlessStoppedAsync(turnInput, feature, approvals, cancellationToken);
        if (turn == null)
        {
            runStop.MarkEndedByStop();
            List<ChatMessage> receivedMessages = [.. turnInput.History, .. turnInput.SentInput];
            yield return ConversationSnapshot.CreateStopped(receivedMessages, kNoResponseUpdates);
            yield break;
        }
        await foreach (AgentResponseUpdate update in RunWithSnapshotAsync(turn.RunMessages, session, turn.RunOptions, approvals, cancellationToken))
        {
            yield return update;
        }
    }

    /// <summary>
    /// Prepares a turn: connects to the MCP server, gets the new messages, compacts the history if needed, and loads the
    /// tools the turn is offered and the instructions. A stop of the run cancels the preparation.
    /// </summary>
    /// <returns>The turn ready to run; null if the run was stopped before.</returns>
    private async Task<PreparedTurn?> PrepareTurnUnlessStoppedAsync(TurnInput turnInput, AgentFeature feature, RunToolApprovals approvals,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runStop.StopToken);
        CancellationToken preparationToken = preparation.Token;
        PreparedTurn turn = new(userConnection.MaxConcurrentToolCalls);
        try
        {
            turn.McpConnection = await FwoMcpConnection.ConnectAsync(userConnection, mcpHandlerFactory?.Invoke(), loggerFactory, preparationToken);
            List<ChatMessage> newMessages = await turnInput.GetNewMessagesAsync(turn.McpConnection, preparationToken);
            turn.RunMessages = (await historyReducer.ReduceAsync(turnInput.History, preparationToken)).ToList();
            turn.RunMessages.AddRange(newMessages);
            List<AITool> tools = await GetToolsAsync(turn.McpConnection, feature, turn.ToolCallSlots, preparationToken);
            List<ChatMessage> instructionMessages = await turn.McpConnection.GetPromptMessagesAsync(kInstructionsPromptName,
                GetInstructionsArguments(turnInput), preparationToken);
            turn.RunOptions = CreateRunOptions(tools, JoinInstructions(instructionMessages));
            preparationToken.ThrowIfCancellationRequested();
            approvals.SetTools(tools);
            approvals.Verify(turn.RunMessages);
            return turn;
        }
        catch (Exception) when (IsStopped(cancellationToken))
        {
            await turn.DisposeAsync();
            return null;
        }
        catch
        {
            await turn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Returns the tools offered to the model in a turn of the given AI function: the tools of the user for the chat, of
    /// which those not marked read-only need the user's approval; none for the reason check, which only assesses the data
    /// of its prompt (see <see cref="AgentFeatureGate.OffersTools"/>). Each tool can be stopped with the run, and the
    /// calls of one step run at the same time in the given slots (see <see cref="StoppableTool"/>).
    /// </summary>
    private async Task<List<AITool>> GetToolsAsync(FwoMcpConnection mcpConnection, AgentFeature feature, SemaphoreSlim toolCallSlots,
        CancellationToken cancellationToken)
    {
        if (!AgentFeatureGate.OffersTools(feature))
        {
            return [];
        }
        List<AITool> tools = await mcpConnection.ListToolsAsync(cancellationToken);
        if (externalMcp != null)
        {
            tools.AddRange(await externalMcp.LoadToolsAsync(loggerFactory, cancellationToken));
        }
        return StoppableTool.WrapAll(ToolApproval.RequireApprovalUnlessReadOnly(tools), runStop, toolCallSlots);
    }

    /// <summary>
    /// Tells whether the user stopped the run, while the request is still going on.
    /// </summary>
    private bool IsStopped(CancellationToken cancellationToken)
    {
        return runStop.IsStopRequested && !cancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// Runs the turn on the agent of the run and ends with the snapshot of the conversation. Right after the result of a
    /// tool call the user approved, the snapshot up to that result is sent as well, so that a client dropping the
    /// connection before the end still knows that the call ran. If the run fails after it ran a tool, the snapshot up to
    /// the last tool result is sent before the failure is passed on (see <see cref="ConversationSnapshot.CreateUpToLastToolResult"/>);
    /// a run whose request was cancelled ends without snapshot. A run the user stopped ends without failure, with the
    /// snapshot of what it finished (see <see cref="ConversationSnapshot.CreateStopped"/>), unless its answer was
    /// complete before the stop.
    /// </summary>
    private async IAsyncEnumerable<AgentResponseUpdate> RunWithSnapshotAsync(List<ChatMessage> runMessages, AgentSession? session,
        ChatClientAgentRunOptions runOptions, RunToolApprovals approvals, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<AgentResponseUpdate> responseUpdates = [];
        HashSet<string> approvedCallIds = ConversationSnapshot.GetApprovedCallIds(runMessages);
        bool failedAtStop;
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator =
            InnerAgent.RunStreamingAsync(runMessages, session, runOptions, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            (bool hasNext, ExceptionDispatchInfo? failure) = await TryMoveNextAsync(enumerator, cancellationToken);
            failedAtStop = failure != null && IsStopped(cancellationToken);
            if (failedAtStop)
            {
                break;
            }
            if (failure != null)
            {
                AgentResponseUpdate? snapshotAfterFailure = ConversationSnapshot.CreateUpToLastToolResult(runMessages, responseUpdates);
                if (snapshotAfterFailure != null)
                {
                    yield return snapshotAfterFailure;
                }
                failure.Throw();
            }
            if (!hasNext)
            {
                break;
            }
            AgentResponseUpdate update = enumerator.Current;
            approvals.Register(update);
            responseUpdates.Add(update);
            yield return update;
            AgentResponseUpdate? snapshotAfterApprovedCall = CreateSnapshotAfterApprovedCall(update, approvedCallIds, runMessages, responseUpdates);
            if (snapshotAfterApprovedCall != null)
            {
                yield return snapshotAfterApprovedCall;
            }
        }
        if (EndsByStop(failedAtStop, responseUpdates, cancellationToken))
        {
            runStop.MarkEndedByStop();
            yield return ConversationSnapshot.CreateStopped(runMessages, responseUpdates);
            yield break;
        }
        yield return ConversationSnapshot.Create(runMessages, responseUpdates);
    }

    /// <summary>
    /// Returns the snapshot up to the last tool result if the update holds the result of a tool call the user approved;
    /// null otherwise.
    /// </summary>
    private static AgentResponseUpdate? CreateSnapshotAfterApprovedCall(AgentResponseUpdate update, HashSet<string> approvedCallIds,
        List<ChatMessage> runMessages, List<AgentResponseUpdate> responseUpdates)
    {
        return ConversationSnapshot.HoldsResultOf(update, approvedCallIds)
            ? ConversationSnapshot.CreateUpToLastToolResult(runMessages, responseUpdates)
            : null;
    }

    /// <summary>
    /// Tells whether the run ends as stopped by the user: it failed after the stop, or the user stopped it before the
    /// answer of the model was complete.
    /// </summary>
    private bool EndsByStop(bool failedAtStop, List<AgentResponseUpdate> responseUpdates, CancellationToken cancellationToken)
    {
        return failedAtStop || (IsStopped(cancellationToken) && !EndsWithModelMessage(responseUpdates));
    }

    /// <summary>
    /// Tells whether the response ends with a message of the model: an answer or approval requests, i.e. the model step
    /// was complete. A response the agent loop ended after the tool calls of a stopped run ends with their results.
    /// </summary>
    private static bool EndsWithModelMessage(IEnumerable<AgentResponseUpdate> responseUpdates)
    {
        ChatMessage? lastMessage = responseUpdates.ToAgentResponse().Messages.LastOrDefault();
        return lastMessage?.Role == ChatRole.Assistant;
    }

    /// <summary>
    /// Moves to the next update of a run. A failure that is not a cancellation of the request is returned instead of
    /// thrown, so that the caller can send the snapshot first: an iterator cannot yield inside a catch.
    /// </summary>
    private static async Task<(bool HasNext, ExceptionDispatchInfo? Failure)> TryMoveNextAsync(IAsyncEnumerator<AgentResponseUpdate> enumerator,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await enumerator.MoveNextAsync(), null);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, ExceptionDispatchInfo.Capture(exception));
        }
    }

    /// <summary>
    /// Moves to the next update and logs a failure of the run; a cancellation of the request is not logged, a run of an
    /// AI function that is switched off or not allowed for the user only as warning, as it is a refusal, not an error of
    /// the harness. Whether the request was cancelled is decided by its token, not by the type of the exception: a
    /// timeout towards the AI provider or the MCP server also ends in an <see cref="OperationCanceledException"/> and
    /// is logged as failure.
    /// </summary>
    [SuppressMessage("Major Code Smell", "S2139:Exceptions should be either logged or rethrown but not both",
        Justification = "The AG-UI hosting reports a failed run to the client without logging it, so this is the only log of the failure; "
            + "the exception is rethrown unchanged for the hosting.")]
    private async Task<bool> MoveNextLoggingFailureAsync(IAsyncEnumerator<AgentResponseUpdate> enumerator, CancellationToken cancellationToken)
    {
        try
        {
            return await enumerator.MoveNextAsync();
        }
        catch (Exception exception) when (exception is AgentFeatureDisabledException or AgentFeatureNotPermittedException)
        {
            logger.LogWarning("Refused a run of the FWO agent: {Reason}", exception.Message);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "A run of the FWO agent failed.");
            throw;
        }
    }

    /// <summary>
    /// Returns the arguments of the instructions prompt: the language of the user if the run names one, else none.
    /// </summary>
    internal static Dictionary<string, object?>? GetInstructionsArguments(TurnInput turnInput)
    {
        return turnInput.Language == null ? null : new Dictionary<string, object?> { [kInstructionsLanguageArgument] = turnInput.Language };
    }

    /// <summary>
    /// Returns the text of the messages of the instructions prompt, one message per line; null if it is blank, so
    /// that no empty instructions are sent.
    /// </summary>
    internal static string? JoinInstructions(List<ChatMessage> instructionMessages)
    {
        string instructions = string.Join(Environment.NewLine, instructionMessages.Select(message => message.Text));
        return string.IsNullOrWhiteSpace(instructions) ? null : instructions;
    }

    /// <summary>
    /// Creates the options of a run with the given instructions, offering the given tools if there are any. The
    /// instructions are sent with every request of the run and are not part of the conversation.
    /// </summary>
    private static ChatClientAgentRunOptions CreateRunOptions(List<AITool> tools, string? instructions)
    {
        ChatOptions chatOptions = new() { Instructions = instructions };
        if (tools.Count > 0)
        {
            chatOptions.Tools = tools;
            chatOptions.ToolMode = ChatToolMode.Auto;
        }
        return new ChatClientAgentRunOptions { ChatOptions = chatOptions };
    }
}
