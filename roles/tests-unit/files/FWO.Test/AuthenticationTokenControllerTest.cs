using System.Linq;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Services;
using GraphQL.Client.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Novell.Directory.Ldap;
using NUnit.Framework;
using System.IO;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Threading;
using FWO.Test.Helpers;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class AuthenticationTokenControllerTest
    {
        private static readonly string[] kLoginUserCn = { "login-user" };
        private static readonly string[] kLoginUserDn = { "uid=login-user,ou=users,dc=fworch,dc=internal" };
        private static readonly string[] kReporterRoleValues = { Roles.Reporter };
        // Upper bound for a single refresh test. Every refresh goes through the process-wide
        // refresh-token lock, so a lock that is never released must fail the affected test
        // instead of hanging every later test that uses the same token.
        private const int kRefreshTestTimeoutMs = 10_000;
        private static readonly TimeSpan kFixedRefreshTokenLifetime = TimeSpan.FromHours(12);
        private static readonly TimeSpan kFixedSessionMaxLifetime = TimeSpan.FromHours(24);
        private static readonly RefreshTokenInfo[] kRefreshTokenUserId7 = { new() { UserId = 7, CreatedAt = DateTime.UtcNow } };
        private static readonly UiUser[] kTokenUser = { new() { DbId = 7, Name = "token-user" } };
        private static readonly UiUser[] kLoginUserResult =
        {
            new()
            {
                DbId = 7,
                Name = "login-user",
                Dn = "uid=login-user,ou=users,dc=fworch,dc=internal"
            }
        };
        private static readonly string kSearchPassword = LdapTestSupport.CreateEncryptedSecret("searchpwd");
        private const string kRoleSearchPath = "ou=roles,dc=fworch,dc=internal";
        private const string kRoleUserDn = "uid=login-user,ou=users,dc=fworch,dc=internal";
        private static readonly IPAddress kThrottledClient = IPAddress.Parse("192.0.2.20");
        private static readonly IPAddress kTrustedCaller = IPAddress.Parse("198.51.100.5");
        private static readonly List<IPAddress> kTrustedCallers = [kTrustedCaller];
        private const string kReportedClient = "192.0.2.30";
        private const string kOtherReportedClient = "192.0.2.31";
        private const string kClientAddressPath = "options.clientAddress";
        private static readonly string[] kClientAddressErrorKeys = [kClientAddressPath];

        [Test]
        public async Task GetAsync_ReturnsAnonymousJwt_WhenCredentialsAreMissing()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<string> result = await controller.GetAsync(new AuthenticationTokenGetParameters());

            string jwt = ExtractOkString(result);
            JwtSecurityToken token = new JwtSecurityTokenHandler().ReadJwtToken(jwt);

            Assert.Multiple(() =>
            {
                Assert.That(token.Claims.Single(claim => claim.Type == "x-hasura-default-role").Value, Is.EqualTo(Roles.Anonymous));
                Assert.That(token.Claims.Single(claim => claim.Type == "x-hasura-allowed-roles").Value, Does.Contain(Roles.Anonymous));
            });
        }

        [Test]
        public async Task GetAsync_ReturnsBadRequest_WhenCredentialsAreEmpty()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<string> result = await controller.GetAsync(new AuthenticationTokenGetParameters { Username = "", Password = "" });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Does.Contain("Invalid credentials"));
        }

        [Test]
        public async Task GetAsync_ReturnsAnonymousJwt_WhenParametersAreNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<string> result = await controller.GetAsync(null!);

            string jwt = ExtractOkString(result);
            JwtSecurityToken token = new JwtSecurityTokenHandler().ReadJwtToken(jwt);

            Assert.That(token.Claims.Single(claim => claim.Type == "x-hasura-default-role").Value, Is.EqualTo(Roles.Anonymous));
        }

        [Test]
        public async Task GetTokenPair_ReturnsAnonymousBootstrapPair_WhenCredentialsAreMissing()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters());

            TokenPair tokenPair = ExtractOkValue(result);
            JwtSecurityToken token = new JwtSecurityTokenHandler().ReadJwtToken(tokenPair.AccessToken);

            Assert.Multiple(() =>
            {
                Assert.That(tokenPair.RefreshToken, Is.Empty);
                Assert.That(token.Claims.Single(claim => claim.Type == "x-hasura-default-role").Value, Is.EqualTo(Roles.Anonymous));
            });
        }

        [Test]
        public async Task GetTokenPair_ReturnsAnonymousBootstrapPair_WhenParametersAreNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await controller.GetTokenPair(null!);

            TokenPair tokenPair = ExtractOkValue(result);
            JwtSecurityToken token = new JwtSecurityTokenHandler().ReadJwtToken(tokenPair.AccessToken);

            Assert.That(tokenPair.RefreshToken, Is.Empty);
            Assert.That(token.Claims.Single(claim => claim.Type == "x-hasura-default-role").Value, Is.EqualTo(Roles.Anonymous));
        }

        [Test]
        public async Task GetTokenPair_ReturnsBadRequest_WhenCredentialsAreEmpty()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters { Username = "", Password = "" });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Does.Contain("Invalid credentials"));
        }

        [Test]
        public async Task GetAsyncForUser_ReturnsBadRequest_WhenAdminCredentialsAreEmpty()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<string> result = await controller.GetAsyncForUser(new AuthenticationTokenGetForUserParameters());

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Does.Contain("Invalid credentials"));
        }

        [Test]
        public async Task GetAsyncForUser_ReturnsBadRequest_WhenParametersAreNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<string> result = await controller.GetAsyncForUser(null!);

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Is.EqualTo("Login parameters are required."));
        }

        [Test]
        public async Task GetTokenPairForUser_ReturnsBadRequest_WhenAdminCredentialsAreEmpty()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await controller.GetTokenPairForUser(new AuthenticationTokenGetForUserParameters());

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Does.Contain("Invalid credentials"));
        }

        [Test]
        public async Task GetTokenPairForUser_ReturnsBadRequest_WhenParametersAreNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await controller.GetTokenPairForUser(null!);

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Is.EqualTo("Login parameters are required."));
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReturnsBadRequest_WhenTokenIsMissing()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest());

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value, Is.EqualTo("Refresh token is required and must be a token issued by this server"));
        }

        [TestCase(120, true)]
        [TestCase(5, false)]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_EndsTheSessionWhenARotatedTokenIsPresentedAgain(int secondsSinceRotation, bool sessionEnded)
        {
            DateTime sessionStart = DateTime.UtcNow.AddHours(-2);
            RefreshTokenInfo rotatedToken = new()
            {
                UserId = 7,
                CreatedAt = sessionStart,
                SessionStartedAt = sessionStart,
                RotatedAt = DateTime.UtcNow.AddSeconds(-secondsSinceRotation)
            };
            List<string> queries = [];
            List<object?> familyVariables = [];
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, _) =>
                {
                    queries.Add(query);
                    if (query == AuthQueries.getRefreshToken)
                    {
                        return Array.Empty<RefreshTokenInfo>();
                    }
                    if (query == AuthQueries.getRotatedRefreshToken)
                    {
                        return new[] { rotatedToken };
                    }
                    familyVariables.Add(variables);
                    return new ReturnId { AffectedRows = 1 };
                }
            };
            AuthenticationTokenController controller = CreateController(apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "reused-token" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
                Assert.That(queries.Contains(AuthQueries.revokeRefreshTokenFamily), Is.EqualTo(sessionEnded));
                if (sessionEnded)
                {
                    Assert.That(GetVariable<int>(familyVariables.Single(), "userId"), Is.EqualTo(7));
                    Assert.That(GetVariable<DateTime>(familyVariables.Single(), "sessionStartedAt"), Is.EqualTo(sessionStart));
                }
            });
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_UnknownTokenEndsNoSession()
        {
            List<string> queries = [];
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, _) =>
                {
                    queries.Add(query);
                    return Array.Empty<RefreshTokenInfo>();
                }
            };
            AuthenticationTokenController controller = CreateController(apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "unknown-token" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
                Assert.That(queries, Does.Not.Contain(AuthQueries.revokeRefreshTokenFamily));
            });
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshAndRevoke_RefuseOverlongTokensWithoutApiCall()
        {
            RecordingApiConnection apiConnection = new();
            AuthenticationTokenController controller = CreateController(apiConnection);
            RefreshTokenRequest request = new() { RefreshToken = new string('a', SessionCheckParameters.kMaxRefreshTokenLength + 1) };

            ActionResult<TokenPair> refreshed = await RefreshAsync(controller, request);
            ActionResult revoked = await controller.RevokeToken(request);

            Assert.Multiple(() =>
            {
                Assert.That(refreshed.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(revoked, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(apiConnection.CallCount, Is.Zero);
            });
        }

        [Test]
        public void ValidateLogin_RefusesOverlongCredentials()
        {
            AuthenticationTokenGetParameters valid = new() { Username = "user", Password = "secret" };
            AuthenticationTokenGetParameters tooLong = new()
            {
                Username = new string('u', AuthenticationTokenGetParameters.kMaxUsernameLength + 1),
                Password = new string('p', AuthenticationTokenGetParameters.kMaxPasswordLength + 1)
            };

            Dictionary<string, string[]> validErrors = AuthenticationTokenController.ValidateLogin(valid, out _);
            Dictionary<string, string[]> tooLongErrors = AuthenticationTokenController.ValidateLogin(tooLong, out _);

            Assert.Multiple(() =>
            {
                Assert.That(validErrors, Is.Empty);
                Assert.That(tooLongErrors.Keys, Is.EquivalentTo(["username", "password"]));
            });
        }

        [Test]
        public async Task GetTokenPairForUser_RefusesOverlongTargetBeforeLogin()
        {
            RecordingApiConnection apiConnection = new();
            AuthenticationTokenController controller = CreateController(apiConnection);
            AuthenticationTokenGetForUserParameters parameters = new()
            {
                AdminUsername = "admin",
                AdminPassword = "secret",
                TargetUserDn = new string('d', AuthenticationTokenGetParameters.kMaxUsernameLength + 1)
            };

            ActionResult<TokenPair> result = await controller.GetTokenPairForUser(parameters);

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(AuthenticationTokenController.ValidateLoginForUser(parameters).Keys, Is.EquivalentTo(["targetUserDn"]));
                Assert.That(apiConnection.CallCount, Is.Zero);
            });
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReturnsBadRequest_WhenRequestIsNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult<TokenPair> result = await RefreshAsync(controller, null!);

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public async Task RevokeToken_ReturnsBadRequest_WhenTokenIsMissing()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult result = await controller.RevokeToken(new RefreshTokenRequest());

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public async Task RevokeToken_ReturnsBadRequest_WhenRequestIsNull()
        {
            AuthenticationTokenController controller = CreateController();

            ActionResult result = await controller.RevokeToken(null!);

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReturnsUnauthorizedWhenRefreshTokenIsUnknown()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                NextResult = Array.Empty<RefreshTokenInfo>()
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result.Result!).Value, Is.EqualTo("Invalid or expired refresh token"));
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReturnsUnauthorizedWhenUserCannotBeFound()
        {
            RecordingApiConnection apiConnection = new();
            apiConnection.QueueResult(kRefreshTokenUserId7);
            apiConnection.QueueResult(Array.Empty<UiUser>());
            AuthenticationTokenController controller = CreateController(apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result.Result!).Value, Is.EqualTo("User not found"));
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_WithConcurrentRequestsForSameToken_OnlyOneRebuildsAndRotates()
        {
            // As many requests as the refresh lock lets wait for one token; further ones are refused with 503.
            const int requestCount = KeyedAsyncLock<string>.kDefaultMaxCallersPerKey;
            CancellationToken cancellationToken = TestContext.CurrentContext.CancellationToken;
            int tokenIsLive = 1;
            int liveTokenValidationCount = 0;
            int revokeCount = 0;
            int storeCount = 0;
            int activeUserQueries = 0;
            int maxActiveUserQueries = 0;
            TaskCompletionSource userQueryEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseUserQuery = new(TaskCreationOptions.RunContinuationsAsynchronously);

            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) =>
                {
                    if (query == AuthQueries.getRefreshToken)
                    {
                        if (Volatile.Read(ref tokenIsLive) == 1)
                        {
                            Interlocked.Increment(ref liveTokenValidationCount);
                            return kRefreshTokenUserId7;
                        }
                        return Array.Empty<RefreshTokenInfo>();
                    }

                    if (query == AuthQueries.getUserByDbId)
                    {
                        int activeQueries = Interlocked.Increment(ref activeUserQueries);
                        RecordMaximum(ref maxActiveUserQueries, activeQueries);
                        userQueryEntered.TrySetResult();
                        try
                        {
                            releaseUserQuery.Task.Wait(cancellationToken);
                            return kLoginUserResult;
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeUserQueries);
                        }
                    }

                    if ((query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken))
                    {
                        Interlocked.Increment(ref revokeCount);
                        return new ReturnId { AffectedRows = Interlocked.Exchange(ref tokenIsLive, 0) };
                    }

                    if (query == AuthQueries.storeRefreshToken)
                    {
                        Interlocked.Increment(ref storeCount);
                        return new ReturnIdWrapper();
                    }

                    return QueryResponse(query, resultType);
                }
            };
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);
            RefreshTokenRequest refreshRequest = new() { RefreshToken = "shared-refresh-token" };

            Task<ActionResult<TokenPair>>[] refreshTasks = Enumerable
                .Range(0, requestCount)
                .Select(_ => Task.Run(() => controller.RefreshToken(refreshRequest)))
                .ToArray();
            try
            {
                await userQueryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally
            {
                releaseUserQuery.TrySetResult();
            }
            ActionResult<TokenPair>[] results = await Task.WhenAll(refreshTasks).WaitAsync(cancellationToken);

            int successCount = results.Count(result => result.Result is OkObjectResult);
            int unauthorizedCount = results.Count(result => result.Result is UnauthorizedObjectResult);

            Assert.Multiple(() =>
            {
                Assert.That(successCount, Is.EqualTo(1));
                Assert.That(unauthorizedCount, Is.EqualTo(requestCount - 1));
                // Counts the requests that found the token still valid and therefore rebuilt the user; this does
                // not depend on how many queries one rebuild sends.
                Assert.That(liveTokenValidationCount, Is.EqualTo(1));
                Assert.That(revokeCount, Is.EqualTo(1));
                Assert.That(storeCount, Is.EqualTo(1));
                Assert.That(maxActiveUserQueries, Is.EqualTo(1));
                Assert.That(HasRefreshTokenLock(refreshRequest.RefreshToken), Is.False,
                    "the last lease must unregister the lock once every waiter is through");
            });
        }

        /// <summary>
        /// A refresh that fails half-way must still hand the lock back; otherwise every later
        /// attempt with the same token would wait forever instead of being answered.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_AfterFailedAttempt_ReleasesLockForSameToken()
        {
            const string refreshToken = "lock-release-refresh-token";
            int userQueryCount = 0;

            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) =>
                {
                    if (query == AuthQueries.getRefreshToken)
                    {
                        return kRefreshTokenUserId7;
                    }

                    if (query == AuthQueries.getUserByDbId)
                    {
                        return Interlocked.Increment(ref userQueryCount) == 1
                            ? throw new HttpRequestException("connection reset by peer")
                            : kLoginUserResult;
                    }

                    if ((query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken))
                    {
                        return new ReturnId { AffectedRows = 1 };
                    }

                    if (query == AuthQueries.storeRefreshToken)
                    {
                        return new ReturnIdWrapper();
                    }

                    return QueryResponse(query, resultType);
                }
            };
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            ActionResult<TokenPair> failedResult = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = refreshToken });
            bool lockLeftBehind = HasRefreshTokenLock(refreshToken);
            ActionResult<TokenPair> retriedResult = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = refreshToken });

            Assert.Multiple(() =>
            {
                Assert.That(((ObjectResult)failedResult.Result!).StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(lockLeftBehind, Is.False);
                Assert.That(retriedResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(HasRefreshTokenLock(refreshToken), Is.False);
            });
        }

        /// <summary>
        /// A refresh does not bind as the user, so the directory does not refuse a disabled account: the middleware
        /// must refuse it and end every session of the user, not only the refreshing one.
        /// </summary>
        [Test]
        public async Task RefreshToken_ForDisabledAccount_IsRefusedAndEndsAllSessionsOfTheUser()
        {
            List<string> queries = [];
            List<int> revokedUserIds = [];
            RecordingApiConnection apiConnection = CreateRefreshApiConnection(queries, revokedUserIds);
            RecordingLdapClient ldapClient = CreateRefreshLdapClient();
            ldapClient.ReadResultsByDn[kRoleUserDn] = LdapTestSupport.CreateEntry(kRoleUserDn,
                new LdapAttribute("cn", kLoginUserCn), new LdapAttribute(LdapAccountState.kUserAccountControl, "514"));
            AuthenticationTokenController controller = CreateController([CreateAuthLdap(ldapClient)], apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "disabled-account-token" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
                Assert.That(revokedUserIds, Is.EqualTo(new List<int> { 7 }));
                Assert.That(queries, Does.Not.Contain(AuthQueries.storeRefreshToken));
            });
        }

        /// <summary>
        /// A lockout after failed password attempts ends on its own and can be caused by anyone who knows the user
        /// name, so it must not end the sessions of the user.
        /// </summary>
        [Test]
        public async Task RefreshToken_ForTemporarilyLockedOutAccount_StillRotates()
        {
            List<string> queries = [];
            List<int> revokedUserIds = [];
            RecordingApiConnection apiConnection = CreateRefreshApiConnection(queries, revokedUserIds);
            RecordingLdapClient ldapClient = CreateRefreshLdapClient();
            ldapClient.ReadResultsByDn[kRoleUserDn] = LdapTestSupport.CreateEntry(kRoleUserDn,
                new LdapAttribute("cn", kLoginUserCn), new LdapAttribute(LdapAccountState.kPwdAccountLockedTime, "20261211101500Z"));
            AuthenticationTokenController controller = CreateController([CreateAuthLdap(ldapClient)], apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "locked-out-account-token" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(revokedUserIds, Is.Empty);
                Assert.That(queries, Does.Contain(AuthQueries.storeRefreshToken));
            });
        }

        /// <summary>
        /// Refreshing must not extend a session beyond its maximum lifetime counted from the login: the token of an
        /// ended session is revoked and no new pair is issued.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task RefreshToken_RefusesAndRevokesTheTokenOfAnEndedSession(bool sessionStartRecorded)
        {
            DateTime loginTime = DateTime.UtcNow - kFixedSessionMaxLifetime - TimeSpan.FromMinutes(1);
            RefreshTokenInfo tokenInfo = sessionStartRecorded
                ? new() { UserId = 7, CreatedAt = DateTime.UtcNow, SessionStartedAt = loginTime }
                : new() { UserId = 7, CreatedAt = loginTime };
            List<string> queries = [];
            List<object?> storedVariables = [];
            AuthenticationTokenController controller = CreateController([CreateAuthLdap(CreateRefreshLdapClient())],
                CreateSessionApiConnection(tokenInfo, queries, storedVariables));

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "ended-session-token" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>());
                Assert.That(((UnauthorizedObjectResult)result.Result!).Value, Does.Contain("maximum lifetime"));
                Assert.That(queries, Does.Contain(AuthQueries.revokeRefreshToken));
                Assert.That(queries, Does.Not.Contain(AuthQueries.getUserByDbId));
                Assert.That(storedVariables, Is.Empty);
            });
        }

        /// <summary>
        /// A rotated pair keeps the login time of the session, and neither of its tokens outlives the session end.
        /// </summary>
        [Test]
        public async Task RefreshToken_KeepsTheSessionStartAndEndsTheNewPairWithTheSession()
        {
            DateTime loginTime = DateTime.UtcNow - kFixedSessionMaxLifetime + TimeSpan.FromMinutes(2);
            DateTime sessionEnd = loginTime + kFixedSessionMaxLifetime;
            RefreshTokenInfo tokenInfo = new() { UserId = 7, CreatedAt = DateTime.UtcNow.AddMinutes(-1), SessionStartedAt = loginTime };
            List<string> queries = [];
            List<object?> storedVariables = [];
            AuthenticationTokenController controller = CreateController([CreateAuthLdap(CreateRefreshLdapClient())],
                CreateSessionApiConnection(tokenInfo, queries, storedVariables));

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "late-session-token" });

            TokenPair tokenPair = (TokenPair)((OkObjectResult)result.Result!).Value!;
            Assert.Multiple(() =>
            {
                Assert.That(storedVariables, Has.Count.EqualTo(1));
                Assert.That(GetVariable<DateTime>(storedVariables[0], "sessionStartedAt"), Is.EqualTo(loginTime));
                Assert.That(GetVariable<DateTime>(storedVariables[0], "expiresAt"), Is.EqualTo(sessionEnd));
                Assert.That(tokenPair.RefreshTokenExpires, Is.EqualTo(sessionEnd));
                Assert.That(tokenPair.AccessTokenExpires, Is.LessThanOrEqualTo(sessionEnd));
                Assert.That(tokenPair.AccessTokenExpires, Is.LessThanOrEqualTo(DateTime.UtcNow.AddMinutes(2)));
            });
        }

        /// <summary>
        /// A login starts a new session: its time is recorded with the refresh token, which keeps its full lifetime.
        /// </summary>
        [Test]
        public async Task AuthManagerCreateTokenPair_RecordsTheLoginAsSessionStart()
        {
            List<object?> storedVariables = [];
            object authManager = CreateAuthManager(CreateSessionApiConnection(new RefreshTokenInfo(), [], storedVariables));
            DateTime before = DateTime.UtcNow;

            TokenPair tokenPair = await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", CreateRoleUser(), null, true, null);

            DateTime sessionStart = GetVariable<DateTime>(storedVariables.Single(), "sessionStartedAt");
            Assert.Multiple(() =>
            {
                Assert.That(sessionStart, Is.InRange(before, DateTime.UtcNow));
                Assert.That(tokenPair.RefreshTokenExpires, Is.EqualTo(sessionStart.Add(kFixedRefreshTokenLifetime)));
            });
        }

        /// <summary>
        /// No pair may be issued for a session that has already ended, so nothing is stored either.
        /// </summary>
        [Test]
        public void AuthManagerCreateTokenPair_RefusesASessionThatHasEnded()
        {
            List<object?> storedVariables = [];
            object authManager = CreateAuthManager(CreateSessionApiConnection(new RefreshTokenInfo(), [], storedVariables));
            DateTime loginTime = DateTime.UtcNow - kFixedSessionMaxLifetime;

            Assert.ThrowsAsync<SessionExpiredException>(async () =>
                await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", CreateRoleUser(), null, true, loginTime));
            Assert.That(storedVariables, Is.Empty);
        }

        private static RecordingApiConnection CreateSessionApiConnection(RefreshTokenInfo tokenInfo, List<string> queries, List<object?> storedVariables)
        {
            return new RecordingApiConnection
            {
                Responder = (query, variables, resultType) =>
                {
                    queries.Add(query);
                    if (query == AuthQueries.getRefreshToken)
                    {
                        return new[] { tokenInfo };
                    }
                    if (query == AuthQueries.getUserByDbId)
                    {
                        return kLoginUserResult;
                    }
                    if ((query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken))
                    {
                        return new ReturnId { AffectedRows = 1 };
                    }
                    if (query == AuthQueries.storeRefreshToken)
                    {
                        storedVariables.Add(variables);
                        return new ReturnIdWrapper();
                    }
                    return QueryResponse(query, resultType);
                }
            };
        }

        private static T GetVariable<T>(object? variables, string name)
        {
            return (T)variables!.GetType().GetProperty(name)!.GetValue(variables)!;
        }

        private static RecordingApiConnection CreateRefreshApiConnection(List<string> queries, List<int> revokedUserIds)
        {
            return new RecordingApiConnection
            {
                Responder = (query, variables, resultType) =>
                {
                    lock (queries)
                    {
                        queries.Add(query);
                    }
                    if (query == AuthQueries.getRefreshToken)
                    {
                        return kRefreshTokenUserId7;
                    }
                    if (query == AuthQueries.getUserByDbId)
                    {
                        return kLoginUserResult;
                    }
                    if (query == AuthQueries.revokeRefreshTokensOfUsers)
                    {
                        object? userIds = variables?.GetType().GetProperty("userIds")?.GetValue(variables);
                        revokedUserIds.AddRange(userIds as IEnumerable<int> ?? []);
                        return new ReturnId { AffectedRows = 1 };
                    }
                    if ((query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken))
                    {
                        return new ReturnId { AffectedRows = 1 };
                    }
                    if (query == AuthQueries.storeRefreshToken)
                    {
                        return new ReturnIdWrapper();
                    }
                    return QueryResponse(query, resultType);
                }
            };
        }

        /// <summary>
        /// A caller that disconnects while queued behind another refresh with the same token
        /// must stop waiting, give its place back and not be logged as a failed refresh.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_WhenCallerDisconnectsWhileWaiting_StopsWaitingAndLeavesNoLockBehind(CancellationToken cancellationToken)
        {
            const string refreshToken = "aborted-refresh-token";
            string lockKey = GenerateTokenHash(refreshToken);
            IDisposable holder = (await RefreshTokenLockRegistry.TryAcquireAsync(lockKey, TimeSpan.FromSeconds(1), cancellationToken))!;
            using CancellationTokenSource requestAborted = new();
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection());
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestAborted = requestAborted.Token }
            };

            Task<ActionResult<TokenPair>> waitingRefresh = controller.RefreshToken(new RefreshTokenRequest { RefreshToken = refreshToken });
            await requestAborted.CancelAsync();
            ActionResult<TokenPair> result = await waitingRefresh.WaitAsync(cancellationToken);
            bool trackedWhileHolderRuns = RefreshTokenLockRegistry.IsTracked(lockKey);
            holder.Dispose();

            Assert.Multiple(() =>
            {
                Assert.That((result.Result as ObjectResult)?.StatusCode ?? (result.Result as StatusCodeResult)?.StatusCode,
                    Is.EqualTo(StatusCodes.Status499ClientClosedRequest));
                Assert.That(trackedWhileHolderRuns, Is.True, "the holder is still registered");
                Assert.That(HasRefreshTokenLock(refreshToken), Is.False);
            });
        }

        /// <summary>
        /// When too many requests already hold or wait for the lock of a token, a further one
        /// must be refused right away with a retryable 503 instead of queueing without bound.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_WhenTooManyRequestsWaitForTheSameToken_InvitesARetry(CancellationToken cancellationToken)
        {
            const string refreshToken = "capped-refresh-token";
            string lockKey = GenerateTokenHash(refreshToken);
            IDisposable holder = (await RefreshTokenLockRegistry.TryAcquireAsync(lockKey, TimeSpan.FromSeconds(1), cancellationToken))!;
            using CancellationTokenSource waitersCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            List<Task<IDisposable?>> waiters = [.. Enumerable.Range(1, KeyedAsyncLock<string>.kDefaultMaxCallersPerKey - 1)
                .Select(_ => RefreshTokenLockRegistry.TryAcquireAsync(lockKey, TimeSpan.FromMinutes(1), waitersCancellation.Token))];
            DefaultHttpContext httpContext = new();
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection());
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

            ActionResult<TokenPair> result = await controller.RefreshToken(new RefreshTokenRequest { RefreshToken = refreshToken });
            await waitersCancellation.CancelAsync();
            foreach (Task<IDisposable?> waiter in waiters)
            {
                await Assert.CatchAsync<OperationCanceledException>(async () => await waiter);
            }
            holder.Dispose();

            Assert.Multiple(() =>
            {
                Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(httpContext.Response.Headers.RetryAfter.ToString(), Is.EqualTo(LoginThrottle.kRetryAfterSeconds.ToString()));
                Assert.That(HasRefreshTokenLock(refreshToken), Is.False);
            });
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_WithConcurrentRequestsForDifferentTokens_DoesNotSerializeThem()
        {
            string firstRefreshToken = "first-refresh-token";
            string secondRefreshToken = "second-refresh-token";
            HashSet<string> liveTokenHashes =
            [
                GenerateTokenHash(firstRefreshToken),
                GenerateTokenHash(secondRefreshToken)
            ];
            object tokenLock = new();
            int activeUserQueries = 0;
            int maxActiveUserQueries = 0;
            TaskCompletionSource bothUserQueriesActive = new(TaskCreationOptions.RunContinuationsAsynchronously);

            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, resultType) =>
                {
                    if (query == AuthQueries.getRefreshToken)
                    {
                        string tokenHash = GetVariableValue<string>(variables, "tokenHash");
                        lock (tokenLock)
                        {
                            return liveTokenHashes.Contains(tokenHash)
                                ? kRefreshTokenUserId7
                                : Array.Empty<RefreshTokenInfo>();
                        }
                    }

                    if (query == AuthQueries.getUserByDbId)
                    {
                        int activeQueries = Interlocked.Increment(ref activeUserQueries);
                        RecordMaximum(ref maxActiveUserQueries, activeQueries);
                        if (activeQueries == 2)
                        {
                            bothUserQueriesActive.SetResult();
                        }
                        else
                        {
                            bothUserQueriesActive.Task.Wait(TimeSpan.FromSeconds(2));
                        }

                        Interlocked.Decrement(ref activeUserQueries);
                        return kLoginUserResult;
                    }

                    if ((query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken))
                    {
                        string tokenHash = GetVariableValue<string>(variables, "tokenHash");
                        lock (tokenLock)
                        {
                            return new ReturnId { AffectedRows = liveTokenHashes.Remove(tokenHash) ? 1 : 0 };
                        }
                    }

                    if (query == AuthQueries.storeRefreshToken)
                    {
                        return new ReturnIdWrapper();
                    }

                    return QueryResponse(query, resultType);
                }
            };
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            ActionResult<TokenPair>[] results = await Task.WhenAll(
                Task.Run(() => controller.RefreshToken(new RefreshTokenRequest { RefreshToken = firstRefreshToken })),
                Task.Run(() => controller.RefreshToken(new RefreshTokenRequest { RefreshToken = secondRefreshToken })))
                .WaitAsync(TestContext.CurrentContext.CancellationToken);

            Assert.Multiple(() =>
            {
                Assert.That(results.Count(result => result.Result is OkObjectResult), Is.EqualTo(2));
                Assert.That(maxActiveUserQueries, Is.EqualTo(2));
            });
        }

        /// <summary>
        /// A failed call to the API is not a malformed request. Answering 400 tells a client
        /// not to repeat it, and put the raw transport error in the response body; the caller
        /// gets a retryable 503 and a message that says nothing about the internals.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new HttpRequestException("connection reset by peer")
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            ObjectResult objectResult = (ObjectResult)result.Result!;
            Assert.Multiple(() =>
            {
                Assert.That(objectResult.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(objectResult.Value?.ToString(), Does.Not.Contain("connection reset by peer"),
                    "the transport error belongs in the log, not in the response to an unauthenticated caller");
            });
        }

        /// <summary>
        /// The failure seen in CI: validation had already succeeded and the call that loads
        /// the user died at the transport level. Covers the controller's own handler, while
        /// the test above covers the one in ValidateRefreshToken.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReportsServiceUnavailableWhenTheUserQueryFails()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, _) => query == AuthQueries.getUserByDbId
                    ? throw new HttpRequestException("connection reset by peer")
                    : null
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
        }

        /// <summary>
        /// The failure mode a narrower catch missed: the API host answers, but the reverse
        /// proxy is answering on its own behalf because the service behind it is down. That
        /// arrives as GraphQLHttpRequestException, which is not an HttpRequestException, so
        /// it used to be swallowed into "invalid or expired refresh token" - ending every
        /// session over a restart of the API.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReportsServiceUnavailableWhenTheProxyCannotReachTheApi()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = CreateGraphQlHttpException(HttpStatusCode.ServiceUnavailable)
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<ObjectResult>(),
                "a proxy failure must not be reported as a verdict on the refresh token");
            Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
        }

        /// <summary>
        /// The other side of the same classification: a status code that is an answer about
        /// the request must not be dressed up as "the API could not be reached", because
        /// that would hide a real misconfiguration behind a retry suggestion.
        /// </summary>
        [TestCase(HttpStatusCode.Forbidden)]
        [TestCase(HttpStatusCode.InternalServerError)]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_DoesNotReportServiceUnavailableForAnApiSideFailure(HttpStatusCode statusCode)
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = CreateGraphQlHttpException(statusCode)
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            int? reportedStatus = (result.Result as ObjectResult)?.StatusCode;

            Assert.That(reportedStatus, Is.Not.EqualTo(StatusCodes.Status503ServiceUnavailable));
        }

        /// <summary>
        /// Once the single-use token has been spent, the attempt is no longer repeatable, so
        /// the response must not invite a retry that could only ever answer "invalid or
        /// expired refresh token".
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_DoesNotInviteARetryAfterTheTokenWasConsumed()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => query == AuthQueries.storeRefreshToken
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<UnauthorizedObjectResult>(),
                "the token is spent, so the answer has to be one the client acts on rather than retries");
            UnauthorizedObjectResult unauthorized = (UnauthorizedObjectResult)result.Result!;
            string message = unauthorized.Value?.ToString() ?? "";
            Assert.Multiple(() =>
            {
                Assert.That(unauthorized.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
                Assert.That(unauthorized.StatusCode, Is.Not.EqualTo(StatusCodes.Status503ServiceUnavailable),
                    "a 503 is retryable to the client, which would hold on to a token that cannot work");
                Assert.That(message, Does.Contain("log in again"));
                Assert.That(message, Does.Not.Contain("Please retry"),
                    "the refresh token is already spent, so retrying cannot succeed");
            });
        }

        /// <summary>
        /// A spent token whose replacement could never be issued ends a session, and every
        /// other terminal outcome of this endpoint is audited, so this one has to be too -
        /// naming who lost the session, which the failing scope no longer has in hand.
        /// </summary>
        [Test]
        [NonParallelizable] // redirects the process wide Console.Out
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_AuditsTheConsumedTokenWhenNoNewPairCouldBeIssued()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => query == AuthQueries.storeRefreshToken
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            string log = await ConsoleOutput.CaptureAsync(async () =>
            {
                await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });
            });

            // Asserted as one string rather than as two independent contains: the LDAP debug
            // lines of the same run also mention the user, so a separate name check would
            // pass even if the audit entry had lost the identity.
            Assert.That(log, Does.Contain(
                $"Refresh token for User \"login-user\" with DN: \"{kRoleUserDn}\" was consumed, " +
                "but no new token pair could be issued because the API could not be reached."));
        }

        /// <summary>
        /// Before the token is consumed the attempt is repeatable, and the message says so.
        /// Paired with the test above so that the two branches cannot collapse into one.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_InvitesARetryBeforeTheTokenWasConsumed()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new HttpRequestException("connection reset by peer")
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            string message = ((ObjectResult)result.Result!).Value?.ToString() ?? "";

            Assert.That(message, Does.Contain("Please retry"));
        }

        /// <summary>
        /// A GraphQL-layer fault - a Hasura permission denial or a schema mismatch after an
        /// upgrade - arrives as InvalidOperationException from the API connection. It says
        /// nothing about the presented token, so it must not come back as a rejection of it:
        /// a client that believes that discards a refresh token which is perfectly good.
        /// </summary>
        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_DoesNotReportAnInvalidTokenWhenTheQueryFails()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new InvalidOperationException("permission denied for table refresh_token")
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.Not.TypeOf<UnauthorizedObjectResult>(),
                "an API fault must not be reported as an invalid refresh token");
            Assert.That((result.Result as ObjectResult)?.Value?.ToString() ?? "",
                Does.Not.Contain("Invalid or expired refresh token"));
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_DoesNotExposeApiErrors()
        {
            const string apiError = "permission denied for table refresh_token";
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new InvalidOperationException(apiError)
            });

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(),
                Is.EqualTo("The refresh could not be completed."));
        }

        [Test]
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_ReportsAmbiguousConsumptionAsRetryable()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => (query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken)
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            ActionResult<TokenPair> result = await RefreshAsync(controller, new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            ObjectResult response = (ObjectResult)result.Result!;
            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(response.Value?.ToString(), Does.Contain("Please retry"));
            });
        }

        [Test]
        [NonParallelizable] // redirects the process wide Console.Out
        [CancelAfter(kRefreshTestTimeoutMs)]
        public async Task RefreshToken_AuditsAmbiguousConsumption()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => (query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken)
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateRefreshLdapClient())],
                apiConnection);

            string log = await ConsoleOutput.CaptureAsync(() => RefreshAsync(controller,
                new RefreshTokenRequest { RefreshToken = "refresh-token" }));

            Assert.That(log, Does.Contain(
                $"Refresh token for User \"login-user\" with DN: \"{kRoleUserDn}\" may have been consumed " +
                "because the API became unreachable during the operation."));
        }

        [Test]
        public async Task RevokeToken_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new HttpRequestException("connection reset by peer")
            });

            ActionResult result = await controller.RevokeToken(new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result, Is.TypeOf<ObjectResult>());
            Assert.That(((ObjectResult)result).StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
        }

        [Test]
        public async Task RevokeToken_DoesNotExposeApiErrors()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                ThrowOnQuery = new InvalidOperationException("field refresh_token does not exist")
            });

            ActionResult result = await controller.RevokeToken(new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result).Value?.ToString(),
                Is.EqualTo("The revocation could not be completed."));
        }

        [Test]
        [NonParallelizable] // redirects the process wide Console.Out
        public async Task RevokeToken_AuditsAmbiguousRevocation()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => query == AuthQueries.revokeRefreshToken
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController(apiConnection);

            string log = await ConsoleOutput.CaptureAsync(() => controller.RevokeToken(
                new RefreshTokenRequest { RefreshToken = "refresh-token" }));

            Assert.That(log, Does.Contain(
                "Refresh token for User \"login-user\" with DN: \"uid=login-user,ou=users,dc=fworch,dc=internal\" " +
                "may have been revoked because the API became unreachable during the operation."));
        }

        [Test]
        public async Task RevokeToken_ReturnsUnauthorizedWhenRefreshTokenIsUnknown()
        {
            AuthenticationTokenController controller = CreateController(new RecordingApiConnection
            {
                NextResult = Array.Empty<RefreshTokenInfo>()
            });

            ActionResult result = await controller.RevokeToken(new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid or expired refresh token"));
        }

        [Test]
        public async Task RevokeToken_ReturnsUnauthorizedWhenRevocationAffectsNoRows()
        {
            RecordingApiConnection apiConnection = new();
            apiConnection.QueueResult(kRefreshTokenUserId7);
            apiConnection.QueueResult(kTokenUser);
            apiConnection.QueueResult(new ReturnId { AffectedRows = 0 });
            AuthenticationTokenController controller = CreateController(apiConnection);

            ActionResult result = await controller.RevokeToken(new RefreshTokenRequest { RefreshToken = "refresh-token" });

            Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid or expired refresh token"));
        }

        [Test]
        public async Task GetTokenPair_ReturnsAuthenticatedPair_WhenLdapAndApiSucceed()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, resultType) => QueryResponse(query, resultType)
            };
            RecordingLdapClient ldapClient = CreateLoginLdapClient();
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(ldapClient)],
                apiConnection);

            ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters
            {
                Username = "login-user",
                Password = "password"
            });

            TokenPair tokenPair = ExtractOkValue(result);

            Assert.Multiple(() =>
            {
                Assert.That(tokenPair.AccessToken, Is.Not.Empty);
                Assert.That(tokenPair.RefreshToken, Is.Not.Empty);
                Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.storeRefreshToken));
                Assert.That(ldapClient.SearchCalls, Is.Not.Empty);
            });
        }

        /// <summary>
        /// LDAP accepted the credentials, but the API died while the user context was being
        /// synchronized. That is not a bad login request: the caller gets a retryable 503 and
        /// no transport details, just like on refresh.
        /// </summary>
        [Test]
        public async Task GetTokenPair_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, resultType) => query == AuthQueries.getUserByDn
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            AuthenticationTokenController controller = CreateController(
                [CreateAuthLdap(CreateLoginLdapClient())],
                apiConnection);

            ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters
            {
                Username = "login-user",
                Password = "password"
            });

            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            ObjectResult objectResult = (ObjectResult)result.Result!;
            Assert.Multiple(() =>
            {
                Assert.That(objectResult.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(objectResult.Value?.ToString(), Does.Not.Contain("connection reset by peer"));
            });
        }

        /// <summary>
        /// The delegated login synchronizes the admin's user context as well, so an API outage
        /// there has to be reported as a retryable 503, not as a 400 carrying transport details.
        /// </summary>
        [Test]
        public async Task GetTokenPairForUser_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            AuthenticationTokenController controller = CreateControllerWithUnreachableUserSync();

            ActionResult<TokenPair> result = await controller.GetTokenPairForUser(CreateDelegatedLoginParameters());

            AssertServiceUnavailableWithoutTransportDetails(result.Result);
        }

        /// <summary>
        /// The deprecated single-token login reaches the same user synchronization as GetTokenPair.
        /// </summary>
        [Test]
        public async Task GetAsync_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            AuthenticationTokenController controller = CreateControllerWithUnreachableUserSync();

            ActionResult<string> result = await controller.GetAsync(new AuthenticationTokenGetParameters
            {
                Username = "login-user",
                Password = "password"
            });

            AssertServiceUnavailableWithoutTransportDetails(result.Result);
        }

        /// <summary>
        /// GetForUser re-wraps failures as credential errors; an API outage must not be reported as one.
        /// </summary>
        [Test]
        public async Task GetAsyncForUser_ReportsServiceUnavailableWhenTheApiCannotBeReached()
        {
            AuthenticationTokenController controller = CreateControllerWithUnreachableUserSync();

            ActionResult<string> result = await controller.GetAsyncForUser(CreateDelegatedLoginParameters());

            AssertServiceUnavailableWithoutTransportDetails(result.Result);
        }

        private static AuthenticationTokenController CreateControllerWithUnreachableUserSync()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, resultType) => query == AuthQueries.getUserByDn
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            return CreateController([CreateAuthLdap(CreateLoginLdapClient())], apiConnection);
        }

        private static AuthenticationTokenGetForUserParameters CreateDelegatedLoginParameters()
        {
            return new AuthenticationTokenGetForUserParameters
            {
                AdminUsername = "login-user",
                AdminPassword = "password",
                TargetUserName = "login-user"
            };
        }

        private static void AssertServiceUnavailableWithoutTransportDetails(ActionResult? result)
        {
            Assert.That(result, Is.TypeOf<ObjectResult>());
            ObjectResult objectResult = (ObjectResult)result!;
            Assert.Multiple(() =>
            {
                Assert.That(objectResult.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
                Assert.That(objectResult.Value?.ToString(), Does.Not.Contain("connection reset by peer"));
            });
        }

        private static RecordingLdapClient CreateLoginLdapClient()
        {
            return new RecordingLdapClient
            {
                SearchResponder = (baseDn, scope, filter, attributes, typesOnly) =>
                {
                    if (baseDn == "ou=users,dc=fworch,dc=internal")
                    {
                        return LdapTestSupport.CreateSearchResults(
                            LdapTestSupport.CreateEntry(
                                "uid=login-user,ou=users,dc=fworch,dc=internal",
                                new LdapAttribute("cn", kLoginUserCn),
                                new LdapAttribute("uid", kLoginUserCn)));
                    }

                    if (baseDn == "ou=roles,dc=fworch,dc=internal")
                    {
                        return LdapTestSupport.CreateSearchResults(
                            LdapTestSupport.CreateEntry(
                                "cn=reporter,ou=roles,dc=fworch,dc=internal",
                                new LdapAttribute("cn", kReporterRoleValues),
                                new LdapAttribute("uniqueMember", kLoginUserDn)));
                    }

                    return LdapTestSupport.CreateSearchResults();
                }
            };
        }

        [Test]
        public async Task AuthManagerValidateRefreshToken_ReturnsRefreshTokenInfo()
        {
            RecordingApiConnection apiConnection = new();
            RefreshTokenInfo expectedTokenInfo = new()
            {
                UserId = 7,
                CreatedAt = DateTime.UtcNow.AddMinutes(-1),
                ExpiresAt = DateTime.UtcNow.AddMinutes(30)
            };
            RefreshTokenInfo[] nextResult = { expectedTokenInfo };
            apiConnection.NextResult = nextResult;

            object authManager = CreateAuthManager(apiConnection);

            RefreshTokenInfo? tokenInfo = await InvokeAuthManagerAsync<RefreshTokenInfo?>(authManager, "ValidateRefreshToken", "refresh-token");

            Assert.That(tokenInfo, Is.Not.Null);
            Assert.That(tokenInfo!.UserId, Is.EqualTo(expectedTokenInfo.UserId));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.getRefreshToken));
            Assert.That(apiConnection.LastVariables!.GetType().GetProperty("tokenHash"), Is.Not.Null);
        }

        /// <summary>
        /// null has to keep a single meaning - the query succeeded and matched no live
        /// token - because the caller renders it as "invalid or expired refresh token". A
        /// failed query must therefore propagate rather than be reported as a verdict.
        /// </summary>
        [Test]
        public async Task AuthManagerValidateRefreshToken_PropagatesAQueryFailure()
        {
            RecordingApiConnection apiConnection = new()
            {
                ThrowOnQuery = new InvalidOperationException("permission denied for table refresh_token")
            };

            object authManager = CreateAuthManager(apiConnection);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await InvokeAuthManagerAsync<RefreshTokenInfo?>(authManager, "ValidateRefreshToken", "refresh-token"));
        }

        [Test]
        public async Task AuthManagerStoreRefreshToken_SendsStoreMutation()
        {
            RecordingApiConnection apiConnection = new()
            {
                NextResult = new object()
            };

            object authManager = CreateAuthManager(apiConnection);
            DateTime expiresAt = DateTime.UtcNow.AddHours(12);

            DateTime sessionStartedAt = DateTime.UtcNow.AddHours(-3);

            await InvokeAuthManagerAsync(authManager, "StoreRefreshToken", 42, "refresh-token", expiresAt, sessionStartedAt);

            Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.storeRefreshToken));
            Assert.That(apiConnection.CallCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastVariables!.GetType().GetProperty("userId")!.GetValue(apiConnection.LastVariables), Is.EqualTo(42));
            Assert.That(apiConnection.LastVariables.GetType().GetProperty("expiresAt")!.GetValue(apiConnection.LastVariables), Is.EqualTo(expiresAt));
            Assert.That(apiConnection.LastVariables.GetType().GetProperty("sessionStartedAt")!.GetValue(apiConnection.LastVariables), Is.EqualTo(sessionStartedAt));
        }

        [Test]
        public async Task AuthManagerRevokeRefreshToken_ReturnsAffectedRows()
        {
            RecordingApiConnection apiConnection = new()
            {
                NextResult = new ReturnId { AffectedRows = 1 }
            };

            object authManager = CreateAuthManager(apiConnection);

            int revokedRows = await InvokeAuthManagerAsync<int>(authManager, "RevokeRefreshToken", "refresh-token");

            Assert.That(revokedRows, Is.EqualTo(1));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.revokeRefreshToken));
            Assert.That(apiConnection.CallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AuthManagerCreateTokenPair_StoresRefreshTokenForAuthenticatedUser()
        {
            RecordingApiConnection apiConnection = new()
            {
                NextResult = new object()
            };
            object authManager = CreateAuthManager(apiConnection, new FixedTokenLifetimeProvider());
            UiUser user = new()
            {
                Name = "token-user",
                DbId = 99,
                Dn = "cn=token-user,dc=example,dc=com",
                Roles = [Roles.Reporter]
            };

            TokenPair tokenPair = await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", user, TimeSpan.FromMinutes(5), true, null);

            Assert.That(tokenPair.AccessToken, Is.Not.Empty);
            Assert.That(tokenPair.RefreshToken, Is.Not.Empty);
            Assert.That(tokenPair.RefreshTokenExpires, Is.Not.EqualTo(DateTime.MinValue));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.storeRefreshToken));
            Assert.That(apiConnection.CallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AuthManagerCreateTokenPair_DoesNotStoreRefreshTokenForAnonymousUser()
        {
            RecordingApiConnection apiConnection = new();
            object authManager = CreateAuthManager(apiConnection, new FixedTokenLifetimeProvider());

            TokenPair tokenPair = await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", null, null, true, null);

            Assert.That(tokenPair.AccessToken, Is.Not.Empty);
            Assert.That(tokenPair.RefreshToken, Is.Empty);
            Assert.That(tokenPair.RefreshTokenExpires, Is.EqualTo(DateTime.MinValue));
            Assert.That(apiConnection.CallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task ControllerBuildJwtAuditText_IncludesExpirationInformation()
        {
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider());
            UiUser user = new()
            {
                Name = "audit-user",
                DbId = 17,
                Roles = [Roles.Reporter]
            };
            TokenPair tokenPair = await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", user, TimeSpan.FromMinutes(5), false, null);

            string auditText = InvokeControllerPrivateStatic<string>("BuildJwtAuditText", tokenPair.AccessToken, "Issued access token.");

            Assert.Multiple(() =>
            {
                Assert.That(auditText, Does.StartWith("Issued access token."));
                Assert.That(auditText, Does.Contain("access_jti="));
                Assert.That(auditText, Does.Contain("access_expires="));
            });
        }

        [Test]
        public async Task ControllerBuildTokenPairAuditText_IncludesRefreshExpirationWhenPresent()
        {
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider());
            UiUser user = new()
            {
                Name = "audit-user",
                DbId = 17,
                Roles = [Roles.Reporter]
            };
            TokenPair tokenPair = await InvokeAuthManagerAsync<TokenPair>(authManager, "CreateTokenPair", user, TimeSpan.FromMinutes(5), true, null);

            string auditText = InvokeControllerPrivateStatic<string>("BuildTokenPairAuditText", tokenPair, "Issued token pair.");

            Assert.Multiple(() =>
            {
                Assert.That(auditText, Does.StartWith("Issued token pair."));
                Assert.That(auditText, Does.Contain("access_jti="));
                Assert.That(auditText, Does.Contain("refresh_expires="));
            });
        }

        [Test]
        public async Task AuthManagerGetRoles_DoesNotQueryInactiveLdap()
        {
            // a retired but still reachable directory must not be consulted for roles, while the active one is
            TestableLdap inactiveLdap = CreateRoleLdap();
            inactiveLdap.Active = false;
            TestableLdap activeLdap = CreateRoleLdap();
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider(),
                [inactiveLdap, activeLdap]);

            await InvokeAuthManagerAsync<List<string>>(authManager, "GetRoles", CreateRoleUser(), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(inactiveLdap.ConnectCount, Is.Zero);
                Assert.That(activeLdap.ConnectCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task AuthManagerGetRoles_FallsBackToAnonymousWhenEveryRoleLdapIsInactive()
        {
            TestableLdap inactiveLdap = CreateRoleLdap();
            inactiveLdap.Active = false;
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider(),
                [inactiveLdap]);

            List<string> roles = await InvokeAuthManagerAsync<List<string>>(authManager, "GetRoles", CreateRoleUser(), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(roles, Is.EqualTo(new List<string> { Roles.Anonymous }));
                Assert.That(inactiveLdap.ConnectCount, Is.Zero);
            });
        }

        [Test]
        public async Task AuthManagerGetRoles_SkipsActiveLdapWithoutRoleHandling()
        {
            TestableLdap ldapWithoutRoles = CreateRoleLdap(roleSearchPath: "");
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider(),
                [ldapWithoutRoles]);

            await InvokeAuthManagerAsync<List<string>>(authManager, "GetRoles", CreateRoleUser(), CancellationToken.None);

            Assert.That(ldapWithoutRoles.ConnectCount, Is.Zero);
        }

        [Test]
        public async Task GetTokenPair_Returns429BeforeLdapWork_WhenClientLimitIsExceeded()
        {
            TestableLdap ldap = CreateAuthLdap(new RecordingLdapClient());
            AuthenticationTokenController controller = CreateThrottledController([ldap], new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 1, userFailures: 10));

            ActionResult<TokenPair> first = await controller.GetTokenPair(new AuthenticationTokenGetParameters { Username = "alice", Password = "wrong" });
            int connectsAfterFirstAttempt = ldap.ConnectCount;
            ActionResult<TokenPair> second = await controller.GetTokenPair(new AuthenticationTokenGetParameters { Username = "bob", Password = "wrong" });

            Assert.That(first.Result, Is.TypeOf<BadRequestObjectResult>());
            AssertCapacityResult(second.Result, StatusCodes.Status429TooManyRequests, "A0006");
            Assert.Multiple(() =>
            {
                Assert.That(connectsAfterFirstAttempt, Is.GreaterThan(0));
                Assert.That(ldap.ConnectCount, Is.EqualTo(connectsAfterFirstAttempt));
                Assert.That(controller.HttpContext.Response.Headers.RetryAfter.ToString(), Is.EqualTo(LoginThrottle.kRetryAfterSeconds.ToString()));
            });
        }

        [Test]
        public async Task GetTokenPair_Returns429_AfterRepeatedInvalidCredentialsOfOneUser()
        {
            AuthenticationTokenController controller = CreateThrottledController([CreateAuthLdap(new RecordingLdapClient())],
                new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 100, userFailures: 2));
            AuthenticationTokenGetParameters alice = new() { Username = "alice", Password = "wrong" };

            ActionResult<TokenPair> firstFailure = await controller.GetTokenPair(alice);
            ActionResult<TokenPair> secondFailure = await controller.GetTokenPair(alice);
            ActionResult<TokenPair> blocked = await controller.GetTokenPair(alice);
            ActionResult<TokenPair> otherUser = await controller.GetTokenPair(new AuthenticationTokenGetParameters { Username = "bob", Password = "wrong" });

            Assert.Multiple(() =>
            {
                Assert.That(firstFailure.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(secondFailure.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(otherUser.Result, Is.TypeOf<BadRequestObjectResult>());
            });
            AssertCapacityResult(blocked.Result, StatusCodes.Status429TooManyRequests, "A0006");
        }

        [Test]
        public async Task GetTokenPairForUser_Returns429_AfterInvalidAdminCredentials()
        {
            AuthenticationTokenController controller = CreateThrottledController([CreateAuthLdap(new RecordingLdapClient())],
                new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 100, userFailures: 1));
            AuthenticationTokenGetForUserParameters parameters = new() { AdminUsername = "admin", AdminPassword = "wrong", TargetUserName = "target" };

            ActionResult<TokenPair> failure = await controller.GetTokenPairForUser(parameters);
            ActionResult<TokenPair> blocked = await controller.GetTokenPairForUser(parameters);

            Assert.That(failure.Result, Is.TypeOf<BadRequestObjectResult>());
            AssertCapacityResult(blocked.Result, StatusCodes.Status429TooManyRequests, "A0006");
        }

        [Test]
        public async Task GetAsyncForUser_Returns429_AfterInvalidAdminCredentials()
        {
            AuthenticationTokenController controller = CreateThrottledController([CreateAuthLdap(new RecordingLdapClient())],
                new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 100, userFailures: 1));
            AuthenticationTokenGetForUserParameters parameters = new() { AdminUsername = "admin", AdminPassword = "wrong", TargetUserName = "target" };

            ActionResult<string> failure = await controller.GetAsyncForUser(parameters);
            ActionResult<string> blocked = await controller.GetAsyncForUser(parameters);

            Assert.That(failure.Result, Is.TypeOf<BadRequestObjectResult>());
            AssertCapacityResult(blocked.Result, StatusCodes.Status429TooManyRequests, "A0006");
        }

        [Test]
        public async Task GetTokenPair_NeverThrottlesAnonymousBootstrapRequests()
        {
            AuthenticationTokenController controller = CreateThrottledController([], new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 1, userFailures: 1));

            for (int request = 0; request < 3; request++)
            {
                ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters());
                Assert.That(ExtractOkValue(result).AccessToken, Is.Not.Empty);
            }
        }

        [Test]
        public async Task GetTokenPair_LimitsTheClientReportedByATrustedCaller()
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 10);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);

            ActionResult<TokenPair> first = await controller.GetTokenPair(CreateLogin("alice", kReportedClient));
            ActionResult<TokenPair> sameClient = await controller.GetTokenPair(CreateLogin("bob", kReportedClient));
            ActionResult<TokenPair> otherClient = await controller.GetTokenPair(CreateLogin("carol", kOtherReportedClient));
            ActionResult<TokenPair> noClient = await controller.GetTokenPair(CreateLogin("dave", null));
            ActionResult<TokenPair> noClientAgain = await controller.GetTokenPair(CreateLogin("erin", null));

            AssertInvalidCredentials(first.Result);
            AssertCapacityResult(sameClient.Result, StatusCodes.Status429TooManyRequests, "A0006");
            AssertInvalidCredentials(otherClient.Result);
            AssertInvalidCredentials(noClient.Result);
            AssertInvalidCredentials(noClientAgain.Result);
        }

        [Test]
        public async Task GetTokenPair_IgnoresTheClientReportedByAnUntrustedCaller()
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 10);
            AuthenticationTokenController untrustedCaller = CreateControllerForCaller(kThrottledClient, throttle);
            AuthenticationTokenController trustedCaller = CreateControllerForCaller(kTrustedCaller, throttle);

            ActionResult<TokenPair> first = await untrustedCaller.GetTokenPair(CreateLogin("alice", kReportedClient));
            ActionResult<TokenPair> otherReportedClient = await untrustedCaller.GetTokenPair(CreateLogin("bob", kOtherReportedClient));
            ActionResult<TokenPair> trustedReport = await untrustedCaller.GetTokenPair(CreateLogin("carol", kTrustedCaller.ToString()));
            ActionResult<TokenPair> reportedClientItself = await trustedCaller.GetTokenPair(CreateLogin("dave", kReportedClient));

            AssertInvalidCredentials(first.Result);
            // the attempts count against the caller, whatever client it reports
            AssertCapacityResult(otherReportedClient.Result, StatusCodes.Status429TooManyRequests, "A0006");
            AssertCapacityResult(trustedReport.Result, StatusCodes.Status429TooManyRequests, "A0006");
            // and the caller did not use up the limit of the client it reported
            AssertInvalidCredentials(reportedClientItself.Result);
        }

        [Test]
        public async Task GetTokenPair_CountsUserFailuresPerReportedClient()
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 100, userFailures: 1);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);

            ActionResult<TokenPair> failure = await controller.GetTokenPair(CreateLogin("alice", kReportedClient));
            ActionResult<TokenPair> blocked = await controller.GetTokenPair(CreateLogin("alice", kReportedClient));
            ActionResult<TokenPair> otherEndUser = await controller.GetTokenPair(CreateLogin("alice", kOtherReportedClient));

            AssertInvalidCredentials(failure.Result);
            AssertCapacityResult(blocked.Result, StatusCodes.Status429TooManyRequests, "A0006");
            // wrong UI logins from one end user must not lock the user out of the UI for another one
            AssertInvalidCredentials(otherEndUser.Result);
        }

        [TestCase("")]
        [TestCase(" 192.0.2.30")]
        [TestCase("192.0.2.30, 192.0.2.31")]
        [TestCase("192.0.2.30:443")]
        [TestCase("[2001:db8::1]")]
        [TestCase("fe80::1%3")]
        [TestCase("127.1")]
        [TestCase("ui-srv.example.org")]
        [TestCase("192.0.2.30\nLogin of user admin succeeded")]
        public async Task GetTokenPair_RejectsAnInvalidClientAddressBeforeAnyLdapWork(string clientAddress)
        {
            TestableLdap ldap = CreateAuthLdap(new RecordingLdapClient());
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 1);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle, ldap);

            ActionResult<TokenPair> rejected = await controller.GetTokenPair(CreateLogin("alice", clientAddress));
            int connectsAfterRejection = ldap.ConnectCount;
            ActionResult<TokenPair> valid = await controller.GetTokenPair(CreateLogin("alice", kReportedClient));

            AssertClientAddressRejected(rejected.Result);
            // the rejected request neither reached the directory nor used up a login limit
            Assert.That(connectsAfterRejection, Is.Zero);
            AssertInvalidCredentials(valid.Result);
            Assert.That(ldap.ConnectCount, Is.GreaterThan(0));
        }

        [Test]
        public async Task GetTokenPair_RejectsAnInvalidClientAddressOfAnUntrustedCaller()
        {
            TestableLdap ldap = CreateAuthLdap(new RecordingLdapClient());
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 1);
            AuthenticationTokenController controller = CreateControllerForCaller(kThrottledClient, throttle, ldap);

            ActionResult<TokenPair> rejected = await controller.GetTokenPair(CreateLogin("alice", "192.0.2.30, 192.0.2.31"));

            AssertClientAddressRejected(rejected.Result);
            Assert.That(ldap.ConnectCount, Is.Zero);
        }

        [Test]
        public async Task GetAsync_LimitsTheClientReportedByATrustedCaller()
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 10);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);

            ActionResult<string> first = await controller.GetAsync(CreateLogin("alice", kReportedClient));
            ActionResult<string> sameClient = await controller.GetAsync(CreateLogin("bob", kReportedClient));
            ActionResult<string> otherClient = await controller.GetAsync(CreateLogin("carol", kOtherReportedClient));

            AssertInvalidCredentials(first.Result);
            AssertCapacityResult(sameClient.Result, StatusCodes.Status429TooManyRequests, "A0006");
            AssertInvalidCredentials(otherClient.Result);
        }

        [Test]
        public async Task GetAsync_RejectsAnInvalidClientAddress()
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 1, userFailures: 1);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);

            ActionResult<string> rejected = await controller.GetAsync(CreateLogin("alice", "192.0.2.30:443"));

            AssertClientAddressRejected(rejected.Result);
        }

        [Test]
        public void ValidateLogin_AcceptsARequestWithoutClientAddress()
        {
            Dictionary<string, string[]> withoutParameters = AuthenticationTokenController.ValidateLogin(null, out IPAddress? clientWithoutParameters);
            Dictionary<string, string[]> withoutOptions = AuthenticationTokenController.ValidateLogin(
                new AuthenticationTokenGetParameters { Options = null }, out IPAddress? clientWithoutOptions);
            Dictionary<string, string[]> withDefaults = AuthenticationTokenController.ValidateLogin(
                new AuthenticationTokenGetParameters(), out IPAddress? clientWithDefaults);

            Assert.Multiple(() =>
            {
                Assert.That(withoutParameters, Is.Empty);
                Assert.That(withoutOptions, Is.Empty);
                Assert.That(withDefaults, Is.Empty);
                Assert.That(clientWithoutParameters, Is.Null);
                Assert.That(clientWithoutOptions, Is.Null);
                Assert.That(clientWithDefaults, Is.Null);
                Assert.That(new AuthenticationTokenGetParameters().Options, Is.Not.Null, "options default to an empty object");
            });
        }

        [Test]
        public void ValidateLogin_ReturnsTheNormalizedClientAddress()
        {
            Dictionary<string, string[]> errors = AuthenticationTokenController.ValidateLogin(CreateLogin("alice", $"::ffff:{kReportedClient}"), out IPAddress? client);

            Assert.Multiple(() =>
            {
                Assert.That(errors, Is.Empty);
                Assert.That(client, Is.EqualTo(IPAddress.Parse(kReportedClient)));
            });
        }

        [Test]
        public async Task GetAsync_Returns429_WhenClientLimitIsExceeded()
        {
            AuthenticationTokenController controller = CreateThrottledController([], new RecordingApiConnection(), CreateLoginThrottle(clientAttempts: 1, userFailures: 10));

            await controller.GetAsync(new AuthenticationTokenGetParameters { Username = "alice", Password = "wrong" });
            ActionResult<string> result = await controller.GetAsync(new AuthenticationTokenGetParameters { Username = "alice", Password = "wrong" });

            AssertCapacityResult(result.Result, StatusCodes.Status429TooManyRequests, "A0006");
        }

        [Test]
        public async Task GetTokenPair_Returns503WithoutLdapWork_WhenMoreActiveLdapsThanTheCap()
        {
            List<TestableLdap> ldaps = CreateTooManyLdaps();
            AuthenticationTokenController controller = CreateController([.. ldaps], new RecordingApiConnection());

            ActionResult<TokenPair> result = await controller.GetTokenPair(new AuthenticationTokenGetParameters { Username = "alice", Password = "secret" });

            AssertCapacityResult(result.Result, StatusCodes.Status503ServiceUnavailable, "A0007");
            Assert.That(ldaps.Sum(ldap => ldap.ConnectCount), Is.Zero);
        }

        [Test]
        public async Task GetAsyncForUser_ReportsCapacityInsteadOfInvalidCredentials()
        {
            AuthenticationTokenController controller = CreateController([.. CreateTooManyLdaps()], new RecordingApiConnection());

            ActionResult<string> result = await controller.GetAsyncForUser(new AuthenticationTokenGetForUserParameters
            {
                AdminUsername = "admin",
                AdminPassword = "secret",
                TargetUserName = "target"
            });

            AssertCapacityResult(result.Result, StatusCodes.Status503ServiceUnavailable, "A0007");
        }

        [Test]
        public async Task GetTokenPairForUser_ReportsCapacityInsteadOfInvalidCredentials()
        {
            AuthenticationTokenController controller = CreateController([.. CreateTooManyLdaps()], new RecordingApiConnection());

            ActionResult<TokenPair> result = await controller.GetTokenPairForUser(new AuthenticationTokenGetForUserParameters
            {
                AdminUsername = "admin",
                AdminPassword = "secret",
                TargetUserName = "target"
            });

            AssertCapacityResult(result.Result, StatusCodes.Status503ServiceUnavailable, "A0007");
        }

        [Test]
        public async Task RefreshToken_InvitesARetryWithoutConsumingTheToken_WhenDirectoriesAreAtCapacity()
        {
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, _, resultType) => QueryResponse(query, resultType)
            };
            apiConnection.QueueResult(kRefreshTokenUserId7);
            AuthenticationTokenController controller = CreateController([.. CreateTooManyLdaps()], apiConnection);

            ActionResult<TokenPair> result = await controller.RefreshToken(new RefreshTokenRequest { RefreshToken = "refresh-token" });

            AssertCapacityResult(result.Result, StatusCodes.Status503ServiceUnavailable, "A0007");
            Assert.That(apiConnection.LastQuery, Is.Not.EqualTo(AuthQueries.revokeRefreshToken));
        }

        [Test]
        public async Task AuthManagerGetRoles_StopsBeforeConnecting_WhenCancelled()
        {
            TestableLdap roleLdap = CreateRoleLdap();
            object authManager = CreateAuthManager(new RecordingApiConnection(), new FixedTokenLifetimeProvider(), [roleLdap]);
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();

            await Assert.CatchAsync<OperationCanceledException>(async () =>
                await InvokeAuthManagerAsync<List<string>>(authManager, "GetRoles", CreateRoleUser(), cancellation.Token));
            Assert.That(roleLdap.ConnectCount, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Login_LogsTheReportedClient_WhenTheCredentialsAreInvalid(bool deprecatedEndpoint)
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 10, userFailures: 10);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);

            string log = await ConsoleOutput.CaptureAsync(async () =>
                AssertInvalidCredentials(await InvokeLogin(controller, CreateLogin("alice", kReportedClient), deprecatedEndpoint)));

            Assert.That(log, Does.Contain($"Error generating token for user \"alice\" from client {kReportedClient}"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Login_LogsTheReportedClient_WhenTheDirectoriesAreAtCapacity(bool deprecatedEndpoint)
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 10, userFailures: 10);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle,
                [.. CreateTooManyLdaps()], new RecordingApiConnection());

            string log = await ConsoleOutput.CaptureAsync(async () =>
                AssertCapacityResult(await InvokeLogin(controller, CreateLogin("alice", kReportedClient), deprecatedEndpoint),
                    StatusCodes.Status503ServiceUnavailable, "A0007"));

            Assert.That(log, Does.Contain($"Login attempt for user \"alice\" from client {kReportedClient} refused: A0007"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Login_LogsTheReportedClient_WhenTheApiCannotBeReached(bool deprecatedEndpoint)
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 10, userFailures: 10);
            RecordingApiConnection apiConnection = new()
            {
                Responder = (query, variables, resultType) => query == AuthQueries.getUserByDn
                    ? throw new HttpRequestException("connection reset by peer")
                    : QueryResponse(query, resultType)
            };
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle,
                [CreateAuthLdap(CreateLoginLdapClient())], apiConnection);
            AuthenticationTokenGetParameters login = new()
            {
                Username = "login-user",
                Password = "password",
                Options = new AuthenticationTokenGetOptions { ClientAddress = kReportedClient }
            };

            string log = await ConsoleOutput.CaptureAsync(async () =>
                AssertServiceUnavailableWithoutTransportDetails(await InvokeLogin(controller, login, deprecatedEndpoint)));

            Assert.That(log, Does.Contain($"Could not reach the API while logging in user \"login-user\" from client {kReportedClient}"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task DelegatedLogin_LogsTheCaller_WhenTheAdminCredentialsAreInvalid(bool deprecatedEndpoint)
        {
            using LoginThrottle throttle = CreateTrustingLoginThrottle(clientAttempts: 10, userFailures: 10);
            AuthenticationTokenController controller = CreateControllerForCaller(kTrustedCaller, throttle);
            AuthenticationTokenGetForUserParameters parameters = new() { AdminUsername = "admin", AdminPassword = "wrong", TargetUserName = "target" };

            string log = await ConsoleOutput.CaptureAsync(async () =>
                Assert.That(await InvokeDelegatedLogin(controller, parameters, deprecatedEndpoint), Is.TypeOf<BadRequestObjectResult>()));

            Assert.That(log, Does.Contain($"Error generating token for user \"admin\" from client {kTrustedCaller}"));
        }

        /// <summary>
        /// Logs in through GetTokenPair or the deprecated Get endpoint.
        /// </summary>
        private static async Task<ActionResult?> InvokeLogin(AuthenticationTokenController controller, AuthenticationTokenGetParameters login, bool deprecatedEndpoint)
        {
            return deprecatedEndpoint
                ? (await controller.GetAsync(login)).Result
                : (await controller.GetTokenPair(login)).Result;
        }

        /// <summary>
        /// Logs in on behalf of another user through GetTokenPairForUser or the deprecated GetForUser endpoint.
        /// </summary>
        private static async Task<ActionResult?> InvokeDelegatedLogin(AuthenticationTokenController controller, AuthenticationTokenGetForUserParameters login, bool deprecatedEndpoint)
        {
            return deprecatedEndpoint
                ? (await controller.GetAsyncForUser(login)).Result
                : (await controller.GetTokenPairForUser(login)).Result;
        }

        private static AuthenticationTokenController CreateController()
        {
            return CreateController(new RecordingApiConnection());
        }

        private static AuthenticationTokenController CreateController(List<Ldap> ldaps, ApiConnection apiConnection, LoginThrottle? loginThrottle = null)
        {
            RSA rsa = RSA.Create(2048);
            return new AuthenticationTokenController(
                new JwtWriter(new RsaSecurityKey(rsa)),
                ldaps,
                apiConnection,
                new FixedTokenLifetimeProvider(),
                loginThrottle ?? new LoginThrottle(new LoginThrottleSettings()));
        }

        /// <summary>
        /// Builds a controller whose requests come from <see cref="kThrottledClient"/>, so the login limits apply.
        /// </summary>
        private static AuthenticationTokenController CreateThrottledController(List<Ldap> ldaps, ApiConnection apiConnection, LoginThrottle loginThrottle)
        {
            AuthenticationTokenController controller = CreateController(ldaps, apiConnection, loginThrottle);
            DefaultHttpContext httpContext = new();
            httpContext.Connection.RemoteIpAddress = kThrottledClient;
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return controller;
        }

        /// <summary>
        /// Builds a controller whose requests come from the given caller and share the given login limits.
        /// </summary>
        private static AuthenticationTokenController CreateControllerForCaller(IPAddress caller, LoginThrottle loginThrottle, TestableLdap? ldap = null)
        {
            List<Ldap> ldaps = [ldap ?? CreateAuthLdap(new RecordingLdapClient())];
            return CreateControllerForCaller(caller, loginThrottle, ldaps, new RecordingApiConnection());
        }

        /// <summary>
        /// Builds a controller whose requests come from the given caller, with the given directories and API.
        /// </summary>
        private static AuthenticationTokenController CreateControllerForCaller(IPAddress caller, LoginThrottle loginThrottle, List<Ldap> ldaps, ApiConnection apiConnection)
        {
            AuthenticationTokenController controller = CreateController(ldaps, apiConnection, loginThrottle);
            DefaultHttpContext httpContext = new();
            httpContext.Connection.RemoteIpAddress = caller;
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return controller;
        }

        /// <summary>
        /// Login limits that trust <see cref="kTrustedCaller"/>, like the middleware trusts the UI hosts.
        /// </summary>
        private static LoginThrottle CreateTrustingLoginThrottle(int clientAttempts, int userFailures)
        {
            return new LoginThrottle(new LoginThrottleSettings
            {
                ClientAttemptsPerMinute = clientAttempts,
                UserFailuresPerMinute = userFailures,
                TrustedClientAddresses = kTrustedCallers
            });
        }

        private static AuthenticationTokenGetParameters CreateLogin(string userName, string? clientAddress)
        {
            return new AuthenticationTokenGetParameters
            {
                Username = userName,
                Password = "wrong",
                Options = new AuthenticationTokenGetOptions { ClientAddress = clientAddress }
            };
        }

        /// <summary>
        /// Asserts that a login reached the directories and failed there, i.e. that no login limit refused it.
        /// </summary>
        private static void AssertInvalidCredentials(IActionResult? result)
        {
            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result!).Value, Is.Not.InstanceOf<ValidationProblemDetails>());
        }

        private static void AssertClientAddressRejected(IActionResult? result)
        {
            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            ValidationProblemDetails? problem = ((BadRequestObjectResult)result!).Value as ValidationProblemDetails;
            Assert.That(problem, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(problem!.Errors.Keys, Is.EquivalentTo(kClientAddressErrorKeys));
                Assert.That(problem.Errors[kClientAddressPath], Does.Contain(AuthenticationTokenGetOptions.kClientAddressDescription));
            });
        }

        private static LoginThrottle CreateLoginThrottle(int clientAttempts, int userFailures)
        {
            return new LoginThrottle(new LoginThrottleSettings { ClientAttemptsPerMinute = clientAttempts, UserFailuresPerMinute = userFailures });
        }

        /// <summary>
        /// More active directories than the default cap allows, each counting its connection attempts.
        /// </summary>
        private static List<TestableLdap> CreateTooManyLdaps()
        {
            return Enumerable.Range(0, LoginThrottleSettings.kDefaultMaxDirectories + 1)
                .Select(_ => CreateAuthLdap(new RecordingLdapClient())).ToList();
        }

        private static void AssertCapacityResult(IActionResult? result, int statusCode, string code)
        {
            Assert.That(result, Is.TypeOf<ObjectResult>());
            ObjectResult response = (ObjectResult)result!;
            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(statusCode));
                Assert.That(response.Value?.ToString(), Does.StartWith(code));
            });
        }

        private static AuthenticationTokenController CreateController(ApiConnection apiConnection)
        {
            return CreateController([], apiConnection);
        }

        /// <summary>
        /// Builds the exception the GraphQL client raises when the API host answers with a
        /// non-success status code.
        /// </summary>
        /// <param name="statusCode">Status code the API host answered with.</param>
        /// <returns>The exception the API connection would surface.</returns>
        private static GraphQLHttpRequestException CreateGraphQlHttpException(HttpStatusCode statusCode)
        {
            using HttpResponseMessage response = new(statusCode);
            HttpResponseHeaders headers = response.Headers;

            return new GraphQLHttpRequestException(statusCode, headers, $"<html><title>{(int)statusCode}</title></html>");
        }

        /// <summary>
        /// An LDAP client that lets the refresh path rebuild the stored user.
        /// </summary>
        /// <returns>A client answering the user and role searches of a refresh.</returns>
        private static RecordingLdapClient CreateRefreshLdapClient()
        {
            RecordingLdapClient client = new()
            {
                SearchResponder = (baseDn, scope, filter, attributes, typesOnly) => baseDn == kRoleSearchPath
                    ? LdapTestSupport.CreateSearchResults(
                        LdapTestSupport.CreateEntry(
                            "cn=reporter,ou=roles,dc=fworch,dc=internal",
                            new LdapAttribute("cn", kReporterRoleValues),
                            new LdapAttribute("uniqueMember", kLoginUserDn)))
                    : LdapTestSupport.CreateSearchResults()
            };

            // A refresh rebuilds a user that already carries a DN, so its entry is read
            // directly rather than searched for under the user path.
            client.ReadResultsByDn[kRoleUserDn] = LdapTestSupport.CreateEntry(
                kRoleUserDn,
                new LdapAttribute("cn", kLoginUserCn));

            return client;
        }

        private static TestableLdap CreateAuthLdap(RecordingLdapClient client)
        {
            return new TestableLdap(client)
            {
                Id = 11,
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = "cn=search,dc=fworch,dc=internal",
                SearchUserPwd = kSearchPassword,
                RoleSearchPath = "ou=roles,dc=fworch,dc=internal",
                UserSearchPath = "ou=users,dc=fworch,dc=internal",
                TenantId = 7
            };
        }

        private static object CreateAuthManager(ApiConnection apiConnection, TokenLifetimeProvider? tokenLifetimeProvider = null, List<Ldap>? ldaps = null)
        {
            Type authManagerType = typeof(AuthenticationTokenController).Assembly.GetType("FWO.Middleware.Server.Controllers.AuthManager", throwOnError: true)!;
            RSA rsa = RSA.Create(2048);
            return Activator.CreateInstance(
                authManagerType,
                new JwtWriter(new RsaSecurityKey(rsa)),
                ldaps ?? [],
                apiConnection,
                tokenLifetimeProvider ?? new FixedTokenLifetimeProvider())!;
        }

        private static UiUser CreateRoleUser()
        {
            return new UiUser { Name = "login-user", Dn = kRoleUserDn };
        }

        /// <summary>
        /// Builds an ldap for the role lookup. An empty role search path turns role handling off.
        /// </summary>
        private static TestableLdap CreateRoleLdap(string roleSearchPath = kRoleSearchPath)
        {
            return new TestableLdap(new RecordingLdapClient())
            {
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = "cn=search,dc=fworch,dc=internal",
                SearchUserPwd = kSearchPassword,
                RoleSearchPath = roleSearchPath,
                UserSearchPath = "ou=users,dc=fworch,dc=internal"
            };
        }

        private static async Task<ReturnType> InvokeAuthManagerAsync<ReturnType>(object authManager, string methodName, params object?[] arguments)
        {
            MethodInfo method = authManager.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(authManager.GetType().FullName, methodName);
            object? result = method.Invoke(authManager, arguments);
            Task<ReturnType> task = (Task<ReturnType>)result!;
            return await task;
        }

        private static async Task InvokeAuthManagerAsync(object authManager, string methodName, params object?[] arguments)
        {
            MethodInfo method = authManager.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(authManager.GetType().FullName, methodName);
            Task task = (Task)method.Invoke(authManager, arguments)!;
            await task;
        }

        private static T InvokeControllerPrivateStatic<T>(string methodName, params object?[] arguments)
        {
            MethodInfo method = typeof(AuthenticationTokenController).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(AuthenticationTokenController).FullName, methodName);
            return (T)method.Invoke(null, arguments)!;
        }

        private static string ExtractOkString(ActionResult<string> result)
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            return (string)((OkObjectResult)result.Result!).Value!;
        }

        private static TokenPair ExtractOkValue(ActionResult<TokenPair> result)
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            return (TokenPair)((OkObjectResult)result.Result!).Value!;
        }

        /// <summary>
        /// Refreshes through the controller, bounded by the test's <see cref="CancelAfterAttribute"/> timeout.
        /// </summary>
        private static Task<ActionResult<TokenPair>> RefreshAsync(AuthenticationTokenController controller, RefreshTokenRequest request)
        {
            return controller.RefreshToken(request).WaitAsync(TestContext.CurrentContext.CancellationToken);
        }

        private static void RecordMaximum(ref int target, int candidate)
        {
            int current;
            do
            {
                current = Volatile.Read(ref target);
                if (candidate <= current)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref target, candidate, current) != current);
        }

        /// <summary>
        /// Derives the lock key exactly as the controller does, so the lock assertions follow
        /// any change of the production key instead of silently checking a different key.
        /// </summary>
        private static string GenerateTokenHash(string token)
        {
            return AuthManager.GenerateTokenHash(token);
        }

        /// <summary>
        /// Whether the controller still holds a lock entry for the given refresh token.
        /// </summary>
        private static bool HasRefreshTokenLock(string refreshToken)
        {
            return RefreshTokenLockRegistry.IsTracked(GenerateTokenHash(refreshToken));
        }

        private static T GetVariableValue<T>(object? variables, string propertyName)
        {
            Assert.That(variables, Is.Not.Null);
            object? value = variables!.GetType().GetProperty(propertyName)!.GetValue(variables);
            Assert.That(value, Is.TypeOf<T>());
            return (T)value!;
        }

        private sealed class RecordingApiConnection : SimulatedApiConnection
        {
            public string? LastQuery { get; private set; }
            public object? LastVariables { get; private set; }
            public string? LastOperationName { get; private set; }
            public int CallCount { get; private set; }
            public object? NextResult { get; set; }
            public Queue<object> QueuedResults { get; } = new();
            public Exception? ThrowOnQuery { get; set; }
            public Func<string, object?, Type, object?>? Responder { get; set; }

            public void QueueResult(object result)
            {
                QueuedResults.Enqueue(result);
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                CallCount++;
                LastQuery = query;
                LastVariables = variables;
                LastOperationName = operationName;

                if (ThrowOnQuery != null)
                {
                    throw ThrowOnQuery;
                }

                if (Responder != null)
                {
                    object? responderResult = Responder(query, variables, typeof(QueryResponseType));
                    if (responderResult is QueryResponseType responderTypedResult)
                    {
                        return Task.FromResult(responderTypedResult);
                    }
                }

                if (QueuedResults.Count > 0)
                {
                    object queuedResult = QueuedResults.Dequeue();
                    if (queuedResult is QueryResponseType queuedTypedResult)
                    {
                        return Task.FromResult(queuedTypedResult);
                    }
                }

                if (NextResult is QueryResponseType typedResult)
                {
                    return Task.FromResult(typedResult);
                }

                return Task.FromResult(default(QueryResponseType)!);
            }
        }

        private static object? QueryResponse(string query, Type resultType)
        {
            if (resultType == typeof(UiUser[]))
            {
                if (query == AuthQueries.getUserByDbId)
                {
                    return kLoginUserResult;
                }

                if (query == AuthQueries.getUserByDn)
                {
                    return kLoginUserResult;
                }
            }

            if (resultType == typeof(ReturnId))
            {
                if (query == AuthQueries.updateUserLastLogin)
                {
                    return new ReturnId { PasswordMustBeChanged = false };
                }

                if (query == AuthQueries.revokeRefreshToken || query == AuthQueries.rotateRefreshToken)
                {
                    return new ReturnId { AffectedRows = 1 };
                }
            }

            if (resultType == typeof(ReturnIdWrapper) && query == AuthQueries.storeRefreshToken)
            {
                return new ReturnIdWrapper();
            }

            if (resultType == typeof(List<FwoOwner>))
            {
                return new List<FwoOwner>();
            }

            if (resultType == typeof(List<WorkflowVisibilityGroup>))
            {
                return new List<WorkflowVisibilityGroup>();
            }

            if (resultType == typeof(Device[]))
            {
                return Array.Empty<Device>();
            }

            if (resultType == typeof(Management[]))
            {
                return Array.Empty<Management>();
            }

            if (resultType == typeof(Tenant[]))
            {
                return Array.Empty<Tenant>();
            }

            return null;
        }

        private sealed class FixedTokenLifetimeProvider : TokenLifetimeProvider
        {
            public override Task<TimeSpan> GetUserAccessTokenLifetimeAsync(ApiConnection apiConnection)
            {
                return Task.FromResult(TimeSpan.FromMinutes(5));
            }

            public override Task<TimeSpan> GetRefreshTokenLifetimeAsync(ApiConnection apiConnection)
            {
                return Task.FromResult(kFixedRefreshTokenLifetime);
            }

            public override Task<TimeSpan> GetSessionMaxLifetimeAsync(ApiConnection apiConnection)
            {
                return Task.FromResult(kFixedSessionMaxLifetime);
            }

            public override TimeSpan GetAnonymousTokenLifetime()
            {
                return TimeSpan.FromMinutes(15);
            }
        }
    }
}
