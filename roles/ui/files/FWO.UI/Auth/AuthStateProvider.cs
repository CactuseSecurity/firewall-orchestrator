using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using RestSharp;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Authentication;
using System.Security.Claims;

namespace FWO.Ui.Auth
{
    /// <summary>
    /// Manages the authenticated UI user state based on JWT access and refresh tokens.
    /// </summary>
    public class AuthStateProvider(TokenService tokenService, IEventMediator eventMediator, NavigationManager navigationManager, ExecutionModeStorage? executionModeStorage = null, UiClientAddress? clientAddress = null) : AuthenticationStateProvider
    {
        private enum JwtApplyStatus
        {
            Success,
            Expired,
            Invalid,
            UnauthorizedRole
        }

        private sealed class JwtApplyResult
        {
            public string? ErrorCode { get; init; }

            public JwtApplyStatus Status { get; init; }
        }

        private ClaimsPrincipal user = new(new ClaimsIdentity());

        /// <summary>Dn of the user whose groups were loaded in this session, null if none were loaded.</summary>
        private string? ownGroupsDn;

        /// <summary>The groups of the user loaded in this session.</summary>
        private List<string> ownGroups = [];

        /// <summary>
        /// Address of the browser of this session for log messages.
        /// </summary>
        private string ClientDescription => clientAddress?.Description ?? ClientAddressFormat.kUnknown;

        /// <summary>
        /// Builds the login request. The address of the browser is passed on, so that the middleware limits and
        /// logs the login by it instead of by the address of this UI server.
        /// </summary>
        /// <param name="username">Login name supplied by the user.</param>
        /// <param name="password">Password supplied by the user.</param>
        /// <returns>The parameters of the login request.</returns>
        internal AuthenticationTokenGetParameters BuildLoginParameters(string username, string password)
        {
            return new AuthenticationTokenGetParameters
            {
                Username = username,
                Password = password,
                Options = new AuthenticationTokenGetOptions { ClientAddress = clientAddress?.LoginOption }
            };
        }

        /// <summary>
        /// Returns the current UI authentication state.
        /// </summary>
        public override async Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            return await Task.FromResult(new AuthenticationState(user));
        }

        /// <summary>
        /// Authenticates a user against the middleware and applies the returned token pair to the UI state.
        /// </summary>
        /// <param name="username">Login name supplied by the user.</param>
        /// <param name="password">Password supplied by the user.</param>
        /// <param name="apiConnection">API connection that should receive the JWT.</param>
        /// <param name="middlewareClient">Middleware client used for the login request.</param>
        /// <param name="userConfig">Current user configuration to rebuild from the JWT claims.</param>
        /// <returns>The middleware response containing the login result.</returns>
        public async Task<RestResponse<TokenPair>> Authenticate(string username, string password, ApiConnection apiConnection, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            // There is no jwt in session storage. Get one from auth module.
            AuthenticationTokenGetParameters authenticationParameters = BuildLoginParameters(username, password);
            RestResponse<TokenPair> apiAuthResponse = await middlewareClient.AuthenticateUser(authenticationParameters);

            if (apiAuthResponse.StatusCode == HttpStatusCode.OK)
            {
                string tokenPairJson = apiAuthResponse.Content ?? throw new ArgumentException("no response content");

                TokenPair tokenPair = System.Text.Json.JsonSerializer.Deserialize<TokenPair>(tokenPairJson) ?? throw new ArgumentException("failed to deserialize token pair");

                if (string.IsNullOrWhiteSpace(tokenPair.AccessToken))
                {
                    throw new ArgumentException("no access token in response");
                }
                else if (string.IsNullOrWhiteSpace(tokenPair.RefreshToken))
                {
                    throw new ArgumentException("no refresh token in response");
                }

                await ApplyLoginTokenPair(username, tokenPair, apiConnection, middlewareClient, userConfig);

                Log.WriteAudit(nameof(Authenticate), $"User \"{username}\" with DN: \"{userConfig.User.Dn}\" successfully authenticated from client address {ClientDescription}.");
            }

            return apiAuthResponse;
        }

