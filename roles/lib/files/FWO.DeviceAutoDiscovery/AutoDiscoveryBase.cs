using FWO.Api.Client;
using FWO.Basics;
using FWO.Data;
using FWO.Encryption;
using FWO.Logging;
using System.Text.Json;

namespace FWO.DeviceAutoDiscovery
{
    public class AutoDiscoveryBase
    {
        public Management SuperManagement { get; set; }
        protected readonly ApiConnection apiConnection;

        /// <summary>
        /// Whether the TLS certificate of the management API is checked (global setting for firewall connections).
        /// </summary>
        public bool CheckCertificates { get; }

        /// <summary>
        /// Creates an autodiscovery for the given super management.
        /// </summary>
        /// <param name="mgm">The super management to discover.</param>
        /// <param name="apiConn">Connection to the FWO API.</param>
        /// <param name="checkCertificates">Whether the TLS certificate of the management API is checked.</param>
        public AutoDiscoveryBase(Management mgm, ApiConnection apiConn, bool checkCertificates)
        {
            CheckCertificates = checkCertificates;
            SuperManagement = mgm;
            SuperManagement.ImportCredential.Secret = AesEnc.TryDecrypt(SuperManagement.ImportCredential.Secret, true,
                "AutoDiscovery", $"Could not decrypt secret in credential named '{SuperManagement.ImportCredential.Name}'.", true);
            apiConnection = apiConn;
        }

        /// <summary>
        /// Discovers the managements below the super management and returns the differences to the stored ones.
        /// </summary>
        /// <param name="cancellationToken">Stops the discovery before the next domain or ADOM; no differences are
        /// calculated then, as missing managements would otherwise be reported as deleted.</param>
        public virtual Task<List<Management>> Run(CancellationToken cancellationToken = default)
        {
            return SuperManagement.DeviceType.Name switch
            {
                "FortiManager" => new AutoDiscoveryFortiManager(SuperManagement, apiConnection, CheckCertificates).Run(cancellationToken),
                "CheckPoint" => new AutoDiscoveryCpMds(SuperManagement, apiConnection, CheckCertificates).Run(cancellationToken),
                "Check Point" => new AutoDiscoveryCpMds(SuperManagement, apiConnection, CheckCertificates).Run(cancellationToken),
                "Azure" => new AutoDiscoveryAzure(SuperManagement, apiConnection, CheckCertificates).Run(cancellationToken),
                _ => throw new NotSupportedException("SuperManager Type is not supported."),
            };
        }

