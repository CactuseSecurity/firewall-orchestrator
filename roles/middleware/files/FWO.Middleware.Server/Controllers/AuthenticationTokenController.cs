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
using Microsoft.AspNetCore.RateLimiting;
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
    /// Authentication token generation. Token is of type JSON web token (JWT).
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    [RequestSizeLimit(ApiRateLimiting.kMaxAnonymousRequestBodyBytes)]
    public class AuthenticationTokenController : ControllerBase
    {
        private readonly JwtWriter jwtWriter;
        private readonly List<Ldap> ldaps;
        private readonly ApiConnection apiConnection;
        private readonly TokenLifetimeProvider tokenLifetimeProvider;
        private readonly LoginThrottle loginThrottle;

        // Longer than a healthy refresh ever takes, short enough that a caller stuck behind
        // a hanging one gets an answer before its own HTTP timeout.
        private static readonly TimeSpan kRefreshLockTimeout = TimeSpan.FromSeconds(30);

        private const string kRefreshLogCategory = "Token Refresh";
        private const string kRevokeLogCategory = "Token Revoke";
        private const string kSessionCheckLogCategory = "Session Check";
        private static readonly string[] kRefreshTokenErrors = [SessionCheckParameters.kRefreshTokenDescription];
        private const string kSessionExpiredMessage = "The session has reached its maximum lifetime, please log in again";
        private static readonly string[] kClientAddressErrors = [AuthenticationTokenGetOptions.kClientAddressDescription];
        private const string kClientAddressPath = "options.clientAddress";
        private const string kUsernamePath = "username";
        private const string kPasswordPath = "password";
        private const string kAdminUsernamePath = "adminUsername";
        private const string kAdminPasswordPath = "adminPassword";
        private const string kTargetUserNamePath = "targetUserName";
        private const string kTargetUserDnPath = "targetUserDn";
        private static readonly string[] kUsernameTooLongErrors = [AuthenticationTokenGetParameters.kUsernameTooLong];
        private static readonly string[] kPasswordTooLongErrors = [AuthenticationTokenGetParameters.kPasswordTooLong];
        private const string kRefreshTokenMalformed = "Refresh token is required and must be a token issued by this server";
        private const string kLoginLogCategory = "User Authentication";
        private const string kTokenGenerationLogCategory = "Token Generation";
        private const string kLoginParametersRequired = "Login parameters are required.";

        private enum RefreshTokenConsumptionState
        {
            NotAttempted,
            MayBeConsumed,
            Consumed
        }

        /// <summary>
        /// Constructor needing jwt writer, ldap list, connection and the login throttle
        /// </summary>
        public AuthenticationTokenController(JwtWriter jwtWriter, List<Ldap> ldaps, ApiConnection apiConnection, TokenLifetimeProvider tokenLifetimeProvider, LoginThrottle loginThrottle)
        {
            this.jwtWriter = jwtWriter;
            this.ldaps = ldaps;
            this.apiConnection = apiConnection;
            this.tokenLifetimeProvider = tokenLifetimeProvider;
            this.loginThrottle = loginThrottle;
        }

        private CancellationToken RequestAborted => HttpContext?.RequestAborted ?? default;

        /// <summary>
        /// Address of the caller: the peer of the connection, or the client of the local Apache reverse proxy.
        /// </summary>
        private IPAddress? CallerAddress => HttpContext?.Connection.RemoteIpAddress;

        /// <summary>
        /// Admits a login attempt to the directories, unless the client or the user name exceeded its login limit.
        /// </summary>
        /// <param name="userName">Login name of the attempt; null for anonymous requests, which are never limited.</param>
        /// <param name="reportedClient">Client address the caller reported with the login; null if it reported none.</param>
        /// <returns>The attempt, to be disposed when it ends, or null if it has to be answered with 429 (see ThrottledResult).</returns>
        private LoginAttempt? BeginAttempt(string? userName, IPAddress? reportedClient = null)
        {
            if (reportedClient != null && !loginThrottle.IsTrustedClient(CallerAddress))
            {
                Log.WriteDebug(kLoginLogCategory, $"Ignoring the client address reported by {ClientAddressFormat.Describe(CallerAddress)}: "
                    + "the caller is neither this host nor listed in login_trusted_client_hosts.");
            }

            LoginAttempt? attempt = loginThrottle.BeginAttempt(userName, CallerAddress, reportedClient);
            if (attempt == null)
            {
                Log.WriteWarning(kLoginLogCategory, $"Login attempt for user \"{userName}\" from {DescribeClient(reportedClient)} refused: login limit exceeded.");
            }
            return attempt;
        }

        /// <summary>
        /// Names the client of a login for the log: the client reported by a trusted caller, otherwise the caller.
        /// </summary>
        /// <param name="reportedClient">Client address the caller reported with the login; null if it reported none.</param>
        /// <returns>The address text, or a placeholder if the address is not known.</returns>
        private string DescribeClient(IPAddress? reportedClient)
        {
            return ClientAddressFormat.Describe(loginThrottle.ResolveClient(CallerAddress, reportedClient));
        }

        /// <summary>
        /// Validates a login request and returns all errors found, keyed by their request path.
        /// </summary>
        /// <param name="parameters">The request.</param>
        /// <param name="reportedClient">The client address of the request; null if it has none or an invalid one.</param>
        /// <returns>The errors; empty if the request is valid.</returns>
        internal static Dictionary<string, string[]> ValidateLogin(AuthenticationTokenGetParameters? parameters, out IPAddress? reportedClient)
        {
            Dictionary<string, string[]> errors = [];
            reportedClient = null;
            string? clientAddress = parameters?.Options?.ClientAddress;
            if (clientAddress != null && !ClientAddressFormat.TryParse(clientAddress, out reportedClient))
            {
                errors.Add(kClientAddressPath, kClientAddressErrors);
            }
            AddCredentialErrors(errors, kUsernamePath, parameters?.Username, kPasswordPath, parameters?.Password);
            return errors;
        }

        /// <summary>
        /// Validates the lengths of the credentials of a delegated-token request and returns all errors found, keyed by their request path.
        /// </summary>
        /// <param name="parameters">The request.</param>
        /// <returns>The errors; empty if the request is valid.</returns>
        internal static Dictionary<string, string[]> ValidateLoginForUser(AuthenticationTokenGetForUserParameters parameters)
        {
            Dictionary<string, string[]> errors = [];
            AddCredentialErrors(errors, kAdminUsernamePath, parameters.AdminUsername, kAdminPasswordPath, parameters.AdminPassword);
            AddTooLongError(errors, kTargetUserNamePath, parameters.TargetUserName, AuthenticationTokenGetParameters.kMaxUsernameLength, kUsernameTooLongErrors);
            AddTooLongError(errors, kTargetUserDnPath, parameters.TargetUserDn, AuthenticationTokenGetParameters.kMaxUsernameLength, kUsernameTooLongErrors);
            return errors;
        }

        /// <summary>
        /// Adds an error for a user name or password above its maximum length, so that oversized values are refused
        /// before they reach the login limits or a directory.
        /// </summary>
        private static void AddCredentialErrors(Dictionary<string, string[]> errors, string usernamePath, string? username, string passwordPath, string? password)
        {
            AddTooLongError(errors, usernamePath, username, AuthenticationTokenGetParameters.kMaxUsernameLength, kUsernameTooLongErrors);
            AddTooLongError(errors, passwordPath, password, AuthenticationTokenGetParameters.kMaxPasswordLength, kPasswordTooLongErrors);
        }

        private static void AddTooLongError(Dictionary<string, string[]> errors, string path, string? value, int maxLength, string[] messages)
        {
            if (value != null && value.Length > maxLength)
            {
                errors.Add(path, messages);
            }
        }

        /// <summary>
        /// Tells whether a refresh token is missing or longer than any token the middleware issues; such a token is
        /// refused before it is hashed or looked up.
        /// </summary>
        internal static bool IsMalformedRefreshToken(string? refreshToken)
        {
            return string.IsNullOrEmpty(refreshToken) || refreshToken.Length > SessionCheckParameters.kMaxRefreshTokenLength;
        }

        /// <summary>
        /// Answers a request that failed its validation with all errors found.
        /// </summary>
        /// <param name="errors">The errors, keyed by their request path.</param>
        /// <returns>A 400 listing the errors.</returns>
        private BadRequestObjectResult ValidationResult(Dictionary<string, string[]> errors)
        {
            return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
        }

        /// <summary>
        /// Answers a login refused by the login limits before any LDAP work.
        /// </summary>
        private ObjectResult ThrottledResult()
        {
            return CapacityResult(new LoginCapacityException(LoginCapacityException.kTooManyAttempts, StatusCodes.Status429TooManyRequests));
        }

        /// <summary>
        /// Answers a refused login with its status code, telling the client when to retry.
        /// </summary>
        private ObjectResult CapacityResult(LoginCapacityException exception)
        {
            if (HttpContext != null)
            {
                HttpContext.Response.Headers.RetryAfter = LoginThrottle.kRetryAfterSeconds.ToString();
            }
            return StatusCode(exception.StatusCode, exception.Message);
        }

        /// <summary>
        /// Answers a login that failed because the API could not be reached. Same reasoning as for refresh:
        /// an unreachable API is not a malformed request, and the transport error belongs in the log, not in
        /// the response body, where it would expose the internal API endpoint.
        /// </summary>
        /// <param name="exception">Exception that indicates the unreachable API.</param>
        /// <param name="userName">Login name of the failed attempt.</param>
        /// <param name="reportedClient">Client address the caller reported with the login; null if it reported none.</param>
        /// <returns>A retryable 503 without transport details.</returns>
        private ObjectResult ApiUnreachableLoginResult(Exception exception, string? userName, IPAddress? reportedClient = null)
        {
            Log.WriteError(kTokenGenerationLogCategory,
                $"Could not reach the API while logging in user \"{userName}\" from client {DescribeClient(reportedClient)}", exception);

            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                "The API could not be reached while logging in. Please retry.");
        }

        /// <summary>
        /// Answers a login that the directories refused for lack of capacity, and logs it with its client.
        /// </summary>
        /// <param name="exception">The refusal.</param>
        /// <param name="userName">Login name of the refused attempt.</param>
        /// <param name="reportedClient">Client address the caller reported with the login; null if it reported none.</param>
        /// <returns>The refusal with its status code and a retry hint.</returns>
        private ObjectResult LoginCapacityResult(LoginCapacityException exception, string? userName, IPAddress? reportedClient = null)
        {
            Log.WriteWarning(kLoginLogCategory,
                $"Login attempt for user \"{userName}\" from client {DescribeClient(reportedClient)} refused: {exception.Message}");
            return CapacityResult(exception);
        }

        /// <summary>
        /// Answers a failed login with its error, and logs it with its client.
        /// </summary>
        /// <param name="exception">The cause of the failure.</param>
        /// <param name="userName">Login name of the failed attempt.</param>
        /// <param name="reportedClient">Client address the caller reported with the login; null if it reported none.</param>
        /// <returns>A 400 carrying the error message.</returns>
        private BadRequestObjectResult LoginFailedResult(Exception exception, string? userName, IPAddress? reportedClient)
        {
            Log.WriteError(kTokenGenerationLogCategory,
                $"Error generating token for user \"{userName}\" from client {DescribeClient(reportedClient)}", exception);
            return BadRequest(exception.Message);
        }

        /// <summary>
        /// Authenticates a user by password and counts invalid credentials against the user's failure limit.
        /// </summary>
        private async Task<UiUser?> AuthenticateWithPasswordAsync(AuthManager authManager, UiUser? user, LoginAttempt attempt)
        {
            try
            {
                return await authManager.AuthenticateAndBuildUserAsync(user, validatePassword: true, cancellationToken: RequestAborted);
            }
            catch (AuthenticationException)
            {
                attempt.RecordFailure();
                throw;
            }
        }

        /// <summary>
        /// Generates a new access and refresh token pair for a user based on the provided authentication parameters.
        /// </summary>
        /// <remarks>This endpoint is typically used during user login to obtain tokens for subsequent
        /// authenticated requests. The refresh token is stored in the database as a hash for security purposes. Ensure
        /// that the credentials provided are valid to receive a token pair. &#xA;
        /// Options (optional): defaults to an empty object. &#xA;
        /// Options.ClientAddress (optional): see <see cref="AuthenticationTokenGetOptions.kClientAddressDescription"/>. The login is
        /// logged and limited per client address for it. An invalid value is refused for every caller.</remarks>
        /// <param name="parameters">The authentication parameters containing the user's credentials. Must include a valid username and password.
        /// Cannot be null.</param>
        /// <returns>An <see cref="ActionResult{TokenPair}"/> containing the generated access and refresh tokens if
        /// authentication is successful; otherwise, a bad request result with an error message.</returns>
        [HttpPost("GetTokenPair")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult<TokenPair>> GetTokenPair([FromBody] AuthenticationTokenGetParameters parameters)
        {
            Dictionary<string, string[]> errors = ValidateLogin(parameters, out IPAddress? reportedClient);
            if (errors.Count > 0)
            {
                return ValidationResult(errors);
            }

            try
            {
                UiUser? user = null;

                if (parameters != null)
                {
                    string? username = parameters.Username;
                    string? password = parameters.Password;

                    if (username != null && password != null)
                        user = new UiUser { Name = username, Password = password };
                }

                using LoginAttempt? attempt = BeginAttempt(user?.Name, reportedClient);
                if (attempt == null)
                {
                    return ThrottledResult();
                }

                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);

                UiUser? authenticatedUser = await AuthenticateWithPasswordAsync(authManager, user, attempt);

                // Creates access and refresh token and stores the refresh token hash in DB
                TokenPair tokenPair = await authManager.CreateTokenPair(authenticatedUser);
                WriteTokenPairAudit("IssueTokenPair", tokenPair, authenticatedUser, authenticatedUser == null
                    ? "Issued anonymous bootstrap token pair."
                    : $"Issued token pair after successful authentication from client {DescribeClient(reportedClient)}.");

                return Ok(tokenPair);
            }
            catch (LoginCapacityException ex)
            {
                return LoginCapacityResult(ex, parameters?.Username, reportedClient);
            }
            catch (Exception exception) when (ApiReachability.IndicatesUnreachableApi(exception))
            {
                return ApiUnreachableLoginResult(exception, parameters?.Username, reportedClient);
            }
            catch (Exception ex)
            {
                return LoginFailedResult(ex, parameters?.Username, reportedClient);
            }
        }

        /// <summary>
        /// Generates a new access and refresh token pair for a specified user, using administrator credentials for authorization.
        /// </summary>
        /// <remarks>This endpoint is restricted to users with the admin role. The administrator's
        /// credentials are validated before generating a token pair for the target user. The target user's password is
        /// not required for this operation. Supply options.targetLdapId when more than one LDAP
        /// connection contains the target; an ambiguous target is rejected.</remarks>
        /// <param name="parameters">The parameters containing administrator credentials and the target user's information. Must include valid
        /// admin username and password, as well as the target user's name or distinguished name.</param>
        /// <returns>An <see cref="ActionResult{TokenPair}"/> containing the generated token pair for the target user if the
        /// operation succeeds; otherwise, a bad request result with an error message.</returns>
        /// <exception cref="AuthenticationException">Thrown if the provided administrator credentials do not correspond to a user with the admin role.</exception>
        [HttpPost("GetTokenPairForUser")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult<TokenPair>> GetTokenPairForUser([FromBody] AuthenticationTokenGetForUserParameters parameters)
        {
            if (parameters == null)
            {
                return BadRequest(kLoginParametersRequired);
            }
            Dictionary<string, string[]> errors = ValidateLoginForUser(parameters);
            if (errors.Count > 0)
            {
                return ValidationResult(errors);
            }

            try
            {
                using LoginAttempt? attempt = BeginAttempt(parameters.AdminUsername);
                if (attempt == null)
                {
                    return ThrottledResult();
                }

                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);
                UiUser adminUser = new() { Name = parameters.AdminUsername, Password = parameters.AdminPassword };

                UiUser authenticatedAdminUser = await AuthenticateWithPasswordAsync(authManager, adminUser, attempt)
                    ?? throw new AuthenticationException("Provided admin credentials are invalid.");

                if (!authenticatedAdminUser.Roles.Contains(Roles.Admin))
                {
                    throw new AuthenticationException("Provided credentials do not belong to a user with role admin.");
                }

                UiUser targetUser = AuthDirectoryBinding.BuildDelegatedTargetUser(parameters);

                UiUser authenticatedTargetUser = await authManager.AuthenticateAndBuildUserAsync(targetUser, validatePassword: false, cancellationToken: RequestAborted)
                    ?? throw new AuthenticationException("Provided target user credentials are invalid.");

                // Delegated tokens are not refreshable: withholding the refresh token prevents an admin-issued
                // short-lived delegated session from being rotated into a normal full-lifetime user session (#4654).
                TokenPair tokenPair = await authManager.CreateTokenPair(authenticatedTargetUser, issueRefreshToken: false);

                WriteTokenPairAudit("IssueDelegatedTokenPair", tokenPair, authenticatedAdminUser, $"Issued delegated token pair for target user \"{authenticatedTargetUser.Name}\".");

                return Ok(tokenPair);
            }
            catch (LoginCapacityException e)
            {
                return LoginCapacityResult(e, parameters.AdminUsername);
            }
            catch (Exception e) when (ApiReachability.IndicatesUnreachableApi(e))
            {
                return ApiUnreachableLoginResult(e, parameters.AdminUsername);
            }
            catch (Exception e)
            {
                return LoginFailedResult(e, parameters.AdminUsername, null);
            }
        }

        /// <summary>
        /// Generates an authentication token (jwt) given valid credentials.  
        /// </summary>
        /// <remarks>
        /// Deprecated: This endpoint will be dropped in the next major release. Use /api/AuthenticationToken/GetTokenPair instead.
        ///
        /// Username (required)&#xA;
        /// Password (required)&#xA;
        /// Options.ClientAddress (optional): see <see cref="AuthenticationTokenGetOptions.kClientAddressDescription"/>.
        /// </remarks>
        /// <param name="parameters">Credentials</param>
        /// <returns>Jwt, if credentials are vaild.</returns>
        [HttpPost("Get")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult<string>> GetAsync([FromBody] AuthenticationTokenGetParameters parameters)
        {
            Dictionary<string, string[]> errors = ValidateLogin(parameters, out IPAddress? reportedClient);
            if (errors.Count > 0)
            {
                return ValidationResult(errors);
            }

            try
            {
                UiUser? user = null;

                if (parameters != null)
                {
                    string? username = parameters.Username;
                    string? password = parameters.Password;

                    // Create User from given parameters / If user does not provide login data => anonymous login
                    if (username != null && password != null)
                        user = new UiUser { Name = username, Password = password };
                }

                using LoginAttempt? attempt = BeginAttempt(user?.Name, reportedClient);
                if (attempt == null)
                {
                    return ThrottledResult();
                }

                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);

                UiUser? authenticatedUser = await AuthenticateWithPasswordAsync(authManager, user, attempt);

                TimeSpan accessLifetime = authenticatedUser == null ? tokenLifetimeProvider.GetAnonymousTokenLifetime() : await tokenLifetimeProvider.GetUserAccessTokenLifetimeAsync(apiConnection);

                string jwt = jwtWriter.CreateJWT(authenticatedUser, accessLifetime);

                WriteJwtAudit("IssueAccessToken", jwt, authenticatedUser, authenticatedUser == null
                    ? "Issued anonymous bootstrap access token."
                    : $"Issued access token after successful authentication from client {DescribeClient(reportedClient)}.");

                return Ok(jwt);
            }
            catch (LoginCapacityException e)
            {
                return LoginCapacityResult(e, parameters?.Username, reportedClient);
            }
            catch (Exception e) when (ApiReachability.IndicatesUnreachableApi(e))
            {
                return ApiUnreachableLoginResult(e, parameters?.Username, reportedClient);
            }
            catch (Exception e)
            {
                return LoginFailedResult(e, parameters?.Username, reportedClient);
            }
        }

        /// <summary>
        /// Generates an authentication token (jwt) for the specified user given valid admin credentials.
        /// </summary>
        /// <remarks>
        /// AdminUsername (required) - Example: "admin" &#xA;
        /// AdminPassword (required) - Example: "password" &#xA;
        /// TargetUserDn OR TargetUserName (required) - Example: "uid=demo_user,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal" OR "demo_user" 
        /// Options.TargetLdapId (optional) - positive LDAP connection ID; required when the target matches multiple directories.
        /// </remarks>
        /// <param name="parameters">Admin credentials and target user identity.</param>
        /// <returns>User jwt, if credentials are valid.</returns>
        [HttpPost("GetForUser")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult<string>> GetAsyncForUser([FromBody] AuthenticationTokenGetForUserParameters parameters)
        {
            if (parameters == null)
            {
                return BadRequest(kLoginParametersRequired);
            }
            Dictionary<string, string[]> errors = ValidateLoginForUser(parameters);
            if (errors.Count > 0)
            {
                return ValidationResult(errors);
            }

            try
            {
                string adminUsername = parameters.AdminUsername;
                string adminPassword = parameters.AdminPassword;
                using LoginAttempt? attempt = BeginAttempt(adminUsername);
                if (attempt == null)
                {
                    return ThrottledResult();
                }
                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);
                UiUser adminUser = new() { Name = adminUsername, Password = adminPassword };
                // Check if admin valids are valid
                try
                {
                    UiUser authenticatedAdminUser = await AuthenticateWithPasswordAsync(authManager, adminUser, attempt)
                        ?? throw new AuthenticationException("Provided admin credentials are invalid.");
                    if (!authenticatedAdminUser.Roles.Contains(Roles.Admin))
                    {
                        throw new AuthenticationException("Provided credentials do not belong to a user with role admin.");
                    }
                    adminUser = authenticatedAdminUser;
                }
                // An unreachable API is no credential problem, so it must not be re-wrapped as one.
                catch (Exception e) when (e is not LoginCapacityException && !ApiReachability.IndicatesUnreachableApi(e))
                {
                    throw new AuthenticationException("Error while validating admin credentials: " + e.Message);
                }
                // Check if username is valid and generate jwt
                try
                {
                    UiUser targetUser = AuthDirectoryBinding.BuildDelegatedTargetUser(parameters);
                    UiUser authenticatedTargetUser = await authManager.AuthenticateAndBuildUserAsync(targetUser, validatePassword: false, cancellationToken: RequestAborted)
                        ?? throw new AuthenticationException("Provided target user credentials are invalid.");

                    TimeSpan configuredLifetime = await tokenLifetimeProvider.GetUserAccessTokenLifetimeAsync(apiConnection);
                    string jwt = jwtWriter.CreateJWT(authenticatedTargetUser, configuredLifetime);

                    WriteJwtAudit("IssueDelegatedAccessToken", jwt, adminUser,
                        $"Issued delegated access token for target user \"{authenticatedTargetUser.Name}\".");

                    return Ok(jwt);
                }
                catch (Exception e) when (e is not LoginCapacityException && !ApiReachability.IndicatesUnreachableApi(e))
                {
                    throw new AuthenticationException("Error while validating user credentials (user name): " + e.Message);
                }
            }
            catch (LoginCapacityException e)
            {
                return LoginCapacityResult(e, parameters.AdminUsername);
            }
            catch (Exception e) when (ApiReachability.IndicatesUnreachableApi(e))
            {
                return ApiUnreachableLoginResult(e, parameters.AdminUsername);
            }
            catch (Exception e)
            {
                return LoginFailedResult(e, parameters.AdminUsername, null);
            }
        }

        /// <summary>
        /// Refreshes an access token using a valid refresh token.
        /// </summary>
        /// <param name="request">Refresh token request</param>
        /// <returns>New token pair if refresh token is valid</returns>
        [HttpPost("Refresh")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult<TokenPair>> RefreshToken([FromBody] RefreshTokenRequest request)
        {
            CancellationToken requestAborted = RequestAborted;
            try
            {
                if (IsMalformedRefreshToken(request.RefreshToken))
                {
                    return BadRequest(kRefreshTokenMalformed);
                }

                using IDisposable? refreshTokenLock = await RefreshTokenLockRegistry.TryAcquireAsync(
                    AuthManager.GenerateTokenHash(request.RefreshToken), kRefreshLockTimeout, requestAborted);
                if (refreshTokenLock == null)
                {
                    // Another request with this token has been running for too long, or too many
                    // requests use the lock already; this one has not touched the token, so a retry is safe.
                    Log.WriteWarning(kRefreshLogCategory, $"Could not take the lock of the refresh token within {kRefreshLockTimeout.TotalSeconds} s " +
                        "or too many concurrent refreshes are pending.");
                    if (HttpContext != null)
                    {
                        HttpContext.Response.Headers.RetryAfter = LoginThrottle.kRetryAfterSeconds.ToString();
                    }
                    return StatusCode(StatusCodes.Status503ServiceUnavailable,
                        "Another refresh with this token is still in progress. Please retry.");
                }

                return await RefreshTokenCore(request.RefreshToken);
            }
            catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
            {
                // The caller disconnected while waiting; nobody is left to read an answer.
                return StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception ex)
            {
                Log.WriteError(kRefreshLogCategory, "Failed to refresh token", ex);
                return BadRequest("The refresh could not be completed.");
            }
        }

        /// <summary>
        /// Validates the refresh token, rebuilds its user and rotates the token pair.
        /// Must only run while the caller holds the lock of this token.
        /// </summary>
        /// <param name="refreshToken">Raw refresh token supplied by the caller.</param>
        /// <returns>
        /// The new token pair, 401 if the token is invalid or already consumed, or 503 if
        /// the API could not be reached before the token was consumed.
        /// </returns>
        private async Task<ActionResult<TokenPair>> RefreshTokenCore(string refreshToken)
        {
            // Track the consuming call separately from confirmed consumption because a
            // connection failure during the mutation cannot reveal whether it committed.
            RefreshTokenConsumptionState consumptionState = RefreshTokenConsumptionState.NotAttempted;

            // Captured as soon as the user is known so that the audit trail can name whose
            // session ended even when the failure happens later, outside the scope the user
            // is declared in.
            string auditIdentity = "";

            // Owner of the token, known once it is validated, so that a disabled account can end all of its sessions.
            int tokenUserId = 0;

            try
            {
                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);

                // Validate refresh token
                RefreshTokenInfo? tokenInfo = await authManager.ValidateRefreshToken(refreshToken);

                if (tokenInfo == null)
                {
                    int? reusedTokenUserId = await authManager.EndSessionOnReuse(refreshToken);
                    if (reusedTokenUserId != null)
                    {
                        WriteAudit(nameof(RefreshToken), $"Refresh token of local user id {reusedTokenUserId} was presented again after its rotation; "
                            + "the session of the token was ended.");
                    }
                    return Unauthorized("Invalid or expired refresh token");
                }
                tokenUserId = tokenInfo.UserId;

                // refreshing must not extend a session beyond its maximum lifetime counted from the login
                if (await authManager.GetSessionEnd(tokenInfo.SessionStart) <= DateTime.UtcNow)
                {
                    await authManager.RevokeRefreshToken(refreshToken);
                    WriteAudit(nameof(RefreshToken), $"Refresh refused for local user id {tokenUserId}: the session started at {tokenInfo.SessionStart:u} has reached its maximum lifetime.");
                    return Unauthorized(kSessionExpiredMessage);
                }

                UiUser[] users = await apiConnection.SendQueryAsync<UiUser[]>(AuthQueries.getUserByDbId, new { userId = tokenInfo.UserId });
                UiUser? storedUser = users.FirstOrDefault();

                if (storedUser == null)
                {
                    return Unauthorized("User not found");
                }

                UiUser? user = await authManager.AuthenticateAndBuildUserAsync(storedUser, validatePassword: false, updateLoginState: false, cancellationToken: RequestAborted);

                if (user == null)
                {
                    return Unauthorized("User could not be reconstructed for refresh");
                }

                auditIdentity = $"User \"{user.Name}\" with DN: \"{user.Dn}\"";

                // Consume the old refresh token exactly once before minting a new pair.
                consumptionState = RefreshTokenConsumptionState.MayBeConsumed;
                int revokedTokens = await authManager.RotateRefreshToken(refreshToken);

                if (revokedTokens != 1)
                {
                    WriteAudit(nameof(RefreshToken), $"Refresh token for {auditIdentity} was already consumed or revoked.");

                    return Unauthorized("Invalid or expired refresh token");
                }

                consumptionState = RefreshTokenConsumptionState.Consumed;

                TokenPair newTokens = await authManager.CreateTokenPair(user, sessionStartedAt: tokenInfo.SessionStart);

                WriteAudit(nameof(RefreshToken), $"Successfully rotated auth tokens for {auditIdentity}.");

                return Ok(newTokens);
            }
            catch (Exception exception) when (ApiReachability.IndicatesUnreachableApi(exception))
            {
                return UnreachableApiRefreshResult(exception, consumptionState, auditIdentity);
            }
            catch (LoginCapacityException exception)
            {
                // Raised while rebuilding the user, before the refresh token is consumed, so the client keeps a
                // token that still works and must be told to retry rather than to log in again.
                return CapacityResult(new LoginCapacityException(exception.Message, StatusCodes.Status503ServiceUnavailable));
            }
            catch (AccountDisabledException exception)
            {
                // The directory disabled, locked or expired the account: no session of the user may continue.
                WriteAudit(nameof(RefreshToken), $"Refresh refused for local user id {tokenUserId}: {exception.Message}");
                await new UserSessionRevocation(apiConnection, ldaps).RevokeSessionsOfUser(tokenUserId, $"Account of local user id {tokenUserId} is no longer usable");
                return Unauthorized(exception.Message);
            }
            catch (AuthenticationException exception)
            {
                // The stored user could not be authenticated again in its directory, e.g. because its dn now names
                // another directory entry. The session has ended, so the client has to log in again.
                WriteAudit(nameof(RefreshToken), $"Refresh refused for {(auditIdentity == "" ? "a stored user" : auditIdentity)}: {exception.Message}");
                return Unauthorized(exception.Message);
            }
            catch (Exception ex)
            {
                Log.WriteError(kRefreshLogCategory, "Failed to refresh token", ex);
                return BadRequest("The refresh could not be completed.");
            }
        }

        /// <summary>
        /// Answers a refresh that failed because the API could not be reached.
        /// </summary>
        /// <param name="exception">The failure that indicates the unreachable API.</param>
        /// <param name="consumptionState">How far the consumption of the refresh token got.</param>
        /// <param name="auditIdentity">The user of the token for the audit trail, empty if not known yet.</param>
        /// <returns>401 if the token was consumed, otherwise 503 inviting a retry.</returns>
        private ObjectResult UnreachableApiRefreshResult(Exception exception, RefreshTokenConsumptionState consumptionState, string auditIdentity)
        {
            // The API could not be reached, which is not the caller's fault: answering
            // 400 tells a client its request was malformed and must not be repeated,
            // while the truthful answer is that this attempt could not be completed.
            // Whether it may be repeated depends on how far it got, so say which.
            Log.WriteError(kRefreshLogCategory, "Could not reach the API while refreshing a token", exception);

            if (consumptionState == RefreshTokenConsumptionState.Consumed)
            {
                // Audited like every other terminal outcome of this endpoint: a token
                // was spent and a session ended, which is exactly what the trail is for.
                WriteAudit(nameof(RefreshToken), $"Refresh token for {auditIdentity} was consumed, but no new token pair could be issued because the API could not be reached.");

                // The token is spent, so it genuinely is invalid now, and 401 is both the
                // truthful answer and the one a client can act on: a 503 here reads as
                // retryable, so the client would hold on to a token that cannot work and
                // reach the login one refresh cycle later than it needs to.
                return Unauthorized("The refresh token was consumed, but the API could not be reached to issue a new token pair. Please log in again.");
            }

            if (consumptionState == RefreshTokenConsumptionState.MayBeConsumed)
            {
                WriteAudit(nameof(RefreshToken), $"Refresh token for {auditIdentity} may have been consumed because the API became unreachable during the operation.");
            }

            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                "The API could not be reached while refreshing the token. Please retry.");
        }

        /// <summary>
        /// Revokes a refresh token, preventing it from being used for future token refreshes.
        /// </summary>
        /// <param name="request">The request containing the refresh token to revoke.</param>
        /// <returns>
        /// An <see cref="ActionResult"/> indicating success if the token is revoked;
        /// otherwise, a bad request or unauthorized result with an error message.
        /// </returns>
        [HttpPost("Revoke")]
        [EnableRateLimiting(ApiRateLimiting.kAnonymousClientPolicy)]
        public async Task<ActionResult> RevokeToken([FromBody] RefreshTokenRequest request)
        {
            try
            {
                if (IsMalformedRefreshToken(request.RefreshToken))
                {
                    return BadRequest(kRefreshTokenMalformed);
                }

                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);

                RefreshTokenInfo? tokenInfo = await authManager.ValidateRefreshToken(request.RefreshToken);

                if (tokenInfo == null)
                {
                    return Unauthorized("Invalid or expired refresh token");
                }

                UiUser? auditUser = null;

                UiUser[] revokeUsers = await apiConnection.SendQueryAsync<UiUser[]>(AuthQueries.getUserByDbId, new { userId = tokenInfo.UserId });
                auditUser = revokeUsers.FirstOrDefault() ?? new UiUser()
                {
                    Name = tokenInfo.UserId.ToString(),
                    Dn = ""
                };

                int revokedTokens;
                try
                {
                    revokedTokens = await authManager.RevokeRefreshToken(request.RefreshToken);
                }
                catch (Exception exception) when (ApiReachability.IndicatesUnreachableApi(exception))
                {
                    Log.WriteError(kRevokeLogCategory, "Could not reach the API while revoking a refresh token", exception);
                    WriteAudit(nameof(RevokeToken), $"Refresh token for User \"{auditUser.Name}\" with DN: \"{auditUser.Dn}\" may have been revoked because the API became unreachable during the operation.");

                    return StatusCode(StatusCodes.Status503ServiceUnavailable,
                        "The API could not be reached while revoking the token. Please retry.");
                }

                if (revokedTokens != 1)
                {
                    WriteAudit(nameof(RevokeToken), $"Refresh token for User \"{auditUser.Name}\" with DN: \"{auditUser.Dn}\" was already consumed or revoked.");

                    return Unauthorized("Invalid or expired refresh token");
                }

                WriteAudit(nameof(RevokeToken), $"Revoked auth tokens for User \"{auditUser.Name}\" with DN: \"{auditUser.Dn}\".");

                return Ok();
            }
            catch (Exception exception) when (ApiReachability.IndicatesUnreachableApi(exception))
            {
                Log.WriteError(kRevokeLogCategory, "Could not reach the API while revoking a refresh token", exception);

                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    "The API could not be reached while revoking the token. Please retry.");
            }
            catch (Exception ex)
            {
                Log.WriteError(kRevokeLogCategory, "Failed to revoke token", ex);
                return BadRequest("The revocation could not be completed.");
            }
        }

        /// <summary>
        /// Checks whether the session of the calling user is still live, i.e. whether the given refresh token belongs
        /// to the caller and has neither expired nor been revoked. Sessions are revoked when the permissions of their
        /// user are reduced or the user is deleted, and the UI ends a session as soon as this check reports it ended.
        /// </summary>
        /// <remarks>
        /// RefreshToken (required): refresh token of the session, see <see cref="SessionCheckParameters.kRefreshTokenDescription"/>. &#xA;
        /// Options (optional): defaults to an empty object. &#xA;
        /// Only interactive users may call it, so that every call counts against the per-user rate limit.
        /// </remarks>
        /// <param name="parameters">Refresh token of the session.</param>
        /// <returns>True if the session is live, false if it has ended.</returns>
        /// <response code="400">The refresh token is missing or too long.</response>
        /// <response code="403">The caller is not an interactive user.</response>
        /// <response code="503">The API could not be reached; the check may be repeated.</response>
        [HttpPost("CheckSession")]
        [Authorize]
        [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<bool>> CheckSession([FromBody] SessionCheckParameters parameters)
        {
            // callers without a user identity are exempt from the per-user rate limit, so they are refused before any work
            if (ApiRateLimiting.GetPartitionKey(User) == null)
            {
                return Forbid();
            }

            Dictionary<string, string[]> errors = ValidateSessionCheck(parameters);
            if (errors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
            }

            try
            {
                AuthManager authManager = new(jwtWriter, ldaps, apiConnection, tokenLifetimeProvider);
                RefreshTokenInfo? tokenInfo = await authManager.ValidateRefreshToken(parameters.RefreshToken);

                // a token of another user does not prove a session of the caller
                bool sessionLive = tokenInfo != null && int.TryParse(User.FindFirst("x-hasura-user-id")?.Value, out int callerUserId)
                    && tokenInfo.UserId == callerUserId;
                return Ok(sessionLive);
            }
            catch (Exception exception) when (ApiReachability.IndicatesUnreachableApi(exception))
            {
                Log.WriteError(kSessionCheckLogCategory, "Could not reach the API while checking a session", exception);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, "The API could not be reached while checking the session. Please retry.");
            }
            catch (Exception exception)
            {
                Log.WriteError(kSessionCheckLogCategory, "Failed to check session", exception);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, "The session could not be checked. Please retry.");
            }
        }

        /// <summary>
        /// Validates a session check request and returns all errors found, keyed by their request path.
        /// </summary>
        /// <param name="parameters">The request.</param>
        /// <returns>The errors; empty if the request is valid.</returns>
        internal static Dictionary<string, string[]> ValidateSessionCheck(SessionCheckParameters? parameters)
        {
            Dictionary<string, string[]> errors = [];
            string refreshToken = parameters?.RefreshToken ?? "";
            if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > SessionCheckParameters.kMaxRefreshTokenLength)
            {
                errors.Add("refreshToken", kRefreshTokenErrors);
            }
            return errors;
        }