        /// <summary>
        /// Applies the token pair of a login the middleware accepted. If the UI rejects the token (e.g. unauthorized role,
        /// invalid or expired), the login failed after all; this is logged with the address of the browser.
        /// </summary>
        /// <param name="username">Login name supplied by the user.</param>
        /// <param name="tokenPair">Token pair returned from the middleware login endpoint.</param>
        /// <param name="apiConnection">API connection that should receive the JWT.</param>
        /// <param name="middlewareClient">Middleware client that should receive the JWT.</param>
        /// <param name="userConfig">Current user configuration to rebuild from the JWT claims.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="AuthenticationException">Thrown if the token was rejected; the message is the text key of the reason.</exception>
        internal async Task ApplyLoginTokenPair(string username, TokenPair tokenPair, ApiConnection apiConnection, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            try
            {
                await ApplyTokenPair(tokenPair, apiConnection, middlewareClient, userConfig);
            }
            catch (AuthenticationException exception)
            {
                Log.WriteInfo("Login", $"Login of user {username} from client address {ClientDescription} failed: {userConfig.GetText(exception.Message)}");
                throw;
            }
        }

        /// <summary>
        /// Restores the UI authentication state from the persisted token pair.
        /// </summary>
        /// <param name="apiConnection">API connection that should receive the restored JWT.</param>
        /// <param name="middlewareClient">Middleware client that should receive the restored JWT.</param>
        /// <param name="userConfig">Current user configuration to rebuild from the restored JWT.</param>
        /// <returns>True if a valid stored or refreshed JWT could be applied; otherwise false.</returns>
        public async Task<bool> RestoreAuthenticationState(ApiConnection apiConnection, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            TokenPair? storedTokenPair = await tokenService.GetTokenPair();

            if (storedTokenPair == null)
            {
                return false;
            }

            if (!await tokenService.IsAccessTokenExpired())
            {
                JwtApplyResult applyStoredTokenResult = await ApplyJwtAsync(storedTokenPair.AccessToken, apiConnection, middlewareClient, userConfig);
                return await HandleRestoreResult(applyStoredTokenResult);
            }

            TokenRefreshResult refreshResult = await tokenService.TryRefreshTokenPair();
            TokenPair? refreshedTokenPair = refreshResult.Tokens;

            if (refreshedTokenPair == null ||
                string.IsNullOrWhiteSpace(refreshedTokenPair.AccessToken) ||
                string.IsNullOrWhiteSpace(refreshedTokenPair.RefreshToken))
            {
                if (refreshResult.Retryable)
                {
                    // Keep the stored pair. The refresh did not complete, which says nothing
                    // about whether the refresh token is still good, and revoking it here
                    // would turn a momentary middleware or API outage into a forced re-login
                    // for every session. The next attempt uses the same pair.
                    Log.WriteWarning("Session Restore", "Could not refresh the session this time; keeping the stored tokens.");

                    return false;
                }

                await HandleExpiredSessionAsync();
                return false;
            }

            JwtApplyResult applyRefreshedTokenResult = await ApplyJwtAsync(refreshedTokenPair.AccessToken, apiConnection, middlewareClient, userConfig);
            return await HandleRestoreResult(applyRefreshedTokenResult);
        }

        /// <summary>
        /// Deauthenticates the current user and clears any persisted session state.
        /// </summary>
        public async Task Deauthenticate(string navigationUri = "", bool forceNavigation = true)
        {
            try
            {
                await tokenService.RevokeTokens();
            }
            catch (Exception ex)
            {
                Log.WriteWarning("Deauthenticate", $"Token cleanup failed during logout: {ex.Message}");
            }

            await ResetAuthenticationState(navigationUri, forceNavigation);
        }

        /// <summary>
        /// Ends a session the middleware has already ended, e.g. because the permissions of its user were reduced
        /// or the user was deleted: the tokens are dropped without revoking them again, and the browser is sent to
        /// the login page, which also closes this circuit together with the JWT it holds.
        /// </summary>
        public async Task EndRevokedSession()
        {
            string userDn = user.FindFirstValue("x-hasura-uuid") ?? "";
            Log.WriteAudit("Session Revocation", $"Ended the revoked session of user with DN: \"{userDn}\" from client address {ClientDescription}.");

            try
            {
                await tokenService.ClearStoredTokenPair();
            }
            catch (Exception ex)
            {
                Log.WriteWarning("Session Revocation", $"Token cleanup failed while ending a revoked session: {ex.Message}");
            }

            await ResetAuthenticationState("", forceNavigation: true);
        }

