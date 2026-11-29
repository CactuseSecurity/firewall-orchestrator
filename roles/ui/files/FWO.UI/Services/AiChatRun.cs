using System.Text;
using FWO.Ai.Client;
using Microsoft.Extensions.AI;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Collects the outcome of a run of the AI chat from the updates of the FWO agent chat client: the answer text, the
    /// tool calls the run asks the user to approve, its error, whether the user stopped it, its thread and the conversation
    /// the harness sent at its end, which the next run of the chat sends again, or the conversation up to the tool calls it
    /// ran if it ends otherwise.
    /// </summary>
    public sealed class AiChatRun
    {
        private readonly AgentAnswerText answerText = new();
        private readonly StringBuilder text = new();

        /// <summary>The answer text received so far.</summary>
        public string Text => text.ToString();

        /// <summary>Tool calls the run asks the user to approve, in the order of the run.</summary>
        public List<ToolApprovalRequestContent> ApprovalRequests { get; } = [];

        /// <summary>The error the harness reported for the run (AG-UI RUN_ERROR), if any.</summary>
        public ErrorContent? Error { get; private set; }

        /// <summary>Thread of the run, if the harness named it.</summary>
        public string? ThreadId { get; private set; }

        /// <summary>
        /// Whether the harness ended the run because the user stopped it (RUN_FINISHED with the outcome cancelled); its
        /// <see cref="Conversation"/> then holds what the run finished, see <see cref="AgentConversation.IsStopped"/>.
        /// </summary>
        public bool Stopped { get; private set; }

        /// <summary>
        /// The last conversation the harness sent in the run (MESSAGES_SNAPSHOT), at its end unless it ended before;
        /// null if it sent none.
        /// </summary>
        public List<ChatMessage>? Conversation { get; private set; }

        /// <summary>
        /// The conversation to keep if the run fails, is cancelled or ends without answer after it ran tools: the last
        /// conversation the harness sent that ends with a tool result, see <see cref="AgentConversation.GetConversationUpToToolResults"/>.
        /// The harness sends one right after the result of an approved tool call and before the error of a run that ran
        /// tools. Null if the run sent none, as it then ran no tool.
        /// </summary>
        public List<ChatMessage>? ConversationUpToToolResults { get; private set; }

        /// <summary>
        /// Applies an update of the run.
        /// </summary>
        /// <param name="update">Update of the run</param>
        /// <returns>Whether the update added answer text</returns>
        public bool Apply(ChatResponseUpdate update)
        {
            ArgumentNullException.ThrowIfNull(update);
            if (AgentConversation.TryGetThreadId(update, out string? threadId))
            {
                ThreadId = threadId;
            }
            if (AgentConversation.TryGetSnapshot(update, out List<ChatMessage>? conversation))
            {
                Conversation = conversation;
                ConversationUpToToolResults = AgentConversation.GetConversationUpToToolResults(conversation) ?? ConversationUpToToolResults;
            }
            Stopped = Stopped || AgentConversation.IsStopped(update);
            ApprovalRequests.AddRange(update.Contents.OfType<ToolApprovalRequestContent>());
            Error ??= update.Contents.OfType<ErrorContent>().FirstOrDefault();
            string textDelta = answerText.GetDelta(update);
            text.Append(textDelta);
            return textDelta.Length > 0;
        }
    }
}
