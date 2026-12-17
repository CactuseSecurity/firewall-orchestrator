using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Services;
using GraphQL;
using GraphQL.Client.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class UiRequestFwChangePopupTest
    {
        private static IRenderedComponent<RequestFwChangePopup> RenderPopup(
            BunitContext context,
            RequestFwChangePopupTestApiConn apiConn,
            SimulatedUserConfig userConfig,
            FwoOwner selectedApp,
            List<ModellingConnection> connections,
            Action<bool>? displayChanged = null,
            Func<WfTicket, Task>? refreshParent = null)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new RequestFwChangePopupAuthStateProvider(Roles.Modeller));
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<RequestFwChangePopup>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.DisplayChanged, value => displayChanged?.Invoke(value))
                    .Add(p => p.SelectedApp, selectedApp)
                    .Add(p => p.Connections, connections)
                    .Add(p => p.RefreshParent, refreshParent ?? (_ => Task.CompletedTask))
                    .Add(p => p.ChangeStatus, "Ready")
                    .Add(p => p.LastRequestDate, "2026-05-07")));

            return wrapper.FindComponent<RequestFwChangePopup>();
        }

        private static void SetPrivateProperty(object instance, string propertyName, object? value)
        {
            PropertyInfo? property = instance.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(instance.GetType().FullName, propertyName);
            }
            property.SetValue(instance, value);
        }

        private static void SetPrivateField(object instance, string fieldName, object? value)
        {
            FieldInfo? field = instance.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(instance.GetType().FullName, fieldName);
            }
            field.SetValue(instance, value);
        }

        private static object? InvokePrivate(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo? method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
            return method != null ? method.Invoke(instance, parameters) : throw new MissingMethodException(instance.GetType().FullName, methodName);
        }

        [Test]
        public void DisplayedWithWorkflowNotifications_BuildsTasksAndEnablesRequestButtonForOwner()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, selectedApp, [CreateConnection(41)]);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True);
            });
            Assert.That(apiConn.Queries, Does.Contain(ModellingQueries.getHistoryForApp));
            Assert.That(component.Markup, Does.Contain("41"));
        }

        [Test]
        public void ExistingRequestInProgress_UsesTicketTasksAndDisablesRequestButton()
        {
            WfReqTask existingTask = new()
            {
                Id = 901,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = RequestFwChangePopupTestApiConn.kInProgressStateId,
                Title = "Existing request"
            };
            RequestFwChangePopupTestApiConn apiConn = new()
            {
                LatestTicket = new WfTicket
                {
                    Id = 77,
                    StateId = RequestFwChangePopupTestApiConn.kInProgressStateId,
                    CreationDate = new DateTime(2026, 5, 7, 10, 0, 0, DateTimeKind.Utc),
                    Tasks = [existingTask]
                }
            };
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Contain("Existing request"));
            });
            Assert.That(apiConn.Queries, Does.Not.Contain(ModellingQueries.getHistoryForApp));
            Assert.That(component.FindAll("button.btn-primary").All(button => button.HasAttribute("disabled")), Is.True);
        }

        [Test]
        public void ExistingRequestInProgress_ShowsTicketIdTaskIdAndEncodedExtTicketId()
        {
            const string kExtTicketPayload = "<img src=x onerror=\"alert(1)\">'";
            WfReqTask existingTask = new()
            {
                Id = 901,
                TicketId = 77,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = RequestFwChangePopupTestApiConn.kInProgressStateId,
                Title = "Existing request"
            };
            existingTask.SetAddInfo(AdditionalInfoKeys.ExtIcketId, kExtTicketPayload);
            RequestFwChangePopupTestApiConn apiConn = new()
            {
                LatestTicket = new WfTicket
                {
                    Id = 77,
                    StateId = RequestFwChangePopupTestApiConn.kInProgressStateId,
                    CreationDate = new DateTime(2026, 5, 7, 10, 0, 0, DateTimeKind.Utc),
                    Tasks = [existingTask]
                }
            };
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("Existing request")));

            string idCellText = component.FindAll("td").Single(cell => cell.TextContent.Contains("Task: 901")).TextContent;
            Assert.Multiple(() =>
            {
                Assert.That(TicketIdRowText(component), Does.Contain("77"));
                Assert.That(component.FindAll("th").Any(header => header.TextContent.Contains("Ticket/task IDs")), Is.True);
                Assert.That(component.FindAll("th").Any(header => header.TextContent.Contains("External ticket number")), Is.False);
                Assert.That(idCellText, Does.Contain("External ticket number: " + kExtTicketPayload));
                Assert.That(component.FindAll("img[src='x']"), Is.Empty, "the external ticket id is displayed as text");
                Assert.That(component.FindAll("[onerror]"), Is.Empty);
                Assert.That(component.Markup, Does.Contain("&lt;img src=x onerror="));
            });
        }

        [Test]
        public void FinishedRequest_ShowsNoTicketIdForNewlyPlannedTasks()
        {
            WfReqTask finishedTask = new()
            {
                Id = 901,
                TicketId = 77,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 90,
                Title = "Finished request"
            };
            RequestFwChangePopupTestApiConn apiConn = new()
            {
                LatestTicket = new WfTicket
                {
                    Id = 77,
                    StateId = 90,
                    CreationDate = new DateTime(2026, 5, 7, 10, 0, 0, DateTimeKind.Utc),
                    Tasks = [finishedTask]
                }
            };
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True);
            });
            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("Finished request"));
                Assert.That(TicketIdRowText(component), Is.Null, "the planned tasks do not belong to the finished ticket");
                Assert.That(component.FindAll("td").Any(cell => cell.TextContent.Contains("Task: ")), Is.False);
            });
        }

        [Test]
        public async Task StartRequests_ShowsCreatedTicketIdAndTaskIds()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True));
            Assert.That(TicketIdRowText(component), Is.Null);
            SetPrivateProperty(component.Instance, "middlewareClient", null);

            await component.InvokeAsync(() => (Task)InvokePrivate(component.Instance, "StartRequests")!);
            component.Render();

            Assert.That(apiConn.CreatedTicket, Is.Not.Null);
            long createdTicketId = apiConn.CreatedTicket!.Id;
            long firstTaskId = apiConn.CreatedTicket.Tasks.First().Id;
            Assert.Multiple(() =>
            {
                Assert.That(TicketIdRowText(component), Does.Contain(createdTicketId.ToString()));
                Assert.That(component.FindAll("td").Any(cell => cell.TextContent.Contains($"Task: {firstTaskId}")), Is.True);
            });
        }

        private static string? TicketIdRowText(IRenderedComponent<RequestFwChangePopup> component)
        {
            return component.FindAll("div.form-group.row")
                .FirstOrDefault(row => row.TextContent.Contains("Ticket Id"))?.TextContent;
        }

        [Test]
        public void DisplayedWhenStateLoadingFails_HandlesErrorAndStopsProgress()
        {
            RequestFwChangePopupTestApiConn apiConn = new() { ThrowOnGetStates = true };
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);

            component.WaitForAssertion(() =>
            {
                Assert.That(apiConn.Queries, Does.Contain(RequestQueries.getStates));
                Assert.That(component.Markup, Does.Contain("Nothing to request!"));
            });
        }

        [Test]
        public void Close_ResetsDisplayAndNotifiesParent()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            bool displayChanged = true;

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(
                context,
                apiConn,
                userConfig,
                new() { Id = 7, Name = "App" },
                [CreateConnection(41)],
                value => displayChanged = value);

            component.Instance.GetType().GetMethod("Close", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(component.Instance, null);

            Assert.Multiple(() =>
            {
                Assert.That(displayChanged, Is.False);
                Assert.That(component.Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task StartRequests_WithWorkflowNotifications_CreatesTicketMarksConnectionsAndLogsHistory()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            bool displayChanged = false;
            int refreshCalls = 0;
            List<(string Title, string Message, bool Error)> messages = [];
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections = [CreateConnection(41)];

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(
                context,
                apiConn,
                userConfig,
                selectedApp,
                connections,
                value => displayChanged = value,
                _ =>
                {
                    refreshCalls++;
                    return Task.CompletedTask;
                });

            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True));

            SetPrivateProperty(component.Instance, "DisplayMessageInUi",
                new Action<Exception?, string, string, bool>((_, title, message, error) => messages.Add((title, message, error))));
            SetPrivateProperty(component.Instance, "middlewareClient", null);

            await (Task)InvokePrivate(component.Instance, "StartRequests")!;

            Assert.That(apiConn.NewTicketCalls, Is.EqualTo(1));

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.NewApprovalCalls, Is.Zero);
                Assert.That(displayChanged, Is.False);
            });
        }

        [Test]
        public async Task StartRequests_FullyIntegrated_CreatesTicketWithoutStartingTheProvisioning()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            List<(string Title, string Message, bool Error)> messages = [];
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections = [CreateConnection(41)];

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, selectedApp, connections);
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True));
            // the tasks are built in the notification mode, as the variance analysis of the full integration needs the
            // production data; the mode only decides at the end of the rollout
            userConfig.ModIntegrationMode = ModIntegrationMode.FullyIntegrated;
            SetPrivateProperty(component.Instance, "DisplayMessageInUi",
                new Action<Exception?, string, string, bool>((_, title, message, error) => messages.Add((title, message, error))));
            // without middleware client, starting the provisioning directly would fail with an error message
            SetPrivateProperty(component.Instance, "middlewareClient", null);

            await (Task)InvokePrivate(component.Instance, "StartRequests")!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.NewTicketCalls, Is.EqualTo(1));
                Assert.That(messages.Where(message => message.Error), Is.Empty);
                Assert.That(messages.Select(message => message.Title), Does.Contain(userConfig.GetText("U9020")));
            });
        }

        [Test]
        public async Task StartRequests_WithWorkflowNotifications_MarksOnlyUnrequestedConnections()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            bool displayChanged = true;
            int refreshCalls = 0;
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections =
            [
                CreateConnection(41),
                CreateConnection(42)
            ];
            connections[0].RequestedOnFw = true;

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(
                context,
                apiConn,
                userConfig,
                selectedApp,
                connections,
                value => displayChanged = value,
                _ =>
                {
                    refreshCalls++;
                    return Task.CompletedTask;
                });

            component.WaitForAssertion(() => Assert.That(component.FindAll("button.btn-primary").Any(button => !button.HasAttribute("disabled")), Is.True));
            await (Task)InvokePrivate(component.Instance, "StartRequests")!;

            Assert.That(apiConn.NewTicketCalls, Is.EqualTo(1));

            Assert.Multiple(() =>
            {
                Assert.That(connections[0].RequestedOnFw, Is.True);
                Assert.That(connections[1].RequestedOnFw, Is.True);
                Assert.That(apiConn.UpdateConnectionFwRequestedCalls, Is.EqualTo(1), "only the connection not requested before is marked");
                Assert.That(refreshCalls, Is.EqualTo(1));
                Assert.That(displayChanged, Is.True);
            });
        }

        [Test]
        public void DisplayTaskDetails_CoversAccessRuleDeleteAndGroupBranches()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);

            SetPrivateField(component.Instance, "ipProtos", new List<IpProtocol>
            {
                new() { Id = 6, Name = "tcp" }
            });
            SetPrivateField(component.Instance, "Devices", new List<Device>
            {
                new() { Id = 1, Name = "gw-1" }
            });

            WfReqTask accessTask = new()
            {
                TaskType = WfTaskType.access.ToString(),
                Comments =
                [
                    new WfCommentDataHelper(new WfComment { CommentText = "access-comment" })
                ],
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "src-group", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.destination.ToString(), GroupName = "dst-group", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), GroupName = "svc-group", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 443, PortEnd = 443, ProtoId = 6, RequestAction = RequestAction.create.ToString() }
                ]
            };

            WfReqTask ruleDeleteTask = new()
            {
                TaskType = WfTaskType.rule_delete.ToString(),
                Comments =
                [
                    new WfCommentDataHelper(new WfComment { CommentText = "rule-comment" })
                ],
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.rule.ToString(), DeviceId = 1, RuleUid = "ru-1", RequestAction = RequestAction.delete.ToString() },
                    new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "src-2", RequestAction = RequestAction.delete.ToString() },
                    new WfReqElement { Field = ElemFieldType.modelled_source.ToString(), GroupName = "m-src", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.destination.ToString(), GroupName = "dst-2", RequestAction = RequestAction.delete.ToString() },
                    new WfReqElement { Field = ElemFieldType.modelled_destination.ToString(), GroupName = "m-dst", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), GroupName = "svc-2", RequestAction = RequestAction.delete.ToString() }
                ]
            };

            WfReqTask groupModifyTask = new()
            {
                TaskType = WfTaskType.group_modify.ToString(),
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 22, ProtoId = 6, RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 23, ProtoId = 6, RequestAction = RequestAction.addAfterCreation.ToString() },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 24, ProtoId = 6, RequestAction = RequestAction.delete.ToString() }
                ]
            };

            string accessDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", accessTask)!;
            string ruleDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", ruleDeleteTask)!;
            string groupDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", groupModifyTask)!;
            string emptyDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", new WfReqTask { TaskType = "unsupported" })!;

            Assert.Multiple(() =>
            {
                Assert.That(accessDetails, Does.Contain("src-group"));
                Assert.That(accessDetails, Does.Contain("dst-group"));
                Assert.That(accessDetails, Does.Contain("svc-group"));
                Assert.That(accessDetails, Does.Contain("443"));
                Assert.That(accessDetails, Does.Contain("access-comment"));
                Assert.That(ruleDetails, Does.Contain("gw-1"));
                Assert.That(ruleDetails, Does.Contain("ru-1"));
                Assert.That(ruleDetails, Does.Contain("m-src"));
                Assert.That(ruleDetails, Does.Contain("modelled_destination: m-dst"));
                Assert.That(ruleDetails, Does.Contain("rule-comment"));
                Assert.That(groupDetails, Does.Contain("text-success"));
                Assert.That(groupDetails, Does.Contain("text-info"));
                Assert.That(groupDetails, Does.Contain("text-danger"));
                Assert.That(groupDetails, Does.Contain("22/tcp"));
                Assert.That(groupDetails, Does.Contain("23/tcp"));
                Assert.That(groupDetails, Does.Contain("24/tcp"));
                Assert.That(emptyDetails, Is.Empty);
            });
        }

        [Test]
        public void DisplayTaskDetails_ShowsTimeObjectsAndTheObjectsOfObjectTasks()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, [CreateConnection(41)]);
            SetPrivateField(component.Instance, "ipProtos", new List<IpProtocol> { new() { Id = 6, Name = "tcp" } });

            WfReqTask ruleModifyTask = new()
            {
                TaskType = WfTaskType.rule_modify.ToString(),
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = "ru-1", RequestAction = RequestAction.modify.ToString() },
                    new WfReqElement { Field = ElemFieldType.time.ToString(), Name = "<b>new</b>", RequestAction = RequestAction.create.ToString() },
                    new WfReqElement { Field = ElemFieldType.time.ToString(), Name = "old", RequestAction = RequestAction.delete.ToString() }
                ]
            };
            WfReqTask serviceTask = new()
            {
                TaskType = WfTaskType.object_create.ToString(),
                Elements = [new WfReqElement { Field = ElemFieldType.service.ToString(), Name = "tcp_800", Port = 800, ProtoId = 6, RequestAction = RequestAction.create.ToString() }]
            };
            WfReqTask timeTask = new()
            {
                TaskType = WfTaskType.object_create.ToString(),
                Elements =
                [
                    new WfReqElement
                    {
                        Field = ElemFieldType.time.ToString(), Name = "mod20261218", EndTime = new DateTime(2026, 12, 18, 22, 59, 0, DateTimeKind.Utc),
                        RequestAction = RequestAction.create.ToString()
                    }
                ]
            };

            string ruleDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", ruleModifyTask)!;
            string serviceDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", serviceTask)!;
            string timeDetails = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", timeTask)!;

            Assert.Multiple(() =>
            {
                Assert.That(ruleDetails, Does.Contain("time_object: &lt;b&gt;new&lt;/b&gt;, old (removed)"));
                Assert.That(ruleDetails, Does.Not.Contain("<b>new</b>"));
                Assert.That(serviceDetails, Is.EqualTo("service: tcp_800 (800/tcp)"));
                Assert.That(timeDetails, Does.StartWith("time_object: mod20261218 (until "));
            });
        }

        [Test]
        public void DisplayTaskDetails_ForGroupMembers_DoesNotDropUnknownRequestAction()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, new() { Id = 7, Name = "App" }, []);

            WfReqTask task = new()
            {
                TaskType = WfTaskType.group_create.ToString(),
                Elements =
                [
                    new()
            {
                RequestAction = RequestAction.unchanged.ToString(),
                Field = ElemFieldType.source.ToString(),
                Name = "unchanged-host",
                IpString = "192.0.2.20/32"
            },
            new()
            {
                RequestAction = "foreign-action",
                Field = ElemFieldType.source.ToString(),
                Name = "foreign-host",
                IpString = "192.0.2.21/32"
            }
                ]
            };

            string details = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", task)!;

            Assert.That(details, Does.Contain("<b>Current Members:</b>"));
            Assert.That(details, Does.Contain("unchanged-host"));
            Assert.That(details, Does.Contain("foreign-host"));
        }

        [Test]
        public void DisplayTaskDetails_ForGroupModify_GroupsNetworkMembersByRequestAction()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections = [];

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, selectedApp, connections);

            component.WaitForAssertion(() => Assert.That(apiConn.Queries, Does.Contain(StmQueries.getIpProtocols)));

            string details = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", CreateGroupModifyTask())!;

            Assert.That(details, Does.Contain("<b>Current Members:</b>"));
            Assert.That(details, Does.Contain("<b>Members to add:</b>"));
            Assert.That(details, Does.Contain("<b>Members to remove:</b>"));
            Assert.That(details, Does.Contain("current-host"));
            Assert.That(details, Does.Contain("new-host"));
            Assert.That(details, Does.Contain("requested-host"));
            Assert.That(details, Does.Contain("removed-host"));
            Assert.That(details, Does.Contain("class=\"text-success\""));
            Assert.That(details, Does.Contain("class=\"text-info\""));
            Assert.That(details, Does.Contain("class=\"text-danger\""));
        }

        [Test]
        public void DisplayTaskDetails_ForGroupCreate_ShowsServiceMembersToAddOnly()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections = [];

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, selectedApp, connections);

            component.WaitForAssertion(() => Assert.That(apiConn.Queries, Does.Contain(StmQueries.getIpProtocols)));

            string details = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", CreateServiceGroupCreateTask())!;

            Assert.That(details, Does.Not.Contain("<b>Current Members:</b>"));
            Assert.That(details, Does.Contain("<b>Members to add:</b>"));
            Assert.That(details, Does.Not.Contain("<b>Members to remove:</b>"));
            Assert.That(details, Does.Contain("443/tcp"));
            Assert.That(details, Does.Contain("class=\"text-success\""));
            Assert.That(details, Does.Not.Contain("MyServiceGroup"));
        }

        [Test]
        public void DisplayTaskDetails_ForServiceGroupModify_ShowsRemovedMembersByValuesElseByEncodedName()
        {
            RequestFwChangePopupTestApiConn apiConn = new();
            SimulatedUserConfig userConfig = CreateUserConfig();
            FwoOwner selectedApp = new() { Id = 7, Name = "App" };
            List<ModellingConnection> connections = [];
            WfReqTask task = new()
            {
                TaskType = WfTaskType.group_modify.ToString(),
                RequestAction = RequestAction.modify.ToString(),
                Elements =
                [
                    new() { RequestAction = RequestAction.delete.ToString(), Field = ElemFieldType.service.ToString(), Name = "tcp_22", Port = 22, ProtoId = 6, GroupName = "SG001" },
                    new() { RequestAction = RequestAction.delete.ToString(), Field = ElemFieldType.service.ToString(), Name = "old<b>\"'svc", GroupName = "SG001" }
                ]
            };

            using BunitContext context = new();
            IRenderedComponent<RequestFwChangePopup> component = RenderPopup(context, apiConn, userConfig, selectedApp, connections);

            component.WaitForAssertion(() => Assert.That(apiConn.Queries, Does.Contain(StmQueries.getIpProtocols)));

            string details = (string)InvokePrivate(component.Instance, "DisplayTaskDetails", task)!;

            Assert.Multiple(() =>
            {
                Assert.That(details, Does.Contain("<b>Members to remove:</b>"));
                Assert.That(details, Does.Contain("22/tcp"));
                Assert.That(details, Does.Contain("old&lt;b&gt;&quot;&#39;svc"));
                Assert.That(details, Does.Not.Contain("old<b>"));
            });
        }

        private static SimulatedUserConfig CreateUserConfig()
        {
            return new()
            {
                ModIntegrationMode = ModIntegrationMode.WorkflowNotifications,
                ReqPriorities = "[]",
                User = { Ownerships = [7], Roles = [Roles.Modeller] }
            };
        }

        private static ModellingConnection CreateConnection(int id)
        {
            return new()
            {
                Id = id,
                Name = $"Conn{id}",
                SourceAppRoles =
                [
                    new() { Content = new() { Id = 101, IdString = "AR1", Name = "AR1" } }
                ],
                DestinationAppServers =
                [
                    new() { Content = new() { Id = 201, Name = "Server1", Ip = "10.0.1.1/32" } }
                ],
                Services =
                [
                    new() { Content = new() { Id = 301, Name = "HTTPS", ProtoId = 6, Port = 443 } }
                ]
            };
        }

        private static WfReqTask CreateGroupModifyTask()
        {
            List<WfReqElement> elements =
            [
                new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = "current-host",
                    IpString = "192.0.2.10/32"
                },
                new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = "new-host",
                    IpString = "192.0.2.11/32"
                },
                new()
                {
                    RequestAction = RequestAction.addAfterCreation.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = "requested-host",
                    IpString = "192.0.2.12/32"
                },
                new()
                {
                    RequestAction = RequestAction.delete.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = "removed-host",
                    IpString = "192.0.2.13/32"
                }
            ];

            return new()
            {
                TaskType = WfTaskType.group_modify.ToString(),
                RequestAction = RequestAction.modify.ToString(),
                Elements = elements
            };
        }

        private static WfReqTask CreateServiceGroupCreateTask()
        {
            List<WfReqElement> elements =
            [
                new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = "https",
                    Port = 443,
                    ProtoId = 6,
                    GroupName = "MyServiceGroup"
                }
            ];

            return new()
            {
                TaskType = WfTaskType.group_create.ToString(),
                RequestAction = RequestAction.create.ToString(),
                Elements = elements
            };
        }

        private sealed class RequestFwChangePopupAuthStateProvider : AuthenticationStateProvider
        {
            private readonly ClaimsPrincipal principal;

            public RequestFwChangePopupAuthStateProvider(params string[] roles)
            {
                List<Claim> claims = [.. roles.Select(role => new Claim(ClaimTypes.Role, role))];
                principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(new AuthenticationState(principal));
            }
        }
    }

    internal sealed class RequestFwChangePopupTestApiConn : SimulatedApiConnection
    {
        public const int kInitializedStateId = 23;
        public const int kInProgressStateId = 24;
        public WfTicket? LatestTicket { get; set; }
        public WfTicket? CreatedTicket { get; private set; }
        public bool ThrowOnGetStates { get; set; }
        public List<string> Queries { get; } = [];
        public List<object?> Variables { get; } = [];
        public int NewTicketCalls { get; private set; }
        public int NewApprovalCalls { get; private set; }
        public int AddTicketIdCalls { get; private set; }
        public int UpdateConnectionFwRequestedCalls { get; private set; }
        public int AddHistoryEntryCalls { get; private set; }
        private readonly string stateMatrix = JsonSerializer.Serialize(new GlobalStateMatrix
        {
            GlobalMatrix =
            {
                [WorkflowPhases.request] = CreateMatrix(0, 1, 49, true),
                [WorkflowPhases.approval] = CreateMatrix(49, 60, 99, false),
                [WorkflowPhases.planning] = CreateMatrix(99, 110, 149, false),
                [WorkflowPhases.verification] = CreateMatrix(149, 160, 199, false),
                [WorkflowPhases.implementation] = CreateMatrix(49, 210, 249, false),
                [WorkflowPhases.review] = CreateMatrix(249, 260, 299, false),
                [WorkflowPhases.recertification] = CreateMatrix(299, 310, 349, false)
            }
        });

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == FWO.Api.Client.Queries.RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes)
            {
                return StateMatrixConfigurationTestHelper.AnswerForAllTaskTypes<QueryResponseType>(this);
            }
            Queries.Add(query);
            Variables.Add(variables);
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol> { new() { Id = 6, Name = "tcp" } });
            }
            if (query == DeviceQueries.getDeviceDetails)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Device>());
            }
            if (query == OwnerQueries.getOwners)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FwoOwner>());
            }
            if (query == RequestQueries.getStates)
            {
                if (ThrowOnGetStates)
                {
                    throw new HttpRequestException("state loading failed");
                }
                return Task.FromResult((QueryResponseType)(object)new List<WfState>
                {
                    new() { Id = kInitializedStateId, Name = "Initialized" },
                    new() { Id = kInProgressStateId, Name = "In progress" },
                    new() { Id = 90, Name = "Done" },
                    new() { Id = 91, Name = "Rejected" }
                });
            }
            if (query == RequestQueries.getExtStates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<WfExtState>
                {
                    new() { Name = ExtStates.ExtReqInitialized.ToString(), StateId = kInitializedStateId },
                    new() { Name = ExtStates.ExtReqInProgress.ToString(), StateId = kInProgressStateId },
                    new() { Name = ExtStates.ExtReqDone.ToString(), StateId = 90 },
                    new() { Name = ExtStates.ExtReqRejected.ToString(), StateId = 91 }
                });
            }
            if (query == RequestQueries.getActiveStateMatrixConfiguration)
            {
                return Task.FromResult((QueryResponseType)(object)StateMatrixConfigurationTestHelper.FromLegacyJson(stateMatrix));
            }
            if (query == RequestQueries.newTicket)
            {
                NewTicketCalls++;
                WfTicketWriter requestTasks = GetVariable<WfTicketWriter>(variables, "requestTasks");
                CreatedTicket = BuildCreatedTicket(variables, requestTasks, 100 + NewTicketCalls);
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = CreatedTicket.Id }] });
            }
            if (query == RequestQueries.newApproval)
            {
                NewApprovalCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 900 + NewApprovalCalls }] });
            }
            if (query == ExtRequestQueries.getLatestTicketId)
            {
                List<TicketId> ticketIds = LatestTicket != null ? [new() { Id = LatestTicket.Id }] : [];
                return Task.FromResult((QueryResponseType)(object)ticketIds);
            }
            if (query == RequestQueries.getTicketById)
            {
                if (CreatedTicket != null)
                {
                    return Task.FromResult((QueryResponseType)(object)CreatedTicket);
                }
                if (LatestTicket != null)
                {
                    return Task.FromResult((QueryResponseType)(object)LatestTicket);
                }
                return Task.FromResult((QueryResponseType)(object)new WfTicket());
            }
            if (query == ExtRequestQueries.addTicketId)
            {
                AddTicketIdCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = GetVariable<long>(variables, "ticketId") }] });
            }
            if (query == ModellingQueries.updateConnectionFwRequested)
            {
                UpdateConnectionFwRequestedCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { AffectedRows = 1 }] });
            }
            if (query == ModellingQueries.addHistoryEntry)
            {
                AddHistoryEntryCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] });
            }
            if (query == ModellingQueries.getHistoryForApp)
            {
                return Task.FromResult((QueryResponseType)(object)new List<ModellingHistoryEntry>());
            }
            throw new AssertionException($"Unexpected query: {query}");
        }

        public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(
            Action<Exception> exceptionHandler,
            GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler,
            string subscription,
            object? variables = null,
            string? operationName = null)
        {
            GraphQLHttpClient graphQlClient = new(
                new GraphQLHttpClientOptions(),
                new GraphQL.Client.Serializer.SystemTextJson.SystemTextJsonSerializer(),
                new HttpClient());
            GraphQLRequest request = new(subscription)
            {
                OperationName = operationName
            };
            return new SimulatedApiSubscription<SubscriptionResponseType>(this, graphQlClient, request, exceptionHandler, subscriptionUpdateHandler);
        }

        private static WfTicket BuildCreatedTicket(object? variables, WfTicketWriter writer, long ticketId)
        {
            WfTicket ticket = new()
            {
                Id = ticketId,
                Title = GetVariable<string>(variables, "title"),
                StateId = GetVariable<int>(variables, "state"),
                Reason = GetOptionalVariable<string>(variables, "reason") ?? "",
                Priority = GetOptionalVariable<int?>(variables, "priority"),
                Locked = GetVariable<bool>(variables, "locked"),
                Requester = new UiUser { DbId = GetOptionalVariable<int?>(variables, "requesterId") ?? 0, Name = "Requester" }
            };

            long taskId = ticketId * 10;
            foreach (WfReqTaskWriter taskWriter in writer.Tasks)
            {
                WfReqTask task = new()
                {
                    Id = ++taskId,
                    TicketId = ticketId,
                    Title = taskWriter.Title,
                    TaskNumber = taskWriter.TaskNumber,
                    StateId = taskWriter.StateId,
                    TaskType = taskWriter.TaskType,
                    RequestAction = taskWriter.RequestAction,
                    Reason = taskWriter.Reason,
                    AdditionalInfo = taskWriter.AdditionalInfo,
                    ManagementId = taskWriter.ManagementId,
                    Locked = taskWriter.Locked
                };
                task.Elements.AddRange(taskWriter.Elements.WfElementList.Select(element => new WfReqElement
                {
                    Field = element.Field,
                    RequestAction = element.RequestAction,
                    DeviceId = element.DeviceId,
                    RuleUid = element.RuleUid
                }));
                ticket.Tasks.Add(task);
            }
            return ticket;
        }

        private static StateMatrix CreateMatrix(int input, int started, int end, bool active)
        {
            return new StateMatrix
            {
                Matrix =
                {
                    [0] = [0, 1, 7, 49],
                    [1] = [1, 7, 49],
                    [7] = [7, 49],
                    [49] = [49],
                    [249] = [249]
                },
                DerivedStates =
                {
                    [0] = 0,
                    [1] = 1,
                    [7] = 7,
                    [49] = 49,
                    [249] = 249
                },
                LowestInputState = input,
                LowestStartedState = started,
                LowestEndState = end,
                Active = active
            };
        }

        /// <summary>Reads a variable that may be null, e.g. an optional priority; null if it is null.</summary>
        private static TValue? GetOptionalVariable<TValue>(object? variables, string propertyName)
        {
            object? value = variables is IDictionary<string, object?> dictionary
                ? dictionary[propertyName]
                : variables?.GetType().GetProperties().First(p => p.Name == propertyName).GetValue(variables, null);
            return value is TValue typedValue ? typedValue : default;
        }

        private static TValue GetVariable<TValue>(object? variables, string propertyName)
        {
            object? value = variables is IDictionary<string, object?> dictionary
                ? dictionary[propertyName]
                : variables?.GetType().GetProperties().First(p => p.Name == propertyName).GetValue(variables, null);
            return value is TValue typedValue ? typedValue : throw new AssertionException($"Variable {propertyName} missing");
        }

    }
}
