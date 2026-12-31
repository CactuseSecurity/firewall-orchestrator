using FWO.Api.Client;
using NUnit.Framework;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class ApiConnectionTest
    {
        [Test]
        public async Task RunWithRoleSwitchesBackAfterSuccessfulAction()
        {
            TrackingApiConnection connection = new();

            await connection.RunWithRole("modeller", async () =>
            {
                Assert.That(connection.ActiveRole, Is.EqualTo("modeller"));
                await Task.CompletedTask;
            });

            Assert.That(connection.ActiveRole, Is.Empty);
            Assert.That(connection.SwitchBackCount, Is.EqualTo(1));
        }

        [Test]
        public async Task RunWithRoleSwitchesBackAfterException()
        {
            TrackingApiConnection connection = new();

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await connection.RunWithRole("modeller", async () =>
            {
                Assert.That(connection.ActiveRole, Is.EqualTo("modeller"));
                await Task.CompletedTask;
                throw new InvalidOperationException("test");
            }));

            Assert.That(connection.ActiveRole, Is.Empty);
            Assert.That(connection.SwitchBackCount, Is.EqualTo(1));
        }

        [Test]
        public async Task RunWithBestRoleReturnsResultAndSwitchesBack()
        {
            TrackingApiConnection connection = new();
            ClaimsPrincipal user = CreateUser("modeller");

            string result = await connection.RunWithBestRole(user, ["modeller"], async () =>
            {
                Assert.That(connection.ActiveRole, Is.EqualTo("modeller"));
                await Task.CompletedTask;
                return "done";
            });

            Assert.That(result, Is.EqualTo("done"));
            Assert.That(connection.ActiveRole, Is.Empty);
            Assert.That(connection.BestRoleCalls, Is.EqualTo(1));
            Assert.That(connection.SwitchBackCount, Is.EqualTo(1));
        }

        [Test]
        public async Task RunWithBestRoleResultSwitchesBackAfterException()
        {
            TrackingApiConnection connection = new();
            ClaimsPrincipal user = CreateUser("modeller");

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await connection.RunWithBestRole(user, ["modeller"], async () =>
            {
                Assert.That(connection.ActiveRole, Is.EqualTo("modeller"));
                await Task.CompletedTask;
                throw new InvalidOperationException("test");
            }));

            Assert.That(connection.ActiveRole, Is.Empty);
            Assert.That(connection.BestRoleCalls, Is.EqualTo(1));
            Assert.That(connection.SwitchBackCount, Is.EqualTo(1));
        }

        [Test]
        public async Task SendQuerySafeWrapsSendQueryResult()
        {
            TrackingApiConnection connection = new() { QueryResult = "query-result" };

            ApiResponse<string> response = await connection.SendQuerySafeAsync<string>("query");

            Assert.That(response.Result, Is.EqualTo("query-result"));
        }

        [Test]
        public void SetAuthHeaderRaisesEvent()
        {
            TrackingApiConnection connection = new();
            string? receivedHeader = null;
            object? receivedSender = null;
            connection.OnAuthHeaderChanged += (sender, header) =>
            {
                receivedSender = sender;
                receivedHeader = header;
            };

            connection.SetAuthHeader("jwt");

            Assert.That(receivedSender, Is.SameAs(connection));
            Assert.That(receivedHeader, Is.EqualTo("jwt"));
        }

        [Test]
        public void DisposeOnlyDisposesOnce()
        {
            TrackingApiConnection connection = new();

            connection.Dispose();
            connection.Dispose();

            Assert.That(connection.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void DisposeAfterDisposeIsSuppressedForTheFinalizerPath()
        {
            TrackingApiConnection connection = new();

            connection.Dispose();
            connection.DisposeFromFinalizerPath();

            Assert.That(connection.DisposeCount, Is.EqualTo(1));
            Assert.That(connection.LastDisposing, Is.True);
        }

        [Test]
        public void FinalizerPathDisposesWithoutManagedResources()
        {
            TrackingApiConnection connection = new();

            connection.DisposeFromFinalizerPath();

            Assert.That(connection.DisposeCount, Is.EqualTo(1));
            Assert.That(connection.LastDisposing, Is.False);
        }

        /// <summary>
        /// ApiConnection and ApiSubscription guarantee that DisposeResources runs only once. An override of
        /// Dispose(bool) would bypass that guard, so every derived class must override DisposeResources instead.
        /// </summary>
        [Test]
        public void NoDerivedClassOverridesTheDisposeGuard()
        {
            Type[] baseTypes = [typeof(ApiConnection), typeof(ApiSubscription)];
            IEnumerable<Type> derivedTypes = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => assembly.GetName().Name?.StartsWith("FWO", StringComparison.Ordinal) == true)
                .SelectMany(GetLoadableTypes)
                .Where(type => baseTypes.Any(baseType => type != baseType && baseType.IsAssignableFrom(type)));

            List<string> overridingTypes = [.. derivedTypes
                .Where(type => type.GetMethod("Dispose", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly, [typeof(bool)]) != null)
                .Select(type => type.FullName ?? type.Name)];

            Assert.That(overridingTypes, Is.Empty);
        }

        private static IEnumerable<Type> GetLoadableTypes(System.Reflection.Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (System.Reflection.ReflectionTypeLoadException exception)
            {
                return exception.Types.OfType<Type>();
            }
        }

        private static ClaimsPrincipal CreateUser(string role)
        {
            return new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Role, role)
            ], "test", ClaimTypes.Name, ClaimTypes.Role));
        }

        private sealed class TrackingApiConnection : ApiConnection
        {
            private readonly Stack<string> previousRoles = new();

            public string ActiveRole { get; private set; } = "";
            public int BestRoleCalls { get; private set; }
            public int SwitchBackCount { get; private set; }
            public int DisposeCount { get; private set; }
            public object? QueryResult { get; set; }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(
                Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler,
                string subscription, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                return Task.FromResult((QueryResponseType)QueryResult!);
            }

            public override async Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
            {
                QueryResponseType result = await SendQueryAsync<QueryResponseType>(query, variables, operationName);
                return new ApiResponse<QueryResponseType>(result);
            }

            public override void SetAuthHeader(string jwt)
            {
                InvokeOnAuthHeaderChanged(this, jwt);
            }

            public override void SetRole(string role)
            {
                previousRoles.Push(ActiveRole);
                ActiveRole = role;
            }

            public override void SetBestRole(ClaimsPrincipal user, List<string> targetRoleList)
            {
                BestRoleCalls++;
                SetRole(targetRoleList.First());
            }

            public override void SwitchBack()
            {
                SwitchBackCount++;
                ActiveRole = previousRoles.TryPop(out string? previousRole) ? previousRole : "";
            }

            public bool? LastDisposing { get; private set; }

            public void DisposeFromFinalizerPath()
            {
                Dispose(false);
            }

            protected override void DisposeResources(bool disposing)
            {
                DisposeCount++;
                LastDisposing = disposing;
            }

            public override void DisposeSubscriptions<T>()
            { }

            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
            {
                throw new NotImplementedException();
            }
        }
    }
}
