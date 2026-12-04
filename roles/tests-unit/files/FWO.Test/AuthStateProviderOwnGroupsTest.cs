using FWO.Basics;
using FWO.Config.Api;
using FWO.Middleware.Client;
using FWO.Services.EventMediator;
using FWO.Test.Helpers;
using FWO.Test.Mocks;
using FWO.Ui.Auth;
using FWO.Ui.Services;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>The groups of the user are not part of the token and are loaded from the middleware once per login.</summary>
    [TestFixture]
    internal sealed class AuthStateProviderOwnGroupsTest
    {
        private const string kGroupDn = "cn=reviewers,ou=groups,dc=fworch,dc=internal";
        private const string kUserDn = "uid=reviewer,ou=users,dc=fworch,dc=internal";
        private const string kOtherUserDn = "uid=other,ou=users,dc=fworch,dc=internal";
        private static readonly List<string> kGroups = [kGroupDn];

        private sealed class OwnGroupsMiddlewareClient(HttpStatusCode status) : MiddlewareClient("http://localhost/")
        {
            public int Calls { get; private set; }

            public HttpStatusCode Status { get; set; } = status;

            /// <summary>Thrown instead of answering, as if the middleware could not be reached.</summary>
            public Exception? Failure { get; set; }

            public override Task<RestResponse<List<string>>> GetOwnGroupMemberships()
            {
                Calls++;
                if (Failure != null)
                {
                    throw Failure;
                }
                bool success = Status == HttpStatusCode.OK;
                return Task.FromResult(new RestResponse<List<string>>(new RestRequest())
                {
                    Data = success ? kGroups : null,
                    StatusCode = Status,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = success
                });
            }
        }

        private static async Task<List<string>?> GetOwnGroups(MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            MethodInfo method = typeof(AuthStateProvider).GetMethod("GetOwnGroups", BindingFlags.NonPublic | BindingFlags.Static)!;
            return await (Task<List<string>?>)method.Invoke(null, [middlewareClient, userConfig])!;
        }

        private static async Task<List<string>> GetOwnGroupsOfSession(AuthStateProvider provider, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            MethodInfo method = typeof(AuthStateProvider).GetMethod("GetOwnGroupsOfSession", BindingFlags.NonPublic | BindingFlags.Instance)!;
            return await (Task<List<string>>)method.Invoke(provider, [middlewareClient, userConfig])!;
        }

        private static AuthStateProvider CreateProvider()
        {
            TokenService tokenService = new(new MockMiddlewareClient(), new MockProtectedSessionStorage());
            return new AuthStateProvider(tokenService, new EventMediator(), default!);
        }

        private static UserConfig CreateReviewerConfig(string userDn = kUserDn)
        {
            UserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Reviewer);
            userConfig.User.Dn = userDn;
            return userConfig;
        }

        [Test]
        public async Task GetOwnGroups_LoadsTheGroupsOfWorkflowUsers()
        {
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.OK);

            List<string>? groups = await GetOwnGroups(middlewareClient, UiRequestCoverageTest.CreateUserConfig(Roles.Reviewer));

            Assert.That(groups, Is.EqualTo(kGroups));
        }

        [Test]
        public async Task GetOwnGroups_ReportsGroupsThatCanNotBeLoaded()
        {
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.Forbidden);

            List<string>? groups = await GetOwnGroups(middlewareClient, UiRequestCoverageTest.CreateUserConfig(Roles.Implementer));

            Assert.Multiple(() =>
            {
                Assert.That(groups, Is.Null);
                Assert.That(middlewareClient.Calls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task GetOwnGroups_ReportsGroupsThatCanNotBeLoadedWhenTheMiddlewareFails()
        {
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.OK) { Failure = new HttpRequestException("connection refused") };
            List<string>? groups = null;

            string log = await ConsoleOutput.CaptureAsync(async () => groups = await GetOwnGroups(middlewareClient, UiRequestCoverageTest.CreateUserConfig(Roles.Reviewer)));

            Assert.Multiple(() =>
            {
                Assert.That(groups, Is.Null);
                Assert.That(middlewareClient.Calls, Is.EqualTo(1));
                Assert.That(log, Does.Contain("Could not load the groups of the user."));
            });
        }

        [Test]
        public async Task GetOwnGroupsOfSession_TriesAgainAfterTheMiddlewareFailed()
        {
            AuthStateProvider provider = CreateProvider();
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.OK) { Failure = new HttpRequestException("connection refused") };

            List<string> failed = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());
            middlewareClient.Failure = null;
            List<string> retried = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());

            Assert.Multiple(() =>
            {
                Assert.That(failed, Is.Empty);
                Assert.That(retried, Is.EqualTo(kGroups));
                Assert.That(middlewareClient.Calls, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task GetOwnGroups_DoesNotAskForUsersWithoutWorkflowRole()
        {
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.OK);

            List<string>? groups = await GetOwnGroups(middlewareClient, UiRequestCoverageTest.CreateUserConfig(Roles.Reporter));

            Assert.Multiple(() =>
            {
                Assert.That(groups, Is.Empty);
                Assert.That(middlewareClient.Calls, Is.Zero);
            });
        }

        [Test]
        public async Task GetOwnGroupsOfSession_LoadsTheGroupsOncePerLogin()
        {
            AuthStateProvider provider = CreateProvider();
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.OK);

            List<string> atLogin = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());
            // a refreshed token is applied to a new user object of the same user
            List<string> atRefresh = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());

            Assert.Multiple(() =>
            {
                Assert.That(atLogin, Is.EqualTo(kGroups));
                Assert.That(atRefresh, Is.EqualTo(kGroups));
                Assert.That(middlewareClient.Calls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task GetOwnGroupsOfSession_TriesAgainAfterAFailureAndForAnotherUser()
        {
            AuthStateProvider provider = CreateProvider();
            OwnGroupsMiddlewareClient middlewareClient = new(HttpStatusCode.TooManyRequests);

            List<string> failed = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());
            middlewareClient.Status = HttpStatusCode.OK;
            List<string> retried = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig());
            List<string> otherUser = await GetOwnGroupsOfSession(provider, middlewareClient, CreateReviewerConfig(kOtherUserDn));

            Assert.Multiple(() =>
            {
                Assert.That(failed, Is.Empty);
                Assert.That(retried, Is.EqualTo(kGroups));
                Assert.That(otherUser, Is.EqualTo(kGroups));
                Assert.That(middlewareClient.Calls, Is.EqualTo(3));
            });
        }
    }
}
