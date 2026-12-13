using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using NUnit.Framework;
using System.Linq;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowNetworkGroupsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Network Group")));
        }

        [Test]
        public async Task FlowNetworkGroupsPage_AuditorCanViewButNotChange()
        {
            await using BunitContext context = CreateContext(out _, Roles.Auditor);

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("Flow Network Group"));
                AssertButtonsDisabled(component, kBulkVisibilityButtonKeys);
                Assert.That(component.FindComponent<FlowDuplicateResolver<NetworkObject>>().Instance.CanResolve, Is.False);
            });
        }

        [Test]
        public async Task FlowNetworkGroupsPage_AdminCanChange()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("Flow Network Group"));
                List<IElement> bulkButtons = FindButtons(component, kBulkVisibilityButtonKeys);
                Assert.That(bulkButtons, Has.Count.GreaterThanOrEqualTo(kBulkVisibilityButtonKeys.Count));
                Assert.That(bulkButtons.All(button => !button.HasAttribute("disabled")), Is.True);
                Assert.That(component.FindComponent<FlowDuplicateResolver<NetworkObject>>().Instance.CanResolve, Is.True);
            });
        }

        [Test]
        public async Task FlowNetworkGroupsPage_ShowsMemberDetailsFromFlowMembers()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);

            component.Find("input.form-control").Input("Flow Network Group");
            component.WaitForAssertion(() =>
            {
                var tables = component.FindAll("table");
                var objectsCell = tables[tables.Count - 1]
                    .QuerySelectorAll("tbody tr")[0]
                    .Children[5];

                Assert.That(objectsCell.TextContent.Trim(), Does.Contain("10.0.0.1"));
                Assert.That(objectsCell.TextContent.Trim(), Does.Contain("10.0.0.2"));
            });
        }

        [Test]
        public async Task FlowNetworkGroupsPage_DuplicateResolverShowsMemberDetails()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("10.0.0.1"));
                Assert.That(component.Markup, Does.Contain("10.0.0.2"));
            });
        }

        [Test]
        public async Task FlowNetworkGroupsPage_ResolveDuplicateMapping_SendsExpectedMutations()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowNwGroupMapping));
                Assert.That(apiConnection.NetworkGroupMappingCalls, Is.EqualTo(new List<(long ObjectId, long FlowNwgrpId, bool ActiveOnMgm)>
                {
                    (21, 300, false),
                    (22, 300, true)
                }));
            });
        }

        [Test]
        public async Task FlowNetworkGroupsPage_CatalogMappings_MakeLeadingSendsGroupMapping()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            IRenderedComponent<SettingsFlowNetworkGroups> component = RenderPage<SettingsFlowNetworkGroups>(context);
            OpenCatalogMappings(component, "300");
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.NetworkGroupMappingCalls, Is.EqualTo(new List<(long ObjectId, long FlowNwgrpId, bool ActiveOnMgm)> { (22, 300, true) }));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.setFlowNwGroupLeading));
            });
        }


    }
}
