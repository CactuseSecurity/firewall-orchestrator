using AGUI.Abstractions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// The conversation the stateless harness sends at the end of each run, as AG-UI MESSAGES_SNAPSHOT: the messages the
/// run sent to the model (the conversation of the client, with the messages of an MCP prompt and the summary of a
/// compacted history) followed by the response of the run. The client sends it with its next run. Left out are the
/// tool approval requests and answers, as an open request reaches the client as interrupt of the run and an answered
/// one as the tool call and result it caused, and the tool calls the agent loop left unanswered
/// (<see cref="UnansweredToolCallFilter"/>), as the providers reject a history holding them. Right after the result of a
/// tool call the user approved, and when a run fails after it ran a tool, the harness also sends the conversation up to
/// the last tool result (see <see cref="CreateUpToLastToolResult"/>), so that the client keeps the tool calls that were
/// made, also when it drops the connection before the end of the run. A run the user stopped ends with the conversation
/// up to the last finished step and a note for the model (see <see cref="CreateStopped"/>).
/// </summary>
internal static class ConversationSnapshot
{
    /// <summary>
    /// Serializer options of the snapshot: the AG-UI contracts first, then those of Microsoft.Extensions.AI, which also
    /// serialize the tool results of the MCP server.
    /// </summary>
    private static readonly JsonSerializerOptions kJsonOptions = CreateJsonOptions();

    /// <summary>
    /// Note for the model at the end of the conversation of a run the user stopped, so that it answers the next message
    /// instead of finishing the stopped answer. A user message, as it is no part of the answer of the model.
    /// </summary>
    internal const string kStopNote = "The user stopped the previous answer before it was finished. Do not continue it; "
        + "answer the next message of the user.";

    /// <summary>
    /// Creates the update holding the snapshot of the conversation, which the AG-UI hosting sends as it is.
    /// </summary>
    /// <param name="runMessages">Messages the run sent to the model</param>
    /// <param name="responseUpdates">Updates of the response of the run</param>
    internal static AgentResponseUpdate Create(IEnumerable<ChatMessage> runMessages, IEnumerable<AgentResponseUpdate> responseUpdates)
    {
        ArgumentNullException.ThrowIfNull(runMessages);
        ArgumentNullException.ThrowIfNull(responseUpdates);
        IEnumerable<ChatMessage> responseMessages = UnansweredToolCallFilter.Apply(responseUpdates.ToAgentResponse().Messages);
        return CreateUpdate(runMessages.Concat(responseMessages));
    }

    /// <summary>
    /// Creates the update holding the snapshot of a run up to its last tool result: the messages the run sent to the
    /// model followed by its response up to the last tool result. It is sent right after the result of an approved tool
    /// call (see <see cref="HoldsResultOf"/>) and when the run fails after it ran a tool. The tool calls ran, possibly
    /// changing data, so they belong to the conversation, also so that the model does not ask for an approved call
    /// again. Text the model wrote after the last tool result is left out, as its answer is not complete.
    /// </summary>
    /// <param name="runMessages">Messages the run sent to the model</param>
    /// <param name="responseUpdates">Updates of the response received so far</param>
    /// <returns>The update; null if the response holds no tool result, as the client then keeps the conversation it sent.</returns>
    internal static AgentResponseUpdate? CreateUpToLastToolResult(IEnumerable<ChatMessage> runMessages, IEnumerable<AgentResponseUpdate> responseUpdates)
    {
        ArgumentNullException.ThrowIfNull(runMessages);
        ArgumentNullException.ThrowIfNull(responseUpdates);
        List<ChatMessage> finishedMessages = GetMessagesUpToLastToolResult(responseUpdates);
        if (finishedMessages.Count == 0)
        {
            return null;
        }
        return CreateUpdate(runMessages.Concat(finishedMessages));
    }

