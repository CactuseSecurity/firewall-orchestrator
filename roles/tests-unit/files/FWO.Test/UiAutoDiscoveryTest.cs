using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Shared;
using NUnit.Framework;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests the action analysis and change execution of the autodiscovery dialog.
    /// </summary>
    [TestFixture]
    internal class UiAutoDiscoveryTest
    {
        private sealed class AutoDiscoveryApi : SimulatedApiConnection
        {
            public List<Management> Managements { get; set; } = [];
            public Alert? AlertToReturn { get; set; }
            public int UpdatedId { get; set; }
            public List<string> Queries { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                object? result = null;
                if (query == DeviceQueries.getManagementsDetails)
                {
                    result = Managements;
                }
                else if (query == MonitorQueries.getAlertById)
                {
                    result = AlertToReturn ?? throw new InvalidOperationException("no alert");
                }
                else if (query == DeviceQueries.changeManagementState || query == DeviceQueries.changeDeviceState)
                {
                    result = new ReturnId { UpdatedId = UpdatedId };
                }
                return Task.FromResult((QueryResponseType)result!);
            }
        }

        private sealed class Harness
        {
            public AutoDiscovery Component { get; } = new();
            public AutoDiscoveryApi Api { get; } = new();
            public SimulatedUserConfig UserConfig { get; } = new();
            public List<(Exception? Exception, string Title, string Message)> Messages { get; } = [];

            public Harness()
            {
                SetMember("apiConnection", (ApiConnection)Api);
                SetMember("userConfig", (UserConfig)UserConfig);
                SetMember("DisplayMessageInUi", (Action<Exception?, string, string, bool>)((ex, title, msg, _) => Messages.Add((ex, title, msg))));
            }

            public void SetMember(string name, object? value) => UiRequestWorkflowTest.SetMember(Component, name, value);

            public T Get<T>(string name)
            {
                Type type = typeof(AutoDiscovery);
                BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
                PropertyInfo? property = type.GetProperty(name, flags);
                object? value = property != null ? property.GetValue(Component) : type.GetField(name, flags)!.GetValue(Component);
                return (T)value!;
            }

            public async Task Call(string method, params object[] args)
            {
                await (Task)UiRequestWorkflowTest.GetPrivateMethod(typeof(AutoDiscovery), method).Invoke(Component, args)!;
            }

            public void CallSync(string method, params object[] args)
            {
                UiRequestWorkflowTest.GetPrivateMethod(typeof(AutoDiscovery), method).Invoke(Component, args);
            }

            public List<Management> Displayed => Get<List<Management>>("managementsToDisplay");
            public List<Management> Existing => Get<List<Management>>("existingManagements");

            public void SetExistingManagements(params Management[] managements) => SetMember("existingManagements", managements.ToList());
            public void SetExistingDevices(params Device[] devices) => SetMember("existingDevices", devices.ToList());
            public void SetActions(params ActionItem[] actions) => SetMember("Actions", actions.ToList());
        }

        private static ActionItem Action(ActionCode code, int number = 1, object? json = null) => new()
        {
            Number = number,
            ActionType = code.ToString(),
            JsonData = json == null ? null : JsonSerializer.Serialize(json)
        };

        private static string ManagementJson(Management management) => JsonSerializer.Serialize(management);

        [Test]
        public async Task AnalyzeActions_AddManagement_DisplaysNewManagementAndFlagsActionId()
        {
            Harness h = new();
            Management newMgmt = new() { Name = "new", ConfigPath = "p" };
            ActionItem action = Action(ActionCode.AddManagement, 5);
            action.JsonData = ManagementJson(newMgmt);
            h.SetActions(action);

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Has.Count.EqualTo(1));
                Assert.That(h.Displayed[0].Name, Is.EqualTo("new"));
                Assert.That(h.Displayed[0].ActionId, Is.EqualTo(5));
                Assert.That(h.Get<bool>("somethingToDo"), Is.True);
                Assert.That(h.Messages, Is.Empty);
            });
        }

        [Test]
        public async Task AnalyzeActions_SingleAlert_SetsHeaderAndAlertId()
        {
            Harness h = new();
            ActionItem action = Action(ActionCode.AddManagement);
            action.AlertId = 42;
            action.JsonData = ManagementJson(new Management { Name = "n" });
            h.SetActions(action);

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Get<long?>("actAlertId"), Is.EqualTo(42));
                Assert.That(h.Get<string>("headerText"), Does.Contain("42").And.Contain(ActionCode.AddManagement.ToString()));
                Assert.That(h.Get<bool>("showAlreadyDoneMessages"), Is.True);
            });
        }

        [Test]
        public async Task AnalyzeActions_AddManagementAlreadyExisting_ShowsAlreadyDoneMessageForSingleAlert()
        {
            Harness h = new();
            Management mgmt = new() { Name = "n", ConfigPath = "p" };
            h.Api.Managements = [new Management { Name = "n", ConfigPath = "p" }];
            ActionItem action = Action(ActionCode.AddManagement);
            action.AlertId = 1;
            action.JsonData = ManagementJson(mgmt);
            h.SetActions(action);

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Is.Empty);
                Assert.That(h.Get<bool>("somethingToDo"), Is.False);
                Assert.That(h.Messages, Has.Count.EqualTo(1));
                Assert.That(h.Messages[0].Message, Is.EqualTo(h.UserConfig.GetText("E7001")));
            });
        }

        [Test]
        public async Task AnalyzeActions_RemovesAllDoneActionsWithoutThrowing()
        {
            Harness h = new();
            ActionItem done1 = Action(ActionCode.WaitForTempLoginFailureToPass, 1);
            ActionItem done2 = Action(ActionCode.WaitForTempLoginFailureToPass, 2);
            ActionItem open = Action(ActionCode.WaitForTempLoginFailureToPass, 3);
            done1.Done = true;
            done2.Done = true;
            h.SetActions(done1, open, done2);

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Component.Actions, Is.EqualTo(new[] { open }));
                Assert.That(h.Messages, Is.Empty);
            });
        }

        [Test]
        public async Task AnalyzeActions_WaitForTempLoginFailure_DisplaysNothing()
        {
            Harness h = new();
            h.SetActions(Action(ActionCode.WaitForTempLoginFailureToPass));

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Is.Empty);
                Assert.That(h.Get<bool>("somethingToDo"), Is.False);
                Assert.That(h.Messages, Is.Empty);
            });
        }

        [TestCase(null)]
        [TestCase("NotAnActionCode")]
        public async Task AnalyzeActions_InvalidActionType_ShowsErrorInsteadOfThrowing(string? actionType)
        {
            Harness h = new();
            h.SetActions(new ActionItem { Number = 1, ActionType = actionType });

            await h.Call("AnalyzeActions");

            Assert.Multiple(() =>
            {
                Assert.That(h.Messages, Has.Count.EqualTo(1));
                Assert.That(h.Messages[0].Exception, Is.Not.Null);
                Assert.That(h.Messages[0].Title, Is.EqualTo(h.UserConfig.GetText("analyze_actions")));
            });
        }

        [Test]
        public async Task AnalyzeAction_MissingJsonData_ShowsError()
        {
            Harness h = new();
            h.SetActions(Action(ActionCode.AddManagement));

            await h.Call("AnalyzeActions");

            Assert.That(h.Messages.Single().Exception, Is.TypeOf<JsonException>());
        }

        [Test]
        public void DeserializeActionData_ReturnsData_AndThrowsForMissingOrNullData()
        {
            MethodInfo method = UiRequestWorkflowTest.GetPrivateMethod(typeof(AutoDiscovery), "DeserializeActionData").MakeGenericMethod(typeof(Device));
            ActionItem valid = new() { JsonData = JsonSerializer.Serialize(new Device { Name = "gw" }) };
            ActionItem missing = new();
            ActionItem nullJson = new() { JsonData = "null" };

            Device device = (Device)method.Invoke(null, [valid, "Gateway"])!;
            TargetInvocationException missingEx = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [missing, "Gateway"]))!;
            TargetInvocationException nullEx = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [nullJson, "Gateway"]))!;

            Assert.Multiple(() =>
            {
                Assert.That(device.Name, Is.EqualTo("gw"));
                Assert.That(missingEx.InnerException, Is.TypeOf<JsonException>());
                Assert.That(missingEx.InnerException!.Message, Does.Contain("Missing Gateway Data"));
                Assert.That(nullEx.InnerException, Is.TypeOf<JsonException>());
            });
        }

        [TestCase(true, 1)]
        [TestCase(false, 0)]
        public void ShowAlreadyDoneMessage_OnlyShowsWhenEnabled(bool enabled, int expectedMessages)
        {
            Harness h = new();
            h.SetMember("showAlreadyDoneMessages", enabled);

            h.CallSync("ShowAlreadyDoneMessage");

            Assert.That(h.Messages, Has.Count.EqualTo(expectedMessages));
        }

        [Test]
        public void AnalyzeReactivateManagement_DisabledManagementIsDisplayed_ActiveOneIsSkipped()
        {
            Harness h = new();
            Management disabled = new() { Id = 1, ImportDisabled = true };
            Management active = new() { Id = 2, ImportDisabled = false };
            h.SetExistingManagements(disabled, active);

            h.CallSync("AnalyzeReactivateManagement", new ActionItem { Number = 7, ManagementId = 1 });
            h.CallSync("AnalyzeReactivateManagement", new ActionItem { Number = 8, ManagementId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Is.EqualTo(new[] { disabled }));
                Assert.That(disabled.ActionId, Is.EqualTo(7));
                Assert.That(disabled.Ignore, Is.False);
            });
        }

        [Test]
        public void AnalyzeReactivateManagement_UnknownManagement_Throws()
        {
            Harness h = new();

            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() =>
                h.CallSync("AnalyzeReactivateManagement", new ActionItem { ManagementId = 99 }))!;

            Assert.That(ex.InnerException, Is.TypeOf<KeyNotFoundException>());
        }

        [Test]
        public void AnalyzeDeleteManagement_MarksForDeleteAndAwaitsDevices()
        {
            Harness h = new();
            Management withDevice = new() { Id = 1, Devices = [new Device { Id = 3 }] };
            Management without = new() { Id = 2 };
            h.SetExistingManagements(withDevice, without);

            h.CallSync("AnalyzeDeleteManagement", new ActionItem { Number = 4, ManagementId = 1, AlertId = 9 });
            h.CallSync("AnalyzeDeleteManagement", new ActionItem { Number = 5, ManagementId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Has.Count.EqualTo(2));
                Assert.That(withDevice.Delete, Is.True);
                Assert.That(withDevice.AwaitDevice, Is.True);
                Assert.That(withDevice.ActionId, Is.EqualTo(4));
                Assert.That(without.Delete, Is.True);
                Assert.That(without.AwaitDevice, Is.False);
                Assert.That(h.Get<string>("refAlertText"), Is.EqualTo(h.UserConfig.GetText("E7003")));
            });
        }

        [Test]
        public void AnalyzeDeleteManagement_AlreadyDeleted_ShowsMessageAndDisplaysNothing()
        {
            Harness h = new();
            h.SetMember("showAlreadyDoneMessages", true);

            h.CallSync("AnalyzeDeleteManagement", new ActionItem { ManagementId = 5 });

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Is.Empty);
                Assert.That(h.Messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_PreviousManagementReceivesGateway()
        {
            Harness h = new();
            Management previous = new() { Id = 1, Name = "prev" };
            h.Displayed.Add(previous);
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 6, new Device { Name = "gw" });

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Device added = previous.Devices.Single();
            Assert.Multiple(() =>
            {
                Assert.That(added.Name, Is.EqualTo("gw"));
                Assert.That(added.AwaitMgmt, Is.True);
                Assert.That(added.Relevant, Is.True);
                Assert.That(added.Delete, Is.False);
                Assert.That(added.ActionId, Is.EqualTo(6));
                Assert.That(h.Api.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_NoPreviousAndNoManagementInAlert_SetsRefAlertText()
        {
            Harness h = new();
            h.Api.AlertToReturn = new Alert { Id = 12, ManagementId = null };
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 1, new Device { Name = "gw" });
            action.RefAlertId = 12;

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Assert.Multiple(() =>
            {
                Assert.That(h.Get<string>("refAlertText"), Is.EqualTo(h.UserConfig.GetText("E7002") + 12));
                Assert.That(h.Displayed, Is.Empty);
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_AlertLookupFails_ShowsErrorAndSetsRefAlertText()
        {
            Harness h = new();
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 1, new Device { Name = "gw" });
            action.RefAlertId = 13;

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Assert.Multiple(() =>
            {
                Assert.That(h.Messages, Has.Count.EqualTo(1));
                Assert.That(h.Get<string>("refAlertText"), Does.StartWith(h.UserConfig.GetText("E7002")));
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_NoRefAlert_SetsRefAlertText()
        {
            Harness h = new();
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 1, new Device { Name = "gw" });

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Assert.Multiple(() =>
            {
                Assert.That(h.Api.Queries, Is.Empty);
                Assert.That(h.Get<string>("refAlertText"), Is.EqualTo(h.UserConfig.GetText("E7004")));
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_AlertReturnsManagement_AddsExistingManagementIgnored()
        {
            Harness h = new();
            Management existing = new() { Id = 7, Name = "ex" };
            h.SetExistingManagements(existing);
            h.Api.AlertToReturn = new Alert { Id = 12, ManagementId = 7 };
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 1, new Device { Name = "gw" });
            action.RefAlertId = 12;

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Assert.Multiple(() =>
            {
                Assert.That(h.Displayed, Is.EqualTo(new[] { existing }));
                Assert.That(existing.Ignore, Is.True);
                Assert.That(existing.Devices.Single().Name, Is.EqualTo("gw"));
                Assert.That(h.Get<string>("refAlertText"), Is.Empty);
            });
        }

        [Test]
        public async Task AnalyzeAddGatewayToNewManagement_AlertManagementUnknown_DisplaysNothing()
        {
            Harness h = new();
            h.Api.AlertToReturn = new Alert { Id = 12, ManagementId = 8 };
            ActionItem action = Action(ActionCode.AddGatewayToNewManagement, 1, new Device { Name = "gw" });
            action.RefAlertId = 12;

            await h.Call("AnalyzeAddGatewayToNewManagement", action);

            Assert.That(h.Displayed, Is.Empty);
        }

        [Test]
        public void AnalyzeAddGatewayToExistingManagement_AddsGatewayToDisplayedOrExistingManagement()
        {
            Harness h = new();
            Management displayed = new() { Id = 1 };
            Management existing = new() { Id = 2 };
            h.Displayed.Add(displayed);
            h.SetExistingManagements(existing);
            h.SetExistingDevices();

            ActionItem toDisplayed = Action(ActionCode.AddGatewayToExistingManagement, 3, new Device { Name = "a" });
            toDisplayed.ManagementId = 1;
            ActionItem toExisting = Action(ActionCode.AddGatewayToExistingManagement, 4, new Device { Name = "b" });
            toExisting.ManagementId = 2;

            h.CallSync("AnalyzeAddGatewayToExistingManagement", toDisplayed);
            h.CallSync("AnalyzeAddGatewayToExistingManagement", toExisting);

            Assert.Multiple(() =>
            {
                Assert.That(displayed.Devices.Single().Name, Is.EqualTo("a"));
                Assert.That(displayed.Devices.Single().ActionId, Is.EqualTo(3));
                Assert.That(existing.Devices.Single().Name, Is.EqualTo("b"));
                Assert.That(existing.Ignore, Is.True);
                Assert.That(h.Displayed, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void AnalyzeAddGatewayToExistingManagement_GatewayAlreadyCreated_IsSkippedWithMessage()
        {
            Harness h = new();
            Management mgmt = new() { Id = 2 };
            h.SetExistingManagements(mgmt);
            h.SetExistingDevices(new Device { Name = "a", Management = new Management { Id = 2 }, LocalRulebase = "lr" });
            h.SetMember("showAlreadyDoneMessages", true);
            ActionItem action = Action(ActionCode.AddGatewayToExistingManagement, 3, new Device { Name = "a", Management = new Management { Id = 2 }, LocalRulebase = "lr" });
            action.ManagementId = 2;

            h.CallSync("AnalyzeAddGatewayToExistingManagement", action);

            Assert.Multiple(() =>
            {
                Assert.That(mgmt.Devices, Is.Empty);
                Assert.That(h.Displayed, Is.Empty);
                Assert.That(h.Messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void AnalyzeReactivateGateway_DisabledGatewayIsAppended_ActiveOneIsSkipped()
        {
            Harness h = new();
            Management mgmt = new() { Id = 1 };
            Device disabled = new() { Id = 10, ImportDisabled = true };
            Device active = new() { Id = 11, ImportDisabled = false };
            h.SetExistingManagements(mgmt);
            h.SetExistingDevices(disabled, active);
            h.SetMember("showAlreadyDoneMessages", true);

            h.CallSync("AnalyzeReactivateGateway", new ActionItem { Number = 2, ManagementId = 1, DeviceId = 10 });
            h.CallSync("AnalyzeReactivateGateway", new ActionItem { Number = 3, ManagementId = 1, DeviceId = 11 });

            Assert.Multiple(() =>
            {
                Assert.That(mgmt.Devices, Is.EqualTo(new[] { disabled }));
                Assert.That(disabled.Relevant, Is.True);
                Assert.That(disabled.Delete, Is.False);
                Assert.That(disabled.ActionId, Is.EqualTo(2));
                Assert.That(h.Displayed, Is.EqualTo(new[] { mgmt }));
                Assert.That(mgmt.Ignore, Is.True);
                Assert.That(h.Messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void AnalyzeReactivateGateway_UnknownGateway_Throws()
        {
            Harness h = new();

            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() =>
                h.CallSync("AnalyzeReactivateGateway", new ActionItem { DeviceId = 5 }))!;

            Assert.That(ex.InnerException, Is.TypeOf<KeyNotFoundException>());
        }

        [Test]
        public void AnalyzeDeleteGateway_ManagementAlreadyDisplayed_MarksDeviceOnly()
        {
            Harness h = new();
            Device gateway = new() { Id = 10 };
            Management displayed = new() { Id = 1, Devices = [gateway] };
            h.Displayed.Add(displayed);

            h.CallSync("AnalyzeDeleteGateway", new ActionItem { Number = 9, ManagementId = 1, DeviceId = 10 });

            Assert.Multiple(() =>
            {
                Assert.That(gateway.Delete, Is.True);
                Assert.That(gateway.Relevant, Is.True);
                Assert.That(gateway.ActionId, Is.EqualTo(9));
                Assert.That(gateway.Management.Id, Is.EqualTo(1));
                Assert.That(h.Displayed, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void AnalyzeDeleteGateway_ManagementFoundInExisting_IsAddedAsIgnored()
        {
            Harness h = new();
            Device gateway = new() { Id = 10 };
            Management existing = new() { Id = 2, Devices = [gateway] };
            h.SetExistingManagements(existing);

            h.CallSync("AnalyzeDeleteGateway", new ActionItem { Number = 9, ManagementId = 2, DeviceId = 10 });

            Assert.Multiple(() =>
            {
                Assert.That(gateway.Delete, Is.True);
                Assert.That(existing.Ignore, Is.True);
                Assert.That(h.Displayed, Is.EqualTo(new[] { existing }));
            });
        }

        [Test]
        public void AnalyzeDeleteGateway_GatewayAlreadyDeleted_ShowsMessage()
        {
            Harness h = new();
            h.SetExistingManagements(new Management { Id = 2 });
            h.SetMember("showAlreadyDoneMessages", true);

            h.CallSync("AnalyzeDeleteGateway", new ActionItem { ManagementId = 2, DeviceId = 77 });

            Assert.That(h.Messages, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task DoAllChanges_DeleteManagement_DisablesManagementAndAcknowledgesAction()
        {
            Harness h = new();
            Management mgmt = new() { Id = 4, Delete = true, ActionId = 1 };
            h.Displayed.Add(mgmt);
            h.Api.UpdatedId = 4;
            h.SetActions(new ActionItem { Number = 1 });

            await h.Call("doAllChanges");

            Assert.Multiple(() =>
            {
                Assert.That(h.Api.Queries, Does.Contain(DeviceQueries.changeManagementState));
                Assert.That(h.Component.Actions.Single().Done, Is.True);
            });
        }

        [Test]
        public async Task DoManagementChanges_IgnoredManagement_OnlyDeletesMarkedGateways()
        {
            Harness h = new();
            Device toDelete = new() { Id = 3, Relevant = true, Delete = true };
            Management mgmt = new() { Id = 4, Ignore = true, Devices = [toDelete] };
            h.Api.UpdatedId = 3;

            await h.Call("DoManagementChanges", mgmt);

            Assert.That(h.Api.Queries, Is.EqualTo(new[] { DeviceQueries.changeDeviceState }));
        }

        [Test]
        public async Task DoManagementChanges_ActiveExistingManagement_IsTakenOverAndActionAcknowledged()
        {
            Harness h = new();
            Management existing = new() { Id = 4, Name = "n", ConfigPath = "p", ImportDisabled = false };
            h.SetExistingManagements(existing);
            ActionItem action = Action(ActionCode.AddManagement, 3);
            h.SetActions(action);
            Management discovered = new() { Name = "n", ConfigPath = "p", ActionId = 3 };
            h.Displayed.Add(discovered);

            await h.Call("DoManagementChanges", discovered);

            Assert.Multiple(() =>
            {
                Assert.That(h.Messages, Has.Count.EqualTo(1));
                Assert.That(h.Messages[0].Message, Is.EqualTo(h.UserConfig.GetText("E5106") + "n"));
                Assert.That(h.Api.Queries, Is.Empty);
                Assert.That(discovered.Id, Is.EqualTo(4));
                Assert.That(action.Done, Is.True);
                Assert.That(h.Displayed, Is.Empty);
            });
        }

        [Test]
        public async Task ConfirmManagement_ActiveExistingManagement_ReceivesWaitingGateways()
        {
            Harness h = new();
            h.SetExistingManagements(new Management { Id = 4, Name = "n", ConfigPath = "p", ImportDisabled = false });
            ActionItem addManagement = Action(ActionCode.AddManagement, 3);
            ActionItem addGateway = Action(ActionCode.AddGatewayToNewManagement, 4);
            h.SetActions(addManagement, addGateway);
            Device gateway = new() { Name = "gw", AwaitMgmt = true };
            Management discovered = new() { Name = "n", ConfigPath = "p", ActionId = 3, Devices = [gateway] };
            h.Displayed.Add(discovered);

            await h.Call("ConfirmManagement", discovered);

            Assert.Multiple(() =>
            {
                Assert.That(gateway.AwaitMgmt, Is.False);
                Assert.That(gateway.Management.Id, Is.EqualTo(4));
                Assert.That(addGateway.ActionType, Is.EqualTo(ActionCode.AddGatewayToExistingManagement.ToString()));
                Assert.That(addManagement.Done, Is.True);
                Assert.That(h.Displayed, Is.EqualTo(new[] { discovered }));
                Assert.That(discovered.Ignore, Is.True);
            });
        }

        [Test]
        public async Task ConfirmManagement_TwoDisplayedManagementsWithSameId_ReleaseTheirOwnGateways()
        {
            Harness h = new();
            h.SetExistingManagements(new Management { Id = 4, Name = "n", ConfigPath = "p", ImportDisabled = false });
            ActionItem firstAddGateway = Action(ActionCode.AddGatewayToNewManagement, 2);
            ActionItem secondAddGateway = Action(ActionCode.AddGatewayToNewManagement, 4);
            h.SetActions(Action(ActionCode.AddManagement, 1), firstAddGateway, Action(ActionCode.AddManagement, 3), secondAddGateway);
            Device firstGateway = new() { Name = "gw1", AwaitMgmt = true, Relevant = true };
            Device secondGateway = new() { Name = "gw2", AwaitMgmt = true, Relevant = true };
            Management first = new() { Name = "n", ConfigPath = "p", ActionId = 1, Devices = [firstGateway] };
            Management second = new() { Name = "n", ConfigPath = "p", ActionId = 3, Devices = [secondGateway] };
            h.Displayed.AddRange([first, second]);

            await h.Call("ConfirmManagement", first);
            await h.Call("ConfirmManagement", second);

            // both now have the id of the existing management; each must release its own gateway, not the first one's
            Assert.Multiple(() =>
            {
                Assert.That(first.Id, Is.EqualTo(4));
                Assert.That(second.Id, Is.EqualTo(4));
                Assert.That(firstGateway.AwaitMgmt, Is.False);
                Assert.That(secondGateway.AwaitMgmt, Is.False);
                Assert.That(secondGateway.Management.Id, Is.EqualTo(4));
                Assert.That(firstAddGateway.ActionType, Is.EqualTo(ActionCode.AddGatewayToExistingManagement.ToString()));
                Assert.That(secondAddGateway.ActionType, Is.EqualTo(ActionCode.AddGatewayToExistingManagement.ToString()));
                Assert.That(h.Displayed, Is.EqualTo(new[] { first, second }));
            });
        }

        [Test]
        public async Task ConfirmDevice_TwoDisplayedManagementsWithSameId_RemovesTheManagementHoldingTheGateway()
        {
            Harness h = new();
            Device firstGateway = new() { Name = "gw1", Relevant = true, ActionId = 2 };
            Device secondGateway = new() { Name = "gw2", Relevant = true, ActionId = 4 };
            firstGateway.Management.Id = 4;
            secondGateway.Management.Id = 4;
            Management first = new() { Id = 4, Name = "n", ActionId = 1, Devices = [firstGateway] };
            Management second = new() { Id = 4, Name = "n", ActionId = 3, Devices = [secondGateway] };
            h.Displayed.AddRange([first, second]);
            ActionItem secondAddGateway = Action(ActionCode.AddGatewayToExistingManagement, 4);
            h.SetActions(secondAddGateway);
            // the gateway exists already and is disabled, so confirming it writes nothing
            Device existingGateway = new() { Id = 7, Name = "gw2", ImportDisabled = true };
            existingGateway.Management.Id = 4;
            h.SetExistingDevices(existingGateway);

            await h.Call("ConfirmDevice", secondGateway);

            // the second management has no relevant gateway left; the first one, with the same id, still has one
            Assert.Multiple(() =>
            {
                Assert.That(secondGateway.Relevant, Is.False);
                Assert.That(h.Displayed, Is.EqualTo(new[] { first }));
                Assert.That(secondAddGateway.Done, Is.True);
                Assert.That(h.Api.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task ConfirmManagement_DisabledExistingManagement_IsReactivatedWithoutMessage()
        {
            Harness h = new() { Api = { UpdatedId = 4 } };
            Management existing = new() { Id = 4, Name = "n", ConfigPath = "p", ImportDisabled = true, ActionId = 3, Devices = [new Device { Name = "gw" }] };
            h.SetExistingManagements(existing);
            ActionItem action = Action(ActionCode.ReactivateManagement, 3);
            h.SetActions(action);
            h.Displayed.Add(existing);

            await h.Call("ConfirmManagement", existing);

            Assert.Multiple(() =>
            {
                Assert.That(h.Api.Queries, Does.Contain(DeviceQueries.changeManagementState));
                Assert.That(h.Messages.Select(m => m.Message), Does.Not.Contain(h.UserConfig.GetText("E5106") + "n"));
                Assert.That(action.Done, Is.True);
                Assert.That(h.Displayed, Is.EqualTo(new[] { existing }));
            });
        }

        [Test]
        public async Task DoAllChanges_FailureIsShownInsteadOfThrown()
        {
            Harness h = new();
            h.Displayed.Add(new Management { Id = 1, Ignore = true });
            h.SetMember("managementsToDisplay", null);

            await h.Call("doAllChanges");

            Assert.That(h.Messages.Single().Title, Is.EqualTo(h.UserConfig.GetText("do_all_changes")));
        }
    }
}
