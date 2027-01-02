using FWO.Data.DeviceSpecificSettings;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Shipped Illumio Core (PCE) calls of REST API v2. The paths are relative to the org (<c>/orgs/{org id}</c>, the org id
    /// taken from the config path of the management, org 1 if it is empty), which the client puts in front. Groups are
    /// written as IP lists in the draft policy, named "key: value" like the dynamic IP labels of Guardicore (see
    /// <see cref="FWO.Data.Labelling.DynamicIpLabel"/>): an IP list that does not exist yet is created with the template of
    /// <see cref="FirewallWriteOperation.LabelWrite"/>, marked as FWO's by its external data set; the client changes the
    /// entries of an existing IP list (PUT of ip_ranges) and deletes it by its id, which it looks up, but only IP lists FWO
    /// created. <see cref="FirewallWriteOperation.Publish"/> provisions exactly the IP lists the task changed or found with
    /// a pending draft change (the client adds them as change_subset), so that drafts of IP lists FWO did not create stay
    /// unprovisioned.
    /// Rules of modelled connections are written to the draft rule set of the app (named like the Guardicore rulesets, see
    /// <see cref="GuardicoreRulesets"/>, scoped to the App label of the app, created as FWO's if missing), one rule per
    /// connection with its marker as description, see <see cref="IllumioWriteClient"/>:
    /// <see cref="FirewallWriteOperation.RuleCreate"/> creates the rule in the rule set (an existing rule of the connection
    /// is changed by PUT on its href with the same body), <see cref="FirewallWriteOperation.RuleDelete"/> deletes a rule by
    /// the ids of its rule set and itself, which the client looks up. Rules take no addresses, so the addresses of a rule side
    /// go to an IP list of the rule (see <see cref="AddressListName"/>); app roles, app zones and network areas are their IP
    /// lists. The rule sides name IP lists by name, which the client replaces by their hrefs.
    /// </summary>
    public static class IllumioWriteDefaults
    {
        /// <summary>Path of the REST API, the base url of the client.</summary>
        public const string kApiBasePath = "/api/v2";

        /// <summary>Path of the IP lists of the draft policy, relative to the org.</summary>
        public const string kIpListsPath = "/sec_policy/draft/ip_lists";

        /// <summary>Path that provisions the draft policy (POST) and lists the policy versions, relative to the org.</summary>
        public const string kProvisionPath = "/sec_policy";

        /// <summary>Path that reverts the draft changes of a change subset (PUT), relative to the org.</summary>
        public const string kRevertPath = "/sec_policy/delete";

        /// <summary>Path of the rule sets of the draft policy, relative to the org; their rules are returned with them.</summary>
        public const string kRuleSetsPath = "/sec_policy/draft/rule_sets";

        /// <summary>Path of the workloads of an org, which carry labels (no draft: label changes apply at once).</summary>
        public const string kWorkloadsPath = "/workloads";

        /// <summary>Path of the labels, relative to the org; labels have no draft, a new label applies at once.</summary>
        public const string kLabelsPath = "/labels";

        /// <summary>
        /// Key of the App label that scopes the rule set of an app if no App label key is configured (appLabelKey): the app
        /// dimension of Illumio.
        /// </summary>
        public const string kAppLabelKey = "app";

        /// <summary>The key of the App labels on a PCE: the configured key, or else <see cref="kAppLabelKey"/>.</summary>
        /// <param name="configuredKey">The configured App label key (appLabelKey); may be empty.</param>
        public static string AppLabelKeyOrDefault(string? configuredKey)
        {
            string key = configuredKey?.Trim() ?? "";
            return key.Length > 0 ? key : kAppLabelKey;
        }

        /// <summary>
        /// Name the importer gives the rulebases of the allow rules, followed by the rule set (e.g. "3 Allow APP-1234"), see
        /// normalize_rule_set of the Illumio importer.
        /// </summary>
        public const string kAllowRulebaseName = "3 Allow";

        /// <summary>Ending of the name of the IP list holding the addresses of the consumers of a rule.</summary>
        public const string kConsumersListSuffix = " consumers";

        /// <summary>Ending of the name of the IP list holding the addresses of the providers of a rule.</summary>
        public const string kProvidersListSuffix = " providers";

        /// <summary>External data set by which FWO marks the IP lists it created; only these are changed and deleted.</summary>
        public const string kExternalDataSet = "FWO";

        /// <summary>Field of an IP list naming the external data set it belongs to.</summary>
        public const string kExternalDataSetField = "external_data_set";

        /// <summary>Field of an IP list with its key in the external data set: FWO writes the name of the list.</summary>
        public const string kExternalDataReferenceField = "external_data_reference";

        private const string kIpListCreateBody =
            """{"name":"@@GROUP_NAME@@","description":"@@COMMENT@@","ip_ranges":@@LABEL_CRITERIA@@,"external_data_set":"FWO","external_data_reference":"@@GROUP_NAME@@"}""";

        private const string kProvisionBody = """{"update_description":"FWO ticket @@TICKET_ID@@, task @@TASK_NUMBER@@"}""";

        /// <summary>
        /// An allow rule of a modelled connection: the description is the connection marker, consumers are the source and
        /// providers the destination (IP lists named by name and labels by key and value, which the client replaces by their
        /// hrefs), the ingress services hold protocol and ports. unscoped_consumers makes the rule an extra-scope rule for
        /// consumers of labels without the App label of the scope; IP lists are not restricted by the scope.
        /// </summary>
        private const string kRuleBody =
            """{"description":"@@RULE_COMMENT@@","enabled":true,"consumers":@@RULE_SOURCES@@,"providers":@@RULE_DESTINATIONS@@,"ingress_services":@@RULE_SERVICES@@,"unscoped_consumers":@@RULE_UNSCOPED_CONSUMERS@@,"resolve_labels_as":{"consumers":["workloads"],"providers":["workloads"]}}""";

        /// <summary>Shipped calls per operation.</summary>
        public static IReadOnlyDictionary<FirewallWriteOperation, FirewallWriteDefault> Operations { get; } =
            new Dictionary<FirewallWriteOperation, FirewallWriteDefault>
            {
                { FirewallWriteOperation.LabelWrite, new($"POST {kIpListsPath}", kIpListCreateBody) },
                { FirewallWriteOperation.LabelDelete, new($"DELETE {kIpListsPath}/@@LABEL_ID@@", "") },
                { FirewallWriteOperation.RuleCreate, new($"POST {kRuleSetsPath}/@@RULESET_ID@@/sec_rules", kRuleBody) },
                { FirewallWriteOperation.RuleDelete, new($"DELETE {kRuleSetsPath}/@@RULESET_ID@@/sec_rules/@@RULE_ID@@", "") },
                { FirewallWriteOperation.Publish, new($"POST {kProvisionPath}", kProvisionBody) }
            };

        /// <summary>
        /// Name of the IP list holding the addresses (app servers, networks) of one side of the rule of a connection, e.g.
        /// "FWOC12 consumers": rules take no addresses. The list belongs to the rule and is deleted with it.
        /// </summary>
        /// <param name="marker">Connection marker, e.g. "FWOC12".</param>
        /// <param name="consumers">True for the consumers (source), false for the providers (destination).</param>
        public static string AddressListName(string marker, bool consumers) => marker + (consumers ? kConsumersListSuffix : kProvidersListSuffix);
    }
}