#if DEBUG
        /// <summary>
        ///  Tests the Auth from API docs. If this returns unauthorized then check JWT token in API docs and try again.
        /// </summary>
        /// <returns></returns>
        [Authorize]
        [HttpGet("TestAuth")]
        public async Task<ActionResult> TestAuth()
        {
            return Ok();
        }
#endif
        /// <summary>
        /// Reads a JWT without validating it so audit logging can extract metadata such as jti and expiry.
        /// </summary>
        /// <param name="jwt">JWT to inspect.</param>
        /// <returns>Parsed JWT.</returns>
        private static JwtSecurityToken ReadJwt(string jwt)
        {
            return new JwtSecurityTokenHandler().ReadJwtToken(jwt);
        }

        /// <summary>
        /// Builds the audit text for an issued access and optional refresh token pair.
        /// </summary>
        /// <param name="tokenPair">Issued token pair.</param>
        /// <param name="actionText">Human-readable action prefix.</param>
        /// <returns>Audit message text containing jti and expiry information.</returns>
        private static string BuildTokenPairAuditText(TokenPair tokenPair, string actionText)
        {
            JwtSecurityToken accessToken = ReadJwt(tokenPair.AccessToken);
            string auditText = $"{actionText} access_jti={accessToken.Id}, access_expires={accessToken.ValidTo.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz}";
            if (tokenPair.RefreshTokenExpires != DateTime.MinValue)
            {
                auditText += $", refresh_expires={tokenPair.RefreshTokenExpires.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz}";
            }

            return auditText;
        }

        /// <summary>
        /// Writes an audit entry for an issued access and optional refresh token pair.
        /// </summary>
        /// <param name="title">Audit title.</param>
        /// <param name="tokenPair">Issued token pair.</param>
        /// <param name="actingUser">User that triggered the issuance, if available.</param>
        /// <param name="actionText">Human-readable action prefix.</param>
        private static void WriteTokenPairAudit(string title, TokenPair tokenPair, UiUser? actingUser, string actionText)
        {
            WriteAudit(title, BuildTokenPairAuditText(tokenPair, actionText), actingUser);
        }

        /// <summary>
        /// Builds the audit text for an issued access token.
        /// </summary>
        /// <param name="jwt">Issued JWT.</param>
        /// <param name="actionText">Human-readable action prefix.</param>
        /// <returns>Audit message text containing jti and expiry information.</returns>
        private static string BuildJwtAuditText(string jwt, string actionText)
        {
            JwtSecurityToken accessToken = ReadJwt(jwt);
            return $"{actionText} access_jti={accessToken.Id}, access_expires={accessToken.ValidTo.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz}";
        }

        /// <summary>
        /// Writes an audit entry for an issued access token.
        /// </summary>
        /// <param name="title">Audit title.</param>
        /// <param name="jwt">Issued JWT.</param>
        /// <param name="actingUser">User that triggered the issuance, if available.</param>
        /// <param name="actionText">Human-readable action prefix.</param>
        private static void WriteJwtAudit(string title, string jwt, UiUser? actingUser, string actionText)
        {
            WriteAudit(title, BuildJwtAuditText(jwt, actionText), actingUser);
        }

        /// <summary>
        /// Writes an audit entry either with actor identity data or anonymously when no actor is available.
        /// </summary>
        /// <param name="title">Audit title.</param>
        /// <param name="text">Audit text.</param>
        /// <param name="actingUser">User that triggered the action, if available.</param>
        private static void WriteAudit(string title, string text, UiUser? actingUser = null)
        {
            if (actingUser != null)
            {
                Log.WriteAudit(title, text, actingUser.Name, actingUser.Dn);
            }
            else
            {
                Log.WriteAudit(title, text);
            }
        }
    }
}
