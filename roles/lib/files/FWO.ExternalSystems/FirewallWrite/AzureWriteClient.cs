using FWO.Basics.Exceptions;
using FWO.Basics.OAuth;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using RestSharp;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Azure Resource Manager access with a service principal: client id (user) and client secret of the export credential,
    /// tenant of the management. Resolves the location of the resource group, merges IP group members, and merges rules
    /// into their rule collection group, because ARM only replaces whole resources. Each of these writes is conditional on
    /// the ETag that was read (If-Match), and a new rule collection group on its absence (If-None-Match), so a change made
    /// on Azure in the meantime makes the call fail instead of being overwritten.
    /// </summary>
    public class AzureWriteClient : FirewallWriteClient
    {
        private const string kArmBaseUrl = "https://management.azure.com";
        private const string kLoginUrl = "https://login.microsoftonline.com/{0}/oauth2/v2.0/token";
        private const string kArmScope = "https://management.azure.com/.default";
        private const string kResourceGroupApiVersion = "2021-04-01";
        private const string kProperties = "properties";
        private const string kRuleCollections = "ruleCollections";
        private const string kEtag = "etag";
        private const string kIfMatch = "If-Match";
        private const string kIfNoneMatch = "If-None-Match";
        private const string kAnyEtag = "*";
        private const int kDefaultRuleCollectionGroupPriority = 10000;

        private static readonly List<FirewallWriteOperation> RuleOperations =
            [FirewallWriteOperation.RuleCreate, FirewallWriteOperation.RuleModify, FirewallWriteOperation.RuleDelete];
        private static readonly List<FirewallWriteOperation> CreateOperations =
        [
            FirewallWriteOperation.HostCreate, FirewallWriteOperation.NetworkCreate, FirewallWriteOperation.AddressRangeCreate,
            FirewallWriteOperation.GroupCreate
        ];

        private const string kNotFoundSuffix = "NotFound";
        private static readonly List<string> AzureAuthenticationCodes =
            ["Authorization", "Authentication", "InvalidAuthenticationToken", "invalid_client", "unauthorized_client", "invalid_grant"];
        private static readonly HashSet<string> AzureConflictCodes = new(StringComparer.OrdinalIgnoreCase)
            { "Conflict", "AnotherOperationInProgress", "PreconditionFailed" };
        private static readonly HashSet<string> AzureThrottlingCodes = new(StringComparer.OrdinalIgnoreCase)
            { "TooManyRequests", "Throttled", "SubscriptionRequestsThrottled" };

        private readonly TimeSpan? tokenRequestTimeout;
        private string? accessToken;

        /// <summary>Creates a client for Azure Resource Manager.</summary>
        /// <param name="management">Management with tenant id and export credentials.</param>
        /// <param name="checkCertificates">False accepts any server certificate of Resource Manager; the certificate of the
        /// Entra ID login is always checked, as the client secret is sent there.</param>
        /// <param name="responseTimeout">Request timeout in seconds, when configured.</param>
        public AzureWriteClient(Management management, bool checkCertificates, int? responseTimeout = null)
            : base(kArmBaseUrl, management, checkCertificates, responseTimeout)
        {
            tokenRequestTimeout = responseTimeout is > 0 ? TimeSpan.FromSeconds(responseTimeout.Value) : null;
        }

        /// <inheritdoc/>
        public override async Task Login()
        {
            if (string.IsNullOrWhiteSpace(Management.CloudTenantId))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"Azure management '{Management.Name}' has no tenant id.");
            }
            (string clientId, string clientSecret) = ExportCredentials();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"Export credentials of Azure management '{Management.Name}' have no client id.");
            }
            Uri tokenUrl = new(string.Format(CultureInfo.InvariantCulture, kLoginUrl, Uri.EscapeDataString(Management.CloudTenantId)));
            OAuthClientCredentials credentials = new(tokenUrl, clientId, clientSecret, kArmScope);
            using OAuthTokenClient tokenClient = CreateTokenClient();
            try
            {
                OAuthAccessToken token = await tokenClient.RequestClientCredentialsTokenAsync(credentials, CancellationToken.None);
                accessToken = token.Value;
            }
            catch (OAuthTokenException exception)
            {
                throw TokenFailure(exception);
            }
        }

        /// <summary>
        /// Creates the client of the Entra ID token endpoint with this client's timeout. Its certificate is always
        /// checked, whatever the certificate setting of the firewall write clients. Unit tests override this to simulate
        /// the token endpoint.
        /// </summary>
        /// <returns>The token client; the caller disposes it.</returns>
        protected virtual OAuthTokenClient CreateTokenClient()
        {
            return new OAuthTokenClient(requestTimeout: tokenRequestTimeout);
        }

        /// <inheritdoc/>
        public override async Task<FirewallStepResult> Execute(RenderedFirewallRequest request)
        {
            if (CreateOperations.Contains(request.Operation))
            {
                // a PUT would replace an IP group of the same name
                request.Headers[kIfNoneMatch] = kAnyEtag;
            }
            if (!RuleOperations.Contains(request.Operation))
            {
                return await base.Execute(request);
            }
            FirewallTemplateRenderer.EnsureResolved(request);
            JsonObject fragment = ParseJson(request.Body) as JsonObject
                ?? throw new ConfigException($"Template error in {request.Operation}. The rule template must be a JSON object.");
            JsonObject ruleCollectionGroup = await ReadRuleCollectionGroup(request, fragment);
            AzureRuleCollectionMerge.Apply(ruleCollectionGroup, request.Operation, fragment);
            request.Body = ruleCollectionGroup.ToJsonString();
            RestResponse response = await SendRendered(request);
            FirewallStepResult result = ToResult(request, response, IsSuccess(response));
            string? ruleName = RuleName(fragment);
            return result.Success && !string.IsNullOrWhiteSpace(ruleName) ? result with { RuleUids = [ruleName] } : result;
        }

        /// <summary>
        /// The name of the rule a rule template writes, which is its uid: the answer holds the whole rule collection group,
        /// not the rule written.
        /// </summary>
        private static string? RuleName(JsonObject fragment) => JsonText(fragment["rule"]?["name"]) ?? JsonText(fragment["ruleName"]);

        /// <summary>
        /// Maps the error code of Azure Resource Manager ({"error":{"code":...}}) or of the Entra ID login ({"error":"..."}),
        /// e.g. AuthorizationFailed, ResourceNotFound, AnotherOperationInProgress or invalid_client; other codes fall back to
        /// the HTTP status.
        /// </summary>
        protected override (FirewallWriteErrorKind? Kind, string? NativeCode) ClassifyVendorError(JsonNode? content)
        {
            JsonNode? error = content?["error"];
            string? code = error is JsonObject armError ? armError["code"]?.ToString() : error?.ToString();
            return (ClassifyErrorCode(code), code);
        }

        /// <summary>
        /// Maps an error code of Azure Resource Manager or of the Entra ID login; null for no or an unknown code.
        /// </summary>
        private static FirewallWriteErrorKind? ClassifyErrorCode(string? code)
        {
            return code switch
            {
                null => null,
                _ when AzureAuthenticationCodes.Any(part => code.Contains(part, StringComparison.OrdinalIgnoreCase)) => FirewallWriteErrorKind.Authentication,
                _ when code.EndsWith(kNotFoundSuffix, StringComparison.OrdinalIgnoreCase) => FirewallWriteErrorKind.NotFound,
                _ when AzureConflictCodes.Contains(code) => FirewallWriteErrorKind.Conflict,
                _ when AzureThrottlingCodes.Contains(code) => FirewallWriteErrorKind.RateLimited,
                _ => null
            };
        }

        /// <summary>
        /// The exception for a failed Entra ID login, classified like the other logins (see <see cref="FirewallWriteClient.LoginFailure"/>):
        /// no answer is <see cref="FirewallWriteErrorKind.Unreachable"/>, a refused certificate a configuration error, and an
        /// answer that refuses the credentials or has no token <see cref="FirewallWriteErrorKind.Authentication"/>.
        /// </summary>
        private FirewallWriteException TokenFailure(OAuthTokenException exception)
        {
            FirewallWriteErrorKind kind = exception.Failure switch
            {
                OAuthTokenFailure.Unreachable => FirewallWriteErrorKind.Unreachable,
                OAuthTokenFailure.CertificateRejected => FirewallWriteErrorKind.Configuration,
                OAuthTokenFailure.Rejected => ClassifyTokenRejection(exception),
                _ => FirewallWriteErrorKind.Authentication
            };
            string nativeMessage = exception.ErrorDescription ?? exception.InnerException?.Message ?? exception.Message;
            FirewallWriteError error = new(kind, nativeMessage, exception.StatusCode, exception.Error);
            return new FirewallWriteException(error, $"Azure login to '{Management.Name}' failed ({kind}): {exception.StatusCode ?? 0}", exception);
        }

        /// <summary>
        /// Classifies a token request the token endpoint answered with an HTTP error: by its error code, else by the HTTP
        /// status; client errors refuse the credentials.
        /// </summary>
        private static FirewallWriteErrorKind ClassifyTokenRejection(OAuthTokenException exception)
        {
            FirewallWriteErrorKind kind = ClassifyErrorCode(exception.Error)
                ?? FirewallWriteErrors.FromStatusCode((HttpStatusCode)(exception.StatusCode ?? 0));
            return kind is FirewallWriteErrorKind.Rejected or FirewallWriteErrorKind.NotFound or FirewallWriteErrorKind.Unknown
                ? FirewallWriteErrorKind.Authentication
                : kind;
        }

        /// <inheritdoc/>
        protected override void AddAuthentication(RestRequest request)
        {
            request.AddHeader("Authorization", $"Bearer {accessToken ?? throw new FirewallWriteException(FirewallWriteErrorKind.Authentication, "Azure access token missing.")}");
        }

        /// <inheritdoc/>
        protected override async Task ResolveRuntimeValues(RenderedFirewallRequest request)
        {
            Dictionary<string, FirewallPlaceholderValue> values = [];
            if (FirewallTemplateRenderer.Contains(request, FirewallWritePlaceholders.Location))
            {
                values[FirewallWritePlaceholders.Location] = new(await ReadLocation(request), false);
            }
            if (FirewallTemplateRenderer.Contains(request, FirewallWritePlaceholders.MergedMembers))
            {
                List<string> merged = FirewallMemberMerge.Merge(await ReadIpAddresses(request), request.Step);
                values[FirewallWritePlaceholders.MergedMembers] = new(JsonSerializer.Serialize(merged), true);
            }
            if (values.Count > 0)
            {
                FirewallTemplateRenderer.ResolveRuntimePlaceholders(request, values);
            }
            await base.ResolveRuntimeValues(request);
        }

        private async Task<string> ReadLocation(RenderedFirewallRequest request)
        {
            string subscription = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.SubscriptionId)?.Value ?? "";
            string resourceGroup = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.ResourceGroup)?.Value ?? "";
            RestRequest locationRequest = new($"/subscriptions/{Uri.EscapeDataString(subscription)}/resourcegroups/{Uri.EscapeDataString(resourceGroup)}?api-version={kResourceGroupApiVersion}", Method.Get);
            RestResponse response = await SendAuthenticated(locationRequest);
            if (!response.IsSuccessful)
            {
                throw ReadFailure(response, request, $"the location of resource group '{resourceGroup}'");
            }
            string? location = ParseJson(response.Content)?["location"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(location)
                ? throw new FirewallWriteException(FirewallWriteErrorKind.NotFound, $"Azure resource group '{resourceGroup}' has no location.")
                : location;
        }

        /// <summary>Reads the addresses of the IP group at the path of the call; the write is made conditional on the ETag read.</summary>
        private async Task<List<string>> ReadIpAddresses(RenderedFirewallRequest request)
        {
            RestResponse response = await SendAuthenticated(new RestRequest(request.Path, Method.Get));
            if (!response.IsSuccessful)
            {
                throw ReadFailure(response, request, "the IP group");
            }
            JsonNode? ipGroup = ParseJson(response.Content);
            RequireEtag(request, ipGroup, response);
            JsonArray? addresses = ipGroup?[kProperties]?["ipAddresses"] as JsonArray;
            return [.. (addresses ?? []).Select(address => address?.GetValue<string>() ?? "").Where(address => address.Length > 0)];
        }

        /// <summary>
        /// Reads the rule collection group, or starts a new one if it does not exist yet. The write is made conditional on
        /// the ETag read, or on the group still not existing.
        /// </summary>
        private async Task<JsonObject> ReadRuleCollectionGroup(RenderedFirewallRequest request, JsonObject fragment)
        {
            RestResponse response = await SendAuthenticated(new RestRequest(request.Path, Method.Get));
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                request.Headers[kIfNoneMatch] = kAnyEtag;
                int priority = fragment["ruleCollectionGroupPriority"]?.GetValue<int>() ?? kDefaultRuleCollectionGroupPriority;
                return new JsonObject { [kProperties] = new JsonObject { ["priority"] = priority, [kRuleCollections] = new JsonArray() } };
            }
            JsonNode? ruleCollectionGroup = ParseJson(response.Content);
            if (!response.IsSuccessful || ruleCollectionGroup?[kProperties] is not JsonObject properties)
            {
                throw ReadFailure(response, request, "the rule collection group");
            }
            RequireEtag(request, ruleCollectionGroup, response);
            JsonObject writable = new() { ["priority"] = properties["priority"]?.DeepClone(), [kRuleCollections] = properties[kRuleCollections]?.DeepClone() ?? new JsonArray() };
            return new JsonObject { [kProperties] = writable };
        }

        /// <summary>Makes the write of a read resource conditional on its ETag (body or header); fails if Azure returned none.</summary>
        private static void RequireEtag(RenderedFirewallRequest request, JsonNode? resource, RestResponse response)
        {
            string? etag = resource?[kEtag]?.GetValue<string>()
                ?? response.Headers?.FirstOrDefault(header => string.Equals(header.Name, kEtag, StringComparison.OrdinalIgnoreCase))?.Value?.ToString();
            if (string.IsNullOrWhiteSpace(etag))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"Azure returned no ETag for '{request.Step.TargetName}', so it cannot be changed without overwriting concurrent changes.");
            }
            request.Headers[kIfMatch] = etag;
        }
    }
}
