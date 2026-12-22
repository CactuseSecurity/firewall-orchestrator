using FWO.Data;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Policy package and first access layer of a gateway, taken from its imported rulebase links: the policy link points to
    /// the package (Check Point), the domain link below a global policy - or else the first ordered link from the package -
    /// to the first local access layer. A domain imported without its MDS links the global layers of its policy as local
    /// ordered layers of the package, so there the ordered link leads to a global layer, which the domain cannot write to.
    /// Null where the import has no such link. A global policy with several layers has a placeholder, and so a domain link,
    /// in each of them; the links carry no order, so the first layer is then ambiguous (<see cref="IsFirstLayerAmbiguous"/>)
    /// and is not guessed.
    /// </summary>
    public sealed record FirewallGatewayRulebases(string? PolicyName, string? FirstLayerName, bool IsFirstLayerAmbiguous = false)
    {
        private const int kLinkTypeOrdered = 2;
        private const int kLinkTypeDomain = 5;
        private const int kLinkTypePolicy = 7;

        /// <summary>No rulebase information, e.g. for a task without gateway.</summary>
        public static FirewallGatewayRulebases None { get; } = new(null, null);

        /// <summary>Derives package and first layer from the current, local rulebase links of one gateway.</summary>
        public static FirewallGatewayRulebases FromLinks(IEnumerable<RulebaseLink> links)
        {
            ArgumentNullException.ThrowIfNull(links);
            List<RulebaseLink> localLinks = [.. links.Where(link => !link.IsGlobal && link.ToRulebase != null)];
            RulebaseLink? policyLink = localLinks.FirstOrDefault(link => link.LinkType == kLinkTypePolicy
                && link.FromRulebaseId == null && link.FromRuleId == null);
            long? policyRulebaseId = policyLink?.ToRulebase?.Id;
            List<RulebaseLink> domainLinks = [.. localLinks.Where(link => link.LinkType == kLinkTypeDomain)];
            int domainLayerCount = domainLinks.Select(link => link.ToRulebase!.Id).Distinct().Count();
            if (domainLayerCount > 1)
            {
                return new FirewallGatewayRulebases(NameOf(policyLink), null, true);
            }
            RulebaseLink? layerLink = domainLinks.FirstOrDefault();
            layerLink ??= localLinks.FirstOrDefault(link => link.LinkType == kLinkTypeOrdered
                && policyRulebaseId != null && link.FromRulebaseId == policyRulebaseId);
            return new FirewallGatewayRulebases(NameOf(policyLink), NameOf(layerLink));
        }

        private static string? NameOf(RulebaseLink? link) =>
            string.IsNullOrWhiteSpace(link?.ToRulebase?.Name) ? null : link.ToRulebase.Name;
    }
}
