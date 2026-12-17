using FWO.Api.Client;
using FWO.Data;
using FWO.Logging;
using Newtonsoft.Json;
using RestSharp;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;


namespace FWO.DeviceAutoDiscovery
{
    public class CheckPointClient : RestApiClient
    {
        private const int kPageSize = 500;
        private enum PageProgress { Invalid, More, Complete }
        private readonly string CPSidHeaderKey = "X-chkp-sid";
        private readonly string Autodiscovery = "Autodiscovery";
        private readonly string ContentType = "Content-Type";
        private readonly string ApplicationJson = "application/json";

        /// <summary>
        /// Creates a client for the CheckPoint management API of the given management.
        /// </summary>
        /// <param name="manager">The management to connect to.</param>
        /// <param name="checkCertificates">Whether the server certificate is checked (global setting for firewall connections).</param>
        public CheckPointClient(Management manager, bool checkCertificates) : base("https://" + manager.Hostname + ":" + manager.Port + "/web_api/", checkCertificates: checkCertificates)
        { }

        public async Task<RestResponse<CpSessionAuthInfo>> AuthenticateUser(string? user, string? pwd, string? domain)
        {
            if (user == null || user == "")
            {
                Log.WriteWarning(Autodiscovery, $"GetDomains got empty user string, aborting");
                return new RestResponse<CpSessionAuthInfo>(new RestRequest());
            }
            pwd ??= "";
            domain ??= "";
            Dictionary<string, string> body = new()
            {
                { "user", user },
                { "password", pwd }
            };
            if (domain != "")
                body.Add("domain", domain);
            RestRequest request = new("login", Method.Post);
            request.AddJsonBody(body);
            request.AddHeader(ContentType, ApplicationJson);
            return await restClient.ExecuteAsync<CpSessionAuthInfo>(request);
        }

        public async Task<RestResponse<CpSessionAuthInfo>> DeAuthenticateUser(string session)
        {
            RestRequest request = new("logout", Method.Post);
            request.AddHeader(ContentType, ApplicationJson);
            request.AddHeader(CPSidHeaderKey, session);
            request.AddJsonBody(new { });
            return await restClient.ExecuteAsync<CpSessionAuthInfo>(request);
        }

        /// <summary>
        /// Gets the domains known to the Check Point management.
        /// </summary>
        /// <param name="session">The Check Point session identifier.</param>
        /// <param name="cancellationToken">Stops the paged query before another request is sent.</param>
        /// <returns>The returned domains (possibly empty), or <see langword="null"/> when the query fails or its result is incomplete. Neither an empty nor a null MDS result is a complete discovery.</returns>
        public async Task<List<Domain>?> GetDomains(string session, CancellationToken cancellationToken = default)
        {
            List<Domain> domainList = [];
            int? expectedTotal = null;
            HashSet<string> seenUids = [];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RestRequest request = new("show-domains", Method.Post);
                request.AddHeader(CPSidHeaderKey, session);
                request.AddHeader(ContentType, ApplicationJson);
                request.AddJsonBody(new Dictionary<string, object> { ["details-level"] = "full", ["limit"] = kPageSize, ["offset"] = domainList.Count });
                RestResponse<CpDomainHelper> response = await restClient.ExecuteAsync<CpDomainHelper>(request, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (response.StatusCode != HttpStatusCode.OK || !response.IsSuccessful || response.Data?.DomainList == null)
                    return null;
                if (response.Data.DomainList.Any(domain => domain == null || string.IsNullOrWhiteSpace(domain.Name)))
                    return null;
                PageProgress progress = AppendPage(domainList, response.Data.DomainList, response.Data.Total,
                    ref expectedTotal, seenUids, domain => domain.Uid);
                if (progress == PageProgress.Invalid)
                    return null;
                if (progress == PageProgress.Complete)
                    return domainList;
            }
        }

