using FWO.Basics;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace FWO.Test
{
    [TestFixture]
    internal class ApiRateLimitingTest
    {
        private const string kUserDn = "uid=user,ou=users,dc=test";
        private const string kOtherUserDn = "uid=other,ou=users,dc=test";
        private static readonly List<bool> kTwoGrantedThenRejected = [true, true, false];
        private static readonly ApiRateLimitSettings kSmallBudget = new() { RequestsPerMinute = 2, ConcurrentExpensiveRequests = 1, AnonymousRequestsPerMinute = 2 };
        private static readonly IPAddress kClientAddress = IPAddress.Parse("203.0.113.5");
        private static readonly IPAddress kOtherClientAddress = IPAddress.Parse("203.0.113.6");
        private static readonly IPAddress kFrontendAddress = IPAddress.Parse("203.0.113.9");
        private static readonly List<(Type Controller, string Method)> kExpensiveEndpoints =
        [
            (typeof(FlowComplianceController), nameof(FlowComplianceController.GetFlowComplianceState)),
            (typeof(WorkflowController), nameof(WorkflowController.CheckRequestTaskCompliance)),
            (typeof(ApplicationAddressesController), nameof(ApplicationAddressesController.Get)),
            (typeof(ModellingObjectsController), nameof(ModellingObjectsController.GetAvailableInterfacesForApp)),
            (typeof(ModellingObjectsController), nameof(ModellingObjectsController.GetAppRolesPerApp)),
            (typeof(ModellingObjectsController), nameof(ModellingObjectsController.GetNetworkAreas)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetAddressObjects)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetAddressGroups)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetServiceObjects)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetServiceGroups)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetTimeObjects)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.ResolveGroupMembers)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetServiceObjectId)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetTimeObjectId)),
            (typeof(FlowCatalogController), nameof(FlowCatalogController.GetAddressObjectId)),
            (typeof(ComplianceController), nameof(ComplianceController.Get)),
            (typeof(ComplianceZoneController), nameof(ComplianceZoneController.ResolveZonesForObjects)),
            (typeof(WorkflowImplTaskTargetController), nameof(WorkflowImplTaskTargetController.GetImplTaskTargets)),
            (typeof(WorkflowTicketController), nameof(WorkflowTicketController.CreateTicket)),
            (typeof(PathAnalysisController), nameof(PathAnalysisController.ResolvePathDevices)),
            (typeof(ReportController), nameof(ReportController.Get)),
            (typeof(RuleController), nameof(RuleController.GetRulesByFilter)),
            (typeof(RuleController), nameof(RuleController.GetRuleLastHits)),
            (typeof(OwnersController), nameof(OwnersController.Get)),
            (typeof(WorkflowChangeHistoryController), nameof(WorkflowChangeHistoryController.GetAuditProofCriticalChanges)),
            (typeof(UserController), nameof(UserController.Get)),
            (typeof(TenantController), nameof(TenantController.Get)),
            (typeof(GroupController), nameof(GroupController.Get)),
            (typeof(GroupController), nameof(GroupController.GetMembers)),
            (typeof(GroupController), nameof(GroupController.GetMemberships)),
            (typeof(GroupController), nameof(GroupController.GetOwnMemberships)),
            (typeof(GroupController), nameof(GroupController.ResolveMembers)),
            (typeof(WorkflowController), nameof(WorkflowController.ExecuteActions))
        ];

        [Test]
        public void PartitionKeyIsTheUserDnOfAuthenticatedUsers()
        {
            Assert.That(ApiRateLimiting.GetPartitionKey(User(kUserDn, Roles.Reporter)), Is.EqualTo("user:" + kUserDn));
        }

        [TestCase(Roles.Importer)]
        [TestCase(Roles.MiddlewareServer)]
        public void ServiceIdentitiesAreNotLimited(string role)
        {
            Assert.That(ApiRateLimiting.GetPartitionKey(User(kUserDn, role)), Is.Null);
        }

        [Test]
        public void AnonymousLoginTokenIsNotLimitedButUsersWithoutRolesAre()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ApiRateLimiting.GetPartitionKey(User(Roles.Anonymous, Roles.Anonymous)), Is.Null);
                Assert.That(ApiRateLimiting.GetPartitionKey(User(kUserDn, Roles.Anonymous)), Is.EqualTo("user:" + kUserDn));
            });
        }

        [Test]
        public void UnauthenticatedCallersAndTokensWithoutUserIdentityAreNotLimited()
        {
            ClaimsPrincipal unauthenticated = new(new ClaimsIdentity());
            List<Claim> internalTokenClaims = [new Claim("unique_name", Roles.ReporterViewAll)];
            ClaimsPrincipal internalToken = new(new ClaimsIdentity(internalTokenClaims, "test"));

            Assert.Multiple(() =>
            {
                Assert.That(ApiRateLimiting.GetPartitionKey(unauthenticated), Is.Null);
                Assert.That(ApiRateLimiting.GetPartitionKey(internalToken), Is.Null);
            });
        }

        [Test]
        public void GlobalLimiterRejectsAUserOverBudgetWithoutAffectingOthers()
        {
            using PartitionedRateLimiter<HttpContext> limiter = ApiRateLimiting.CreateGlobalLimiter(kSmallBudget);
            HttpContext user = Context(User(kUserDn, Roles.Reporter));
            HttpContext otherUser = Context(User(kOtherUserDn, Roles.Reporter));

            List<bool> userLeases = [Acquire(limiter, user), Acquire(limiter, user), Acquire(limiter, user)];

            Assert.Multiple(() =>
            {
                Assert.That(userLeases, Is.EqualTo(kTwoGrantedThenRejected));
                Assert.That(Acquire(limiter, otherUser), Is.True);
            });
        }

        [Test]
        public void GlobalLimiterDoesNotLimitExemptCallers()
        {
            using PartitionedRateLimiter<HttpContext> limiter = ApiRateLimiting.CreateGlobalLimiter(kSmallBudget);
            HttpContext importer = Context(User(kUserDn, Roles.Importer));

            for (int i = 0; i < 10; i++)
            {
                Assert.That(Acquire(limiter, importer), Is.True);
            }
        }

        /// <summary>
        /// Review findings F2 and F12: the refill adds exactly the configured number of requests per minute whenever
        /// that fits a short period, and never refills more than a few seconds' worth at once.
        /// </summary>
        [TestCase(600, 10, 1.0)]
        [TestCase(60, 1, 1.0)]
        [TestCase(100, 5, 3.0)]
        [TestCase(1000, 50, 3.0)]
        [TestCase(30, 1, 2.0)]
        [TestCase(7, 1, 60.0 / 7)]
        [TestCase(1, 1, 60.0)]
        public void RefillIsExactWhenItFitsAShortPeriod(int requestsPerMinute, int expectedTokens, double expectedPeriodSeconds)
        {
            (int tokensPerPeriod, TimeSpan period) = ApiRateLimiting.GetRefill(requestsPerMinute);

            Assert.Multiple(() =>
            {
                Assert.That(tokensPerPeriod, Is.EqualTo(expectedTokens));
                Assert.That(period.TotalSeconds, Is.EqualTo(expectedPeriodSeconds).Within(0.001));
                Assert.That(tokensPerPeriod * 60 / period.TotalSeconds, Is.EqualTo(requestsPerMinute).Within(0.01));
            });
        }

        [TestCase(601, 10, 1)]
        [TestCase(89, 3, 2)]
        public void RefillIsRoundedToAShortPeriodOtherwise(int requestsPerMinute, int expectedTokens, int expectedPeriodSeconds)
        {
            (int tokensPerPeriod, TimeSpan period) = ApiRateLimiting.GetRefill(requestsPerMinute);

            Assert.Multiple(() =>
            {
                Assert.That(tokensPerPeriod, Is.EqualTo(expectedTokens));
                Assert.That(period, Is.EqualTo(TimeSpan.FromSeconds(expectedPeriodSeconds)));
            });
        }

        [Test]
        public void RefillStaysCloseToTheConfiguredRateWithoutLargeRefills()
        {
            for (int requestsPerMinute = 1; requestsPerMinute <= 5000; requestsPerMinute++)
            {
                (int tokensPerPeriod, TimeSpan period) = ApiRateLimiting.GetRefill(requestsPerMinute);
                double ratePerMinute = tokensPerPeriod * 60 / period.TotalSeconds;

                Assert.That(Math.Abs(ratePerMinute - requestsPerMinute), Is.LessThanOrEqualTo(3.0), $"rate for {requestsPerMinute}");
                Assert.That(tokensPerPeriod == 1 || period.TotalSeconds <= ApiRateLimiting.kMaxRefillPeriodSeconds, Is.True, $"refill for {requestsPerMinute}");
            }
        }

        [Test]
        public void RefillRejectsNonPositiveRates()
        {
            Assert.That(() => ApiRateLimiting.GetRefill(0), Throws.InstanceOf<ArgumentOutOfRangeException>());
        }

        [Test]
        public void ExpensivePartitionLimitsConcurrentRequestsPerUser()
        {
            RateLimitPartition<string> partition = ApiRateLimiting.CreateExpensivePartition(Context(User(kUserDn, Roles.Admin)), kSmallBudget);
            using RateLimiter limiter = partition.Factory(partition.PartitionKey);

            using RateLimitLease first = limiter.AttemptAcquire();
            using RateLimitLease second = limiter.AttemptAcquire();
            Assert.Multiple(() =>
            {
                Assert.That(first.IsAcquired, Is.True);
                Assert.That(second.IsAcquired, Is.False);
            });

            first.Dispose();
            using RateLimitLease afterRelease = limiter.AttemptAcquire();
            Assert.That(afterRelease.IsAcquired, Is.True);
        }

        [Test]
        public void ExpensivePartitionDoesNotLimitExemptCallers()
        {
            RateLimitPartition<string> partition = ApiRateLimiting.CreateExpensivePartition(Context(User(kUserDn, Roles.MiddlewareServer)), kSmallBudget);
            using RateLimiter limiter = partition.Factory(partition.PartitionKey);

            using RateLimitLease first = limiter.AttemptAcquire();
            using RateLimitLease second = limiter.AttemptAcquire();
            Assert.That(first.IsAcquired && second.IsAcquired, Is.True);
        }

        [Test]
        public async Task ConfigureRejectsWith429AndRetryAfter()
        {
            RateLimiterOptions options = new();
            ApiRateLimiting.Configure(options, kSmallBudget);
            using PartitionedRateLimiter<HttpContext> limiter = ApiRateLimiting.CreateGlobalLimiter(new ApiRateLimitSettings { RequestsPerMinute = 1 });
            HttpContext context = Context(User(kUserDn, Roles.Reporter));
            using RateLimitLease granted = limiter.AttemptAcquire(context);
            using RateLimitLease rejected = limiter.AttemptAcquire(context);

            await options.OnRejected!(new OnRejectedContext { HttpContext = context, Lease = rejected }, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(options.RejectionStatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
                Assert.That(options.GlobalLimiter, Is.Not.Null);
                Assert.That(rejected.IsAcquired, Is.False);
                Assert.That(context.Response.Headers.RetryAfter.ToString(), Is.EqualTo(ApiRateLimiting.kRetryAfterSeconds.ToString()));
            });
        }

        [Test]
        public void SettingsFallBackToDefaultsWithoutConfiguredValues()
        {
            ApiRateLimitSettings settings = new();

            Assert.Multiple(() =>
            {
                Assert.That(settings.RequestsPerMinute, Is.EqualTo(ApiRateLimitSettings.kDefaultRequestsPerMinute));
                Assert.That(settings.ConcurrentExpensiveRequests, Is.EqualTo(ApiRateLimitSettings.kDefaultConcurrentExpensiveRequests));
                Assert.That(settings.AnonymousRequestsPerMinute, Is.EqualTo(ApiRateLimitSettings.kDefaultAnonymousRequestsPerMinute));
                Assert.That(ApiRateLimitSettings.FromConfigFile().AnonymousRequestsPerMinute, Is.Positive);
                Assert.That(ApiRateLimitSettings.FromConfigFile().RequestsPerMinute, Is.Positive);
                Assert.That(ApiRateLimitSettings.FromConfigFile().ConcurrentExpensiveRequests, Is.Positive);
            });
        }

        [Test]
        public void ExpensiveEndpointsUseTheExpensivePolicyAndABodySizeLimit()
        {
            foreach ((Type controller, string method) in kExpensiveEndpoints)
            {
                // overloads such as the GET list and the POST search of the user and group controllers are checked each
                List<MethodInfo> endpoints = [.. controller.GetMethods().Where(candidate => candidate.Name == method)];
                Assert.That(endpoints, Is.Not.Empty, $"{controller.Name}.{method}");
                foreach (MethodInfo endpoint in endpoints)
                {
                    EnableRateLimitingAttribute? rateLimiting = endpoint.GetCustomAttribute<EnableRateLimitingAttribute>();
                    RequestSizeLimitAttribute? sizeLimit = endpoint.GetCustomAttribute<RequestSizeLimitAttribute>();

                    Assert.Multiple(() =>
                    {
                        Assert.That(rateLimiting?.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy), $"{controller.Name}.{method}");
                        Assert.That(sizeLimit, Is.Not.Null, $"{controller.Name}.{method}");
                    });
                }
            }
        }

        [Test]
        public void AnonymousClientPartitionLimitsRequestsPerClientAddress()
        {
            RateLimitPartition<string> partition = ApiRateLimiting.CreateAnonymousClientPartition(AnonymousContext(kClientAddress), kSmallBudget);
            RateLimitPartition<string> otherPartition = ApiRateLimiting.CreateAnonymousClientPartition(AnonymousContext(kOtherClientAddress), kSmallBudget);
            using RateLimiter limiter = partition.Factory(partition.PartitionKey);

            List<bool> granted = [.. Enumerable.Range(0, 3).Select(_ => AcquireOne(limiter))];

            Assert.Multiple(() =>
            {
                Assert.That(granted, Is.EqualTo(kTwoGrantedThenRejected));
                Assert.That(partition.PartitionKey, Is.EqualTo("client:203.0.113.5"));
                Assert.That(otherPartition.PartitionKey, Is.Not.EqualTo(partition.PartitionKey));
            });
        }

        [Test]
        public void AnonymousClientPartitionDoesNotLimitTrustedFrontends()
        {
            using LoginThrottle loginThrottle = new(new LoginThrottleSettings { TrustedClientAddresses = [kFrontendAddress] });
            using ServiceProvider services = new ServiceCollection().AddSingleton(loginThrottle).BuildServiceProvider();
            DefaultHttpContext frontend = AnonymousContext(kFrontendAddress);
            frontend.RequestServices = services;
            DefaultHttpContext client = AnonymousContext(kClientAddress);
            client.RequestServices = services;

            RateLimitPartition<string> frontendPartition = ApiRateLimiting.CreateAnonymousClientPartition(frontend, kSmallBudget);
            RateLimitPartition<string> clientPartition = ApiRateLimiting.CreateAnonymousClientPartition(client, kSmallBudget);
            using RateLimiter frontendLimiter = frontendPartition.Factory(frontendPartition.PartitionKey);
            using RateLimiter clientLimiter = clientPartition.Factory(clientPartition.PartitionKey);

            Assert.Multiple(() =>
            {
                Assert.That(Enumerable.Range(0, 3).All(_ => AcquireOne(frontendLimiter)), Is.True);
                Assert.That(Enumerable.Range(0, 3).All(_ => AcquireOne(clientLimiter)), Is.False);
            });
        }

        [Test]
        public void TokenEndpointsWithoutUserTokenUseTheAnonymousClientPolicyAndABodySizeLimit()
        {
            List<MethodInfo> endpoints = [.. typeof(AuthenticationTokenController).GetMethods()
                .Where(method => method.GetCustomAttribute<HttpPostAttribute>() != null)
                .Where(method => method.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>() == null)];
            RequestSizeLimitAttribute? sizeLimit = typeof(AuthenticationTokenController).GetCustomAttribute<RequestSizeLimitAttribute>();

            Assert.Multiple(() =>
            {
                Assert.That(endpoints, Has.Count.EqualTo(6));
                Assert.That(sizeLimit, Is.Not.Null);
                foreach (MethodInfo endpoint in endpoints)
                {
                    Assert.That(endpoint.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName,
                        Is.EqualTo(ApiRateLimiting.kAnonymousClientPolicy), endpoint.Name);
                }
            });
        }

        private static bool AcquireOne(RateLimiter limiter)
        {
            using RateLimitLease lease = limiter.AttemptAcquire();
            return lease.IsAcquired;
        }

        private static DefaultHttpContext AnonymousContext(IPAddress address)
        {
            DefaultHttpContext context = new();
            context.Connection.RemoteIpAddress = address;
            return context;
        }

        private static bool Acquire(PartitionedRateLimiter<HttpContext> limiter, HttpContext context)
        {
            using RateLimitLease lease = limiter.AttemptAcquire(context);
            return lease.IsAcquired;
        }

        private static DefaultHttpContext Context(ClaimsPrincipal user)
        {
            return new DefaultHttpContext { User = user };
        }

        private static ClaimsPrincipal User(string userDn, string role)
        {
            List<Claim> claims = [new Claim("x-hasura-uuid", userDn), new Claim(ClaimTypes.Role, role)];
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test", ClaimTypes.Name, ClaimTypes.Role));
        }
    }
}
