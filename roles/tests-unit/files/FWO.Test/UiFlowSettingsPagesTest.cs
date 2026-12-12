using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Security.Claims;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowSettingsPagesTest
    {
        private static readonly long[] kUnmappedNetworkCandidateIds = [13, 14];
        private static readonly string[] kUnmappedNetworkCandidateTypes = ["host", "host"];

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
        public async Task FlowServiceObjectsAndGroupsAndTimeObjectsPages_AuditorCannotResolveDuplicates()
        {
            await using BunitContext context = CreateContext(out _, Roles.Auditor);

            IRenderedComponent<SettingsFlowServiceObjects> serviceObjects = RenderPage<SettingsFlowServiceObjects>(context);
            IRenderedComponent<SettingsFlowServiceGroups> serviceGroups = RenderPage<SettingsFlowServiceGroups>(context);
            IRenderedComponent<SettingsFlowTimeObjects> timeObjects = RenderPage<SettingsFlowTimeObjects>(context);

            serviceObjects.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(serviceObjects, kBulkVisibilityButtonKeys);
                Assert.That(serviceObjects.FindComponent<FlowDuplicateResolver<NetworkService>>().Instance.CanResolve, Is.False);
            });
            serviceGroups.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(serviceGroups, kBulkVisibilityButtonKeys);
                Assert.That(serviceGroups.FindComponent<FlowDuplicateResolver<NetworkService>>().Instance.CanResolve, Is.False);
            });
            timeObjects.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(timeObjects, kBulkVisibilityButtonKeys);
                Assert.That(timeObjects.FindComponent<FlowDuplicateResolver<TimeObject>>().Instance.CanResolve, Is.False);
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateForSkipCause_PrefillsDialogAndRequestsFlowSyncAfterSaving()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);
            apiConnection.SkipCauses =
            [
                new FlowSyncSkipCauseEntry
                {
                    Id = 1,
                    ManagementId = 10,
                    ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                    BlockedRuleCount = 3,
                    SoleBlockerRuleCount = 2,
                    Management = new Management { Id = 10, Name = "Management" },
                    Service = new NetworkService { Id = 11, Name = "Service A", Uid = "svc-a", ProtoId = 6 }
                }
            ];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNewButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNewButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
                Assert.That(component.FindAll("input.form-control.form-control-sm")[0].GetAttribute("value"), Is.EqualTo("Service A")));
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long, long, bool)> { (11, 900, true) }));
                Assert.That(apiConnection.FlowSyncRequestMutations, Is.EqualTo(new List<string> { FlowMutations.requestFlowSync }));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_UpdateFlowDataNow_RequestsSyncWithoutWaiting()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kUpdateNowButtonKeys), Is.Not.Empty));
            FindButtons(component, kUpdateNowButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
                Assert.That(apiConnection.FlowSyncRequestMutations, Is.EqualTo(new List<string> { FlowMutations.requestFlowSyncNow })));
        }

        [Test]
        public async Task FlowServiceObjectsPage_AssignSkipCause_MapsToExistingCustomObjectAndRequestsFlowSync()
        {
            FlowSvcObject customTcp = new() { Id = 700, Name = "Custom TCP", ProtoId = 6, Hash = FlowHashGenerator.GenerateRandomHash(), State = FlowState.Implemented };
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection, customTcp);
            apiConnection.SkipCauses = [CreateServiceSkipCause()];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kAssignButtonKeys), Is.Not.Empty));
            FindButtons(component, kAssignButtonKeys)[0].Click();

            // the only matching custom object is preselected, the confirm button is the last "assign" button
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Custom TCP (#700)")));
            FindButtons(component, kAssignConfirmButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long, long, bool)> { (11, 700, true) }));
                Assert.That(apiConnection.FlowSyncRequestMutations, Is.EqualTo(new List<string> { FlowMutations.requestFlowSync }));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CustomObjectList_MakeLeadingSetsMappingActive()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection, CreateCustomFlowSvcObject123());

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Management: Mapped Service")));
            FindButtons(component, kMappingsButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long, long, bool)> { (13, 123, true) }));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.setFlowSvcObjectLeading));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CustomObjectList_RemoveMappingAfterConfirmationRequestsFlowSyncOfAllAffectedManagements()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection, CreateCustomFlowSvcObject123());
            apiConnection.DependentManagementIds = [30, 10];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Management: Mapped Service")));
            FindButtons(component, kMappingsButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-danger"), Is.Not.Empty));
            component.FindAll("button.btn-danger")[0].Click();
            Assert.That(apiConnection.RemovedMappingServiceIds, Is.Empty);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-danger"), Has.Count.GreaterThan(1)));
            component.FindAll("button.btn-danger")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.RemovedMappingServiceIds, Is.EqualTo(new List<long> { 13 }));
                Assert.That(apiConnection.FlowSyncRequestMutations, Is.EqualTo(new List<string> { FlowMutations.requestFlowSync }));
                Assert.That(apiConnection.RequestedSyncManagementIds, Is.EquivalentTo([10, 30]));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_ShowsRunningUpdateAndLastUpdate()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);
            DateTime now = DateTime.UtcNow;
            apiConnection.Requests = [new FlowSyncRequest { ManagementId = 10, FirstRequestedAt = now.AddMinutes(-3), LastRequestedAt = now.AddMinutes(-3) }];
            apiConnection.Statuses =
            [
                new FlowSyncStatus { ManagementId = 10, LastStartedAt = now.AddMinutes(-1), LastFinishedAt = now.AddHours(-1), LastSucceeded = true },
                new FlowSyncStatus { ManagementId = 20, LastStartedAt = now.AddHours(-2), LastFinishedAt = now.AddHours(-2), LastSucceeded = false }
            ];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);

            SimulatedUserConfig userConfig = new();
            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain($"{userConfig.GetText("flow_sync_update_running")}: Management ("));
                Assert.That(component.Markup, Does.Contain($"{userConfig.GetText("flow_sync_update_failed")}: Management 2"));
                Assert.That(component.Markup, Does.Not.Contain(userConfig.GetText("flow_sync_last_update")));
            });
        }

        private static readonly List<string> kAssignConfirmButtonKeys = ["assign"];
        private static readonly List<string> kMappingsButtonKeys = ["mappings"];

        private static FlowSyncSkipCauseEntry CreateServiceSkipCause()
        {
            return new FlowSyncSkipCauseEntry
            {
                Id = 1,
                ManagementId = 10,
                ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                BlockedRuleCount = 3,
                SoleBlockerRuleCount = 2,
                Management = new Management { Id = 10, Name = "Management" },
                Service = new NetworkService { Id = 11, Name = "Service A", Uid = "svc-a", ProtoId = 6 }
            };
        }

        /// <summary>
        /// Custom flow service object 123, to which "Mapped Service" (13) of management 10 is mapped without being leading.
        /// </summary>
        private static FlowSvcObject CreateCustomFlowSvcObject123()
        {
            return new FlowSvcObject { Id = 123, Name = "Custom Mapped", ProtoId = 6, Hash = FlowHashGenerator.GenerateRandomHash(), State = FlowState.Implemented };
        }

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

        private static readonly List<string> kCreateNewButtonKeys = ["create_new"];
        private static readonly List<string> kAssignButtonKeys = ["assign_to_existing"];
        private static readonly List<string> kMakeLeadingButtonKeys = ["make_leading"];
        private static readonly List<string> kCreateServiceButtonKeys = ["create_custom_service_object"];
        private static readonly List<string> kCreateNetworkButtonKeys = ["create_custom_network_object"];
        private static readonly List<string> kUpdateNowButtonKeys = ["update_flow_data_now"];

        private static readonly List<string> kBulkVisibilityButtonKeys = ["show_in_request_module", "disable"];
        private static readonly List<string> kGeneralWriteButtonKeys = ["save", "recalculate_flow_names", "reset_flow_db"];
        internal static readonly string[] expected = new[]
            {
                "Network name", "Network group name", "Service name", "Service group name", "Time name"
            };

        private static List<IElement> FindButtons<TComponent>(IRenderedComponent<TComponent> component, List<string> textKeys)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            // iconified buttons carry their text only in the tooltip of the icon, so the inner html is searched
            SimulatedUserConfig userConfig = new();
            List<string> texts = [.. textKeys.Select(userConfig.GetText)];
            return [.. component.FindAll("button").Where(button => texts.Any(text => button.InnerHtml.Contains(text, StringComparison.Ordinal)))];
        }

        private static void AssertButtonsDisabled<TComponent>(IRenderedComponent<TComponent> component, List<string> textKeys)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            List<IElement> buttons = FindButtons(component, textKeys);
            Assert.That(buttons, Has.Count.GreaterThanOrEqualTo(textKeys.Count));
            Assert.That(buttons.All(button => button.HasAttribute("disabled")), Is.True);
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
        public async Task FlowServiceObjectsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Service Object")));
            component.Find("input.form-control").Input("Flow Service Object");
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("TCP")));
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_SendsInsertAndMapping()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("input.form-control.form-control-sm")[0].Change("Custom Service");
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-success"), Is.Not.Empty));
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowSvcObjectMapping));
                Assert.That(apiConnection.InsertedServiceObject, Is.Not.Null);
                Assert.That(apiConnection.InsertedServiceObject!.Name, Is.EqualTo("Custom Service"));
                Assert.That(apiConnection.InsertedServiceObject.PortStart, Is.Null);
                Assert.That(apiConnection.InsertedServiceObject.PortEnd, Is.Null);
                Assert.That(apiConnection.InsertedServiceObject.IpProtoId, Is.EqualTo(6));
                Assert.That(apiConnection.InsertedServiceObject.SvcObjHash, Is.Not.Null.And.Length.EqualTo(32));
                Assert.That(apiConnection.InsertedServiceObject.SvcObjHash, Is.Not.EqualTo(FlowHashGenerator.GenerateSvcObjectHash(6, 80, 80)));
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 900, true)
                }));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_AlwaysCreatesNewFlowObject()
        {
            await using BunitContext context = CreateCustomServiceReuseContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("input.form-control.form-control-sm")[0].Change("Custom Service");
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-success"), Is.Not.Empty));
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.InsertedServiceObject, Is.Not.Null);
                Assert.That(apiConnection.InsertedServiceObject!.SvcObjHash, Has.Length.EqualTo(32));
                Assert.That(apiConnection.InsertedServiceObject.SvcObjHash, Is.Not.EqualTo(FlowHashGenerator.GenerateSvcObjectHash(6, 80, 80)));
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 900, true)
                }));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomAnyService_ReusesCanonicalFlowObject()
        {
            string anyServiceHash = FlowHashGenerator.GenerateSvcObjectHash(GlobalConst.kAnyIpProtocolId, null, null);
            FlowSvcObject existingFlowSvcObject = new()
            {
                Id = 777,
                Name = "ANY",
                ProtoId = GlobalConst.kAnyIpProtocolId,
                Hash = anyServiceHash,
                State = FlowState.Implemented,
                ShowInRequestModule = true
            };
            NetworkService anyService = new()
            {
                Id = 11,
                Name = "ALL",
                Uid = "svc-any",
                DestinationPort = null,
                DestinationPortEnd = null,
                ProtoId = GlobalConst.kAnyIpProtocolId,
                FlowServiceObjectId = null,
                Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                FlowActive = false
            };
            await using BunitContext context = CreateCustomServiceCreateContext(
                out FlowServiceObjectsCustomCreateApiConn apiConnection,
                existingFlowSvcObject,
                anyService);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));
            component.FindAll("input.form-control.form-control-sm")[0].Change("Different Any Name");
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-success"), Is.Not.Empty));
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.InsertedServiceObject, Is.Null);
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 777, true)
                }));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_DoesNotOfferServiceGroupCandidates()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out _);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("Service Group Candidate"));
                Assert.That(component.Markup, Does.Contain("Service A"));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_DoesNotOfferMappedOrPortBoundServices()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out _);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("Mapped Service"));
                Assert.That(component.Markup, Does.Not.Contain("Port Service"));
                Assert.That(component.Markup, Does.Contain("Service A"));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_AllowsDeselectingSelectedService()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out _);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-outline-primary"), Is.Not.Empty));

            component.FindAll("button.btn-outline-primary")[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Has.Count.EqualTo(1)));
            var successButtons = component.FindAll("button.btn-success");
            successButtons[successButtons.Count - 1].Click();

            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Is.Empty));
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_RejectsMixedTechnicalDefinitionSelection()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            string? errorMessage = null;
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, _, message, _) =>
            {
                errorMessage = exception?.Message ?? message;
            }));
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("input.form-control.form-control-sm")[0].Change("Custom Service");
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.FindAll("button.btn-outline-primary")[^1].Click();
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(errorMessage, Is.EqualTo("Selected services must share the same protocol and port range"));
                Assert.That(apiConnection.InsertedServiceObject, Is.Null);
                Assert.That(apiConnection.MappingCalls, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.upsertFlowSvcObjectMapping));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_ShowsNameMissingError()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            string? errorMessage = null;
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, _, message, _) =>
            {
                errorMessage = exception?.Message ?? message;
            }));
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(errorMessage, Is.EqualTo("Please enter a name for the custom flow object"));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.upsertFlowSvcObjectMapping));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_ShowsNoServiceSelectedError()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            string? errorMessage = null;
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, _, message, _) =>
            {
                errorMessage = exception?.Message ?? message;
            }));
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("input.form-control.form-control-sm")[0].Change("Custom Service");
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(errorMessage, Is.EqualTo("Please select at least one service"));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.upsertFlowSvcObjectMapping));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateCustomObject_AllowsProtocolOnlyService()
        {
            await using BunitContext context = CreateProtocolOnlyServiceCreateContext(out FlowServiceObjectsProtocolOnlyApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            string? errorMessage = null;
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, _, message, _) =>
            {
                errorMessage = exception?.Message ?? message;
            }));
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateServiceButtonKeys), Is.Not.Empty));

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));

            component.FindAll("input.form-control.form-control-sm")[0].Change("Protocol Only");
            component.FindAll("button.btn-outline-primary")[0].Click();
            component.FindAll("button.btn.btn-sm.btn-primary")[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.insertFlowSvcObjects));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowSvcObjectMapping));
                Assert.That(apiConnection.InsertedServiceObject, Is.Not.Null);
                Assert.That(apiConnection.InsertedServiceObject!.Name, Is.EqualTo("Protocol Only"));
                Assert.That(apiConnection.InsertedServiceObject.PortStart, Is.Null);
                Assert.That(apiConnection.InsertedServiceObject.PortEnd, Is.Null);
                Assert.That(apiConnection.InsertedServiceObject.IpProtoId, Is.EqualTo(1));
                Assert.That(apiConnection.InsertedServiceObject.SvcObjHash, Is.Not.Null.And.Length.EqualTo(32));
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 900, true)
                }));
                Assert.That(errorMessage, Is.Null, errorMessage);
            }, TimeSpan.FromSeconds(3));
        }

        [Test]
        public async Task FlowServiceObjectsPage_ResolveDuplicateMapping_SendsExpectedMutations()
        {
            await using BunitContext context = CreateDuplicateResolverContext(out FlowServiceObjectsDuplicateResolverApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowSvcObjectMapping));
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 100, false),
                    (12, 100, true)
                }));
                Assert.That(apiConnection.Queries.Count(query => query == FlowQueries.getFlowServiceObjects), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CatalogMappings_MakeLeadingWithoutRemove()
        {
            await using BunitContext context = CreateDuplicateResolverContext(out FlowServiceObjectsDuplicateResolverApiConn apiConnection);
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control[type='text']"), Is.Not.Empty));
            component.FindAll("input.form-control[type='text']")[0].Input("Flow Service");
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMappingsButtonKeys), Is.Not.Empty));
            FindButtons(component, kMappingsButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Has.Count.EqualTo(2)));

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain(userConfig.GetText("U5035")));
                Assert.That(FindButtons(component, kRemoveButtonKeys), Is.Empty);
            });
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> { (12, 100, true) })));
        }

        private static readonly List<string> kRemoveButtonKeys = ["remove"];

        [Test]
        public async Task FlowServiceObjectsPage_CatalogListsAllFlowObjectsWithTheirManagements()
        {
            await using BunitContext context = CreateDuplicateResolverContext(out _);
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain(userConfig.GetText("mapped_in_managements")));
                Assert.That(component.Markup, Does.Contain("1 / 1"));
                Assert.That(component.Find("h3").TextContent, Is.EqualTo(userConfig.GetText("flow_service_objects")));
                List<string> expectedHeaders =
                [
                    userConfig.GetText("service_objects_without_flow"), userConfig.GetText("duplicate_service_objects"),
                    userConfig.GetText("custom_service_objects"), userConfig.GetText("all_flow_service_objects")
                ];
                Assert.That(component.FindAll("h4").Select(header => header.TextContent.Trim()), Is.SupersetOf(expectedHeaders));
                Assert.That(component.Markup, Does.Contain($"{userConfig.GetText("only_coverage_gaps")} (0)"));
                Assert.That(FindButtons(component, kMappingsButtonKeys), Is.Not.Empty);
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_ResolveDuplicateMapping_BackfillsMissingFlowName()
        {
            await using BunitContext context = CreateUnnamedDuplicateResolverContext(out FlowServiceObjectsUnnamedDuplicateResolverApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)>
                {
                    (11, 100, false),
                    (12, 100, true)
                }));
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcObject));
                Assert.That(apiConnection.UpdatedFlowObjectName, Is.EqualTo("Service B"));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_ResolveDuplicateMapping_ExcludesMappedServicesFromCreateDialog()
        {
            await using BunitContext context = CreateDuplicateResolverContext(out FlowServiceObjectsDuplicateResolverApiConn apiConnection);

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn.btn-sm.btn-warning"), Is.Not.Empty));

            component.FindAll("button.btn.btn-sm.btn-warning")[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Is.Not.Empty));
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.upsertFlowSvcObjectMapping));
                Assert.That(apiConnection.MappingCalls, Is.EqualTo(new List<(long ObjectId, long FlowNwobjId, bool ActiveOnMgm)>
                {
                    (11, 100, false),
                    (12, 100, true)
                }));
            });

            FindButtons(component, kCreateServiceButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control.form-control-sm"), Is.Not.Empty));
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-outline-primary"), Is.Empty));
        }

        [Test]
        public async Task FlowServiceGroupsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowServiceGroups> component = RenderPage<SettingsFlowServiceGroups>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Service Group")));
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
        public async Task FlowTimeObjectsPage_RendersWithoutErrors()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<SettingsFlowTimeObjects> component = RenderPage<SettingsFlowTimeObjects>(context);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Flow Time Object")));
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

        /// <summary>
        /// Searches the catalog for the flow group and opens its mappings: two groups of the same management, none of
        /// them leading.
        /// </summary>
        private static void OpenCatalogMappings<TComponent>(IRenderedComponent<TComponent> component, string flowGroupId)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control[type='text']"), Is.Not.Empty));
            component.FindAll("input.form-control[type='text']")[0].Input(flowGroupId);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMappingsButtonKeys), Is.Not.Empty));
            FindButtons(component, kMappingsButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Has.Count.EqualTo(2)));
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

        private static List<IElement> FindZoneGroupRowControls(IRenderedComponent<SettingsFlowGeneral> component)
        {
            IElement patternRow = component.FindAll("table")
                .First(table => table.QuerySelector("input.form-check-input") != null)
                .QuerySelectorAll("tbody tr")[0];
            return [.. patternRow.QuerySelectorAll("select, input, button")];
        }

        private static List<(string Title, string Message, bool IsError)> CaptureUiMessages(SettingsFlowGeneral page)
        {
            List<(string Title, string Message, bool IsError)> uiMessages = [];
            SetMember(page, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)(
                (_, title, message, isError) => uiMessages.Add((title, message, isError))));
            return uiMessages;
        }

        private static List<FlowZoneGroupPattern> GetZoneGroupPatterns(SettingsFlowGeneral page)
        {
            return (List<FlowZoneGroupPattern>)GetMember(page, "zoneGroupPatterns")!;
        }

        private static async Task InvokeZoneGroupMethod(IRenderedComponent<SettingsFlowGeneral> component, string methodName)
        {
            MethodInfo? method = typeof(SettingsFlowGeneral).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing method {methodName}.");
            await component.InvokeAsync(async () =>
            {
                object? invocationResult = method!.Invoke(component.Instance, null);
                if (invocationResult is Task task)
                {
                    await task;
                }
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
        public async Task FlowCatalogPage_BackfillsMissingNameAfterDuplicateSelection(string page)
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);

            switch (page)
            {
                case "network-groups":
                    await ExerciseDuplicateNameBackfill<SettingsFlowNetworkGroups>(context, apiConnection,
                        "flowNwGroups", "BackfillMissingFlowNwGroupName", FlowMutations.updateFlowNwGroup);
                    break;
                case "service-groups":
                    await ExerciseDuplicateNameBackfill<SettingsFlowServiceGroups>(context, apiConnection,
                        "flowSvcGroups", "BackfillMissingFlowSvcGroupName", FlowMutations.updateFlowSvcGroup);
                    break;
                case "time-objects":
                    await ExerciseDuplicateNameBackfill<SettingsFlowTimeObjects>(context, apiConnection,
                        "flowTimeObjects", "BackfillMissingFlowTimeObjectName", FlowMutations.updateFlowTimeObject);
                    break;
            }
        }

        private static async Task ExerciseDuplicateNameBackfill<TComponent>(BunitContext context, FlowSettingsPagesTestApiConn apiConnection,
            string catalogField, string backfillMethod, string updateMutation)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            IRenderedComponent<TComponent> component = RenderPage<TComponent>(context);
            object duplicateGroup = ((System.Collections.IEnumerable)GetMember(component.Instance, "duplicateGroups")!).Cast<object>().First();
            object original = ((System.Collections.IEnumerable)GetMember(component.Instance, catalogField)!).Cast<object>().First();
            object unnamed = Activator.CreateInstance(original.GetType())!;
            original.GetType().GetProperty("Id")!.SetValue(unnamed, original.GetType().GetProperty("Id")!.GetValue(original));
            original.GetType().GetProperty("Name")!.SetValue(unnamed, "");
            object catalog = Activator.CreateInstance(GetMember(component.Instance, catalogField)!.GetType())!;
            ((System.Collections.IList)catalog).Add(unnamed);
            SetMember(component.Instance, catalogField, catalog);

            await InvokePageMethod(component, backfillMethod, "Candidate name");
            Assert.That(apiConnection.Queries, Does.Not.Contain(updateMutation));
            await InvokePageMethod(component, "OpenDuplicateResolver", duplicateGroup);
            component.Render();
            await InvokePageMethod(component, backfillMethod, "Candidate name");

            Assert.That(apiConnection.Queries, Does.Contain(updateMutation));
            object updated = ((System.Collections.IEnumerable)GetMember(component.Instance, catalogField)!).Cast<object>().First();
            Assert.That(updated.GetType().GetProperty("Name")!.GetValue(updated), Is.EqualTo("Candidate name"));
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
            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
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
            Assert.That(apiConnection.UpdatedFlowObjectNames, Is.EquivalentTo(expected));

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

            await InvokePageMethod(component, "MoveNamingManagement", ranking[1], -1);
            Assert.That(ranking[0].Id, Is.EqualTo(20));
            await InvokePageMethod(component, "MoveNamingManagement", ranking[0], -1);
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
        public async Task FlowNetworkObjectsPage_EditingVisibilityAndCustomCreation_PersistChanges()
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
            await InvokePageMethod(component, "SaveCustomObject");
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
        public async Task FlowNetworkObjectsPage_DuplicateSelection_BackfillsNameAndReportsMappingFailure()
        {
            await using BunitContext context = CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection);
            IRenderedComponent<SettingsFlowNetworkObjects> component = RenderPage<SettingsFlowNetworkObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));
            object duplicateGroup = ((System.Collections.IEnumerable)GetMember(component.Instance, "duplicateGroups")!).Cast<object>().First();
            NetworkObject candidate = ((List<NetworkObject>)GetMember(duplicateGroup, "Objects")!)[0];

            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.upsertFlowNwObjectMapping));
            await InvokePageMethod(component, "BackfillMissingFlowNwObjectName", "Selected network name");
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowMutations.updateFlowNwObject));

            SetMember(component.Instance, "flowNwObjects", new List<FlowNwObject> { new() { Id = 100, Name = "" } });
            await InvokePageMethod(component, "OpenDuplicateResolver", duplicateGroup);
            component.Render();
            await InvokePageMethod(component, "BackfillMissingFlowNwObjectName", "Selected network name");
            Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowNwObject));
            Assert.That(((List<FlowNwObject>)GetMember(component.Instance, "flowNwObjects")!)[0].Name,
                Is.EqualTo("Selected network name"));

            apiConnection.FailingQuery = FlowMutations.upsertFlowNwObjectMapping;
            await InvokePageMethod(component, "ResolveDuplicateMapping", candidate);
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));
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

            Assert.That(apiConnection.Queries, Is.All.EqualTo(FlowQueries.getFlowSyncSkipCauses));
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
        }

        [Test]
        public async Task FlowServiceObjectsPage_CustomDialogSearchAndFailedRequests_AreHandled()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);
            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            await InvokePageMethod(component, "OpenCreateCustomObject");
            object selection = ((System.Collections.IEnumerable)GetMember(component.Instance, "customServiceObjectSelections")!).Cast<object>().First();
            SetMember(selection, "SearchText", "Service A");
            component.Render();
            Assert.That(((List<NetworkService>)selection.GetType().GetMethod("GetFilteredCandidates")!.Invoke(selection, null)!), Has.Count.EqualTo(1));
            await InvokePageMethod(component, "ClearCustomServiceSearch", selection);
            Assert.That(GetMember(selection, "SearchText"), Is.EqualTo(""));

            NetworkService candidate = ((List<NetworkService>)GetMember(selection, "Candidates")!)[0];
            await InvokePageMethod(component, "SelectCustomService", selection, candidate);
            ((FlowSvcObject)GetMember(component.Instance, "NewCustomFlowSvcObject")!).Name = "Failed custom service";
            apiConnection.FailingQuery = FlowQueries.insertFlowSvcObjects;
            await InvokePageMethod(component, "SaveCustomObject");
            Assert.That(messages[^1].Message, Does.Contain("Simulated failure"));
            Assert.That(GetMember(component.Instance, "workInProgress"), Is.False);
            await InvokePageMethod(component, "CloseCreateCustomObject");
            Assert.That(GetMember(component.Instance, "CreateCustomObjectMode"), Is.False);

            SetMember(component.Instance, "selectableManagements", new List<Management>());
            SetMember(component.Instance, "customServiceManagements", new List<Management>());
            SetMember(component.Instance, "namingServiceManagements", new List<Management>());
            await InvokePageMethod(component, "LoadServiceManagements", false);
            Assert.That(GetMember(component.Instance, "customServiceManagements"), Is.Empty);
            SetMember(component.Instance, "selectableManagements", new List<Management> { new() { Id = 10 } });
            apiConnection.FailingQuery = FlowQueries.getFlowCustomServiceCandidates;
            await InvokePageMethod(component, "OpenCreateCustomObject");
            Assert.That(messages[^1].IsError, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task FlowServiceObjectsPage_CustomObjectRejectsIncompleteTechnicalDefinition(bool hasProtocol)
        {
            NetworkService candidate = new()
            {
                Id = 11,
                Name = "Incomplete service",
                Uid = "incomplete-service",
                ProtoId = hasProtocol ? 6 : null,
                DestinationPort = null,
                DestinationPortEnd = hasProtocol ? 443 : null,
                Type = new NetworkServiceType { Name = ServiceType.SimpleService }
            };
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection,
                customServiceCandidate: candidate);
            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            List<(string Title, string Message, bool IsError)> messages = [];
            SetMember(component.Instance, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, isError) =>
                messages.Add((title, exception?.Message ?? message, isError))));

            await InvokePageMethod(component, "OpenCreateCustomObject");
            object selection = ((System.Collections.IEnumerable)GetMember(component.Instance, "customServiceObjectSelections")!).Cast<object>().First();
            await InvokePageMethod(component, "SelectCustomService", selection, candidate);
            ((FlowSvcObject)GetMember(component.Instance, "NewCustomFlowSvcObject")!).Name = "Incomplete service";
            await InvokePageMethod(component, "SaveCustomObject");

            Assert.That(messages[^1].Message, Is.EqualTo(new SimulatedUserConfig().GetText("E5123")));
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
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

        private static BunitContext CreateContext()
        {
            return CreateContext(out _);
        }

        private static BunitContext CreateContext(out FlowSettingsPagesTestApiConn apiConnection, string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowSettingsPagesTestApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [role] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(role));
            return context;
        }

        private static List<NetworkObject> GetFilteredCandidates(object selection, MethodInfo filteredCandidatesMethod)
        {
            return ((System.Collections.IEnumerable)filteredCandidatesMethod.Invoke(selection, null)!)
                .Cast<NetworkObject>()
                .ToList();
        }

        private static BunitContext CreateCustomServiceCreateContext(
            out FlowServiceObjectsCustomCreateApiConn apiConnection,
            FlowSvcObject? existingFlowSvcObject = null,
            NetworkService? customServiceCandidate = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsCustomCreateApiConn(existingFlowSvcObject, customServiceCandidate);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateProtocolOnlyServiceCreateContext(out FlowServiceObjectsProtocolOnlyApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsProtocolOnlyApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateCustomServiceReuseContext(out FlowServiceObjectsCustomCreateApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsCustomCreateApiConn(
                existingFlowSvcObject: new FlowSvcObject
                {
                    Id = 777,
                    Name = "Existing HTTP Service",
                    PortStart = 80,
                    PortEnd = 80,
                    ProtoId = 6,
                    Hash = FlowHashGenerator.GenerateSvcObjectHash(6, 80, 80),
                    State = FlowState.Implemented,
                    ShowInRequestModule = true
                });
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateDuplicateResolverContext(out FlowServiceObjectsDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateUnnamedDuplicateResolverContext(out FlowServiceObjectsUnnamedDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsUnnamedDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            apiConnection = new FlowNetworkObjectsDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection, string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            apiConnection = new FlowNetworkObjectsNamingApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [role] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(role));
            return context;
        }

        private static IRenderedComponent<TComponent> RenderPage<TComponent>(BunitContext context)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<TComponent>())
                .FindComponent<TComponent>();
        }

        private static object? GetMember(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return property.GetValue(instance);
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, $"Missing member {memberName}.");
            return field!.GetValue(instance);
        }

        private static void SetMember(object instance, string memberName, object? value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingFieldException(type.FullName, memberName);
        }

        private sealed class FlowSettingsPagesAuthStateProvider(params string[] roles) : AuthenticationStateProvider
        {
            private readonly ClaimsPrincipal principal = new(new ClaimsIdentity(
                Array.ConvertAll(roles, role => new Claim(ClaimTypes.Role, role)),
                authenticationType: "Test",
                nameType: ClaimTypes.Name,
                roleType: ClaimTypes.Role));

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(new AuthenticationState(principal));
            }
        }
    }

    internal sealed class FlowNetworkObjectsNamingApiConn : SimulatedApiConnection
    {
        public List<string> Queries { get; } = [];
        public List<string> UpdatedFlowObjectNames { get; } = [];
        public List<string> FailedQueries { get; } = [];
        public int CustomObjectCandidateQueryCount { get; private set; }
        public int? BatchAffectedRowsOverride { get; set; }
        public string? FailingQuery { get; set; }
        public bool ReturnEmptyInsertResult { get; set; }

        private readonly FlowNwObject flowNwObject = new()
        {
            Id = 100,
            Name = "",
            IpStart = "192.0.2.10/32",
            IpEnd = "192.0.2.20/32",
            Hash = "hash-100",
            State = FlowState.Requested,
            ShowInRequestModule = false,
            Objects = []
        };

        private readonly Management localManagement = new()
        {
            Id = 10,
            Name = "A Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 1,
                    Name = "",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "local-1",
                    Active = true,
                    FlowNetworkObjectId = null,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                },
                new NetworkObject
                {
                    Id = 3,
                    Name = "Second Local Object",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "local-2",
                    Active = true,
                    FlowNetworkObjectId = null,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                }
            ]
        };

        private readonly Management globalManagement = new()
        {
            Id = 20,
            Name = "Global Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 2,
                    Name = "Global Object Name",
                    IP = "",
                    IpEnd = "",
                    Uid = "global-1",
                    Active = true,
                    FlowNetworkObjectId = 100,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                FailedQueries.Add(query);
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [localManagement, globalManagement]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    localManagement,
                    globalManagement
                });
            }
            if (query == FlowQueries.getFlowNwObjectCatalog)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject> { flowNwObject });
            }
            if (query == FlowQueries.getFlowAddressGroups)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwGroup>());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject>());
            }
            if (query == FlowQueries.getFlowServiceGroups)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcGroup>());
            }
            if (query == FlowQueries.getFlowTimeObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowTimeObject>());
            }
            if (query == FlowQueries.getFlowCustomObjectCandidates)
            {
                CustomObjectCandidateQueryCount++;
                return Task.FromResult((QueryResponseType)(object)new List<Management> { localManagement });
            }
            if (query == FlowQueries.getFlowCustomObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    localManagement,
                    globalManagement
                });
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomTimeObjectCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomTimeObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowMutations.updateFlowNwObject)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = GetAnonymousProperty<string>(variables, "name"),
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule"),
                    State = FlowState.Requested
                });
            }
            if (query == FlowMutations.updateFlowNwObjectVisibility)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = flowNwObject.Name,
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule"),
                    State = flowNwObject.State
                });
            }
            if (query == FlowMutations.insertFlowNwObject)
            {
                FlowNwObjectInsertResult result = new();
                if (!ReturnEmptyInsertResult)
                {
                    result.Returning.Add(new FlowNwObject
                    {
                        Id = 900,
                        Name = GetAnonymousProperty<string>(variables, "name"),
                        ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule")
                    });
                }
                return Task.FromResult((QueryResponseType)(object)result);
            }
            if (query == FlowMutations.upsertFlowNwObjectMapping)
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 1 ? "" : "Second Local Object",
                    Uid = $"local-{objectId}",
                    FlowNetworkObjectId = GetAnonymousProperty<long>(variables, "flowNwobjId"),
                    FlowActive = GetAnonymousProperty<bool>(variables, "activeOnMgm"),
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                });
            }
            if ((query == FlowMutations.updateFlowNwObjects || query == FlowMutations.updateFlowNwGroups ||
                query == FlowMutations.updateFlowSvcObjects || query == FlowMutations.updateFlowSvcGroups ||
                query == FlowMutations.updateFlowTimeObjects) && typeof(QueryResponseType) == typeof(List<MutationResult>))
            {
                List<object> updates = GetAnonymousProperty<List<object>>(variables, "updates");
                foreach (object update in updates)
                {
                    object setObject = update.GetType().GetProperty("_set", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(update)
                        ?? throw new InvalidOperationException("Missing _set payload.");
                    string name = (string)(setObject.GetType().GetProperty("name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(setObject)
                        ?? throw new InvalidOperationException("Missing name payload."));
                    UpdatedFlowObjectNames.Add(name);
                }

                return Task.FromResult((QueryResponseType)(object)new List<MutationResult>
                {
                    new()
                    {
                        AffectedRows = BatchAffectedRowsOverride ?? updates.Count
                    }
                });
            }
            if (query == ConfigQueries.upsertConfigItems)
            {
                return Task.FromResult((QueryResponseType)(object)new object());
            }
            if (query == FlowMutations.resetFlowDB)
            {
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowSettingsPagesTestApiConn : SimulatedApiConnection
    {
        private static readonly FlowSvcObject kFlowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private static readonly FlowSvcGroup kFlowSvcGroup = new()
        {
            Id = 200,
            Name = "Flow Service Group",
            State = FlowState.Requested,
            ShowInRequestModule = true,
            SvcGroupMembers =
            [
                new FlowSvcGroupMember
                {
                    SvcObject = new FlowSvcObject
                    {
                        Id = 100,
                        PortStart = 80,
                        PortEnd = 80,
                        ProtoId = 6
                    }
                }
            ]
        };

        private static readonly FlowNwGroup kFlowNwGroup = new()
        {
            Id = 300,
            Name = "Flow Network Group",
            State = FlowState.Requested,
            ShowInRequestModule = true,
            NwGroupMembers =
            [
                new FlowNwGroupMember
                {
                    NwObject = new FlowNwObject
                    {
                        Id = 301,
                        IpStart = "10.0.0.1",
                        IpEnd = "10.0.0.1"
                    }
                },
                new FlowNwGroupMember
                {
                    NwObject = new FlowNwObject
                    {
                        Id = 302,
                        IpStart = "10.0.0.2",
                        IpEnd = "10.0.0.2"
                    }
                }
            ]
        };

        private static readonly FlowTimeObject kFlowTimeObject = new()
        {
            Id = 400,
            Name = "Flow Time Object",
            StartTime = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
            EndTime = new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc),
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private static readonly Management kManagement = new()
        {
            Id = 10,
            Name = "Management"
        };

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcgrpId, bool ActiveOnMgm)> ServiceGroupMappingCalls { get; } = [];
        public List<(long ObjectId, long FlowNwgrpId, bool ActiveOnMgm)> NetworkGroupMappingCalls { get; } = [];
        public List<(long TimeObjectId, long FlowTimeobjId, bool ActiveOnMgm)> TimeObjectMappingCalls { get; } = [];
        public string? FailingQuery { get; set; }
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public List<FlowSyncRequest> Requests { get; set; } = [];
        public List<FlowSyncStatus> Statuses { get; set; } = [];
        public List<string> FlowSyncRequestMutations { get; } = [];
        public List<string> InsertedTimeObjectNames { get; } = [];

        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        private static readonly Management kServiceManagement = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowServiceGroupId = 200,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowServiceGroupId = 200,
                    FlowActive = false
                }
            ]
        };

        private static readonly Management kNetworkManagement = new()
        {
            Id = 10,
            Name = "Management",
            Objects =
            [
                new()
                {
                    Id = 21,
                    Name = "Object A",
                    Uid = "obj-a",
                    IP = "10.0.0.1/32",
                    FlowNetworkGroupId = 300,
                    FlowActive = false
                },
                new()
                {
                    Id = 22,
                    Name = "Object B",
                    Uid = "obj-b",
                    IP = "10.0.0.2/32",
                    FlowNetworkGroupId = 300,
                    FlowActive = false
                }
            ]
        };

        private static readonly Management kTimeManagement = new()
        {
            Id = 10,
            Name = "Management",
            TimeObjects =
            [
                new()
                {
                    Id = 31,
                    Name = "Time A",
                    Uid = "time-a",
                    StartTime = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
                    EndTime = new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = 400,
                    FlowActive = false
                },
                new()
                {
                    Id = 32,
                    Name = "Time B",
                    Uid = "time-b",
                    StartTime = new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc),
                    EndTime = new DateTime(2026, 5, 1, 19, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = 400,
                    FlowActive = false
                },
                new()
                {
                    Id = 33,
                    Name = "Recurring",
                    Uid = "time-recurring",
                    FlowTimeObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [kServiceManagement, kNetworkManagement, kTimeManagement]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                if (query == FlowMutations.setFlowSvcGroupLeading)
                {
                    ServiceGroupMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                else if (query == FlowMutations.setFlowNwGroupLeading)
                {
                    NetworkGroupMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                else
                {
                    TimeObjectMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                return Task.FromResult((QueryResponseType)new object());
            }

            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }

            if (query == FlowMutations.updateFlowNwGroup || query == FlowMutations.updateFlowSvcGroup ||
                query == FlowMutations.updateFlowTimeObject || query == FlowMutations.updateFlowSvcObject ||
                query == FlowMutations.updateFlowNwObject)
            {
                object updated = Activator.CreateInstance<QueryResponseType>()!;
                PropertyInfo? idProperty = typeof(QueryResponseType).GetProperty("Id");
                string idKey = query == FlowMutations.updateFlowNwGroup ? "nwgroupId" :
                    query == FlowMutations.updateFlowSvcGroup ? "svcgroupId" :
                    query == FlowMutations.updateFlowTimeObject ? "timeobjId" :
                    query == FlowMutations.updateFlowSvcObject ? "svcobjId" : "nwobjId";
                idProperty?.SetValue(updated, GetAnonymousProperty<long>(variables, idKey));
                typeof(QueryResponseType).GetProperty("Name")?.SetValue(updated, GetAnonymousProperty<string>(variables, "name"));
                typeof(QueryResponseType).GetProperty("ShowInRequestModule")?.SetValue(updated, GetAnonymousProperty<bool>(variables, "showInRequestModule"));
                return Task.FromResult((QueryResponseType)updated);
            }

            if (query == FlowMutations.upsertFlowSvcGroupMapping)
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcgrpId = GetAnonymousProperty<long>(variables, "flowSvcgrpId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                ServiceGroupMappingCalls.Add((serviceId, flowSvcgrpId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkService))
                {
                    // the catalog mappings do not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    Active = true,
                    Removed = null,
                    FlowServiceGroupId = flowSvcgrpId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowMutations.upsertFlowNwGroupMapping)
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                long flowNwgrpId = GetAnonymousProperty<long>(variables, "flowNwgrpId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                NetworkGroupMappingCalls.Add((objectId, flowNwgrpId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkObject))
                {
                    // the catalog mappings do not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 21 ? "Object A" : "Object B",
                    Uid = objectId == 21 ? "obj-a" : "obj-b",
                    IP = objectId == 21 ? "10.0.0.1/32" : "10.0.0.2/32",
                    IpEnd = "",
                    Active = true,
                    Removed = null,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkGroupId = flowNwgrpId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowMutations.upsertFlowTimeObjectMapping && typeof(QueryResponseType) == typeof(TimeObject))
            {
                long timeObjectId = GetAnonymousProperty<long>(variables, "timeObjId");
                long flowTimeobjId = GetAnonymousProperty<long>(variables, "flowTimeobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                TimeObjectMappingCalls.Add((timeObjectId, flowTimeobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new TimeObject
                {
                    Id = timeObjectId,
                    Name = timeObjectId == 31 ? "Time A" : "Time B",
                    Uid = timeObjectId == 31 ? "time-a" : "time-b",
                    StartTime = timeObjectId == 31
                        ? new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc)
                        : new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc),
                    EndTime = timeObjectId == 31
                        ? new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc)
                        : new DateTime(2026, 5, 1, 19, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = flowTimeobjId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowSyncRequests)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncRequest>(Requests));
            }
            if (query == FlowQueries.getFlowSyncStatus)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncStatus>(Statuses));
            }
            if (query == FlowMutations.requestFlowSync || query == FlowMutations.requestFlowSyncNow)
            {
                FlowSyncRequestMutations.Add(query);
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }
            if (query == FlowQueries.insertFlowTimeObjects)
            {
                object insertedObject = ((System.Collections.IEnumerable)GetAnonymousProperty<object>(variables, "objects")).Cast<object>().Single();
                InsertedTimeObjectNames.Add(GetAnonymousProperty<string>(insertedObject, "name"));
                return Task.FromResult((QueryResponseType)(object)new FlowTimeObjectInsertResult { Returning = [new FlowTimeObject { Id = 500 }] });
            }

            object result = query switch
            {
                string q when q == FlowQueries.getFlowServiceObjects => new List<FlowSvcObject> { kFlowSvcObject },
                string q when q == FlowQueries.getFlowServiceGroups => new List<FlowSvcGroup> { kFlowSvcGroup },
                string q when q == FlowQueries.getFlowAddressGroups => new List<FlowNwGroup> { kFlowNwGroup },
                string q when q == FlowQueries.getFlowTimeObjects => new List<FlowTimeObject> { kFlowTimeObject },
                string q when q == StmQueries.getIpProtocols => new List<IpProtocol>(kIpProtocols),
                string q when q == FlowQueries.getFlowSelectableManagements => new List<Management> { kManagement },
                string q when q == FlowQueries.getFlowCustomServiceCandidates || q == FlowQueries.getFlowCustomServiceNamingCandidates => new List<Management> { kServiceManagement },
                string q when q == FlowQueries.getFlowCustomObjectCandidates || q == FlowQueries.getFlowCustomObjectNamingCandidates => new List<Management> { kNetworkManagement },
                string q when q == FlowQueries.getFlowCustomTimeObjectCandidates || q == FlowQueries.getFlowCustomTimeObjectNamingCandidates => new List<Management> { kTimeManagement },
                _ => throw new InvalidOperationException($"Unexpected query: {query}")
            };

            return Task.FromResult((QueryResponseType)result);
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsCustomCreateApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public string? FailingQuery { get; set; }
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public List<long> RemovedMappingServiceIds { get; } = [];
        public List<int> DependentManagementIds { get; set; } = [];
        public List<int> RequestedSyncManagementIds { get; } = [];
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public List<FlowSyncRequest> Requests { get; set; } = [];
        public List<FlowSyncStatus> Statuses { get; set; } = [];
        public List<string> FlowSyncRequestMutations { get; } = [];

        private readonly FlowSvcObject flowSvcObject;

        private readonly Management managementOne = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 6,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service Group Candidate",
                    Uid = "svc-group",
                    Type = new NetworkServiceType { Name = ServiceType.Group },
                    FlowServiceGroupId = null,
                    FlowActive = false
                },
                new()
                {
                    Id = 13,
                    Name = "Mapped Service",
                    Uid = "svc-mapped",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 6,
                    FlowServiceObjectId = 123,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                },
                new()
                {
                    Id = 14,
                    Name = "Port Service",
                    Uid = "svc-port",
                    DestinationPort = 8080,
                    DestinationPortEnd = 8080,
                    ProtoId = 6,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                }
            ]
        };

        private readonly Management managementTwo = new()
        {
            Id = 20,
            Name = "Management 2",
            Services =
            [
                new()
                {
                    Id = 21,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 17,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                }
            ]
        };

        public FlowServiceObjectsCustomCreateApiConn(
            FlowSvcObject? existingFlowSvcObject = null,
            NetworkService? customServiceCandidate = null)
        {
            flowSvcObject = existingFlowSvcObject ?? new FlowSvcObject
            {
                Id = 100,
                Name = "Flow Service Object",
                PortStart = 8080,
                PortEnd = 8080,
                ProtoId = 6,
                Hash = FlowHashGenerator.GenerateSvcObjectHash(6, 8080, 8080),
                State = FlowState.Requested,
                ShowInRequestModule = true
            };
            if (customServiceCandidate != null)
            {
                managementOne.Services[0] = customServiceCandidate;
            }
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [managementOne, managementTwo]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    new() { Id = 10, Name = "Management" },
                    new() { Id = 20, Name = "Management 2" }
                });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { managementOne, managementTwo });
            }
            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowSyncRequests)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncRequest>(Requests));
            }
            if (query == FlowQueries.getFlowSyncStatus)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncStatus>(Statuses));
            }
            if (query == FlowMutations.requestFlowSync || query == FlowMutations.requestFlowSyncNow)
            {
                FlowSyncRequestMutations.Add(query);
                IEnumerable<object> requests = (IEnumerable<object>)GetAnonymousProperty<object>(variables, "requests");
                RequestedSyncManagementIds.AddRange(requests.Select(request => GetAnonymousProperty<int>(request, "mgm_id")));
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }
            if (query == FlowQueries.getFlowSvcObjectMappingDependents)
            {
                return Task.FromResult((QueryResponseType)(object)DependentManagementIds.Select(id => new Management { Id = id }).ToList());
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.removeFlowSvcObjectMapping)
            {
                RemovedMappingServiceIds.Add(GetAnonymousProperty<long>(variables, "svcId"));
                return Task.FromResult((QueryResponseType)(object)new NetworkService());
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && (typeof(QueryResponseType) == typeof(NetworkService) || typeof(QueryResponseType) == typeof(object)))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = serviceId == 11 ? 6 : 17,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
                    FlowActive = activeOnMgm
                });
            }
            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsProtocolOnlyApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Protocol Only Service",
                    Uid = "svc-proto-only",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 1,
                    FlowServiceObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && typeof(QueryResponseType) == typeof(NetworkService))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = "Protocol Only Service",
                    Uid = "svc-proto-only",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
                    FlowActive = activeOnMgm
                });
            }
            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsDuplicateResolverApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping)
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkService))
                {
                    // the mapping service of the custom objects and the catalog does not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
                    FlowActive = activeOnMgm
                });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsUnnamedDuplicateResolverApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public string? UpdatedFlowObjectName { get; private set; }

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && typeof(QueryResponseType) == typeof(NetworkService))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
                    FlowActive = activeOnMgm
                });
            }
            if (query == FlowMutations.updateFlowSvcObject && typeof(QueryResponseType) == typeof(FlowSvcObject))
            {
                UpdatedFlowObjectName = GetAnonymousProperty<string>(variables, "name");
                flowSvcObject.Name = UpdatedFlowObjectName;
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObject
                {
                    Id = flowSvcObject.Id,
                    Name = flowSvcObject.Name,
                    PortStart = flowSvcObject.PortStart,
                    PortEnd = flowSvcObject.PortEnd,
                    ProtoId = flowSvcObject.ProtoId,
                    Hash = flowSvcObject.Hash,
                    State = flowSvcObject.State,
                    RemovedDate = flowSvcObject.RemovedDate,
                    ShowInRequestModule = flowSvcObject.ShowInRequestModule
                });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowNetworkObjectsDuplicateResolverApiConn : SimulatedApiConnection
    {
        public List<string> Queries { get; } = [];
        public List<(long ObjectId, long FlowNwobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public string? FailingQuery { get; set; }
        private readonly Management customObjectManagement;

        private readonly FlowNwObject flowNwObject = new()
        {
            Id = 100,
            Name = "Flow Object",
            IpStart = null,
            IpEnd = null,
            Hash = "hash-100",
            State = FlowState.Implemented,
            ShowInRequestModule = false
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 11,
                    Name = "Object A",
                    IP = "",
                    IpEnd = "",
                    Uid = "obj-a",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = 100,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 12,
                    Name = "Object B",
                    IP = "",
                    IpEnd = "",
                    Uid = "obj-b",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = 100,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 13,
                    Name = "Object C",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "obj-c",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 14,
                    Name = "Object D",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "obj-d",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 15,
                    Name = "Group Candidate",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "group-candidate",
                    Active = true,
                    Type = new NetworkObjectType { Id = 2, Name = ObjectType.Group },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 16,
                    Name = "Technical Candidate",
                    IP = "192.0.2.16",
                    IpEnd = "",
                    Uid = "technical-candidate",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public FlowNetworkObjectsDuplicateResolverApiConn()
        {
            customObjectManagement = new Management
            {
                Id = management.Id,
                Name = management.Name,
                Objects = management.Objects.Where(nwObject => nwObject.FlowNetworkObjectId == null).ToArray()
            };
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [customObjectManagement, management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowMutations.updateFlowNwObject)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = GetAnonymousProperty<string>(variables, "name"),
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule")
                });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == FlowQueries.getFlowNwObjectCatalog)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject> { flowNwObject });
            }
            if (query == FlowQueries.getFlowCustomObjectCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { customObjectManagement });
            }
            if (query == FlowQueries.getFlowCustomObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowMutations.upsertFlowNwObjectMapping && typeof(QueryResponseType) == typeof(NetworkObject))
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                long flowNwobjId = GetAnonymousProperty<long>(variables, "flowNwobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((objectId, flowNwobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 11 ? "Object A" : "Object B",
                    IP = "",
                    IpEnd = "",
                    Uid = objectId == 11 ? "obj-a" : "obj-b",
                    Active = true,
                    Removed = null,
                    FlowNetworkObjectId = flowNwobjId,
                    FlowActive = activeOnMgm
                });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }
}
