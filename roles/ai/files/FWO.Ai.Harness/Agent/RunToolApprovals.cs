using FWO.Ai.Harness.Mcp;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FWO.Ai.Harness.Agent;

/// <summary>Verifies approvals against the tools offered in the current turn.</summary>
internal sealed class RunToolApprovals(ToolApprovalScope scope, ExternalMcpRun? externalMcp)
{
    private readonly Dictionary<string, ExternalMcpServer?> confirmationTools = new(StringComparer.Ordinal);

    /// <summary>Records the tools requiring approval, including the configuration revision of external tools.</summary>
    internal void SetTools(IEnumerable<AITool> tools)
    {
        foreach (AIFunction tool in tools.OfType<AIFunction>().Where(ToolApproval.RequiresApproval))
        {
            confirmationTools.Add(tool.Name, tool.GetService<ExternalMcpTool>()?.Server);
        }
    }

    /// <summary>Registers approval requests emitted by the agent before they are sent to the client.</summary>
    internal void Register(AgentResponseUpdate update)
    {
        for (int index = 0; index < update.Contents.Count; index++)
        {
            if (update.Contents[index] is ToolApprovalRequestContent { ToolCall: FunctionCallContent call } request
                && confirmationTools.TryGetValue(call.Name, out ExternalMcpServer? server))
            {
                update.Contents[index] = scope.Store.Issue(scope.Owner, server, request);
            }
        }
    }

    /// <summary>Turns an answer with no matching pending request into a rejection before calling the agent.</summary>
    internal void Verify(IEnumerable<ChatMessage> messages)
    {
        foreach (ChatMessage message in messages)
        {
            for (int index = 0; index < message.Contents.Count; index++)
            {
                if (message.Contents[index] is ToolApprovalResponseContent answer && !TryConsume(answer))
                {
                    message.Contents[index] = new ToolApprovalResponseContent(answer.RequestId, false, answer.ToolCall)
                    {
                        Reason = "The MCP tool approval is no longer valid: it expired, was already used or replaced, or no longer matches an available tool."
                    };
                }
            }
        }
    }

    /// <summary>Checks that the tool is still offered and an external target still has the same active revision.</summary>
    private bool TryConsume(ToolApprovalResponseContent answer) =>
        answer.ToolCall is FunctionCallContent call && confirmationTools.TryGetValue(call.Name, out ExternalMcpServer? server)
        && (server == null || externalMcp?.IsCurrent(server) == true) && scope.Store.TryConsume(scope.Owner, server, answer);
}
