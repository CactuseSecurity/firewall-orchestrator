using Bunit;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowTimeObjectsPage_CreateForSkipCause_CreatesCustomTimeObjectAndRequestsFlowSync()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            apiConnection.SkipCauses =
            [
                new FlowSyncSkipCauseEntry
                {
                    Id = 1,
                    ManagementId = 10,
                    ReasonName = nameof(FlowSyncSkipReason.TimeObjectWithoutTimes),
                    BlockedRuleCount = 4,
                    Management = new Management { Id = 10, Name = "Management" },
                    TimeObject = new TimeObject { Id = 33, Name = "Recurring", Uid = "time-recurring" }
                }
            ];

            IRenderedComponent<SettingsFlowTimeObjects> component = RenderPage<SettingsFlowTimeObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNewButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNewButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("time-recurring")));
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.InsertedTimeObjectNames, Is.EqualTo(new List<string> { "Recurring" }));
                Assert.That(apiConnection.TimeObjectMappingCalls, Is.EqualTo(new List<(long, long, bool)> { (33, 500, true) }));
                Assert.That(apiConnection.FlowSyncRequestMutations, Is.EqualTo(new List<string> { FlowMutations.requestFlowSync }));
            });
        }

        [Test]
        public async Task FlowTimeObjectsPage_RefusesNamesTooLongForCheckPoint()
        {
            const string tooLongName = "ProjektQ1Ende";
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            IRenderedComponent<SettingsFlowTimeObjects> component = RenderPage<SettingsFlowTimeObjects>(context);
            List<string> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((_, _, message, _) => messages.Add(message)));

            SetMember(component.Instance, "EditFlowTimeObject", new FlowTimeObject { Id = 1, Name = tooLongName });
            await InvokePageMethod(component, "SaveTimeObject");
            SetMember(component.Instance, "newCustomObjectName", tooLongName);
            await InvokePageMethod(component, "SaveCustomObject");

            string expected = new SimulatedUserConfig().GetText("E5135");
            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.EqualTo(new List<string> { expected, expected }));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.updateFlowTimeObject));
                Assert.That(apiConnection.InsertedTimeObjectNames, Is.Empty);
            });
        }

        [Test]
        public async Task FlowTimeObjectsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowTimeObjects> component = RenderPage<SettingsFlowTimeObjects>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Time Object")));
        }

        [Test]
        public async Task FlowTimeObjectsPage_ResolveDuplicateMapping_SendsExpectedMutations()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            IRenderedComponent<SettingsFlowTimeObjects> component = RenderPage<SettingsFlowTimeObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowTimeObjectMapping));
                Assert.That(apiConnection.TimeObjectMappingCalls, Is.EqualTo(new List<(long TimeObjectId, long FlowTimeobjId, bool ActiveOnMgm)>
                {
                    (31, 400, false),
                    (32, 400, true)
                }));
            });
        }
    }
}
