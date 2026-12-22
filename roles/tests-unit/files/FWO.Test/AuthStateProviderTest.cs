using System.Net;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Events;
using FWO.Test.Helpers;
using FWO.Test.Mocks;
using FWO.Ui.Auth;
using FWO.Ui.Services;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using RestSharp;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using System.Runtime.CompilerServices;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    public class AuthStateProviderTest
    {
        private static readonly string[] kDefaultAllowedRoles = [Roles.Reporter];
        private static readonly string[] kExpectedReporterRoles = [Roles.Reporter];
        private static readonly int[] kExpectedOwnerships = [3, 7];
        private static readonly int[] kExpectedRecertOwnerships = [9];
        private static readonly int[] kExpectedWorkflowVisibilityGroupIds = [2, 4];
        private const string kClientAddress = "192.0.2.10";
        private const string kNotAuthorizedText = "You are not authorized.";

        private static readonly FieldInfo JwtPublicKeyField = typeof(ConfigFile).GetField("jwtPublicKey", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException(typeof(ConfigFile).FullName, "jwtPublicKey");

        private static readonly FieldInfo JwtPrivateKeyField = typeof(ConfigFile).GetField("jwtPrivateKey", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException(typeof(ConfigFile).FullName, "jwtPrivateKey");

        private static readonly FieldInfo UserField = typeof(AuthStateProvider).GetField("user", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException(typeof(AuthStateProvider).FullName, "user");

        private static readonly MethodInfo ApplyTokenPairMethod = typeof(AuthStateProvider).GetMethod("ApplyTokenPair", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException(typeof(AuthStateProvider).FullName, "ApplyTokenPair");

        private RsaSecurityKey? originalJwtPublicKey;
        private RsaSecurityKey? originalJwtPrivateKey;

        [SetUp]
        public void Setup()
        {
            originalJwtPublicKey = (RsaSecurityKey?)JwtPublicKeyField.GetValue(null);
            originalJwtPrivateKey = (RsaSecurityKey?)JwtPrivateKeyField.GetValue(null);
        }

        [TearDown]
        public void TearDown()
        {
            JwtPublicKeyField.SetValue(null, originalJwtPublicKey);
            JwtPrivateKeyField.SetValue(null, originalJwtPrivateKey);
        }

        [Test]
        public async Task RefreshAuthenticationState_WhenNoSessionExists_ShouldNotPublishReloginRequiredEvent()
        {
            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            int publishCount = 0;
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), _ => publishCount++);

            bool refreshed = await authStateProvider.RestoreAuthenticationState(new MockApiConnection(), mockMiddlewareClient, new UserConfig());

            Assert.That(refreshed, Is.False);
            Assert.That(publishCount, Is.EqualTo(0));
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenRefreshFails_ShouldClearStoredTokenPairAndKeepAuthenticatedUserForRelogin()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new()
            {
                ShouldRefreshSucceed = false
            };
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-5), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(-5),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            string? publishedUserDn = null;
            int publishCount = 0;
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), _ =>
            {
                publishCount++;
                publishedUserDn = _.EventArgs?.UserDn;
            });

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.That(restored, Is.False);
            Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.True);
            Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(1));
            Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(1));
            Assert.That(publishCount, Is.EqualTo(1));
            Assert.That(publishedUserDn, Is.EqualTo(TestApiConnection.TestUserDn));
            Assert.That(await tokenService.GetTokenPair(), Is.Null);
            Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
        }

        /// <summary>
        /// The counterpart of the test above. A 503 says the middleware could not reach the
        /// API, which is no verdict on the refresh token: revoking it here would turn a
        /// momentary outage into a forced re-login for every session, so the stored pair has
        /// to survive and no relogin may be announced.
        /// </summary>
        [Test]
        public async Task RestoreAuthenticationState_WhenTheApiIsUnreachable_ShouldKeepStoredTokenPair()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new()
            {
                ShouldRefreshSucceed = false,
                RefreshFailureStatusCode = HttpStatusCode.ServiceUnavailable
            };
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-5), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(-5),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            int publishCount = 0;
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), _ => publishCount++);

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.False, "the session could not be restored this time");
                Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(1));
                Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(0),
                    "a refresh token that was never judged must not be revoked");
                Assert.That(publishCount, Is.EqualTo(0), "no relogin may be announced for a retryable failure");
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.True,
                    "the stored pair has to survive so the next attempt can use it");
            });
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenStoredAccessTokenIsInvalid_ShouldClearStoredTokenPairWithoutRefresh()
        {
            using RSA signingRsa = RSA.Create(2048);
            using RSA validationRsa = RSA.Create(2048);
            RsaSecurityKey signingPrivateKey = new(signingRsa.ExportParameters(true));
            RsaSecurityKey validationPublicKey = new(validationRsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, signingPrivateKey);
            JwtPublicKeyField.SetValue(null, validationPublicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(signingPrivateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });

            int publishCount = 0;
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), _ => publishCount++);

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.That(restored, Is.False);
            Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
            Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(0));
            Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(1));
            Assert.That(await tokenService.GetTokenPair(), Is.Null);
            Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
            Assert.That(publishCount, Is.EqualTo(0));
        }

        [Test]
        public async Task ApplyTokenPair_WhenJwtIsRejected_ShouldNotPersistTokenPair()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            TokenPair rejectedTokenPair = new()
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Anonymous),
                RefreshToken = "rejected-refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            };

            AuthenticationException ex = await Assert.ThrowsAsync<AuthenticationException>(async () =>
                await InvokeApplyTokenPair(authStateProvider, rejectedTokenPair, new MockApiConnection(), mockMiddlewareClient, new UserConfig()))
                ?? throw new AssertionException("Expected AuthenticationException.");

            Assert.That(ex.Message, Is.EqualTo("not_authorized"));
            Assert.That(await tokenService.GetAccessToken(), Is.Null);
            Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenStoredAccessTokenContainsImporterRole_ShouldDeauthenticateWithoutRefresh()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Importer, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.False);
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(0));
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
            });
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenAccessTokenExpired_ShouldRefreshAndAuthenticate()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);
            UserConfig userConfig = new();
            TestApiConnection apiConnection = new();
            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-5), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(-5),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });

            string refreshedAccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims());
            TokenPair refreshedTokenPair = new()
            {
                AccessToken = refreshedAccessToken,
                RefreshToken = "rotated-refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(2)
            };

            mockMiddlewareClient.NextRefreshTokenResponse = refreshedTokenPair;

            bool restored = await authStateProvider.RestoreAuthenticationState(apiConnection, mockMiddlewareClient, userConfig);
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();
            TokenPair? storedTokenPair = await tokenService.GetTokenPair();

            Assert.That(restored, Is.True);
            Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.True);
            Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(1));
            Assert.That(storedTokenPair?.AccessToken, Is.EqualTo(refreshedAccessToken));
            Assert.That(storedTokenPair?.RefreshToken, Is.EqualTo("rotated-refresh-token"));
            Assert.That(userConfig.User.Dn, Is.EqualTo(TestApiConnection.TestUserDn));
            Assert.That(userConfig.User.Tenant?.Id, Is.EqualTo(TestApiConnection.TestTenantId));
            Assert.That(userConfig.User.Roles, Is.EquivalentTo(kExpectedReporterRoles));
            Assert.That(userConfig.User.Ownerships, Is.EquivalentTo(kExpectedOwnerships));
            Assert.That(userConfig.User.RecertOwnerships, Is.EquivalentTo(kExpectedRecertOwnerships));
            Assert.That(userConfig.User.GenericRecertResponsibleIds, Is.EquivalentTo([11]));
            Assert.That(userConfig.User.WorkflowVisibilityGroupIds, Is.EquivalentTo(kExpectedWorkflowVisibilityGroupIds));
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenAccessTokenIsStillValid_ShouldNotRefresh()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);
            UserConfig userConfig = new();

            string validAccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims());
            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = validAccessToken,
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, userConfig);
            TokenPair? storedTokenPair = await tokenService.GetTokenPair();

            Assert.That(restored, Is.True);
            Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(0));
            Assert.That(storedTokenPair?.AccessToken, Is.EqualTo(validAccessToken));
            Assert.That(userConfig.User.Dn, Is.EqualTo(TestApiConnection.TestUserDn));
        }

        /// <summary>
        /// The session user is loaded by the local user id of the token. The dn of the token does not
        /// name one local user, as the same dn may exist in several LDAP connections (SEC-11).
        /// </summary>
        [Test]
        public async Task RestoreAuthenticationState_LoadsSessionUserByLocalUserId()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, new RsaSecurityKey(rsa.ExportParameters(false)));

            MockMiddlewareClient mockMiddlewareClient = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), default!);
            UserConfig userConfig = new();
            TestApiConnection apiConnection = new();
            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims()),
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });

            bool restored = await authStateProvider.RestoreAuthenticationState(apiConnection, mockMiddlewareClient, userConfig);

            (string query, object? variables) = apiConnection.UserQueries.First();
            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.True);
                Assert.That(query, Is.EqualTo(AuthQueries.getOwnUser));
                Assert.That(variables?.GetType().GetProperty("userId")?.GetValue(variables), Is.EqualTo(TestApiConnection.TestUserDbId));
                Assert.That(apiConnection.UserQueries.Select(userQuery => userQuery.Query), Does.Not.Contain(AuthQueries.getUserByDn));
                Assert.That(userConfig.User.DbId, Is.EqualTo(TestApiConnection.TestUserDbId));
            });
        }

        [Test]
        public async Task RestoreAuthenticationState_RestoresStoredExecutionMode()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            RsaSecurityKey publicKey = new(rsa.ExportParameters(false));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, publicKey);

            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            ExecutionModeStorage executionModeStorage = new(mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager, executionModeStorage);
            UserConfig userConfig = new();
            TestApiConnection apiConnection = new();

            string accessToken = GenerateJwtToken(privateKey, Roles.Admin, DateTime.UtcNow.AddMinutes(10), BuildJwtClaims(Roles.Admin, Roles.Modeller));
            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = accessToken,
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });
            await executionModeStorage.SetExecutionMode(Roles.Admin);

            bool restored = await authStateProvider.RestoreAuthenticationState(apiConnection, mockMiddlewareClient, userConfig);

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.True);
                Assert.That(apiConnection.SelectedExecutionMode, Is.EqualTo(Roles.Admin));
                Assert.That(userConfig.ExecutionMode, Is.EqualTo(Roles.Admin));
            });
        }

        [Test]
        public async Task Deauthenticate_ClearsAuthenticationStateAndStoredTokens_WithoutNavigation()
        {
            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            TestNavigationManager navigationManager = new();
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);

            await tokenService.SetTokenPair(new TokenPair
            {
                AccessToken = "access-token",
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            });
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            await authStateProvider.Deauthenticate(forceNavigation: false);
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
                Assert.That(navigationManager.Uri, Is.EqualTo("http://localhost/"));
            });
        }

        [Test]
        public async Task Deauthenticate_WhenTokenCleanupThrows_StillClearsAuthenticationState()
        {
            EventMediator eventMediator = new();
            TestNavigationManager navigationManager = new();
            TokenService brokenTokenService = (TokenService)RuntimeHelpers.GetUninitializedObject(typeof(TokenService));
            AuthStateProvider authStateProvider = new(brokenTokenService, eventMediator, navigationManager);
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            await authStateProvider.Deauthenticate(forceNavigation: false);
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(navigationManager.Uri, Is.EqualTo("http://localhost/"));
            });
        }

        [Test]
        public async Task ConfirmPasswordChanged_ReemitsAuthenticatedState()
        {
            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, navigationManager);
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            AuthenticationState? publishedState = null;
            TaskCompletionSource<bool> published = new(TaskCreationOptions.RunContinuationsAsynchronously);
            authStateProvider.AuthenticationStateChanged += async task =>
            {
                publishedState = await task;
                published.TrySetResult(true);
            };

            authStateProvider.ConfirmPasswordChanged();
            await published.Task;

            Assert.That(publishedState?.User.FindFirstValue("x-hasura-uuid"), Is.EqualTo(TestApiConnection.TestUserDn));
        }

        [Test]
        public void BuildLoginParameters_PassesTheClientAddressOn()
        {
            UiClientAddress clientAddress = new();
            clientAddress.Set(kClientAddress);

            AuthenticationTokenGetParameters parameters = CreateProviderForLogin(clientAddress).BuildLoginParameters("alice", "secret");

            Assert.Multiple(() =>
            {
                Assert.That(parameters.Username, Is.EqualTo("alice"));
                Assert.That(parameters.Password, Is.EqualTo("secret"));
                Assert.That(parameters.Options?.ClientAddress, Is.EqualTo(kClientAddress));
            });
        }

        [Test]
        public void BuildLoginParameters_SendsNoAddressWhileItIsUnknown()
        {
            AuthenticationTokenGetParameters parameters = CreateProviderForLogin(new UiClientAddress()).BuildLoginParameters("alice", "secret");

            Assert.Multiple(() =>
            {
                Assert.That(parameters.Options, Is.Not.Null);
                Assert.That(parameters.Options?.ClientAddress, Is.Null);
            });
        }

        [Test]
        public void BuildLoginParameters_SendsNoAddressWithoutClientAddressService()
        {
            AuthenticationTokenGetParameters parameters = CreateProviderForLogin(null).BuildLoginParameters("alice", "secret");

            Assert.That(parameters.Options?.ClientAddress, Is.Null);
        }

        [Test]
        public async Task ApplyLoginTokenPair_WhenJwtIsRejected_LogsTheFailedLoginWithTheClientAddress()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, new RsaSecurityKey(rsa.ExportParameters(false)));

            UiClientAddress clientAddress = new();
            clientAddress.Set(kClientAddress);
            MockMiddlewareClient mockMiddlewareClient = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            NavigationManager navigationManager = default!;
            AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), navigationManager, clientAddress: clientAddress);
            UserConfig userConfig = new() { Translate = new Dictionary<string, string> { ["not_authorized"] = kNotAuthorizedText } };
            TokenPair rejectedTokenPair = new()
            {
                AccessToken = GenerateJwtToken(privateKey, Roles.Anonymous),
                RefreshToken = "rejected-refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            };

            AuthenticationException? thrown = null;
            string log = await ConsoleOutput.CaptureAsync(async () =>
            {
                try
                {
                    await authStateProvider.ApplyLoginTokenPair("alice", rejectedTokenPair, new MockApiConnection(), mockMiddlewareClient, userConfig);
                }
                catch (AuthenticationException exception)
                {
                    thrown = exception;
                }
            });

            Assert.Multiple(() =>
            {
                Assert.That(thrown?.Message, Is.EqualTo("not_authorized"));
                Assert.That(log, Does.Contain($"Login of user alice from client address {kClientAddress} failed: {kNotAuthorizedText}"));
            });
        }

        [Test]
        public async Task Authenticate_WhenTheMiddlewareAcceptsTheLogin_AppliesAndStoresTheTokenPair()
        {
            RsaSecurityKey privateKey = UseNewSigningKey();
            UiClientAddress clientAddress = new();
            clientAddress.Set(kClientAddress);
            MockMiddlewareClient mockMiddlewareClient = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), default!, clientAddress: clientAddress);
            UserConfig userConfig = new();
            string accessToken = GenerateJwtToken(privateKey, Roles.Reporter, additionalClaims: BuildJwtClaims());
            mockMiddlewareClient.AuthenticateUserResponse = LoginResponse(HttpStatusCode.OK, JsonSerializer.Serialize(CreateTokenPair(accessToken, "refresh-token")));

            RestResponse<TokenPair>? response = null;
            string log = await ConsoleOutput.CaptureAsync(async () =>
                response = await authStateProvider.Authenticate("alice", "secret", new TestApiConnection(), mockMiddlewareClient, userConfig));
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();
            TokenPair? storedTokenPair = await tokenService.GetTokenPair();

            Assert.Multiple(() =>
            {
                Assert.That(response?.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.True);
                Assert.That(storedTokenPair?.AccessToken, Is.EqualTo(accessToken));
                Assert.That(userConfig.User.Dn, Is.EqualTo(TestApiConnection.TestUserDn));
                Assert.That(log, Does.Contain($"User \"alice\" with DN: \"{TestApiConnection.TestUserDn}\" successfully authenticated from client address {kClientAddress}."));
            });
        }

        [Test]
        public async Task Authenticate_WhenTheMiddlewareRejectsTheLogin_ReturnsItsAnswerWithoutAuthenticating()
        {
            MockMiddlewareClient mockMiddlewareClient = new() { AuthenticateUserResponse = LoginResponse(HttpStatusCode.Unauthorized, "wrong credentials") };
            MockProtectedSessionStorage mockSessionStorage = new();
            AuthStateProvider authStateProvider = new(new TokenService(mockMiddlewareClient, mockSessionStorage), new EventMediator(), default!);

            RestResponse<TokenPair> response = await authStateProvider.Authenticate("alice", "wrong", new TestApiConnection(), mockMiddlewareClient, new UserConfig());
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(mockMiddlewareClient.AuthenticateUserCallCount, Is.EqualTo(1));
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
            });
        }

        [TestCase(null, "no response content")]
        [TestCase("null", "failed to deserialize token pair")]
        public async Task Authenticate_WhenTheAnswerHoldsNoTokenPair_Throws(string? content, string expectedMessage)
        {
            MockMiddlewareClient mockMiddlewareClient = new() { AuthenticateUserResponse = LoginResponse(HttpStatusCode.OK, content) };
            AuthStateProvider authStateProvider = new(new TokenService(mockMiddlewareClient, new MockProtectedSessionStorage()), new EventMediator(), default!);

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
                await authStateProvider.Authenticate("alice", "secret", new TestApiConnection(), mockMiddlewareClient, new UserConfig()));

            Assert.That(exception?.Message, Is.EqualTo(expectedMessage));
        }

        [TestCase("", "refresh-token", "no access token in response")]
        [TestCase("access-token", " ", "no refresh token in response")]
        public async Task Authenticate_WhenATokenIsMissing_ThrowsWithoutStoringThePair(string accessToken, string refreshToken, string expectedMessage)
        {
            MockMiddlewareClient mockMiddlewareClient = new()
            {
                AuthenticateUserResponse = LoginResponse(HttpStatusCode.OK, JsonSerializer.Serialize(CreateTokenPair(accessToken, refreshToken)))
            };
            MockProtectedSessionStorage mockSessionStorage = new();
            AuthStateProvider authStateProvider = new(new TokenService(mockMiddlewareClient, mockSessionStorage), new EventMediator(), default!);

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
                await authStateProvider.Authenticate("alice", "secret", new TestApiConnection(), mockMiddlewareClient, new UserConfig()));

            Assert.Multiple(() =>
            {
                Assert.That(exception?.Message, Is.EqualTo(expectedMessage));
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
            });
        }

        [Test]
        public async Task ApplyTokenPair_WhenJwtSignatureIsNotValid_ShouldNotPersistTokenPair()
        {
            UseNewSigningKey();
            using RSA foreignRsa = RSA.Create(2048);
            string foreignToken = GenerateJwtToken(new RsaSecurityKey(foreignRsa.ExportParameters(true)), Roles.Reporter, additionalClaims: BuildJwtClaims());
            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            AuthStateProvider authStateProvider = new(new TokenService(mockMiddlewareClient, mockSessionStorage), new EventMediator(), default!);

            AuthenticationException? exception = await Assert.ThrowsAsync<AuthenticationException>(async () =>
                await InvokeApplyTokenPair(authStateProvider, CreateTokenPair(foreignToken, "refresh-token"), new TestApiConnection(), mockMiddlewareClient, new UserConfig()));
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(exception?.Message, Is.EqualTo("not_authorized"));
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
            });
        }

        /// <summary>
        /// A refresh that hands out an access token that is already expired can not restore the session: the tokens are
        /// dropped and a relogin is announced for the user of the session.
        /// </summary>
        [Test]
        public async Task RestoreAuthenticationState_WhenTheRefreshedAccessTokenIsExpired_RequiresARelogin()
        {
            RsaSecurityKey privateKey = UseNewSigningKey();
            MockMiddlewareClient mockMiddlewareClient = new()
            {
                NextRefreshTokenResponse = CreateTokenPair(GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-10), BuildJwtClaims()), "rotated-refresh-token")
            };
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, default!);
            await tokenService.SetTokenPair(CreateTokenPair(GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-10), BuildJwtClaims()), "refresh-token"));
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);
            List<string?> publishedUserDns = [];
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), published => publishedUserDns.Add(published.EventArgs?.UserDn));

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());
            TokenPair? storedTokenPair = await tokenService.GetTokenPair();

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.False);
                Assert.That(mockMiddlewareClient.RefreshTokenCallCount, Is.EqualTo(1));
                Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(1));
                Assert.That(publishedUserDns, Is.EqualTo(new List<string?> { TestApiConnection.TestUserDn }));
                Assert.That(storedTokenPair, Is.Null);
            });
        }

        /// <summary>
        /// A relogin is only announced for a known user: without an authenticated user or without the dn of the user
        /// there is nobody to address it to.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task RestoreAuthenticationState_WhenRefreshFailsWithoutAKnownUser_AnnouncesNoRelogin(bool authenticatedWithoutDn)
        {
            RsaSecurityKey privateKey = UseNewSigningKey();
            MockMiddlewareClient mockMiddlewareClient = new() { ShouldRefreshSucceed = false };
            EventMediator eventMediator = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            AuthStateProvider authStateProvider = new(tokenService, eventMediator, default!);
            await tokenService.SetTokenPair(CreateTokenPair(GenerateJwtToken(privateKey, Roles.Reporter, DateTime.UtcNow.AddMinutes(-10), BuildJwtClaims()), "refresh-token"));
            if (authenticatedWithoutDn)
            {
                SetAuthenticatedUser(authStateProvider, "");
            }
            int publishCount = 0;
            eventMediator.Subscribe<ReloginRequiredEvent>(nameof(ReloginRequiredEvent), _ => publishCount++);

            bool restored = await authStateProvider.RestoreAuthenticationState(new TestApiConnection(), mockMiddlewareClient, new UserConfig());

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.False);
                Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(1));
                Assert.That(publishCount, Is.Zero);
            });
        }

        [Test]
        public async Task RestoreAuthenticationState_WhenTheTenantOfTheTokenIsUnknown_LeavesTheTenantEmpty()
        {
            RsaSecurityKey privateKey = UseNewSigningKey();
            MockMiddlewareClient mockMiddlewareClient = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), default!);
            UserConfig userConfig = new();
            TestApiConnection apiConnection = new() { NoTenants = true };
            await tokenService.SetTokenPair(CreateTokenPair(GenerateJwtToken(privateKey, Roles.Reporter, additionalClaims: BuildJwtClaims()), "refresh-token"));

            bool restored = await authStateProvider.RestoreAuthenticationState(apiConnection, mockMiddlewareClient, userConfig);
            Tenant? tenant = await AuthStateProvider.GetSingleTenant(apiConnection, TestApiConnection.TestTenantId);

            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.True);
                Assert.That(userConfig.User.Tenant?.Id, Is.Zero);
                Assert.That(tenant, Is.Null);
            });
        }

        [Test]
        public async Task Deauthenticate_NavigatesToTheGivenPageWithReload()
        {
            TestNavigationManager navigationManager = new();
            AuthStateProvider authStateProvider = new(new TokenService(new MockMiddlewareClient(), new MockProtectedSessionStorage()), new EventMediator(), navigationManager);
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            await authStateProvider.Deauthenticate("login");

            Assert.Multiple(() =>
            {
                Assert.That(navigationManager.Uri, Is.EqualTo("http://localhost/login"));
                Assert.That(navigationManager.ForcedLoads, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// The middleware has already ended a revoked session, so its tokens are dropped without revoking them again; the
        /// execution mode is cleared and the browser is sent to the login page.
        /// </summary>
        [Test]
        public async Task EndRevokedSession_DropsTheTokensWithoutRevokingThemAndReloads()
        {
            MockMiddlewareClient mockMiddlewareClient = new();
            MockProtectedSessionStorage mockSessionStorage = new();
            TokenService tokenService = new(mockMiddlewareClient, mockSessionStorage);
            ExecutionModeStorage executionModeStorage = new(mockSessionStorage);
            TestNavigationManager navigationManager = new();
            AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), navigationManager, executionModeStorage);
            await tokenService.SetTokenPair(CreateTokenPair("access-token", "refresh-token"));
            await executionModeStorage.SetExecutionMode(Roles.Admin);
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            string log = await ConsoleOutput.CaptureAsync(authStateProvider.EndRevokedSession);
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(mockSessionStorage.ContainsKey("token_pair"), Is.False);
                Assert.That(mockSessionStorage.ContainsKey("execution_mode"), Is.False);
                Assert.That(mockMiddlewareClient.RevokeRefreshTokenCallCount, Is.Zero);
                Assert.That(navigationManager.Uri, Is.EqualTo("http://localhost/"));
                Assert.That(navigationManager.ForcedLoads, Is.EqualTo(1));
                Assert.That(log, Does.Contain($"Ended the revoked session of user with DN: \"{TestApiConnection.TestUserDn}\" from client address {ClientAddressFormat.kUnknown}."));
            });
        }

        [Test]
        public async Task EndRevokedSession_WhenTokenCleanupThrows_StillEndsTheSession()
        {
            TestNavigationManager navigationManager = new();
            TokenService brokenTokenService = (TokenService)RuntimeHelpers.GetUninitializedObject(typeof(TokenService));
            AuthStateProvider authStateProvider = new(brokenTokenService, new EventMediator(), navigationManager);
            SetAuthenticatedUser(authStateProvider, TestApiConnection.TestUserDn);

            string log = await ConsoleOutput.CaptureAsync(authStateProvider.EndRevokedSession);
            AuthenticationState authenticationState = await authStateProvider.GetAuthenticationStateAsync();

            Assert.Multiple(() =>
            {
                Assert.That(authenticationState.User.Identity?.IsAuthenticated, Is.False);
                Assert.That(navigationManager.ForcedLoads, Is.EqualTo(1));
                Assert.That(log, Does.Contain("Token cleanup failed while ending a revoked session"));
            });
        }

        /// <summary>
        /// The claim lists are only read from a valid token. The apply flow validates the token before, so this guards
        /// against reading claims of a token nobody checked.
        /// </summary>
        [TestCase("GetClaimList")]
        [TestCase("GetIntClaimList")]
        public async Task ClaimLists_AreEmptyForATokenThatIsNotValid(string methodName)
        {
            UseNewSigningKey();
            MethodInfo method = typeof(AuthStateProvider).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(AuthStateProvider).FullName, methodName);
            Task task = (Task)(method.Invoke(null, ["not-a-jwt", "x-hasura-allowed-roles"])
                ?? throw new InvalidOperationException($"{methodName} returned null."));

            await ConsoleOutput.CaptureAsync(async () => await task);
            object? claims = task.GetType().GetProperty("Result")?.GetValue(task);

            Assert.That(claims as System.Collections.ICollection, Is.Empty);
        }

        private static RsaSecurityKey UseNewSigningKey()
        {
            using RSA rsa = RSA.Create(2048);
            RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
            JwtPrivateKeyField.SetValue(null, privateKey);
            JwtPublicKeyField.SetValue(null, new RsaSecurityKey(rsa.ExportParameters(false)));
            return privateKey;
        }

        private static TokenPair CreateTokenPair(string accessToken, string refreshToken)
        {
            return new TokenPair
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddDays(1)
            };
        }

        private static RestResponse<TokenPair> LoginResponse(HttpStatusCode statusCode, string? content)
        {
            return new RestResponse<TokenPair>(new RestRequest())
            {
                StatusCode = statusCode,
                Content = content,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = statusCode == HttpStatusCode.OK
            };
        }

        private static AuthStateProvider CreateProviderForLogin(UiClientAddress? clientAddress)
        {
            MockMiddlewareClient mockMiddlewareClient = new();
            TokenService tokenService = new(mockMiddlewareClient, new MockProtectedSessionStorage());
            NavigationManager navigationManager = default!;
            return new AuthStateProvider(tokenService, new EventMediator(), navigationManager, clientAddress: clientAddress);
        }

        private static void SetAuthenticatedUser(AuthStateProvider authStateProvider, string userDn)
        {
            ClaimsIdentity identity = new(
            [
                new Claim("x-hasura-uuid", userDn)
            ], "Test");
            ClaimsPrincipal principal = new(identity);
            UserField.SetValue(authStateProvider, principal);
        }

        private static async Task InvokeApplyTokenPair(AuthStateProvider authStateProvider, TokenPair tokenPair, ApiConnection apiConnection, MockMiddlewareClient middlewareClient, UserConfig userConfig)
        {
            Task applyTask = (Task)(ApplyTokenPairMethod.Invoke(authStateProvider, new object[] { tokenPair, apiConnection, middlewareClient, userConfig })
                ?? throw new InvalidOperationException("ApplyTokenPair returned null."));

            await applyTask;
        }

        private static string GenerateJwtToken(RsaSecurityKey privateKey, string role, DateTime? expires = null, IEnumerable<Claim>? additionalClaims = null)
        {
            SigningCredentials credentials = new(privateKey, SecurityAlgorithms.RsaSha256);
            List<Claim> claims = [new Claim("role", role)];

            if (additionalClaims != null)
            {
                claims.AddRange(additionalClaims);
            }

            JwtSecurityToken token = new(
                issuer: FWO.Basics.JwtConstants.Issuer,
                audience: FWO.Basics.JwtConstants.Audience,
                claims: claims,
                expires: expires ?? DateTime.UtcNow.AddMinutes(10),
                signingCredentials: credentials
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        private static List<Claim> BuildJwtClaims(params string[] allowedRoles)
        {
            string[] roles = allowedRoles.Length > 0 ? allowedRoles : kDefaultAllowedRoles;
            return
            [
                new Claim(JwtRegisteredClaimNames.UniqueName, "test-user"),
                new Claim("x-hasura-user-id", TestApiConnection.TestUserDbId.ToString()),
                new Claim("x-hasura-uuid", TestApiConnection.TestUserDn),
                new Claim("x-hasura-tenant-id", TestApiConnection.TestTenantId.ToString()),
                new Claim("x-hasura-allowed-roles", JsonSerializer.Serialize(roles)),
                new Claim("x-hasura-editable-owners", "{ 3,7 }"),
                new Claim("x-hasura-recertifiable-owners", "{ 9 }"),
                new Claim("x-hasura-generic-recert-responsibles", "{11}"),
                new Claim("x-hasura-workflow-visibility-groups", "{ 2,4 }")
            ];
        }

        private sealed class TestApiConnection : SimulatedApiConnection
        {
            internal const string TestUserDn = "cn=test-user,dc=example,dc=com";
            internal const int TestUserDbId = 42;
            internal const int TestTenantId = 7;
            internal string SelectedExecutionMode { get; private set; } = "";
            internal List<(string Query, object? Variables)> UserQueries { get; } = [];

            /// <summary>When set, the tenant of the token is not found.</summary>
            internal bool NoTenants { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (typeof(QueryResponseType) == typeof(UiUser[]))
                {
                    UserQueries.Add((query, variables));
                }
                object response = typeof(QueryResponseType) switch
                {
                    var responseType when responseType == typeof(UiUser[]) => new[]
                    {
                        new UiUser
                        {
                            DbId = TestUserDbId,
                            Dn = TestUserDn,
                            Name = "test-user",
                            Language = "English"
                        }
                    },
                    var responseType when responseType == typeof(Tenant[]) && NoTenants => Array.Empty<Tenant>(),
                    var responseType when responseType == typeof(Tenant[]) => new[]
                    {
                        new Tenant
                        {
                            Id = TestTenantId,
                            Name = "Test Tenant"
                        }
                    },
                    _ => throw new NotImplementedException($"Unexpected query type {typeof(QueryResponseType).Name}. Query: {query}")
                };

                return Task.FromResult((QueryResponseType)response);
            }

            public override void SetAuthHeader(string jwt)
            { }

            public override void SetExecutionMode(ClaimsPrincipal user, string role)
            {
                SelectedExecutionMode = role;
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                if (typeof(SubscriptionResponseType) == typeof(ConfigItem[]))
                {
                    subscriptionUpdateHandler((SubscriptionResponseType)(object)Array.Empty<ConfigItem>());
                }

                return new SimulatedApiSubscription<SubscriptionResponseType>(
                    this,
                    new GraphQLHttpClient(new GraphQLHttpClientOptions(), new SystemTextJsonSerializer(), new HttpClient()),
                    new GraphQLRequest(subscription, variables, operationName),
                    exceptionHandler,
                    subscriptionUpdateHandler);
            }
        }

        private sealed class TestNavigationManager : NavigationManager
        {
            public TestNavigationManager()
            {
                Initialize("http://localhost/", "http://localhost/");
            }

            /// <summary>Number of navigations that reloaded the page.</summary>
            internal int ForcedLoads { get; private set; }

            protected override void NavigateToCore(string uri, bool forceLoad)
            {
                ForcedLoads += forceLoad ? 1 : 0;
                Uri = ToAbsoluteUri(uri).ToString();
            }

            protected override void NavigateToCore(string uri, NavigationOptions options)
            {
                ForcedLoads += options.ForceLoad ? 1 : 0;
                Uri = ToAbsoluteUri(uri).ToString();
            }
        }
    }
}
