using System.Collections.Immutable;
using FWO.Data.DeviceSpecificSettings;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Shipped Akamai Guardicore Segmentation calls, all of REST API v4.0 except the login, for which v3.0 is the only
    /// version. Groups are written as labels with IP criteria (dynamic IP labels): a label that does not exist yet is
    /// created with the template of <see cref="FirewallWriteOperation.LabelWrite"/>; the criteria of an existing label are
    /// replaced by the client through the bulk update (override, not append), and a label value is deleted by its id,
    /// which the client looks up. Label keys are never deleted.
    /// Rules are written to the Allow section, one rule per protocol of a connection, see <see cref="GuardicoreWriteClient"/>:
    /// <see cref="FirewallWriteOperation.RuleCreate"/> creates a rule (an existing rule of the connection with the same
    /// protocol is replaced by PUT on its path with the same body), <see cref="FirewallWriteOperation.RuleDelete"/> deletes a
    /// rule by its id (POST on <see cref="kRuleDeletePath"/>, the API offers no DELETE for rules), which the client looks up,
    /// and <see cref="FirewallWriteOperation.Publish"/> publishes the changed policy as a new revision.
    /// </summary>
    public static class GuardicoreWriteDefaults
    {
        /// <summary>Path of the label list, filtered by key and value to find a label.</summary>
        public const string kLabelsPath = "/api/v4.0/labels";

        /// <summary>Path of the bulk label creation.</summary>
        public const string kLabelsBulkPath = "/api/v4.0/labels/bulk";

        /// <summary>Path of the asset list (paged), from which the assets of the app servers of an app get its App label.</summary>
        public const string kAssetsPath = "/api/v4.0/assets";

        /// <summary>Query parameter naming the first object of a page of the asset list, which knows no older name.</summary>
        public const string kAssetPageStartParameter = "start_at";

        /// <summary>Query parameter naming the page size of the asset list.</summary>
        public const string kAssetPageSizeParameter = "max_results";

        /// <summary>Path of the login; Guardicore offers the login in REST API v3.0 only.</summary>
        public const string kAuthenticatePath = "/api/v3.0/authenticate";

        /// <summary>Path of the segmentation rules: listed (paged) and created; with the rule id appended read or changed.</summary>
        public const string kRulesPath = "/api/v4.0/visibility/policy/rules";

        /// <summary>Path that deletes a segmentation rule by POST with the rule id appended; the deletion is published with the next revision.</summary>
        public const string kRuleDeletePath = kRulesPath + "/delete";

        /// <summary>Path that takes back the deletion of a segmentation rule not yet published, by POST with the rule id appended.</summary>
        public const string kRuleUndeletePath = kRulesPath + "/undelete";

        /// <summary>
        /// Path that reverts a segmentation rule to its published version by POST with the rule id appended. It undoes the
        /// replacement of a published rule: Centra v52.8 rejects some rule edits that would restore the rule, such as any
        /// edit with ICMP matches (it does not accept the ICMP version it lists) or one that brings back the assets of a side.
        /// </summary>
        public const string kRuleRevertPath = kRulesPath + "/revert";

        /// <summary>
        /// Query parameters naming the first object of a page of the label and rule lists: start_at as documented for API
        /// v4.0, offset for older releases. The label groups list only reads offset, see <see cref="kLabelGroupPageStartParameter"/>.
        /// </summary>
        public static readonly ImmutableArray<string> PageStartParameters = ["start_at", "offset"];

        /// <summary>Query parameters naming the page size of the label and rule lists: max_results as documented, limit for older releases.</summary>
        public static readonly ImmutableArray<string> PageSizeParameters = ["max_results", "limit"];

        /// <summary>
        /// Status of a deleted asset: Centra keeps deleted assets in the asset list, without labels. The status filter of
        /// the list takes one value only, so the client reads all assets and leaves out the deleted ones.
        /// </summary>
        public const string kAssetStatusDeleted = "deleted";

        /// <summary>
        /// Query parameter of the label list that caps the criteria returned per label. Without it, Centra returns at most
        /// 128 criteria per label, while its criteria counters name the real number.
        /// </summary>
        public const string kCriteriaLimitParameter = "criteria_limit";

        /// <summary>Criteria limit far above any real label, so that the label list returns all criteria of a label.</summary>
        public const int kCriteriaLimit = 100000;

        /// <summary>
        /// Path of the label groups list (paged), read before a revision that publishes all unpublished changes, to find
        /// unpublished label group changes of others.
        /// </summary>
        public const string kLabelGroupsPath = "/api/v4.0/label-groups";

        /// <summary>Query parameter naming the first object of a page of the label groups list.</summary>
        public const string kLabelGroupPageStartParameter = "offset";

        /// <summary>Query parameter naming the page size of the label groups list.</summary>
        public const string kLabelGroupPageSizeParameter = "limit";

        /// <summary>Path of the policy revisions; a new revision publishes the changed rules.</summary>
        public const string kRevisionsPath = "/api/v4.0/visibility/policy/revisions";

        /// <summary>
        /// Field of the publish body that restricts a revision to the named rulesets. Centra v52.8 knows it, v51.15 rejects
        /// it as an unknown field (400 {"message":{"json":{"rulesets":["Unknown field."]}}}).
        /// </summary>
        public const string kRulesetsField = "rulesets";

        /// <summary>Field of the publish answer that holds the number of the new revision.</summary>
        public const string kRevisionField = "revision";

        /// <summary>Section of the policy FWO writes its rules to.</summary>
        public const string kAllowSection = "ALLOW";

        /// <summary>
        /// Name of the rulebase the importer gives the rules of the Allow section: section number and name, followed by the
        /// ruleset (e.g. "04 Allow APP-1234"), see get_rulebase_name of the Guardicore importer.
        /// </summary>
        public const string kAllowRulebaseName = "04 Allow";

        /// <summary>
        /// Whether an imported rulebase holds allow rules: its name is the allow rulebase name of the vendor (Guardicore
        /// "04 Allow" by default, Illumio "3 Allow", see <see cref="FirewallVendorProfile.AllowRulebaseName"/>), optionally
        /// followed by the ruleset.
        /// </summary>
        public static bool IsAllowRulebase(string rulebaseName, string allowRulebaseName = kAllowRulebaseName)
        {
            ArgumentNullException.ThrowIfNull(rulebaseName);
            ArgumentNullException.ThrowIfNull(allowRulebaseName);
            return rulebaseName == allowRulebaseName || rulebaseName.StartsWith(allowRulebaseName + " ", StringComparison.Ordinal);
        }

        private const string kLabelCreateBody = """[{"key":"@@LABEL_KEY@@","value":"@@LABEL_VALUE@@","criteria":@@LABEL_CRITERIA@@}]""";

        /// <summary>
        /// A rule of one protocol in the Allow section: the ruleset names the app (see GuardicoreRulesets), the comment is the connection marker. The
        /// sides name labels by "key: value", which the client replaces by the label ids.
        /// </summary>
        private const string kRuleBody =
            """{"section_position":"ALLOW","action":"@@RULE_ACTION@@","enabled":true,"ruleset_name":"@@RULE_NAME@@","comments":"@@RULE_COMMENT@@","ip_protocols":["@@RULE_PROTOCOL@@"],"ports":@@RULE_PORTS@@,"port_ranges":@@RULE_PORT_RANGES@@,"source":@@RULE_SOURCES@@,"destination":@@RULE_DESTINATIONS@@}""";

        private const string kPublishBody = """{"comments":"FWO ticket @@TICKET_ID@@, task @@TASK_NUMBER@@"}""";

        /// <summary>Shipped calls per operation.</summary>
        public static IReadOnlyDictionary<FirewallWriteOperation, FirewallWriteDefault> Operations { get; } =
            new Dictionary<FirewallWriteOperation, FirewallWriteDefault>
            {
                { FirewallWriteOperation.LabelWrite, new($"POST {kLabelsBulkPath}", kLabelCreateBody) },
                { FirewallWriteOperation.LabelDelete, new($"DELETE {kLabelsPath}/@@LABEL_ID@@", "") },
                { FirewallWriteOperation.RuleCreate, new($"POST {kRulesPath}", kRuleBody) },
                { FirewallWriteOperation.RuleDelete, new($"POST {kRuleDeletePath}/@@RULE_ID@@", "") },
                { FirewallWriteOperation.Publish, new($"POST {kRevisionsPath}", kPublishBody) }
            };
    }
}