        /// <summary>
        /// Gets all gateways and management servers returned by Check Point.
        /// </summary>
        /// <param name="session">The Check Point session identifier.</param>
        /// <param name="cancellationToken">Stops the paged query before another request is sent.</param>
        /// <returns>The returned devices, or <see langword="null"/> when the query fails or its result is incomplete.</returns>
        public async Task<List<CpDevice>?> GetAllCpDevices(string session, CancellationToken cancellationToken = default)
        // session id pins this session to a specific domain (if domain was given during login) 
        {
            List<CpDevice> allDevices = [];
            int? expectedTotal = null;
            HashSet<string> seenUids = [];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RestRequest request = new("show-gateways-and-servers", Method.Post);
                request.AddHeader(CPSidHeaderKey, session);
                request.AddHeader(ContentType, ApplicationJson);
                request.AddJsonBody(new Dictionary<string, object> { ["details-level"] = "full", ["limit"] = kPageSize, ["offset"] = allDevices.Count });
                Log.WriteDebug(Autodiscovery, "using CP REST API call 'show-gateways-and-servers'");
                RestResponse<CpDeviceHelper> response = await restClient.ExecuteAsync<CpDeviceHelper>(request, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (response.StatusCode != HttpStatusCode.OK || !response.IsSuccessful || response.Data?.DeviceList == null)
                    return null;
                if (response.Data.DeviceList.Any(device => device == null))
                    return null;
                PageProgress progress = AppendPage(allDevices, response.Data.DeviceList, response.Data.Total,
                    ref expectedTotal, seenUids, device => device.Uid);
                if (progress == PageProgress.Invalid)
                    return null;
                if (progress == PageProgress.Complete)
                    return allDevices;
            }
        }

        /// <summary>Validates and appends a Check Point inventory page without accepting incomplete results.</summary>
        /// <typeparam name="T">The type of returned inventory object.</typeparam>
        /// <param name="allObjects">Objects from earlier pages; extended only for a valid page.</param>
        /// <param name="pageObjects">Objects in the current page.</param>
        /// <param name="pageTotal">The total reported by the current page.</param>
        /// <param name="expectedTotal">The total reported by the first page.</param>
        /// <param name="seenUids">UIDs returned by earlier pages.</param>
        /// <param name="getUid">Reads the UID used to detect repeated objects.</param>
        /// <returns>Whether the page is invalid, complete, or requires another request.</returns>
        private static PageProgress AppendPage<T>(List<T> allObjects, List<T> pageObjects, int? pageTotal,
            ref int? expectedTotal, HashSet<string> seenUids, Func<T, string> getUid)
        {
            if (expectedTotal != null && pageTotal != expectedTotal)
                return PageProgress.Invalid;
            expectedTotal ??= pageTotal;
            foreach (T item in pageObjects)
            {
                string uid = getUid(item);
                if (!string.IsNullOrEmpty(uid) && !seenUids.Add(uid))
                    return PageProgress.Invalid;
            }
            allObjects.AddRange(pageObjects);
            if (expectedTotal == null)
                return pageObjects.Count < kPageSize ? PageProgress.Complete : PageProgress.Invalid;
            if (allObjects.Count > expectedTotal)
                return PageProgress.Invalid;
            if (allObjects.Count == expectedTotal)
                return PageProgress.Complete;
            return pageObjects.Count == 0 ? PageProgress.Invalid : PageProgress.More;
        }

        /// <summary>Gets Check Point managers and warns about gateways without an installed policy.</summary>
        /// <param name="session">The Check Point session identifier.</param>
        /// <param name="ManagementType">Management type retained for caller compatibility.</param>
        /// <returns>Devices on success, or <see langword="null"/> if the query fails.</returns>
        public async Task<List<CpDevice>?> GetManagers(string session, string ManagementType)
        // session id pins this session to a specific domain (if domain was given during login) 
        {
            List<string> gwTypes = ["simple-gateway", "simple-cluster", "CpmiVsNetobj", "CpmiVsClusterNetobj", "CpmiGatewayPlain", "CpmiGatewayCluster", "CpmiVsxClusterNetobj", "CpmiVsxNetobj"];

            List<CpDevice>? devices = await GetAllCpDevices(session);
            if (devices != null)
            {
                foreach (CpDevice dev in devices)
                {
                    if (gwTypes.Contains(dev.CpDevType) && !dev.Policy.AccessPolicyInstalled)
                    {
                        Log.WriteWarning(Autodiscovery, $"found gateway '{dev.Name}' without access policy");
                    }
                }
                return devices;
            }
            return null;
        }

