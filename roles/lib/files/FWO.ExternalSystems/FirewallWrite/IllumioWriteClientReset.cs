using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The removal of FWO's objects from a test management on an Illumio PCE (danger zone):
    /// <list type="bullet">
    /// <item>the rules with a connection marker in the rule sets FWO created (external data set FWO); rules without marker,
    /// and the rules of other rule sets, stay,</item>
    /// <item>the rule sets FWO created that hold no other rule (allow, deny or iptables rule),</item>
    /// <item>the IP lists FWO created that no remaining rule uses,</item>
    /// <item>optionally, the labels FWO created (App labels) are taken off the workloads, unless a remaining rule set or rule
    /// uses them; the labels themselves stay.</item>
    /// </list>
    /// Rules, rule sets and IP lists are deleted in the draft policy, and exactly these changes are provisioned (change
    /// subset), so that draft changes of others stay unprovisioned. If provisioning fails, the deletions are reverted. Nothing
    /// is deleted in a rule set with draft changes that are not provisioned, nor an IP list with such changes, as provisioning
    /// or reverting the deletion would publish or discard them.
    /// Workload labels have no draft and are changed after the provisioning. Which rule sets and rules remain is read from the
    /// PCE then, so that a failed provisioning or a rule set that had to stay keeps its workloads, whatever the reason.
    /// </summary>
    public partial class IllumioWriteClient : ITestManagementResetClient
    {
        private const string kResetTarget = "removal of FWO's objects";
        private const string kIpListsDescription = "the draft IP lists";
        private const string kLabelsDescription = "the labels";
        private const string kIpListField = "ip_list";
        private const string kVersionField = "version";
        private const string kUpdateDescriptionField = "update_description";
        private const string kNotPreviewedRulesReason = "The rule set holds rules that were not previewed; only the previewed rules were deleted.";
        private const string kUsedIpListReason = "A remaining rule uses the IP list.";
        private const string kPendingRuleSetReason = "The rule set has draft changes that are not provisioned, which provisioning or reverting the " +
            "deletion would publish or discard; provision or revert them in the PCE, then remove the objects again.";
        private const string kPendingIpListReason = "The IP list has draft changes that are not provisioned, which reverting a failed deletion " +
            "would discard; provision or revert them in the PCE, then remove the objects again.";
        private const string kUsedLabelReason = "A rule set or rule that remains uses a label of the workload and would no longer apply to it; remove that " +
            "rule set or rule first, then remove the objects again.";
        private const string kUnknownLabelUseReason = "Whether a remaining rule uses a label of the workload could not be checked, so the labels were left alone:";
        private const string kDenyRulesField = "deny_rules";
        private const string kIpTablesRulesField = "ip_tables_rules";

        /// <summary>The collections of rules of a rule set: allow rules (FWO writes only these), deny rules and iptables rules.</summary>
        private static readonly IReadOnlyList<string> RuleCollections = new List<string> { kRulesField, kDenyRulesField, kIpTablesRulesField }.AsReadOnly();

        /// <summary>A planned rule: the object, the href and pending change (update type) of its rule set, and its own pending change.</summary>
        private sealed record PlannedRule(TestResetObject Item, string RuleSetHref, string RuleSetPendingChange, string PendingChange)
        {
            /// <summary>Whether the rule only exists in the draft policy, so that a revert cannot restore it.</summary>
            public bool DraftOnly => RuleSetPendingChange == kUpdateTypeCreate || PendingChange == kUpdateTypeCreate;
        }

        /// <summary>A planned rule set: the object, the hrefs of its rules, and its pending change.</summary>
        private sealed record PlannedRuleSet(TestResetObject Item, List<string> RuleHrefs, string PendingChange);

        /// <summary>A planned IP list, or another object without children: the object and its pending change.</summary>
        private sealed record PlannedObject(TestResetObject Item, string PendingChange);

        /// <summary>A planned workload: the object, the labels taken off it, and the labels it keeps.</summary>
        private sealed record PlannedWorkload(TestResetObject Item, List<string> TakenLabelHrefs, List<string> KeptLabelHrefs);

        /// <summary>The objects FWO wrote to the PCE, and the rules that are not pending deletion.</summary>
        private sealed class ResetPlan
        {
            public List<PlannedRule> Rules { get; } = [];
            public List<PlannedRuleSet> RuleSets { get; } = [];
            public List<PlannedObject> IpLists { get; } = [];
            public List<PlannedWorkload> Workloads { get; } = [];
            public List<JsonObject> LiveRules { get; } = [];

            /// <summary>The hrefs of FWO's rule sets with draft changes that are not provisioned; nothing in them is deleted.</summary>
            public HashSet<string> PendingRuleSets { get; } = new(StringComparer.Ordinal);

            public List<TestResetObject> All() =>
                [.. Rules.Select(rule => rule.Item), .. RuleSets.Select(ruleSet => ruleSet.Item), .. IpLists.Select(ipList => ipList.Item),
                    .. Workloads.Select(workload => workload.Item)];
        }

        /// <summary>What a removal did so far.</summary>
        private sealed class ResetOutcome
        {
            public List<TestResetObject> Deleted { get; } = [];
            /// <summary>The deleted objects a revert of the draft policy restores, i.e. all but the draft-only ones.</summary>
            public List<TestResetObject> Revertible { get; } = [];
            public List<TestResetFailure> Failed { get; } = [];
            public HashSet<string> DeletedRuleHrefs { get; } = [];
            public List<string> ChangedRuleSets { get; } = [];
            public List<string> ChangedIpLists { get; } = [];
            public string Note { get; set; } = "";
        }

        /// <inheritdoc/>
        public async Task<List<TestResetObject>> ResetCandidates(string connectionMarker, bool removeAppLabels)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionMarker);
            return (await PlanReset(ResetRequest(), connectionMarker, removeAppLabels)).All();
        }

        /// <inheritdoc/>
        public async Task<TestManagementResetResult> Reset(string connectionMarker, IReadOnlyCollection<string> objectIds, string description)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionMarker);
            ArgumentNullException.ThrowIfNull(objectIds);
            HashSet<string> requested = [.. objectIds];
            RenderedFirewallRequest request = ResetRequest();
            bool workloadsRequested = requested.Any(id => id.StartsWith(orgPath + IllumioWriteDefaults.kWorkloadsPath + "/", StringComparison.Ordinal));
            ResetPlan plan = await PlanReset(request, connectionMarker, workloadsRequested);
            ResetOutcome outcome = new();
            await DeleteRuleSetsAndRules(plan, requested, outcome);
            await DeleteIpLists(plan, requested, outcome);
            await ProvisionReset(request, description, outcome);
            await TakeLabelsOffWorkloads(request, plan, requested, outcome);
            int skipped = requested.Count - plan.All().Count(item => requested.Contains(item.Id));
            string message = $"Deleted {outcome.Deleted.Count} object(s) of FWO on '{Management.Name}', {outcome.Failed.Count} failed, {skipped} skipped " +
                $"(no object of FWO, or not found).{outcome.Note}";
            if (outcome.Failed.Count == 0)
            {
                Log.WriteInfo(kLogCategory, message);
            }
            else
            {
                Log.WriteWarning(kLogCategory, message);
            }
            return new TestManagementResetResult(outcome.Failed.Count == 0, outcome.Deleted, outcome.Failed, skipped, message);
        }

        private RenderedFirewallRequest ResetRequest() => new()
        {
            Step = new FirewallWriteStep(FirewallWriteOperation.RuleDelete) { TargetName = kResetTarget },
            Method = "DELETE",
            Path = orgPath
        };

        /// <summary>Reads the objects FWO wrote to the PCE.</summary>
        private async Task<ResetPlan> PlanReset(RenderedFirewallRequest request, string connectionMarker, bool removeAppLabels)
        {
            ResetPlan plan = new();
            foreach (JsonObject ruleSet in await ReadCollection(request, orgPath + IllumioWriteDefaults.kRuleSetsPath, [], kRuleSetsDescription))
            {
                PlanRuleSet(plan, ruleSet, connectionMarker);
            }
            HashSet<string> usedIpLists = IpListsUsedBy(plan.LiveRules.Where(rule => !plan.Rules.Exists(planned => planned.Item.Id == RuleHref(rule))));
            List<JsonObject> ipLists = await ReadCollection(request, orgPath + IllumioWriteDefaults.kIpListsPath, [], kIpListsDescription);
            foreach (JsonObject ipList in ipLists.Where(ipList => IsOwned(ipList) && !usedIpLists.Contains(Text(ipList[kHrefField]))))
            {
                string href = ValidIpListHref(Text(ipList[kHrefField]));
                plan.IpLists.Add(new(new(TestResetObjectKinds.kIpList, href, Text(ipList[kNameField]), ""), UpdateType(ipList)));
            }
            if (removeAppLabels)
            {
                await PlanWorkloadLabels(request, plan);
            }
            return plan;
        }

        /// <summary>
        /// Plans the rules with a connection marker of a rule set FWO created, and the rule set itself if it holds no other
        /// rule of any kind (allow, deny or iptables rule). The allow and deny rules of all rule sets not pending deletion are
        /// kept, to find the IP lists that remaining rules use. A rule set of FWO with draft changes that are not provisioned
        /// is recorded, so that nothing in it is deleted.
        /// </summary>
        private void PlanRuleSet(ResetPlan plan, JsonObject ruleSet, string connectionMarker)
        {
            string updateType = UpdateType(ruleSet);
            List<JsonObject> rules = [.. LiveEntries(ruleSet, kRulesField, updateType).Where(rule => RuleHref(rule).Length > 0)];
            List<JsonObject> denyRules = LiveEntries(ruleSet, kDenyRulesField, updateType);
            plan.LiveRules.AddRange(rules);
            plan.LiveRules.AddRange(denyRules);
            if (!IsOwned(ruleSet))
            {
                return;
            }
            string href = ValidRuleSetHref(Text(ruleSet[kHrefField]));
            string name = Text(ruleSet[kNameField]);
            if (HasUnprovisionedChanges(ruleSet, updateType))
            {
                plan.PendingRuleSets.Add(href);
            }
            List<JsonObject> fwoRules = [.. rules.Where(rule => GuardicoreRules.FindConnectionId(Text(rule[IllumioRules.kDescription]), connectionMarker) != null)];
            foreach (JsonObject rule in fwoRules)
            {
                plan.Rules.Add(new(new(TestResetObjectKinds.kRule, ValidRuleHref(RuleHref(rule)), Text(rule[IllumioRules.kDescription]), name), href, updateType,
                    UpdateType(rule)));
            }
            if (fwoRules.Count == rules.Count && denyRules.Count == 0 && LiveEntries(ruleSet, kIpTablesRulesField, updateType).Count == 0)
            {
                plan.RuleSets.Add(new(new(TestResetObjectKinds.kRuleSet, href, name, ""), [.. fwoRules.Select(RuleHref)], updateType));
            }
        }

        /// <summary>The entries of a rule collection of a rule set that are not pending deletion; none if the rule set is.</summary>
        private static List<JsonObject> LiveEntries(JsonObject ruleSet, string field, string ruleSetUpdateType) =>
            ruleSetUpdateType == kUpdateTypeDelete
                ? []
                : [.. (ruleSet[field] as JsonArray ?? []).OfType<JsonObject>().Where(entry => UpdateType(entry) != kUpdateTypeDelete)];

        /// <summary>
        /// Whether a rule set has draft changes that are not provisioned: it, or a rule of any kind in it, is pending a change.
        /// A rule set created in the draft only counts as without such changes, as nothing of it is provisioned or reverted.
        /// </summary>
        private static bool HasUnprovisionedChanges(JsonObject ruleSet, string updateType) =>
            updateType != kUpdateTypeCreate && (updateType.Length > 0
                || RuleCollections.Any(field => (ruleSet[field] as JsonArray ?? []).OfType<JsonObject>().Any(entry => UpdateType(entry).Length > 0)));

        /// <summary>Plans the workloads that carry labels FWO created, which are taken off them.</summary>
        private async Task PlanWorkloadLabels(RenderedFirewallRequest request, ResetPlan plan)
        {
            Dictionary<string, string> fwoLabels = (await ReadCollection(request, orgPath + IllumioWriteDefaults.kLabelsPath, [], kLabelsDescription))
                .Where(IsOwned).ToDictionary(label => Text(label[kHrefField]), label => $"{Text(label[kKeyField])}: {Text(label[kValueField])}", StringComparer.Ordinal);
            if (fwoLabels.Count == 0)
            {
                return;
            }
            foreach (Workload workload in await ReadWorkloads(request))
            {
                List<string> carried = [.. workload.LabelHrefs.Where(fwoLabels.ContainsKey)];
                if (carried.Count > 0)
                {
                    TestResetObject item = new(TestResetObjectKinds.kWorkloadLabel, workload.Href, workload.Name, string.Join(", ", carried.Select(href => fwoLabels[href])));
                    plan.Workloads.Add(new(item, carried, [.. workload.LabelHrefs.Where(href => !fwoLabels.ContainsKey(href))]));
                }
            }
        }

        /// <summary>The hrefs of the IP lists the sides of the rules use.</summary>
        private static HashSet<string> IpListsUsedBy(IEnumerable<JsonObject> rules) =>
            [.. rules.SelectMany(rule => RuleSides.SelectMany(side => (rule[side] as JsonArray ?? []).OfType<JsonObject>()))
                .Select(actor => Text(actor[kIpListField]?[kHrefField])).Where(href => href.Length > 0)];

        /// <summary>
        /// Deletes the named rule sets whose rules are all named (with their rules), and the other named rules one by one. A
        /// named rule set that holds a rule not named stays.
        /// </summary>
        private async Task DeleteRuleSetsAndRules(ResetPlan plan, HashSet<string> requested, ResetOutcome outcome)
        {
            HashSet<string> wholeRuleSets = await DeleteWholeRuleSets(plan, requested, outcome);
            foreach (PlannedRule rule in plan.Rules.Where(rule => requested.Contains(rule.Item.Id) && !wholeRuleSets.Contains(rule.RuleSetHref)))
            {
                if (plan.PendingRuleSets.Contains(rule.RuleSetHref))
                {
                    outcome.Failed.Add(new(rule.Item, kPendingRuleSetReason));
                    continue;
                }
                List<string> provisionedRuleSets = rule.RuleSetPendingChange == kUpdateTypeCreate ? [] : outcome.ChangedRuleSets;
                if (await DeleteInDraft(rule.Item, rule.DraftOnly ? kUpdateTypeCreate : rule.PendingChange, [], outcome))
                {
                    Track(provisionedRuleSets, rule.RuleSetHref);
                    outcome.DeletedRuleHrefs.Add(rule.Item.Id);
                }
            }
        }

        /// <summary>
        /// Deletes the named rule sets whose rules are all named, and records their rules as deleted with them. Returns the
        /// hrefs of the deleted rule sets.
        /// </summary>
        private async Task<HashSet<string>> DeleteWholeRuleSets(ResetPlan plan, HashSet<string> requested, ResetOutcome outcome)
        {
            HashSet<string> wholeRuleSets = [];
            foreach (PlannedRuleSet ruleSet in plan.RuleSets.Where(ruleSet => requested.Contains(ruleSet.Item.Id)))
            {
                if (plan.PendingRuleSets.Contains(ruleSet.Item.Id))
                {
                    outcome.Failed.Add(new(ruleSet.Item, kPendingRuleSetReason));
                }
                else if (!ruleSet.RuleHrefs.TrueForAll(requested.Contains))
                {
                    outcome.Failed.Add(new(ruleSet.Item, kNotPreviewedRulesReason));
                }
                else if (await DeleteInDraft(ruleSet.Item, ruleSet.PendingChange, outcome.ChangedRuleSets, outcome))
                {
                    wholeRuleSets.Add(ruleSet.Item.Id);
                    foreach (PlannedRule rule in plan.Rules.Where(rule => rule.RuleSetHref == ruleSet.Item.Id))
                    {
                        MarkDeleted(outcome, rule.Item, !rule.DraftOnly);
                    }
                }
            }
            return wholeRuleSets;
        }

        /// <summary>Deletes the named IP lists that no remaining rule uses.</summary>
        private async Task DeleteIpLists(ResetPlan plan, HashSet<string> requested, ResetOutcome outcome)
        {
            HashSet<string> deletedRuleSets = [.. outcome.Deleted.Where(item => item.Kind == TestResetObjectKinds.kRuleSet).Select(item => item.Id)];
            HashSet<string> usedIpLists = IpListsUsedBy(plan.LiveRules.Where(rule =>
                !outcome.DeletedRuleHrefs.Contains(RuleHref(rule)) && !deletedRuleSets.Contains(RuleSetOf(rule))));
            foreach (PlannedObject ipList in plan.IpLists.Where(ipList => requested.Contains(ipList.Item.Id)))
            {
                if (ipList.PendingChange == kUpdateTypeUpdate)
                {
                    outcome.Failed.Add(new(ipList.Item, kPendingIpListReason));
                }
                else if (usedIpLists.Contains(ipList.Item.Id))
                {
                    outcome.Failed.Add(new(ipList.Item, kUsedIpListReason));
                }
                else
                {
                    await DeleteInDraft(ipList.Item, ipList.PendingChange, outcome.ChangedIpLists, outcome);
                }
            }
        }

        /// <summary>
        /// Deletes an object in the draft policy (one pending deletion already is) and records it: as changed object to
        /// provision unless it only exists in the draft (update type create), and as deleted. "Not found" counts as deleted.
        /// </summary>
        private async Task<bool> DeleteInDraft(TestResetObject item, string updateType, List<string> changed, ResetOutcome outcome)
        {
            if (updateType != kUpdateTypeDelete)
            {
                RestResponse response = await SendAuthenticated(new RestRequest(item.Id, Method.Delete));
                if (!response.IsSuccessful && (int)response.StatusCode != kStatusNotFound)
                {
                    FirewallWriteError error = ClassifyFailure(response, FirewallWriteOperation.RuleDelete);
                    outcome.Failed.Add(new(item, $"Deleting it failed ({error.Kind}): {(int)response.StatusCode}."));
                    return false;
                }
            }
            if (updateType != kUpdateTypeCreate)
            {
                Track(changed, item.Id);
            }
            MarkDeleted(outcome, item, updateType != kUpdateTypeCreate);
            return true;
        }

        /// <summary>Records a deleted object, and whether a revert of the draft policy would restore it.</summary>
        private static void MarkDeleted(ResetOutcome outcome, TestResetObject item, bool revertible)
        {
            outcome.Deleted.Add(item);
            if (revertible)
            {
                outcome.Revertible.Add(item);
            }
        }

        /// <summary>
        /// Provisions exactly the rule sets and IP lists the removal changed. If it fails, the draft deletions are reverted
        /// and count as failed; objects that only existed in the draft policy cannot be restored and stay deleted.
        /// </summary>
        private async Task ProvisionReset(RenderedFirewallRequest request, string description, ResetOutcome outcome)
        {
            if (outcome.ChangedRuleSets.Count + outcome.ChangedIpLists.Count == 0)
            {
                return;
            }
            RestRequest provisionRequest = new(orgPath + IllumioWriteDefaults.kProvisionPath, Method.Post);
            JsonObject body = new() { [kUpdateDescriptionField] = description, [kChangeSubsetField] = ChangeSubset(outcome.ChangedIpLists, outcome.ChangedRuleSets) };
            provisionRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(provisionRequest);
            if (response.IsSuccessful)
            {
                outcome.Note = $" Provisioned as policy version {Text(ParseJson(response.Content)?[kVersionField])}.";
                return;
            }
            FirewallWriteError error = ClassifyFailure(response, request.Operation);
            RestResponse revert = await SendAuthenticated(RevertRequest(outcome.ChangedIpLists, outcome.ChangedRuleSets));
            string reason = $"Provisioning the deletion failed ({error.Kind}): {(int)response.StatusCode}; " +
                (revert.IsSuccessful ? "the deletion was reverted in the draft policy." : "reverting it in the draft policy failed as well, check the draft policy.");
            outcome.Deleted.RemoveAll(outcome.Revertible.Contains);
            outcome.Failed.AddRange(outcome.Revertible.Select(item => new TestResetFailure(item, reason)));
            string draftOnly = outcome.Deleted.Count > 0
                ? $" {outcome.Deleted.Count} object(s) that only existed in the draft policy cannot be restored and stay deleted."
                : "";
            outcome.Note = $" {reason}{draftOnly}";
        }

        /// <summary>
        /// Takes the labels FWO created off the named workloads. A workload with such a label that a remaining rule set or
        /// rule uses keeps its labels and counts as failed, as do all of them if this cannot be checked.
        /// </summary>
        private async Task TakeLabelsOffWorkloads(RenderedFirewallRequest request, ResetPlan plan, HashSet<string> requested, ResetOutcome outcome)
        {
            List<PlannedWorkload> workloads = [.. plan.Workloads.Where(workload => requested.Contains(workload.Item.Id))];
            if (workloads.Count == 0)
            {
                return;
            }
            HashSet<string> usedLabels;
            try
            {
                usedLabels = await LabelsUsedByRuleSets(request);
            }
            catch (FirewallWriteException exception)
            {
                outcome.Failed.AddRange(workloads.Select(workload => new TestResetFailure(workload.Item, $"{kUnknownLabelUseReason} {exception.Message}")));
                return;
            }
            foreach (PlannedWorkload workload in workloads)
            {
                if (workload.TakenLabelHrefs.Exists(usedLabels.Contains))
                {
                    outcome.Failed.Add(new(workload.Item, kUsedLabelReason));
                }
                else
                {
                    await TakeLabelsOffWorkload(workload, outcome);
                }
            }
        }

        /// <summary>Writes the labels a workload keeps, which takes the labels FWO created off it.</summary>
        private async Task TakeLabelsOffWorkload(PlannedWorkload workload, ResetOutcome outcome)
        {
            RestRequest writeRequest = new(workload.Item.Id, Method.Put);
            JsonArray labels = [.. workload.KeptLabelHrefs.Select(href => (JsonNode)new JsonObject { [kHrefField] = href })];
            writeRequest.AddStringBody(new JsonObject { [kLabelsField] = labels }.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(writeRequest);
            if (response.IsSuccessful)
            {
                outcome.Deleted.Add(workload.Item);
            }
            else
            {
                FirewallWriteError error = ClassifyFailure(response, FirewallWriteOperation.LabelWrite);
                outcome.Failed.Add(new(workload.Item, $"Writing its labels failed ({error.Kind}): {(int)response.StatusCode}."));
            }
        }
    }
}
