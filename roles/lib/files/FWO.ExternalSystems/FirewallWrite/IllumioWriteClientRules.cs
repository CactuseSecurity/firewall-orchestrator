using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes the rules of modelled connections to the draft rule sets of the apps, one rule per combination of actor sets
    /// of a connection, see <see cref="LabelRuleStepPlanner"/>. The rules of a connection are found by its marker in their description, in the
    /// rule sets FWO created (external data set <see cref="IllumioWriteDefaults.kExternalDataSet"/>), so repeated requests
    /// change nothing:
    /// <list type="bullet">
    /// <item>the rule set of the app is looked up by its name among FWO's rule sets, and created as FWO's, scoped to the
    /// App label of the app, if it is missing; the App label is created if it does not exist. A rule set of that name
    /// that FWO did not create fails the step, as do one pending deletion and one whose scope is not exactly the App
    /// label (the rules leave the App label out of their actors),</item>
    /// <item>a rule step keeps a rule of the connection in that rule set that already is as requested, changes one with
    /// the same sides (PUT on its href; any rule of the connection if it has a single rule), and creates the rule
    /// otherwise (a connection may have several rules, one per combination of actor sets, see <see cref="IllumioActorSet"/>); the IP lists the sides name are replaced by their draft hrefs and the
    /// labels by theirs, and an IP list or label that does not exist (or an IP list pending deletion) fails the step and
    /// is named. Labels of rules are not created,</item>
    /// <item>while new rules are provisioned disabled (<see cref="KeepsRuleEnabledState"/>), a rule step never changes the
    /// enabled state: a changed rule keeps its state, and a rule created for a connection that already has rules takes
    /// theirs (enabled if one of them is),</item>
    /// <item>the delete step deletes the rules of the connection the rule step did not write, in all of FWO's rule sets
    /// (all of them for rule_delete), e.g. after the connection moved to another rule set. A rule the PCE no longer has
    /// counts as deleted only if reading it answers "not found" as well,</item>
    /// <item>rule and delete steps fail before writing anything if a rule set FWO did not create holds a rule with the
    /// marker of the connection: FWO neither writes nor deletes it, but the variance analysis counts it as a rule of the
    /// connection, which would be requested again and again (e.g. a connection implemented by hand before).</item>
    /// </list>
    /// Every changed rule set is provisioned with the task (or reverted if it fails), with all its pending draft changes,
    /// also those of others; an FWO IP list a rule names that is only in the draft is provisioned with it. A rule found as
    /// requested whose own draft change is still pending (written by a task that did not provision it) is provisioned too.
    /// The draft rule sets are read once per task, more than <c>max_results</c> of them as an asynchronous job of the PCE.
    /// </summary>
    public partial class IllumioWriteClient
    {
        private const string kRuleSetsDescription = "the draft rule sets";
        private const string kActiveRuleSetsDescription = "the active rule sets";
        private const string kActiveRuleSetsPath = "/sec_policy/active/rule_sets";
        private const string kRuleSegment = "/sec_rules/";
        private const string kDraftSegment = "/sec_policy/draft/";
        private const string kActiveSegment = "/sec_policy/active/";
        private const string kRulesField = "rules";
        private const string kScopesField = "scopes";
        private const string kLabelField = "label";
        private const string kKeyField = "key";
        private const string kValueField = "value";
        private const string kIpListActor = "ip_list";
        private const string kPreferHeader = "Prefer";
        private const string kRespondAsync = "respond-async";
        private const string kLocationHeader = "Location";
        private const string kJobStatusField = "status";
        private const string kJobResultField = "result";
        private const string kJobDone = "done";
        private const string kJobFailed = "failed";
        private const int kStatusAccepted = 202;
        private const int kStatusNotFound = 404;
        private const int kStatusBadRequest = 400;
        private const int kStatusNotAcceptable = 406;
        private const int kMaxJobPolls = 600;
        private const int kMaxRuleSetsInMessage = 10;
        private static readonly TimeSpan JobPollInterval = TimeSpan.FromSeconds(1);
        private const string kExclusionField = "exclusion";
        private static readonly IReadOnlyList<string> RuleSides = new List<string> { "consumers", "providers" }.AsReadOnly();
        private static readonly IReadOnlyList<string> SideFields = new List<string> { "consumers", "providers", "unscoped_consumers" }.AsReadOnly();

        private readonly HashSet<string> writtenRuleHrefs = new(StringComparer.Ordinal);
        private List<JsonObject>? draftRuleSets;
        private List<JsonObject>? activeRuleSets;
        private readonly Dictionary<DynamicIpLabel, string?> labelHrefs = [];

        /// <summary>
        /// Whether rule steps keep the enabled state of the rules of a connection, as long as new rules are provisioned
        /// disabled (device specific setting provisionNewRulesDisabled).
        /// </summary>
        public bool KeepsRuleEnabledState { get; init; }

        /// <summary>Waits between two reads of a running job of the PCE. Unit tests override this to run without delay.</summary>
        protected virtual Task WaitBeforeNextPoll() => Task.Delay(JobPollInterval);

        /// <summary>The uid of a created rule as the importer gives it: the href of the rule in the active policy.</summary>
        protected override string? ReadRuleUid(FirewallWriteOperation operation, JsonNode? content)
        {
            string href = operation == FirewallWriteOperation.RuleCreate ? Text(content?[kHrefField]) : "";
            return href.Length > 0 ? ActiveHref(href) : null;
        }

        /// <summary>
        /// Writes a rule of the connection to the FWO rule set of the step: keeps a rule of the connection there that already is
        /// as requested, changes the one to write to (see <see cref="ExistingRule"/>), and creates the rule if there is none.
        /// </summary>
        private async Task<FirewallStepResult> WriteRule(RenderedFirewallRequest request)
        {
            string marker = StepText(request, FirewallWritePlaceholders.RuleComment);
            JsonObject body = ParseJson(request.Body) as JsonObject
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"{request.Operation} on '{request.Step.TargetName}': the body is no JSON object.");
            if (await ForeignConnectionRulesFailure(request, marker) is FirewallStepResult foreignRules)
            {
                return foreignRules;
            }
            if ((await PendingRuleDeletions(request, marker)).Failure is FirewallStepResult activeConflict)
            {
                return activeConflict;
            }
            (List<string> missingIpLists, List<string> missingLabels) = await ReplaceActorNamesByHrefs(request, body);
            if (missingIpLists.Count > 0 || missingLabels.Count > 0)
            {
                return MissingActorsFailure(request, missingIpLists, missingLabels);
            }
            (JsonObject? ruleSet, FirewallStepResult? failure) = await TargetRuleSet(request, StepText(request, FirewallWritePlaceholders.RuleName));
            if (ruleSet == null)
            {
                return failure!;
            }
            string ruleSetHref = ValidRuleSetHref(Text(ruleSet[kHrefField]));
            List<JsonObject> connectionRules = await ConnectionRules(request, marker);
            List<JsonObject> candidates = [.. connectionRules.Where(rule => RuleSetOf(rule) == ruleSetHref && !writtenRuleHrefs.Contains(RuleHref(rule)))];
            JsonObject? existing = ExistingRule(candidates, body, request.Step.ConnectionRuleCount);
            if (KeepsRuleEnabledState)
            {
                KeepEnabledState(body, existing, connectionRules);
            }
            request.Body = body.ToJsonString();
            if (existing == null)
            {
                return await CreateRule(request, ruleSetHref);
            }
            string ruleHref = ValidRuleHref(RuleHref(existing));
            writtenRuleHrefs.Add(ruleHref);
            if (IllumioRules.Matches(existing, body))
            {
                return RuleAlreadyPresent(request, ruleSet, existing, ruleHref);
            }
            return await ChangeRule(request, ruleSetHref, ruleHref);
        }

        /// <summary>
        /// The rule of the connection the rule step writes to, among those of the rule set no step wrote yet: one that already is
        /// as requested (whatever its enabled state), else one with the same sides (consumers, providers, unscoped_consumers),
        /// whose services change. Only a connection of a single rule changes another rule of the connection: with several,
        /// that rule may be the exact match of a later step, so the step creates its rule and the delete step removes the rest.
        /// </summary>
        private static JsonObject? ExistingRule(List<JsonObject> candidates, JsonObject body, int connectionRuleCount)
        {
            JsonObject requested = WithoutEnabled(body);
            JsonObject sides = new(SideFields.Where(field => body[field] != null).Select(field => KeyValuePair.Create(field, (JsonNode?)body[field]!.DeepClone())));
            return candidates.FirstOrDefault(rule => IllumioRules.Matches(rule, requested))
                ?? candidates.FirstOrDefault(rule => IllumioRules.Matches(rule, sides))
                ?? (connectionRuleCount <= 1 ? candidates.FirstOrDefault() : null);
        }

        /// <summary>Creates the rule in the rule set and tracks the rule set for provisioning.</summary>
        private async Task<FirewallStepResult> CreateRule(RenderedFirewallRequest request, string ruleSetHref)
        {
            Dictionary<string, FirewallPlaceholderValue> values = new() { { FirewallWritePlaceholders.RulesetId, new(IdOf(ruleSetHref), false) } };
            FirewallTemplateRenderer.ResolveRuntimePlaceholders(request, values);
            (RestResponse response, FirewallStepResult result) = await Send(request);
            if (result.Success)
            {
                string href = Text(ParseJson(response.Content)?[kHrefField]);
                if (href.Length > 0)
                {
                    writtenRuleHrefs.Add(ValidRuleHref(href));
                }
                Track(changedRuleSets, ruleSetHref);
            }
            return result;
        }

        /// <summary>Changes the existing rule in place (PUT on its checked href) and tracks its rule set for provisioning.</summary>
        private async Task<FirewallStepResult> ChangeRule(RenderedFirewallRequest request, string ruleSetHref, string ruleHref)
        {
            RestRequest changeRequest = new(ruleHref, Method.Put);
            changeRequest.AddStringBody(request.Body!, ContentType.Json);
            Log.WriteDebug(kLogCategory, $"{request.Operation}: changing the rule {ruleHref} of '{request.Step.TargetName}'");
            RestResponse response = await SendAuthenticated(changeRequest);
            FirewallStepResult result = ToResult(request, response, response.IsSuccessful);
            if (!result.Success)
            {
                return result;
            }
            Track(changedRuleSets, ruleSetHref);
            return result with { RuleUids = [ActiveHref(ruleHref)] };
        }

        /// <summary>
        /// The result of a rule step whose rule already is as requested. If the rule (or its rule set, created by an earlier
        /// task) is only in the draft policy, the rule set is provisioned with the task.
        /// </summary>
        private FirewallStepResult RuleAlreadyPresent(RenderedFirewallRequest request, JsonObject ruleSet, JsonObject rule, string ruleHref)
        {
            string message = $"{kAlreadyPresentNote} The rule {ruleHref} is unchanged.";
            if (UpdateType(rule).Length > 0 || UpdateType(ruleSet) == kUpdateTypeCreate)
            {
                Track(changedRuleSets, RuleSetOf(rule));
                message += " Its pending draft change is provisioned with the task.";
            }
            return Succeeded(request, message) with { RuleUids = [ActiveHref(ruleHref)] };
        }

        /// <summary>
        /// Keeps the enabled state of the connection while new rules are provisioned disabled: a changed rule keeps its own
        /// state, a rule created for a connection that already has rules takes theirs (enabled if one of them is). The first
        /// rule of a connection keeps the state of the body.
        /// </summary>
        private static void KeepEnabledState(JsonObject body, JsonObject? existing, List<JsonObject> connectionRules)
        {
            if (existing != null)
            {
                body[IllumioRules.kEnabled] = IllumioRules.IsEnabled(existing);
            }
            else if (connectionRules.Count > 0)
            {
                body[IllumioRules.kEnabled] = connectionRules.Any(IllumioRules.IsEnabled);
            }
        }

        /// <summary>A copy of the rule body without the enabled state, to find the existing rule whatever its state.</summary>
        private static JsonObject WithoutEnabled(JsonObject body)
        {
            JsonObject copy = body.DeepClone().AsObject();
            copy.Remove(IllumioRules.kEnabled);
            return copy;
        }

        /// <summary>Deletes the rules of the connection that the rule step of the task did not write, in all of FWO's rule sets.</summary>
        private async Task<FirewallStepResult> DeleteOtherRules(RenderedFirewallRequest request)
        {
            string marker = StepText(request, FirewallWritePlaceholders.RuleComment);
            if (await ForeignConnectionRulesFailure(request, marker) is FirewallStepResult foreignRules)
            {
                return foreignRules;
            }
            (List<string> pendingDeletions, FirewallStepResult? activeConflict) = await PendingRuleDeletions(request, marker);
            if (activeConflict != null)
            {
                return activeConflict;
            }
            foreach (string pendingDeletion in pendingDeletions)
            {
                Track(changedRuleSets, RuleSetOfHref(pendingDeletion));
            }
            List<string> ruleHrefs = [.. (await ConnectionRules(request, marker)).Select(RuleHref).Where(href => !writtenRuleHrefs.Contains(href))];
            if (ruleHrefs.Count == 0 && pendingDeletions.Count == 0)
            {
                return Succeeded(request, "The connection has no other rule.");
            }
            foreach (string ruleHref in ruleHrefs.Select(ValidRuleHref))
            {
                string ruleSetHref = ruleHref[..ruleHref.IndexOf(kRuleSegment, StringComparison.Ordinal)];
                RenderedFirewallRequest deleteRequest = new() { Step = request.Step, Method = request.Method, Path = request.Path, Body = request.Body };
                Dictionary<string, FirewallPlaceholderValue> values = new()
                {
                    { FirewallWritePlaceholders.RulesetId, new(IdOf(ruleSetHref), false) },
                    { FirewallWritePlaceholders.RuleId, new(IdOf(ruleHref), false) }
                };
                FirewallTemplateRenderer.ResolveRuntimePlaceholders(deleteRequest, values);
                (_, FirewallStepResult result) = await Send(deleteRequest);
                if (result.Success)
                {
                    Track(changedRuleSets, ruleSetHref);
                }
                else if (result.Error?.Kind != FirewallWriteErrorKind.NotFound || !await IsRuleGone(ruleHref))
                {
                    return result.Error?.Kind == FirewallWriteErrorKind.NotFound
                        ? result with { Message = $"The delete call answered 'not found' for the rule {ruleHref}, which still exists: check the endpoint of the rule delete template. {result.Message}".Trim() }
                        : result;
                }
            }
            return Succeeded(request, DeletedRulesMessage(ruleHrefs, pendingDeletions))
                with
            { RuleUids = [.. ruleHrefs.Concat(pendingDeletions).Select(ActiveHref)] };
        }

        /// <summary>Names the rules deleted now and those an earlier attempt deleted in the draft only, whose deletion is provisioned.</summary>
        private static string DeletedRulesMessage(List<string> deletedRules, List<string> pendingDeletions)
        {
            List<string> parts = [];
            if (deletedRules.Count > 0)
            {
                parts.Add($"Deleted the rules {string.Join(", ", deletedRules)}.");
            }
            if (pendingDeletions.Count > 0)
            {
                parts.Add($"The rules {string.Join(", ", pendingDeletions)} were deleted in the draft only, by an earlier attempt; their deletion is provisioned.");
            }
            return string.Join(" ", parts);
        }

        /// <summary>
        /// Whether a rule whose delete call answered "not found" is really gone: reading its (checked) href answers "not found"
        /// as well. Otherwise the delete call addressed a wrong place, and the rule must not count as deleted.
        /// </summary>
        private async Task<bool> IsRuleGone(string ruleHref)
        {
            RestResponse response = await SendAuthenticated(new RestRequest(ruleHref, Method.Get));
            return (int)response.StatusCode == kStatusNotFound;
        }

        /// <summary>
        /// Replaces the IP lists the rule sides name by name, and the labels they name by key and value, by their hrefs. An FWO
        /// IP list that is only in the draft (created or changed by an earlier task that did not provision it) is provisioned
        /// with the task, as the rule needs it. Labels are not created: they have to exist on the PCE.
        /// </summary>
        /// <returns>The names of the IP lists that do not exist or are pending deletion, and of the labels that do not exist.</returns>
        private async Task<(List<string> MissingIpLists, List<string> MissingLabels)> ReplaceActorNamesByHrefs(RenderedFirewallRequest request, JsonObject body)
        {
            List<string> missingIpLists = [];
            List<string> missingLabels = [];
            foreach (JsonObject actor in RuleSides.Select(side => body[side]).OfType<JsonArray>().SelectMany(actors => actors).OfType<JsonObject>())
            {
                if (actor[kIpListActor] is JsonObject ipList && ipList[kHrefField] == null && !await ResolveIpList(request, ipList))
                {
                    missingIpLists.Add(Text(ipList[kNameField]));
                }
                else if (actor[kLabelField] is JsonObject label && label[kHrefField] == null && !await ResolveLabel(request, label))
                {
                    missingLabels.Add(Text(label[kKeyField]) + DynamicIpLabel.kKeyValueSeparator + Text(label[kValueField]));
                }
            }
            return ([.. missingIpLists.Distinct(StringComparer.Ordinal)], [.. missingLabels.Distinct(StringComparer.Ordinal)]);
        }

        /// <summary>Replaces the name of an IP list actor by the href of the draft IP list; false if there is none (or only one pending deletion).</summary>
        private async Task<bool> ResolveIpList(RenderedFirewallRequest request, JsonObject ipList)
        {
            string name = Text(ipList[kNameField]);
            JsonObject? found = name.Length > 0 ? await FindIpList(request, name) : null;
            if (found == null || UpdateType(found) == kUpdateTypeDelete)
            {
                return false;
            }
            string href = ValidIpListHref(Text(found[kHrefField]));
            ipList.Remove(kNameField);
            ipList[kHrefField] = href;
            if (IsOwned(found) && UpdateType(found).Length > 0)
            {
                Track(href);
            }
            return true;
        }

        /// <summary>Replaces the key and value of a label actor by the href of the label; false if the PCE has no such label.</summary>
        private async Task<bool> ResolveLabel(RenderedFirewallRequest request, JsonObject label)
        {
            string? href = await FindLabelHref(request, new DynamicIpLabel(Text(label[kKeyField]), Text(label[kValueField])));
            if (href == null)
            {
                return false;
            }
            label.Remove(kKeyField);
            label.Remove(kValueField);
            label[kHrefField] = href;
            return true;
        }

        /// <summary>
        /// The href of the label of the key and value, looked up once per client; null if the PCE has no such label, also if it
        /// refuses the query because the key is no label dimension. The value filter of the PCE matches parts of values, so a
        /// full answer (<c>max_results</c>) is read again as an asynchronous job, whose result holds all matches.
        /// </summary>
        private async Task<string?> FindLabelHref(RenderedFirewallRequest request, DynamicIpLabel label)
        {
            if (labelHrefs.TryGetValue(label, out string? known))
            {
                return known;
            }
            RestRequest query = new(orgPath + IllumioWriteDefaults.kLabelsPath, Method.Get);
            query.AddQueryParameter(kKeyField, label.Key);
            query.AddQueryParameter(kValueField, label.Value);
            query.AddQueryParameter(kMaxResultsParameter, kMaxResults.ToString(CultureInfo.InvariantCulture));
            RestResponse response = await SendAuthenticated(query);
            if (!response.IsSuccessful && !IsRefusedQuery(response))
            {
                throw ReadFailure(response, request, $"the label '{Shortened(label.Name)}'");
            }
            List<JsonObject> candidates = response.IsSuccessful ? [.. (ParseJson(response.Content) as JsonArray ?? []).OfType<JsonObject>()] : [];
            if (candidates.Count >= kMaxResults)
            {
                Dictionary<string, string> filter = new() { { kKeyField, label.Key }, { kValueField, label.Value } };
                candidates = await ReadCollectionAsJob(request, orgPath + IllumioWriteDefaults.kLabelsPath, filter, $"the labels like '{Shortened(label.Name)}'");
            }
            JsonObject? found = candidates.Find(candidate => Text(candidate[kKeyField]) == label.Key && Text(candidate[kValueField]) == label.Value);
            string? href = found == null ? null : ValidLabelHref(Text(found[kHrefField]));
            labelHrefs[label] = href;
            return href;
        }

        /// <summary>Whether the PCE refused a query as invalid (400 or 406), e.g. a label query with a key that is no label dimension.</summary>
        private static bool IsRefusedQuery(RestResponse response) =>
            (int)response.StatusCode is kStatusBadRequest or kStatusNotAcceptable;

        /// <summary>
        /// A rule that names IP lists or labels the PCE does not have fails and names them, instead of being written without
        /// them.
        /// </summary>
        private FirewallStepResult MissingActorsFailure(RenderedFirewallRequest request, List<string> missingIpLists, List<string> missingLabels)
        {
            List<string> parts = [];
            if (missingIpLists.Count > 0)
            {
                parts.Add($"the IP lists {string.Join(", ", missingIpLists)} do not exist (or are deleted in the draft policy); provision them first " +
                    "(they are requested with the connection)");
            }
            if (missingLabels.Count > 0)
            {
                parts.Add($"the labels {string.Join(", ", missingLabels.Select(Shortened))} do not exist (or their key is no label dimension of the " +
                    "PCE); FWO does not create labels of rules, create them in the PCE");
            }
            string message = $"The rule '{request.Step.TargetName}' is not written to '{Management.Name}': {string.Join("; ", parts)}.";
            Log.WriteWarning(kLogCategory, message);
            FirewallWriteError error = new(FirewallWriteErrorKind.NotFound, message, kStatusNotFound, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusNotFound, message, error);
        }

        /// <summary>
        /// The FWO rule set of the name, created if missing. Returns the rule set, or the failed step if a rule set of the name
        /// is not FWO's, is pending deletion or is disabled, or if creating it failed.
        /// </summary>
        private async Task<(JsonObject? RuleSet, FirewallStepResult? Failure)> TargetRuleSet(RenderedFirewallRequest request, string name)
        {
            JsonObject? ruleSet = (await FwoRuleSets(request)).FirstOrDefault(candidate => GuardicoreRulesets.AreSame(Text(candidate[kNameField]), name));
            if (ruleSet != null)
            {
                if (UpdateType(ruleSet) == kUpdateTypeDelete)
                {
                    return (null, RuleSetFailure(request, $"The rule set '{name}' is deleted in the draft policy of '{Management.Name}'; " +
                        "provision or revert its deletion in the PCE first."));
                }
                if (!IllumioRules.IsEnabled(ruleSet))
                {
                    return (null, RuleSetFailure(request, $"The rule set '{name}' is disabled in the draft policy of '{Management.Name}', so its rules " +
                        "have no effect; enable it in the PCE first."));
                }
                return await ScopeFailure(request, ruleSet, name) is FirewallStepResult wrongScope ? (null, wrongScope) : (ruleSet, null);
            }
            if ((await DraftRuleSets(request)).Exists(candidate => !IsOwned(candidate) && GuardicoreRulesets.AreSame(Text(candidate[kNameField]), name)))
            {
                return (null, RuleSetFailure(request, $"The rule set '{name}' exists on '{Management.Name}', but FWO did not create it (its external " +
                    $"data set is not '{IllumioWriteDefaults.kExternalDataSet}'). FWO writes its rules to its own rule sets only; rename it in the PCE."));
            }
            return await CreateRuleSet(request, name);
        }

        /// <summary>
        /// The failed step if an existing FWO rule set does not have exactly the scope FWO creates it with (the App label of the
        /// step, or all workloads for a step without scope), else null. Rules leave the App label out of their label actors and
        /// write a group of only the App label as all workloads, so in a rule set of another scope (changed in the PCE, or
        /// created before the App label of the app changed) they would apply to other workloads.
        /// </summary>
        private async Task<FirewallStepResult?> ScopeFailure(RenderedFirewallRequest request, JsonObject ruleSet, string name)
        {
            DynamicIpLabel? scopeLabel = request.Step.RulesetScope;
            string? labelHref = scopeLabel == null ? null : await FindLabelHref(request, scopeLabel);
            if (scopeLabel == null ? HasScope(ruleSet, null) : labelHref != null && HasScope(ruleSet, labelHref))
            {
                return null;
            }
            string expected = scopeLabel == null ? "all workloads" : $"the App label '{Shortened(scopeLabel.Name)}'";
            return RuleSetFailure(request, $"The rule set '{name}' of '{Management.Name}' is not scoped to exactly {expected} (its scope was " +
                "changed in the PCE, or the App label of the app changed). FWO leaves the App label out of the actors of its rules, so in " +
                "this rule set they would apply to other workloads: set the scope back in the PCE, or delete the rule set.");
        }

        /// <summary>
        /// Whether the rule set has a single scope, of only the label of the href (no exclusion), or an empty one for no href.
        /// </summary>
        private static bool HasScope(JsonObject ruleSet, string? labelHref)
        {
            if (ruleSet[kScopesField] is not JsonArray scopes || scopes.Count != 1 || scopes[0] is not JsonArray scope)
            {
                return false;
            }
            if (labelHref == null)
            {
                return scope.Count == 0;
            }
            return scope.Count == 1 && scope[0] is JsonObject entry && !IsExclusion(entry) && Text(entry[kLabelField]?[kHrefField]) == labelHref;
        }

        /// <summary>Whether a scope entry excludes its label instead of selecting it.</summary>
        private static bool IsExclusion(JsonObject entry) => IsTrue(entry[kExclusionField]);

        /// <summary>Creates the rule set as FWO's, scoped to the App label of the step (created if missing).</summary>
        private async Task<(JsonObject? RuleSet, FirewallStepResult? Failure)> CreateRuleSet(RenderedFirewallRequest request, string name)
        {
            JsonArray scope = [];
            if (request.Step.RulesetScope is DynamicIpLabel scopeLabel)
            {
                (string? labelHref, FirewallStepResult? labelFailure) = await AppLabelHref(request, scopeLabel);
                if (labelHref == null)
                {
                    return (null, labelFailure);
                }
                scope.Add(new JsonObject { [kLabelField] = new JsonObject { [kHrefField] = labelHref } });
            }
            JsonObject body = new()
            {
                [kNameField] = name,
                [IllumioRules.kDescription] = "Rules of the modelled connections of the app, written by FWO.",
                [kScopesField] = new JsonArray(scope),
                [IllumioWriteDefaults.kExternalDataSetField] = IllumioWriteDefaults.kExternalDataSet,
                [IllumioWriteDefaults.kExternalDataReferenceField] = name
            };
            RestRequest createRequest = new(orgPath + IllumioWriteDefaults.kRuleSetsPath, Method.Post);
            createRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(createRequest);
            if (!response.IsSuccessful)
            {
                FirewallStepResult result = ToResult(request, response, false);
                return (null, result with { Message = $"Creating the rule set '{name}' failed. {result.Message}".Trim() });
            }
            string href = ValidRuleSetHref(Text(ParseJson(response.Content)?[kHrefField]));
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': created the rule set '{name}'.");
            body[kHrefField] = href;
            body[kRulesField] = new JsonArray();
            body[kUpdateTypeField] = kUpdateTypeCreate;
            draftRuleSets!.Add(body);
            Track(changedRuleSets, href);
            return (body, null);
        }

        /// <summary>
        /// The href of the App label of an app (the scope of its rule set), created if it does not exist (labels have no draft, so a new
        /// label applies at once and stays if the task fails). Returns the href, or the failed step if creating it failed,
        /// e.g. because its key is no label dimension of the PCE.
        /// </summary>
        private async Task<(string? Href, FirewallStepResult? Failure)> AppLabelHref(RenderedFirewallRequest request, DynamicIpLabel label)
        {
            if (await FindLabelHref(request, label) is string existing)
            {
                return (existing, null);
            }
            JsonObject body = new()
            {
                [kKeyField] = label.Key,
                [kValueField] = label.Value,
                [IllumioWriteDefaults.kExternalDataSetField] = IllumioWriteDefaults.kExternalDataSet,
                [IllumioWriteDefaults.kExternalDataReferenceField] = label.Name
            };
            RestRequest createRequest = new(orgPath + IllumioWriteDefaults.kLabelsPath, Method.Post);
            createRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(createRequest);
            if (!response.IsSuccessful)
            {
                FirewallStepResult result = ToResult(request, response, false);
                return (null, result with
                {
                    Message = $"The App label '{label.Name}' does not exist, and creating it failed " +
                    $"(is '{label.Key}' a label dimension of the PCE?). {result.Message}".Trim()
                });
            }
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': created the App label '{label.Name}'.");
            string href = ValidLabelHref(Text(ParseJson(response.Content)?[kHrefField]));
            labelHrefs[label] = href;
            return (href, null);
        }

        /// <summary>The failed step for a rule set FWO must not write to, logged as warning.</summary>
        private static FirewallStepResult RuleSetFailure(RenderedFirewallRequest request, string message)
        {
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            FirewallWriteError error = new(FirewallWriteErrorKind.Unsupported, message, kStatusOk, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusOk, message, error);
        }

        /// <summary>
        /// Compares the active rules of the connection (in FWO's rule sets) with the draft. An active rule that is deleted in
        /// the draft, by an earlier attempt that stopped before provisioning, is a pending deletion, which the caller provisions
        /// instead of reporting the rule as gone while it is still enforced. A rule absent from both policies needs nothing.
        /// Two cases are conflicts that FWO leaves to the PCE user, as provisioning or reverting would publish or discard
        /// changes of others: the rule set of an active rule is deleted in the draft (or no longer FWO's), whose provisioning
        /// would delete all its rules; or the draft rule no longer carries the marker of the connection.
        /// </summary>
        /// <returns>The draft hrefs of the rules whose deletion is pending, or the failed step of a conflict.</returns>
        private async Task<(List<string> Pending, FirewallStepResult? Failure)> PendingRuleDeletions(RenderedFirewallRequest request, string marker)
        {
            Dictionary<string, JsonObject> draftSets = (await FwoRuleSets(request)).DistinctBy(ruleSet => Text(ruleSet[kHrefField]), StringComparer.Ordinal)
                .ToDictionary(ruleSet => Text(ruleSet[kHrefField]), StringComparer.Ordinal);
            List<string> pending = [];
            List<string> deletedRuleSets = [];
            List<string> unmarkedRules = [];
            foreach ((string ruleHref, string ruleSetName) in await ActiveConnectionRules(request, marker))
            {
                if (!draftSets.TryGetValue(RuleSetOfHref(ruleHref), out JsonObject? draftSet) || UpdateType(draftSet) == kUpdateTypeDelete)
                {
                    deletedRuleSets.Add(Shortened(ruleSetName));
                    continue;
                }
                JsonObject? draftRule = (draftSet[kRulesField] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(rule => RuleHref(rule) == ruleHref);
                if (draftRule == null || UpdateType(draftRule) == kUpdateTypeDelete)
                {
                    pending.Add(ruleHref);
                }
                else if (!IllumioRules.BelongsTo(draftRule, marker))
                {
                    unmarkedRules.Add(ruleHref);
                }
            }
            return (pending, ActiveRuleConflict(request, marker, [.. deletedRuleSets.Distinct(StringComparer.Ordinal)], unmarkedRules));
        }

        /// <summary>The rules of FWO's active rule sets that carry the marker of the connection: their draft href and rule set name.</summary>
        private async Task<List<(string RuleHref, string RuleSetName)>> ActiveConnectionRules(RenderedFirewallRequest request, string marker)
        {
            activeRuleSets ??= await ReadCollection(request, orgPath + kActiveRuleSetsPath, [], kActiveRuleSetsDescription);
            return [.. activeRuleSets.Where(IsOwned)
                .SelectMany(ruleSet => (ruleSet[kRulesField] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(rule => IllumioRules.BelongsTo(rule, marker) && RuleHref(rule).Length > 0)
                    .Select(rule => (ValidRuleHref(RuleHref(rule).Replace(kActiveSegment, kDraftSegment, StringComparison.Ordinal)), Text(ruleSet[kNameField]))))
                .DistinctBy(rule => rule.Item1, StringComparer.Ordinal)];
        }

        /// <summary>The failed step for active rules of the connection whose draft FWO must not provision or revert, else null.</summary>
        private FirewallStepResult? ActiveRuleConflict(RenderedFirewallRequest request, string marker, List<string> deletedRuleSets, List<string> unmarkedRules)
        {
            List<string> parts = [];
            if (deletedRuleSets.Count > 0)
            {
                parts.Add($"the rule sets {ShownNames([.. deletedRuleSets.Select(name => $"'{name}'")])} hold active rules of " +
                    "the connection, but are deleted in the draft policy (or no longer FWO's), and provisioning would delete all their rules; " +
                    "provision or revert their deletion in the PCE first");
            }
            if (unmarkedRules.Count > 0)
            {
                parts.Add($"the active rules {ShownNames(unmarkedRules)} carry the marker of the connection, but their " +
                    "draft does not, as their description was changed in the draft policy; provision or revert this change in the PCE first");
            }
            return parts.Count == 0
                ? null
                : RuleSetFailure(request, $"The rules of the connection {marker} on '{Management.Name}' are not changed: {string.Join("; ", parts)}.");
        }

        /// <summary>The first names of a list for a message, and how many more there are.</summary>
        private static string ShownNames(List<string> names)
        {
            string shown = string.Join(", ", names.Take(kMaxRuleSetsInMessage));
            return names.Count > kMaxRuleSetsInMessage ? $"{shown} and {names.Count - kMaxRuleSetsInMessage} more" : shown;
        }

        /// <summary>The href of the rule set of a (checked) rule href.</summary>
        private static string RuleSetOfHref(string ruleHref) => ruleHref[..ruleHref.IndexOf(kRuleSegment, StringComparison.Ordinal)];

        /// <summary>
        /// The rules of FWO's rule sets that carry the marker of the connection, without those pending deletion in the draft
        /// (and without the rules of rule sets pending deletion).
        /// </summary>
        private async Task<List<JsonObject>> ConnectionRules(RenderedFirewallRequest request, string marker) =>
            [.. (await FwoRuleSets(request)).SelectMany(ruleSet => MarkedRules(ruleSet, marker))];

        /// <summary>
        /// The rules of a rule set that carry the marker of the connection and that are not pending deletion in the draft;
        /// none for a rule set pending deletion.
        /// </summary>
        private static IEnumerable<JsonObject> MarkedRules(JsonObject ruleSet, string marker) =>
            UpdateType(ruleSet) == kUpdateTypeDelete
                ? []
                : (ruleSet[kRulesField] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(rule => IllumioRules.BelongsTo(rule, marker) && UpdateType(rule) != kUpdateTypeDelete && RuleHref(rule).Length > 0);

        /// <summary>
        /// The failed step if rule sets FWO did not create hold rules with the marker of the connection, else null. FWO neither
        /// writes nor deletes such rules, but the variance analysis counts them as rules of the connection, so the connection
        /// would be requested again and again: they have to be deleted (or their marker removed) in the PCE.
        /// </summary>
        private async Task<FirewallStepResult?> ForeignConnectionRulesFailure(RenderedFirewallRequest request, string marker)
        {
            List<string> ruleSetNames = [.. (await DraftRuleSets(request)).Where(ruleSet => !IsOwned(ruleSet) && MarkedRules(ruleSet, marker).Any())
                .Select(ruleSet => Shortened(Text(ruleSet[kNameField]))).Distinct(StringComparer.Ordinal)];
            if (ruleSetNames.Count == 0)
            {
                return null;
            }
            string shownNames = string.Join(", ", ruleSetNames.Take(kMaxRuleSetsInMessage).Select(name => $"'{name}'"));
            string more = ruleSetNames.Count > kMaxRuleSetsInMessage ? $" and {ruleSetNames.Count - kMaxRuleSetsInMessage} more" : "";
            return RuleSetFailure(request, $"The rule sets {shownNames}{more} of '{Management.Name}' hold rules of the connection {marker}, but FWO did " +
                "not create them. FWO writes and deletes rules only in its own rule sets, and the variance analysis would request the connection " +
                $"again and again: delete these rules, or the marker in their description, in the PCE.");
        }

        /// <summary>The rule sets FWO created (external data set FWO), with their rules, from the draft policy.</summary>
        private async Task<List<JsonObject>> FwoRuleSets(RenderedFirewallRequest request) => [.. (await DraftRuleSets(request)).Where(IsOwned)];

        /// <summary>All rule sets of the draft policy with their rules, read once per client (the client writes one task).</summary>
        private async Task<List<JsonObject>> DraftRuleSets(RenderedFirewallRequest request)
        {
            draftRuleSets ??= await ReadCollection(request, orgPath + IllumioWriteDefaults.kRuleSetsPath, [], kRuleSetsDescription);
            return draftRuleSets;
        }

        /// <summary>
        /// Reads a filtered collection of the org. A synchronous read returns at most <c>max_results</c> objects (the
        /// X-Total-Count header ignores filters, so it cannot tell whether there are more), so a full answer is read again
        /// as an asynchronous job of the PCE, whose result holds all objects.
        /// </summary>
        private async Task<List<JsonObject>> ReadCollection(RenderedFirewallRequest request, string path, Dictionary<string, string> query, string description)
        {
            RestRequest listRequest = new(path, Method.Get);
            AddQuery(listRequest, query);
            listRequest.AddQueryParameter(kMaxResultsParameter, kMaxResults.ToString(CultureInfo.InvariantCulture));
            RestResponse response = await SendAuthenticated(listRequest);
            if (!response.IsSuccessful)
            {
                throw ReadFailure(response, request, description);
            }
            JsonArray objects = ParseJson(response.Content) as JsonArray ?? [];
            return objects.Count < kMaxResults ? [.. objects.OfType<JsonObject>()] : await ReadCollectionAsJob(request, path, query, description);
        }

        /// <summary>Reads a collection as asynchronous job: requests it, waits for the job and reads its result (a datafile).</summary>
        private async Task<List<JsonObject>> ReadCollectionAsJob(RenderedFirewallRequest request, string path, Dictionary<string, string> query, string description)
        {
            RestRequest jobRequest = new(path, Method.Get);
            AddQuery(jobRequest, query);
            jobRequest.AddHeader(kPreferHeader, kRespondAsync);
            RestResponse response = await SendAuthenticated(jobRequest);
            string location = response.Headers?.FirstOrDefault(header => string.Equals(header.Name, kLocationHeader, StringComparison.OrdinalIgnoreCase))?.Value?.ToString() ?? "";
            if ((int)response.StatusCode != kStatusAccepted || location.Length == 0)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError,
                    $"The PCE did not start a job reading {description} for {request.Operation} on '{request.Step.TargetName}': {(int)response.StatusCode}.");
            }
            string resultPath = await WaitForJob(request, ValidOrgPath(location), description);
            RestResponse result = await SendAuthenticated(new RestRequest(resultPath, Method.Get));
            if (!result.IsSuccessful)
            {
                throw ReadFailure(result, request, description);
            }
            return [.. (ParseJson(result.Content) as JsonArray ?? []).OfType<JsonObject>()];
        }

        /// <summary>Polls a job of the PCE until it is done and returns the path of its result.</summary>
        private async Task<string> WaitForJob(RenderedFirewallRequest request, string jobPath, string description)
        {
            for (int poll = 0; poll < kMaxJobPolls; poll++)
            {
                RestResponse response = await SendAuthenticated(new RestRequest(jobPath, Method.Get));
                if (!response.IsSuccessful)
                {
                    throw ReadFailure(response, request, description);
                }
                JsonNode? job = ParseJson(response.Content);
                string status = Text(job?[kJobStatusField]);
                if (status == kJobDone)
                {
                    return ValidOrgPath(Text(job?[kJobResultField]?[kHrefField]));
                }
                if (status == kJobFailed)
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"The PCE job {Shortened(jobPath)} reading {description} failed.");
                }
                await WaitBeforeNextPoll();
            }
            throw new FirewallWriteException(FirewallWriteErrorKind.Unreachable, $"The PCE job {Shortened(jobPath)} reading {description} did not finish in time.");
        }

        /// <summary>Adds the query parameters to the request.</summary>
        private static void AddQuery(RestRequest request, Dictionary<string, string> query)
        {
            foreach ((string name, string value) in query)
            {
                request.AddQueryParameter(name, value);
            }
        }

        /// <summary>
        /// Returns a path the PCE names (a job or its result, e.g. "/orgs/1/jobs/&lt;uuid&gt;") after checking that it is a
        /// plain path below the org: segments of letters, digits, '-' and '_' only, so that no encoded, relative or query part
        /// leads elsewhere. FWO sends its calls and credentials to no other path.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the path is no plain path below the org.</exception>
        private string ValidOrgPath(string path)
        {
            string prefix = orgPath + "/";
            List<string> segments = path.StartsWith(prefix, StringComparison.Ordinal) ? [.. path[prefix.Length..].Split('/')] : [];
            bool valid = segments.Count > 0 && segments.TrueForAll(segment => segment.Length > 0 && segment.All(IsPlainPathCharacter));
            return valid ? path : throw InvalidHref(path, "path of the org");
        }

        /// <summary>Whether a character may appear in a path segment the PCE names: an ASCII letter or digit, '-' or '_'.</summary>
        private static bool IsPlainPathCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character == '-' || character == '_';

        /// <summary>Returns the href of a draft rule set of the org ("/orgs/&lt;org&gt;/sec_policy/draft/rule_sets/&lt;id&gt;") after checking it.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the href is no draft rule set of the org.</exception>
        private string ValidRuleSetHref(string href) =>
            IsNumberedPath(href, orgPath + IllumioWriteDefaults.kRuleSetsPath + "/") ? href : throw InvalidHref(href, "draft rule set");

        /// <summary>Returns the href of a rule of a draft rule set of the org after checking it.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the href is no rule of a draft rule set of the org.</exception>
        private string ValidRuleHref(string href)
        {
            int ruleSegment = href.IndexOf(kRuleSegment, StringComparison.Ordinal);
            bool valid = ruleSegment > 0 && IsNumberedPath(href[..ruleSegment], orgPath + IllumioWriteDefaults.kRuleSetsPath + "/")
                && IsNumberedPath(href, href[..(ruleSegment + kRuleSegment.Length)]);
            return valid ? href : throw InvalidHref(href, "rule of a draft rule set");
        }

        /// <summary>Returns the href of a label of the org ("/orgs/&lt;org&gt;/labels/&lt;id&gt;") after checking it.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the href is no label of the org.</exception>
        private string ValidLabelHref(string href) =>
            IsNumberedPath(href, orgPath + IllumioWriteDefaults.kLabelsPath + "/") ? href : throw InvalidHref(href, "label");

        /// <summary>Whether the href is the prefix followed by a numeric id.</summary>
        private static bool IsNumberedPath(string href, string prefix)
        {
            string id = href.StartsWith(prefix, StringComparison.Ordinal) ? href[prefix.Length..] : "";
            return id.Length > 0 && id.All(char.IsAsciiDigit);
        }

        /// <summary>The error for an href or path of the PCE that failed its check, quoting it shortened.</summary>
        private FirewallWriteException InvalidHref(string href, string kind) =>
            new(FirewallWriteErrorKind.FirewallError, $"The PCE named '{Shortened(href)}' as {kind}, which is not in org path '{orgPath}'.");

        /// <summary>A text of the PCE as quoted in messages and logs: cut to <see cref="kMaxHrefLengthInMessage"/> characters.</summary>
        private static string Shortened(string text) => text.Length > kMaxHrefLengthInMessage ? text[..kMaxHrefLengthInMessage] + "..." : text;

        /// <summary>The href of a rule as the PCE returns it, empty if it has none.</summary>
        private static string RuleHref(JsonNode? rule) => Text(rule?[kHrefField]);

        /// <summary>The href of the rule set of a rule, from the href of the rule.</summary>
        private static string RuleSetOf(JsonNode rule)
        {
            string href = RuleHref(rule);
            int ruleSegment = href.IndexOf(kRuleSegment, StringComparison.Ordinal);
            return ruleSegment > 0 ? href[..ruleSegment] : "";
        }

        /// <summary>The last segment of an href: the id of the object.</summary>
        private static string IdOf(string href) => href[(href.LastIndexOf('/') + 1)..];

        /// <summary>The href of a draft object in the active policy, as the importer reads it.</summary>
        private static string ActiveHref(string href) => href.Replace(kDraftSegment, kActiveSegment, StringComparison.Ordinal);

        /// <summary>The value of a placeholder of the step, which the rule steps need.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the step has no value for it.</exception>
        private static string StepText(RenderedFirewallRequest request, string placeholder)
        {
            string value = request.Step.Values.GetValueOrDefault(placeholder)?.Value ?? "";
            return value.Length > 0
                ? value
                : throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{request.Operation} on '{request.Step.TargetName}' names no {placeholder}.");
        }
    }
}
