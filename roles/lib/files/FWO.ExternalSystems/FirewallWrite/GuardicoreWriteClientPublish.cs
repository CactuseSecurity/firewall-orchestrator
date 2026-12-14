using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Publishes the rule changes of a task as a policy revision that holds only the rulesets the task changed. A Centra
    /// that cannot publish single rulesets (v51.15 rejects the field <see cref="GuardicoreWriteDefaults.kRulesetsField"/>)
    /// can only publish all unpublished changes. It does so only if no other ruleset and no label group has unpublished
    /// changes, so that changes others made in the Centra UI are never published by FWO; otherwise the task fails, names
    /// them, and its rule changes are undone.
    /// </summary>
    public partial class GuardicoreWriteClient
    {
        private const int kStatusBadRequest = 400;
        private const string kValidationMessageField = "message";
        private const string kValidationFieldsField = "json";
        private const string kRulesetField = "ruleset_name";
        private const string kNameField = "name";
        private const string kNoRuleset = "(no ruleset)";
        private const string kLabelGroupsDescription = "the label groups";

        /// <summary>The unpublished changes of others, by the rulesets of the changed rules and the names of the changed label groups.</summary>
        private sealed record ForeignDrafts(List<string> Rulesets, List<string> LabelGroups)
        {
            public bool Any => Rulesets.Count > 0 || LabelGroups.Count > 0;
        }

        /// <summary>
        /// Publishes a revision if a rule was changed; otherwise there is nothing to publish. The revision holds only the
        /// rulesets the task changed, unless the body names rulesets itself or a changed rule has no ruleset, which a
        /// revision cannot name: then all unpublished changes are published, and a warning says so. A Centra that does not
        /// know the rulesets field publishes all changes only if there are no unpublished changes of others, see
        /// <see cref="PublishAllWithoutForeignDrafts"/>.
        /// </summary>
        private async Task<FirewallStepResult> PublishIfChanged(RenderedFirewallRequest request)
        {
            if (!policyChanged)
            {
                return Succeeded(request, "Nothing to publish: no rule was changed.");
            }
            string? unrestrictedBody = request.Body;
            (string rulesetsNote, bool restricted) = RestrictToChangedRulesets(request);
            FirewallStepResult published;
            if (restricted)
            {
                (published, rulesetsNote) = await PublishRestricted(request, unrestrictedBody, rulesetsNote);
            }
            else
            {
                published = await base.Execute(request);
            }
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

        /// <summary>
        /// Publishes a revision restricted to the changed rulesets. If Centra does not know the rulesets field, the answer
        /// is not logged as a failure: all unpublished changes are published instead, see
        /// <see cref="PublishAllWithoutForeignDrafts"/>, and only that step is logged.
        /// </summary>
        /// <param name="request">The publish step, with the body restricted to the changed rulesets.</param>
        /// <param name="unrestrictedBody">The body without the rulesets field, for the fallback.</param>
        /// <param name="rulesetsNote">The note on the restricted rulesets.</param>
        /// <returns>The result of the publish and the note on what it published.</returns>
        private async Task<(FirewallStepResult Result, string Note)> PublishRestricted(RenderedFirewallRequest request, string? unrestrictedBody, string rulesetsNote)
        {
            await ResolveRuntimeValues(request);
            FirewallTemplateRenderer.EnsureResolved(request);
            RestResponse response = await SendRendered(request);
            bool success = IsSuccess(response);
            if (!success && RejectsRulesetsField(response))
            {
                request.Body = unrestrictedBody;
                return await PublishAllWithoutForeignDrafts(request, (int)response.StatusCode);
            }
            return (ToResult(request, response, success), rulesetsNote);
        }

        /// <summary>
        /// Adds the changed rulesets to the publish body (see <see cref="PublishIfChanged"/>) and returns a note on them and
        /// whether the client restricted the revision to them.
        /// </summary>
        private (string Note, bool Restricted) RestrictToChangedRulesets(RenderedFirewallRequest request)
        {
            JsonObject? body = ParseJson(request.Body) as JsonObject;
            if (body == null || body.ContainsKey(GuardicoreWriteDefaults.kRulesetsField))
            {
                return ("", false);
            }
            if (changedRuleWithoutRuleset)
            {
                Log.WriteWarning(kLogCategory, $"{request.Operation}: a changed rule has no ruleset, so the revision publishes all unpublished rule changes, also those of others.");
                return (" of all unpublished rule changes", false);
            }
            body[GuardicoreWriteDefaults.kRulesetsField] = new JsonArray([.. changedRulesets.Select(ruleset => (JsonNode?)JsonValue.Create(ruleset))]);
            request.Body = body.ToJsonString();
            return ($" of the rulesets {string.Join(", ", changedRulesets)}", true);
        }

        /// <summary>
        /// Whether Centra rejected the publish because it does not know the rulesets field, i.e. answered 400 with a
        /// validation error for it, e.g. {"message":{"json":{"rulesets":["Unknown field."]}}}.
        /// </summary>
        private static bool RejectsRulesetsField(RestResponse response)
        {
            if ((int)response.StatusCode != kStatusBadRequest)
            {
                return false;
            }
            JsonObject? validation = (ParseJson(response.Content) as JsonObject)?[kValidationMessageField] as JsonObject;
            JsonObject? invalidFields = validation?[kValidationFieldsField] as JsonObject;
            return invalidFields?.ContainsKey(GuardicoreWriteDefaults.kRulesetsField) == true;
        }

        /// <summary>
        /// Publishes all unpublished changes, for a Centra that cannot publish single rulesets, but only if all of them lie
        /// in the rulesets the task changed (as a revision of these rulesets would publish them as well). Unpublished
        /// changes in other rulesets or of label groups fail the task instead. A change made in the Centra UI between the
        /// check and the publish would still be published.
        /// </summary>
        /// <param name="request">The publish step, with the body without the rulesets field.</param>
        /// <param name="rejectedStatus">The HTTP status of the answer that rejected the rulesets field.</param>
        /// <returns>The result of the publish and the note on what it published.</returns>
        private async Task<(FirewallStepResult Result, string Note)> PublishAllWithoutForeignDrafts(RenderedFirewallRequest request, int rejectedStatus)
        {
            ForeignDrafts foreignDrafts = await FindForeignDrafts(request);
            if (foreignDrafts.Any)
            {
                return (ForeignDraftsFailure(request, rejectedStatus, foreignDrafts), "");
            }
            string rulesets = string.Join(", ", changedRulesets);
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': this Centra cannot publish single rulesets " +
                $"(it does not know the field '{GuardicoreWriteDefaults.kRulesetsField}'). Only the rulesets {rulesets} have unpublished changes, so all changes are published.");
            FirewallStepResult published = await base.Execute(request);
            return (published, $" of all unpublished changes, which only the rulesets {rulesets} had (this Centra cannot publish single rulesets)");
        }

        /// <summary>
        /// Reads the rules and label groups with unpublished changes (any state but UNCHANGED, also a missing state) outside
        /// the rulesets the task changed.
        /// </summary>
        private async Task<ForeignDrafts> FindForeignDrafts(RenderedFirewallRequest request)
        {
            List<JsonObject> rules = await ListAll(request, GuardicoreWriteDefaults.kRulesPath, AddPaging, kRulesDescription);
            List<JsonObject> labelGroups = await ListAll(request, GuardicoreWriteDefaults.kLabelGroupsPath, AddLabelGroupPaging, kLabelGroupsDescription);
            List<string> rulesets = [.. rules.Where(rule => !GuardicoreRules.IsUnchanged(rule))
                .Select(RulesetOf)
                .Where(ruleset => !changedRulesets.Contains(ruleset))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)];
            List<string> groups = [.. labelGroups.Where(group => !GuardicoreRules.IsUnchanged(group))
                .Select(LabelGroupName)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase)];
            return new ForeignDrafts(rulesets, groups);
        }

        private static string RulesetOf(JsonObject rule)
        {
            string ruleset = GuardicoreLabelCriteria.Text(rule[kRulesetField]).Trim();
            return ruleset.Length > 0 ? ruleset : kNoRuleset;
        }

        private static string LabelGroupName(JsonObject labelGroup)
        {
            string name = GuardicoreLabelCriteria.Text(labelGroup[kNameField]).Trim();
            return name.Length > 0 ? name : GuardicoreRules.Id(labelGroup);
        }

        /// <summary>
        /// The failure of a publish that would also publish the unpublished changes of others. It is a conflict, so the
        /// task is tried again later, when the changes may have been published or discarded in the Centra UI.
        /// </summary>
        private static FirewallStepResult ForeignDraftsFailure(RenderedFirewallRequest request, int rejectedStatus, ForeignDrafts foreignDrafts)
        {
            List<string> changed = [];
            if (foreignDrafts.Rulesets.Count > 0)
            {
                changed.Add($"the rulesets {string.Join(", ", foreignDrafts.Rulesets)}");
            }
            if (foreignDrafts.LabelGroups.Count > 0)
            {
                changed.Add($"the label groups {string.Join(", ", foreignDrafts.LabelGroups)}");
            }
            string message = $"Nothing is published: this Centra cannot publish single rulesets (it does not know the field '{GuardicoreWriteDefaults.kRulesetsField}'), " +
                $"so a revision would also publish the unpublished changes in {string.Join(" and ", changed)}. " +
                "Publish or discard these changes in the Centra UI; the rule changes of this task are undone, and the task is tried again.";
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            FirewallWriteError error = new(FirewallWriteErrorKind.Conflict, message, rejectedStatus, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, rejectedStatus, message, error);
        }

        /// <summary>Asks the label groups list for the page that starts after the objects read so far; it knows offset and limit only.</summary>
        private static void AddLabelGroupPaging(RestRequest listRequest, int readCount)
        {
            listRequest.AddQueryParameter(GuardicoreWriteDefaults.kLabelGroupPageStartParameter, readCount.ToString(CultureInfo.InvariantCulture));
            listRequest.AddQueryParameter(GuardicoreWriteDefaults.kLabelGroupPageSizeParameter, kPageSize.ToString(CultureInfo.InvariantCulture));
        }
    }
}
