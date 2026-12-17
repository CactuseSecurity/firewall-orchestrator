using FWO.Ai.Harness.Mcp;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// The user an <see cref="FwoUserAgent"/> runs for and the run of its request, see <see cref="FwoAgentFactory.CreateUserAgent"/>.
/// </summary>
/// <param name="UserRoles">Roles of the user, from the JWT, deciding whether the user may run an AI function</param>
/// <param name="UserConnection">MCP endpoint, the provider of the user's JWT and the number of tool calls at a time</param>
/// <param name="RunStop">Stop of the run, which the agent of the run also observes</param>
/// <param name="ApprovalScope">Server-side approval store and the identity of this chat</param>
/// <param name="ExternalMcp">External MCP connections scoped to this request, when enabled</param>
internal sealed record UserRunContext(IReadOnlyCollection<string> UserRoles, McpConnectionSettings UserConnection, RunStop RunStop,
    ToolApprovalScope ApprovalScope, ExternalMcpRun? ExternalMcp);
