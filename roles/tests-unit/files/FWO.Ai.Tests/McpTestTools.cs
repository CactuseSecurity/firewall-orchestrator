using FWO.Basics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Collections.Concurrent;
using System.ComponentModel;

namespace FWO.Ai.Tests;

/// <summary>
/// Records the values stored by <see cref="McpTestWriteTools"/>, so that a test can tell whether the tool ran.
/// </summary>
internal sealed class McpTestToolCalls
{
    private readonly ConcurrentQueue<string> storedValues = new();

    /// <summary>
    /// Values stored by the tool, in the order of the calls.
    /// </summary>
    internal List<string> StoredValues => storedValues.ToList();

    /// <summary>
    /// Records a call of the tool.
    /// </summary>
    internal void Record(string value)
    {
        storedValues.Enqueue(value);
    }
}

/// <summary>
/// Test-only MCP tool standing in for a tool that changes data: it is not marked read-only, so the harness must not call
/// it before the user approved the call. Registered by <see cref="Register"/> on a test server only.
/// </summary>
[Authorize]
internal class McpTestWriteTools(McpTestToolCalls toolCalls)
{
    internal const string kStoreValueTool = "store_test_value";
    internal const string kValueArgument = "value";
    internal const string kStoredPrefix = "stored ";

    /// <summary>
    /// Registers the tool on the MCP server of a test server, recording its calls in the given record.
    /// </summary>
    internal static void Register(IMcpServerBuilder mcpServer, McpTestToolCalls toolCalls)
    {
        mcpServer.Services.AddSingleton(toolCalls);
        mcpServer.WithTools<McpTestWriteTools>();
    }

    /// <summary>
    /// Records the value and confirms it.
    /// </summary>
    [McpServerTool(Name = kStoreValueTool)]
    [Description("Stores a test value.")]
    public string StoreTestValue([Description("Value to store")] string value)
    {
        toolCalls.Record(value);
        return kStoredPrefix + value;
    }
}

/// <summary>
/// Test-only MCP tool restricted to admins and auditors, offered by every test server (see <see cref="McpTestServer"/>),
/// so that tests of the role filter do not depend on a production tool.
/// </summary>
[Authorize]
internal class McpTestRoleRestrictedTools
{
    internal const string kRoleRestrictedTool = "get_role_restricted_test_value";
    internal const string kRoleRestrictedValue = "role restricted test value";

    /// <summary>
    /// Returns a fixed value; only offered to callers holding one of the listed roles.
    /// </summary>
    [McpServerTool(Name = kRoleRestrictedTool, ReadOnly = true)]
    [Description("Returns a test value, only for admins and auditors.")]
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
    public static string GetRoleRestrictedTestValue()
    {
        return kRoleRestrictedValue;
    }
}

/// <summary>
/// Test-only MCP prompts the production server does not offer.
/// </summary>
[Authorize]
internal class McpTestPrompts
{
    internal const string kEmptyPrompt = "empty_test_prompt";

    /// <summary>
    /// Returns a prompt without messages.
    /// </summary>
    [McpServerPrompt(Name = kEmptyPrompt)]
    [Description("Prompt without messages.")]
    public static GetPromptResult GetEmptyPrompt()
    {
        return new GetPromptResult { Messages = [] };
    }
}

/// <summary>
/// Gate of the calls of <see cref="McpTestWaitingTools"/>: records the calls that started and were cancelled, and lets a
/// test release them.
/// </summary>
internal sealed class McpTestToolGate
{
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource firstCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim startedCalls = new(0);

    /// <summary>Completes once a call was cancelled.</summary>
    internal Task FirstCancelled => firstCancelled.Task;

    /// <summary>
    /// Waits until the given number of calls started.
    /// </summary>
    /// <param name="calls">Number of calls</param>
    /// <param name="timeout">Longest time to wait for each call</param>
    /// <returns>Whether the calls started in time.</returns>
    internal async Task<bool> WaitForStartedCallsAsync(int calls, TimeSpan timeout)
    {
        for (int call = 0; call < calls; call++)
        {
            if (!await startedCalls.WaitAsync(timeout))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Lets all calls return.
    /// </summary>
    internal void Release()
    {
        released.TrySetResult();
    }

    /// <summary>
    /// Waits for the release or the cancellation of a call.
    /// </summary>
    internal async Task<string> WaitAsync(CancellationToken cancellationToken)
    {
        startedCalls.Release();
        try
        {
            await released.Task.WaitAsync(cancellationToken);
            return McpTestWaitingTools.kReleasedResult;
        }
        catch (OperationCanceledException)
        {
            firstCancelled.TrySetResult();
            throw;
        }
    }
}

/// <summary>
/// Test-only read-only MCP tool standing in for a slow tool: it waits until the test releases it, or until its call is
/// cancelled (MCP notifications/cancelled). Registered by <see cref="Register"/> on a test server only.
/// </summary>
[Authorize]
internal class McpTestWaitingTools(McpTestToolGate gate)
{
    internal const string kWaitTool = "wait_for_test_release";
    internal const string kReleasedResult = "released";

    /// <summary>
    /// Registers the tool on the MCP server of a test server, with the given gate.
    /// </summary>
    internal static void Register(IMcpServerBuilder mcpServer, McpTestToolGate gate)
    {
        mcpServer.Services.AddSingleton(gate);
        mcpServer.WithTools<McpTestWaitingTools>();
    }

    /// <summary>
    /// Waits until the test releases the call or the call is cancelled.
    /// </summary>
    [McpServerTool(Name = kWaitTool, ReadOnly = true)]
    [Description("Waits until the test releases it.")]
    public Task<string> WaitForTestRelease(CancellationToken cancellationToken)
    {
        return gate.WaitAsync(cancellationToken);
    }
}
