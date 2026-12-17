using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class DeviceType
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("version"), JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonProperty("manufacturer"), JsonPropertyName("manufacturer")]
        public string Manufacturer { get; set; } = "";

        [JsonProperty("isPureRoutingDevice"), JsonPropertyName("isPureRoutingDevice")]
        public bool IsPureRoutingDevice { get; set; }

        [JsonProperty("isManagement"), JsonPropertyName("isManagement")]
        public bool IsManagement { get; set; }

        /// <summary>
        /// Gets or sets whether the importer reads rule hits from managements of this type (rule hit import).
        /// </summary>
        [JsonProperty("supportsRuleHits"), JsonPropertyName("supportsRuleHits")]
        public bool SupportsRuleHits { get; set; }

        private static readonly List<int> LegacyDevTypeList =
        [
            2, // Netscreen 5.x-6.x
            4, // FortiGateStandalone 5ff
            5, // Barracuda Firewall Control Center Vx
            6, // phion netfence 3.x
            7, // Check Point R5x-R7x
            8  // JUNOS 10-21
        ];

        private static readonly Dictionary<int, int> SupermanagerMap = new()
        {  
            // Mgmt -> Supermgmt
            { 11, 12 }, // FortiADOM 5ff -> FortiManager 5ff
            { DeviceTypeIds.kCheckPointR8x, 13 },  // Check Point R8x -> Check Point MDS R8x
            { DeviceTypeIds.kFirepowerDomain, DeviceTypeIds.kFirepowerManagementCenter },
            { DeviceTypeIds.kPaloAltoManagement, DeviceTypeIds.kPaloAltoPanorama }
        };
        private static readonly Dictionary<int, int> SupermanagerGatewayMap = new()
        {  
            // Supermgmt -> Gateway
            { 12, 10},  // FortiManager 5ff-> FortiGate 5ff

            { 13, DeviceTypeIds.kCheckPointR8x },   // Check Point MDS R8x-> Check Point R8x (?)
            { DeviceTypeIds.kCheckPointR8x, DeviceTypeIds.kCheckPointR8x },   // Check Point R8x Mgr-> Check Point R8x Mgr
            { DeviceTypeIds.kFirepowerManagementCenter, DeviceTypeIds.kFirepowerGateway },
            { DeviceTypeIds.kPaloAltoPanorama, DeviceTypeIds.kPaloAltoFirewall },
            { kAzureManagementTypeId, kAzureFirewallTypeId }   // Azure 2022ff -> Azure Firewall 2022ff
        };

        /// <summary>
        /// Device type id of an Azure management (subscription with firewall policies).
        /// </summary>
        public const int kAzureManagementTypeId = 19;

        /// <summary>
        /// Device type id of an Azure Firewall gateway.
        /// </summary>
        public const int kAzureFirewallTypeId = 20;

        public static readonly IReadOnlyList<int> CheckPointManagerTypeIds =
        [
            13, DeviceTypeIds.kCheckPointR8x   // Check Point MDS R8x and Check Point R8x
        ];

        /// <summary>
        /// Super managements whose sub-managements and gateways cannot be discovered automatically (yet).
        /// </summary>
        private static readonly List<int> SupermanagersWithoutAutodiscovery =
        [
            DeviceTypeIds.kFirepowerManagementCenter,
            DeviceTypeIds.kPaloAltoPanorama
        ];

        private static readonly List<int> FortiManagers =
        [
            12   // FortiManager 5ff
        ];


        public DeviceType()
        { }

        public DeviceType(DeviceType deviceType)
        {
            Id = deviceType.Id;
            Name = deviceType.Name;
            Version = deviceType.Version;
            Manufacturer = deviceType.Manufacturer;
            IsPureRoutingDevice = deviceType.IsPureRoutingDevice;
            IsManagement = deviceType.IsManagement;
            SupportsRuleHits = deviceType.SupportsRuleHits;
        }

        public string NameVersion()
        {
            return Name + " " + Version;
        }

        public bool IsLegacyDevType()
        {
            return LegacyDevTypeList.Contains(Id);
        }

        public bool CanHaveDomain()
        {
            return !FortiManagers.Contains(Id);
        }

        public bool IsDummyRouter()
        {
            return Manufacturer == "DummyRouter";
        }

        public bool CanHaveSupermanager()
        {
            return SupermanagerMap.ContainsKey(Id);
        }

        public bool CanBeSupermanager()
        {
            return SupermanagerMap.ContainsValue(Id);
        }

        /// <summary>
        /// Whether the gateways (or sub-managements) of the management can be discovered automatically.
        /// </summary>
        /// <param name="mgmt">The management to check.</param>
        /// <returns>True for super managements, stand-alone Check Point managements and Azure managements.</returns>
        public bool CanBeAutodiscovered(Management mgmt)
        {
            return !IsUri(mgmt.Hostname) && !SupermanagersWithoutAutodiscovery.Contains(Id) && (SupermanagerMap.ContainsValue(Id)
                || (IsCheckPointManagerTypeId(Id) && mgmt.SuperManagerId == null)
                || Id == kAzureManagementTypeId);
        }

        /// <summary>
        /// Whether an autodiscovery (button or scheduled job) can run for the management: a super management
        /// with an autodiscovery implementation, or a management that can be autodiscovered.
        /// </summary>
        /// <param name="mgmt">The management to check.</param>
        /// <returns>True if the autodiscovery supports the management.</returns>
        public bool SupportsAutodiscovery(Management mgmt)
        {
            return (CanBeSupermanager() && !SupermanagersWithoutAutodiscovery.Contains(Id)) || CanBeAutodiscovered(mgmt);
        }

        public static bool IsCheckPointManagerTypeId(int deviceTypeId)
        {
            return CheckPointManagerTypeIds.Contains(deviceTypeId);
        }

        private static bool IsUri(string hostname)
        {
            return hostname.StartsWith("https://") || hostname.StartsWith("http://") || hostname.StartsWith("file://");
        }

        public int GetSupermanagerId()
        {
            return SupermanagerMap[Id];
        }

        public int GetManagementTypeId()
        {
            return SupermanagerMap.FirstOrDefault(x => x.Value == Id).Key;
        }

        public int GetGatewayTypeId()
        {
            return SupermanagerGatewayMap[Id];
        }

        public override string ToString()
        {
            return JsonConvert.SerializeObject(this);
        }
    }
}
