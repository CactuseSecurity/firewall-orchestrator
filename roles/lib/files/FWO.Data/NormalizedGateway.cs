using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class NormalizedGateway
    {
        [JsonProperty(nameof(Uid)), JsonPropertyName(nameof(Uid))]
        public string? Uid { get; set; }

        [JsonProperty(nameof(Name)), JsonPropertyName(nameof(Name))]
        public string? Name { get; set; }

        [JsonProperty(nameof(Routing)), JsonPropertyName(nameof(Routing))]
        public object[] Routing { get; set; } = [];

        [JsonProperty(nameof(Interfaces)), JsonPropertyName(nameof(Interfaces))]
        public object[] Interfaces { get; set; } = [];

        [JsonProperty(nameof(RulebaseLinks)), JsonPropertyName(nameof(RulebaseLinks))]
        public NormalizedRulebaseLink[] RulebaseLinks { get; set; } = [];

        [JsonProperty(nameof(GlobalPolicyUid)), JsonPropertyName(nameof(GlobalPolicyUid))]
        public string? GlobalPolicyUid { get; set; }

        [JsonProperty(nameof(EnforcedPolicyUids)), JsonPropertyName(nameof(EnforcedPolicyUids))]
        public string[]? EnforcedPolicyUids { get; set; }

        [JsonProperty(nameof(EnforcedNatPolicyUids)), JsonPropertyName(nameof(EnforcedNatPolicyUids))]
        public string[]? EnforcedNatPolicyUids { get; set; }

        [JsonProperty(nameof(ImportDisabled)), JsonPropertyName(nameof(ImportDisabled))]
        public bool ImportDisabled { get; set; }

        [JsonProperty(nameof(ShowInUI)), JsonPropertyName(nameof(ShowInUI))]
        public bool ShowInUI { get; set; }

        public static NormalizedGateway FromDevice(Device device)
        {
            return new NormalizedGateway
            {
                Uid = device.Uid,
                Name = device.Name,
                Routing = [], // TODO: implement (see #3645)
                Interfaces = [], // TODO: implement (see #3645)
                RulebaseLinks = [.. device.RulebaseLinks.Select(NormalizedRulebaseLink.FromRulebaseLink)],
                GlobalPolicyUid = device.GlobalRulebaseUid,
                EnforcedPolicyUids = [], // TODO: implement (see #3645)
                EnforcedNatPolicyUids = [], // TODO: implement - property not available in Device (see #3645)
                ImportDisabled = device.ImportDisabled,
                ShowInUI = !device.HideInUi
            };
        }
    }
}
