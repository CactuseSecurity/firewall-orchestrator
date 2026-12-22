using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Logging;
using MailKit.Security;
using RestSharp;
using System.Net;

namespace FWO.DeviceAutoDiscovery
{
    public class AutoDiscoveryCpMds : AutoDiscoveryBase
    {
        private const int kMdsDeviceTypeId = 13;
        private readonly string Autodiscovery = "Autodiscovery";
        private readonly string CheckpointHost = "checkpoint-host";
        private readonly string CheckpointClusterMember = "cluster-member";

        public AutoDiscoveryCpMds(Management mgm, ApiConnection apiConn, bool checkCertificates) : base(mgm, apiConn, checkCertificates) { }

        /// <summary>Creates the Check Point client used for autodiscovery.</summary>
        /// <param name="management">Management to connect to.</param>
        /// <returns>A client configured for the management and certificate policy.</returns>
        protected virtual CheckPointClient CreateCheckPointClient(Management management) => new(management, CheckCertificates);


        /// <summary>Discovers Check Point domains and gateways and calculates their changes.</summary>
        /// <param name="cancellationToken">Stops discovery before incomplete results can become deltas.</param>
        /// <returns>The management and gateway changes found by discovery.</returns>
        /// <exception cref="InvalidOperationException">The management is missing or discovery returns incomplete results.</exception>
        /// <exception cref="NotSupportedException">The management has an unsupported Check Point type.</exception>
        override public async Task<List<Management>> Run(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<Management> discoveredDevices = [];
            if (SuperManagement == null)
            {
                throw new InvalidOperationException("Check Point autodiscovery requires a management.");
            }
            Log.WriteAudit(Autodiscovery, $"starting discovery for {SuperManagement.Name} (id={SuperManagement.Id})");

            if (SuperManagement.DeviceType.Name is not ("Check Point" or "CheckPoint"))
            {
                Log.WriteWarning(Autodiscovery, $"skipping Check Point autodiscovery for unsupported device type '{SuperManagement.DeviceType.Name}'");
                throw new NotSupportedException($"Unsupported Check Point device type '{SuperManagement.DeviceType.Name}'.");
            }

            Log.WriteDebug(Autodiscovery, $"discovering CP domains & gateways");

            (string sessionId, CheckPointClient restClientCP) = await LoginCp(SuperManagement);
            try
            {
                // when passing sessionId, we always need to use @ verbatim identifier for special chars in sessionId
                // Only a missing UID triggers the lookup (pre v9 managements might not have one). An MDS keeps an empty
                // domain UID by design, as the importer logs in to it without a domain, so an empty domain UID is no reason
                // to look up and write back the same UID on every run.
                if (string.IsNullOrEmpty(SuperManagement.Uid))
                {
                    // update manager Uid in existing management; typically triggered in daily scheduler
                    await UpdateMgmUids(SuperManagement, restClientCP, @sessionId, cancellationToken);
                }
                List<Domain>? domainList = null;

                if (SuperManagement.DeviceType.Id == kMdsDeviceTypeId)
                {
                    domainList = await restClientCP.GetDomains(@sessionId, cancellationToken);
                }
                else if (SuperManagement.DeviceType.Id == DeviceTypeIds.kCheckPointR8x)
                {
                    domainList = [new Domain() { DomainType = "standalone", Name = "", Uid = "" }];
                }
                else
                {
                    Log.WriteWarning(Autodiscovery, $"skipping Check Point autodiscovery for unsupported device type id {SuperManagement.DeviceType.Id}");
                    throw new NotSupportedException($"Unsupported Check Point device type id {SuperManagement.DeviceType.Id}.");
                }
                // A failed or empty MDS domain query must not be interpreted as a complete deletion.
                if (domainList == null)
                {
                    Log.WriteWarning(Autodiscovery, $"could not retrieve domains for {SuperManagement.Name}; aborting autodiscovery");
                    throw new InvalidOperationException($"Could not retrieve domains for Check Point management '{SuperManagement.Name}'.");
                }
                if (SuperManagement.DeviceType.Id == kMdsDeviceTypeId && domainList.Count == 0)
                {
                    Log.WriteWarning(Autodiscovery, $"MDS {SuperManagement.Name} reported no domains; aborting autodiscovery");
                    throw new InvalidOperationException($"Check Point MDS '{SuperManagement.Name}' reported no domains.");
                }
                discoveredDevices = await DiscoverDomainDevices(domainList, restClientCP, cancellationToken);
                if (domainList.Count > 0 && discoveredDevices.Count == 0)
                {
                    Log.WriteWarning(Autodiscovery, $"none of the discovered domains for {SuperManagement.Name} were accepted; aborting autodiscovery");
                    throw new InvalidOperationException($"No acceptable domains were found for Check Point management '{SuperManagement.Name}'.");
                }
            }
            finally
            {
                await LogoutCp(restClientCP, @sessionId);
            }
            // an incomplete discovery would report all managements it did not reach as deleted
            cancellationToken.ThrowIfCancellationRequested();
            return await GetDeltas(discoveredDevices);
        }

