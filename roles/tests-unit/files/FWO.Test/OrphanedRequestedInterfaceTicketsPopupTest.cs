using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class OrphanedRequestedInterfaceTicketsPopupTest
    {
        [Test]
        public async Task OrphanedRequestedInterfaceTicketsPopup_LoadsTicketsWithInterfaceProblems()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket
                    {
                        Id = 501,
                        StateId = 10,
                        CreationDate = new DateTime(2026, 3, 28, 10, 15, 0),
                        Tasks =
                        {
                            CreateTask(1, WfTaskType.new_interface, "if-removed-a"),
                            CreateTask(2, WfTaskType.new_interface, "if-removed-b"),
                            CreateTask(0, WfTaskType.new_interface, "if-missing-conn")
                        }
                    },
                    new WfTicket
                    {
                        Id = 777,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(3, WfTaskType.new_interface, "if-still-exists"),
                            CreateTask(5, WfTaskType.new_interface, "if-wrong-kind")
                        }
                    },
                    new WfTicket
                    {
                        Id = 888,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(4, WfTaskType.new_interface, "if-still-exists-2")
                        }
                    }
                ],
                ConnectionById =
                {
                    [1] = [],
                    [2] = [],
                    [3] = [new ModellingConnection { Id = 3, Name = "existing-if", TicketId = 777, IsInterface = true, IsRequested = true }],
                    [4] = [new ModellingConnection { Id = 4, Name = "existing-if-2", TicketId = 888, IsInterface = true, IsRequested = true }],
                    [5] = [new ModellingConnection { Id = 5, Name = "normal-connection", TicketId = 777, IsInterface = false, IsRequested = false }]
                },
                States =
                [
                    new WfState { Id = 10, Name = "In Progress" },
                ]
            };
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> component =
                context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters
                    .Add(p => p.Display, true));
            component.WaitForAssertion(() =>
            {
                string markup = component.Markup;
                List<string> cellTexts = component.FindAll("tbody td")
                    .Select(cell => cell.TextContent.Trim())
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .ToList();
                Assert.That(markup, Does.Contain("501"));
                Assert.That(markup, Does.Contain("In Progress"));
                Assert.That(markup, Does.Contain("if-removed-a"));
                Assert.That(markup, Does.Contain("if-removed-b"));
                Assert.That(markup, Does.Contain("if-missing-conn"));
                Assert.That(markup, Does.Contain("Ticket has multiple request tasks"));
                Assert.That(markup, Does.Contain("Missing connection ID"));
                Assert.That(markup, Does.Contain("Requested interface not found"));
                Assert.That(markup, Does.Contain("777"));
                Assert.That(markup, Does.Contain("if-wrong-kind"));
                Assert.That(markup, Does.Contain("Linked connection is not a requested interface"));
                Assert.That(markup, Does.Contain("Close Tickets as rejected"));
                Assert.That(cellTexts, Does.Not.Contain("888"));
            });
            component.Find("button.btn-danger.me-2").Click();
            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("Are you sure you want to close 2 ticket(s) as rejected?"));
            });
        }

        [Test]
        public async Task OrphanedRequestedInterfaceTicketsPopup_LoadsAlreadyPublishedInterfacesWithDoneAction()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket
                    {
                        Id = 889,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(6, WfTaskType.new_interface, "if-published")
                        }
                    }
                ],
                ConnectionById =
                {
                    [6] =
                    [
                        new ModellingConnection
                        {
                            Id = 6,
                            Name = "published-if",
                            TicketId = 889,
                            IsInterface = true,
                            IsRequested = false,
                            IsPublished = true,
                            ProposedAppId = null,
                            Removed = false
                        }
                    ]
                },
                States =
                [
                    new WfState { Id = 10, Name = "In Progress" },
                ]
            };
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> component =
                context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters
                    .Add(p => p.Display, true));

            component.WaitForAssertion(() =>
            {
                string markup = component.Markup;
                Assert.That(markup, Does.Contain("889"));
                Assert.That(markup, Does.Contain("if-published"));
                Assert.That(markup, Does.Contain("Requested interface is already published"));
                Assert.That(markup, Does.Contain("Close as done"));
                Assert.That(markup, Does.Contain("Close Tickets as done"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as rejected"));
                Assert.That(markup, Does.Not.Contain("Linked connection is not a requested interface"));
            });
            component.Find("button.btn-success.me-2").Click();
            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("Are you sure you want to close 1 ticket(s) as done?"));
            });
        }

        [Test]
        public async Task OrphanedRequestedInterfaceTicketsPopup_LoadsDuplicateLookingTasksWithoutBulkActions()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket
                    {
                        Id = 901,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(11, WfTaskType.new_interface, "same interface", reqOwnerId: 7)
                        }
                    },
                    new WfTicket
                    {
                        Id = 902,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(12, WfTaskType.new_interface, " same   interface ", reqOwnerId: 7)
                        }
                    }
                ],
                ConnectionById =
                {
                    [11] = [new ModellingConnection { Id = 11, TicketId = 901, IsInterface = true, IsRequested = true }],
                    [12] = [new ModellingConnection { Id = 12, TicketId = 902, IsInterface = true, IsRequested = true }]
                },
                States =
                [
                    new WfState { Id = 10, Name = "In Progress" },
                ]
            };
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> component =
                context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters
                    .Add(p => p.Display, true));

            component.WaitForAssertion(() =>
            {
                string markup = component.Markup;
                Assert.That(markup, Does.Contain("901"));
                Assert.That(markup, Does.Contain("902"));
                Assert.That(markup, Does.Contain("Duplicate-looking open interface request"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as rejected"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as done"));
            });
        }

        [Test]
        public async Task OrphanedRequestedInterfaceTicketsPopup_LoadsMultipleTasksWithoutBulkActions()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket
                    {
                        Id = 904,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(14, WfTaskType.new_interface, "if-a"),
                            CreateTask(15, WfTaskType.new_interface, "if-b")
                        }
                    }
                ],
                ConnectionById =
                {
                    [14] = [new ModellingConnection { Id = 14, TicketId = 904, IsInterface = true, IsRequested = true }],
                    [15] = [new ModellingConnection { Id = 15, TicketId = 904, IsInterface = true, IsRequested = true }]
                },
                States =
                [
                    new WfState { Id = 10, Name = "In Progress" },
                ]
            };
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> component =
                context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters
                    .Add(p => p.Display, true));

            component.WaitForAssertion(() =>
            {
                string markup = component.Markup;
                Assert.That(markup, Does.Contain("904"));
                Assert.That(markup, Does.Contain("if-a"));
                Assert.That(markup, Does.Contain("if-b"));
                Assert.That(markup, Does.Contain("Ticket has multiple request tasks"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as rejected"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as done"));
            });
        }

        [Test]
        public async Task OrphanedRequestedInterfaceTicketsPopup_DoesNotCloseAsDoneWhenPublishedCriteriaAreIncomplete()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket
                    {
                        Id = 903,
                        StateId = 10,
                        Tasks =
                        {
                            CreateTask(13, WfTaskType.new_interface, "published-but-still-proposed")
                        }
                    }
                ],
                ConnectionById =
                {
                    [13] =
                    [
                        new ModellingConnection
                        {
                            Id = 13,
                            TicketId = 903,
                            IsInterface = true,
                            IsRequested = false,
                            IsPublished = true,
                            ProposedAppId = 20,
                            Removed = false
                        }
                    ]
                },
                States =
                [
                    new WfState { Id = 10, Name = "In Progress" },
                ]
            };
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> component =
                context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters
                    .Add(p => p.Display, true));

            component.WaitForAssertion(() =>
            {
                string markup = component.Markup;
                Assert.That(markup, Does.Contain("903"));
                Assert.That(markup, Does.Contain("Linked connection is not a requested interface"));
                Assert.That(markup, Does.Contain("Close Tickets as rejected"));
                Assert.That(markup, Does.Not.Contain("Requested interface is already published"));
                Assert.That(markup, Does.Not.Contain("Close Tickets as done"));
            });
        }

        [Test]
        public async Task OrphanedPopup_BulkActionsWithNoTickets_ReportZeroAndCloseResetsState()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new();
            await using BunitContext context = new();
            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> popup = RenderOrphanedPopup(context, apiConn);
            List<(string Message, bool Error)> messages = [];
            SetPopupProperty(popup.Instance, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, error) =>
                messages.Add((message, error))));

            await (Task)GetPopupPrivateMethod("RejectAllTickets").Invoke(popup.Instance, null)!;
            Assert.That(messages, Is.Empty);

            SetPopupProperty(popup.Instance, "authenticationStateTask", new MonitoringTestAuthStateProvider(Roles.Admin).GetAuthenticationStateAsync());
            SetPopupProperty(popup.Instance, "ConfirmRejectAllTickets", true);
            SetPopupProperty(popup.Instance, "ConfirmCloseAllTicketsAsDone", true);
            await (Task)GetPopupPrivateMethod("RejectAllTickets").Invoke(popup.Instance, null)!;
            await (Task)GetPopupPrivateMethod("CloseAllTicketsAsDone").Invoke(popup.Instance, null)!;
            GetPopupPrivateMethod("Close").Invoke(popup.Instance, null);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(2));
                Assert.That(messages.TrueForAll(message => message.Message.Contains("(0)") && !message.Error), Is.True);
                Assert.That(GetPopupProperty<bool>(popup.Instance, "WorkInProgress"), Is.False);
                Assert.That(GetPopupProperty<bool>(popup.Instance, "ConfirmRejectAllTickets"), Is.False);
                Assert.That(GetPopupProperty<bool>(popup.Instance, "ConfirmCloseAllTicketsAsDone"), Is.False);
                Assert.That(GetPopupProperty<bool>(popup.Instance, "Display"), Is.False);
                Assert.That(GetPopupProperty<bool>(popup.Instance, "LoadPending"), Is.True);
            });
        }

        [Test]
        public async Task OrphanedPopup_BusyStateShowsLoadingAndSkipsActions()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new();
            await using BunitContext context = new();
            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> popup = RenderOrphanedPopup(context, apiConn);
            SetPopupProperty(popup.Instance, "WorkInProgress", true);
            popup.Render();

            await (Task)GetPopupPrivateMethod("RejectTickets").Invoke(popup.Instance, [new List<long> { 501 }])!;
            await (Task)GetPopupPrivateMethod("CloseTicketsAsDone").Invoke(popup.Instance, [new List<long> { 889 }])!;

            Assert.Multiple(() =>
            {
                Assert.That(popup.FindComponents<FWO.Ui.Shared.Loading>(), Has.Count.EqualTo(1));
                Assert.That(GetPopupProperty<bool>(popup.Instance, "WorkInProgress"), Is.True);
            });
        }

        [Test]
        public async Task OrphanedPopup_SingleActionsProcessScopedRequestTasks()
        {
            WfReqTask eligibleTask = CreateTask(6, WfTaskType.new_interface, "published-if");
            eligibleTask.Id = 11;
            eligibleTask.TicketId = 889;
            eligibleTask.StateId = 210;
            eligibleTask.ImplementationTasks.Add(new WfImplTask { Id = 21, ReqTaskId = 11, TicketId = 889, StateId = 210, TaskType = WfTaskType.new_interface.ToString() });
            WfReqTask otherTask = CreateTask(7, WfTaskType.generic, "other-task");
            otherTask.Id = 12;
            otherTask.TicketId = 889;
            otherTask.StateId = 210;
            otherTask.ImplementationTasks.Add(new WfImplTask { Id = 22, ReqTaskId = 12, TicketId = 889, StateId = 210, TaskType = WfTaskType.generic.ToString() });
            WfTicket ticket = new() { Id = 889, StateId = 210, Tasks = [eligibleTask, otherTask] };
            ScopedPopupApiConnection apiConn = new(ticket);
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, """{"success":true,"messages":[],"errorMessage":""}"""));
            await using BunitContext context = new();
            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> popup = RenderOrphanedPopup(context, apiConn, middlewareClient);
            SetPopupProperty(popup.Instance, "authenticationStateTask", new MonitoringTestAuthStateProvider(Roles.Admin).GetAuthenticationStateAsync());
            List<bool> errorFlags = [];
            SetPopupProperty(popup.Instance, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, _, error) =>
                errorFlags.Add(error)));

            await (Task)GetPopupPrivateMethod("CloseTicketAsDone").Invoke(popup.Instance, [889L])!;

            List<(long Id, int State)> updatedTasks = apiConn.Queries.Select((query, index) => new { query, index })
                .Where(entry => entry.query == RequestQueries.updateImplementationTaskState)
                .Select(entry => (
                    Convert.ToInt64(apiConn.Variables[entry.index]!.GetType().GetProperty("id")!.GetValue(apiConn.Variables[entry.index])),
                    Convert.ToInt32(apiConn.Variables[entry.index]!.GetType().GetProperty("state")!.GetValue(apiConn.Variables[entry.index]))))
                .Distinct()
                .ToList();
            List<long> updatedRequestTaskIds = apiConn.Queries.Select((query, index) => new { query, index })
                .Where(entry => entry.query == RequestQueries.updateRequestTaskState)
                .Select(entry => Convert.ToInt64(apiConn.Variables[entry.index]!.GetType().GetProperty("id")!.GetValue(apiConn.Variables[entry.index])))
                .ToList();
            Assert.Multiple(() =>
            {
                Assert.That(errorFlags, Is.EqualTo(new List<bool> { false }));
                Assert.That(updatedTasks.Select(update => update.Id).Distinct(), Is.EqualTo(new List<long> { 21 }));
                Assert.That(updatedTasks[^1].State, Is.EqualTo(249));
                Assert.That(updatedRequestTaskIds, Is.EqualTo(new List<long> { 11 }));
                Assert.That(apiConn.Queries, Does.Contain(RequestQueries.updateImplementationTaskState));
                Assert.That(GetPopupProperty<bool>(popup.Instance, "WorkInProgress"), Is.False);
            });
        }

        private sealed class ScopedPopupApiConnection : TicketCreatorTest.TicketCreatorTestApiConn
        {
            private readonly WfTicket ticket;

            public ScopedPopupApiConnection(WfTicket ticket)
            {
                this.ticket = ticket;
                TicketById = ticket;
                ExtStates = [new WfExtState { Name = FWO.Data.ExtStates.Done.ToString(), StateId = 249 }];
            }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketsByParameters)
                {
                    return Task.FromResult((T)(object)new List<WfTicket> { ticket });
                }
                if (query == ModellingQueries.getConnectionById)
                {
                    return Task.FromResult((T)(object)new List<ModellingConnection>
                    {
                        new() { Id = 6, TicketId = ticket.Id, IsInterface = true, IsPublished = true }
                    });
                }
                return base.SendQueryAsync<T>(query, variables, operationName, chunkingOptions);
            }
        }

        [Test]
        public async Task OrphanedPopup_LoadFailureAndDifferentLinkProblems_AreReported()
        {
            MonitorRequestedInterfacesTestApiConn apiConn = new()
            {
                TicketsByParametersResult =
                [
                    new WfTicket { Id = 601, StateId = 10, Tasks = { CreateTask(11, WfTaskType.new_interface, "wrong-ticket") } },
                    new WfTicket { Id = 602, StateId = 10, Tasks = { CreateTask(12, WfTaskType.new_interface, "removed-if") } }
                ],
                ConnectionById =
                {
                    [11] = [new ModellingConnection { Id = 11, TicketId = 999, IsInterface = true, IsRequested = true }],
                    [12] = [new ModellingConnection { Id = 12, TicketId = 602, IsInterface = true, IsRequested = true, Removed = true }]
                },
                States = [new WfState { Id = 10, Name = "In Progress" }]
            };
            await using BunitContext context = new();
            IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> popup = RenderOrphanedPopup(context, apiConn);
            Assert.That(popup.Markup, Does.Contain("wrong-ticket").And.Contain("removed-if"));

            List<Exception?> errors = [];
            SetPopupProperty(popup.Instance, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            apiConn.FailQuery = RequestQueries.getTicketsByParameters;
            await (Task)GetPopupPrivateMethod("LoadOrphanedRequestedInterfaceTickets").Invoke(popup.Instance, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0], Is.TypeOf<InvalidOperationException>());
                Assert.That(GetPopupProperty<bool>(popup.Instance, "WorkInProgress"), Is.False);
            });
        }

        private static IRenderedComponent<OrphanedRequestedInterfaceTicketsPopup> RenderOrphanedPopup(
            BunitContext context, ApiConnection apiConn, MiddlewareClient? middlewareClient = null)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddLocalization();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(middlewareClient ?? new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context.Render<OrphanedRequestedInterfaceTicketsPopup>(parameters => parameters.Add(p => p.Display, true));
        }

        private static MethodInfo GetPopupPrivateMethod(string name)
        {
            return typeof(OrphanedRequestedInterfaceTicketsPopup).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(OrphanedRequestedInterfaceTicketsPopup).FullName, name);
        }

        private static void SetPopupProperty<T>(OrphanedRequestedInterfaceTicketsPopup popup, string name, T value)
        {
            PropertyInfo property = typeof(OrphanedRequestedInterfaceTicketsPopup).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMemberException(typeof(OrphanedRequestedInterfaceTicketsPopup).FullName, name);
            property.SetValue(popup, value);
        }

        private static T GetPopupProperty<T>(OrphanedRequestedInterfaceTicketsPopup popup, string name)
        {
            PropertyInfo property = typeof(OrphanedRequestedInterfaceTicketsPopup).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMemberException(typeof(OrphanedRequestedInterfaceTicketsPopup).FullName, name);
            return (T)property.GetValue(popup)!;
        }

        private static WfReqTask CreateTask(int connId, WfTaskType taskType, string title = "", int reqOwnerId = 0)
        {
            WfReqTask task = new() { TaskType = taskType.ToString(), Title = title };
            task.SetAddInfo(AdditionalInfoKeys.ConnId, connId.ToString());
            if (reqOwnerId > 0)
            {
                task.SetAddInfo(AdditionalInfoKeys.ReqOwner, reqOwnerId.ToString());
            }
            return task;
        }

    }
}
