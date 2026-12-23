using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiMonitorExternalRequestsTest
    {
        private static MethodInfo GetPrivateMethod(string name, params Type[] parameterTypes)
        {
            return typeof(MonitorExternalRequests).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance, null, parameterTypes, null)
                ?? throw new MissingMethodException(typeof(MonitorExternalRequests).FullName, name);
        }

        private static T GetPrivateField<T>(MonitorExternalRequests component, string fieldName)
        {
            FieldInfo? field = typeof(MonitorExternalRequests).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorExternalRequests).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static T GetPrivateProperty<T>(MonitorExternalRequests component, string propertyName)
        {
            PropertyInfo? property = typeof(MonitorExternalRequests).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorExternalRequests).FullName, propertyName);
            }
            return (T)property.GetValue(component)!;
        }

        private static void SetPrivateProperty(MonitorExternalRequests component, string propertyName, object? value)
        {
            PropertyInfo? property = typeof(MonitorExternalRequests).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorExternalRequests).FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        private static MonitorExternalRequests RenderComponent(MonitorExternalRequestsApiConn apiConn)
        {
            return RenderPage(apiConn).FindComponent<MonitorExternalRequests>().Instance;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderPage(MonitorExternalRequestsApiConn apiConn, string executionMode)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles.Add(executionMode);
            userConfig.SetExecutionMode(executionMode);
            return RenderPage(apiConn, userConfig);
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderPage(MonitorExternalRequestsApiConn apiConn, UserConfig? userConfig = null)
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

            return context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorExternalRequests>());
        }

        [Test]
        public void OnInitializedAsync_LoadsRelevantRequestsAndSortsDescending()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(10, ExtStates.ExtReqRequested, false));
            apiConn.OpenRequests.Add(CreateRequest(20, ExtStates.ExtReqInProgress, true));

            MonitorExternalRequests component = RenderComponent(apiConn);

            List<ExternalRequest> storedRequests = GetPrivateField<List<ExternalRequest>>(component, "openRequests");
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastRequestedStates, Has.Count.EqualTo(7));
                Assert.That(apiConn.LastRequestedStates[0], Is.EqualTo(ExtStates.ExtReqInitialized.ToString()));
                Assert.That(apiConn.LastRequestedStates[6], Is.EqualTo(ExtStates.ExtReqDiscarded.ToString()));
                Assert.That(GetPrivateField<bool>(component, "InitComplete"), Is.True);
                Assert.That(GetPrivateField<bool>(component, "displayAll"), Is.False);
                Assert.That(storedRequests, Has.Count.EqualTo(2));
                Assert.That(storedRequests[0].Id, Is.EqualTo(20));
                Assert.That(storedRequests[1].Id, Is.EqualTo(10));
            });
        }

        [Test]
        public async Task FetchData_WhenOpenRequestLookupFails_ReportsFetchDataError()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.ThrowOnOpenRequestQuery = true;
            MonitorExternalRequests component = RenderComponent(apiConn);
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];

            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));

            await (Task)GetPrivateMethod("FetchData").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(new SimulatedUserConfig().GetText("fetch_data")));
                Assert.That(messages[0].Message, Is.Empty);
                Assert.That(messages[0].ErrorFlag, Is.True);
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
            });
        }

        [Test]
        public async Task ChangeDisplay_TogglesAllStatesAndRefetches()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(5, ExtStates.ExtReqRequested, false));
            MonitorExternalRequests component = RenderComponent(apiConn);

            await (Task)GetPrivateMethod("ChangeDisplay").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(component, "displayAll"), Is.True);
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(apiConn.LastRequestedStates, Has.Count.EqualTo(9));
                Assert.That(apiConn.LastRequestedStates, Does.Contain(ExtStates.ExtReqAcknowledged.ToString()));
                Assert.That(apiConn.LastRequestedStates, Does.Contain(ExtStates.ExtReqAckRejected.ToString()));
            });
        }

        [Test]
        public void RequestChangeState_UsesAllowedStatesForRequestedRequest()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(12, ExtStates.ExtReqRequested, false));
            MonitorExternalRequests component = RenderComponent(apiConn);
            ExternalRequest request = CreateRequest(12, ExtStates.ExtReqRequested, false);

            GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(component, new object[] { request });

            List<ExtStates> availableStates = GetPrivateField<List<ExtStates>>(component, "availableStates");
            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<ExternalRequest>(component, "actRequest").Id, Is.EqualTo(12));
                Assert.That(availableStates, Has.Count.EqualTo(4));
                Assert.That(availableStates[0], Is.EqualTo(ExtStates.ExtReqRejected));
                Assert.That(availableStates[1], Is.EqualTo(ExtStates.ExtReqDone));
                Assert.That(availableStates[2], Is.EqualTo(ExtStates.ExtReqAckRejected));
                Assert.That(availableStates[3], Is.EqualTo(ExtStates.ExtReqAcknowledged));
                Assert.That(GetPrivateField<ExtStates>(component, "actState"), Is.EqualTo(ExtStates.ExtReqRejected));
                Assert.That(GetPrivateField<bool>(component, "ChangeStateMode"), Is.True);
            });
        }

        [Test]
        public void RequestChangeState_MapsAllowedStatesForKnownStates()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);

            Assert.Multiple(() =>
            {
                AssertRequestStateMapping(component, 101, ExtStates.ExtReqInitialized,
                [
                    ExtStates.ExtReqRejected,
                    ExtStates.ExtReqAckRejected,
                    ExtStates.ExtReqDiscarded
                ]);
                AssertRequestStateMapping(component, 102, ExtStates.ExtReqFailed,
                [
                    ExtStates.ExtReqRejected,
                    ExtStates.ExtReqAckRejected,
                    ExtStates.ExtReqDiscarded
                ]);
                AssertRequestStateMapping(component, 103, ExtStates.ExtReqRejected,
                [
                    ExtStates.ExtReqAckRejected
                ]);
                AssertRequestStateMapping(component, 104, ExtStates.ExtReqDone,
                [
                    ExtStates.ExtReqAcknowledged
                ]);
            });
        }

        [Test]
        public void Details_OpensRequestDialog()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(9, ExtStates.ExtReqFailed, false));
            MonitorExternalRequests component = RenderComponent(apiConn);
            ExternalRequest request = CreateRequest(9, ExtStates.ExtReqFailed, false);

            GetPrivateMethod("Details", typeof(ExternalRequest)).Invoke(component, new object[] { request });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<ExternalRequest>(component, "actRequest").Id, Is.EqualTo(9));
                Assert.That(GetPrivateField<bool>(component, "DetailsMode"), Is.True);
            });
        }

        [Test]
        public async Task Details_ShowsTheCreationDateInTheZoneAndFormatOfTheUser()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            IRenderedComponent<MonitorExternalRequests> page = RenderPage(apiConn, new SimulatedUserConfig
            {
                InstallationTimeZone = "Europe/Berlin",
                UserTimeZone = "America/New_York",
                DateTimeFormat = "mdy"
            }).FindComponent<MonitorExternalRequests>();
            ExternalRequest request = CreateRequest(9, ExtStates.ExtReqFailed, false);
            request.CreationDate = new DateTime(2026, 12, 14, 16, 17, 4, DateTimeKind.Utc);

            object[] arguments = [request];
            await page.InvokeAsync(() => GetPrivateMethod("Details", typeof(ExternalRequest)).Invoke(page.Instance, arguments));
            page.Render();

            Assert.That(page.Markup, Does.Contain("12/14/2026 11:17:04 AM -05:00"));
        }

        [Test]
        public async Task Details_RedactsAuthorizationOfTicketSystem()
        {
            const string encryptedAuthorization = "c2VjcmV0LWNpcGhlcnRleHQ=";
            MonitorExternalRequestsApiConn apiConn = new();
            IRenderedComponent<MonitorExternalRequests> page = RenderPage(apiConn).FindComponent<MonitorExternalRequests>();
            ExternalRequest request = CreateRequest(9, ExtStates.ExtReqFailed, false);
            request.ExtTicketSystem = $"{{\"Id\":1,\"Name\":\"Tufin\",\"Authorization\":\"{encryptedAuthorization}\",\"Url\":\"https://tufin\"}}";

            object[] arguments = [request];
            await page.InvokeAsync(() => GetPrivateMethod("Details", typeof(ExternalRequest)).Invoke(page.Instance, arguments));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(page.Markup, Does.Not.Contain(encryptedAuthorization));
                Assert.That(page.Markup, Does.Contain("****"));
                Assert.That(page.Markup, Does.Contain("https://tufin"));
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Unlock_QueriesResetAndRefreshes()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(44, ExtStates.ExtReqInProgress, true));
            SimulatedUserConfig userConfig = new();
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            MonitorExternalRequests component = RenderPage(apiConn, userConfig).FindComponent<MonitorExternalRequests>().Instance;
            ExternalRequest request = CreateRequest(44, ExtStates.ExtReqInProgress, true);

            string log = await ConsoleOutput.CaptureAsync(() => (Task)GetPrivateMethod("Unlock", typeof(ExternalRequest)).Invoke(component, new object[] { request })!);

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Unlocked external request id=44 (ticket id=144, task 44) by User: admin1 (DN: uid=admin1,dc=fworch)"));
                Assert.That(apiConn.UnlockQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastUnlockedId, Is.EqualTo(44));
                Assert.That(apiConn.LastUnlockedLocked, Is.False);
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Unlock_WhenApiFails_ReportsErrorWithoutRefreshing()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);
            List<Exception?> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            apiConn.ThrowOnUnlockQuery = true;

            await (Task)GetPrivateMethod("Unlock", typeof(ExternalRequest)).Invoke(component,
                [CreateRequest(44, ExtStates.ExtReqInProgress, true)])!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UnlockQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(1));
                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0], Is.TypeOf<InvalidOperationException>());
            });
        }

        [Test]
        public async Task PatchState_WhenMiddlewareReturnsError_ReportsChangeStateError()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new AlwaysFailMiddlewareHandler());

            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));
            SetPrivateProperty(component, "middlewareClient", middlewareClient);
            GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(component, new object[]
            {
                CreateRequest(55, ExtStates.ExtReqRequested, false)
            });

            await (Task)GetPrivateMethod("PatchState").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(new SimulatedUserConfig().GetText("change_state")));
                Assert.That(messages[0].Message, Is.EqualTo(new SimulatedUserConfig().GetText("E9102")));
                Assert.That(messages[0].ErrorFlag, Is.True);
            });
        }

        [Test]
        public async Task PatchState_WhenMiddlewareSucceeds_UpdatesStateAndRefreshes()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, "true"));
            SetPrivateProperty(component, "middlewareClient", middlewareClient);
            ExternalRequest request = CreateRequest(56, ExtStates.ExtReqRequested, false);
            GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(component, [request]);

            await (Task)GetPrivateMethod("PatchState").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(request.ExtRequestState, Is.EqualTo(ExtStates.ExtReqRejected.ToString()));
                Assert.That(apiConn.OpenRequestQueryCount, Is.EqualTo(2));
                Assert.That(GetPrivateField<bool>(component, "ChangeStateMode"), Is.False);
                Assert.That(GetPrivateField<bool>(component, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task PatchState_WhenActiveRequestIsMissing_ReportsExceptionAndClosesDialog()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);
            List<Exception?> errors = [];
            SetPrivateProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));
            GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(component,
                [CreateRequest(57, ExtStates.ExtReqRequested, false)]);
            typeof(MonitorExternalRequests).GetField("actRequest", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(component, null);

            await (Task)GetPrivateMethod("PatchState").Invoke(component, Array.Empty<object>())!;

            Assert.Multiple(() =>
            {
                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0], Is.TypeOf<NullReferenceException>());
                Assert.That(GetPrivateField<bool>(component, "ChangeStateMode"), Is.False);
                Assert.That(GetPrivateField<bool>(component, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task RequestRows_RenderActionsForActiveAndTerminalStates()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(11, ExtStates.ExtReqRequested, true));
            apiConn.OpenRequests.Add(CreateRequest(12, ExtStates.ExtReqDiscarded, false));
            apiConn.OpenRequests.Add(CreateRequest(13, ExtStates.ExtReqAcknowledged, false));
            apiConn.OpenRequests.Add(CreateRequest(14, ExtStates.ExtReqAckRejected, false));

            IRenderedComponent<MonitorExternalRequests> page = RenderPage(apiConn, Roles.Admin).FindComponent<MonitorExternalRequests>();
            await page.InvokeAsync(() => GetPrivateMethod("Details", typeof(ExternalRequest)).Invoke(page.Instance, [apiConn.OpenRequests[0]]));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<PageSizeComponent>(), Has.Count.EqualTo(1));
                Assert.That(page.Markup, Does.Contain("EXT-11"));
                Assert.That(page.Markup, Does.Contain("EXT-14"));
                Assert.That(page.Markup, Does.Contain("created"));
            });
        }

        [Test]
        public async Task ChangeStateDialog_RendersChoicesAndCancels()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            apiConn.OpenRequests.Add(CreateRequest(21, ExtStates.ExtReqRequested, false));
            IRenderedComponent<MonitorExternalRequests> page = RenderPage(apiConn, Roles.Admin).FindComponent<MonitorExternalRequests>();

            await page.InvokeAsync(() => GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(page.Instance, [apiConn.OpenRequests[0]]));
            page.Render();
            Assert.That(page.Markup, Does.Contain("ExtReqRejected"));

            page.Find("button.btn-sm.btn-secondary").Click();
            Assert.That(GetPrivateField<bool>(page.Instance, "ChangeStateMode"), Is.False);
        }

        [Test]
        public void UpdatePageSize_StoresValue()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);

            GetPrivateMethod("UpdatePageSize", typeof(int)).Invoke(component, new object[] { 37 });

            Assert.That(GetPrivateProperty<int>(component, "PageSize"), Is.EqualTo(37));
        }

        [Test]
        public void ConvertQuotes_ReplacesEscapedDoubleQuotes()
        {
            MonitorExternalRequestsApiConn apiConn = new();
            MonitorExternalRequests component = RenderComponent(apiConn);

            object[] arguments = new object[1];
            arguments[0] = @"{\u0022hello\u0022}";
            string converted = (string)GetPrivateMethod("ConvertQuotes", typeof(string)).Invoke(component, arguments)!;

            Assert.That(converted, Is.EqualTo("{\"hello\"}"));
        }

        private static ExternalRequest CreateRequest(long id, ExtStates state, bool locked)
        {
            return new ExternalRequest
            {
                Id = id,
                Owner = new FwoOwner
                {
                    Id = 1,
                    Name = "Owner"
                },
                TicketId = 100 + id,
                TaskNumber = (int)id,
                WaitCycles = 2,
                Attempts = 1,
                ExtTicketSystem = "system",
                ExtRequestType = "type",
                ExtRequestContent = @"{\u0022content\u0022}",
                ExtQueryVariables = "{}",
                ExtRequestState = state.ToString(),
                ExtTicketId = $"EXT-{id}",
                LastCreationResponse = "created",
                LastProcessingResponse = "processed",
                CreationDate = new DateTime(2026, 1, 1),
                Locked = locked
            };
        }

        private static void AssertRequestStateMapping(
            MonitorExternalRequests component,
            long requestId,
            ExtStates sourceState,
            List<ExtStates> expectedStates)
        {
            GetPrivateMethod("RequestChangeState", typeof(ExternalRequest)).Invoke(component, new object[]
            {
                CreateRequest(requestId, sourceState, false)
            });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<ExternalRequest>(component, "actRequest").Id, Is.EqualTo(requestId));
                Assert.That(GetPrivateField<List<ExtStates>>(component, "availableStates"), Is.EqualTo(expectedStates));
                Assert.That(GetPrivateField<ExtStates>(component, "actState"), Is.EqualTo(expectedStates[0]));
                Assert.That(GetPrivateField<bool>(component, "ChangeStateMode"), Is.True);
            });
        }
    }

    internal sealed class MonitorExternalRequestsApiConn : SimulatedApiConnection
    {
        public List<ExternalRequest> OpenRequests { get; } = [];
        public List<string> LastRequestedStates { get; private set; } = [];
        public int OpenRequestQueryCount { get; private set; }
        public int UnlockQueryCount { get; private set; }
        public long LastUnlockedId { get; private set; }
        public bool LastUnlockedLocked { get; private set; }
        public bool ThrowOnOpenRequestQuery { get; set; }
        public bool ThrowOnUnlockQuery { get; set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(List<ExternalRequest>) && query == ExtRequestQueries.getOpenRequests)
            {
                OpenRequestQueryCount++;
                if (ThrowOnOpenRequestQuery)
                {
                    throw new InvalidOperationException("Open request lookup failed");
                }
                LastRequestedStates = GetStringList(variables, "states");
                return Task.FromResult((QueryResponseType)(object)OpenRequests);
            }

            if (typeof(QueryResponseType) == typeof(ReturnId) && query == ExtRequestQueries.updateExternalRequestLock)
            {
                UnlockQueryCount++;
                if (ThrowOnUnlockQuery)
                {
                    throw new InvalidOperationException("Unlock failed");
                }
                LastUnlockedId = GetValue<long>(variables, "id");
                LastUnlockedLocked = GetValue<bool>(variables, "locked");
                return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedIdLong = LastUnlockedId });
            }

            throw new NotImplementedException();
        }

        private static List<string> GetStringList(object? variables, string propertyName)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
            if (property == null)
            {
                return [];
            }

            return (List<string>)property.GetValue(variables)!;
        }

        private static TValue GetValue<TValue>(object? variables, string propertyName)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
            if (property == null)
            {
                throw new MissingMemberException(variables?.GetType().FullName, propertyName);
            }

            return (TValue)property.GetValue(variables)!;
        }
    }
}
