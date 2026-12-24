using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Linq;

namespace FWO.Test
{
    internal partial class UiFlowSettingsPagesTest
    {
        [Test]
        public async Task FlowServiceObjectsPage_CreateForSkipCause_ShowsSelectedServiceFirstAndOnlyItsProtocol()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);
            apiConnection.AddServicesBeforeFirstManagementServices(Enumerable.Range(1, 6).Select(index => new NetworkService
            {
                Id = 40 + index,
                Name = $"Other {index}",
                Uid = $"svc-other-{index}",
                ProtoId = 6,
                Type = new NetworkServiceType { Name = ServiceType.SimpleService }
            }));
            apiConnection.SkipCauses = [CreateServiceSkipCause()];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNewButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNewButtonKeys)[0].Click();

            component.WaitForAssertion(() =>
            {
                Assert.That(component.FindAll("tr.table-warning").Select(row => row.TextContent), Has.One.Contains("svc-a"));
                Assert.That(component.Markup, Does.Not.Contain("svc-b"));
                Assert.That(component.Markup, Does.Contain("Protocol filter:"));
                Assert.That(component.FindAll("span.badge").Select(badge => badge.TextContent), Does.Contain("Source object"));
            });
        }

        [Test]
        public async Task FlowServiceObjectsPage_CreateForSkipCause_KeepsTheSourceServiceSelected()
        {
            await using BunitContext context = CreateCustomServiceCreateContext(out FlowServiceObjectsCustomCreateApiConn apiConnection);
            apiConnection.SkipCauses = [CreateServiceSkipCause()];

            IRenderedComponent<SettingsFlowServiceObjects> component = RenderPage<SettingsFlowServiceObjects>(context);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kCreateNewButtonKeys), Is.Not.Empty));
            FindButtons(component, kCreateNewButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("tr.table-warning"), Has.Count.EqualTo(1)));

            IElement sourceButton = component.FindAll("tr.table-warning button")[0];
            Assert.That(sourceButton.HasAttribute("disabled"), Is.True);
            sourceButton.Click();
            Assert.That(component.FindAll("tr.table-warning").Select(row => row.TextContent), Has.One.Contains("svc-a"));
        }

        public static async Task FlowServiceObjectsPage_CustomDialogSearchAndFailedRequests_AreHandled()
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
            FlowCustomObjectSelection<NetworkService> selection =
                ((List<FlowCustomObjectSelection<NetworkService>>)GetMember(component.Instance, "customServiceObjectSelections")!).First();
            selection.Toggle(candidate);
            ((FlowSvcObject)GetMember(component.Instance, "NewCustomFlowSvcObject")!).Name = "Incomplete service";
            await InvokePageMethod(component, "SaveCustomObject");

            Assert.That(messages[^1].Message, Is.EqualTo(new SimulatedUserConfig().GetText("E5123")));
            Assert.That(apiConnection.Queries, Does.Not.Contain(FlowQueries.insertFlowSvcObjects));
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
                Assert.That(apiConnection.Queries, Does.Contain(FlowMutations.updateFlowSvcObjects));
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

    }
}

