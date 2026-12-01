using FWO.Data.Middleware;
using FWO.Middleware.Client;
using RestSharp;
using System.Net;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Mock implementation of MiddlewareClient for testing purposes
    /// </summary>
    public class MockMiddlewareClient : MiddlewareClient
    {
        public TokenPair? NextRefreshTokenResponse { get; set; }
        public bool ShouldRefreshSucceed { get; set; } = true;
        /// <summary>
        /// Status the middleware answers a failed refresh with. Unauthorized is its verdict
        /// on the token; a 5xx says it could not carry the request out, which the caller has
        /// to treat differently because it says nothing about the token.
        /// </summary>
        public HttpStatusCode RefreshFailureStatusCode { get; set; } = HttpStatusCode.Unauthorized;
        /// <summary>
        /// When set, the refresh call gets no HTTP answer at all, as if the middleware could
        /// not be reached.
        /// </summary>
        public bool SimulateRefreshTransportFailure { get; set; }
        public bool ReturnRefreshData { get; set; } = true;
        public bool ShouldRevokeSucceed { get; set; } = true;
        public int RefreshTokenCallCount { get; private set; }
        public int RevokeRefreshTokenCallCount { get; private set; }
        public int ChangePasswordCallCount { get; private set; }
        public RestResponse<TokenPair> AuthenticateUserResponse { get; set; } = new(new RestRequest())
        {
            StatusCode = HttpStatusCode.BadRequest,
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = false
        };
        public Exception? AuthenticateUserException { get; set; }
        public int AuthenticateUserCallCount { get; private set; }
        public RestResponse<ComplianceCheckStartResult> StartComplianceCheckResponse { get; set; } =
            new(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        public RestResponse<ComplianceCheckJobStatus> ComplianceCheckStatusResponse { get; set; } =
            new(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        public Exception? StartComplianceCheckException { get; set; }
        public Exception? ComplianceCheckStatusException { get; set; }
        public int StartComplianceCheckCallCount { get; private set; }
        public int ComplianceCheckStatusCallCount { get; private set; }
        public RestResponse<List<RoleGetReturnParameters>> GetAllRolesResponse { get; set; } =
            new(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                Data = [],
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        public RefreshTokenRequest? LastRefreshRequest { get; private set; }
        public RefreshTokenRequest? LastRevokeRequest { get; private set; }
        public UserChangePasswordParameters? LastChangePasswordRequest { get; private set; }
        public Exception? ChangePasswordException { get; set; }
        public RestResponse<string> ChangePasswordResponse { get; set; } = new(new RestRequest())
        {
            StatusCode = HttpStatusCode.OK,
            Data = "",
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = true
        };

        /// <summary>
        /// Answer of the session check; by default the session is live.
        /// </summary>
        public RestResponse<bool> SessionCheckResponse { get; set; } = CreateSessionCheckResponse(HttpStatusCode.OK, "true");
        public Exception? SessionCheckException { get; set; }
        public int CheckSessionCallCount { get; private set; }
        public SessionCheckParameters? LastSessionCheckRequest { get; private set; }

        /// <summary>
        /// Roles of the internal LDAP the role query answers with, the data of <see cref="GetAllRolesResponse"/>; none by
        /// default, as an LDAP without roles.
        /// </summary>
        public List<RoleGetReturnParameters> AllRoles
        {
            get => GetAllRolesResponse.Data ?? [];
            set => GetAllRolesResponse.Data = value;
        }

        /// <summary>
        /// Thrown by the role query when set, as if its answer could not be read.
        /// </summary>
        public Exception? GetAllRolesException { get; set; }

        /// <summary>
        /// Builds an answer of the session check that arrived with the given status and content.
        /// </summary>
        public static RestResponse<bool> CreateSessionCheckResponse(HttpStatusCode statusCode, string? content)
        {
            return new RestResponse<bool>(new RestRequest())
            {
                StatusCode = statusCode,
                Content = content,
                Data = content == "true",
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = statusCode == HttpStatusCode.OK
            };
        }

        public MockMiddlewareClient() : base("http://localhost/")
        {
        }

        public override async Task<RestResponse<TokenPair>> RefreshToken(RefreshTokenRequest parameters)
        {
            RefreshTokenCallCount++;
            LastRefreshRequest = parameters;

            await Task.CompletedTask;

            RestRequest request = new();

            if (ShouldRefreshSucceed && NextRefreshTokenResponse != null)
            {
                RestResponse<TokenPair> response = new(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    Data = ReturnRefreshData ? NextRefreshTokenResponse : null,
                    ResponseStatus = ResponseStatus.Completed,
                    Content = System.Text.Json.JsonSerializer.Serialize(NextRefreshTokenResponse),
                    IsSuccessStatusCode = true
                };
                return response;
            }

            if (SimulateRefreshTransportFailure)
            {
                // No HTTP answer arrived, so there is no status code to report.
                return new RestResponse<TokenPair>(request)
                {
                    ErrorMessage = "The middleware could not be reached",
                    ResponseStatus = ResponseStatus.Error,
                    IsSuccessStatusCode = false
                };
            }

            // An answer did arrive, which is what ResponseStatus.Completed means; whether it
            // settles the session is decided by its status code.
            RestResponse<TokenPair> failResponse = new(request)
            {
                StatusCode = RefreshFailureStatusCode,
                ErrorMessage = "Refresh token failed",
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = false
            };
            return failResponse;
        }

        public override async Task<RestResponse<string>> ChangePassword(UserChangePasswordParameters parameters)
        {
            ChangePasswordCallCount++;
            LastChangePasswordRequest = parameters;

            await Task.CompletedTask;

            if (ChangePasswordException != null)
            {
                throw ChangePasswordException;
            }

            return ChangePasswordResponse;
        }

        public override async Task<RestResponse<TokenPair>> AuthenticateUser(AuthenticationTokenGetParameters parameters)
        {
            AuthenticateUserCallCount++;
            await Task.CompletedTask;

            if (AuthenticateUserException != null)
            {
                throw AuthenticateUserException;
            }

            return AuthenticateUserResponse;
        }

        public override async Task<RestResponse<ComplianceCheckStartResult>> StartComplianceCheck()
        {
            StartComplianceCheckCallCount++;
            await Task.CompletedTask;
            if (StartComplianceCheckException != null)
            {
                throw StartComplianceCheckException;
            }
            return StartComplianceCheckResponse;
        }

        public override async Task<RestResponse<ComplianceCheckJobStatus>> GetComplianceCheckStatus(string jobId)
        {
            ComplianceCheckStatusCallCount++;
            await Task.CompletedTask;
            if (ComplianceCheckStatusException != null)
            {
                throw ComplianceCheckStatusException;
            }
            return ComplianceCheckStatusResponse;
        }

        /// <summary>
        /// Answers the role query with <see cref="GetAllRolesResponse"/> (see also <see cref="AllRoles"/>), or throws
        /// <see cref="GetAllRolesException"/>.
        /// </summary>
        public override async Task<RestResponse<List<RoleGetReturnParameters>>> GetAllRoles()
        {
            await Task.CompletedTask;
            if (GetAllRolesException != null)
            {
                throw GetAllRolesException;
            }
            return GetAllRolesResponse;
        }

        public override async Task<RestResponse> RevokeRefreshToken(RefreshTokenRequest parameters)
        {
            RevokeRefreshTokenCallCount++;
            LastRevokeRequest = parameters;

            await Task.CompletedTask;

            RestRequest request = new();

            if (ShouldRevokeSucceed)
            {
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = true
                };
            }

            return new RestResponse(request)
            {
                StatusCode = HttpStatusCode.BadRequest,
                ErrorMessage = "Revoke token failed",
                ResponseStatus = ResponseStatus.Error,
                IsSuccessStatusCode = false
            };
        }

        public override async Task<RestResponse<bool>> CheckSession(SessionCheckParameters parameters)
        {
            CheckSessionCallCount++;
            LastSessionCheckRequest = parameters;

            await Task.CompletedTask;

            if (SessionCheckException != null)
            {
                throw SessionCheckException;
            }

            return SessionCheckResponse;
        }

        /// <summary>
        /// Creates the answer entry of a role of the internal LDAP, named by its distinguished name.
        /// </summary>
        /// <param name="roleName">Name of the role</param>
        public static RoleGetReturnParameters CreateLdapRole(string roleName)
        {
            return new RoleGetReturnParameters { Role = $"cn={roleName},ou=roles,dc=fworch,dc=internal" };
        }

        public void Reset()
        {
            RefreshTokenCallCount = 0;
            RevokeRefreshTokenCallCount = 0;
            ChangePasswordCallCount = 0;
            AuthenticateUserCallCount = 0;
            StartComplianceCheckCallCount = 0;
            ComplianceCheckStatusCallCount = 0;
            LastRefreshRequest = null;
            LastRevokeRequest = null;
            LastChangePasswordRequest = null;
            ChangePasswordException = null;
            AuthenticateUserException = null;
            StartComplianceCheckException = null;
            ComplianceCheckStatusException = null;
            NextRefreshTokenResponse = null;
            ShouldRefreshSucceed = true;
            RefreshFailureStatusCode = HttpStatusCode.Unauthorized;
            SimulateRefreshTransportFailure = false;
            ReturnRefreshData = true;
            ShouldRevokeSucceed = true;
            ChangePasswordResponse = new(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                Data = "",
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        }
    }
}