        override protected Management CreateManagement(Management superManagement, string domainName, string domainUid)
        {
            Management currentManagement = new()
            {
                Name = superManagement.Name + "__" + domainName,
                Uid = superManagement.Uid,
                Hostname = superManagement.Hostname,
                ImportCredential = superManagement.ImportCredential,
                Port = superManagement.Port,
                ImportDisabled = false,
                ForceInitialImport = true,
                HideInUi = false,
                ConfigPath = domainName,
                DomainUid = domainUid,
                DebugLevel = superManagement.DebugLevel,
                SuperManagerId = superManagement.Id,
                DeviceType = new DeviceType { Id = DeviceTypeIds.kCheckPointR8x },
                Devices = []
            };
            // if super manager is just a simple management, overwrite the default (supermanager) values
            if (domainName == "")
            {
                currentManagement.Name = superManagement.Name;
                currentManagement.ConfigPath = "";
                currentManagement.SuperManagerId = null;
                currentManagement.DomainUid = "";
                currentManagement.IsSupermanager = false;
            }
            return currentManagement;
        }

        /// <summary>Discovers each accepted domain and its gateways.</summary>
        /// <param name="domainList">Domains returned by the MDS or the standalone fallback.</param>
        /// <param name="restClientCP">Check Point client for the management.</param>
        /// <param name="cancellationToken">Stops discovery before incomplete results can become deltas.</param>
        /// <returns>Discovered domain managements with their gateways.</returns>
        /// <exception cref="InvalidOperationException">A domain gateway query fails.</exception>
        private async Task<List<Management>> DiscoverDomainDevices(List<Domain> domainList, CheckPointClient restClientCP, CancellationToken cancellationToken)
        {
            List<Management> discoveredDevices = [];
            foreach (Domain domain in domainList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Log.WriteDebug(Autodiscovery, $"found domain '{domain.Name}'");
                if (!IsAcceptableDomainName(domain.Name))
                {
                    continue;
                }
                Management currentManagement = CreateManagement(SuperManagement, domain.Name, domain.Uid);
                currentManagement.IsSupermanager = false;
                // session id pins this session to a specific domain (if domain is given during login)
                string sessionIdPerDomain = await LoginCp(currentManagement, restClientCP);
                try
                {
                    currentManagement.Uid = await GetMgmUid(restClientCP, @sessionIdPerDomain, currentManagement.Hostname, cancellationToken);

                    if (sessionIdPerDomain != "")
                    {
                        Device[]? gateways = await GetGateways(restClientCP, @sessionIdPerDomain, cancellationToken);
                        if (gateways == null)
                        {
                            throw new InvalidOperationException($"Could not retrieve gateways for Check Point domain '{currentManagement.Name}'.");
                        }
                        currentManagement.Devices = gateways;
                    }
                    discoveredDevices.Add(currentManagement);
                }
                finally
                {
                    if (sessionIdPerDomain != "")
                    {
                        await LogoutCp(restClientCP, @sessionIdPerDomain);
                    }
                }
            }
            return discoveredDevices;
        }

