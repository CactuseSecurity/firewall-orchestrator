using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.UiRequestWorkflowTest;

namespace FWO.Test
{
    [TestFixture]
    internal class UiDisplayTicketTableTest
    {
        private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(params string[] roles)
        {
            return UiRequestCoverageTest.CreateUserConfig(roles);
        }

        private static StateMatrix CreateMatrix(int lowestInputState = 1, int lowestStartedState = 2, int lowestEndState = 10)
        {
            return UiRequestCoverageTest.CreateMatrix(lowestInputState, lowestStartedState, lowestEndState);
        }

        private static Task InvokePrivateTask(Type type, object instance, string methodName, params object[] args)
        {
            return UiRequestCoverageTest.InvokePrivateTask(type, instance, methodName, args);
        }

        private static Task InvokePrivateTask(object instance, string methodName, params object[] args)
        {
            return UiRequestWorkflowTest.InvokePrivateTask(instance, methodName, args);
        }

        [Test]
        public async Task DisplayTicketTable_AddAndEditTicket_UseExpectedTicketModes()
        {
            DisplayTicketTable component = new();
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
            WfHandler handler = new()
            {
                MasterStateMatrix = CreateMatrix(),
                ActTicket = new WfTicket { Id = 11, Title = "Ticket", StateId = 3 },
                ReadOnlyMode = false
            };
            SetMember(component, nameof(DisplayTicketTable.WfHandler), handler);
            SetMember(component, nameof(DisplayTicketTable.Phase), WorkflowPhases.request);
            SetMember(component, "userConfig", userConfig);

            await InvokePrivateTask(typeof(DisplayTicketTable), component, "AddTicket");
            Assert.Multiple(() =>
            {
                Assert.That(handler.DisplayTicketMode, Is.True);
                Assert.That(handler.EditTicketMode, Is.True);
                Assert.That(handler.AddTicketMode, Is.True);
                Assert.That(handler.ActTicket.Requester, Is.EqualTo(userConfig.User));
            });

            await InvokePrivateTask(typeof(DisplayTicketTable), component, "ShowTicketDetails", new WfTicket { Id = 22, Title = "Details", StateId = 4 });
            Assert.That(handler.DisplayTicketMode, Is.True);

            await InvokePrivateTask(typeof(DisplayTicketTable), component, "EditTicket", new WfTicket { Id = 23, Title = "Edit", StateId = 4 });
            Assert.That(handler.EditTicketMode, Is.True);
        }

        [TestCase(true, 3, TestName = "Bundles displayed as one")]
        [TestCase(false, 4, TestName = "Bundles displayed as single tasks")]
        public void DisplayTicketTable_CountsABundleAsOneTask(bool displayBundlesAsOne, int expectedCount)
        {
            WfReqTask first = new() { Id = 1, StateId = 2, TaskType = WfTaskType.access.ToString() };
            WfReqTask second = new() { Id = 2, StateId = 2, TaskType = WfTaskType.access.ToString() };
            // a bundled task in another state is displayed on its own
            WfReqTask otherState = new() { Id = 3, StateId = 3, TaskType = WfTaskType.access.ToString() };
            WfReqTask unbundled = new() { Id = 4, StateId = 2, TaskType = WfTaskType.access.ToString() };
            foreach (WfReqTask task in new List<WfReqTask> { first, second, otherState })
            {
                task.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1-2-3");
            }
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
            userConfig.ReqConsiderBundling = true;
            userConfig.ReqDisplayBundledTasksAsOne = displayBundlesAsOne;

            int count = FWO.Ui.Services.TaskBundleHelper.CountDisplayedTasks([first, second, otherState, unbundled], userConfig);

            Assert.That(count, Is.EqualTo(expectedCount));
        }

