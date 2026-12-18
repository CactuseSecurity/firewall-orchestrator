using FWO.Ai.Harness.Mcp;
using FWO.Ai.Harness.Providers;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// Creates the agents of the FWO users on Microsoft Agent Framework. All users share the chat client of the AI provider
/// and the history compaction. For each request the harness creates an <see cref="FwoUserAgent"/> on a
/// <see cref="ChatClientAgent"/> of its own, which runs the agent loop of that run, keeps no history (the harness is
/// stateless), offers no tools itself and can be stopped by the user (see <see cref="RunStop"/>). The user agent calls
/// the tools of the FWO MCP server with the JWT of the calling user. One factory serves all users of the harness server
/// and is thread-safe.
/// </summary>
public sealed class FwoAgentFactory : IDisposable
{
    /// <summary>
    /// Name of the agent of every run and of every user agent.
    /// </summary>
    public const string kAgentName = "fwo-agent";

    private const int kMinIterationsPerRequest = 1;

    private readonly IChatClient providerClient;
    private readonly IChatReducer historyReducer;
    private readonly AgentSettings agentSettings;
    private readonly ILoggerFactory? loggerFactory;
    private readonly Func<HttpMessageHandler>? mcpHandlerFactory;
    private readonly ToolApprovalStore localApprovals = new();
    private bool disposed;

    /// <summary>
    /// Creates the factory with the chat client of the configured AI provider.
    /// </summary>
    /// <param name="providerSettings">AI provider, model, credentials and context window</param>
    /// <param name="agentSettings">Agent loop and compaction; copied, later changes do not apply</param>
    /// <param name="loggerFactory">Logger factory of the agents, the agent loop, the MCP clients and the error answers of the
    /// AI provider</param>
    /// <exception cref="ArgumentException">Settings are incomplete or invalid.</exception>
    public FwoAgentFactory(AiProviderSettings providerSettings, AgentSettings agentSettings, ILoggerFactory? loggerFactory = null)
        : this(CreateProviderClient(providerSettings, agentSettings, loggerFactory), providerSettings.ContextWindowTokens, agentSettings, loggerFactory)
    {
    }