        /// <summary>
        /// Gets the gateways returned by Check Point for a session.
        /// </summary>
        /// <param name="session">The Check Point session identifier.</param>
        /// <param name="cancellationToken">Stops the paged query before another request is sent.</param>
        /// <returns>The returned gateways, or <see langword="null"/> when the query fails.</returns>
        public async Task<List<CpDevice>?> GetGateways(string session, CancellationToken cancellationToken = default)
        // session id pins this session to a specific domain (if domain was given during login) 
        {
            List<string> gwTypes = ["simple-gateway", "simple-cluster", "CpmiVsNetobj", "CpmiVsClusterNetobj", "CpmiGatewayPlain", "CpmiGatewayCluster", "CpmiVsxClusterNetobj", "CpmiVsxNetobj"];

            List<CpDevice>? devices = await GetAllCpDevices(session, cancellationToken);
            if (devices != null)
            {
                foreach (CpDevice dev in devices)
                {
                    if (gwTypes.Contains(dev.CpDevType) && !dev.Policy.AccessPolicyInstalled)
                    {
                        Log.WriteWarning(Autodiscovery, $"found gateway '{dev.Name}' without access policy");
                    }
                }
                return devices;
            }
            return null;
        }

        public async Task<string> GetGlobalDomainUid(string session)
        {
            RestRequest request = new("show-global-domain", Method.Post);
            request.AddHeader("X-chkp-sid", session);
            request.AddHeader(ContentType, ApplicationJson);
            Dictionary<string, string> body = new()
            {
                { "details-level", "full" },
                { "name", "Global" }
            };
            request.AddJsonBody(body);
            Log.WriteDebug(Autodiscovery, $"using CP REST API call 'show-global-domain'");

            // getting name and uid of the global domain 
            RestResponse<CpNameUidHelper> globalDomain = await restClient.ExecuteAsync<CpNameUidHelper>(request);
            if (globalDomain.Data != null)
            {
                return globalDomain.Data.Uid;
            }
            return "";
        }

        /// <summary>
        /// Gets the UID of the first MDS returned by Check Point's System Data API.
        /// </summary>
        /// <param name="management">The management whose credentials are used for the temporary System Data session.</param>
        /// <returns>The MDS UID, or an empty string when authentication or lookup fails. The temporary session is logged out before the method returns after a successful login.</returns>
        public async Task<string> GetMdsUid(Management management)
        {
            RestResponse<CpSessionAuthInfo> response = await AuthenticateUser(management.ImportCredential.ImportUser, management.ImportCredential.Secret, "System Data");
            if (response.StatusCode != HttpStatusCode.OK || !response.IsSuccessful)
            {
                Log.WriteError(Autodiscovery, $"failed to authenticate user '{management.ImportCredential.ImportUser}'");
                return "";
            }
            string session = response.Data?.SessionId ?? "";
            if (session == "")
            {
                Log.WriteError(Autodiscovery, $"failed to authenticate user '{management.ImportCredential.ImportUser}'");
                return "";
            }

            try
            {
                RestRequest request = new("show-mdss", Method.Post);
                request.AddHeader("X-chkp-sid", session);
                request.AddHeader(ContentType, ApplicationJson);
                Dictionary<string, string> body = [];
                request.AddJsonBody(body);
                Log.WriteDebug(Autodiscovery, $"using CP REST API call 'show-mdss'");

                // getting name and uid of the global domain
                RestResponse<MdsHelper> mdsObjects = await restClient.ExecuteAsync<MdsHelper>(request);
                if (mdsObjects.Data?.Mds != null)
                {
                    if (mdsObjects.Data.Mds.Count == 0)
                    {
                        Log.WriteDebug(Autodiscovery, $"found no MDS - assuming this is a standard management, adding dummy domain with empty name");
                        mdsObjects.Data.Mds.Add(new CpNameUidHelper { Name = "", Uid = "" });
                        return "";
                    }
                    else
                    {
                        return mdsObjects.Data.Mds[0].Uid;
                    }
                }
                return "";
            }
            finally
            {
                await DeAuthenticateUser(session);
            }
        }

    }

    public class CpSessionAuthInfo
    {
        [JsonProperty("sid"), JsonPropertyName("sid")]
        public string SessionId { get; set; } = "";
    }

    public class CpApiStatus
    {
        [JsonProperty("code"), JsonPropertyName("code")]
        public int Code { get; set; }

        [JsonProperty("message"), JsonPropertyName("message")]
        public string Message { get; set; } = "";
    }

