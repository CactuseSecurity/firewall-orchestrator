using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Covers leaving the Network Modelling page while its initial data load is still pending (issue #5846).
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

        private IRenderedComponent<NetworkModelling> RenderPage()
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

        private sealed class NetworkModellingLifecycleApiConn : SimulatedApiConnection
        {
            private readonly TaskCompletionSource statesReleased = new();
            private readonly TaskCompletionSource<List<FwoOwner>> ownersReleased = new();

            public bool HoldStates { get; set; }
            public List<string> SentQueries { get; } = [];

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
                    return (QueryResponseType)(object)new List<WfExtState>();
                }
                SentQueries.Add(query);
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
