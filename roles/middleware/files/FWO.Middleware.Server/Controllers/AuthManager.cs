using FWO.Api.Client;
using FWO.Api.Client.ExceptionHandling;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Novell.Directory.Ldap;
using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace FWO.Middleware.Server.Controllers
{
    /// <summary>
    /// Authenticates users against the connected LDAPs and issues, validates and revokes their tokens.
    /// </summary>
    class AuthManager
    {
        private readonly JwtWriter jwtWriter;
        private readonly List<Ldap> ldaps;
        private readonly ApiConnection apiConnection;
        private readonly TokenLifetimeProvider tokenLifetimeProvider;
        private readonly string UserAuthentication = "User Authentication";
        private const string kValidationLogCategory = "Token Validation";

        /// <summary>
        /// Time after a rotation during which presenting the consumed token again is answered as invalid only, without
        /// ending the session: concurrent refreshes of one client with the same token are not an attack.
        /// </summary>
        internal static readonly TimeSpan kRefreshReuseGracePeriod = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Deadline for all directory work of one login (authentication, groups and roles); shorter in tests.
        /// </summary>
        internal TimeSpan LoginTimeout { get; set; } = LdapAuthenticationGate.kTotalTimeout;

        public AuthManager(JwtWriter jwtWriter, List<Ldap> ldaps, ApiConnection apiConnection, TokenLifetimeProvider? tokenLifetimeProvider = null)
        {
            this.jwtWriter = jwtWriter;
            this.ldaps = ldaps;
            this.apiConnection = apiConnection;
            this.tokenLifetimeProvider = tokenLifetimeProvider ?? new TokenLifetimeProvider();
        }

        /// <summary>
        /// Validates user credentials and retrieves a fully populated UI user context.
        /// </summary>
        /// <param name="user">User to validate. Must contain username or dn and password if <paramref name="validatePassword"/> is true. If null, no authentication is performed and null is returned.</param>
        /// <param name="validatePassword">True to validate the user's password during authentication.</param>
        /// <param name="updateLoginState">True to persist login-related local UI-user updates such as last-login timestamps and first-time creation.</param>
        /// <param name="cancellationToken">Cancels directory authentication when the request ends.</param>
        /// <returns>An authenticated user including dn, groups, roles, tenant, db id, and ownerships, or null for anonymous access.</returns>
        /// <remarks>A locally known user stays in its own directory, see <see cref="AuthDirectoryBinding"/>.</remarks>
        public async Task<UiUser?> AuthenticateAndBuildUserAsync(UiUser? user, bool validatePassword, bool updateLoginState = true, CancellationToken cancellationToken = default)
        {
            // Case: anonymous user
            if (user == null)
            {
                return null;
            }

            int expectedDbId = user.DbId;
            int boundLdapId = await AuthDirectoryBinding.GetBoundLdapId(apiConnection, user);

            (LdapEntry ldapUser, Ldap ldap) = await ResolveDirectoryContextAsync(user, validatePassword, boundLdapId, cancellationToken);

            // Get tenant of user
            user.Tenant = await GetTenantAsync(ldapUser, ldap);
            Log.WriteDebug("Get Tenants", $"Found tenant for user: {user.Tenant?.Name ?? ""}");

            // Remember the hosting ldap
            user.LdapConnection ??= new();
            user.LdapConnection.Id = ldap.Id;

            UiUser synchronizedUser = await UiUserHandler.SynchronizeUiUserContext(apiConnection, user, updateLastLogin: updateLoginState, createIfMissing: updateLoginState,
                bindDirectoryObject: validatePassword);
            AuthDirectoryBinding.EnsureSameLocalUser(expectedDbId, synchronizedUser);
            return synchronizedUser;
        }

        /// <summary>
        /// Authenticates the user and resolves dn, name, email, groups, and roles from the directories, all within
        /// one deadline so that slow directories cannot hold the request.
        /// </summary>
        /// <exception cref="AuthenticationException">Thrown if the credentials are invalid.</exception>
        /// <exception cref="FWO.Basics.Exceptions.AccountDisabledException">Thrown if the directory marks the account as disabled, locked by an administrator or expired.</exception>
        /// <exception cref="LoginCapacityException">Thrown if the directories are busy or did not answer in time.</exception>
        private async Task<(LdapEntry, Ldap)> ResolveDirectoryContextAsync(UiUser user, bool validatePassword, int boundLdapId, CancellationToken cancellationToken)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(LoginTimeout);
            try
            {
                // Retrieve ldap entry for user (throws exception if credentials are invalid)
                (LdapEntry ldapUser, Ldap ldap) = await AuthenticateInAnyLdap(user, validatePassword, boundLdapId, deadline.Token);

                // a refresh or a delegated token does not bind as the user, so the directory does not refuse a disabled account
                LdapAccountState.ThrowIfDisabled(ldapUser, DateTime.UtcNow);

                // Get dn and immutable directory object id of user
                user.Dn = ldapUser.Dn;
                user.DirectoryObjectId = LdapDirectoryObjectId.GetFrom(ldapUser);
                Log.WriteInfo(UserAuthentication, $"User {user.Name} authenticated with dn={user.Dn}, selected_ldap=({AuthLoggingHelper.FormatSelectedLdap(ldap)})");

                // Get email of user
                user.Email = Ldap.GetEmail(ldapUser);
                user.Firstname = Ldap.GetFirstName(ldapUser);
                user.Lastname = Ldap.GetLastName(ldapUser);

                // Get groups of user
                user.Groups = await GetGroups(ldapUser, ldap, deadline.Token);
                Log.WriteInfo(UserAuthentication, $"Resolved groups for user dn={user.Dn}: {AuthLoggingHelper.FormatResolvedGroups(user.Groups)}");

                // Get roles of user
                user.Roles = await GetRoles(user, deadline.Token);
                return (ldapUser, ldap);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw LdapAuthenticationGate.DeadlineExceeded(LoginTimeout);
            }
        }

        /// <summary>
        /// Validates the user, builds the login context, and returns a signed JWT.
        /// </summary>
        /// <param name="user">User to validate. Must contain username or dn and password if <paramref name="validatePassword"/> is true. If null, an anonymous JWT is returned.</param>
        /// <param name="validatePassword">True to validate the user's password during authentication.</param>
        /// <param name="lifetime">Optional JWT lifetime override.</param>
        /// <returns>A signed JWT for the authenticated user or an anonymous JWT if <paramref name="user"/> is null.</returns>
        public async Task<string> AuthorizeUserAsync(UiUser? user, bool validatePassword, TimeSpan? lifetime = null)
        {
            UiUser? authenticatedUser = await AuthenticateAndBuildUserAsync(user, validatePassword);
            if (authenticatedUser == null)
            {
                return jwtWriter.CreateJWT(null, tokenLifetimeProvider.GetAnonymousTokenLifetime());
            }

            TimeSpan accessLifetime = lifetime ?? await tokenLifetimeProvider.GetUserAccessTokenLifetimeAsync(apiConnection);
            return jwtWriter.CreateJWT(authenticatedUser, accessLifetime);
        }

        /// <summary>
        /// Resolves the ldap group memberships of the given user.
        /// </summary>
        /// <param name="ldapUser">Ldap entry of the user.</param>
        /// <param name="ldap">Ldap connection hosting the user.</param>
        /// <param name="cancellationToken">Cancels the lookups when the login request ends or runs out of time.</param>
        /// <returns>Distinct list of group dns the user belongs to.</returns>
        public async Task<List<string>> GetGroups(LdapEntry ldapUser, Ldap ldap, CancellationToken cancellationToken = default)
        {
            return await new UserGroupResolver(ldaps).GetGroups(ldapUser, ldap, cancellationToken);
        }

        /// <summary>
        /// Authenticates the user in the active LDAPs, or only in <paramref name="boundLdapId"/> if it is set.
        /// </summary>
        public async Task<(LdapEntry, Ldap)> AuthenticateInAnyLdap(UiUser user, bool validatePassword, int boundLdapId = 0, CancellationToken cancellationToken = default)
        {
            Log.WriteDebug(UserAuthentication, $"Trying to get ldap entry for user: {user.Name + " " + user.Dn}...");

            if (user.Dn == "" && user.Name == "")
            {
                throw new AuthenticationException("A0001 Invalid credentials. Username / User DN must not be empty.");
            }
            else
            {
                (LdapEntry? ldapEntry, Ldap? ldap) = await TryLoginAnywhere(user, validatePassword, boundLdapId, cancellationToken);
                if (ldapEntry != null && ldap != null)
                {
                    return (ldapEntry, ldap);
                }
                Log.WriteInfo(UserAuthentication, $"User {user.Name} not found in any connected LDAP.");
            }

            // Invalid User Credentials
            throw new AuthenticationException("A0002 Invalid credentials");
        }

        private async Task<(LdapEntry?, Ldap?)> TryLoginAnywhere(UiUser user, bool validatePassword, int boundLdapId, CancellationToken cancellationToken)
        {
            List<Ldap> activeLdaps = AuthDirectoryBinding.SelectCandidateLdaps(ldaps, boundLdapId);
            if (activeLdaps.Count == 0)
            {
                return (null, null);
            }

            List<Func<CancellationToken, Task<(LdapEntry? Entry, Ldap? Ldap)>>> attempts = [];
            foreach (Ldap currentLdap in activeLdaps)
            {
                attempts.Add(async token =>
                {
                    Log.WriteDebug(UserAuthentication, $"Trying to authenticate {user.Name + " " + user.Dn} against LDAP {currentLdap.Host()} ...");
                    LdapEntry? entry = await TryLogin(currentLdap, user, validatePassword, token);
                    return (entry, entry != null ? currentLdap : null);
                });
            }
            (LdapEntry? Entry, Ldap? Ldap)[] ldapResults = DiscardForeignEntries(await LdapAuthenticationGate.RunAsync(attempts, cancellationToken));

            if (!validatePassword && boundLdapId <= 0 && ldapResults.Count(result => result.Entry != null) > 1)
            {
                throw new AuthenticationException("A0005 Target exists in multiple LDAP connections. Specify options.targetLdapId.");
            }

            int preferredLdapIndex = AuthLdapSelection.GetPreferredLdapIndex(
                ldapResults.Select(result => result.Entry != null).ToList());
            if (preferredLdapIndex >= 0)
            {
                return ldapResults[preferredLdapIndex];
            }
            return (null, null);
        }

        /// <summary>
        /// Drops every entry whose dn the answering LDAP does not own, see <see cref="LdapDnNamespace"/>. Such a dn
        /// lies outside the paths of that connection or also belongs to another active connection, so grants
        /// recorded for that dn would be handed to a subject of the wrong directory.
        /// </summary>
        private (LdapEntry? Entry, Ldap? Ldap)[] DiscardForeignEntries((LdapEntry? Entry, Ldap? Ldap)[] ldapResults)
        {
            for (int index = 0; index < ldapResults.Length; index++)
            {
                (LdapEntry? entry, Ldap? ldap) = ldapResults[index];
                if (entry != null && ldap != null && !LdapDnNamespace.IsOwnedBy(ldaps, ldap.Id, entry.Dn))
                {
                    Log.WriteWarning(UserAuthentication, $"Ignoring user dn={entry.Dn} found in ldap id={ldap.Id}: the dn is not within the paths of this connection, or ldap id(s) " +
                        $"{string.Join(", ", LdapDnNamespace.GetClaimingLdapIds(ldaps, entry.Dn).Where(id => id != ldap.Id))} claim it with the same or a more specific path. " +
                        "Give the active LDAP connections distinct paths.");
                    ldapResults[index] = (null, null);
                }
            }
            return ldapResults;
        }

        private async Task<LdapEntry?> TryLogin(Ldap currentLdap, UiUser user, bool validatePassword, CancellationToken cancellationToken)
        {
            LdapEntry? currentLdapEntry = null;
            try
            {
                currentLdapEntry = await currentLdap.GetLdapEntry(user, validatePassword, cancellationToken);
                if (currentLdapEntry != null)
                {
                    // User was successfully authenticated via this LDAP
                    if (user.Name == Roles.Importer)
                    {
                        Log.WriteDebug(UserAuthentication, $"User {user.Name + " " + currentLdapEntry.Dn} found.");
                    }
                    else
                    {
                        Log.WriteInfo(UserAuthentication, $"User {user.Name + " " + currentLdapEntry.Dn} found.");
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // this Ldap can't validate user, but maybe another one can
            }
            return currentLdapEntry;
        }

        /// <summary>
        /// Resolves the roles of the user and its groups from all active LDAP connections with role handling.
        /// </summary>
        /// <param name="user">User with resolved dn and groups.</param>
        /// <param name="cancellationToken">Cancels the lookups when the login request ends or runs out of time.</param>
        /// <returns>Roles of the user, or the anonymous role if none were found.</returns>
        public async Task<List<string>> GetRoles(UiUser user, CancellationToken cancellationToken = default)
        {
            List<string> dnList =
            [
                user.Dn,
                .. user.Groups, // search all groups where user is member for group associated roles
            ];

            List<string> userRoles = [];
            object rolesLock = new();

            List<Task> ldapRoleRequests = [];

            // inactive connections must not contribute roles: the injected ldap list is a startup snapshot
            // that still contains deactivated connections, and login itself only binds against active ones
            foreach (Ldap currentLdap in ldaps.Where(l => l.Active && l.HasRoleHandling()))
            {
                // if current Ldap has roles stored
                ldapRoleRequests.Add(Task.Run(async () =>
                {
                    // Get roles from current Ldap
                    List<string> currentRoles = await LdapAuthenticationGate.RunInSlotAsync(token => currentLdap.GetRoles(dnList, token), cancellationToken);

                    lock (rolesLock)
                    {
                        userRoles.AddRange(currentRoles);
                    }
                }, cancellationToken));
            }

            await Task.WhenAll(ldapRoleRequests);

            // If no roles found
            if (userRoles.Count == 0)
            {
                // Use anonymous role
                Log.WriteWarning("Missing roles", $"No roles for user \"{user.Dn}\" could be found. Using anonymous role.");
                userRoles.Add(Roles.Anonymous);
            }

            return userRoles;
        }

        public async Task<Tenant?> GetTenantAsync(LdapEntry user, Ldap ldap)
        {
            Tenant tenant = new();
            if (ldap.TenantId != null)
            {
                Log.WriteDebug("Get Tenant", $"This LDAP has the fixed tenant {ldap.TenantId.Value}");
                tenant.Id = ldap.TenantId.Value;
            }
            else
            {
                tenant.Name = new DistName(user.Dn).GetTenantNameViaLdapTenantLevel(ldap.TenantLevel);
                if (tenant.Name == "")
                {
                    return null;
                }
                Log.WriteDebug("Get Tenant", $"extracting TenantName as: {tenant.Name} from {user.Dn}");
                if (tenant.Name == ldap.GlobalTenantName)
                {
                    tenant.Id = GlobalConst.kTenant0Id;
                }
                else
                {
                    var tenNameObj = new { tenant_name = tenant.Name };
                    Tenant[] tenants = await apiConnection.SendQueryAsync<Tenant[]>(AuthQueries.getTenantId, tenNameObj, "getTenantId");
                    if (tenants.Length > 0)
                    {
                        tenant.Id = tenants[0].Id;
                    }
                    else
                    {
                        // tenant unknown: create in db. This should only happen for users from external Ldaps
                        // no further search for devices etc necessary
                        return await CreateTenantInDb(tenant);
                    }
                }
            }
            await AddDevices(apiConnection, tenant);

            return tenant;
        }

        private async Task<Tenant?> CreateTenantInDb(Tenant tenant)
        {
            try
            {
                var Variables = new
                {
                    name = tenant.Name,
                    project = "",
                    comment = "",
                    viewAllDevices = false,
                    create = DateTime.UtcNow
                };
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(AuthQueries.addTenant, Variables)).ReturnIds;
                if (returnIds != null)
                {
                    tenant.Id = returnIds[0].NewId;
                    return tenant;
                }
                else
                {
                    return null;
                }
            }
            catch (Exception exception)
            {
                Log.WriteError("AddTenant", $"Adding Tenant {tenant.Name} locally failed: {exception.Message}");
                return null;
            }
        }

        // the following method adds device visibility information to a tenant (fetched from API)
        private static async Task AddDevices(ApiConnection conn, Tenant tenant)
        {
            var tenIdObj = new { tenantId = tenant.Id };

            Device[] deviceIds = await conn.SendQueryAsync<Device[]>(AuthQueries.getVisibleDeviceIdsPerTenant, tenIdObj, "getVisibleDeviceIdsPerTenant");
            tenant.VisibleGatewayIds = Array.ConvertAll(deviceIds, device => device.Id);

            Management[] managementIds = await conn.SendQueryAsync<Management[]>(AuthQueries.getVisibleManagementIdsPerTenant, tenIdObj, "getVisibleManagementIdsPerTenant");
            tenant.VisibleManagementIds = Array.ConvertAll(managementIds, management => management.Id);
        }

        /// <summary>
        /// Validates a refresh token and returns token info if valid
        /// </summary>
        public async Task<RefreshTokenInfo?> ValidateRefreshToken(string refreshToken)
        {
            try
            {
                string tokenHash = GenerateTokenHash(refreshToken);

                var queryVariables = new
                {
                    tokenHash,
                    currentTime = DateTime.UtcNow
                };

                RefreshTokenInfo[] result = await apiConnection.SendQueryAsync<RefreshTokenInfo[]>(AuthQueries.getRefreshToken, queryVariables);

                return result?.FirstOrDefault();
            }
            catch (Exception ex)
            {
                // Nothing is swallowed here, so null keeps a single meaning: the query
                // succeeded and matched no live token. Returning null for a failed query
                // instead made the caller answer "invalid or expired refresh token" - and a
                // client that believes that discards a refresh token which is perfectly
                // good, so any API fault, from an outage to a Hasura permission or schema
                // error, would end every session. The caller decides the status.
                Log.WriteError(kValidationLogCategory, "Error validating refresh token", ex);
                throw;
            }
        }

        /// <summary>
        /// Stores a refresh token in the database
        /// </summary>
        /// <param name="userId">Local id of the user.</param>
        /// <param name="refreshToken">The refresh token; only its hash is stored.</param>
        /// <param name="expiresAt">End of the validity of the token.</param>
        /// <param name="sessionStartedAt">Login time of the session the token belongs to.</param>
        public async Task StoreRefreshToken(int userId, string refreshToken, DateTime expiresAt, DateTime sessionStartedAt)
        {
            try
            {
                string tokenHash = GenerateTokenHash(refreshToken);

                var mutationVariables = new
                {
                    userId,
                    tokenHash,
                    expiresAt,
                    createdAt = DateTime.UtcNow,
                    sessionStartedAt
                };

                await apiConnection.SendQueryAsync<object>(AuthQueries.storeRefreshToken, mutationVariables);
            }
            catch (Exception ex)
            {
                Log.WriteError("Token Storage", "Error storing refresh token", ex);
                throw;
            }
        }

        /// <summary>
        /// Revokes a refresh token by marking it as revoked.
        /// </summary>
        /// <param name="refreshToken">The refresh token to revoke.</param>
        /// <returns>The number of refresh-token rows that were revoked.</returns>
        public async Task<int> RevokeRefreshToken(string refreshToken)
        {
            try
            {
                string tokenHash = GenerateTokenHash(refreshToken);

                var mutationVariables = new
                {
                    tokenHash,
                    revokedAt = DateTime.UtcNow
                };

                ReturnId revokeResult = await apiConnection.SendQueryAsync<ReturnId>(AuthQueries.revokeRefreshToken, mutationVariables);
                return revokeResult.AffectedRows;
            }
            catch (Exception ex)
            {
                Log.WriteError("Token Revocation", "Error revoking refresh token", ex);
                throw;
            }
        }

        /// <summary>
        /// Consumes a refresh token for a rotation: revokes it and marks it as rotated, so that presenting it again is
        /// recognized as reuse (see <see cref="EndSessionOnReuse"/>).
        /// </summary>
        /// <param name="refreshToken">The refresh token to consume.</param>
        /// <returns>The number of refresh-token rows that were consumed.</returns>
        public async Task<int> RotateRefreshToken(string refreshToken)
        {
            var mutationVariables = new
            {
                tokenHash = GenerateTokenHash(refreshToken),
                rotatedAt = DateTime.UtcNow
            };
            ReturnId rotateResult = await apiConnection.SendQueryAsync<ReturnId>(AuthQueries.rotateRefreshToken, mutationVariables);
            return rotateResult.AffectedRows;
        }

        /// <summary>
        /// Ends the session of a refresh token that was presented again after a rotation had consumed it: either the
        /// token was stolen or the client is broken, and the live token of the session may be in the wrong hands.
        /// Within <see cref="kRefreshReuseGracePeriod"/> after the rotation the session is kept, as concurrent refreshes
        /// of one client present the same token.
        /// </summary>
        /// <param name="refreshToken">The refresh token that was presented and is not live.</param>
        /// <returns>The owner of the token if its session was ended; null if the token was not rotated or the reuse is within the grace period.</returns>
        public async Task<int?> EndSessionOnReuse(string refreshToken)
        {
            RefreshTokenInfo[] rotated = await apiConnection.SendQueryAsync<RefreshTokenInfo[]>(AuthQueries.getRotatedRefreshToken,
                new { tokenHash = GenerateTokenHash(refreshToken) });
            RefreshTokenInfo? tokenInfo = rotated?.FirstOrDefault();
            DateTime now = DateTime.UtcNow;
            if (tokenInfo?.RotatedAt == null || now - tokenInfo.RotatedAt.Value < kRefreshReuseGracePeriod)
            {
                return null;
            }
            var mutationVariables = new
            {
                userId = tokenInfo.UserId,
                sessionStartedAt = tokenInfo.SessionStart,
                revokedAt = now
            };
            await apiConnection.SendQueryAsync<ReturnId>(AuthQueries.revokeRefreshTokenFamily, mutationVariables);
            return tokenInfo.UserId;
        }

        /// <summary>
        /// Returns the time a session started at the given time ends: refreshing its tokens does not extend it beyond.
        /// </summary>
        /// <param name="sessionStart">Login time of the session.</param>
        public async Task<DateTime> GetSessionEnd(DateTime sessionStart)
        {
            TimeSpan sessionLifetime = await tokenLifetimeProvider.GetSessionMaxLifetimeAsync(apiConnection);
            return sessionStart.ToUniversalTime().Add(sessionLifetime);
        }

        private static DateTime Earliest(DateTime first, DateTime second)
        {
            return first <= second ? first : second;
        }

        /// <summary>
        /// Generates a SHA256 hash of the refresh token for secure storage
        /// </summary>
        internal static string GenerateTokenHash(string token)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            return Convert.ToBase64String(hash);
        }

        /// <summary>
        /// Creates an access-token and refresh-token pair for the given user.
        /// </summary>
        /// <param name="user">The authenticated user for whom the token pair is created. If null, an anonymous access token without a refresh token is created.</param>
        /// <param name="accessTokenLifetime">Optional access-token lifetime override.</param>
        /// <param name="issueRefreshToken">When false, no refresh token is issued so the access token cannot be rotated into a longer-lived session. Used for delegated (admin-on-behalf-of-user) tokens.</param>
        /// <param name="sessionStartedAt">Login time of the session a refresh continues; null for a new login. Neither
        /// token of the pair outlives the maximum session lifetime counted from it.</param>
        /// <returns>A token pair containing the signed access token and, for authenticated users, a persisted refresh token with its expiration metadata.</returns>
        public async Task<TokenPair> CreateTokenPair(UiUser? user = null, TimeSpan? accessTokenLifetime = null, bool issueRefreshToken = true,
            DateTime? sessionStartedAt = null)
        {
            TimeSpan accessLifetime = user == null
                ? tokenLifetimeProvider.GetAnonymousTokenLifetime()
                : accessTokenLifetime ?? await tokenLifetimeProvider.GetUserAccessTokenLifetimeAsync(apiConnection);

            string refreshToken = "";
            DateTime refreshExpiry = DateTime.MinValue;

            if (user is not null && issueRefreshToken)
            {
                DateTime now = DateTime.UtcNow;
                DateTime sessionStart = sessionStartedAt ?? now;
                DateTime sessionEnd = await GetSessionEnd(sessionStart);
                TimeSpan refreshLifetime = await tokenLifetimeProvider.GetRefreshTokenLifetimeAsync(apiConnection);
                refreshExpiry = Earliest(now.Add(refreshLifetime), sessionEnd);
                if (refreshExpiry <= now)
                {
                    throw new SessionExpiredException("The session has reached its maximum lifetime.");
                }
                accessLifetime = Earliest(now.Add(accessLifetime), sessionEnd) - now;
                refreshToken = JwtWriter.GenerateRefreshToken();
                await StoreRefreshToken(user.DbId, refreshToken, refreshExpiry, sessionStart);
            }

            string accessToken = jwtWriter.CreateJWT(user, accessLifetime);

            JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);

            return new TokenPair
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                AccessTokenExpires = jwt.ValidTo,
                RefreshTokenExpires = refreshExpiry
            };
        }
    }
}
