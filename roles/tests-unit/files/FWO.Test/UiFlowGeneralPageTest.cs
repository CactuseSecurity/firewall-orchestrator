using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services.Flow;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowGeneralPage_SaveAndRename_NameEveryKindThroughTheSharedNaming()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            List<string> namingQueries =
            [
                FlowQueries.getFlowNwObjectNamingCandidates,
                FlowQueries.getFlowNwGroupNamingCandidates,
                FlowQueries.getFlowSvcObjectNamingCandidates,
                FlowQueries.getFlowSvcGroupNamingCandidates,
                FlowQueries.getFlowTimeObjectNamingCandidates
            ];
            for (int index = 0; index < namingQueries.Count; index++)
            {
                apiConnection.NamingCandidatesByQuery[namingQueries[index]] =
                [
                    new FlowNamingCandidate
                    {
                        Id = 501 + index,
                        Name = null,
                        Mappings = [new() { ManagementId = 10, Name = kExpectedFlowObjectNames[index], FlowActive = true }]
                    }
                ];
            }

            await InvokePageMethod(component, "SaveNamingSource");
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwObjects));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwGroups));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcObjects));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcGroups));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowTimeObjects));
            Assert.That(apiConnection.UpdatedFlowObjectNames, Is.EquivalentTo(kExpectedFlowObjectNames));

            // the time object now carries a name chosen by hand, which only a hard rename replaces
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowTimeObjectNamingCandidates][0].Name = "Chosen by hand";
            await InvokePageMethod(component, "OpenRenamePreview");
            await InvokePageMethod(component, "SelectRenameMode", FlowRenameMode.Hard);
            await InvokePageMethod(component, "ApplyRenames");
            Assert.That(apiConnection.UpdatedFlowObjectNames.Count(name => name == "Time name"), Is.EqualTo(2));
            Assert.That(GetMember(component.Instance, "renamePlan"), Is.Null);
        }

        [Test]
        public async Task FlowGeneralPage_RankingAndConfirmationActions_UpdateConfiguration()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            List<Management> ranking = (List<Management>)GetMember(component.Instance, "namingManagementRanking")!;
            Assert.That(ranking, Has.Count.EqualTo(2));

            await InvokePageMethod(component, "MoveNamingManagement", ranking[1], -1);
            Assert.That(ranking[0].Id, Is.EqualTo(20));
            await InvokePageMethod(component, "MoveNamingManagement", ranking[0], -1);
            Assert.That(ranking[0].Id, Is.EqualTo(20));

            await InvokePageMethod(component, "OpenRenamePreview");
            await InvokePageMethod(component, "SelectRenameMode", FlowRenameMode.Hard);
            await InvokePageMethod(component, "RequestRename");
            component.Render();
            Assert.That(GetMember(component.Instance, "HardRenameConfirmMode"), Is.True);
            await InvokePageMethod(component, "ApplyRenames");
            Assert.That(GetMember(component.Instance, "HardRenameConfirmMode"), Is.False);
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
            await InvokePageMethod(component, "SaveZoneGroupPatterns");
            SetMember(component.Instance, "configData", config);

            // flow object 100 has no name, so saving the ranking writes a name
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
        public async Task FlowGeneralPage_NullConfig_SkipsPersistenceAndKeepsTheRanking()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            int previousQueries = apiConnection.Queries.Count;

            SetMember(component.Instance, "configData", null);
            await InvokePageMethod(component, "SaveNamingManagementRankingAsync");
            await InvokePageMethod(component, "InitializeNamingManagementRanking");
            Assert.That(((List<Management>)GetMember(component.Instance, "namingManagementRanking")!), Has.Count.EqualTo(2));
            Assert.That(apiConnection.Queries, Has.Count.EqualTo(previousQueries));
        }

        [Test]
        public async Task FlowGeneralPage_FailedRenameAndValidMatchType_AreHandled()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            await InvokePageMethod(component, "OpenRenamePreview");
            apiConnection.FailingQuery = FlowMutations.updateFlowNwObjects;

            await InvokePageMethod(component, "ApplyRenames");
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
            });
        }

        [Test]
        public async Task FlowGeneralPage_SaveNamingSource_UsesSharedFlowNaming()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);

            IRenderedComponent<SettingsFlowGeneral> component = RenderPage<SettingsFlowGeneral>(context);
            await InvokePageMethod(component, "SaveNamingSource");

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowNwObjectNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowNwGroupNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowSvcObjectNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowSvcGroupNamingCandidates));
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowTimeObjectNamingCandidates));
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

    }
}

