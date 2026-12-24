using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services.Flow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowNetworkObjectsPage_CreateForSkipCause_ShowsSourceObjectFirstAndKeepsItSelected()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            apiConnection.OfferGlobalManagementForCustomObjects = true;
            apiConnection.SkipCauses =
            [
                new FlowSyncSkipCauseEntry
                {
                    Id = 1, ManagementId = 10, ReasonName = nameof(FlowSyncSkipReason.NetworkObjectWithoutIp),
                    BlockedRuleCount = 2, Management = new Management { Id = 10, Name = "A Management" },
                    NetworkObject = new NetworkObject { Id = 3, Name = "Second Local Object", Uid = "local-2", Type = new NetworkObjectType { Id = 1, Name = "host" } }
                }
            ];

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNewButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNewButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Has.Count.EqualTo(1)));

            IElement sourceRow = component.FindAll("tr.table-warning")[0];
            Assert.Multiple(() =>
            {
                Assert.That(sourceRow.TextContent, Does.Contain("local-2"));
                Assert.That(sourceRow.ParentElement!.Children[0], Is.SameAs(sourceRow));
                Assert.That(component.Markup, Does.Contain("Source object:"));
                Assert.That(component.Markup, Does.Not.Contain("Protocol filter:"));
                Assert.That(component.FindAll("span.badge").Select(badge => badge.TextContent), Is.EqualTo(new List<string> { "Source object" }));
                Assert.That(component.Markup, Does.Contain("Global Management"));
            });

            IElement sourceButton = sourceRow.QuerySelector("button")!;
            Assert.That(sourceButton.HasAttribute("disabled"), Is.True);
            sourceButton.Click();
            Assert.That(component.FindAll("tr.table-warning").Select(row => row.TextContent), Has.One.Contains("local-2"));
        }

        public static async Task FlowNetworkObjectsPage_EditingVisibilityAndCustomCreation_PersistChanges()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            List<FlowNwObject> catalog = (List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!;
            await InvokePageMethod(component, "EditNwObject", catalog[0]);
            component.Render();
            Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty);
            await InvokePageMethod(component, "SaveNwObject");
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.updateFlowNwObject));

            FlowNwObject editor = (FlowNwObject)GetMember(component.Instance, "EditFlowNwObject")!;
            editor.Name = " Updated network name ";
            await InvokePageMethod(component, "SaveNwObject");
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwObject));
            Assert.That(((List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!)[0].Name, Is.EqualTo("Updated network name"));
            await InvokePageMethod(component, "CloseNwObjectEditor");

            await InvokePageMethod(component, "SetShowInRequestModuleForObjects", new List<FlowNwObject>(), true);
            await InvokePageMethod(component, "SetShowInRequestModuleForObjects",
                (List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!, true);
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwObjectVisibility));
            Assert.That(((List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!)[0].ShowInRequestModule, Is.True);

            await InvokePageMethod(component, "OpenCreateCustomObject");
            component.Render();
            object selection = ((System.Collections.IEnumerable)GetMember(component.Instance, "customObjectSelections")!).Cast<object>().First();
            NetworkObject candidate = ((List<NetworkObject>)GetMember(selection, "Candidates")!)[0];
            SetMember(selection, "SearchText", "candidate");
            await InvokePageMethod(component, "ClearCustomObjectSearch", selection);
            Assert.That(GetMember(selection, "SearchText"), Is.EqualTo(""));
            await InvokePageMethod(component, "SelectCustomObject", selection, candidate);
            await InvokePageMethod(component, "SaveCustomObject");
            Assert.That(messages[^1].IsError, Is.True);
            FlowNwObject newCustomObject = (FlowNwObject)GetMember(component.Instance, "NewCustomFlowNwObject")!;
            newCustomObject.Name = "Custom network object";
            string log = await ConsoleOutput.CaptureAsync(() => InvokePageMethod(component, "SaveCustomObject"));
            Assert.That(log, Does.Match($"Mapped objects to flow object id=\\d+: id={candidate.Id} of management id="));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.insertFlowNwObject));
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowNwObjectMapping));
            Assert.That(GetMember(component.Instance, "CreateCustomObjectMode"), Is.False);
        }

        [Test]
        public async Task FlowNetworkObjectsPage_FailedActions_ReportErrorsAndClearBusyState()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            List<FlowNwObject> catalog = (List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!;
            await InvokePageMethod(component, "EditNwObject", catalog[0]);
            ((FlowNwObject)GetMember(component.Instance, "EditFlowNwObject")!).Name = "Failed edit";
            apiConnection.FailingQuery = FlowMutations.updateFlowNwObject;
            await InvokePageMethod(component, "SaveNwObject");
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));

            apiConnection.FailingQuery = FlowMutations.updateFlowNwObjectVisibility;
            await InvokePageMethod(component, "SetShowInRequestModuleForObjects", catalog, true);
            Assert.That(messages[^1].IsError, Is.True);

            apiConnection.FailingQuery = null;
            await InvokePageMethod(component, "OpenCreateCustomObject");
            ((FlowNwObject)GetMember(component.Instance, "NewCustomFlowNwObject")!).Name = "Missing API result";
            apiConnection.ReturnEmptyInsertResult = true;
            await InvokePageMethod(component, "SaveCustomObject");
            Assert.That(messages[^1].Message, Does.Contain("not returned"));
            apiConnection.ReturnEmptyInsertResult = false;
            await InvokePageMethod(component, "CloseCreateCustomObject");

            apiConnection.FailingQuery = FlowQueries.getFlowSelectableManagements;
            await InvokePageMethod(component, "Refresh");
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }

        [Test]
        public async Task FlowNetworkObjectsPage_DuplicateSelection_NamesFlowObjectAndReportsMappingFailure()
        {
            await using BunitContext context = CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));
            object duplicateGroup = ((System.Collections.IEnumerable)GetMember(component.Instance, "duplicateGroups")!).Cast<object>().First();
            NetworkObject candidate = ((List<NetworkObject>)GetMember(duplicateGroup, "Objects")!)[0];
            int managementId = (int)GetMember(duplicateGroup, "ManagementId")!;
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowNwObjectNamingCandidates] =
            [
                new FlowNamingCandidate
                {
                    Id = 100,
                    Name = "",
                    Mappings = [new() { ManagementId = managementId, Name = "Selected network name", FlowActive = true }]
                }
            ];

            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.upsertFlowNwObjectMapping));
            await InvokePageMethod(component, "UpdateNameAfterDuplicateResolved");
            Assert.That(apiConnection.RenamedFlowObjects, Is.Empty);

            SetMember(component.Instance, "flowNwObjects", new List<FlowNwObject> { new() { Id = 100, Name = "" } });
            await InvokePageMethod(component, "OpenDuplicateResolver", duplicateGroup);
            component.Render();
            await InvokePageMethod(component, "UpdateNameAfterDuplicateResolved");
            Assert.That(apiConnection.RenamedFlowObjects, Is.EqualTo(new List<(string, long, string)>
            {
                (FlowMutations.updateFlowNwObjects, 100, "Selected network name")
            }));
            Assert.That(((List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!)[0].Name,
                Is.EqualTo("Selected network name"));

            apiConnection.FailingQuery = FlowMutations.upsertFlowNwObjectMapping;
            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));
        }

        [Test]
        public async Task FlowNetworkObjectsPage_RenameAfterMakeLeading_UpdatesTheOpenMappingsDialog()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            component.WaitForAssertion(() => Assert.That(GetMember(component.Instance, "flowNwObjects"), Is.Not.Null.And.Not.Empty));

            await InvokePageMethod(component, "OpenCatalogMappings", 100L);
            FlowRenameChange change = new(FlowNamingKind.NetworkObject, 100, "", "confirmed-name", FlowRenameReason.ChosenByHand, 1);
            await InvokePageMethod(component, "ApplyFlowObjectRename", change);

            FlowCustomObjectRow? row = (FlowCustomObjectRow?)GetMember(component.Instance, "catalogMappingsRow");
            Assert.That(row?.Name, Is.EqualTo("confirmed-name"));
        }

        [Test]
        public async Task FlowNetworkObjectsPage_EmptyManagementsAndFailedCreateLoad_AreHandled()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            SetMember(component.Instance, "selectableManagements", new List<Management>());
            await InvokePageMethod(component, "LoadObjectManagements", true);
            Assert.That(GetMember(component.Instance, "customObjectManagements"), Is.Empty);
            Assert.That(GetMember(component.Instance, "namingObjectManagements"), Is.Empty);

            SetMember(component.Instance, "selectableManagements", new List<Management> { new() { Id = 10, Name = "Management" } });
            apiConnection.FailingQuery = FlowQueries.getFlowCustomObjectCandidates;
            await InvokePageMethod(component, "OpenCreateCustomObject");
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(GetMember(component.Instance, "CreateCustomObjectMode"), Is.False);
        }

        [Test]
        public async Task FlowNetworkObjectsPage_WithoutSettingsRole_DoesNotLoadCatalogs()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection, Roles.Modeller);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);

            Assert.That(apiConnection.Queries.All(query => query == FlowQueries.getFlowSyncSkipCauses || query == FlowQueries.getFlowSyncRequests), Is.True);
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }


        [Test]
        public async Task FlowNetworkObjectsPage_AuditorLoadsCatalogButCannotChange()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _, Roles.Auditor);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);

            component.Find("input.form-control").Input("192.0.2.10");
            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("192.0.2.10-192.0.2.20"));
                AssertButtonsDisabled(component, kBulkVisibilityButtonKeys);
                Assert.That(component.FindComponent<FlowDuplicateResolver<NetworkObject>>().Instance.CanResolve, Is.False);
            });
        }

        [Test]
        public async Task FlowNetworkObjectsPage_ShowsSpinnerOnBusyActionButtons()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            SetMember(component.Instance, "workInProgress", true);
            component.Render();

            component.WaitForAssertion(() =>
            {
                var busyButtons = component.FindAll("button")
                    .Where(button => button.InnerHtml.Contains("spinner-border", StringComparison.Ordinal))
                    .ToList();
                Assert.That(busyButtons, Is.Not.Empty);
                Assert.That(busyButtons.All(button => button.GetAttribute("disabled") != null), Is.True);
            });
        }

        [Test]
        public async Task FlowNetworkObjectsPage_ShowsIpRangeInCatalog()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);

            component.Find("input.form-control").Input("192.0.2.10");
            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("192.0.2.10-192.0.2.20"));
            });
        }

        [Test]
        public async Task FlowNetworkObjectsPage_Refresh_ReloadsCustomObjectCandidates()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            MethodInfo? refresh = typeof(SettingsFlowNetworkObjects).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(refresh, Is.Not.Null);

            component.WaitForAssertion(() => Assert.That(apiConnection.CustomObjectCandidateQueryCount, Is.EqualTo(1)));

            await component.InvokeAsync(async () => await (Task)refresh!.Invoke(component.Instance, null)!);

            component.WaitForAssertion(() => Assert.That(apiConnection.CustomObjectCandidateQueryCount, Is.EqualTo(2)));
        }

        [Test]
        public async Task FlowNetworkObjectsPage_ResolveDuplicateMapping_ShowsOnlyUnmappedObjectsInCustomObjectDialog()
        {
            await using BunitContext context = CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            FieldInfo? duplicateGroupsField = typeof(SettingsFlowNetworkObjects).GetField("duplicateGroups", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? selectedGroupField = typeof(SettingsFlowNetworkObjects).GetField("SelectedDuplicateGroup", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo? resolveDuplicateMapping = typeof(SettingsFlowNetworkObjects).GetMethod("ResolveDuplicateMapping", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo? openCreateCustomObject = typeof(SettingsFlowNetworkObjects).GetMethod("OpenCreateCustomObject", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(duplicateGroupsField, Is.Not.Null);
            Assert.That(selectedGroupField, Is.Not.Null);
            Assert.That(resolveDuplicateMapping, Is.Not.Null);
            Assert.That(openCreateCustomObject, Is.Not.Null);

            component.WaitForAssertion(() =>
            {
                List<FlowNwObjectDuplicateGroup> duplicateGroups = (List<FlowNwObjectDuplicateGroup>)duplicateGroupsField!.GetValue(component.Instance)!;
                Assert.That(duplicateGroups, Has.Count.EqualTo(1));
            });

            List<FlowNwObjectDuplicateGroup> loadedDuplicateGroups = (List<FlowNwObjectDuplicateGroup>)duplicateGroupsField!.GetValue(component.Instance)!;
            FlowNwObjectDuplicateGroup duplicateGroup = loadedDuplicateGroups.Single();
            selectedGroupField!.SetValue(component.Instance, duplicateGroup);
            await component.InvokeAsync(async () => await (Task)resolveDuplicateMapping!.Invoke(component.Instance, [duplicateGroup.Objects[0]])!);

            component.WaitForAssertion(() => Assert.That(apiConnection.MappingCalls.Count, Is.EqualTo(2)));

            await component.InvokeAsync(async () => await (Task)openCreateCustomObject!.Invoke(component.Instance, null)!);
            FieldInfo? selectionsField = typeof(SettingsFlowNetworkObjects).GetField("customObjectSelections", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(selectionsField, Is.Not.Null);
            System.Collections.IEnumerable selections = (System.Collections.IEnumerable)selectionsField!.GetValue(component.Instance)!;
            object selection = selections.Cast<object>().Single();
            PropertyInfo searchTextProperty = selection.GetType().GetProperty("SearchText")!;
            MethodInfo filteredCandidatesMethod = selection.GetType().GetMethod("GetFilteredCandidates")!;

            searchTextProperty.SetValue(selection, "host");
            List<NetworkObject> candidatesByType = GetFilteredCandidates(selection, filteredCandidatesMethod);
            Assert.That(candidatesByType.Select(candidate => candidate.Id), Is.EqualTo(kUnmappedNetworkCandidateIds));
            Assert.That(candidatesByType.Select(candidate => candidate.Type.Name), Is.EqualTo(kUnmappedNetworkCandidateTypes));

            searchTextProperty.SetValue(selection, "Object C");
            Assert.That(GetFilteredCandidates(selection, filteredCandidatesMethod).Single().Id, Is.EqualTo(13));

            searchTextProperty.SetValue(selection, "13");
            Assert.That(GetFilteredCandidates(selection, filteredCandidatesMethod).Single().Id, Is.EqualTo(13));

            searchTextProperty.SetValue(selection, "obj-c");
            Assert.That(GetFilteredCandidates(selection, filteredCandidatesMethod).Single().Id, Is.EqualTo(13));
        }

        [Test]
        public async Task FlowNetworkObjectsPage_CreateCustomObject_AllowsDeselectingSelectedObject()
        {
            await using BunitContext context = CreateNetworkObjectsContext(out _);

            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNetworkButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNetworkButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-outline-primary"), Is.Not.Empty));
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Has.Count.EqualTo(1)));
            var successButtons = component.FindAll("button.btn-success");
            successButtons[successButtons.Count - 1].Click();

            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Is.Empty));
        }

    }
}

