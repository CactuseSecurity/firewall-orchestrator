using Bunit;
using FWO.Api.Client.Queries;
using FWO.Data.Flow;
using FWO.Ui.Pages.Settings;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [TestCase("network-groups")]
        [TestCase("service-groups")]
        [TestCase("service-objects")]
        [TestCase("time-objects")]
        public async Task FlowCatalogPage_EditAndVisibilityActions_PersistChanges(string page)
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            switch (page)
            {
                case "network-groups":
                    await ExerciseCatalogActions<SettingsFlowNetworkGroups>(context, apiConnection,
                        new("flowNwGroups", "EditNwGroup", "EditFlowNwGroup", "SaveNwGroup",
                            "SetShowInRequestModuleForGroups", FlowMutations.updateFlowNwGroup));
                    break;
                case "service-groups":
                    await ExerciseCatalogActions<SettingsFlowServiceGroups>(context, apiConnection,
                        new("flowSvcGroups", "EditSvcGroup", "EditFlowSvcGroup", "SaveSvcGroup",
                            "SetShowInRequestModuleForGroups", FlowMutations.updateFlowSvcGroup));
                    break;
                case "service-objects":
                    await ExerciseCatalogActions<SettingsFlowServiceObjects>(context, apiConnection,
                        new("flowSvcObjects", "EditSvcObject", "EditFlowSvcObject", "SaveSvcObject",
                            "SetShowInRequestModuleForObjects", FlowMutations.updateFlowSvcObject));
                    break;
                case "time-objects":
                    await ExerciseCatalogActions<SettingsFlowTimeObjects>(context, apiConnection,
                        new("flowTimeObjects", "EditTimeObject", "EditFlowTimeObject", "SaveTimeObject",
                            "SetShowInRequestModuleForObjects", FlowMutations.updateFlowTimeObject));
                    break;
            }
        }

        private sealed record CatalogActionSpec(string CatalogField, string EditMethod, string EditorField,
            string SaveMethod, string VisibilityMethod, string UpdateMutation);

        private sealed record CatalogFailureSpec(string CatalogQuery, string MappingMutation, string CandidatesField);

        private static async Task ExerciseCatalogActions<TComponent>(BunitContext context, FlowSettingsPagesTestApiConn apiConnection,
            CatalogActionSpec spec)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            IRenderedComponent<TComponent> component = RenderPage<TComponent>(context);
            object catalog = GetMember(component.Instance, spec.CatalogField)!;
            object flowObject = ((System.Collections.IEnumerable)catalog).Cast<object>().First();
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            await InvokePageMethod(component, spec.EditMethod, flowObject);
            component.Render();
            Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty);
            object editor = GetMember(component.Instance, spec.EditorField)!;
            editor.GetType().GetProperty("Name")!.SetValue(editor, " ");
            await InvokePageMethod(component, spec.SaveMethod);
            Assert.That(messages, Has.Some.Matches<(string Title, string Message, bool IsError)>(message => message.IsError));
            Assert.That(apiConnection.Queries, Does.Not.Contain(spec.UpdateMutation));

            editor.GetType().GetProperty("Name")!.SetValue(editor, "Updated name");
            await InvokePageMethod(component, spec.SaveMethod);
            Assert.That(apiConnection.Queries, Does.Contain(spec.UpdateMutation));

            object emptyCatalog = Activator.CreateInstance(catalog.GetType())!;
            int previousUpdates = apiConnection.Queries.Count(query => query == spec.UpdateMutation);
            await InvokePageMethod(component, spec.VisibilityMethod, emptyCatalog, false);
            Assert.That(apiConnection.Queries.Count(query => query == spec.UpdateMutation), Is.EqualTo(previousUpdates));

            await InvokePageMethod(component, spec.VisibilityMethod, catalog, false);
            Assert.That(apiConnection.Queries.Count(query => query == spec.UpdateMutation), Is.GreaterThanOrEqualTo(2));

            apiConnection.FailingQuery = spec.UpdateMutation;
            await InvokePageMethod(component, spec.VisibilityMethod, catalog, false);
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));
            apiConnection.FailingQuery = null;
        }

        [TestCase("network-groups")]
        [TestCase("service-groups")]
        [TestCase("time-objects")]
        public async Task FlowCatalogPage_NamesFlowObjectAfterDuplicateSelection(string page)
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            switch (page)
            {
                case "network-groups":
                    await ExerciseNamingAfterDuplicateSelection<SettingsFlowNetworkGroups>(context, apiConnection,
                        "flowNwGroups", FlowQueries.getFlowNwGroupNamingCandidates, FlowMutations.updateFlowNwGroups);
                    break;
                case "service-groups":
                    await ExerciseNamingAfterDuplicateSelection<SettingsFlowServiceGroups>(context, apiConnection,
                        "flowSvcGroups", FlowQueries.getFlowSvcGroupNamingCandidates, FlowMutations.updateFlowSvcGroups);
                    break;
                case "time-objects":
                    await ExerciseNamingAfterDuplicateSelection<SettingsFlowTimeObjects>(context, apiConnection,
                        "flowTimeObjects", FlowQueries.getFlowTimeObjectNamingCandidates, FlowMutations.updateFlowTimeObjects);
                    break;
            }
        }

        /// <summary>
        /// The flow object of a resolved duplicate has no name: the shared naming gives it the name of the new leading
        /// object, and the page shows it. Nothing is named while no duplicate is selected.
        /// </summary>
        private static async Task ExerciseNamingAfterDuplicateSelection<TComponent>(BunitContext context, FlowSettingsPagesTestApiConn apiConnection,
            string catalogField, string namingQuery, string updateMutation)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            IRenderedComponent<TComponent> component = RenderPage<TComponent>(context);
            object duplicateGroup = ((System.Collections.IEnumerable)GetMember(component.Instance, "duplicateGroups")!).Cast<object>().First();
            int managementId = (int)GetMember(duplicateGroup, "ManagementId")!;
            // an unnamed copy: the catalog objects of the simulated API are shared by all tests
            object original = ((System.Collections.IEnumerable)GetMember(component.Instance, catalogField)!).Cast<object>().First();
            long flowObjectId = (long)original.GetType().GetProperty("Id")!.GetValue(original)!;
            object flowObject = Activator.CreateInstance(original.GetType())!;
            original.GetType().GetProperty("Id")!.SetValue(flowObject, flowObjectId);
            original.GetType().GetProperty("Name")!.SetValue(flowObject, "");
            object catalog = Activator.CreateInstance(GetMember(component.Instance, catalogField)!.GetType())!;
            ((System.Collections.IList)catalog).Add(flowObject);
            SetMember(component.Instance, catalogField, catalog);
            apiConnection.NamingCandidatesByQuery[namingQuery] =
            [
                new FlowNamingCandidate
                {
                    Id = flowObjectId,
                    Name = "",
                    Mappings = [new() { ManagementId = managementId, Name = "Candidate name", FlowActive = true }]
                }
            ];

            await InvokePageMethod(component, "UpdateNameAfterDuplicateResolved");
            Assert.That(apiConnection.RenamedFlowObjects, Is.Empty);
            await InvokePageMethod(component, "OpenDuplicateResolver", duplicateGroup);
            component.Render();
            await InvokePageMethod(component, "UpdateNameAfterDuplicateResolved");

            Assert.That(apiConnection.RenamedFlowObjects, Is.EqualTo(new List<(string, long, string)> { (updateMutation, flowObjectId, "Candidate name") }));
            Assert.That(flowObject.GetType().GetProperty("Name")!.GetValue(flowObject), Is.EqualTo("Candidate name"));
            await InvokePageMethod(component, "CloseDuplicateResolver");
            Assert.That(GetMember(component.Instance, "SelectedDuplicateGroup"), Is.Null);
        }

        [TestCase("network-groups")]
        [TestCase("service-groups")]
        [TestCase("service-objects")]
        [TestCase("time-objects")]
        public async Task FlowCatalogPage_FailedRequests_ReportErrors(string page)
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            switch (page)
            {
                case "network-groups":
                    await ExerciseCatalogFailures<SettingsFlowNetworkGroups>(context, apiConnection,
                        new("flowNwGroups", "EditNwGroup", "EditFlowNwGroup", "SaveNwGroup",
                            "SetShowInRequestModuleForGroups", FlowMutations.updateFlowNwGroup),
                        new(FlowQueries.getFlowAddressGroups, FlowMutations.upsertFlowNwGroupMapping, "Objects"));
                    break;
                case "service-groups":
                    await ExerciseCatalogFailures<SettingsFlowServiceGroups>(context, apiConnection,
                        new("flowSvcGroups", "EditSvcGroup", "EditFlowSvcGroup", "SaveSvcGroup",
                            "SetShowInRequestModuleForGroups", FlowMutations.updateFlowSvcGroup),
                        new(FlowQueries.getFlowServiceGroups, FlowMutations.upsertFlowSvcGroupMapping, "Services"));
                    break;
                case "service-objects":
                    await ExerciseCatalogFailures<SettingsFlowServiceObjects>(context, apiConnection,
                        new("flowSvcObjects", "EditSvcObject", "EditFlowSvcObject", "SaveSvcObject",
                            "SetShowInRequestModuleForObjects", FlowMutations.updateFlowSvcObject),
                        new(FlowQueries.getFlowServiceObjects, FlowMutations.upsertFlowSvcObjectMapping, "Services"));
                    break;
                case "time-objects":
                    await ExerciseCatalogFailures<SettingsFlowTimeObjects>(context, apiConnection,
                        new("flowTimeObjects", "EditTimeObject", "EditFlowTimeObject", "SaveTimeObject",
                            "SetShowInRequestModuleForObjects", FlowMutations.updateFlowTimeObject),
                        new(FlowQueries.getFlowTimeObjects, FlowMutations.upsertFlowTimeObjectMapping, "TimeObjects"));
                    break;
            }
        }

        private static async Task ExerciseCatalogFailures<TComponent>(BunitContext context, FlowSettingsPagesTestApiConn apiConnection,
            CatalogActionSpec actionSpec, CatalogFailureSpec failureSpec)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            IRenderedComponent<TComponent> component = RenderPage<TComponent>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));
            object flowObject = ((System.Collections.IEnumerable)GetMember(component.Instance, actionSpec.CatalogField)!).Cast<object>().First();
            object duplicateGroup = ((System.Collections.IEnumerable)GetMember(component.Instance, "duplicateGroups")!).Cast<object>().First();
            object candidate = ((System.Collections.IEnumerable)GetMember(duplicateGroup, failureSpec.CandidatesField)!).Cast<object>().First();

            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
            Assert.That(apiConnection.Queries, Does.Not.Contain(failureSpec.MappingMutation));
            await InvokePageMethod(component, "OpenDuplicateResolver", duplicateGroup);
            component.Render();
            apiConnection.FailingQuery = failureSpec.MappingMutation;
            string log = await ConsoleOutput.CaptureAsync(() => InvokePageMethod(component, "ResolveDuplicateMapping", candidate));
            Assert.That(log, Does.Contain("Resolved duplicates of flow ").And.Contain("updated ids=[]"));
            Assert.That(messages[^1].IsError, Is.True);
            await InvokePageMethod(component, "CloseDuplicateResolver");

            await InvokePageMethod(component, actionSpec.EditMethod, flowObject);
            object editor = GetMember(component.Instance, actionSpec.EditorField)!;
            editor.GetType().GetProperty("Name")!.SetValue(editor, "Failure case");
            apiConnection.FailingQuery = actionSpec.UpdateMutation;
            await InvokePageMethod(component, actionSpec.SaveMethod);
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));
            await InvokePageMethod(component, "CloseEditor");

            apiConnection.FailingQuery = failureSpec.CatalogQuery;
            await InvokePageMethod(component, "Refresh");
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }

        [TestCase("network-groups")]
        [TestCase("service-groups")]
        [TestCase("service-objects")]
        [TestCase("time-objects")]
        public async Task FlowCatalogPage_SearchFiltersCatalogRows(string page)
        {
            await using BunitContext context = CreateContext();
            switch (page)
            {
                case "network-groups":
                    ExerciseCatalogSearch<SettingsFlowNetworkGroups>(context, "groupSearchText", "GetFilteredFlowNwGroups");
                    break;
                case "service-groups":
                    ExerciseCatalogSearch<SettingsFlowServiceGroups>(context, "groupSearchText", "GetFilteredFlowSvcGroups");
                    break;
                case "service-objects":
                    ExerciseCatalogSearch<SettingsFlowServiceObjects>(context, "objectSearchText", "GetFilteredFlowSvcObjects");
                    break;
                case "time-objects":
                    ExerciseCatalogSearch<SettingsFlowTimeObjects>(context, "objectSearchText", "GetFilteredFlowTimeObjects");
                    break;
            }
        }

        private static void ExerciseCatalogSearch<TComponent>(BunitContext context, string searchField, string filteredMethod)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            IRenderedComponent<TComponent> component = RenderPage<TComponent>(context);
            MethodInfo? method = typeof(TComponent).GetMethod(filteredMethod, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing method {filteredMethod}.");
            SetMember(component.Instance, searchField, "flow");
            component.Render();
            Assert.That(((System.Collections.IEnumerable)method!.Invoke(component.Instance, null)!).Cast<object>().Count(), Is.EqualTo(1));

            SetMember(component.Instance, searchField, "no-such-object");
            component.Render();
            Assert.That(((System.Collections.IEnumerable)method!.Invoke(component.Instance, null)!).Cast<object>(), Is.Empty);
        }

        private static async Task InvokePageMethod<TComponent>(IRenderedComponent<TComponent> component, string methodName, params object?[] arguments)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            MethodInfo? method = typeof(TComponent).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing method {methodName}.");
            await component.InvokeAsync(async () =>
            {
                object? result = method!.Invoke(component.Instance, arguments);
                if (result is Task task)
                {
                    await task;
                }
            });
        }

    }
}

