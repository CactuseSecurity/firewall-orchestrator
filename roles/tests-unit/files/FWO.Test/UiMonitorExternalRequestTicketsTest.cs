using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiMonitorExternalRequestTicketsTest
    {
        private static MethodInfo GetPrivateMethod(string name, params Type[] parameterTypes)
        {
            return typeof(MonitorExternalRequestTickets).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance, null, parameterTypes, null)
                ?? throw new MissingMethodException(typeof(MonitorExternalRequestTickets).FullName, name);
        }

        private static T GetPrivateField<T>(MonitorExternalRequestTickets component, string fieldName)
        {
            FieldInfo? field = typeof(MonitorExternalRequestTickets).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorExternalRequestTickets).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static T GetPrivateProperty<T>(MonitorExternalRequestTickets component, string propertyName)
        {
            PropertyInfo? property = typeof(MonitorExternalRequestTickets).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorExternalRequestTickets).FullName, propertyName);
            }
            return (T)property.GetValue(component)!;
        }

        private static void SetPrivateProperty(MonitorExternalRequestTickets component, string propertyName, object? value)
        {
            PropertyInfo? property = typeof(MonitorExternalRequestTickets).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorExternalRequestTickets).FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        private static MonitorExternalRequestTickets RenderComponent(MonitorExternalRequestTicketsApiConn apiConn)
        {
            return RenderPage(apiConn).Instance;
        }

        private static IRenderedComponent<MonitorExternalRequestTickets> RenderPage(MonitorExternalRequestTicketsApiConn apiConn, string executionMode)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles.Add(executionMode);
            userConfig.SetExecutionMode(executionMode);
            return RenderPage(apiConn, userConfig);
        }

        private static IRenderedComponent<MonitorExternalRequestTickets> RenderPage(MonitorExternalRequestTicketsApiConn apiConn, UserConfig? userConfig = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(userConfig ?? new SimulatedUserConfig());
            context.Services.AddScoped<DomEventService>();

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorExternalRequestTickets>());
            return component.FindComponent<MonitorExternalRequestTickets>();
        }

        [Test]
        public void OnInitializedAsync_LoadsOwnersTicketsAndStateMatrix()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.StateQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.WorkflowConfigurationQueryCount, Is.GreaterThan(0));
                Assert.That(GetPrivateField<bool>(component, "InitComplete"), Is.True);
                Assert.That(GetPrivateField<List<FwoOwner>>(component, "allOwners"), Has.Count.EqualTo(2));
                Assert.That(GetPrivateField<FwoOwner>(component, "actOwner").Id, Is.EqualTo(2));
                Assert.That(GetPrivateField<List<OwnerTicket>>(component, "ownerTickets"), Has.Count.EqualTo(2));
                Assert.That(GetPrivateField<List<OwnerTicket>>(component, "ownerTickets")[0].Ticket.Id, Is.EqualTo(30));
                Assert.That(GetPrivateField<List<ExternalRequest>>(component, "relevantRequests"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<StateMatrix>(component, "MasterStateMatrix").LowestEndState, Is.EqualTo(50));
            });
        }

        [Test]
        public void OnInitializedAsync_WithNoOwners_SkipsOwnerSpecificQueries()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            apiConn.Owners.Clear();

            MonitorExternalRequestTickets component = RenderComponent(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(0));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(0));
                Assert.That(GetPrivateField<bool>(component, "InitComplete"), Is.True);
                Assert.That(GetPrivateField<List<FwoOwner>>(component, "allOwners"), Is.Empty);
            });
        }

        [Test]
        public async Task InitData_RefreshesSelectedOwnerAndRequests()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            FwoOwner alternateOwner = new()
            {
                Id = 77,
                Name = "Owner 77"
            };

            await (Task)GetPrivateMethod("InitData", typeof(FwoOwner)).Invoke(component, new object[] { alternateOwner })!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<FwoOwner>(component, "actOwner").Id, Is.EqualTo(77));
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task InitData_WhenOwnerTicketLookupFails_ReportsFetchDataError()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];

            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));
            apiConn.ThrowOnOwnerTicketQuery = true;

            await (Task)GetPrivateMethod("InitData", typeof(FwoOwner)).Invoke(component, new object[]
            {
                new FwoOwner
                {
                    Id = 77,
                    Name = "Broken owner"
                }
            })!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(new SimulatedUserConfig().GetText("fetch_data")));
                Assert.That(messages[0].Message, Is.Empty);
                Assert.That(messages[0].ErrorFlag, Is.True);
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
            });
        }

        [Test]
        public async Task InitData_WhenRequestLookupFails_ReportsFetchDataError()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<Exception?> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            apiConn.ThrowOnOpenRequestQuery = true;

            await (Task)GetPrivateMethod("InitData", typeof(FwoOwner)).Invoke(component,
                [new FwoOwner { Id = 77, Name = "Owner 77" }])!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0], Is.TypeOf<InvalidOperationException>());
            });
        }

        [Test]
        public async Task SendReinitRequest_WhenMiddlewareReturnsError_ReportsReinitError()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new AlwaysFailMiddlewareHandler());

            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));
            SetPrivateProperty(component, "middlewareClient", middlewareClient);
            GetPrivateMethod("RequestReInit", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(88, 49)
            });

            await (Task)GetPrivateMethod("SendReinitRequest").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(new SimulatedUserConfig().GetText("reinit_ext_request")));
                Assert.That(messages[0].Message, Is.EqualTo(new SimulatedUserConfig().GetText("E9101")));
                Assert.That(messages[0].ErrorFlag, Is.True);
            });
        }

        [Test]
        public async Task SendReinitRequest_WhenMiddlewareSucceeds_AcceptsRequest()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, "true"));
            SetPrivateProperty(component, "middlewareClient", middlewareClient);
            GetPrivateMethod("RequestReInit", typeof(OwnerTicket)).Invoke(component, [CreateOwnerTicket(90, 49)]);
            List<string> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, title, _, error) =>
            {
                if (error)
                {
                    errors.Add(title);
                }
            }));

            await (Task)GetPrivateMethod("SendReinitRequest").Invoke(component, null)!;

            Assert.That(errors, Is.Empty);
        }

        [Test]
        public async Task SendReinitRequest_WhenSelectedTicketIsMissing_ReportsException()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<Exception?> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            typeof(MonitorExternalRequestTickets).GetField("actOwnerTicket", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(component, null);

            await (Task)GetPrivateMethod("SendReinitRequest").Invoke(component, null)!;

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Is.TypeOf<NullReferenceException>());
        }

        [Test]
        public async Task SendCloseTicket_WhenPromotionCannotResolveExternalState_ReportsRejectError()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, "true"));
            SimulatedUserConfig userConfig = new();

            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));
            SetPrivateProperty(component, "middlewareClient", middlewareClient);
            apiConn.TicketById = new WfTicket
            {
                Id = 89,
                StateId = 49
            };
            GetPrivateMethod("RequestClose", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(89, 49)
            });

            await (Task)GetPrivateMethod("SendCloseTicket").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(messages.Exists(message => message.Title == userConfig.GetText("reject_ticket")), Is.True);
                (Exception? Exception, string Title, string Message, bool ErrorFlag) rejectMessage =
                    messages.Find(message => message.Title == userConfig.GetText("reject_ticket"));
                Assert.That(rejectMessage.Message, Is.EqualTo(userConfig.GetText("E9103")));
                Assert.That(rejectMessage.ErrorFlag, Is.True);
            });
        }

        [Test]
        public async Task SendCloseTicket_WhenAuthenticationIsMissing_ReportsException()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            List<Exception?> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            SetPrivateProperty(component, "authenticationStateTask", null);

            await (Task)GetPrivateMethod("SendCloseTicket").Invoke(component, null)!;

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Is.TypeOf<NullReferenceException>());
        }

        [Test]
        public async Task ReInitTicket_ClosesConfirmationAndReloadsOwnerTickets()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            IRenderedComponent<MonitorExternalRequestTickets> page = RenderPage(apiConn);
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new AlwaysFailMiddlewareHandler());
            SetPrivateProperty(page.Instance, "middlewareClient", middlewareClient);
            GetPrivateMethod("RequestReInit", typeof(OwnerTicket)).Invoke(page.Instance, [CreateOwnerTicket(88, 49)]);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("ReInitTicket").Invoke(page.Instance, Array.Empty<object>())!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(GetPrivateField<bool>(page.Instance, "ReInitMode"), Is.False);
                Assert.That(GetPrivateField<bool>(page.Instance, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task CloseTicket_ClosesConfirmationAndReloadsOwnerTickets()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            IRenderedComponent<MonitorExternalRequestTickets> page = RenderPage(apiConn);
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, "true"));
            SetPrivateProperty(page.Instance, "middlewareClient", middlewareClient);
            GetPrivateMethod("RequestClose", typeof(OwnerTicket)).Invoke(page.Instance, [CreateOwnerTicket(89, 49)]);
            apiConn.TicketById = new WfTicket { Id = 89, StateId = 49 };

            await page.InvokeAsync(() => (Task)GetPrivateMethod("CloseTicket").Invoke(page.Instance, Array.Empty<object>())!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OwnerTicketQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(GetPrivateField<bool>(page.Instance, "CloseTicketMode"), Is.False);
                Assert.That(GetPrivateField<bool>(page.Instance, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task TicketRows_AndDetailsDialog_RenderActionsAndTasks()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            OwnerTicket ticket = CreateOwnerTicket(40, 20);
            ticket.Ticket.Tasks.Add(new WfReqTask { Id = 4, TaskNumber = 1, Title = "Task title", StateId = 20 });
            apiConn.OwnerTickets.Add(ticket);
            apiConn.OwnerTickets.Add(CreateOwnerTicket(41, 50));
            IRenderedComponent<MonitorExternalRequestTickets> page = RenderPage(apiConn, Roles.Admin);

            await page.InvokeAsync(() => GetPrivateMethod("Details", typeof(OwnerTicket)).Invoke(page.Instance, [ticket]));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<PageSizeComponent>(), Has.Count.EqualTo(1));
                Assert.That(page.Markup, Does.Contain("Task title"));
                Assert.That(page.Markup, Does.Contain("Owner 2"));
            });
        }

        [Test]
        public void ReInitPossible_RespectsStateThresholdAndRelevantRequests()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);

            bool possibleWithoutRequest = (bool)GetPrivateMethod("ReInitPossible", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(10, 49)
            })!;
            bool possibleWithRelevantRequest = (bool)GetPrivateMethod("ReInitPossible", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(30, 49)
            })!;
            bool possibleAtLimit = (bool)GetPrivateMethod("ReInitPossible", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(40, 50)
            })!;

            Assert.Multiple(() =>
            {
                Assert.That(possibleWithoutRequest, Is.True);
                Assert.That(possibleWithRelevantRequest, Is.False);
                Assert.That(possibleAtLimit, Is.False);
            });
        }

        [Test]
        public void ClosePossible_UsesStateLimit()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);

            bool closeAllowed = (bool)GetPrivateMethod("ClosePossible", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(10, 49)
            })!;
            bool closeBlocked = (bool)GetPrivateMethod("ClosePossible", typeof(OwnerTicket)).Invoke(component, new object[]
            {
                CreateOwnerTicket(11, 50)
            })!;

            Assert.Multiple(() =>
            {
                Assert.That(closeAllowed, Is.True);
                Assert.That(closeBlocked, Is.False);
            });
        }

        [Test]
        public void RequestReInit_StoresSelectedTicketAndOpensDialog()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            OwnerTicket ownerTicket = CreateOwnerTicket(15, 49);

            GetPrivateMethod("RequestReInit", typeof(OwnerTicket)).Invoke(component, new object[] { ownerTicket });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<OwnerTicket>(component, "actOwnerTicket").Ticket.Id, Is.EqualTo(15));
                Assert.That(GetPrivateField<bool>(component, "ReInitMode"), Is.True);
            });
        }

        [Test]
        public void RequestClose_StoresSelectedTicketAndOpensDialog()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            OwnerTicket ownerTicket = CreateOwnerTicket(16, 49);

            GetPrivateMethod("RequestClose", typeof(OwnerTicket)).Invoke(component, new object[] { ownerTicket });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<OwnerTicket>(component, "actOwnerTicket").Ticket.Id, Is.EqualTo(16));
                Assert.That(GetPrivateField<bool>(component, "CloseTicketMode"), Is.True);
            });
        }

        [Test]
        public async Task Details_ShowsTheCreationDateInTheZoneAndFormatOfTheUser()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            IRenderedComponent<MonitorExternalRequestTickets> page = RenderPage(apiConn, new SimulatedUserConfig
            {
                InstallationTimeZone = "Europe/Berlin",
                UserTimeZone = "America/New_York",
                DateTimeFormat = "mdy"
            });
            OwnerTicket ownerTicket = CreateOwnerTicket(18, 49);
            ownerTicket.Ticket.CreationDate = new DateTime(2026, 12, 14, 16, 17, 4, DateTimeKind.Utc);

            object[] arguments = [ownerTicket];
            await page.InvokeAsync(() => GetPrivateMethod("Details", typeof(OwnerTicket)).Invoke(page.Instance, arguments));
            page.Render();

            Assert.That(page.Markup, Does.Contain("12/14/2026 11:17:04 AM -05:00"));
        }

        [Test]
        public void Details_OpensTicketDialogAndCloseClosesIt()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);
            OwnerTicket ownerTicket = CreateOwnerTicket(18, 49);

            GetPrivateMethod("Details", typeof(OwnerTicket)).Invoke(component, new object[] { ownerTicket });
            Assert.That(GetPrivateField<bool>(component, "DetailsMode"), Is.True);

            GetPrivateMethod("Close").Invoke(component, Array.Empty<object>());
            Assert.That(GetPrivateField<bool>(component, "DetailsMode"), Is.False);
        }

        [Test]
        public void UpdatePageSize_StoresValue()
        {
            MonitorExternalRequestTicketsApiConn apiConn = new();
            MonitorExternalRequestTickets component = RenderComponent(apiConn);

            GetPrivateMethod("UpdatePageSize", typeof(int)).Invoke(component, new object[] { 37 });

            Assert.That(GetPrivateProperty<int>(component, "PageSize"), Is.EqualTo(37));
        }

        private static OwnerTicket CreateOwnerTicket(long ticketId, int stateId)
        {
            return new OwnerTicket
            {
                Owner = new FwoOwner
                {
                    Id = 2,
                    Name = "Owner 2"
                },
                Ticket = new WfTicket
                {
                    Id = ticketId,
                    StateId = stateId,
                    CreationDate = new DateTime(2026, 1, 1)
                }
            };
        }
    }

    internal sealed class AlwaysFailMiddlewareHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{\"error\":\"failed\"}", System.Text.Encoding.UTF8, "application/json"),
                ReasonPhrase = "Internal Server Error"
            });
        }
    }

    internal sealed class MonitorExternalRequestTicketsApiConn : SimulatedApiConnection
    {
        public int StateQueryCount { get; private set; }
        public int OwnerQueryCount { get; private set; }
        public int OwnerTicketQueryCount { get; private set; }
        public int OpenRequestQueryCount { get; private set; }
        public int WorkflowConfigurationQueryCount { get; private set; }
        public bool ThrowOnOwnerTicketQuery { get; set; }
        public bool ThrowOnOpenRequestQuery { get; set; }

        public List<WfState> States { get; } = [];
        public List<FwoOwner> Owners { get; } = [];
        public List<OwnerTicket> OwnerTickets { get; } = [];
        public List<ExternalRequest> RelevantRequests { get; } = [];
        public WfTicket TicketById { get; set; } = new();
        public List<WfExtState> ExtStates { get; } = [];

        public MonitorExternalRequestTicketsApiConn()
        {
            States.Add(new WfState { Id = 0, Name = "Zero" });
            States.Add(new WfState { Id = 20, Name = "Twenty" });
            States.Add(new WfState { Id = 49, Name = "FortyNine" });
            States.Add(new WfState { Id = 50, Name = "Fifty" });

            Owners.Add(new FwoOwner { Id = 2, Name = "Owner 2" });
            Owners.Add(new FwoOwner { Id = 1, Name = "Owner 1" });

            OwnerTickets.Add(CreateOwnerTicket(10, 49));
            OwnerTickets.Add(CreateOwnerTicket(30, 20));

            RelevantRequests.Add(new ExternalRequest
            {
                Id = 1,
                TicketId = 30,
                ExtRequestState = global::FWO.Data.ExtStates.ExtReqRequested.ToString()
            });
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == FWO.Api.Client.Queries.RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes)
            {
                return StateMatrixConfigurationTestHelper.AnswerForAllTaskTypes<QueryResponseType>(this);
            }
            if (typeof(QueryResponseType) == typeof(List<WfState>) && query == RequestQueries.getStates)
            {
                StateQueryCount++;
                return Task.FromResult((QueryResponseType)(object)States);
            }

            if (typeof(QueryResponseType) == typeof(List<FwoOwner>) && query == OwnerQueries.getOwnersWithConn)
            {
                OwnerQueryCount++;
                return Task.FromResult((QueryResponseType)(object)Owners);
            }

            if (typeof(QueryResponseType) == typeof(List<OwnerTicket>) && query == MonitorQueries.getOwnerTickets)
            {
                OwnerTicketQueryCount++;
                if (ThrowOnOwnerTicketQuery)
                {
                    throw new InvalidOperationException("Owner ticket lookup failed");
                }
                return Task.FromResult((QueryResponseType)(object)OwnerTickets);
            }

            if (typeof(QueryResponseType) == typeof(List<ExternalRequest>) && query == ExtRequestQueries.getOpenRequests)
            {
                OpenRequestQueryCount++;
                if (ThrowOnOpenRequestQuery)
                {
                    throw new InvalidOperationException("Open request lookup failed");
                }
                return Task.FromResult((QueryResponseType)(object)RelevantRequests);
            }

            if (typeof(QueryResponseType) == typeof(WfTicket) && query == RequestQueries.getTicketById)
            {
                return Task.FromResult((QueryResponseType)(object)TicketById);
            }

            if (typeof(QueryResponseType) == typeof(List<WfExtState>) && query == RequestQueries.getExtStates)
            {
                return Task.FromResult((QueryResponseType)(object)ExtStates);
            }

            if (typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>)
                && (query == RequestQueries.getActiveStateMatrixConfiguration || query == RequestQueries.getStateMatrixConfigurationByName))
            {
                WorkflowConfigurationQueryCount++;
                return Task.FromResult((QueryResponseType)(object)new List<WorkflowConfiguration> { CreateWorkflowConfiguration() });
            }

            throw new NotImplementedException();
        }

        private static WorkflowConfiguration CreateWorkflowConfiguration()
        {
            WorkflowConfiguration configuration = new()
            {
                Id = 1,
                Name = "Test configuration",
                IsActive = true
            };

            WorkflowConfigurationPhase phase = new()
            {
                TaskType = WfTaskType.master.ToString(),
                Phase = WorkflowPhases.request.ToString(),
                PhaseMatrixId = 1,
                PhaseMatrix = new StateMatrixPhase
                {
                    Id = 1,
                    Name = "Request phase",
                    Phase = WorkflowPhases.request.ToString(),
                    Active = true,
                    LowestInputState = 0,
                    LowestStartState = 1,
                    LowestEndState = 50,
                    DerivedStates =
                    [
                        new StateMatrixDerivedState
                        {
                            FromStateId = 0,
                            DerivedStateId = 0
                        }
                    ]
                }
            };

            configuration.Phases.Add(phase);
            return configuration;
        }

        private static OwnerTicket CreateOwnerTicket(long ticketId, int stateId)
        {
            return new OwnerTicket
            {
                Owner = new FwoOwner
                {
                    Id = 2,
                    Name = "Owner 2"
                },
                Ticket = new WfTicket
                {
                    Id = ticketId,
                    StateId = stateId,
                    CreationDate = new DateTime(2026, 1, 1)
                }
            };
        }
    }
}