        /// <summary>Updates the stored UID when found; keeps it if lookup returns empty. A failed standalone gateway query aborts discovery.</summary>
        /// <param name="mgm">Management whose UID may be updated.</param>
        /// <param name="restClientCP">Check Point client used for the lookup.</param>
        /// <param name="sessionId">Current management session identifier.</param>
        /// <param name="cancellationToken">Stops the gateway lookup.</param>
        /// <returns>A task that completes after the lookup and any resulting update.</returns>
        /// <exception cref="InvalidOperationException">A standalone management's gateway query fails.</exception>
        private async Task UpdateMgmUids(Management mgm, CheckPointClient restClientCP, string sessionId, CancellationToken cancellationToken)
        {
            string uid;
            if (mgm.DeviceType.Id == kMdsDeviceTypeId)
            {
                uid = await restClientCP.GetMdsUid(mgm);
            }
            else    // single management
            {
                uid = await GetMgmUid(restClientCP, sessionId, SuperManagement.Hostname, cancellationToken);
            }

            if (string.IsNullOrEmpty(uid))
            {
                Log.WriteWarning(Autodiscovery, $"UID lookup returned no value for Check Point management '{mgm.Name}'; keeping the stored UID and continuing discovery.");
                return;
            }
            mgm.Uid = uid;

            var vars = new { id = mgm.Id, uid = mgm.Uid, domainUid = mgm.DomainUid };
            _ = (await apiConnection.SendQueryAsync<ReturnId>(DeviceQueries.updateManagementUids, vars)).UpdatedId;
        }

        /// <summary>Creates a Check Point client and opens a session for the management.</summary>
        /// <param name="mgm">Management to authenticate against.</param>
        /// <returns>The session identifier and client.</returns>
        /// <exception cref="AuthenticationException">Authentication fails or returns no session.</exception>
        private async Task<(string, CheckPointClient)> LoginCp(Management mgm)
        {
            CheckPointClient restClientCP = CreateCheckPointClient(mgm);
            return (await LoginCp(mgm, restClientCP), restClientCP);
        }
        /// <summary>Opens a Check Point session with an existing client.</summary>
        /// <param name="mgm">Management and optional domain to authenticate against.</param>
        /// <param name="restClientCP">Check Point client to use.</param>
        /// <returns>The session identifier.</returns>
        /// <exception cref="AuthenticationException">Authentication fails or returns no session.</exception>
        private async Task<string> LoginCp(Management mgm, CheckPointClient restClientCP)
        {
            string? domainString = mgm.ConfigPath;
            if (mgm.DomainUid != null && mgm.DomainUid != "")
                domainString = mgm.DomainUid;
            RestResponse<CpSessionAuthInfo> sessionResponse = await restClientCP.AuthenticateUser(mgm.ImportCredential.ImportUser, mgm.ImportCredential.Secret, domainString);
            if (sessionResponse.StatusCode == HttpStatusCode.OK && sessionResponse.IsSuccessful && sessionResponse.Data != null && !string.IsNullOrEmpty(sessionResponse.Data.SessionId))
            {
                Log.WriteDebug(Autodiscovery, $"successful CP Manager login");
                return sessionResponse.Data.SessionId;
            }

            string errorTxtCatch = $"{SuperManagement.Name}";
            string errorTxt = $"error while logging in to {SuperManagement.Name}: {sessionResponse.ErrorMessage} ";
            if (string.IsNullOrEmpty(sessionResponse.Data?.SessionId))
            {
                errorTxt += $"could not authenticate to {SuperManagement.Name} - got empty session ID";
            }
            Log.WriteWarning(Autodiscovery, errorTxt);
            throw new AuthenticationException(errorTxtCatch);
        }

        private async Task<bool> LogoutCp(CheckPointClient restClientCP, string sessionId)
        {
            RestResponse<CpSessionAuthInfo> sessionResponse = await restClientCP.DeAuthenticateUser(@sessionId);
            if (sessionResponse.StatusCode == HttpStatusCode.OK)
            {
                Log.WriteDebug(Autodiscovery, $"successful CP Manager logout");
                return true;
            }
            else
            {
                Log.WriteWarning(Autodiscovery, $"error while logging out from CP Manager: {sessionResponse.ErrorMessage}");
                return false;
            }
        }