        [Test]
        public void DisplayTicketTable_CanEditTicketInPhase_RespectsStateBounds()
        {
            DisplayTicketTable component = new();
            SetMember(component, nameof(DisplayTicketTable.WfHandler), new WfHandler
            {
                MasterStateMatrix = CreateMatrix(lowestInputState: 2, lowestEndState: 7),
                ReadOnlyMode = false
            });

            bool editable = (bool)GetPrivateMethod(typeof(DisplayTicketTable), "CanEditTicketInPhase").Invoke(component, [new WfTicket { StateId = 4 }])!;
            bool notEditableLow = (bool)GetPrivateMethod(typeof(DisplayTicketTable), "CanEditTicketInPhase").Invoke(component, [new WfTicket { StateId = 1 }])!;
            bool notEditableHigh = (bool)GetPrivateMethod(typeof(DisplayTicketTable), "CanEditTicketInPhase").Invoke(component, [new WfTicket { StateId = 7 }])!;

            Assert.Multiple(() =>
            {
                Assert.That(editable, Is.True);
                Assert.That(notEditableLow, Is.False);
                Assert.That(notEditableHigh, Is.False);
            });
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void DisplayTicketTable_CanEditTicketInPhase_HidesEditForTicketsTheUserMayNotChange(bool readOnly, bool expected)
        {
            DisplayTicketTable component = new();
            SetMember(component, nameof(DisplayTicketTable.WfHandler), new WfHandler
            {
                MasterStateMatrix = CreateMatrix(lowestInputState: 2, lowestEndState: 7),
                ReadOnlyMode = readOnly
            });

            WfTicket ticket = new() { StateId = 4, Editable = false };

            bool editable = UiRequestCoverageTest.InvokePrivateBool(component, "CanEditTicketInPhase", ticket);

            Assert.That(editable, Is.EqualTo(expected));
        }

        [Test]
        public void DisplayTicketTable_CanEditTicketInPhase_KeepsEditForNotEditableTicketsAfterRequestPhase()
        {
            DisplayTicketTable component = new();
            SetMember(component, nameof(DisplayTicketTable.Phase), WorkflowPhases.approval);
            SetMember(component, nameof(DisplayTicketTable.WfHandler), new WfHandler
            {
                MasterStateMatrix = CreateMatrix(lowestInputState: 2, lowestEndState: 7)
            });

            WfTicket ticket = new() { StateId = 4, Editable = false };

            bool editable = UiRequestCoverageTest.InvokePrivateBool(component, "CanEditTicketInPhase", ticket);

            Assert.That(editable, Is.True);
        }

        [Test]
        public async Task DisplayTicketTable_OpenAddEditAndDetailsActionsDelegateToHandler()
        {
            WfTicket ticket = new()
            {
                Id = 8,
                Title = "Ticket",
                StateId = 3,
                Requester = new UiUser { DbId = 11, Name = "Requester" }
            };
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), ticket);
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.request);
            SetMember(component, "userConfig", handler.userConfig);

