using AGUI.Abstractions;
using Microsoft.Extensions.AI;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Ai.Client;

/// <summary>
/// Reads the conversation state from the updates of a run. The harness is stateless: a caller sends the whole
/// conversation with every run. At the end of each run the harness sends the conversation as it used it (an AG-UI
/// MESSAGES_SNAPSHOT): the messages sent, with the messages of an MCP prompt and the summary of a compacted history,
/// followed by the answer and the tool calls and results of the run. The caller sends that conversation with its next
/// run, followed by the new user message or the answers to the tool approval requests of the run.
/// </summary>
/// <remarks>
/// A tool that is not read-only runs only after the user approved it: the run then ends with a
/// <see cref="ToolApprovalRequestContent"/> per tool call, which is not part of the snapshot. The next run sends the
/// snapshot followed by one user message with the answers (<see cref="ToolApprovalRequestContent.CreateResponse"/>).
/// A run that fails, is cancelled or ends without answer text after it ran tools keeps them in the conversation, see
/// <see cref="GetConversationUpToToolResults"/>. A run the user stopped (see <see cref="IFwoAgentChatClientFactory.StopRunAsync"/>)
/// ends with a snapshot as well (see <see cref="IsStopped"/>).
/// </remarks>
public static class AgentConversation
{
    private const string kRunIdPrefix = "run_";
    private const string kRunIdFormat = "N";

    /// <summary>
    /// Creates a new run id, to name a run so that it can be stopped (see <see cref="CreateRunOptions"/>).
    /// </summary>
    public static string CreateRunId()
    {
        return kRunIdPrefix + Guid.NewGuid().ToString(kRunIdFormat);
    }

    /// <summary>
    /// Returns the chat options of one run on the given thread with the given run id (AG-UI runId), which
    /// <see cref="IFwoAgentChatClientFactory.StopRunAsync"/> names to stop the run, the page of the FWO UI the user
    /// is on (see <see cref="AgentUiPage"/>), which the harness appends as a note to the new user message of the run,
    /// and the language the user has chosen in the UI (see <see cref="AgentUiLanguage"/>), which the instructions of
    /// the agent name. The options are for this run only.
    /// </summary>
    /// <param name="threadId">Thread (AG-UI threadId) of the conversation; a new thread if null or blank</param>
    /// <param name="runId">Run id of the run, e.g. of <see cref="CreateRunId"/>; unique among the runs of the user</param>
    /// <param name="uiPage">Path of the page of the FWO UI the user is on, see <see cref="AgentUiPage.IsValid"/>; no
    /// page is sent if null</param>
    /// <param name="uiLanguage">Language the user has chosen in the UI, see <see cref="AgentUiLanguage.IsValid"/>; no
    /// language is sent if null</param>
    /// <exception cref="ArgumentException">The run id is blank, or the page path or the language is not valid.</exception>
    public static ChatOptions CreateRunOptions(string? threadId, string runId, string? uiPage = null, string? uiLanguage = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        JsonElement? forwardedProperties = CreateForwardedProperties(uiPage, uiLanguage);
        return new ChatOptions
        {
            ConversationId = string.IsNullOrWhiteSpace(threadId) ? null : threadId,
            // the AG-UI chat client takes over the run id and the forwarded properties of the input this factory returns
            RawRepresentationFactory = _ => new RunAgentInput { RunId = runId, ForwardedProperties = forwardedProperties }
        };
    }

    /// <summary>
    /// Returns the forwarded properties naming the page and the language: <c>{ "page": ..., "language": ... }</c>, each
    /// only if it is given; null if neither is given.
    /// </summary>
    /// <exception cref="ArgumentException">The page path or the language is not valid.</exception>
    internal static JsonElement? CreateForwardedProperties(string? uiPage, string? uiLanguage)
    {
        if (uiPage == null && uiLanguage == null)
        {
            return null;
        }
        JsonObject forwardedProperties = [];
        if (uiPage != null)
        {
            if (!AgentUiPage.IsValid(uiPage))
            {
                throw new ArgumentException($"The page must be a path of at most {AgentUiPage.kMaxPageLength} characters of letters, digits, \"/\", \"-\", \"_\" and \".\".",
                    nameof(uiPage));
            }
            forwardedProperties[AgentUiPage.kPageProperty] = uiPage;
        }
        if (uiLanguage != null)
        {
            if (!AgentUiLanguage.IsValid(uiLanguage))
            {
                throw new ArgumentException($"The language must be a language name of letters, spaces and hyphens of at most {AgentUiLanguage.kMaxLanguageLength} characters, e.g. English.",
                    nameof(uiLanguage));
            }
            forwardedProperties[AgentUiLanguage.kLanguageProperty] = uiLanguage;
        }
        return JsonSerializer.SerializeToElement(forwardedProperties, AGUIJsonSerializerContext.Default.JsonObject);
    }