    /// <summary>
    /// Creates the update holding the snapshot of a run the user stopped (see <see cref="RunStop"/>): the messages the
    /// run sent to the model, i.e. the user's input and a summary of a compaction that finished, followed by its response
    /// up to the last tool result and the <see cref="kStopNote"/>. What the model wrote after the last tool result is
    /// left out, as the step it belongs to did not finish; the tool calls of the run, also those that did not run or were
    /// stopped, keep their results.
    /// </summary>
    /// <param name="runMessages">Messages the run sent to the model, or would have sent if it was stopped before</param>
    /// <param name="responseUpdates">Updates of the response received until the stop</param>
    internal static AgentResponseUpdate CreateStopped(IEnumerable<ChatMessage> runMessages, IEnumerable<AgentResponseUpdate> responseUpdates)
    {
        ArgumentNullException.ThrowIfNull(runMessages);
        ArgumentNullException.ThrowIfNull(responseUpdates);
        IEnumerable<ChatMessage> finishedMessages = GetMessagesUpToLastToolResult(responseUpdates);
        ChatMessage stopNote = new(ChatRole.User, kStopNote);
        return CreateUpdate(runMessages.Concat(finishedMessages).Append(stopNote));
    }

    /// <summary>
    /// Returns the ids of the tool calls the user approved in the messages of a run, i.e. the calls of its answers to tool
    /// approval requests that approve the call. The agent loop runs these calls first.
    /// </summary>
    /// <param name="runMessages">Messages the run sent to the model</param>
    internal static HashSet<string> GetApprovedCallIds(IEnumerable<ChatMessage> runMessages)
    {
        ArgumentNullException.ThrowIfNull(runMessages);
        IEnumerable<ToolApprovalResponseContent> approvals = runMessages
            .SelectMany(message => message.Contents)
            .OfType<ToolApprovalResponseContent>()
            .Where(approval => approval.Approved);
        return approvals.Select(approval => approval.ToolCall.CallId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Tells whether an update of the response holds the result of one of the given tool calls.
    /// </summary>
    /// <param name="update">Update of the response</param>
    /// <param name="callIds">Ids of the tool calls, e.g. those the user approved</param>
    internal static bool HoldsResultOf(AgentResponseUpdate update, IReadOnlySet<string> callIds)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(callIds);
        return update.Contents.OfType<FunctionResultContent>().Any(result => callIds.Contains(result.CallId));
    }

    /// <summary>
    /// Returns the response messages up to the last tool result, without the tool calls left unanswered; none if the
    /// response holds no tool result.
    /// </summary>
    private static List<ChatMessage> GetMessagesUpToLastToolResult(IEnumerable<AgentResponseUpdate> responseUpdates)
    {
        List<ChatMessage> responseMessages = UnansweredToolCallFilter.Apply(responseUpdates.ToAgentResponse().Messages);
        int lastToolResultIndex = responseMessages.FindLastIndex(message => message.Contents.OfType<FunctionResultContent>().Any());
        return responseMessages.Take(lastToolResultIndex + 1).ToList();
    }

    /// <summary>
    /// Creates the update holding the given conversation without tool approval requests and answers.
    /// </summary>
    private static AgentResponseUpdate CreateUpdate(IEnumerable<ChatMessage> messages)
    {
        List<ChatMessage> conversation = WithoutApprovals(messages);
        MessagesSnapshotEvent snapshot = new() { Messages = conversation.AsAGUIMessages(kJsonOptions).ToList() };
        return new AgentResponseUpdate(new ChatResponseUpdate { RawRepresentation = snapshot });
    }

    /// <summary>
    /// Returns the messages without tool approval requests and answers; messages left without contents are dropped.
    /// </summary>
    internal static List<ChatMessage> WithoutApprovals(IEnumerable<ChatMessage> messages)
    {
        List<ChatMessage> keptMessages = [];
        foreach (ChatMessage message in messages)
        {
            List<AIContent> contents = message.Contents
                .Where(content => content is not (ToolApprovalRequestContent or ToolApprovalResponseContent))
                .ToList();
            if (contents.Count == message.Contents.Count)
            {
                keptMessages.Add(message);
            }
            else if (contents.Count > 0)
            {
                ChatMessage keptMessage = message.Clone();
                keptMessage.Contents = contents;
                keptMessages.Add(keptMessage);
            }
        }
        return keptMessages;
    }

    /// <summary>
    /// Creates the serializer options of the snapshot.
    /// </summary>
    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(AIJsonUtilities.DefaultOptions);
        options.TypeInfoResolverChain.Insert(0, AGUIJsonUtilities.DefaultTypeInfoResolver);
        options.MakeReadOnly();
        return options;
    }
}
