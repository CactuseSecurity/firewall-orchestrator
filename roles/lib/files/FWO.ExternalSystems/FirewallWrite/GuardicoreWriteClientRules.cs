using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes the rules of modelled connections to the Allow section of Guardicore, one rule per protocol, see
    /// <see cref="LabelRuleStepPlanner"/>. The rules of a connection are found by its marker in the comment, so repeated
    /// requests change nothing:
    /// <list type="bullet">
    /// <item>a rule step replaces the existing rule of the connection with the same protocol (PUT on its path) unless it
    /// already is as requested, and creates the rule otherwise; the labels the sides name by "key: value" are replaced by
    /// their ids, and a label that does not exist fails the step and is named,</item>
    /// <item>while new rules are provisioned disabled (<see cref="KeepsRuleEnabledState"/>), a rule step never changes the
    /// enabled state: a replaced rule keeps its state, and a rule created for a connection that already has rules takes
    /// their state (enabled if one of them is); only the first rules of a connection are created disabled. Otherwise the
    /// body, i.e. the template, sets the state,</item>
    /// <item>the delete step deletes the rules of the connection the rule steps did not write (all of them for rule_delete),</item>
    /// <item>publish creates a policy revision only if a rule was changed, so label changes and repeated requests publish nothing;
    /// the revision only holds the rulesets the task changed, with all their unpublished changes (also those others made in
    /// the Centra UI), so that unpublished changes in other rulesets stay unpublished, and the step names the number of the
    /// revision.</item>
    /// </list>
    /// A rule of the connection that is deleted but not yet published (state DELETED) counts as absent, so a rule step
    /// creates the rule again instead of finding it unchanged while the next revision deletes it.
    /// Every rule change is recorded with the call that undoes it. If the task fails, <see cref="Discard"/> undoes the changes
    /// made so far in reverse order (created rules are deleted, deleted ones undeleted, replaced ones reverted to their
    /// published version, or, if they were unpublished changes already, restored as read by the rule edit, see
    /// <see cref="GuardicoreRules.EditBody"/>), so no half-written connection waits unpublished for the next revision.
    /// </summary>
    public partial class GuardicoreWriteClient
    {
        private readonly Dictionary<string, List<JsonObject>> connectionRules = new(StringComparer.Ordinal);
        private readonly HashSet<string> writtenRuleIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> labelIdsByName = new(StringComparer.Ordinal);
        private readonly List<RuleUndo> undoSteps = [];
        private readonly SortedSet<string> changedRulesets = new(StringComparer.OrdinalIgnoreCase);
        private bool policyChanged;
        private bool changedRuleWithoutRuleset;

        /// <summary>A call that undoes one rule change of the task.</summary>
        private sealed record RuleUndo(Method Method, string Path, string? Body, string Description);

        /// <summary>
        /// Undoes the rule changes of a failed task in reverse order; failures are logged, as the task has failed anyway.
        /// Label changes are not undone: labels have no draft, so they applied at once and stay in effect.
        /// </summary>
        public override async Task Discard()
        {
            for (int index = undoSteps.Count - 1; index >= 0; index--)
            {
                RuleUndo undo = undoSteps[index];
                try
                {
                    RestRequest request = new(undo.Path, undo.Method);
                    if (undo.Body != null)
                    {
                        request.AddStringBody(undo.Body, ContentType.Json);
                    }
                    RestResponse response = await SendAuthenticated(request);
                    if (!response.IsSuccessful)
                    {
                        Log.WriteWarning(kLogCategory, $"Could not {undo.Description} of the failed task: {(int)response.StatusCode} {FirewallWriteErrors.NativeMessage(response)}");
                    }
                }
                catch (Exception exception)
                {
                    Log.WriteError(kLogCategory, $"Could not {undo.Description} of the failed task.", exception);
                }
            }
            undoSteps.Clear();
        }

        private static string RulePath(string ruleId) => RuleActionPath(GuardicoreWriteDefaults.kRulesPath, ruleId);

        /// <summary>The path of a rule below a rules path, e.g. <see cref="GuardicoreWriteDefaults.kRuleDeletePath"/>.</summary>
        private static string RuleActionPath(string rulesPath, string ruleId) => $"{rulesPath}/{Uri.EscapeDataString(ruleId)}";

        private async Task<FirewallStepResult> WriteRule(RenderedFirewallRequest request)
        {
            string marker = StepText(request, FirewallWritePlaceholders.RuleComment);
            string protocol = StepText(request, FirewallWritePlaceholders.RuleProtocol);
            JsonObject body = ParseJson(request.Body) as JsonObject
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"{request.Operation} on '{request.Step.TargetName}': the body is no JSON object.");
            List<string> missingLabels = await ReplaceLabelNamesByIds(request, body);
            if (missingLabels.Count > 0)
            {
                return MissingLabelsFailure(request, missingLabels);
            }
            List<JsonObject> rules = await ConnectionRules(request, marker);
            JsonObject? existing = rules.FirstOrDefault(rule => !writtenRuleIds.Contains(GuardicoreRules.Id(rule)) && GuardicoreRules.HasOnlyProtocol(rule, protocol));
            if (KeepsRuleEnabledState)
            {
                KeepEnabledState(body, existing, rules);
            }
            request.Body = body.ToJsonString();
            if (existing == null)
            {
                FirewallStepResult created = await base.Execute(request);
                if (created.Success)
                {
                    RecordPolicyChange(body);
                    RecordCreatedRule(request, created);
                }
                return created;
            }
            string ruleId = GuardicoreRules.Id(existing);
            writtenRuleIds.Add(ruleId);
            if (GuardicoreRules.Matches(existing, body))
            {
                return Succeeded(request, $"{kAlreadyPresentNote} The rule {ruleId} is unchanged.", [ruleId]);
            }
            RestRequest replaceRequest = new(RulePath(ruleId), Method.Put);
            replaceRequest.AddStringBody(request.Body, ContentType.Json);
            Log.WriteDebug(kLogCategory, $"{request.Operation}: replacing rule {ruleId} of '{request.Step.TargetName}'");
            RestResponse response = await SendAuthenticated(replaceRequest);
            FirewallStepResult replaced = ToResult(request, response, IsSuccess(response));
            if (replaced.Success)
            {
                RecordPolicyChange(existing);
                RecordPolicyChange(body);
                undoSteps.Add(ReplaceUndo(existing, ruleId));
                return replaced with { RuleUids = [ruleId] };
            }
            return replaced;
        }

        /// <summary>
        /// Keeps the enabled state of the connection while new rules are provisioned disabled: a replaced rule keeps its own
        /// state, a rule created for a connection
        /// that already has rules takes theirs (enabled if one of them is). The first rules of a connection keep the state
        /// of the body.
        /// </summary>
        private static void KeepEnabledState(JsonObject body, JsonObject? existing, List<JsonObject> connectionRules)
        {
            if (existing != null)
            {
                body[GuardicoreRules.kEnabled] = GuardicoreRules.IsEnabled(existing);
            }
            else if (connectionRules.Count > 0)
            {
                body[GuardicoreRules.kEnabled] = connectionRules.Any(GuardicoreRules.IsEnabled);
            }
        }

        /// <summary>
        /// The call that undoes the replacement of a rule: a published rule (state UNCHANGED) is reverted to its published
        /// version, which Centra restores completely. A rule with unpublished changes (or without a state) has no other
        /// copy of the content read, so it is written back by the rule edit, which Centra rejects for some rules, see
        /// <see cref="GuardicoreWriteDefaults.kRuleRevertPath"/>.
        /// </summary>
        private static RuleUndo ReplaceUndo(JsonObject existing, string ruleId) => GuardicoreRules.IsUnchanged(existing)
            ? new RuleUndo(Method.Post, RuleActionPath(GuardicoreWriteDefaults.kRuleRevertPath, ruleId), null, $"revert the rule {ruleId}")
            : new RuleUndo(Method.Put, RulePath(ruleId), GuardicoreRules.EditBody(existing).ToJsonString(), $"restore the rule {ruleId}");

        /// <summary>Records how to delete a created rule again, by the id its creation answered.</summary>
        private void RecordCreatedRule(RenderedFirewallRequest request, FirewallStepResult created)
        {
            string createdId = GuardicoreRules.Id(ParseJson(created.Message));
            if (createdId.Length > 0)
            {
                undoSteps.Add(new RuleUndo(Method.Post, RuleActionPath(GuardicoreWriteDefaults.kRuleDeletePath, createdId), null, $"delete the created rule {createdId}"));
            }
            else
            {
                Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': the answer names no rule id, so the rule cannot be deleted again if the task fails.");
            }
        }

        /// <summary>Deletes the rules of the connection that the rule steps of the task did not write.</summary>
        private async Task<FirewallStepResult> DeleteOtherRules(RenderedFirewallRequest request)
        {
            string marker = StepText(request, FirewallWritePlaceholders.RuleComment);
            List<JsonObject> otherRules = [.. (await ConnectionRules(request, marker)).Where(rule => GuardicoreRules.Id(rule).Length > 0 && !writtenRuleIds.Contains(GuardicoreRules.Id(rule)))];
            List<string> ruleIds = [.. otherRules.Select(GuardicoreRules.Id)];
            if (ruleIds.Count == 0)
            {
                return Succeeded(request, "The connection has no other rule.");
            }
            foreach (JsonObject rule in otherRules)
            {
                string ruleId = GuardicoreRules.Id(rule);
                RenderedFirewallRequest deleteRequest = new() { Step = request.Step, Method = request.Method, Path = request.Path, Body = request.Body };
                Dictionary<string, FirewallPlaceholderValue> values = new() { { FirewallWritePlaceholders.RuleId, new(ruleId, false) } };
                FirewallTemplateRenderer.ResolveRuntimePlaceholders(deleteRequest, values);
                FirewallStepResult result = await base.Execute(deleteRequest);
                if (!result.Success && result.Error?.Kind != FirewallWriteErrorKind.NotFound)
                {
                    return result;
                }
                RecordPolicyChange(rule);
                undoSteps.Add(new RuleUndo(Method.Post, RuleActionPath(GuardicoreWriteDefaults.kRuleUndeletePath, ruleId), null, $"undelete the rule {ruleId}"));
            }
            return Succeeded(request, $"Deleted the rules {string.Join(", ", ruleIds)}.", ruleIds);
        }

        /// <summary>Records that a rule of the given ruleset (as written or as read) was changed, so the next publish includes the ruleset.</summary>
        private void RecordPolicyChange(JsonObject rule)
        {
            policyChanged = true;
            string ruleset = GuardicoreLabelCriteria.Text(rule["ruleset_name"]).Trim();
            if (ruleset.Length > 0)
            {
                changedRulesets.Add(ruleset);
            }
            else
            {
                changedRuleWithoutRuleset = true;
            }
        }

        /// <summary>
        /// Publishes a revision if a rule was changed; otherwise there is nothing to publish. The revision holds only the
        /// rulesets the task changed, unless the body names rulesets itself or a changed rule has no ruleset, which a
        /// revision cannot name: then all unpublished changes are published, and a warning says so.
        /// </summary>
        private async Task<FirewallStepResult> PublishIfChanged(RenderedFirewallRequest request)
        {
            if (!policyChanged)
            {
                return Succeeded(request, "Nothing to publish: no rule was changed.");
            }
            string rulesetsNote = RestrictToChangedRulesets(request);
            FirewallStepResult published = await base.Execute(request);
            if (!published.Success)
            {
                return published;
            }
            string revision = GuardicoreLabelCriteria.Text(ParseJson(published.Message)?[GuardicoreWriteDefaults.kRevisionField]);
            string message = revision.Length > 0
                ? $"Published revision {revision}{rulesetsNote}."
                : $"Published a revision{rulesetsNote}. {published.Message}".Trim();
            return published with { Message = message };
        }

        /// <summary>Adds the changed rulesets to the publish body (see <see cref="PublishIfChanged"/>) and returns a note on them.</summary>
        private string RestrictToChangedRulesets(RenderedFirewallRequest request)
        {
            JsonObject? body = ParseJson(request.Body) as JsonObject;
            if (body == null || body.ContainsKey(GuardicoreWriteDefaults.kRulesetsField))
            {
                return "";
            }
            if (changedRuleWithoutRuleset)
            {
                Log.WriteWarning(kLogCategory, $"{request.Operation}: a changed rule has no ruleset, so the revision publishes all unpublished rule changes, also those of others.");
                return " of all unpublished rule changes";
            }
            body[GuardicoreWriteDefaults.kRulesetsField] = new JsonArray([.. changedRulesets.Select(ruleset => (JsonNode?)JsonValue.Create(ruleset))]);
            request.Body = body.ToJsonString();
            return $" of the rulesets {string.Join(", ", changedRulesets)}";
        }

        /// <summary>
        /// The rules of the Allow section that name the marker of the connection, read once per client, without the rules
        /// deleted but not yet published; the rule list is paged until the total it names is reached.
        /// </summary>
        private async Task<List<JsonObject>> ConnectionRules(RenderedFirewallRequest request, string marker)
        {
            if (connectionRules.TryGetValue(marker, out List<JsonObject>? cached))
            {
                return cached;
            }
            List<JsonObject> rules = [];
            int readCount = 0;
            for (int page = 0; page < kMaxPages; page++)
            {
                RestRequest listRequest = new(GuardicoreWriteDefaults.kRulesPath, Method.Get);
                AddPaging(listRequest, readCount);
                RestResponse response = await SendAuthenticated(listRequest);
                if (!response.IsSuccessful)
                {
                    throw ReadFailure(response, request, "the segmentation rules");
                }
                JsonNode? content = ParseJson(response.Content);
                JsonArray objects = content?["objects"] as JsonArray ?? [];
                readCount += objects.Count;
                rules.AddRange(objects.OfType<JsonObject>().Where(rule => GuardicoreRules.BelongsTo(rule, GuardicoreWriteDefaults.kAllowSection, marker)
                    && !GuardicoreRules.IsDeleted(rule)));
                if (IsLastPage(objects.Count, readCount, TotalOf(content)))
                {
                    connectionRules[marker] = rules;
                    return rules;
                }
            }
            throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"Reading the segmentation rules did not end after {kMaxPages} pages.");
        }

        /// <summary>
        /// Replaces the labels the sides name by "key: value" by their ids, looked up once per label.
        /// </summary>
        /// <returns>The names of the labels that do not exist.</returns>
        private async Task<List<string>> ReplaceLabelNamesByIds(RenderedFirewallRequest request, JsonObject body)
        {
            List<string> missing = [];
            List<JsonNode?> sides = [body["source"], body["destination"]];
            foreach (JsonArray andLabels in sides
                .Select(side => side?["labels"]?["or_labels"]).OfType<JsonArray>()
                .SelectMany(orLabels => orLabels).Select(group => group?["and_labels"]).OfType<JsonArray>())
            {
                for (int index = 0; index < andLabels.Count; index++)
                {
                    string name = GuardicoreLabelCriteria.Text(andLabels[index]);
                    string? labelId = await LabelIdOf(request, name);
                    if (labelId == null)
                    {
                        missing.Add(name);
                        continue;
                    }
                    andLabels[index] = JsonValue.Create(labelId);
                }
            }
            return [.. missing.Distinct(StringComparer.Ordinal)];
        }

        private async Task<string?> LabelIdOf(RenderedFirewallRequest request, string name)
        {
            if (labelIdsByName.TryGetValue(name, out string? cached))
            {
                return cached;
            }
            DynamicIpLabel? label = DynamicIpLabel.FromGroupName(name, null);
            string? labelId = null;
            if (label != null)
            {
                JsonObject? found = await FindLabel(request, label.Key, label.Value);
                labelId = found == null ? null : GuardicoreRules.Id(found);
            }
            labelIdsByName[name] = string.IsNullOrEmpty(labelId) ? null : labelId;
            return labelIdsByName[name];
        }

        /// <summary>A rule that names labels Guardicore does not have fails and names them, instead of being written without them.</summary>
        private static FirewallStepResult MissingLabelsFailure(RenderedFirewallRequest request, List<string> missingLabels)
        {
            string message = $"The rule '{request.Step.TargetName}' is not written: the labels {string.Join(", ", missingLabels)} do not exist in Guardicore. " +
                "Provision them first (they are requested with the connection) or create them in Guardicore.";
            Log.WriteWarning(kLogCategory, message);
            FirewallWriteError error = new(FirewallWriteErrorKind.NotFound, message, kStatusNotFound, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusNotFound, message, error);
        }

        private static string StepText(RenderedFirewallRequest request, string placeholder)
        {
            string value = request.Step.Values.GetValueOrDefault(placeholder)?.Value ?? "";
            return value.Length > 0
                ? value
                : throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{request.Operation} on '{request.Step.TargetName}' names no {placeholder}.");
        }
    }
}