    /// <summary>
    /// Tells whether an update ends a run the user stopped: RUN_FINISHED with the outcome cancelled. The run's last
    /// snapshot (see <see cref="TryGetSnapshot(ChatResponseUpdate, out List{ChatMessage}?)"/>) is then the conversation to
    /// send with the next run: the user's input, the tool calls the run finished, and a note for the model that the user
    /// stopped the answer. A model answer that had not finished is not part of it.
    /// </summary>
    /// <param name="update">Update of a run</param>
    public static bool IsStopped(ChatResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update.RawRepresentation is RunFinishedEvent { Outcome: RunFinishedCancelledOutcome };
    }

    /// <summary>
    /// Returns the conversation of a MESSAGES_SNAPSHOT update.
    /// </summary>
    /// <param name="update">Update of a run</param>
    /// <param name="messages">The conversation to send with the next run, if the update is a snapshot</param>
    /// <returns>Whether the update is a snapshot of the conversation</returns>
    public static bool TryGetSnapshot(ChatResponseUpdate update, [NotNullWhen(true)] out List<ChatMessage>? messages)
    {
        ArgumentNullException.ThrowIfNull(update);
        return TryReadSnapshot(update.RawRepresentation, out messages);
    }

    /// <summary>
    /// Returns the conversation the harness sent at the end of a run read with
    /// <see cref="IChatClient.GetResponseAsync"/> of an FWO agent chat client.
    /// </summary>
    /// <param name="response">Response of a run</param>
    /// <param name="messages">The conversation to send with the next run, if the harness sent one</param>
    /// <returns>Whether the harness sent the conversation</returns>
    public static bool TryGetSnapshot(ChatResponse response, [NotNullWhen(true)] out List<ChatMessage>? messages)
    {
        ArgumentNullException.ThrowIfNull(response);
        return TryReadSnapshot(response.RawRepresentation, out messages);
    }

    /// <summary>
    /// Returns the thread of the run named by its RUN_STARTED update, to send the next run of the conversation on
    /// (<see cref="ChatOptions.ConversationId"/>).
    /// </summary>
    /// <param name="update">Update of a run</param>
    /// <param name="threadId">Thread of the run, if the update starts it</param>
    /// <returns>Whether the update names the thread of the run</returns>
    public static bool TryGetThreadId(ChatResponseUpdate update, [NotNullWhen(true)] out string? threadId)
    {
        ArgumentNullException.ThrowIfNull(update);
        threadId = (update.RawRepresentation as RunStartedEvent)?.ThreadId;
        return !string.IsNullOrEmpty(threadId);
    }

    /// <summary>
    /// Returns the conversation to keep after a run that failed, was cancelled or ended without answer text, if the run
    /// ran tools: the conversation the harness sent, up to its last tool result. The harness sends the conversation up
    /// to the last tool result right after the result of an approved tool call, which a caller keeps if it cancels the
    /// run later, and before the error of a run that fails after it ran a tool; a run without answer sends its whole
    /// conversation, whose trailing model messages without text are left out. The tool calls ran, possibly changing
    /// data, so they belong to the conversation, also so that the model does not ask for an approved call again.
    /// </summary>
    /// <param name="snapshot">A conversation the harness sent in the run; null if it sent none</param>
    /// <returns>The conversation ending with a tool result; null if the snapshot does not end with one, as the run then
    /// ran no tool and the caller keeps the conversation it sent.</returns>
    public static List<ChatMessage>? GetConversationUpToToolResults(List<ChatMessage>? snapshot)
    {
        if (snapshot == null)
        {
            return null;
        }
        int lastIndex = snapshot.Count - 1;
        while (lastIndex >= 0 && IsModelMessageWithoutContent(snapshot[lastIndex]))
        {
            lastIndex--;
        }
        if (lastIndex < 0 || !snapshot[lastIndex].Contents.OfType<FunctionResultContent>().Any())
        {
            return null;
        }
        return snapshot.Take(lastIndex + 1).ToList();
    }

    /// <summary>
    /// Tells whether a message is a message of the model without text and without tool calls or results.
    /// </summary>
    private static bool IsModelMessageWithoutContent(ChatMessage message)
    {
        bool hasToolContent = message.Contents.Any(content => content is FunctionCallContent or FunctionResultContent);
        return message.Role == ChatRole.Assistant && string.IsNullOrWhiteSpace(message.Text) && !hasToolContent;
    }

    /// <summary>
    /// Returns the messages of a snapshot event.
    /// </summary>
    private static bool TryReadSnapshot(object? rawRepresentation, [NotNullWhen(true)] out List<ChatMessage>? messages)
    {
        if (rawRepresentation is not MessagesSnapshotEvent snapshot)
        {
            messages = null;
            return false;
        }
        IEnumerable<AGUIMessage> snapshotMessages = snapshot.Messages ?? [];
        messages = snapshotMessages.AsChatMessages().ToList();
        return true;
    }
}
