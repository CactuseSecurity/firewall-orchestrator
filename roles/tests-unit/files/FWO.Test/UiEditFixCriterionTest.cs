using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class UiEditFixCriterionTest
    {
        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(EditFixCriterion).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance) ??
                throw new MissingMethodException(typeof(EditFixCriterion).FullName, name);
        }

        private static void SetPrivateField(EditFixCriterion component, string fieldName, object? value)
        {
            FieldInfo? field = typeof(EditFixCriterion).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(EditFixCriterion).FullName, fieldName);
            }

            field.SetValue(component, value);
        }

        private static object? GetPrivateField(EditFixCriterion component, string fieldName)
        {
            FieldInfo field = typeof(EditFixCriterion).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance) ??
                throw new MissingFieldException(typeof(EditFixCriterion).FullName, fieldName);
            return field.GetValue(component);
        }

        [Test]
        public async Task Save_ForbiddenServiceWithPendingProtocolPort_AddsPendingElement()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Name = "Forbidden ports",
                CriterionType = nameof(CriterionType.ForbiddenService)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;

            SetPrivateField(editFixCriterion, "SelectedForbiddenServiceMode", Enum.Parse(GetPrivateNestedType("ForbiddenServiceInputMode"), "ProtocolPort"));
            SetPrivateField(editFixCriterion, "ActForbiddenPortStart", 443);
            SetPrivateField(editFixCriterion, "ActForbiddenPortEnd", 443);
            SetPrivateField(editFixCriterion, "ActForbiddenProtocol", new IpProtocol { Id = 17, Name = "UDP" });

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("443/17"));
            Assert.That(criterion.Content, Is.EqualTo("443/17"));
        }

        [Test]
        public async Task Save_ForbiddenServicePortRangeWithDefaultProtocol_StoresTcpNumber()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Name = "Forbidden range",
                CriterionType = nameof(CriterionType.ForbiddenService)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;

            SetPrivateField(editFixCriterion, "SelectedForbiddenServiceMode", Enum.Parse(GetPrivateNestedType("ForbiddenServiceInputMode"), "ProtocolPort"));
            SetPrivateField(editFixCriterion, "ActForbiddenPortStart", 20);
            SetPrivateField(editFixCriterion, "ActForbiddenPortEnd", 23);

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("20-23/6"));
        }

        [Test]
        public async Task OnParametersSet_LoadsProtocolsWithTcpUdpSctpFirstAndWithoutAny()
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;

            List<IpProtocol> protocols = (List<IpProtocol>)GetPrivateField(editFixCriterion, "SelectableProtocols")!;
            IpProtocol? defaultProtocol = (IpProtocol?)GetPrivateField(editFixCriterion, "ActForbiddenProtocol");
            List<string> expectedNames = ["TCP", "UDP", "SCTP", "GRE", "ICMP"];
            Assert.Multiple(() =>
            {
                Assert.That(protocols.Select(protocol => protocol.Name), Is.EqualTo(expectedNames));
                Assert.That(defaultProtocol?.Name, Is.EqualTo("TCP"));
            });
        }

        [Test]
        public async Task Save_ProtocolWithoutPorts_StoresWholeProtocolWithoutPort()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            ComplianceCriterion criterion = new()
            {
                Name = "Forbidden GRE",
                CriterionType = nameof(CriterionType.ForbiddenService)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "SelectedForbiddenServiceMode", Enum.Parse(GetPrivateNestedType("ForbiddenServiceInputMode"), "ProtocolPort"));
            SetPrivateField(editFixCriterion, "ActForbiddenProtocol", new IpProtocol { Id = 47, Name = "GRE" });

            bool hasPorts = (bool)GetPrivateMethod("SelectedProtocolHasPorts").Invoke(editFixCriterion, null)!;
            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.Multiple(() =>
            {
                Assert.That(hasPorts, Is.False);
                Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("*/47"));
            });
        }

        [TestCase(6, "TCP", 1)]
        [TestCase(47, "GRE", 0)]
        public async Task Render_ProtocolWithoutPorts_KeepsPortColumnAndHidesPortInput(int protocolId, string protocolName, int expectedPortInputs)
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            IRenderedComponent<EditFixCriterion> editor = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>();
            SetPrivateField(editor.Instance, "SelectedForbiddenServiceMode", Enum.Parse(GetPrivateNestedType("ForbiddenServiceInputMode"), "ProtocolPort"));
            SetPrivateField(editor.Instance, "ActForbiddenProtocol", new IpProtocol { Id = protocolId, Name = protocolName });
            MethodInfo stateHasChanged = typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await editor.InvokeAsync(() => stateHasChanged.Invoke(editor.Instance, null));

            AngleSharp.Dom.IElement inputRow = editor.Find("div.row.col-sm-12.mt-1");
            Assert.Multiple(() =>
            {
                Assert.That(inputRow.Children.Count(child => child.ClassList.Contains("col-sm-4")), Is.EqualTo(2));
                Assert.That(editor.FindComponents<PortRangeInput>(), Has.Count.EqualTo(expectedPortInputs));
            });
        }

        [Test]
        public async Task AddForbiddenElement_PortProtocolWithoutPort_ShowsValidationError()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "SelectedForbiddenServiceMode", Enum.Parse(GetPrivateNestedType("ForbiddenServiceInputMode"), "ProtocolPort"));
            SetPrivateField(editFixCriterion, "ActForbiddenProtocol", new IpProtocol { Id = 132, Name = "SCTP" });

            GetPrivateMethod("AddForbiddenElement").Invoke(editFixCriterion, null);

            List<string> expectedMessages = ["Invalid port protocol"];
            List<string> elementsToAdd = (List<string>)GetPrivateField(editFixCriterion, "ForbiddenElementsToAdd")!;
            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
                Assert.That(elementsToAdd, Is.Empty);
            });
        }

        [Test]
        public async Task OnParametersSet_WholeProtocolEntries_InferPortProtocolMode()
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new()
            {
                Id = 3,
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "*/47,22/6"
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false).FindComponent<EditFixCriterion>().Instance;

            object? mode = GetPrivateField(editFixCriterion, "SelectedForbiddenServiceMode");
            Assert.That(mode?.ToString(), Is.EqualTo("ProtocolPort"));
        }

        [TestCase("*/47", "*/GRE")]
        [TestCase("22/6", "22/TCP")]
        [TestCase("20-23/17", "20-23/UDP")]
        [TestCase("22/TCP", "22/TCP")]
        [TestCase("22/SSH", "22/SSH")]
        [TestCase("22/250", "22/250")]
        [TestCase("svc-uid", "svc-uid")]
        [TestCase("abc/6", "abc/6")]
        [TestCase("ESP", "ESP")]
        public async Task DisplayForbiddenElement_ShowsProtocolNameForNumbers(string element, string expected)
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;
            string display = (string)GetPrivateMethod("DisplayForbiddenElement").Invoke(editFixCriterion, [element])!;

            Assert.That(display, Is.EqualTo(expected));
        }

        [Test]
        public async Task Save_ForbiddenServiceWithoutElements_ShowsValidationError()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Name = "Empty forbidden services",
                CriterionType = nameof(CriterionType.ForbiddenService)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true, messages).FindComponent<EditFixCriterion>().Instance;

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            List<string> expectedMessages = ["Content required"];
            Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(0));
            Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
        }

        [Test]
        public async Task Save_InvalidExistingEntries_BlocksSaveAndNamesEntries()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            ComplianceCriterion criterion = new()
            {
                Id = 4,
                Name = "Legacy entries",
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "22/6,22/SSH,22/ICMP"
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false, messages).FindComponent<EditFixCriterion>().Instance;
            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            List<string> expectedMessages = ["Invalid entries: 22/SSH, 22/ICMP"];
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(0));
                Assert.That(apiConn.ReplaceCriterionCalls, Is.EqualTo(0));
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
            });
        }

        [Test]
        public async Task Save_InvalidEntryDeleted_StoresRemainingEntries()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            ComplianceCriterion criterion = new()
            {
                Id = 4,
                Name = "Legacy entries",
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "22/6,22/SSH"
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false).FindComponent<EditFixCriterion>().Instance;
            List<string> elementsToDelete = (List<string>)GetPrivateField(editFixCriterion, "ForbiddenElementsToDelete")!;
            elementsToDelete.Add("22/SSH");
            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("22/6"));
        }

        [Test]
        public async Task Render_InvalidEntries_AreMarkedWithReason()
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new()
            {
                Id = 4,
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "22/6,22/ICMP,0/6,22/SSH,*/47"
            };

            IRenderedComponent<EditFixCriterion> editor = RenderComponent(context, criterion, addMode: false).FindComponent<EditFixCriterion>();

            List<string?> reasons = [.. editor.FindAll("span.badge.bg-warning[data-toggle='tooltip']").Select(badge => badge.GetAttribute("title"))];
            List<string> expectedReasons = ["Port not allowed", "Invalid port", "Unknown protocol"];
            Assert.That(reasons, Is.EqualTo(expectedReasons));
        }

        [Test]
        public async Task GetForbiddenElementErrorKey_WithoutProtocolList_ReportsNoError()
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;
            string? keyWithList = (string?)GetPrivateMethod("GetForbiddenElementErrorKey").Invoke(editFixCriterion, ["22/SSH"]);
            SetPrivateField(editFixCriterion, "ProtocolCatalog", null);
            string? keyWithoutList = (string?)GetPrivateMethod("GetForbiddenElementErrorKey").Invoke(editFixCriterion, ["22/SSH"]);

            Assert.Multiple(() =>
            {
                Assert.That(keyWithList, Is.EqualTo("criterion_entry_unknown_protocol"));
                Assert.That(keyWithoutList, Is.Null);
            });
        }

        [TestCase("22/SSH")]
        [TestCase("443/6")]
        [TestCase("*/GRE")]
        public async Task AddForbiddenElement_PortProtocolFormInUidMode_IsRefused(string input)
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActForbiddenElement", input);
            GetPrivateMethod("AddForbiddenElement").Invoke(editFixCriterion, null);

            List<string> expectedMessages = ["Use port protocol mode"];
            List<string> elementsToAdd = (List<string>)GetPrivateField(editFixCriterion, "ForbiddenElementsToAdd")!;
            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
                Assert.That(elementsToAdd, Is.Empty);
            });
        }

        [Test]
        public async Task AddForbiddenElement_UidInUidMode_IsAdded()
        {
            await using BunitContext context = CreateContext(out _);
            ComplianceCriterion criterion = new() { CriterionType = nameof(CriterionType.ForbiddenService) };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActForbiddenElement", " 97aeb369-9aea-11d5-bd16-0090272ccb30 ");
            GetPrivateMethod("AddForbiddenElement").Invoke(editFixCriterion, null);

            List<string> expectedElements = ["97aeb369-9aea-11d5-bd16-0090272ccb30"];
            List<string> elementsToAdd = (List<string>)GetPrivateField(editFixCriterion, "ForbiddenElementsToAdd")!;
            Assert.That(elementsToAdd, Is.EqualTo(expectedElements));
        }

        [Test]
        public async Task Save_PendingPortProtocolInUidMode_BlocksSave()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            ComplianceCriterion criterion = new()
            {
                Name = "Pending port in UID mode",
                CriterionType = nameof(CriterionType.ForbiddenService)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActForbiddenElement", "22/6");
            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            List<string> expectedMessages = ["Use port protocol mode"];
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(0));
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
            });
        }

        [Test]
        public async Task Save_PendingInvalidPortRange_BlocksSave()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            ComplianceCriterion criterion = new()
            {
                Id = 4,
                Name = "Pending invalid range",
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "22/6"
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActForbiddenPortStart", 30);
            SetPrivateField(editFixCriterion, "ActForbiddenPortEnd", 20);
            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            List<string> expectedMessages = ["Invalid port protocol"];
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(0));
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
            });
        }

        [Test]
        public async Task Save_ForbidSourceNameWithEmptyContent_ShowsValidationError()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Name = "No source fragment",
                CriterionType = nameof(CriterionType.ForbidZonesAsSource)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActContent", "   ");

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.That(apiConn.AddCriterionCalls, Is.EqualTo(0));
            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Message, Is.EqualTo("Content required"));
        }

        [Test]
        public async Task Save_ForbidDestinationNameWithContent_PersistsTrimmedContent()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Name = "Destination fragment",
                CriterionType = nameof(CriterionType.ForbidZonesAsDestination)
            };

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: true).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActContent", "  PARTNER  ");

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("PARTNER"));
            Assert.That(criterion.Content, Is.EqualTo("PARTNER"));
        }

        [Test]
        public async Task Save_EditMode_ReplacesCriterionInOneMutation()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);

            ComplianceCriterion criterion = new()
            {
                Id = 8,
                Name = "Existing CIDR criterion",
                CriterionType = nameof(CriterionType.MinimumCIDRLength),
                Content = "24",
                Comment = "keep me"
            };
            List<ComplianceCriterion> criteria = [criterion];

            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false, criteriaList: criteria).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActContent", "26");

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ReplaceCriterionCalls, Is.EqualTo(1));
                Assert.That(apiConn.AddCriterionCalls + apiConn.RemoveCriterionCalls, Is.Zero);
                Assert.That(apiConn.RemoveCritFromPolicyCalls + apiConn.AddCritToPolicyCalls, Is.Zero);
                Assert.That(apiConn.LastReplacedCriterionId, Is.EqualTo(8));
                Assert.That(apiConn.LastReplacementComment, Is.EqualTo("keep me"));
                Assert.That(apiConn.LastAddedCriterionContent, Is.EqualTo("26"));
                Assert.That(criterion.Id, Is.EqualTo(99));
                Assert.That(criterion.Content, Is.EqualTo("26"));
            });
        }

        [Test]
        public async Task Save_CriterionReplacedMeanwhile_RefusesWithMessageAndStaysOpen()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            apiConn.OldVersionStillActive = false;
            ComplianceCriterion criterion = new()
            {
                Id = 8,
                Name = "Existing CIDR criterion",
                CriterionType = nameof(CriterionType.MinimumCIDRLength),
                Content = "24"
            };
            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false, messages).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActContent", "26");

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await saveTask;

            List<string> expectedMessages = ["Changed meanwhile"];
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ReplaceCriterionCalls, Is.EqualTo(1));
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(expectedMessages));
                Assert.That(messages.All(message => message.IsError), Is.True);
                Assert.That(criterion.Id, Is.EqualTo(8));
                Assert.That(editFixCriterion.Display, Is.True);
            });
        }

        [Test]
        public async Task Save_SecondClickWhileSaving_StoresOnlyOnce()
        {
            await using BunitContext context = CreateContext(out EditFixCriterionTestApiConn apiConn);
            TaskCompletionSource releaseReplace = new(TaskCreationOptions.RunContinuationsAsynchronously);
            apiConn.ReplaceGate = releaseReplace.Task;
            ComplianceCriterion criterion = new()
            {
                Id = 8,
                Name = "Existing CIDR criterion",
                CriterionType = nameof(CriterionType.MinimumCIDRLength),
                Content = "24"
            };
            EditFixCriterion editFixCriterion = RenderComponent(context, criterion, addMode: false).FindComponent<EditFixCriterion>().Instance;
            SetPrivateField(editFixCriterion, "ActContent", "26");

            Task firstSave = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            bool lockedWhileSaving = (bool)GetPrivateField(editFixCriterion, "workInProgress")!;
            Task secondSave = (Task)GetPrivateMethod("Save").Invoke(editFixCriterion, null)!;
            await secondSave;
            int callsBeforeRelease = apiConn.ReplaceCriterionCalls;
            releaseReplace.SetResult();
            await firstSave;

            Assert.Multiple(() =>
            {
                Assert.That(lockedWhileSaving, Is.True);
                Assert.That(callsBeforeRelease, Is.EqualTo(1));
                Assert.That(apiConn.ReplaceCriterionCalls, Is.EqualTo(1));
                Assert.That(GetPrivateField(editFixCriterion, "workInProgress"), Is.False);
            });
        }

        private static Type GetPrivateNestedType(string name)
        {
            return typeof(EditFixCriterion).GetNestedType(name, BindingFlags.NonPublic) ??
                throw new MissingMemberException(typeof(EditFixCriterion).FullName, name);
        }

        private static BunitContext CreateContext(out EditFixCriterionTestApiConn apiConn)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new TestAuthStateProvider());
            apiConn = new EditFixCriterionTestApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(
            BunitContext context,
            ComplianceCriterion criterion,
            bool addMode,
            List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null,
            List<ComplianceCriterion>? criteriaList = null)
        {
            Action<Exception?, string, string, bool> displayMessageInUi = (exception, title, message, isError) =>
            {
                messages?.Add((exception, title, message, isError));
            };

            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, displayMessageInUi)
                    .AddChildContent<EditFixCriterion>(component => component
                        .Add(p => p.Display, true)
                        .Add(p => p.AddMode, addMode)
                        .Add(p => p.SelectedCriterion, criterion)
                        .Add(p => p.CriteriaList, criteriaList ?? []))));
        }
    }

    internal sealed class EditFixCriterionTestApiConn : SimulatedApiConnection
    {
        public int AddCriterionCalls { get; private set; }
        public int RemoveCriterionCalls { get; private set; }
        public int RemoveCritFromPolicyCalls { get; private set; }
        public int AddCritToPolicyCalls { get; private set; }
        public int ReplaceCriterionCalls { get; private set; }
        public string? LastAddedCriterionContent { get; private set; }
        public int? LastReplacedCriterionId { get; private set; }
        public string? LastReplacementComment { get; private set; }
        public Task? ReplaceGate { get; set; }

        /// <summary>False simulates a version that was replaced or deleted meanwhile: the database function returns no row.</summary>
        public bool OldVersionStillActive { get; set; } = true;

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            Type responseType = typeof(QueryResponseType);

            if (responseType == typeof(List<ReturnId>) && query == ComplianceQueries.replaceCriterion)
            {
                ReplaceCriterionCalls++;
                LastAddedCriterionContent = GetVariable(variables, "content")?.ToString();
                LastReplacedCriterionId = GetVariable(variables, "oldId") as int?;
                LastReplacementComment = GetVariable(variables, "comment")?.ToString();
                List<ReturnId> replaced = OldVersionStillActive ? [new ReturnId { InsertedId = 99 }] : [];
                return ReplaceGate == null
                    ? Task.FromResult((QueryResponseType)(object)replaced)
                    : ReplaceGate.ContinueWith(_ => (QueryResponseType)(object)replaced, TaskScheduler.Default);
            }

            if (responseType == typeof(ReturnIdWrapper) && query == ComplianceQueries.addCriterion)
            {
                AddCriterionCalls++;
                LastAddedCriterionContent = variables?.GetType().GetProperty("content")?.GetValue(variables)?.ToString();
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { InsertedId = 99 }] });
            }

            if (responseType == typeof(ReturnId))
            {
                if (query == ComplianceQueries.removeCriterion)
                {
                    RemoveCriterionCalls++;
                }
                else if (query == ComplianceQueries.removeCritFromPolicy)
                {
                    RemoveCritFromPolicyCalls++;
                }
                else if (query == ComplianceQueries.addCritToPolicy)
                {
                    AddCritToPolicyCalls++;
                }

                return Task.FromResult((QueryResponseType)(object)new ReturnId());
            }

            if (responseType == typeof(List<LinkedPolicy>) && query == ComplianceQueries.getPolicyIdsForCrit)
            {
                return Task.FromResult((QueryResponseType)(object)new List<LinkedPolicy> { new() { PolicyId = 5 }, new() { PolicyId = 6 }, new() { PolicyId = 5 } });
            }

            if (responseType == typeof(List<CompliancePolicy>) && query == ComplianceQueries.getPolicies)
            {
                return Task.FromResult((QueryResponseType)(object)new List<CompliancePolicy> { new() { Id = 5, Name = "Policy 5" } });
            }

            if (responseType == typeof(List<IpProtocol>) && query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>
                {
                    new() { Id = -1, Name = "ANY" },
                    new() { Id = 1, Name = "ICMP" },
                    new() { Id = 6, Name = "TCP" },
                    new() { Id = 17, Name = "UDP" },
                    new() { Id = 47, Name = "GRE" },
                    new() { Id = 132, Name = "SCTP" },
                    new() { Id = 250, Name = "Unassigned" }
                });
            }

            throw new NotImplementedException($"Unhandled query {query} for {responseType.Name}");
        }

        private static object? GetVariable(object? variables, string name)
        {
            return variables?.GetType().GetProperty(name)?.GetValue(variables);
        }
    }
}
