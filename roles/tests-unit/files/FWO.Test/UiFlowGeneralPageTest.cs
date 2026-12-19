using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Ui.Pages.Settings;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowGeneralPage_BackfillAndRecalculateNames_UpdateEveryCatalog()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);

            List<FlowNwObject> networkObjects = [new() { Id = 501, Name = "", IpStart = "192.0.2.1", IpEnd = "192.0.2.2" }];
            List<FlowNwGroup> networkGroups = [new() { Id = 502, Name = "" }];
            List<FlowSvcObject> serviceObjects = [new() { Id = 503, Name = "", ProtoId = 6, PortStart = 80, PortEnd = 80 }];
            List<FlowSvcGroup> serviceGroups = [new() { Id = 504, Name = "" }];
            List<FlowTimeObject> timeObjects = [new() { Id = 505, Name = "" }];
            Management management = new()
            {
                Id = 10,
                Name = "Ranking source",
                Objects =
                [
                    new NetworkObject { Id = 1, Name = "Network name", FlowNetworkObjectId = 501 },
                    new NetworkObject { Id = 2, Name = "Network group name", FlowNetworkGroupId = 502 }
                ],
                Services =
                [
                    new NetworkService { Id = 3, Name = "Service name", FlowServiceObjectId = 503 },
                    new NetworkService { Id = 4, Name = "Service group name", FlowServiceGroupId = 504 }
                ],
                TimeObjects = [new TimeObject { Id = 5, Name = "Time name", FlowTimeObjectId = 505 }]
            };

            SetMember(component.Instance, "flowNwObjects", networkObjects);
            SetMember(component.Instance, "flowNwGroups", networkGroups);
            SetMember(component.Instance, "flowSvcObjects", serviceObjects);
            SetMember(component.Instance, "flowSvcGroups", serviceGroups);
            SetMember(component.Instance, "flowTimeObjects", timeObjects);
            SetMember(component.Instance, "namingNetworkObjectManagements", new List<Management> { management });
            SetMember(component.Instance, "namingNetworkGroupManagements", new List<Management> { management });
            SetMember(component.Instance, "namingServiceManagements", new List<Management> { management });
            SetMember(component.Instance, "namingTimeManagements", new List<Management> { management });

            List<int> ranking = [10];
            await InvokePageMethod(component, "BackfillMissingNamesAsync", ranking);
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwObjects));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwGroups));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcObjects));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcGroups));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowTimeObjects));
            Assert.That(apiConnection.UpdatedFlowObjectNames, Is.EquivalentTo(kExpectedFlowObjectNames));

            management.Objects[0].Name = "Renamed network";
            management.Objects[1].Name = "Renamed network group";
            management.Services[0].Name = "Renamed service";
            management.Services[1].Name = "Renamed service group";
            management.TimeObjects[0].Name = "Renamed time";
            await InvokePageMethod(component, "RecalculateNamesAsync", ranking);
            Assert.That(apiConnection.UpdatedFlowObjectNames, Does.Contain("Renamed time"));
            Assert.That(((List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!)[0].Name, Is.EqualTo("Renamed network"));
            Assert.That(((List<FlowSvcGroup>)GetMember(component.Instance, "flowSvcGroups")!)[0].Name, Is.EqualTo("Renamed service group"));

            int previousUpdates = apiConnection.UpdatedFlowObjectNames.Count;
            await InvokePageMethod(component, "BackfillMissingNamesAsync", ranking);
            await InvokePageMethod(component, "RecalculateNamesAsync", ranking);
            Assert.That(apiConnection.UpdatedFlowObjectNames, Has.Count.EqualTo(previousUpdates));

            networkObjects = (List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!;
            networkObjects[0].Name = "";
            apiConnection.BatchAffectedRowsOverride = 0;
            Assert.ThrowsAsync<InvalidOperationException>(async () => await InvokePageMethod(component, "BackfillMissingNamesAsync", ranking));
        }

        [Test]
        public async Task FlowGeneralPage_RankingAndConfirmationActions_UpdateConfiguration()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            List<Management> ranking = (List<Management>)GetMember(component.Instance, "namingManagementRanking")!;
            Assert.That(ranking, Has.Count.EqualTo(2));

            RowDragSimulation.DragRow(() => FindNamingOrderRows(component), 1, 0);
            Assert.That(ranking[0].Id, Is.EqualTo(20));
            RowDragSimulation.DragRow(() => FindNamingOrderRows(component), 0, 0);
            Assert.That(ranking[0].Id, Is.EqualTo(20));

            await InvokePageMethod(component, "OpenRecalculateConfirm");
            component.Render();
            Assert.That(GetMember(component.Instance, "RecalculateConfirmMode"), Is.True);
            await InvokePageMethod(component, "RecalculateFlowNames");
            Assert.That(GetMember(component.Instance, "RecalculateConfirmMode"), Is.False);
            Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.upsertConfigItems));

            await InvokePageMethod(component, "OpenResetFlowDbConfirm");
            component.Render();
            Assert.That(GetMember(component.Instance, "ResetFlowDbConfirmMode"), Is.True);
            await InvokePageMethod(component, "ResetFlowDb");
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.resetFlowDB));
            Assert.That(GetMember(component.Instance, "ResetFlowDbConfirmMode"), Is.False);
        }

        [Test]
        public async Task FlowGeneralPage_FailedConfigurationActions_ReportErrorsAndClearBusyState()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            ConfigData config = (ConfigData)GetMember(component.Instance, "configData")!;

            SetMember(component.Instance, "configData", null);
            await InvokePageMethod(component, "SaveNamingSource");
            await InvokePageMethod(component, "RecalculateFlowNames");
            await InvokePageMethod(component, "SaveZoneGroupPatterns");
            SetMember(component.Instance, "configData", config);

            SetMember(component.Instance, "flowNwObjects", new List<FlowNwObject> { new() { Id = 100, Name = "" } });
            SetMember(component.Instance, "namingNetworkObjectManagements", new List<Management>
            {
                new() { Id = 10, Objects = [new NetworkObject { Id = 1, Name = "Candidate", FlowNetworkObjectId = 100 }] }
            });
            apiConnection.FailingQuery = FlowMutations.updateFlowNwObjects;
            await InvokePageMethod(component, "SaveNamingSource");
            Assert.That(apiConnection.FailedQueries, Does.Contain(FlowMutations.updateFlowNwObjects));
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);

            List<FlowZoneGroupPattern> patterns = GetZoneGroupPatterns(component.Instance);
            patterns.Add(new FlowZoneGroupPattern { Value = "_test", MatchType = FlowZoneNameMatchType.Suffix });
            apiConnection.FailingQuery = ConfigQueries.upsertConfigItems;
            await InvokePageMethod(component, "SaveZoneGroupPatterns");
            Assert.That(apiConnection.FailedQueries, Does.Contain(ConfigQueries.upsertConfigItems));
            apiConnection.FailingQuery = FlowMutations.resetFlowDB;
            await InvokePageMethod(component, "ResetFlowDb");
            Assert.That(apiConnection.FailedQueries, Does.Contain(FlowMutations.resetFlowDB));

            apiConnection.FailingQuery = FlowQueries.getFlowSelectableManagements;
            await InvokePageMethod(component, "Refresh");
            Assert.That(apiConnection.FailedQueries, Does.Contain(FlowQueries.getFlowSelectableManagements));
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }

        [Test]
        public async Task FlowGeneralPage_WithoutSettingsRole_DoesNotLoadCatalogs()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection, Roles.Modeller);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);

            Assert.That(apiConnection.Queries, Is.Empty);
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }

        [Test]
        public async Task FlowGeneralPage_NullConfigAndManagements_SkipPersistenceAndCandidateLoads()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            SetMember(component.Instance, "namingServiceManagements", new List<Management> { new() { Id = 10 } });
            SetMember(component.Instance, "namingTimeManagements", new List<Management> { new() { Id = 10 } });
            int previousQueries = apiConnection.Queries.Count;

            await InvokePageMethod(component, "LoadNamingCandidateManagements", false);
            Assert.That(apiConnection.Queries, Has.Count.EqualTo(previousQueries));

            SetMember(component.Instance, "configData", null);
            await InvokePageMethod(component, "SaveNamingManagementRankingAsync");
            await InvokePageMethod(component, "InitializeNamingManagementRanking");
            Assert.That(((List<Management>)GetMember(component.Instance, "namingManagementRanking")!), Has.Count.EqualTo(2));
            Assert.That(apiConnection.Queries, Has.Count.EqualTo(previousQueries));

            SetMember(component.Instance, "selectableManagements", new List<Management>());
            await InvokePageMethod(component, "LoadNamingCandidateManagements", true);
            Assert.That(GetMember(component.Instance, "namingNetworkObjectManagements"), Is.Empty);
            Assert.That(GetMember(component.Instance, "namingNetworkGroupManagements"), Is.Empty);
            Assert.That(GetMember(component.Instance, "namingServiceManagements"), Is.Empty);
            Assert.That(GetMember(component.Instance, "namingTimeManagements"), Is.Empty);
        }

        [Test]
        public async Task FlowGeneralPage_FailedRecalculationAndValidMatchType_AreHandled()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            SetMember(component.Instance, "flowNwObjects", new List<FlowNwObject> { new() { Id = 100, Name = "" } });
            SetMember(component.Instance, "namingNetworkObjectManagements", new List<Management>
            {
                new() { Id = 10, Objects = [new NetworkObject { Id = 1, Name = "Candidate", FlowNetworkObjectId = 100 }] }
            });
            apiConnection.FailingQuery = FlowMutations.updateFlowNwObjects;

            await InvokePageMethod(component, "RecalculateFlowNames");
            Assert.That(apiConnection.FailedQueries, Does.Contain(FlowMutations.updateFlowNwObjects));
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);

            FlowZoneGroupPattern pattern = new() { MatchType = FlowZoneNameMatchType.Contains };
            MethodInfo? setMatchType = typeof(SettingsFlowGeneral).GetMethod("SetZoneGroupMatchType", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(setMatchType, Is.Not.Null);
            setMatchType!.Invoke(null, [pattern, nameof(FlowZoneNameMatchType.Suffix)]);
            Assert.That(pattern.MatchType, Is.EqualTo(FlowZoneNameMatchType.Suffix));
        }


        [Test]
        public async Task FlowGeneralPage_AuditorLoadsSettingsButCannotChange()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection, Roles.Auditor);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowSelectableManagements));
                AssertButtonsDisabled(component, kGeneralWriteButtonKeys);
                Assert.That(FindNamingOrderRows(component), Has.Count.EqualTo(2));
                Assert.That(FindNamingOrderRows(component).Select(row => row.GetAttribute("draggable")), Is.All.EqualTo("false"));
            });
        }

        [Test]
        public async Task FlowGeneralPage_ShowsUnsavedChangesAfterDraggingTheNamingOrderUntilItIsSaved()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(FindNamingOrderRows(component), Has.Count.EqualTo(2)));
            List<string> loadedOrder = NamingOrderNames(component);
            bool badgeBeforeDrag = component.FindAll(".badge.bg-warning").Count > 0;

            RowDragSimulation.DragRow(() => FindNamingOrderRows(component), 0, 1);
            List<string> draggedOrder = NamingOrderNames(component);
            List<string> badgesAfterDrag = [.. component.FindAll(".badge.bg-warning").Select(badge => badge.TextContent.Trim())];

            MethodInfo? saveNamingSource = typeof(SettingsFlowGeneral).GetMethod("SaveNamingSource", BindingFlags.Instance | BindingFlags.NonPublic);
            await component.InvokeAsync(async () => await (Task)saveNamingSource!.Invoke(component.Instance, null)!);
            component.Render();

            Assert.Multiple(() =>
            {
                Assert.That(badgeBeforeDrag, Is.False);
                Assert.That(draggedOrder, Is.EqualTo(Enumerable.Reverse(loadedOrder).ToList()));
                Assert.That(badgesAfterDrag, Is.EqualTo(new List<string> { context.Services.GetRequiredService<UserConfig>().GetText("unsaved_changes") }));
                Assert.That(component.FindAll(".badge.bg-warning"), Is.Empty);
                Assert.That(NamingOrderNames(component), Is.EqualTo(draggedOrder));
            });
        }

        [Test]
        public async Task FlowGeneralPage_HidesUnsavedChangesWhenTheNamingOrderIsDraggedBack()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(FindNamingOrderRows(component), Has.Count.EqualTo(2)));

            RowDragSimulation.DragRow(() => FindNamingOrderRows(component), 0, 1);
            RowDragSimulation.DragRow(() => FindNamingOrderRows(component), 0, 1);

            Assert.That(component.FindAll(".badge.bg-warning"), Is.Empty);
        }

        [Test]
        public async Task FlowGeneralPage_RecalculateNames_UsesNamingManagementCandidates()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            FieldInfo? namingManagementField = typeof(SettingsFlowGeneral).GetField("namingNetworkObjectManagements", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(namingManagementField, Is.Not.Null);
            component.WaitForAssertion(() =>
            {
                List<Management> namingManagements = (List<Management>)namingManagementField!.GetValue(component.Instance)!;
                Assert.That(namingManagements, Has.Count.EqualTo(2));
            });

            MethodInfo? saveNamingSource = typeof(SettingsFlowGeneral).GetMethod("SaveNamingSource", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(saveNamingSource, Is.Not.Null);
            await component.InvokeAsync(async () => await (Task)saveNamingSource!.Invoke(component.Instance, null)!);

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowCustomObjectNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowCustomServiceNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowCustomTimeObjectNamingCandidates));
                Assert.That(apiConnection.UpdatedFlowObjectNames, Has.Count.EqualTo(1).And.Contains("Global Object Name"));
            });
        }

        [Test]
        public async Task FlowGeneralPage_SaveZoneGroupPatterns_StoresConfiguredPatterns()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            GetZoneGroupPatterns(component.Instance)[0].Value = "_zone";
            GetZoneGroupPatterns(component.Instance)[0].MatchType = FlowZoneNameMatchType.Suffix;
            await InvokeZoneGroupMethod(component, "SaveZoneGroupPatterns");

            ConfigData configData = (ConfigData)GetMember(component.Instance, "configData")!;
            Assert.That(configData.FlowZoneGroupNamePatterns, Does.Contain("\"value\":\"_zone\""));
            Assert.That(FlowZoneGroupMatcher.ParsePatterns(configData.FlowZoneGroupNamePatterns), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task FlowGeneralPage_RemoveZoneGroupPattern_DropsTheSelectedRow()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            GetZoneGroupPatterns(component.Instance)[0].Value = "_zone";
            component.Render();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-danger"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-danger")[0].Click();

            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));
        }

        [Test]
        public async Task FlowGeneralPage_SaveZoneGroupPatterns_WithEmptyValue_KeepsRowAndReportsError()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));
            List<(string Title, string Message, bool IsError)> uiMessages = CaptureUiMessages(component.Instance);

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            await InvokeZoneGroupMethod(component, "SaveZoneGroupPatterns");

            ConfigData configData = (ConfigData)GetMember(component.Instance, "configData")!;
            Assert.Multiple(() =>
            {
                Assert.That(GetZoneGroupPatterns(component.Instance), Has.Count.EqualTo(1));
                Assert.That(configData.FlowZoneGroupNamePatterns, Does.Not.Contain("\"value\""));
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].IsError, Is.True);
                Assert.That(uiMessages[0].Message, Is.EqualTo("E5297"));
            });
        }

        [Test]
        public async Task FlowGeneralPage_SaveZoneGroupPatterns_WithDuplicate_KeepsRowsAndNamesTheDuplicate()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));
            List<(string Title, string Message, bool IsError)> uiMessages = CaptureUiMessages(component.Instance);

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            GetZoneGroupPatterns(component.Instance)[0].Value = "_zone";
            GetZoneGroupPatterns(component.Instance)[1].Value = "_ZONE";
            await InvokeZoneGroupMethod(component, "SaveZoneGroupPatterns");

            ConfigData configData = (ConfigData)GetMember(component.Instance, "configData")!;
            Assert.Multiple(() =>
            {
                Assert.That(GetZoneGroupPatterns(component.Instance), Has.Count.EqualTo(2));
                Assert.That(configData.FlowZoneGroupNamePatterns, Does.Not.Contain("\"value\""));
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].IsError, Is.True);
                Assert.That(uiMessages[0].Message, Is.EqualTo("E5298: _ZONE"));
            });
        }

        [Test]
        public async Task FlowGeneralPage_SetZoneGroupMatchType_IgnoresValueOutsideTheEnum()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));
            List<(string Title, string Message, bool IsError)> uiMessages = CaptureUiMessages(component.Instance);

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            GetZoneGroupPatterns(component.Instance)[0].Value = "_zone";
            GetZoneGroupPatterns(component.Instance)[0].MatchType = FlowZoneNameMatchType.Contains;
            component.Render();

            FindZoneGroupRowControls(component)[0].Change("7");

            Assert.That(GetZoneGroupPatterns(component.Instance)[0].MatchType, Is.EqualTo(FlowZoneNameMatchType.Contains));

            await InvokeZoneGroupMethod(component, "SaveZoneGroupPatterns");

            ConfigData configData = (ConfigData)GetMember(component.Instance, "configData")!;
            Assert.Multiple(() =>
            {
                Assert.That(GetZoneGroupPatterns(component.Instance), Has.Count.EqualTo(1));
                Assert.That(configData.FlowZoneGroupNamePatterns, Does.Contain("\"value\":\"_zone\""));
                Assert.That(FlowZoneGroupMatcher.ParsePatterns(configData.FlowZoneGroupNamePatterns), Has.Count.EqualTo(1));
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].IsError, Is.False);
            });
        }

        [Test]
        public async Task FlowGeneralPage_ZoneGroupPatternRowControls_FollowWorkInProgress()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            component.WaitForAssertion(() => Assert.That(GetZoneGroupPatterns(component.Instance), Is.Empty));

            await InvokeZoneGroupMethod(component, "AddZoneGroupPattern");
            GetZoneGroupPatterns(component.Instance)[0].Value = "_zone";
            component.Render();
            Assert.That(FindZoneGroupRowControls(component).Exists(control => control.HasAttribute("disabled")), Is.False);

            SetMember(component.Instance, "workInProgress", true);
            component.Render();

            List<IElement> rowControls = FindZoneGroupRowControls(component);
            Assert.That(rowControls, Has.Count.EqualTo(4));
            Assert.That(rowControls.TrueForAll(control => control.HasAttribute("disabled")), Is.True);
        }

        /// <summary>Rows of the management order for flow naming, the first table of the page.</summary>
        private static List<IElement> FindNamingOrderRows(IRenderedComponent<SettingsFlowGeneral> component)
        {
            return component.Find("table").QuerySelectorAll("tbody tr").ToList();
        }

        private static List<string> NamingOrderNames(IRenderedComponent<SettingsFlowGeneral> component)
        {
            return [.. FindNamingOrderRows(component).Select(row => row.QuerySelectorAll("td")[1].TextContent.Trim())];
        }
    }
}