            await InvokePrivateTask(component, "ShowTicketDetails", ticket);
            await InvokePrivateTask(component, "EditTicket", ticket);
            await InvokePrivateTask(component, "AddTicket");

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Id, Is.EqualTo(0));
                Assert.That(handler.DisplayTicketMode, Is.True);
                Assert.That(handler.EditTicketMode, Is.True);
                Assert.That(handler.AddTicketMode, Is.True);
                Assert.That(handler.ActTicket.Requester, Is.Not.Null);
                Assert.That(handler.ActTicket.Requester!.DbId, Is.EqualTo(10));
            });
        }

        [Test]
        public async Task DisplayTicketTable_ResetClearsTicketActionsAndCallsParent()
        {
            await using BunitContext context = new();
            int resetCalls = 0;
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), new WfTicket { Id = 1 });
            handler.DisplayTicketMode = true;
            handler.EditTicketMode = true;
            handler.AddTicketMode = true;
            IRenderedComponent<DisplayTicketTable> component = RenderDisplayTicketTable(context, handler, WorkflowPhases.request, new WfStateDict());
            SetMember(component.Instance, nameof(DisplayTicketTable.ResetParent), () =>
            {
                resetCalls++;
                return Task.CompletedTask;
            });

            await component.InvokeAsync(async () => await InvokePrivateTask(component.Instance, "Reset"));

            Assert.Multiple(() =>
            {
                Assert.That(resetCalls, Is.EqualTo(1));
                Assert.That(handler.DisplayTicketMode, Is.False);
                Assert.That(handler.EditTicketMode, Is.False);
                Assert.That(handler.AddTicketMode, Is.False);
            });
        }

        [Test]
        public async Task DisplayTicketTable_ShowsTheLoadingIndicatorInsteadOfTheTableWhileTicketsLoad()
        {
            await using BunitContext context = new();
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), new WfTicket { Id = 1 });
            IRenderedComponent<DisplayTicketTable> component = RenderDisplayTicketTable(context, handler, WorkflowPhases.request, new WfStateDict());
            bool tableShownBefore = component.FindAll("table").Count > 0;

            component.Render(parameters => parameters.Add(p => p.TicketsLoading, true));

            Assert.Multiple(() =>
            {
                Assert.That(tableShownBefore, Is.True);
                Assert.That(component.FindComponents<FWO.Ui.Shared.Loading>(), Has.Count.EqualTo(1));
                Assert.That(component.FindAll("table"), Is.Empty);
                // a new ticket can already be added
                Assert.That(component.FindAll("button.btn-success"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task DisplayTicketTable_HidesTicketColumnsDisabledInTicketVisibility()
        {
            await using BunitContext context = new();
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), new WfTicket { Id = 1 });
            UserConfig config = new RequestWorkflowUserConfig
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
                {
                    ShowRequester = false,
                    ShowPriority = false,
                    ShowDeadline = false
                }.ToConfigValue()
            };
            IRenderedComponent<DisplayTicketTable> component = RenderDisplayTicketTableWithUserConfig(
                context, handler, WorkflowPhases.request, new WfStateDict(), config);

            List<string> headerTexts = component.FindAll("thead th")
                .Select(header => header.TextContent.Trim())
                .ToList();
            Assert.Multiple(() =>
            {
                Assert.That(headerTexts, Does.Not.Contain("requester"));
                Assert.That(headerTexts, Does.Not.Contain("priority"));
                Assert.That(headerTexts, Does.Not.Contain("deadline"));
                Assert.That(headerTexts, Does.Not.Contain("current_handlers"));
            });
        }

        [TestCase("dmy", "24.12.2026")]
        [TestCase("mdy", "12/24/2026")]
        [TestCase("iso", "2026-12-24")]
        public async Task DisplayTicketTable_ShowsTheDeadlineAsCalendarDateInTheFormatOfTheUser(string dateTimeFormat, string expectedDeadline)
        {
            await using BunitContext context = new();
            WfTicket ticket = new() { Id = 1, DeadlineDate = new DateOnly(2026, 12, 24) };
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), ticket);
            UserConfig config = new RequestWorkflowUserConfig
            {
                InstallationTimeZone = "Europe/Berlin",
                UserTimeZone = "Pacific/Honolulu",
                DateTimeFormat = dateTimeFormat
            };

            IRenderedComponent<DisplayTicketTable> component = RenderDisplayTicketTableWithUserConfig(
                context, handler, WorkflowPhases.request, new WfStateDict(), config);

            List<string> cellTexts = component.FindAll("tbody td")
                .Select(cell => cell.TextContent.Trim())
                .ToList();
            Assert.That(cellTexts, Does.Contain(expectedDeadline));
        }

        [Test]
        public async Task DisplayTicketTable_ShowsHandlerColumnOnlyWhenConfigured()
        {
            await using BunitContext context = new();
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.request, WfTaskType.access.ToString(), new WfTicket { Id = 1 });
            UserConfig config = new RequestWorkflowUserConfig
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
                {
                    HandlerDisplayMode = TicketHandlerDisplayMode.CurrentPhase
                }.ToConfigValue()
            };

            IRenderedComponent<DisplayTicketTable> component = RenderDisplayTicketTableWithUserConfig(
                context, handler, WorkflowPhases.request, new WfStateDict(), config);

            List<string> headerTexts = component.FindAll("thead th")
                .Select(header => header.TextContent.Trim())
                .ToList();

            Assert.That(headerTexts, Does.Contain("current_handlers"));
        }

        [Test]
        public async Task DisplayTicketTable_ShowsClosedOnlyInOverview()
        {
            await using BunitContext context = new();
            WfHandler handler = CreateWorkflowHandler(WorkflowPhases.approval, WfTaskType.access.ToString(), new WfTicket { Id = 1 });
            handler.MasterStateMatrix.IsLastActivePhase = false;

            IRenderedComponent<DisplayTicketTable> approvalComponent = RenderDisplayTicketTable(
                context, handler, WorkflowPhases.approval, new WfStateDict());
            List<string> approvalHeaders = approvalComponent.FindAll("thead th")
                .Select(header => header.TextContent.Trim().ToLowerInvariant())
                .ToList();

            typeof(DisplayTicketTable).GetProperty(nameof(DisplayTicketTable.Overview))!.SetValue(approvalComponent.Instance, true);
            approvalComponent.Render();
            List<string> overviewHeaders = approvalComponent.FindAll("thead th")
                .Select(header => header.TextContent.Trim().ToLowerInvariant())
                .ToList();

            await using BunitContext lastPhaseContext = new();
            IRenderedComponent<DisplayTicketTable> lastPhaseComponent = RenderDisplayTicketTable(
                lastPhaseContext, handler, WorkflowPhases.review, new WfStateDict());
            List<string> lastPhaseHeaders = lastPhaseComponent.FindAll("thead th")
                .Select(header => header.TextContent.Trim().ToLowerInvariant())
                .ToList();

            Assert.Multiple(() =>
            {
                Assert.That(approvalHeaders, Does.Not.Contain("closed"));
                Assert.That(overviewHeaders, Does.Contain("closed"));
                Assert.That(lastPhaseHeaders, Does.Not.Contain("closed"));
            });
        }

        [Test]
        public void DisplayTicketTable_CanEditTicketInPhase_UsesReadOnlyAndStateBounds()
        {
            WfHandler handler = new()
            {
                ReadOnlyMode = false,
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 2,
                    LowestEndState = 5
                }
            };
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.approval);
            MethodInfo? method = typeof(DisplayTicketTable).GetMethod("CanEditTicketInPhase", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            bool canEdit = (bool)method!.Invoke(component, [new WfTicket { StateId = 3 }])!;
            bool canNotEditLow = (bool)method!.Invoke(component, [new WfTicket { StateId = 1 }])!;
            bool canNotEditHigh = (bool)method!.Invoke(component, [new WfTicket { StateId = 5 }])!;

            Assert.Multiple(() =>
            {
                Assert.That(canEdit, Is.True);
                Assert.That(canNotEditLow, Is.False);
                Assert.That(canNotEditHigh, Is.False);
            });
        }

        [Test]
        public void DisplayTicketTable_ApprovalPhase_AllowsEditInPhaseRange()
        {
            WfHandler handler = new()
            {
                ReadOnlyMode = false,
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 49,
                    LowestEndState = 99
                }
            };
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.approval);
            MethodInfo? method = typeof(DisplayTicketTable).GetMethod("CanEditTicketInPhase", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            bool canEdit = (bool)method!.Invoke(component, [new WfTicket { StateId = 60 }])!;

            Assert.That(canEdit, Is.True);
        }

        [Test]
        public void DisplayTicketTable_ApprovalPhase_UsesDetailsOutsidePhaseRange()
        {
            WfHandler handler = new()
            {
                ReadOnlyMode = false,
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 49,
                    LowestEndState = 99
                }
            };
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.approval);
            MethodInfo? method = typeof(DisplayTicketTable).GetMethod("CanEditTicketInPhase", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            bool canEdit = (bool)method!.Invoke(component, [new WfTicket { StateId = 99 }])!;

            Assert.That(canEdit, Is.False);
        }

        [TestCase(false, true)]
        [TestCase(true, false)]
        public void DisplayTicketTable_ReadOnlyMode_OpensEditOnPhasePagesButNotOnOverview(bool overview, bool expectedEdit)
        {
            WfHandler handler = new()
            {
                ReadOnlyMode = true,
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 49,
                    LowestEndState = 99
                }
            };
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.approval);
            typeof(DisplayTicketTable).GetProperty(nameof(DisplayTicketTable.Overview))!.SetValue(component, overview);
            MethodInfo? method = typeof(DisplayTicketTable).GetMethod("CanEditTicketInPhase", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            bool canEdit = (bool)method!.Invoke(component, [new WfTicket { StateId = 60 }])!;

            Assert.That(canEdit, Is.EqualTo(expectedEdit));
        }

        [Test]
        public void DisplayTicketTable_CanOpenChangeDialogs_HidesRequestDialogOnReadOnlyOverview()
        {
            DisplayTicketTable component = new();
            SetMember(component, nameof(DisplayTicketTable.WfHandler), new WfHandler { ReadOnlyMode = true });

            bool onPhasePage = UiRequestCoverageTest.InvokePrivateBool(component, "CanOpenChangeDialogs");
            SetMember(component, nameof(DisplayTicketTable.Overview), true);
            bool onOverview = UiRequestCoverageTest.InvokePrivateBool(component, "CanOpenChangeDialogs");

            Assert.Multiple(() =>
            {
                Assert.That(onPhasePage, Is.True);
                Assert.That(onOverview, Is.False);
            });
        }

        [Test]
        public void DisplayTicketTable_DisplayHandlers_CurrentPhase_UsesRequestTaskHandlersAndDeduplicates()
        {
            StateMatrix matrix = CreateMatrix(lowestInputState: 0, lowestStartedState: 2, lowestEndState: 10);
            WfHandler handler = new() { MasterStateMatrix = matrix };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.planning);
            SetMember(component, "userConfig", new RequestWorkflowUserConfig
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
                {
                    HandlerDisplayMode = TicketHandlerDisplayMode.CurrentPhase
                }.ToConfigValue()
            });

            UiUser alice = new() { DbId = 1, Name = "Alice" };
            UiUser bob = new() { DbId = 2, Name = "Bob" };
            WfTicket ticket = new()
            {
                Tasks =
                [
                    new WfReqTask { TaskType = WfTaskType.access.ToString(), StateId = 3, CurrentHandler = alice },
                    new WfReqTask { TaskType = WfTaskType.access.ToString(), StateId = 3, CurrentHandler = alice },
                    new WfReqTask { TaskType = WfTaskType.access.ToString(), StateId = 11, CurrentHandler = bob }
                ]
            };

            string handlers = (string)GetPrivateMethod(typeof(DisplayTicketTable), "DisplayHandlers")
                .Invoke(component, [ticket])!;

            Assert.That(handlers, Is.EqualTo("Alice"));
        }

        [Test]
        public void DisplayTicketTable_DisplayHandlers_ImplementationPhase_UsesImplementationHandlers()
        {
            StateMatrix matrix = CreateMatrix(lowestInputState: 0, lowestStartedState: 2, lowestEndState: 10);
            WfHandler handler = new() { MasterStateMatrix = matrix };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.implementation);
            SetMember(component, "userConfig", new RequestWorkflowUserConfig
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
                {
                    HandlerDisplayMode = TicketHandlerDisplayMode.CurrentPhase
                }.ToConfigValue()
            });

            WfTicket ticket = new()
            {
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.access.ToString(),
                        StateId = 3,
                        CurrentHandler = new UiUser { DbId = 1, Name = "Request handler" },
                        ImplementationTasks =
                        [
                            new WfImplTask
                            {
                                TaskType = WfTaskType.access.ToString(),
                                StateId = 3,
                                CurrentHandler = new UiUser { DbId = 2, Name = "Implementation handler" }
                            }
                        ]
                    }
                ]
            };

            string handlers = (string)GetPrivateMethod(typeof(DisplayTicketTable), "DisplayHandlers")
                .Invoke(component, [ticket])!;

            Assert.That(handlers, Is.EqualTo("Implementation handler"));
        }

        [Test]
        public void DisplayTicketTable_DisplayHandlers_AllActiveTasks_ExcludesCompletedTasks()
        {
            StateMatrix matrix = CreateMatrix(lowestInputState: 0, lowestStartedState: 2, lowestEndState: 10);
            matrix.MinTicketCompleted = 10;
            WfHandler handler = new() { MasterStateMatrix = matrix };
            DisplayTicketTable component = CreateTicketTable(handler, WorkflowPhases.request);
            SetMember(component, "userConfig", new RequestWorkflowUserConfig
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
                {
                    HandlerDisplayMode = TicketHandlerDisplayMode.AllActiveTasks
                }.ToConfigValue()
            });

            WfTicket ticket = new()
            {
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.access.ToString(),
                        StateId = 3,
                        CurrentHandler = new UiUser { DbId = 1, Name = "Request handler" },
                        ImplementationTasks =
                        [new WfImplTask { CurrentHandler = new UiUser { DbId = 2, Name = "Implementation handler" }}]
                    },
                    new WfReqTask
                    {
                        TaskType = WfTaskType.access.ToString(),
                        StateId = 10,
                        CurrentHandler = new UiUser { DbId = 3, Name = "Completed handler" }
                    }
                ]
            };

            string handlers = (string)GetPrivateMethod(typeof(DisplayTicketTable), "DisplayHandlers")
                .Invoke(component, [ticket])!;

            Assert.That(handlers, Is.EqualTo("Request handler, Implementation handler"));
        }
    }
}
