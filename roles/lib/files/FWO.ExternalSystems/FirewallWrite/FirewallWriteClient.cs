using FWO.Api.Client;
using FWO.Basics.Exceptions;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Encryption;
using FWO.Logging;
using RestSharp;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// REST session with one firewall management for the firewall write library. Vendor clients add login and logout,
    /// authentication, the evaluation of responses and the runtime placeholders that need data read from the firewall.
    /// Every failed call is classified into a vendor-independent <see cref="FirewallWriteError"/>: first the transport
    /// (no answer), then the vendor's own error code (<see cref="ClassifyVendorError"/>), then the HTTP status.
    /// </summary>
    public abstract class FirewallWriteClient : RestApiClient
    {
        private const string kLogCategory = "Firewall Write";
        private const int kDefaultHttpsPort = 443;

        /// <summary>Start of the message of a create call that counts as successful because the object is already present as requested.</summary>
        public const string kAlreadyPresentNote = "Already present as requested.";

        /// <summary>Start of the message of a delete call that counts as successful because the rule is already deleted.</summary>
        public const string kAlreadyDeletedNote = "Already deleted.";

        protected Management Management { get; }

        /// <summary>Creates a client for a management.</summary>
        /// <param name="baseUrl">Base url of the vendor API.</param>
        /// <param name="management">Management with export credentials.</param>
        /// <param name="checkCertificates">False accepts any server certificate.</param>
        /// <param name="responseTimeout">Seconds a call may take before it fails as unreachable; null keeps the default.</param>
        protected FirewallWriteClient(string baseUrl, Management management, bool checkCertificates, int? responseTimeout = null)
            : base(baseUrl, responseTimeout, checkCertificates)
        {
            Management = management;
        }

        /// <summary>Opens the session, if the vendor API needs one.</summary>
        public abstract Task Login();

        /// <summary>
        /// Checks the calls of a task against the firewall before the first one is sent, so that a call the firewall cannot
        /// apply fails the task without partial writes. Checks nothing by default.
        /// </summary>
        public virtual Task Prepare(IReadOnlyList<RenderedFirewallRequest> requests) => Task.CompletedTask;

        /// <summary>Discards the uncommitted changes of the session after an error, if the vendor API supports it.</summary>
        public virtual Task Discard() => Task.CompletedTask;

        /// <summary>Closes the session.</summary>
        public virtual Task Logout() => Task.CompletedTask;

        /// <summary>
        /// Closes the session after the client was used outside the firewall writer (isolation, test management reset). A
        /// failed logout is only logged as warning, so that it does not hide the result of the use.
        /// </summary>
        /// <param name="logCategory">Log category of the use.</param>
        public async Task LogoutQuietly(string logCategory)
        {
            try
            {
                await Logout();
            }
            catch (Exception exception)
            {
                Log.WriteWarning(logCategory, $"Logout from '{Management.Name}' failed: {exception.Message}");
            }
        }

        /// <summary>
        /// Sends one rendered call. Runtime placeholders are resolved first, then the call is checked for leftover
        /// placeholders and valid JSON before it is sent.
        /// </summary>
        public virtual async Task<FirewallStepResult> Execute(RenderedFirewallRequest request)
        {
            await ResolveRuntimeValues(request);
            FirewallTemplateRenderer.EnsureResolved(request);
            RestResponse response = await SendRendered(request);
            FirewallStepResult result = ToResult(request, response, IsSuccess(response));
            if (result.Error?.Kind == FirewallWriteErrorKind.AlreadyExists && await IsDesiredStatePresent(request))
            {
                Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': the object already exists as requested.");
                return result with { Success = true, Error = null, Message = $"{kAlreadyPresentNote} {result.Message}" };
            }
            if (result.Error?.Kind == FirewallWriteErrorKind.NotFound && request.Operation == FirewallWriteOperation.RuleDelete
                && await IsRuleAlreadyDeleted(request))
            {
                Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': the rule is already deleted.");
                return result with { Success = true, Error = null, Message = $"{kAlreadyDeletedNote} {result.Message}", RuleUids = AddressedRuleUids(request) };
            }
            return result;
        }

        /// <summary>
        /// Whether the rule a delete call failed for, because it is not found, is really gone, e.g. deleted by a previous
        /// attempt whose answer was lost or by hand; the call then counts as successful. A rule addressed in a wrong place
        /// must not count as deleted, so vendors that cannot verify this keep the default: false, the call fails.
        /// </summary>
        protected virtual Task<bool> IsRuleAlreadyDeleted(RenderedFirewallRequest request) => Task.FromResult(false);

        /// <summary>
        /// Whether the object a create call failed for, because it already exists, is already present on the firewall as
        /// requested, e.g. created by a previous attempt whose answer was lost. The call then counts as successful.
        /// Vendors that cannot read and compare the object keep the default: false, the call fails.
        /// </summary>
        protected virtual Task<bool> IsDesiredStatePresent(RenderedFirewallRequest request) => Task.FromResult(false);

        /// <summary>
        /// Resolves the runtime placeholders the vendor supports. Fails for runtime placeholders the vendor cannot resolve.
        /// </summary>
        protected virtual Task ResolveRuntimeValues(RenderedFirewallRequest request)
        {
            string? unsupported = FirewallWritePlaceholders.RuntimePlaceholders.FirstOrDefault(placeholder => FirewallTemplateRenderer.Contains(request, placeholder));
            if (unsupported != null)
            {
                throw new ConfigException($"Template error in {request.Operation}. Placeholder {unsupported} is not supported for this device type.");
            }
            return Task.CompletedTask;
        }

        /// <summary>Builds and sends a rendered call with authentication.</summary>
        protected async Task<RestResponse> SendRendered(RenderedFirewallRequest request)
        {
            RestRequest restRequest = new(request.Path, ToMethod(request.Method));
            foreach ((string name, string value) in request.Headers)
            {
                restRequest.AddHeader(name, value);
            }
            string? body = PrepareBody(request);
            if (body != null)
            {
                AddJsonContent(restRequest, body);
            }
            Log.WriteDebug(kLogCategory, $"{request.Operation}: {request.Method} {request.Path}");
            return await SendAuthenticated(restRequest);
        }

        /// <summary>Adds authentication to a request and sends it.</summary>
        protected async Task<RestResponse> SendAuthenticated(RestRequest request)
        {
            request.AddHeader("Accept", "application/json");
            AddAuthentication(request);
            return await Send(request);
        }

        /// <summary>
        /// Adds a JSON body to a request. RestSharp sends it as text with the content type "application/json; charset=utf-8";
        /// a vendor whose API does not read a body with a charset parameter overrides this.
        /// </summary>
        /// <param name="request">The request to add the body to.</param>
        /// <param name="json">The JSON body.</param>
        protected virtual void AddJsonContent(RestRequest request, string json)
        {
            request.AddStringBody(json, ContentType.Json);
        }

        /// <summary>Returns the body to send; vendors add session data here.</summary>
        protected virtual string? PrepareBody(RenderedFirewallRequest request) => request.Body;

        /// <summary>Adds the vendor's authentication header to a request.</summary>
        protected abstract void AddAuthentication(RestRequest request);

        /// <summary>Whether a response reports success.</summary>
        protected virtual bool IsSuccess(RestResponse response) => response.IsSuccessful;

        /// <summary>Sends a request. Unit tests override this to simulate the firewall.</summary>
        protected virtual Task<RestResponse> Send(RestRequest request) => restClient.ExecuteAsync(request);

        /// <summary>Returns user and decrypted secret of the management's export credential.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the export credential is incomplete.</exception>
        protected (string User, string Secret) ExportCredentials()
        {
            Credential credential = Management.ExportCredential;
            if (credential == null || string.IsNullOrWhiteSpace(credential.Secret))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"Export credentials missing for management '{Management.Name}'.");
            }
            string secret = AesEnc.TryDecrypt(credential.Secret, true, kLogCategory,
                $"Could not decrypt secret in export credential '{credential.Name}'.", true);
            return (credential.ImportUser ?? "", secret);
        }

        /// <summary>Returns "https://host:port" of the management.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the management has no host name.</exception>
        protected static string HostUrl(Management management, string pathPrefix = "")
        {
            if (string.IsNullOrWhiteSpace(management.Hostname))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"Management '{management.Name}' has no host name.");
            }
            string host = management.Hostname.Trim();
            if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                host = new Uri(host).Host;
            }
            int port = management.Port > 0 ? management.Port : kDefaultHttpsPort;
            return $"https://{host}:{port}{pathPrefix}";
        }

        /// <summary>Parses a JSON response body; null for empty or invalid content.</summary>
        protected static JsonNode? ParseJson(string? content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return null;
            }
            try
            {
                return JsonNode.Parse(content);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        /// <summary>Converts a response to a step result, with the classified error if the call failed.</summary>
        protected FirewallStepResult ToResult(RenderedFirewallRequest request, RestResponse response, bool success)
        {
            string content = FirewallWriteErrors.NativeMessage(response);
            FirewallWriteError? error = success ? null : ClassifyFailure(response, request.Operation);
            if (error != null)
            {
                Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed ({error.Kind}): {(int)response.StatusCode} {content}");
            }
            IReadOnlyList<string>? ruleUids = success ? RuleUidsOf(request, response) : null;
            return new FirewallStepResult(request.Operation, request.Step.TargetName, success, (int)response.StatusCode, content, error, ruleUids);
        }

        /// <summary>Whether an operation creates, changes or deletes a rule.</summary>
        public static bool IsRuleOperation(FirewallWriteOperation operation) =>
            operation is FirewallWriteOperation.RuleCreate or FirewallWriteOperation.RuleModify or FirewallWriteOperation.RuleDelete;

        /// <summary>
        /// The uid of the rule a successful rule call wrote: the one the firewall answered (see <see cref="ReadRuleUid"/>),
        /// else the one the call addressed (a change or deletion of an existing rule); null for other calls and if unknown.
        /// </summary>
        private IReadOnlyList<string>? RuleUidsOf(RenderedFirewallRequest request, RestResponse response)
        {
            if (!IsRuleOperation(request.Operation))
            {
                return null;
            }
            string? answeredUid = ReadRuleUid(request.Operation, ParseJson(response.Content));
            return string.IsNullOrWhiteSpace(answeredUid) ? AddressedRuleUids(request) : [answeredUid.Trim()];
        }

        /// <summary>
        /// Reads the uid of the rule from the answer of a successful rule call, in the form the firewall write addresses
        /// the rule by (<see cref="FirewallWritePlaceholders.RuleUid"/>). Null if the answer names none, e.g. of a
        /// deletion; the uid the call addressed is taken then.
        /// </summary>
        /// <param name="operation">The rule operation of the call.</param>
        /// <param name="content">The parsed answer, null if it is no JSON.</param>
        protected virtual string? ReadRuleUid(FirewallWriteOperation operation, JsonNode? content) => null;

        /// <summary>The uid of the existing rule a call addresses (<see cref="FirewallWritePlaceholders.RuleUid"/>); null for a rule to create.</summary>
        protected static IReadOnlyList<string>? AddressedRuleUids(RenderedFirewallRequest request)
        {
            bool addressed = request.Step.Values.TryGetValue(FirewallWritePlaceholders.RuleUid, out FirewallPlaceholderValue? value)
                && value.MissingReason == null && !string.IsNullOrWhiteSpace(value.Value);
            return addressed ? [value!.Value.Trim()] : null;
        }

        /// <summary>The text of a JSON value (string or number); null for a missing value, an object or an array.</summary>
        protected static string? JsonText(JsonNode? node) => node is JsonValue value ? value.ToString() : null;

        /// <summary>
        /// Classifies a failed call: no answer (timeout, connection, certificate), else the vendor's error code, else the
        /// HTTP status. The error keeps the native message and code of the firewall.
        /// </summary>
        protected FirewallWriteError ClassifyFailure(RestResponse response, FirewallWriteOperation? operation = null)
        {
            string nativeMessage = FirewallWriteErrors.NativeMessage(response);
            FirewallWriteErrorKind? transportKind = FirewallWriteErrors.FromTransport(response);
            if (transportKind != null)
            {
                return new FirewallWriteError(transportKind.Value, nativeMessage, null, null, operation);
            }
            (FirewallWriteErrorKind? vendorKind, string? nativeCode) = ClassifyVendorError(ParseJson(response.Content));
            FirewallWriteErrorKind kind = vendorKind ?? FirewallWriteErrors.FromStatusCode(response.StatusCode);
            return new FirewallWriteError(kind, nativeMessage, (int)response.StatusCode, nativeCode, operation);
        }

        /// <summary>
        /// Reads the vendor's error code from a failed response body and maps it, where it says more than the HTTP status.
        /// Returns a null kind to fall back to the HTTP status, and the native code (if any) for the result.
        /// </summary>
        protected virtual (FirewallWriteErrorKind? Kind, string? NativeCode) ClassifyVendorError(JsonNode? content) => (null, null);

        /// <summary>
        /// The exception for a failed login: a firewall that answers with a client error refuses the credentials, so these
        /// count as <see cref="FirewallWriteErrorKind.Authentication"/>.
        /// </summary>
        protected FirewallWriteException LoginFailure(RestResponse response, string vendor)
        {
            FirewallWriteError error = ClassifyFailure(response);
            if (error.Kind is FirewallWriteErrorKind.Rejected or FirewallWriteErrorKind.NotFound or FirewallWriteErrorKind.Unknown)
            {
                error = error with { Kind = FirewallWriteErrorKind.Authentication };
            }
            return new FirewallWriteException(error, $"{vendor} login to '{Management.Name}' failed ({error.Kind}): {(int)response.StatusCode}");
        }

        /// <summary>The exception for a failed read of data the call needs, e.g. the current members of a group.</summary>
        protected FirewallWriteException ReadFailure(RestResponse response, RenderedFirewallRequest request, string what)
        {
            FirewallWriteError error = ClassifyFailure(response, request.Operation);
            return new FirewallWriteException(error, $"Could not read {what} for {request.Operation} on '{request.Step.TargetName}' ({error.Kind}): {(int)response.StatusCode}");
        }

        private static Method ToMethod(string method) => method switch
        {
            "GET" => Method.Get,
            "POST" => Method.Post,
            "PUT" => Method.Put,
            "PATCH" => Method.Patch,
            "DELETE" => Method.Delete,
            _ => throw new ConfigException($"Unsupported HTTP method '{method}'.")
        };
    }
}
