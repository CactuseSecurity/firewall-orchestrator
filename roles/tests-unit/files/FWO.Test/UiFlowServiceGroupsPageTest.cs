using Bunit;
using FWO.Api.Client.Queries;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowServiceGroupsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowServiceGroups> component = RenderPage<SettingsFlowServiceGroups>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Service Group")));
        }

        [Test]
        public async Task FlowServiceGroupsPage_DuplicateResolverShowsMemberDetails()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowServiceGroups> component = RenderPage<SettingsFlowServiceGroups>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("80/TCP"));
            });
        }

        [Test]
        public async Task FlowServiceGroupsPage_ResolveDuplicateMapping_SendsExpectedMutations()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceGroups> component = RenderPage<SettingsFlowServiceGroups>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowSvcGroupMapping));
                Assert.That(apiConnection.ServiceGroupMappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcgrpId, bool ActiveOnMgm)>
                {
                    (11, 200, false),
                    (12, 200, true)
                }));
            });
        }

        [Test]
        public async Task FlowServiceGroupsPage_CatalogMappings_MakeLeadingSendsGroupMapping()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<SettingsFlowServiceGroups> component = RenderPage<SettingsFlowServiceGroups>(context);
            OpenCatalogMappings(component, "200");

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain(userConfig.GetText("U5036")));
                Assert.That(FindButtons(component, kRemoveButtonKeys), Is.Empty);
            });
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.ServiceGroupMappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcgrpId, bool ActiveOnMgm)> { (12, 200, true) }));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.setFlowSvcGroupLeading));
            });
        }


    }
}
