using FWO.Ai.Client;
using FWO.Basics;
using FWO.Data.Ai;
using FWO.Ui.Services;
using Microsoft.Extensions.AI;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests of the texts, styles and availability of the AI chat.
    /// </summary>
    [TestFixture]
    internal class UiAiChatDisplayTest
    {
        private const string kWarningAlert = "alert alert-warning";
        private const string kErrorAlert = "alert alert-danger";

        private static readonly List<TestCaseData> kAvailabilityCases =
        [
            new TestCaseData(true, AiProvider.OpenAi, true),
            new TestCaseData(true, AiProvider.None, false),
            new TestCaseData(false, AiProvider.Anthropic, false),
            new TestCaseData(false, AiProvider.None, false)
        ];

        private static readonly List<string> kAdminAndModellerRoles = [Roles.Admin, Roles.Modeller];

        private static readonly List<TestCaseData> kStateCases =
        [
            new TestCaseData(AiChatAnswerState.Running, null, "", kErrorAlert).SetName("StateMessage_Running"),
            new TestCaseData(AiChatAnswerState.Completed, null, "", kErrorAlert).SetName("StateMessage_Completed"),
            new TestCaseData(AiChatAnswerState.Cancelled, null, AiChatDisplay.kCancelledTextKey, kWarningAlert).SetName("StateMessage_Cancelled"),
            new TestCaseData(AiChatAnswerState.Failed, null, "E9034", kErrorAlert).SetName("StateMessage_FailedRun"),
            new TestCaseData(AiChatAnswerState.Failed, AgentClientFailure.Forbidden, "E9036", kWarningAlert).SetName("StateMessage_Forbidden"),
            new TestCaseData(AiChatAnswerState.Failed, AgentClientFailure.Unavailable, "E9041", kErrorAlert).SetName("StateMessage_Unavailable")
        ];

        [TestCaseSource(nameof(kAvailabilityCases))]
        public void IsAvailable_NeedsTheSwitchAndAProvider(bool chatEnabled, AiProvider provider, bool expected)
        {
            SimulatedUserConfig userConfig = new() { AiChatEnabled = chatEnabled, AiProvider = provider };

            Assert.That(AiChatDisplay.IsAvailable(userConfig), Is.EqualTo(expected));
        }

        /// <summary>
        /// Verifies that a chat limited to roles is offered only to a user holding one of them.
        /// </summary>
        [TestCase(Roles.Admin, true)]
        [TestCase(Roles.Modeller, true)]
        [TestCase(Roles.Reporter, false)]
        public void IsAvailable_NeedsOneOfTheRolesOfTheChat(string userRole, bool expected)
        {
            SimulatedUserConfig userConfig = new()
            {
                AiChatEnabled = true,
                AiProvider = AiProvider.OpenAi,
                AiChatRoles = AiFunctionRoles.Serialize(kAdminAndModellerRoles)
            };
            userConfig.User.Roles = [userRole];

            Assert.That(AiChatDisplay.IsAvailable(userConfig), Is.EqualTo(expected));
        }

        /// <summary>
        /// Verifies that the chat is not offered while its stored roles cannot be read, as the AI harness refuses it then.
        /// </summary>
        [Test]
        public void IsAvailable_WithUnreadableRoles_IsFalse()
        {
            SimulatedUserConfig userConfig = new() { AiChatEnabled = true, AiProvider = AiProvider.OpenAi, AiChatRoles = "admin" };
            userConfig.User.Roles = [Roles.Admin];

            Assert.That(AiChatDisplay.IsAvailable(userConfig), Is.False);
        }

        [TestCaseSource(nameof(kStateCases))]
        public void StateMessageAndAlertClass_DependOnTheStateAndFailure(AiChatAnswerState state, AgentClientFailure? failure,
            string expectedMessage, string expectedAlertClass)
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant)
            {
                State = state,
                ClientFailure = failure == null ? null : new AgentClientException(failure.Value, "failure")
            };

            Assert.Multiple(() =>
            {
                Assert.That(AiChatDisplay.StateMessage(new SimulatedUserConfig(), entry), Is.EqualTo(expectedMessage));
                Assert.That(AiChatDisplay.StateAlertClass(entry), Is.EqualTo(expectedAlertClass));
            });
        }

        /// <summary>
        /// Verifies that a run the harness ended with RUN_ERROR shows the message of its error code if the code is known,
        /// else the general message of a failed run.
        /// </summary>
        [TestCase(AiRunErrorCodes.kProviderAnswerInvalid, "E9045")]
        [TestCase("StreamingError", "E9034")]
        [TestCase(null, "E9034")]
        public void StateMessage_FailedRunWithErrorCode_ShowsTheMessageOfTheCode(string? runErrorCode, string expectedMessage)
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant) { State = AiChatAnswerState.Failed, RunErrorCode = runErrorCode };

            Assert.Multiple(() =>
            {
                Assert.That(AiChatDisplay.StateMessage(new SimulatedUserConfig(), entry), Is.EqualTo(expectedMessage));
                Assert.That(AiChatDisplay.StateAlertClass(entry), Is.EqualTo(kErrorAlert));
            });
        }

        [TestCase(true, AiChatDisplay.kApprovedBadgeClass, AiChatDisplay.kApprovedTextKey)]
        [TestCase(false, AiChatDisplay.kRejectedBadgeClass, AiChatDisplay.kRejectedTextKey)]
        public void ApprovalBadge_ShowsTheAnswer(bool approved, string expectedClass, string expectedTextKey)
        {
            ToolApprovalRequestContent request = (ToolApprovalRequestContent)AiChatTestUpdates.ApprovalRequest("request-1", "store").Contents.Single();
            AiChatApproval approval = new(request) { Approved = approved };

            Assert.Multiple(() =>
            {
                Assert.That(AiChatDisplay.ApprovalBadgeClass(approval), Is.EqualTo(expectedClass));
                Assert.That(AiChatDisplay.ApprovalTextKey(approval), Is.EqualTo(expectedTextKey));
            });
        }

        [Test]
        public void ExternalApproval_ShowsTheEntireArgumentPayload()
        {
            string value = new string('a', AiChatApproval.kMaxArgumentsLength) + "last-argument-data";
            FunctionCallContent call = new("call", "mcp_ext_example", new Dictionary<string, object?> { ["value"] = value });
            AiChatApproval approval = new(new ToolApprovalRequestContent(ExternalMcpServerSettings.kApprovalIdPrefix + "request", call));
            Assert.That(approval.Arguments, Does.Contain(value));
        }
    }
}