        /// <summary>
        /// Clears the execution mode and the authenticated user and optionally reloads the application.
        /// </summary>
        private async Task ResetAuthenticationState(string navigationUri, bool forceNavigation)
        {
            // the groups are loaded again at the next login
            ownGroupsDn = null;
            ownGroups = [];
            try
            {
                if (executionModeStorage != null)
                {
                    await executionModeStorage.ClearExecutionMode();
                }
            }
            catch (Exception ex)
            {
                Log.WriteWarning("Deauthenticate", $"Execution mode cleanup failed during logout: {ex.Message}");
            }

            user = new ClaimsPrincipal(new ClaimsIdentity());
            NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(user)));

            if (forceNavigation)
            {
                navigationManager.NavigateTo(navigationUri, forceLoad: true);
            }
        }

        /// <summary>
        /// Re-emits the current authentication state after a successful password change flow.
        /// </summary>
        public void ConfirmPasswordChanged()
        {
            NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(user ?? throw new AuthenticationException("Password cannot be changed because user was not authenticated"))));
        }

        /// <summary>
        /// Validates a JWT and applies its claims to the UI authentication state.
        /// </summary>
        /// <param name="jwtString">The JWT to validate and apply.</param>
        /// <param name="apiConnection">API connection that should receive the JWT.</param>
        /// <param name="middlewareClient">Middleware client that should receive the JWT.</param>
        /// <param name="userConfig">Current user configuration to rebuild from the JWT claims.</param>
        /// <returns>The outcome of the JWT validation and apply flow.</returns>
        private async Task<JwtApplyResult> ApplyJwtAsync(string jwtString, ApiConnection apiConnection, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            JwtReader jwtReader = new(jwtString);
            JwtValidationResult validationResult = await jwtReader.ValidateToken();

            if (validationResult.Status == JwtValidationStatus.Expired)
            {
                return new JwtApplyResult { Status = JwtApplyStatus.Expired };
            }

            if (validationResult.Status == JwtValidationStatus.Invalid)
            {
                return new JwtApplyResult { Status = JwtApplyStatus.Invalid };
            }

            // importer is not allowed to login
            if (jwtReader.ContainsRole(Roles.Importer))
            {
                return new JwtApplyResult
                {
                    Status = JwtApplyStatus.UnauthorizedRole,
                    ErrorCode = "login_importer_error"
                };
            }

            // anonymous has no authorization to login via UI
            if (jwtReader.ContainsRole(Roles.Anonymous))
            {
                return new JwtApplyResult
                {
                    Status = JwtApplyStatus.UnauthorizedRole,
                    ErrorCode = "not_authorized"
                };
            }

            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(30));

            await apiConnection.ReconnectSubscriptionsAsync(jwtString, cts.Token);
            middlewareClient.SetAuthenticationToken(jwtString);

            ClaimsIdentity identity = new
            (
                claims: jwtReader.GetClaims(),
                authenticationType: "ldap",
                nameType: JwtRegisteredClaimNames.UniqueName,
                roleType: "role"
            );

            user = new ClaimsPrincipal(identity);

            int userDbId = int.TryParse(user.FindFirstValue("x-hasura-user-id"), out int parsedUserDbId) ? parsedUserDbId : 0;
            string defaultRole = user.FindFirstValue("x-hasura-default-role") ?? "";

            await apiConnection.RunWithRole(defaultRole, async () =>
            {
                await userConfig.SetUserInformation(userDbId, apiConnection);
                userConfig.User.Tenant = await GetTenantFromJwt(jwtString, apiConnection);
            });

            userConfig.User.Roles = await GetAllowedRoles(jwtString);
            userConfig.User.Ownerships = await GetAssignedOwners(jwtString);
            userConfig.User.RecertOwnerships = await GetRecertifiableOwners(jwtString);
            userConfig.User.GenericRecertResponsibleIds = await GetIntClaimList(jwtString, "x-hasura-generic-recert-responsibles");
            userConfig.User.WorkflowVisibilityGroupIds = await GetWorkflowVisibilityGroupIds(jwtString);
            userConfig.User.Groups = await GetOwnGroupsOfSession(middlewareClient, userConfig);

            Log.WriteDebug("Auth Claims", $"Parsed allowed roles: [{string.Join(", ", userConfig.User.Roles)}]");
            Log.WriteDebug("Auth Claims", $"Parsed editable owners: [{string.Join(", ", userConfig.User.Ownerships)}]");
            Log.WriteDebug("Auth Claims", $"Parsed recertifiable owners: [{string.Join(", ", userConfig.User.RecertOwnerships)}]");
            Log.WriteDebug("Auth Claims", $"Parsed generic recertification responsibles: [{string.Join(", ", userConfig.User.GenericRecertResponsibleIds)}]");
            Log.WriteDebug("Auth Claims", $"Parsed workflow visibility groups: [{string.Join(", ", userConfig.User.WorkflowVisibilityGroupIds)}]");

            await RestoreExecutionMode(apiConnection, userConfig);

            if (!userConfig.User.PasswordMustBeChanged)
            {
                NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(user)));
            }

            return new JwtApplyResult { Status = JwtApplyStatus.Success };
        }

        /// <summary>
        /// Handles the outcome of restoring a persisted or refreshed JWT.
        /// </summary>
        /// <param name="result">Validation outcome returned by <see cref="ApplyJwtAsync"/>.</param>
        /// <returns>True if the authentication state was restored successfully; otherwise false.</returns>
        private async Task<bool> HandleRestoreResult(JwtApplyResult result)
        {
            switch (result.Status)
            {
                case JwtApplyStatus.Success:
                    return true;
                case JwtApplyStatus.Expired:
                    await HandleExpiredSessionAsync();
                    return false;
                case JwtApplyStatus.Invalid:
                case JwtApplyStatus.UnauthorizedRole:
                    await Deauthenticate(forceNavigation: false);
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Clears unusable tokens and notifies the UI when automatic session recovery is no longer possible.
        /// </summary>
        private async Task HandleExpiredSessionAsync()
        {
            await tokenService.RevokeTokens();
            PublishReloginRequiredForAuthenticatedUser();
        }

        /// <summary>
        /// Restores a valid execution mode for the authenticated user.
        /// </summary>
        /// <param name="apiConnection">API connection that should receive the execution mode.</param>
        /// <param name="userConfig">Current user configuration that stores the selected execution mode.</param>
        private async Task RestoreExecutionMode(ApiConnection apiConnection, UserConfig userConfig)
        {
            string storedExecutionMode = executionModeStorage != null
                ? await executionModeStorage.GetExecutionMode() ?? GlobalConst.kUserRolesSelection
                : GlobalConst.kUserRolesSelection;
            string executionMode = ExecutionModeHelper.NormalizeExecutionMode(userConfig.User.Roles, storedExecutionMode);

            apiConnection.SetExecutionMode(user, executionMode);
            userConfig.SetExecutionMode(executionMode);

            if (executionModeStorage != null)
            {
                await executionModeStorage.SetExecutionMode(executionMode);
            }
        }

        /// <summary>
        /// Applies a validated login response to the UI state and persists the token pair only after login is accepted.
        /// </summary>
        /// <param name="tokenPair">Token pair returned from the middleware login endpoint.</param>
        /// <param name="apiConnection">API connection that should receive the JWT.</param>
        /// <param name="middlewareClient">Middleware client that should receive the JWT.</param>
        /// <param name="userConfig">Current user configuration to rebuild from the JWT claims.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private async Task ApplyTokenPair(TokenPair tokenPair, ApiConnection apiConnection, MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            JwtApplyResult result = await ApplyJwtAsync(tokenPair.AccessToken, apiConnection, middlewareClient, userConfig);

            switch (result.Status)
            {
                case JwtApplyStatus.Success:
                    await tokenService.SetTokenPair(tokenPair);
                    return;
                case JwtApplyStatus.UnauthorizedRole:
                    await Deauthenticate(forceNavigation: false);
                    throw new AuthenticationException(result.ErrorCode ?? "not_authorized");
                case JwtApplyStatus.Expired:
                case JwtApplyStatus.Invalid:
                    await Deauthenticate(forceNavigation: false);
                    throw new AuthenticationException("not_authorized");
            }

            throw new InvalidOperationException($"Unexpected JWT apply status: {result.Status}");
        }

        /// <summary>
        /// Announces that the current authenticated session now requires a re-login.
        /// </summary>
        private void PublishReloginRequiredForAuthenticatedUser()
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return;
            }

            string userDn = user.FindFirstValue("x-hasura-uuid") ?? "";

            if (string.IsNullOrWhiteSpace(userDn))
            {
                return;
            }

            PublishReloginRequired(userDn);
        }

        /// <summary>
        /// Announces that the current user's session can no longer be restored automatically and a re-login is required.
        /// </summary>
        /// <param name="userDn">Distinguished name of the affected user.</param>
        private void PublishReloginRequired(string userDn) => eventMediator.Publish(nameof(ReloginRequiredEvent), new ReloginRequiredEvent(new(userDn)));

        private async Task<Tenant> GetTenantFromJwt(string jwtString, ApiConnection apiConnection)
        {
            JwtReader jwtReader = new(jwtString);
            Tenant tenant = new();

            if ((await jwtReader.ValidateToken()).IsSuccess)
            {
                ClaimsIdentity identity = new
                (
                    claims: jwtReader.GetClaims(),
                    authenticationType: "ldap",
                    nameType: JwtRegisteredClaimNames.UniqueName,
                    roleType: "role"
                );

                // Set user information
                user = new ClaimsPrincipal(identity);

                if (int.TryParse(user.FindFirstValue("x-hasura-tenant-id"), out int tenantId))
                {
                    tenant = await GetSingleTenant(apiConnection, tenantId) ?? new();
                }
            }
            return tenant;
        }

        public static async Task<Tenant?> GetSingleTenant(ApiConnection conn, int tenantId)
        {
            Tenant[] tenants = await conn.SendQueryAsync<Tenant[]>(AuthQueries.getTenants, new { tenant_id = tenantId });
            if (tenants.Length > 0)
            {
                return tenants[0];
            }
            else
            {
                return null;
            }
        }

        private static async Task<List<string>> GetAllowedRoles(string jwtString)
        {
            return await GetClaimList(jwtString, "x-hasura-allowed-roles");
        }

        private static async Task<List<int>> GetAssignedOwners(string jwtString)
        {
            return await GetIntClaimList(jwtString, "x-hasura-editable-owners");
        }

        private static async Task<List<int>> GetRecertifiableOwners(string jwtString)
        {
            return await GetIntClaimList(jwtString, "x-hasura-recertifiable-owners");
        }

        private static async Task<List<int>> GetWorkflowVisibilityGroupIds(string jwtString)
        {
            return await GetIntClaimList(jwtString, "x-hasura-workflow-visibility-groups");
        }

        /// <summary>
        /// Returns the groups of the user, loaded once per login: the token is applied again on each refresh, but the group
        /// lookup in the ldaps is expensive and rate limited. If the groups could not be loaded, they are empty until the next
        /// apply of the token tries again; then only tasks assigned to the user personally count as assigned.
        /// </summary>
        /// <param name="middlewareClient">Middleware client holding the token of the user.</param>
        /// <param name="userConfig">Configuration of the user.</param>
        private async Task<List<string>> GetOwnGroupsOfSession(MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            if (ownGroupsDn != null && DistName.DnEquals(ownGroupsDn, userConfig.User.Dn))
            {
                return [.. ownGroups];
            }
            List<string>? groups = await GetOwnGroups(middlewareClient, userConfig);
            if (groups == null)
            {
                return [];
            }
            ownGroupsDn = userConfig.User.Dn;
            ownGroups = groups;
            return [.. groups];
        }

        /// <summary>
        /// Loads the groups of the user, which are not part of the token as they would make it too long. They decide on the
        /// workflow tasks assigned to a group of the user, so they are only loaded for workflow users.
        /// </summary>
        /// <returns>The groups, or null if they could not be loaded.</returns>
        private static async Task<List<string>?> GetOwnGroups(MiddlewareClient middlewareClient, UserConfig userConfig)
        {
            if (!userConfig.CanUseAnyRole(Roles.Admin, Roles.Auditor, Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer))
            {
                return [];
            }
            try
            {
                RestResponse<List<string>> response = await middlewareClient.GetOwnGroupMemberships();
                if (response.IsSuccessful && response.Data != null)
                {
                    return response.Data;
                }
                Log.WriteWarning("Auth", $"Could not load the groups of the user: {response.StatusCode} {response.ErrorMessage}");
            }
            catch (Exception exception)
            {
                Log.WriteError("Auth", "Could not load the groups of the user.", exception);
            }
            return null;
        }

        private static async Task<List<string>> GetClaimList(string jwtString, string claimType)
        {
            JwtReader jwtReader = new(jwtString);
            if (!(await jwtReader.ValidateToken()).IsSuccess)
            {
                return [];
            }

            ClaimsIdentity identity = new
            (
                claims: jwtReader.GetClaims(),
                authenticationType: "ldap",
                nameType: JwtRegisteredClaimNames.UniqueName,
                roleType: "role"
            );
            return JwtClaimParser.ExtractStringClaimValues(identity.Claims, claimType);
        }

        private static async Task<List<int>> GetIntClaimList(string jwtString, string claimType)
        {
            JwtReader jwtReader = new(jwtString);
            if (!(await jwtReader.ValidateToken()).IsSuccess)
            {
                return [];
            }

            ClaimsIdentity identity = new
            (
                claims: jwtReader.GetClaims(),
                authenticationType: "ldap",
                nameType: JwtRegisteredClaimNames.UniqueName,
                roleType: "role"
            );
            return JwtClaimParser.ExtractIntClaimValues(identity.Claims, claimType);
        }
    }
}