    public class CpDomainHelper
    {
        [JsonProperty("objects"), JsonPropertyName("objects")]
        public List<Domain>? DomainList { get; set; }

        [JsonProperty("total"), JsonPropertyName("total")]
        public int? Total { get; set; }
    }

    public class Domain
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("uid"), JsonPropertyName("uid")]
        public string Uid { get; set; } = "";

        [JsonProperty("domain-type"), JsonPropertyName("domain-type")]
        public string DomainType { get; set; } = "";
    }

    public class CpNameUidHelper
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("uid"), JsonPropertyName("uid")]
        public string Uid { get; set; } = "";
    }

    public class MdsHelper
    {
        [JsonProperty("objects"), JsonPropertyName("objects")]
        public List<CpNameUidHelper> Mds { get; set; } = [];
    }

    public class CpPackagesHelper
    {
        [JsonProperty("packages"), JsonPropertyName("packages")]
        public List<CpPackage> PackageList { get; set; } = [];
    }

    public class CpDeviceHelper
    {
        [JsonProperty("objects"), JsonPropertyName("objects")]
        public List<CpDevice>? DeviceList { get; set; }

        [JsonProperty("total"), JsonPropertyName("total")]
        public int? Total { get; set; }
    }

    public class CpDevice
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("uid"), JsonPropertyName("uid")]
        public string Uid { get; set; } = "";

        [JsonProperty("type"), JsonPropertyName("type")]
        public string CpDevType { get; set; } = "";

        [JsonProperty("domain"), JsonPropertyName("domain")]
        public Domain Domain { get; set; } = new Domain();

        [JsonProperty("policy"), JsonPropertyName("policy")]
        public CpPolicy Policy { get; set; } = new CpPolicy();

        [JsonProperty("ipv4-address"), JsonPropertyName("ipv4-address")]
        public string ManagementIp { get; set; } = "";

        public CpPackage Package { get; set; } = new CpPackage();

        public string LocalLayerName { get; set; } = "";
        public string GlobalLayerName { get; set; } = "";

        public List<CpAccessLayer> Layers { get; set; } = [];

    }

    public class DevObjectsHelper
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";
    }

    public class CpPolicy
    {
        [JsonProperty("access-policy-installed"), JsonPropertyName("access-policy-installed")]
        public bool AccessPolicyInstalled { get; set; }

        [JsonProperty("access-policy-name"), JsonPropertyName("access-policy-name")]
        public string AccessPolicyName { get; set; } = "";
    }

    public class CpPackage
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("uid"), JsonPropertyName("uid")]
        public string Uid { get; set; } = "";

        [JsonProperty("domain"), JsonPropertyName("domain")]
        public Domain Domain { get; set; } = new Domain();

        [JsonProperty("access-layers"), JsonPropertyName("access-layers")]
        public List<CpAccessLayer> CpAccessLayers { get; set; } = [];
    }

    public class CpAccessLayer
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("uid"), JsonPropertyName("uid")]
        public string Uid { get; set; } = "";

        [JsonProperty("type"), JsonPropertyName("type")]
        public string Type { get; set; } = "";

        [JsonProperty("parent-layer"), JsonPropertyName("parent-layer")]
        public string ParentLayer { get; set; } = "";

        [JsonProperty("domain"), JsonPropertyName("domain")]
        public Domain Domain { get; set; } = new Domain();

        [JsonProperty("firewall"), JsonPropertyName("firewall")]
        public bool IsFirewallEnabled { get; set; }

        [JsonProperty("shared"), JsonPropertyName("shared")]
        public bool IsShared { get; set; }

        [JsonProperty("applications-and-url-filtering"), JsonPropertyName("applications-and-url-filtering")]
        public bool IsApplicationsAndUrlFilteringEnabled { get; set; }

        [JsonProperty("content-awareness"), JsonPropertyName("content-awareness")]
        public bool IsContentAwarenessEnabled { get; set; }

        [JsonProperty("mobile-access"), JsonPropertyName("mobile-access")]
        public bool IsMobileAccessEnabled { get; set; }

        [JsonProperty("implicit-cleanup-action"), JsonPropertyName("implicit-cleanup-action")]
        public string ImplicitCleanupAction { get; set; } = "drop";

        public string LayerType { get; set; } = "";
    }
}
