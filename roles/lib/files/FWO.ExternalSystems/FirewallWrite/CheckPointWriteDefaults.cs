using FWO.Data.DeviceSpecificSettings;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>Shipped Check Point management API (web_api) calls for R8x and MDS.</summary>
    public static class CheckPointWriteDefaults
    {
        private const string kHostBody = """{"name":"@@OBJECT_NAME@@","ip-address":"@@IP@@","comments":"@@COMMENT@@"}""";
        private const string kNetworkBody = """{"name":"@@OBJECT_NAME@@","subnet":"@@SUBNET@@","mask-length":@@MASK_LENGTH@@,"comments":"@@COMMENT@@"}""";
        private const string kAddressRangeBody = """{"name":"@@OBJECT_NAME@@","ip-address-first":"@@IP@@","ip-address-last":"@@IP_END@@","comments":"@@COMMENT@@"}""";
        private const string kObjectNameBody = """{"name":"@@OBJECT_NAME@@"}""";
        private const string kServiceBody = """{"name":"@@SERVICE_NAME@@","port":"@@PORT_RANGE@@","comments":"@@COMMENT@@"}""";
        private const string kServiceNameBody = """{"name":"@@SERVICE_NAME@@"}""";
        // services of other protocols than TCP and UDP (e.g. ICMP, ESP) match the whole IP protocol
        private const string kProtocolServiceBody = """{"name":"@@SERVICE_NAME@@","ip-protocol":@@PROTOCOL_ID@@,"comments":"@@COMMENT@@"}""";
        private const string kRuleUidBody = """{"uid":"@@RULE_UID@@","layer":"@@LAYER_NAME@@"}""";

        // a time object valid from its start to its end, every day and all day; start now and end never take precedence
        private const string kTimeBody = """
            {"name":"@@TIME_NAME@@","start-now":"@@TIME_START_NOW@@","start":{"date":"@@TIME_START_DATE@@","time":"@@TIME_START_TIME@@"},
             "end-never":"@@TIME_END_NEVER@@","end":{"date":"@@TIME_END_DATE@@","time":"@@TIME_END_TIME@@"},"comments":"@@COMMENT@@"}
            """;

        private const string kRuleCreateBody = """
            {"layer":"@@LAYER_NAME@@","position":@@RULE_POSITION@@,"name":"@@RULE_NAME@@",
             "source":@@RULE_SOURCES@@,"destination":@@RULE_DESTINATIONS@@,"service":@@RULE_SERVICES@@,"time":@@RULE_TIMES@@,
             "action":"@@RULE_ACTION@@","track":{"type":"@@RULE_TRACKING@@"},"install-on":@@INSTALL_ON@@,"comments":"@@RULE_COMMENT@@"}
            """;

        // the time of a rule is only set when a task adds or removes a time object, so that other changes keep it
        private const string kRuleTimeModifyBody = """{"uid":"@@RULE_UID@@","layer":"@@LAYER_NAME@@","time":@@RULE_TIMES@@}""";

        // A rule to modify is written as its complete target state, as for every other vendor: set-access-rule accepts
        // only one action per field and call, so adding and removing at once ({"add":..,"remove":..}) is refused.
        private const string kRuleModifyBody = """
            {"uid":"@@RULE_UID@@","layer":"@@LAYER_NAME@@",
             "source":@@RULE_SOURCES@@,"destination":@@RULE_DESTINATIONS@@,"service":@@RULE_SERVICES@@}
            """;

        private const string kInstallPolicyBody = """
            {"policy-package":"@@POLICY_NAME@@","access":true,"threat-prevention":false,"targets":["@@GATEWAY_NAME@@"]}
            """;

        /// <summary>Shipped calls per operation.</summary>
        public static IReadOnlyDictionary<FirewallWriteOperation, FirewallWriteDefault> Operations { get; } =
            new Dictionary<FirewallWriteOperation, FirewallWriteDefault>
            {
                { FirewallWriteOperation.HostCreate, new("POST add-host", kHostBody) },
                { FirewallWriteOperation.HostModify, new("POST set-host", kHostBody) },
                { FirewallWriteOperation.HostDelete, new("POST delete-host", kObjectNameBody) },
                { FirewallWriteOperation.NetworkCreate, new("POST add-network", kNetworkBody) },
                { FirewallWriteOperation.NetworkModify, new("POST set-network", kNetworkBody) },
                { FirewallWriteOperation.NetworkDelete, new("POST delete-network", kObjectNameBody) },
                { FirewallWriteOperation.AddressRangeCreate, new("POST add-address-range", kAddressRangeBody) },
                { FirewallWriteOperation.AddressRangeModify, new("POST set-address-range", kAddressRangeBody) },
                { FirewallWriteOperation.AddressRangeDelete, new("POST delete-address-range", kObjectNameBody) },
                { FirewallWriteOperation.Ipv6HostCreate, new("POST add-host", kHostBody) },
                { FirewallWriteOperation.Ipv6HostModify, new("POST set-host", kHostBody) },
                { FirewallWriteOperation.Ipv6HostDelete, new("POST delete-host", kObjectNameBody) },
                { FirewallWriteOperation.Ipv6NetworkCreate, new("POST add-network", kNetworkBody) },
                { FirewallWriteOperation.Ipv6NetworkModify, new("POST set-network", kNetworkBody) },
                { FirewallWriteOperation.Ipv6NetworkDelete, new("POST delete-network", kObjectNameBody) },
                { FirewallWriteOperation.Ipv6AddressRangeCreate, new("POST add-address-range", kAddressRangeBody) },
                { FirewallWriteOperation.Ipv6AddressRangeModify, new("POST set-address-range", kAddressRangeBody) },
                { FirewallWriteOperation.Ipv6AddressRangeDelete, new("POST delete-address-range", kObjectNameBody) },
                { FirewallWriteOperation.ServiceCreate, new("POST add-service-@@PROTOCOL@@", kServiceBody) },
                { FirewallWriteOperation.ServiceModify, new("POST set-service-@@PROTOCOL@@", kServiceBody) },
                { FirewallWriteOperation.ServiceDelete, new("POST delete-service-@@PROTOCOL@@", kServiceNameBody) },
                { FirewallWriteOperation.ProtocolServiceCreate, new("POST add-service-other", kProtocolServiceBody) },
                { FirewallWriteOperation.ProtocolServiceModify, new("POST set-service-other", kProtocolServiceBody) },
                { FirewallWriteOperation.ProtocolServiceDelete, new("POST delete-service-other", kServiceNameBody) },
                { FirewallWriteOperation.GroupCreate, new("POST add-group", """{"name":"@@GROUP_NAME@@","members":@@MEMBERS@@,"comments":"@@COMMENT@@"}""") },
                { FirewallWriteOperation.GroupAddMembers, new("POST set-group", """{"name":"@@GROUP_NAME@@","members":{"add":@@MEMBERS_TO_ADD@@}}""") },
                { FirewallWriteOperation.GroupRemoveMembers, new("POST set-group", """{"name":"@@GROUP_NAME@@","members":{"remove":@@MEMBERS_TO_REMOVE@@}}""") },
                { FirewallWriteOperation.GroupDelete, new("POST delete-group", """{"name":"@@GROUP_NAME@@"}""") },
                { FirewallWriteOperation.ServiceGroupCreate, new("POST add-service-group", """{"name":"@@GROUP_NAME@@","members":@@MEMBERS@@,"comments":"@@COMMENT@@"}""") },
                { FirewallWriteOperation.ServiceGroupAddMembers, new("POST set-service-group", """{"name":"@@GROUP_NAME@@","members":{"add":@@MEMBERS_TO_ADD@@}}""") },
                { FirewallWriteOperation.ServiceGroupRemoveMembers, new("POST set-service-group", """{"name":"@@GROUP_NAME@@","members":{"remove":@@MEMBERS_TO_REMOVE@@}}""") },
                { FirewallWriteOperation.TimeCreate, new("POST add-time", kTimeBody) },
                { FirewallWriteOperation.TimeModify, new("POST set-time", kTimeBody) },
                { FirewallWriteOperation.TimeDelete, new("POST delete-time", """{"name":"@@TIME_NAME@@"}""") },
                { FirewallWriteOperation.RuleCreate, new("POST add-access-rule", kRuleCreateBody) },
                { FirewallWriteOperation.RuleModify, new("POST set-access-rule", kRuleModifyBody) },
                { FirewallWriteOperation.RuleTimeModify, new("POST set-access-rule", kRuleTimeModifyBody) },
                { FirewallWriteOperation.RuleDelete, new("POST delete-access-rule", kRuleUidBody) },
                { FirewallWriteOperation.Publish, new("POST publish", "{}") },
                { FirewallWriteOperation.InstallPolicy, new("POST install-policy", kInstallPolicyBody) }
            };
    }
}