    /// <summary>
    /// Creates the factory with the given chat client, e.g. a scripted client of a test. The factory takes ownership
    /// of the client: it is disposed with the factory, or right away if creating the factory fails.
    /// </summary>
    /// <param name="providerClient">Chat client of the AI provider, without function invocation</param>
    /// <param name="contextWindowTokens">Context window of the model in tokens</param>
    /// <param name="agentSettings">Agent loop and compaction; copied, later changes do not apply</param>
    /// <param name="loggerFactory">Logger factory of the agents, the agent loop and the MCP clients</param>
    /// <param name="mcpHandlerFactory">Creates the handler sending the MCP requests of a run, e.g. of a test server;
    /// a new <see cref="SocketsHttpHandler"/> per run if null</param>
    /// <exception cref="ArgumentException">Settings are incomplete or invalid.</exception>
    public FwoAgentFactory(IChatClient providerClient, int contextWindowTokens, AgentSettings agentSettings, ILoggerFactory? loggerFactory = null,
        Func<HttpMessageHandler>? mcpHandlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(providerClient);
        try
        {
            int reserveTokens = ValidateAgentSettings(agentSettings, contextWindowTokens);
            AgentSettings settings = agentSettings.CreateSnapshot();
            this.agentSettings = settings;
            this.loggerFactory = loggerFactory;
            this.mcpHandlerFactory = mcpHandlerFactory;
            this.providerClient = providerClient;
            historyReducer = HistoryCompaction.CreateReducer(providerClient, contextWindowTokens, reserveTokens);
        }
        catch
        {
            providerClient.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates the agent running the turn of a user's request with the user's JWT. It connects to the MCP server only
    /// when the turn runs, so creating it per request is cheap. It refuses the turns of AI functions that are switched off
    /// in the agent settings of the factory or not allowed there for the roles of the user, see <see cref="AgentFeatureGate"/>.
    /// </summary>
    /// <param name="userConnection">MCP endpoint, the provider of the user's JWT and the number of tool calls at a time</param>
    /// <param name="userRoles">Roles of the user, read from the validated JWT of the request</param>
    /// <param name="runStop">Stop of the run, requested by the user; the run cannot be stopped if null</param>
    /// <exception cref="ArgumentOutOfRangeException">The number of tool calls at a time is not positive.</exception>
    /// <exception cref="ObjectDisposedException">The factory has been disposed.</exception>
    public FwoUserAgent CreateUserAgent(McpConnectionSettings userConnection, IReadOnlyCollection<string> userRoles, RunStop? runStop = null)
    {
        return CreateUserAgent(userConnection, userRoles, runStop, null, null);
    }

    /// <summary>Creates a user agent with the approval scope of its chat and the optional external MCP connections.</summary>
    internal FwoUserAgent CreateUserAgent(McpConnectionSettings userConnection, IReadOnlyCollection<string> userRoles, RunStop? runStop,
        ToolApprovalScope? approvalScope, ExternalMcpRun? externalMcp)
    {
        ArgumentNullException.ThrowIfNull(userConnection);
        ArgumentNullException.ThrowIfNull(userRoles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userConnection.MaxConcurrentToolCalls);
        ObjectDisposedException.ThrowIf(disposed, this);
        RunStop stop = runStop ?? new RunStop(TimeSpan.Zero);
        IChatClient agentLoopClient = CreateAgentLoopClient(new StoppableModelClient(providerClient, stop), agentSettings, loggerFactory);
        ChatClientAgent runAgent = new(agentLoopClient, CreateAgentOptions(), loggerFactory);
        ToolApprovalScope scope = approvalScope ?? new(localApprovals, new ToolApprovalOwner(Guid.NewGuid().ToString("N"), ""));
        UserRunContext userRun = new([.. userRoles], userConnection, stop, scope, externalMcp);
        return new FwoUserAgent(runAgent, historyReducer, agentSettings, userRun, mcpHandlerFactory, loggerFactory);
    }

    /// <summary>
    /// Disposes the provider client shared by the agents.
    /// </summary>
    public void Dispose()
    {
        bool alreadyDisposed = Interlocked.Exchange(ref disposed, true);
        if (alreadyDisposed)
        {
            return;
        }
        providerClient.Dispose();
    }

    /// <summary>
    /// Checks the settings and creates the provider client, which logs the error answers of the provider. Checks what the
    /// client needs before creating it: the agent settings, and that the compaction reserve leaves room for a full answer.
    /// </summary>
    /// <exception cref="ArgumentException">Settings are incomplete or invalid.</exception>
    private static IChatClient CreateProviderClient(AiProviderSettings providerSettings, AgentSettings agentSettings, ILoggerFactory? loggerFactory)
    {
        ChatClientFactory.Validate(providerSettings);
        int reserveTokens = ValidateAgentSettings(agentSettings, providerSettings.ContextWindowTokens);
        if (providerSettings.MaxOutputTokens is int maxOutputTokens && reserveTokens <= maxOutputTokens)
        {
            throw new ArgumentOutOfRangeException(nameof(agentSettings), "The compaction reserve must be larger than the maximum number of output tokens.");
        }
        return ChatClientFactory.Create(providerSettings, loggerFactory);
    }

    /// <summary>
    /// Checks the agent settings and returns the compaction reserve.
    /// </summary>
    /// <exception cref="ArgumentException">A setting is missing or out of range.</exception>
    private static int ValidateAgentSettings(AgentSettings agentSettings, int contextWindowTokens)
    {
        ArgumentNullException.ThrowIfNull(agentSettings);
        ArgumentOutOfRangeException.ThrowIfLessThan(agentSettings.MaxIterationsPerRequest, kMinIterationsPerRequest);
        ArgumentOutOfRangeException.ThrowIfNegative(agentSettings.MaxConsecutiveErrorsPerRequest);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextWindowTokens);
        int reserveTokens = agentSettings.GetCompactionReserveTokens(contextWindowTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reserveTokens);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(reserveTokens, contextWindowTokens);
        return reserveTokens;
    }

    /// <summary>
    /// Creates the agent loop of a run: the model is called again with the tool results until it answers without tool
    /// calls, bounded by the maximum number of iterations. The tool calls the model asks for in one step run at the same
    /// time, as many at a time as the MCP connection allows (see <see cref="StoppableTool"/>). Exception details of failed
    /// tools are not passed to the model. The agent detects this function invocation and uses it instead of adding its own.
    /// </summary>
    /// <param name="modelClient">Chat client of the AI provider for this run, see <see cref="StoppableModelClient"/></param>
    /// <param name="agentSettings">Limits of the agent loop</param>
    /// <param name="loggerFactory">Logger factory of the function invocation</param>
    private static IChatClient CreateAgentLoopClient(IChatClient modelClient, AgentSettings agentSettings, ILoggerFactory? loggerFactory)
    {
        return modelClient.AsBuilder()
            .UseFunctionInvocation(loggerFactory, functionInvocation =>
            {
                functionInvocation.MaximumIterationsPerRequest = agentSettings.MaxIterationsPerRequest;
                functionInvocation.MaximumConsecutiveErrorsPerRequest = agentSettings.MaxConsecutiveErrorsPerRequest;
                functionInvocation.IncludeDetailedErrors = false;
                functionInvocation.AllowConcurrentInvocation = true;
            })
            .Build();
    }

    /// <summary>
    /// Creates the history of the agent of a run, which stores nothing: the harness is stateless and every run sends the
    /// whole conversation, so a session used for more than one run must not add its history to the next run.
    /// </summary>
    private static InMemoryChatHistoryProvider CreateStatelessHistoryProvider()
    {
        InMemoryChatHistoryProviderOptions historyOptions = new()
        {
            StorageInputRequestMessageFilter = _ => Enumerable.Empty<ChatMessage>(),
            StorageInputResponseMessageFilter = _ => Enumerable.Empty<ChatMessage>()
        };
        return new InMemoryChatHistoryProvider(historyOptions);
    }

    /// <summary>
    /// Creates the options of the agent of a run: its name and a history that stores nothing. The instructions and the
    /// tools are set per run, see <see cref="FwoUserAgent"/>.
    /// </summary>
    /// <remarks>
    /// The framework's session-based binding is disabled because the harness creates a new agent session for each turn.
    /// <see cref="RunToolApprovals"/> checks client answers against the harness's short-lived approval store before
    /// passing them to the agent. The bypass of
    /// read-only tools stays: in a response that also calls a tool requiring approval, only that tool is asked for,
    /// and the read-only calls of that response are dropped, as their stored approval does not outlive the run; the
    /// model may call them again.
    /// </remarks>
    internal static ChatClientAgentOptions CreateAgentOptions()
    {
        return new ChatClientAgentOptions
        {
            Name = kAgentName,
            ChatHistoryProvider = CreateStatelessHistoryProvider(),
            DisableApprovalResponseBinding = true
        };
    }
}