        /// <summary>Compares discovered managements and gateways with their stored counterparts.</summary>
        /// <param name="discoveredManagements">Complete discovery results to compare.</param>
        /// <returns>The changes found between discovered and stored managements.</returns>
        /// <exception cref="DiscoveryProcessingException">The stored data cannot be read or compared.</exception>
        public async Task<List<Management>> GetDeltas(List<Management> discoveredManagements)
        {
            List<Management> deltaManagements = [];
            try
            {
                List<Management> existingManagements = await apiConnection.SendQueryAsync<List<Management>>(FWO.Api.Client.Queries.DeviceQueries.getManagementsDetails);
                AdoptExistingIdentities(discoveredManagements, existingManagements);

                bool compareManagementsByUid = SuperManagement.DeviceType.Name == "FortiManager";
                foreach (Management discoveredMgmt in discoveredManagements.Where(x => x.ConfigPath != "global"))
                {
                    DiscoverManagementDetails(discoveredMgmt, deltaManagements, existingManagements, discoveredManagements, compareManagementsByUid, compareManagementsByUid);
                }
                // deleted managements
                foreach (Management existMgmtDisregardingUid in existingManagements.Where(mgt => mgt.SuperManagerId == SuperManagement.Id && mgt.ConfigPath != "global"))
                {
                    Management? foundMgmt = FindManagementIfExist(existMgmtDisregardingUid, discoveredManagements, existingManagements, compareManagementsByUid);
                    if (foundMgmt == null && !existMgmtDisregardingUid.ImportDisabled)
                    {
                        existMgmtDisregardingUid.Delete = true;
                        deltaManagements.Add(existMgmtDisregardingUid);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exc)
            {
                Log.WriteError("Autodiscovery", $"GetDeltas Ran into exception: ", exc);
                throw new DiscoveryProcessingException("Could not calculate autodiscovery changes.", exc);
            }
            return deltaManagements;
        }

        /// <summary>
        /// Lets a discovery take over the identity of stored objects that the exact name and uid comparison
        /// would not recognize, so they are not reported as deleted and added again.
        /// </summary>
        /// <param name="discoveredManagements">The discovered managements, changed in place.</param>
        /// <param name="existingManagements">The managements stored in FWO.</param>
        protected virtual void AdoptExistingIdentities(List<Management> discoveredManagements, List<Management> existingManagements)
        { }

        private static void DiscoverManagementDetails(
            Management discoveredMgmt,
            List<Management> deltaManagements,
            List<Management> existingManagements,
            List<Management> discoveredManagements,
            bool compareDevicesByUidOnly,
            bool compareManagementsByUid)
        {
            Management? existMgmtDisregardingUid = FindManagementIfExist(discoveredMgmt, existingManagements, discoveredManagements, compareManagementsByUid);
            if (existMgmtDisregardingUid == null)
            {
                // new management
                discoveredMgmt.Delete = false;
                deltaManagements.Add(discoveredMgmt);
            }
            else
            {
                HandleChangedManagement(discoveredMgmt, existMgmtDisregardingUid, deltaManagements, compareDevicesByUidOnly);
            }
        }

        private static void HandleChangedManagement(
            Management discoveredMgmt,
            Management existMgmtDisregardingUid,
            List<Management> deltaManagements,
            bool compareDevicesByUidOnly)
        {
            Management changedMgmt = existMgmtDisregardingUid;
            changedMgmt.Delete = false;
            bool foundChange = false;
            List<Device> newDevs = [];
            // new devices in existing management
            foreach (Device discoveredDev in discoveredMgmt.Devices)
            {
                if (CheckDeviceNotInMgmt(discoveredDev, existMgmtDisregardingUid, compareDevicesByUidOnly) ||
                    discoveredDev.ImportDisabled)
                {
                    discoveredDev.Delete = false;
                    newDevs.Add(discoveredDev);
                    foundChange = true;
                }
            }

            // deleted devices in existing management
            foreach (Device existDev in existMgmtDisregardingUid.Devices)
            {
                if (CheckDeviceNotInMgmt(existDev, discoveredMgmt, compareDevicesByUidOnly) && !existDev.ImportDisabled)
                {
                    existDev.Delete = true;
                    newDevs.Add(existDev);
                    foundChange = true;
                }
            }
            changedMgmt.Devices = newDevs.ToArray();

            if (foundChange || changedMgmt.ImportDisabled)
            {
                deltaManagements.Add(changedMgmt);
            }
        }

        private static Management? FindManagementIfExist(Management mgm, List<Management> mgmtList,
            List<Management> sourceList, bool compareManagementsByUid)
        {
            if (compareManagementsByUid)
            {
                // fall back to ADOM name if the ADOM UID changed on the FortiManager
                return mgmtList.FirstOrDefault(m => ManagementUidMatches(m, mgm))
                    ?? mgmtList.FirstOrDefault(m => ManagementConfigPathMatches(m, mgm)
                        && !sourceList.Any(other => ManagementUidMatches(other, m)));
            }

            Management? existingManagement = mgmtList.FirstOrDefault(m => m.Equals(mgm));
            if (existingManagement != null)
            {
                return existingManagement;
            }
            return null;
        }

        /// <summary>
        /// Matches FortiManager child managements by ADOM UID within the same super manager.
        /// </summary>
        private static bool ManagementUidMatches(Management first, Management second)
        {
            return !string.IsNullOrEmpty(first.Uid) &&
                   !string.IsNullOrEmpty(second.Uid) &&
                   first.Uid.GenerousCompare(second.Uid) &&
                   first.SuperManagerId == second.SuperManagerId;
        }

        /// <summary>
        /// Matches FortiManager child managements by ADOM name (config path) within the same super manager.
        /// </summary>
        private static bool ManagementConfigPathMatches(Management first, Management second)
        {
            return !string.IsNullOrEmpty(first.ConfigPath) &&
                   first.ConfigPath == second.ConfigPath &&
                   first.SuperManagerId == second.SuperManagerId;
        }

        private static bool CheckDeviceNotInMgmt(Device dev, Management mgmt, bool compareDevicesByUidOnly)
        {
            if (compareDevicesByUidOnly)
            {
                if (mgmt.Devices.FirstOrDefault(devInMgt => DeviceUidMatches(devInMgt, dev)) != null)
                {
                    return false;
                }
                return true;
            }

            if (mgmt.Devices.FirstOrDefault(devInMgt => devInMgt.Equals(dev)) != null)
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Matches FortiManager gateways by non-empty UID.
        /// </summary>
        private static bool DeviceUidMatches(Device first, Device second)
        {
            return !string.IsNullOrEmpty(first.Uid) &&
                   !string.IsNullOrEmpty(second.Uid) &&
                   first.Uid.GenerousCompare(second.Uid);
        }

        protected virtual Management CreateManagement(Management superManagement, string domainName, string domainUid) { return new(); }

        /// <summary>
        /// Decides whether a domain name reported by the discovered manager may become the config path of a management.
        /// </summary>
        /// <remarks>
        /// The importer reads the config of a management whose config path is a URI (http, https, file) from that URI
        /// instead of the firewall API. A name chosen on the remote manager must never select such a source, so names
        /// containing "://" are skipped. Firewall managers do not allow such names for their domains anyway.
        /// </remarks>
        /// <param name="domainName">The domain or ADOM name reported by the manager.</param>
        /// <returns>True when the domain can be turned into a management.</returns>
        public static bool IsAcceptableDomainName(string? domainName)
        {
            if (domainName != null && domainName.Contains("://", StringComparison.Ordinal))
            {
                Log.WriteWarning("Autodiscovery", $"Skipping discovered domain '{domainName}': a name in URI form would " +
                    "make the importer read the config from that URI instead of the firewall API.");
                return false;
            }
            return true;
        }


        public List<ActionItem> ConvertToActions(List<Management> diffList)
        {
            List<ActionItem> actions = [];
            int counter = 0;
            try
            {
                foreach (Management changedMgmt in diffList)
                {
                    if (changedMgmt.Delete)
                    {
                        DeleteManagement(changedMgmt, actions, counter);
                    }
                    else if (changedMgmt.Id == 0)   // adding new management
                    {
                        AddManagement(changedMgmt, actions, counter);
                    }
                    else
                    {
                        ChangeManagement(changedMgmt, actions, counter);
                    }
                }
            }
            catch (Exception exc)
            {
                Log.WriteError("Autodiscovery", $"ConvertToActions Ran into exception: ", exc);
            }
            return actions;
        }

        private void DeleteManagement(Management changedMgmt, List<ActionItem> actions, int counter)
        {
            actions.Add(new ActionItem
            {
                Number = ++counter,
                Supermanager = SuperManagement.Name,
                ActionType = ActionCode.DeleteManagement.ToString(),
                ManagementId = changedMgmt.Id,
                DeviceId = null,
                JsonData = null
            });
            foreach (Device dev in changedMgmt.Devices)
            {
                actions.Add(new ActionItem
                {
                    Number = ++counter,
                    Supermanager = SuperManagement.Name,
                    ActionType = ActionCode.DeleteGateway.ToString(),
                    ManagementId = changedMgmt.Id,
                    DeviceId = dev?.Id,
                    JsonData = null
                });
            }
        }

        private void AddManagement(Management changedMgmt, List<ActionItem> actions, int counter)
        {
            DeviceType devtype;
            if (changedMgmt.DeviceType != null || changedMgmt.DeviceType?.Id == 0)
                devtype = changedMgmt.DeviceType;
            else
                devtype = new DeviceType() { Id = SuperManagement.DeviceType.GetManagementTypeId() };

            Management MgtVariables = new()
            {
                Hostname = SuperManagement.Hostname,
                ImportCredential = CreateCredentialReference(SuperManagement.ImportCredential),
                DebugLevel = SuperManagement.DebugLevel,
                Port = SuperManagement.Port,
                ImportDisabled = false,
                ForceInitialImport = true,
                HideInUi = false,
                ConfigPath = changedMgmt.ConfigPath,
                DomainUid = changedMgmt.DomainUid,
                Name = changedMgmt.Name,
                Uid = changedMgmt.Uid,
                DeviceType = devtype,
                SuperManagerId = SuperManagement.Id,
                IsSupermanager = changedMgmt.IsSupermanager
            };
            actions.Add(new ActionItem
            {
                Number = ++counter,
                Supermanager = SuperManagement.Name,
                ActionType = ActionCode.AddManagement.ToString(),
                ManagementId = null,
                DeviceId = null,
                JsonData = JsonSerializer.Serialize(MgtVariables)
            });

            foreach (Device dev in changedMgmt.Devices)
            {
                dev.DeviceType.Id = SuperManagement.DeviceType.GetGatewayTypeId();
                dev.Management.Id = 0;
                actions.Add(new ActionItem
                {
                    Number = ++counter,
                    Supermanager = SuperManagement.Name,
                    ActionType = ActionCode.AddGatewayToNewManagement.ToString(),
                    ManagementId = null,
                    DeviceId = null,
                    JsonData = JsonSerializer.Serialize(dev)
                });
            }
        }

        /// <summary>
        /// Returns a reference to the given credential without its secret.
        /// </summary>
        /// <remarks>
        /// The action data of a new management is stored in the alert and written to the log, while the super
        /// management holds the decrypted secret at this point. The autodiscovery dialog creates the management
        /// with the credential id only, so the secret must never be part of the action data.
        /// </remarks>
        /// <param name="credential">The credential of the super management.</param>
        /// <returns>A credential carrying only id and name.</returns>
        private static Credential CreateCredentialReference(Credential credential)
        {
            return new Credential
            {
                Id = credential.Id,
                Name = credential.Name
            };
        }

        private void ChangeManagement(Management changedMgmt, List<ActionItem> actions, int counter)
        {
            if (changedMgmt.ImportDisabled)
            {
                actions.Add(new ActionItem
                {
                    Number = ++counter,
                    Supermanager = SuperManagement.Name,
                    ActionType = ActionCode.ReactivateManagement.ToString(),
                    ManagementId = changedMgmt.Id,
                    DeviceId = null,
                    JsonData = null
                });
            }
            foreach (Device dev in changedMgmt.Devices)
            {
                if (dev.Delete)
                {
                    actions.Add(new ActionItem
                    {
                        Number = ++counter,
                        Supermanager = SuperManagement.Name,
                        ActionType = ActionCode.DeleteGateway.ToString(),
                        ManagementId = changedMgmt.Id,
                        DeviceId = dev.Id,
                        JsonData = null
                    });
                }
                else if (dev.ImportDisabled)
                {
                    actions.Add(new ActionItem
                    {
                        Number = ++counter,
                        Supermanager = SuperManagement.Name,
                        ActionType = ActionCode.ReactivateGateway.ToString(),
                        ManagementId = changedMgmt.Id,
                        DeviceId = dev.Id,
                        JsonData = null
                    });
                }
                else
                {
                    dev.DeviceType.Id = SuperManagement.DeviceType.GetGatewayTypeId();
                    dev.Management.Id = changedMgmt.Id;
                    actions.Add(new ActionItem
                    {
                        Number = ++counter,
                        Supermanager = SuperManagement.Name,
                        ActionType = ActionCode.AddGatewayToExistingManagement.ToString(),
                        ManagementId = changedMgmt.Id,
                        DeviceId = null,
                        JsonData = JsonSerializer.Serialize(dev)
                    });
                }
            }
        }
    }
}
