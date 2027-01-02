using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Services;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Covers leaving the Network Modelling page while its initial data load is still pending, the lifetime
    /// of the ticket state subscription of the selected app (issue #5846), and ticket updates that arrive
    /// after the page was left (issue #5968).
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiNetworkModellingLifecycleTest
    {
        private readonly BunitContext context = new();
        private readonly NetworkModellingLifecycleApiConn apiConn = new();
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [TearDown]
        public void TearDown()
        {
            context.Dispose();
        }

        private IRenderedComponent<NetworkModelling> RenderPage(bool recertActive = false)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            // only the page's own lifecycle is under test, child components are rendered as stubs
            context.ComponentFactories.AddStub(type => type.Assembly == typeof(NetworkModelling).Assembly && type != typeof(NetworkModelling));
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.ModRecertActive = recertActive;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddScoped<DomEventService>();

            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = Task.FromResult(new AuthenticationState(new ClaimsPrincipal()));
            return context.Render<NetworkModelling>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static T? GetPrivateField<T>(NetworkModelling page, string fieldName)
        {
            FieldInfo field = typeof(NetworkModelling).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(NetworkModelling).FullName, fieldName);
            return (T?)field.GetValue(page);
        }

        private async Task DisposePage(IRenderedComponent<NetworkModelling> page)
        {
            await context.Renderer.Dispatcher.InvokeAsync(page.Instance.Dispose);
        }

        private async Task FlushDispatcher()
        {
            // queued after the continuations of the released query, so they have run when this returns
            await context.Renderer.Dispatcher.InvokeAsync(() => { });
        }

        [Test]
        public async Task LeavingPageWhileAppsLoad_DoesNotInitAppOrDisplayError()
        {
            IRenderedComponent<NetworkModelling> page = RenderPage();
            Assert.That(apiConn.SentQueries, Does.Contain(OwnerQueries.getOwnersWithConn));

            await DisposePage(page);
            apiConn.ReleaseOwners([new FwoOwner { Id = 1, Name = "App 1", ExtAppId = "APP-1" }]);
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(GetPrivateField<ModellingAppHandler>(page.Instance, "appHandler"), Is.Null);
                Assert.That(apiConn.SentQueries, Is.EqualTo(new[] { RequestQueries.getStates, OwnerQueries.getOwnersWithConn }));
            });
        }

        [Test]
        public async Task LeavingPageWhileStatesLoad_DoesNotLoadApps()
        {
            apiConn.HoldStates = true;
            IRenderedComponent<NetworkModelling> page = RenderPage();

            await DisposePage(page);
            apiConn.ReleaseStates();
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConn.SentQueries, Is.EqualTo(new[] { RequestQueries.getStates }));
                Assert.That(GetPrivateField<bool>(page.Instance, "InitDone"), Is.False);
            });
        }

        [Test]
        public async Task StayingOnPageWithoutApps_CompletesInitAndReportsMissingApps()
        {
            IRenderedComponent<NetworkModelling> page = RenderPage();

            apiConn.ReleaseOwners([]);
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "InitDone"), Is.True);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception, Is.Null);
                Assert.That(messages[0].Error, Is.True);
            });
        }

        private async Task<IRenderedComponent<NetworkModelling>> RenderPageWithoutApps()
        {
            IRenderedComponent<NetworkModelling> page = RenderPage();
            apiConn.ReleaseOwners([]);
            await FlushDispatcher();
            messages.Clear();
            return page;
        }

        private async Task SubscribeToTicket(IRenderedComponent<NetworkModelling> page)
        {
            MethodInfo subscribe = typeof(NetworkModelling).GetMethod("SubscribeAndSetStatusFromTicket", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(NetworkModelling).FullName, "SubscribeAndSetStatusFromTicket");
            // ticket id 0 skips the status queries, so only the subscription is created
            await context.Renderer.Dispatcher.InvokeAsync(() => (Task)subscribe.Invoke(page.Instance, [new WfTicket()])!);
        }

        private async Task SwitchApp(IRenderedComponent<NetworkModelling> page, FwoOwner newApp)
        {
            MethodInfo reInitApp = typeof(NetworkModelling).GetMethod("ReInitApp", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(NetworkModelling).FullName, "ReInitApp");
            await context.Renderer.Dispatcher.InvokeAsync(() => (Task)reInitApp.Invoke(page.Instance, [newApp])!);
        }

        [Test]
        public async Task SubscribingToNewTicket_DisposesPreviousSubscription()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();

            await SubscribeToTicket(page);
            await SubscribeToTicket(page);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Subscriptions, Has.Count.EqualTo(2));
                Assert.That(apiConn.Subscriptions[0].Disposed, Is.True);
                Assert.That(apiConn.Subscriptions[1].Disposed, Is.False);
            });
        }

        [Test]
        public async Task SwitchingApp_DisposesSubscriptionOfPreviousApp()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);

            // the further app loading fails in this test setup, the subscription is ended before
            await SwitchApp(page, new FwoOwner { Id = 2, Name = "App 2" });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Subscriptions, Has.Count.EqualTo(1));
                Assert.That(apiConn.Subscriptions[0].Disposed, Is.True);
            });
        }

        [Test]
        public async Task LeavingPage_DisposesSubscription()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);

            await DisposePage(page);

            Assert.That(apiConn.Subscriptions[0].Disposed, Is.True);
        }

        private async Task<IRenderedComponent<NetworkModelling>> RenderPageLoadingApp(string heldQuery, bool recertActive = false)
        {
            apiConn.HoldQuery(heldQuery);
            IRenderedComponent<NetworkModelling> page = RenderPage(recertActive);
            apiConn.ReleaseOwners([new FwoOwner { Id = 1, Name = "App 1", ExtAppId = "APP-1" }]);
            await FlushDispatcher();
            Assert.That(apiConn.SentQueries, Does.Contain(heldQuery));
            // the unheld queries of the app handler fail in this setup while the page is still active
            messages.Clear();
            return page;
        }

        [Test]
        public async Task LeavingPageWhileConnectionsLoad_ReportsNoHandlerErrorAndDoesNotSubscribe()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageLoadingApp(ModellingQueries.getConnectionsResolved);

            await DisposePage(page);
            apiConn.FailQuery(ModellingQueries.getConnectionsResolved, new InvalidOperationException("connection lost"));
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConn.Subscriptions, Is.Empty);
                Assert.That(apiConn.SentQueries, Does.Not.Contain(ExtRequestQueries.getLatestTicketId));
            });
        }

        [Test]
        public async Task LeavingPageWhileChangeStatusLoads_DoesNotSetRecertStatus()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageLoadingApp(ExtRequestQueries.getLatestTicketId, recertActive: true);

            await DisposePage(page);
            apiConn.ReleaseQuery(ExtRequestQueries.getLatestTicketId, new List<TicketId>());
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(GetPrivateField<string>(page.Instance, "RecertStatus"), Is.Empty);
            });
        }

        [Test]
        public async Task FailingChangeStatusAfterLeavingPage_ReportsNoError()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageLoadingApp(ExtRequestQueries.getLatestTicketId);

            await DisposePage(page);
            apiConn.FailQuery(ExtRequestQueries.getLatestTicketId, new InvalidOperationException("connection lost"));
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConn.Subscriptions, Is.Empty);
            });
        }

        [Test]
        public async Task FailingChangeStatusOnActivePage_ReportsError()
        {
            await RenderPageLoadingApp(ExtRequestQueries.getLatestTicketId);

            apiConn.FailQuery(ExtRequestQueries.getLatestTicketId, new InvalidOperationException("connection lost"));
            await FlushDispatcher();

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Exception?.Message, Is.EqualTo("connection lost"));
        }

        [Test]
        public async Task SwitchingAppAfterLeavingPage_DoesNotInitApp()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            int sentQueryCount = apiConn.SentQueries.Count;

            await DisposePage(page);
            await SwitchApp(page, new FwoOwner { Id = 2, Name = "App 2" });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<ModellingAppHandler>(page.Instance, "appHandler"), Is.Null);
                Assert.That(apiConn.SentQueries, Has.Count.EqualTo(sentQueryCount));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SubscribingAfterLeavingPage_CreatesNoSubscription()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();

            await DisposePage(page);
            await SubscribeToTicket(page);

            Assert.That(apiConn.Subscriptions, Is.Empty);
        }

        private async Task DeliverTicketUpdate(WfTicket ticket)
        {
            await context.Renderer.Dispatcher.InvokeAsync(() => apiConn.Subscriptions[0].DeliverInFlightUpdate([ticket]));
            await FlushDispatcher();
        }

        private string GetText(string key)
        {
            return context.Services.GetRequiredService<UserConfig>().GetText(key);
        }

        [Test]
        public async Task TicketUpdateOnActivePage_SetsStatusFromLastResponse()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);

            // no external states are defined in this setup, so a low state id counts as in process
            await DeliverTicketUpdate(new WfTicket { Id = 1, StateId = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.SentQueries, Does.Contain(ExtRequestQueries.getLastRequest));
                Assert.That(GetPrivateField<string>(page.Instance, "ChangeStatus"), Is.EqualTo(GetText("in_process")));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task TicketUpdateAfterLeavingPage_SendsNoQueryAndShowsNoMessage()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);

            await DisposePage(page);
            await DeliverTicketUpdate(new WfTicket { Id = 1, StateId = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.SentQueries, Does.Not.Contain(ExtRequestQueries.getLastRequest));
                Assert.That(GetPrivateField<string>(page.Instance, "ChangeStatus"), Is.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task LeavingPageWhileLastResponseLoads_ShowsNoImplementationError()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);
            apiConn.HoldQuery(ExtRequestQueries.getLastRequest);

            // the state is mapped to a rejected external request, which counts as an implementation error
            await DeliverTicketUpdate(new WfTicket { Id = 1, StateId = 1000 });
            await DisposePage(page);
            apiConn.FailQuery(ExtRequestQueries.getLastRequest, new InvalidOperationException("field 'ext_request' not found"));
            await FlushDispatcher();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(GetPrivateField<string>(page.Instance, "ChangeStatus"), Is.Empty);
            });
        }

        [Test]
        public async Task ImplementationErrorOnActivePage_ShowsMessageOnce()
        {
            IRenderedComponent<NetworkModelling> page = await RenderPageWithoutApps();
            await SubscribeToTicket(page);

            await DeliverTicketUpdate(new WfTicket { Id = 1, StateId = 1000 });
            await DeliverTicketUpdate(new WfTicket { Id = 1, StateId = 1000 });

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<string>(page.Instance, "ChangeStatus"), Is.EqualTo(GetText("implementation_error")));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(GetText("implementation_error")));
            });
        }

        private sealed class TrackedTicketSubscription(ApiConnection apiConnection, GraphQLRequest request,
            Action<Exception> exceptionHandler, GraphQlApiSubscription<List<WfTicket>>.SubscriptionUpdate onUpdate)
            : SimulatedApiSubscription<List<WfTicket>>(apiConnection,
                new GraphQLHttpClient(new GraphQLHttpClientOptions(), new SystemTextJsonSerializer(), new HttpClient()),
                request, exceptionHandler, onUpdate)
        {
            private readonly GraphQlApiSubscription<List<WfTicket>>.SubscriptionUpdate updateHandler = onUpdate;

            public bool Disposed => IsDisposed;

            /// <summary>
            /// Calls the page's update handler directly, as a callback that was already running when the
            /// subscription was disposed (disposing removes the handler from the subscription itself).
            /// </summary>
            public void DeliverInFlightUpdate(List<WfTicket> tickets)
            {
                updateHandler(tickets);
            }
        }

        private sealed class NetworkModellingLifecycleApiConn : SimulatedApiConnection
        {
            private readonly TaskCompletionSource statesReleased = new();
            private readonly TaskCompletionSource<List<FwoOwner>> ownersReleased = new();

            private readonly Dictionary<string, TaskCompletionSource<object>> heldQueries = [];

            public bool HoldStates { get; set; }
            public List<string> SentQueries { get; } = [];
            public List<TrackedTicketSubscription> Subscriptions { get; } = [];

            public void HoldQuery(string query)
            {
                heldQueries[query] = new();
            }

            public void ReleaseQuery(string query, object result)
            {
                heldQueries[query].TrySetResult(result);
            }

            public void FailQuery(string query, Exception exception)
            {
                heldQueries[query].TrySetException(exception);
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler,
                GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription,
                object? variables = null, string? operationName = null)
            {
                Assert.That(subscription, Is.EqualTo(RequestQueries.subscribeTicketStateChanges));
                TrackedTicketSubscription ticketSubscription = new(this, new GraphQLRequest(subscription, variables, operationName), exceptionHandler,
                    tickets => subscriptionUpdateHandler((SubscriptionResponseType)(object)tickets));
                Subscriptions.Add(ticketSubscription);
                return (GraphQlApiSubscription<SubscriptionResponseType>)(object)ticketSubscription;
            }

            public void ReleaseStates()
            {
                statesReleased.TrySetResult();
            }

            public void ReleaseOwners(List<FwoOwner> owners)
            {
                ownersReleased.TrySetResult(owners);
            }

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getExtStates)
                {
                    // sent by the ExtStateHandler constructor, before the load under test
                    return (QueryResponseType)(object)new List<WfExtState> { new() { Id = 1, Name = nameof(ExtStates.ExtReqRejected), StateId = 1000 } };
                }
                SentQueries.Add(query);
                if (heldQueries.TryGetValue(query, out TaskCompletionSource<object>? heldQuery))
                {
                    return (QueryResponseType)await heldQuery.Task;
                }
                if (query == RequestQueries.getStates)
                {
                    if (HoldStates)
                    {
                        await statesReleased.Task;
                    }
                    return (QueryResponseType)(object)new List<WfState>();
                }
                if (query == OwnerQueries.getOwnersWithConn)
                {
                    List<FwoOwner> owners = await ownersReleased.Task;
                    return (QueryResponseType)(object)owners;
                }
                // not an AssertionException: the page catches it, and only the sent queries are checked
                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
