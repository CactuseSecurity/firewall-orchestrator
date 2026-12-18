using FWO.Middleware.Server;
using NUnit.Framework;
using System.Net;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class LoginThrottleTest
    {
        private static readonly IPAddress kClient = IPAddress.Parse("192.0.2.10");
        private static readonly IPAddress kOtherClient = IPAddress.Parse("192.0.2.11");
        private static readonly IPAddress kUiServer = IPAddress.Parse("198.51.100.5");
        private static readonly List<IPAddress> kTrustedUiServer = [kUiServer];
        private const long kScopeId = 3;
        private static readonly IPAddress kLinkLocalClient = IPAddress.Parse("fe80::1");
        private static readonly IPAddress kScopedLinkLocalClient = new(kLinkLocalClient.GetAddressBytes(), kScopeId);
        private static readonly List<IPAddress> kTrustedLinkLocal = [kLinkLocalClient];
        private static readonly List<string> kTrustedHosts = ["198.51.100.5", " ", "::ffff:198.51.100.6"];
        private static readonly List<string> kUnresolvableHosts = ["unresolvable.invalid"];

        [Test]
        public void BeginAttempt_NeverLimitsAnonymousRequests()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 1);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Assert.That(Admits(throttle, null, kClient), Is.True);
                Assert.That(Admits(throttle, "", kClient), Is.True);
            }
        }

        [Test]
        public void BeginAttempt_LimitsCredentialedAttemptsPerClient()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 2, userFailures: 10);

            Assert.That(Admits(throttle, "alice", kClient), Is.True);
            Assert.That(Admits(throttle, "bob", kClient), Is.True);
            Assert.That(Admits(throttle, "carol", kClient), Is.False);
            Assert.That(Admits(throttle, "carol", kOtherClient), Is.True);
        }

        [Test]
        public void BeginAttempt_TreatsIpv4MappedAddressAsSameClient()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10);

            Assert.That(Admits(throttle, "alice", kClient), Is.True);
            Assert.That(Admits(throttle, "alice", kClient.MapToIPv6()), Is.False);
        }

        [Test]
        public void BeginAttempt_ExemptsTrustedClientsFromClientLimit()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10, trusted: kTrustedUiServer);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Assert.That(Admits(throttle, $"user{attempt}", kUiServer), Is.True);
            }
        }

        [Test]
        public void BeginAttempt_BlocksUserAfterFailuresFromSameClientOnly()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 2, trusted: kTrustedUiServer);

            Fail(throttle, "Alice", kUiServer);
            Assert.That(Admits(throttle, "alice", kUiServer), Is.True);
            Fail(throttle, " alice ", kUiServer);

            Assert.That(Admits(throttle, "ALICE", kUiServer), Is.False, "trusted clients stay subject to the user limit");
            Assert.That(Admits(throttle, "alice", kClient), Is.True);
            Assert.That(Admits(throttle, "bob", kUiServer), Is.True);
        }

        [Test]
        public void BeginAttempt_LimitsTheClientReportedByATrustedCaller()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10, trusted: kTrustedUiServer);

            Assert.Multiple(() =>
            {
                Assert.That(Admits(throttle, "alice", kUiServer, kClient), Is.True);
                Assert.That(Admits(throttle, "bob", kUiServer, kClient), Is.False, "the reported client is limited, not the exempt caller");
                Assert.That(Admits(throttle, "bob", kUiServer, kClient.MapToIPv6()), Is.False, "both notations share one limit");
                Assert.That(Admits(throttle, "bob", kClient), Is.False, "direct and reported attempts of a client share one limit");
                Assert.That(Admits(throttle, "bob", kUiServer, kOtherClient), Is.True);
                Assert.That(Admits(throttle, "carol", kUiServer), Is.True, "without a reported client the caller stays exempt");
            });
        }

        [Test]
        public void BeginAttempt_IgnoresTheClientReportedByAnUntrustedCaller()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10, trusted: kTrustedUiServer);

            Assert.Multiple(() =>
            {
                Assert.That(Admits(throttle, "alice", kClient, kOtherClient), Is.True);
                Assert.That(Admits(throttle, "bob", kClient, kUiServer), Is.False, "reporting a trusted address must not lift the limit of the caller");
                Assert.That(Admits(throttle, "carol", kOtherClient), Is.True, "the limit of the reported client must stay untouched");
            });
        }

        [Test]
        public void BeginAttempt_ExemptsATrustedClientReportedByATrustedCaller()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10, trusted: kTrustedUiServer);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Assert.That(Admits(throttle, $"user{attempt}", kUiServer, kUiServer), Is.True);
            }
        }

        [Test]
        public void BeginAttempt_CountsUserFailuresPerReportedClient()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 10, trusted: kTrustedUiServer);

            for (int attempt = 0; attempt < 10; attempt++)
            {
                Fail(throttle, "alice", kUiServer, kClient);
            }

            Assert.Multiple(() =>
            {
                Assert.That(Admits(throttle, "alice", kUiServer, kOtherClient), Is.True, "wrong UI logins from one address must not lock the user out from another one");
                Assert.That(Admits(throttle, "alice", kUiServer, kClient), Is.False);
                Assert.That(Admits(throttle, "alice", kClient), Is.False, "direct and reported attempts of a client share the failures of the user");
                Assert.That(Admits(throttle, "alice", kUiServer), Is.True, "the UI host itself is another client");
            });
        }

        [Test]
        public void BeginAttempt_BoundsTheFailuresOfAUserOverAllClients()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 1, trusted: kTrustedUiServer);
            const int totalFailures = LoginThrottle.kUserTotalFailureFactor;

            for (int attempt = 0; attempt < totalFailures; attempt++)
            {
                Fail(throttle, "alice", kUiServer, ReportedClient(attempt));
            }

            Assert.Multiple(() =>
            {
                Assert.That(Admits(throttle, "alice", kUiServer, ReportedClient(totalFailures)), Is.False, "a new reported address with every guess must stay bounded");
                Assert.That(Admits(throttle, "ALICE", kOtherClient), Is.False);
                Assert.That(Admits(throttle, "bob", kUiServer, ReportedClient(totalFailures)), Is.True);
            });
        }

        [Test]
        public void BeginAttempt_CountsRunningAttemptsOfAllClientsAgainstTheTotalOfTheUser()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 1, trusted: kTrustedUiServer);
            List<LoginAttempt> running = [];
            for (int attempt = 0; attempt < LoginThrottle.kUserTotalFailureFactor; attempt++)
            {
                running.Add(throttle.BeginAttempt("alice", kUiServer, ReportedClient(attempt)) ?? throw new AssertionException("attempt refused"));
            }

            Assert.That(Admits(throttle, "alice", kUiServer, ReportedClient(LoginThrottle.kUserTotalFailureFactor)), Is.False);
            running[0].Dispose();
            Assert.That(Admits(throttle, "alice", kUiServer, ReportedClient(LoginThrottle.kUserTotalFailureFactor)), Is.True, "an ended attempt frees its place in the total");
            running.ForEach(attempt => attempt.Dispose());
        }

        [Test]
        public void Constructor_AcceptsTheLargestUserFailureLimit()
        {
            Assert.DoesNotThrow(() =>
            {
                using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: int.MaxValue);
                Assert.That(Admits(throttle, "alice", kClient), Is.True);
            });
        }

        [Test]
        public void BeginAttempt_CountsAScopedCallerAndItsReportedAddressInOnePartition()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10, trusted: kTrustedUiServer);

            Assert.Multiple(() =>
            {
                Assert.That(Admits(throttle, "alice", kScopedLinkLocalClient), Is.True);
                Assert.That(Admits(throttle, "bob", kUiServer, kLinkLocalClient), Is.False, "the scope id must not open a partition of its own");
            });
        }

        [Test]
        public void IsTrustedClient_IgnoresTheScopeId()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 1, trusted: kTrustedLinkLocal);

            Assert.That(throttle.IsTrustedClient(kScopedLinkLocalClient), Is.True);
        }

        [Test]
        public void ResolveClient_AcceptsTheReportedClientOfATrustedCallerOnly()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 1, trusted: kTrustedUiServer);

            Assert.Multiple(() =>
            {
                Assert.That(throttle.ResolveClient(kUiServer, kClient), Is.EqualTo(kClient));
                Assert.That(throttle.ResolveClient(kUiServer.MapToIPv6(), kClient.MapToIPv6()), Is.EqualTo(kClient));
                Assert.That(throttle.ResolveClient(kUiServer, null), Is.EqualTo(kUiServer));
                Assert.That(throttle.ResolveClient(kClient, kOtherClient), Is.EqualTo(kClient));
                Assert.That(throttle.ResolveClient(null, kOtherClient), Is.Null);
            });
        }

        [Test]
        public void IsTrustedClient_KnowsTheConfiguredAddressesOnly()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 1, trusted: kTrustedUiServer);

            Assert.Multiple(() =>
            {
                Assert.That(throttle.IsTrustedClient(kUiServer), Is.True);
                Assert.That(throttle.IsTrustedClient(kUiServer.MapToIPv6()), Is.True);
                Assert.That(throttle.IsTrustedClient(kClient), Is.False);
                Assert.That(throttle.IsTrustedClient(null), Is.False);
            });
        }

        [Test]
        public void BeginAttempt_SuccessfulAttemptsDoNotCountAsFailures()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 1);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Assert.That(Admits(throttle, "alice", kClient), Is.True);
            }
        }

        [Test]
        public async Task BeginAttempt_AllowsAttemptsAgainAfterWindow()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 1, window: TimeSpan.FromMilliseconds(100));
            Fail(throttle, "alice", kClient);
            Assert.That(Admits(throttle, "alice", kClient), Is.False);

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            while (!Admits(throttle, "alice", kClient))
            {
                await Task.Delay(50, timeout.Token);
            }
        }

        [Test]
        public void BeginAttempt_GroupsUnknownClients()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 1, userFailures: 10);

            Assert.That(Admits(throttle, "alice", null), Is.True);
            Assert.That(Admits(throttle, "bob", null), Is.False);
        }

        [Test]
        public void BeginAttempt_CountsRunningAttemptsOfTheUserAsPossibleFailures()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 2);

            LoginAttempt? first = throttle.BeginAttempt("alice", kClient);
            using LoginAttempt? second = throttle.BeginAttempt("alice", kClient);
            using LoginAttempt? refused = throttle.BeginAttempt("alice", kClient);
            using LoginAttempt? otherUser = throttle.BeginAttempt("bob", kClient);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.Not.Null);
                Assert.That(second, Is.Not.Null);
                Assert.That(refused, Is.Null, "concurrent guesses must not exceed the failure limit");
                Assert.That(otherUser, Is.Not.Null);
            });
            first!.Dispose();
            first.Dispose();
            Assert.That(Admits(throttle, "alice", kClient), Is.True, "an ended attempt frees its place once");
            using LoginAttempt? third = throttle.BeginAttempt("alice", kClient);
            Assert.That(third, Is.Not.Null);
            Assert.That(Admits(throttle, "alice", kClient), Is.False);
        }

        [Test]
        public void BeginAttempt_FailureOfAnEndedAttemptStaysCounted()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 100, userFailures: 1);

            using (LoginAttempt attempt = throttle.BeginAttempt("alice", kClient)!)
            {
                attempt.RecordFailure();
            }

            Assert.That(Admits(throttle, "alice", kClient), Is.False);
        }

        [Test]
        public void RecordFailure_IgnoresAnonymousRequests()
        {
            using LoginThrottle throttle = CreateThrottle(clientAttempts: 10, userFailures: 1);

            Fail(throttle, null, kClient);
            Fail(throttle, "", kClient);

            Assert.That(Admits(throttle, "alice", kClient), Is.True);
        }

        [Test]
        public void ResolveHosts_ParsesLiteralsSkipsBlanksAndNormalizes()
        {
            List<IPAddress> addresses = LoginThrottleSettings.ResolveHosts(kTrustedHosts);

            Assert.That(addresses, Is.EquivalentTo([kUiServer, IPAddress.Parse("198.51.100.6")]));
        }

        [Test]
        public void ResolveHosts_SkipsUnresolvableHosts()
        {
            Assert.That(LoginThrottleSettings.ResolveHosts(kUnresolvableHosts), Is.Empty);
        }

        [Test]
        public void FromConfigFile_UsesDefaultsAndTrustsLoopback()
        {
            LoginThrottleSettings settings = LoginThrottleSettings.FromConfigFile();

            Assert.Multiple(() =>
            {
                Assert.That(settings.MaxDirectories, Is.EqualTo(LoginThrottleSettings.kDefaultMaxDirectories));
                Assert.That(settings.ClientAttemptsPerMinute, Is.EqualTo(LoginThrottleSettings.kDefaultClientAttemptsPerMinute));
                Assert.That(settings.UserFailuresPerMinute, Is.EqualTo(LoginThrottleSettings.kDefaultUserFailuresPerMinute));
                Assert.That(settings.TrustedClientAddresses, Does.Contain(IPAddress.Loopback));
                Assert.That(settings.TrustedClientAddresses, Does.Contain(IPAddress.IPv6Loopback));
            });
        }

        /// <summary>
        /// Returns a distinct end user address for each number.
        /// </summary>
        private static IPAddress ReportedClient(int number)
        {
            return IPAddress.Parse($"203.0.113.{number + 1}");
        }

        /// <summary>
        /// Begins an attempt and ends it at once, like a login that did not fail.
        /// </summary>
        private static bool Admits(LoginThrottle throttle, string? userName, IPAddress? client, IPAddress? reportedClient = null)
        {
            using LoginAttempt? attempt = throttle.BeginAttempt(userName, client, reportedClient);
            return attempt != null;
        }

        /// <summary>
        /// Begins an attempt that fails.
        /// </summary>
        private static void Fail(LoginThrottle throttle, string? userName, IPAddress? client, IPAddress? reportedClient = null)
        {
            using LoginAttempt attempt = throttle.BeginAttempt(userName, client, reportedClient) ?? throw new AssertionException("attempt refused");
            attempt.RecordFailure();
        }

        private static LoginThrottle CreateThrottle(int clientAttempts, int userFailures, List<IPAddress>? trusted = null, TimeSpan? window = null)
        {
            LoginThrottleSettings settings = new()
            {
                ClientAttemptsPerMinute = clientAttempts,
                UserFailuresPerMinute = userFailures,
                TrustedClientAddresses = trusted ?? []
            };
            return new LoginThrottle(settings, window ?? TimeSpan.FromMinutes(1));
        }
    }
}