        /// <summary>Gets gateway devices for a domain, excluding Check Point management hosts and cluster members.</summary>
        /// <param name="restClientCP">Check Point client used for the gateway query.</param>
        /// <param name="sessionIdPerDomain">Session identifier for the selected domain.</param>
        /// <param name="cancellationToken">Stops the gateway query.</param>
        /// <returns>Gateway devices, or <see langword="null"/> if the query fails.</returns>
        private async Task<Device[]?> GetGateways(CheckPointClient restClientCP, string sessionIdPerDomain, CancellationToken cancellationToken)
        {
            List<CpDevice>? devList = await restClientCP.GetGateways(@sessionIdPerDomain, cancellationToken);
            if (devList == null)
            {
                return null;
            }

            List<Device> devices = [];

            // add devices to currentManagement
            foreach (CpDevice cpDev in devList)
            {
                if (cpDev.CpDevType != CheckpointHost && cpDev.CpDevType != CheckpointClusterMember)   // leave out the management host  "cluster-member" and cluster members "cluster-member"
                {
                    Device dev = new()
                    {
                        Name = cpDev.Name,
                        Uid = cpDev.Uid,
                        DeviceType = new DeviceType { Id = DeviceTypeIds.kCheckPointR8x } // CheckPoint GW
                    };
                    devices.Add(dev);
                }
            }
            return [.. devices];
        }

        /// <summary>Finds the management host UID among the devices visible in a domain.</summary>
        /// <param name="restClientCP">Check Point client for the gateway query.</param>
        /// <param name="sessionIdPerDomain">Session identifier for the domain.</param>
        /// <param name="mgmHostname">Hostname used to match the management device.</param>
        /// <param name="cancellationToken">Stops the gateway query.</param>
        /// <returns>The matching UID, or an empty string when no management host is listed.</returns>
        /// <exception cref="InvalidOperationException">The gateway query fails.</exception>
        protected async Task<string> GetMgmUid(CheckPointClient restClientCP, string sessionIdPerDomain, string mgmHostname, CancellationToken cancellationToken = default)
        {
            List<CpDevice>? devList = await restClientCP.GetGateways(sessionIdPerDomain, cancellationToken);
            if (devList == null)
            {
                throw new InvalidOperationException($"Could not retrieve gateways for Check Point management '{mgmHostname}'.");
            }

            string mgmIp = await IpOperations.DnsLookUp(mgmHostname);

            if (string.IsNullOrEmpty(mgmIp))
            {
                Log.WriteWarning(Autodiscovery, $"Could not resolve management host {mgmHostname} - using hostname instead");
                mgmIp = mgmHostname;
            }

            // Try to find a matching device by IP
            foreach (CpDevice cpDev in devList)
            {
                if (cpDev.CpDevType == CheckpointHost && cpDev.ManagementIp == mgmIp)
                {
                    return cpDev.Uid;
                }
            }

            // Fallback: return UID of the first checkpoint-host device
            var fallbackDevice = devList.FirstOrDefault(d => d.CpDevType == CheckpointHost);
            if (fallbackDevice != null)
            {
                Log.WriteWarning(Autodiscovery, $"No exact IP match for {mgmHostname}, falling back to first found checkpoint-host: {fallbackDevice.Name}");
                return fallbackDevice.Uid;
            }

            Log.WriteDebug(Autodiscovery, $"Did not find any checkpoint-host devices - could not set UID");
            return "";
        }

        /// <summary>Gets the Check Point management hosts visible in the session.</summary>
        /// <param name="restClientCP">Check Point client for the device query.</param>
        /// <param name="sessionId">Current session identifier.</param>
        /// <returns>The management hosts, possibly empty.</returns>
        /// <exception cref="InvalidOperationException">The device query fails.</exception>
        protected async Task<List<CpDevice>> GetManagers(CheckPointClient restClientCP, string sessionId)
        {
            List<CpDevice>? devList = await restClientCP.GetAllCpDevices(sessionId);
            if (devList == null)
            {
                throw new InvalidOperationException("Could not retrieve Check Point managers.");
            }
            List<CpDevice> mgmList = [.. devList.Where(d => d.CpDevType == CheckpointHost)];
            return mgmList;
        }

        protected static async Task<string> GetGlobalDomainUid(CheckPointClient restClientCP, string sessionIdPerDomain)
        {
            return await restClientCP.GetGlobalDomainUid(sessionIdPerDomain);
        }
    }
}
