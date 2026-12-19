using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes the rules of modelled connections to the draft rule sets of the apps, one rule per connection, see
    /// <see cref="LabelRuleStepPlanner"/>. The rules of a connection are found by its marker in their description, in the
    /// rule sets FWO created (external data set <see cref="IllumioWriteDefaults.kExternalDataSet"/>), so repeated requests
    /// change nothing:
    /// <list type="bullet">
    /// <item>the rule set of the app is looked up by its name among FWO's rule sets, and created as FWO's, scoped to the
    /// App label of the app, if it is missing; the App label is created if it does not exist. A rule set of that name
    /// that FWO did not create fails the step, as does one pending deletion,</item>
    /// <item>a rule step changes the existing rule of the connection in that rule set (PUT on its href) unless it already
    /// is as requested, and creates the rule otherwise; the IP lists the sides name are replaced by their draft hrefs, and
    /// an IP list that does not exist (or is pending deletion) fails the step and is named,</item>
    /// <item>while new rules are provisioned disabled (<see cref="KeepsRuleEnabledState"/>), a rule step never changes the
    /// enabled state: a changed rule keeps its state, and a rule created for a connection that already has rules takes
    /// theirs (enabled if one of them is),</item>
    /// <item>the delete step deletes the rules of the connection the rule step did not write, in all of FWO's rule sets
    /// (all of them for rule_delete), e.g. after the connection moved to another rule set.</item>
    /// </list>
    /// Every changed rule set is provisioned with the task (or reverted if it fails), with all its pending draft changes,
    /// also those of others; an FWO IP list a rule names that is only in the draft is provisioned with it. A rule found as
    /// requested whose own draft change is still pending (written by a task that did not provision it) is provisioned too.
    /// More than <c>max_results</c> FWO rule sets are read as an asynchronous job of the PCE.
    /// </summary>
    public partial class IllumioWriteClient
    {
        private const string kRuleSetsDescription = "the rule sets of FWO";
        private const string kRuleSegment = "/sec_rules/";
        private const string kDraftSegment = "/sec_policy/draft/";
        private const string kActiveSegment = "/sec_policy/active/";
        private const string kRulesField = "rules";
        private const string kScopesField = "scopes";
        private const string kLabelField = "label";
        private const string kKeyField = "key";
        private const string kValueField = "value";
        private const string kIpListActor = "ip_list";
        private const string kExternalDataSetParameter = "external_data_set";
        private const string kPreferHeader = "Prefer";
        private const string kRespondAsync = "respond-async";
        private const string kLocationHeader = "Location";
        private const string kJobStatusField = "status";
        private const string kJobResultField = "result";
        private const string kJobDone = "done";
        private const string kJobFailed = "failed";
        private const int kStatusAccepted = 202;
        private const int kStatusNotFound = 404;
        private const int kMaxJobPolls = 600;
        private static readonly TimeSpan JobPollInterval = TimeSpan.FromSeconds(1);
        private static readonly char[] PathSeparatorsNotAllowed = ['?', '#', '\\'];
        private static readonly IReadOnlyList<string> RuleSides = new List<string> { "consumers", "providers" }.AsReadOnly();

        private readonly HashSet<string> writtenRuleHrefs = new(StringComparer.Ordinal);
        private List<JsonObject>? fwoRuleSets;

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

        private async Task<FirewallStepResult> WriteRule(RenderedFirewallRequest request)
        {
            string marker = StepText(request, FirewallWritePlaceholders.RuleComment);
            JsonObject body = ParseJson(request.Body) as JsonObject
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.Configuration, $"{request.Operation} on '{request.Step.TargetName}': the body is no JSON object.");
            List<string> missingIpLists = await ReplaceIpListNamesByHrefs(request, body);
            if (missingIpLists.Count > 0)
            {
                return MissingIpListsFailure(request, missingIpLists);
            }
            (JsonObject? ruleSet, FirewallStepResult? failure) = await TargetRuleSet(request, StepText(request, FirewallWritePlaceholders.RuleName));
            if (ruleSet == null)
            {
                return failure!;
            }
            string ruleSetHref = ValidRuleSetHref(Text(ruleSet[kHrefField]));
            List<JsonObject> connectionRules = await ConnectionRules(request, marker);
            List<JsonObject> candidates = [.. connectionRules.Where(rule => RuleSetOf(rule) == ruleSetHref && !writtenRuleHrefs.Contains(RuleHref(rule)))];
            JsonObject? existing = candidates.FirstOrDefault(rule => IllumioRules.Matches(rule, WithoutEnabled(body))) ?? candidates.FirstOrDefault();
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
            List<string> ruleHrefs = [.. (await ConnectionRules(request, marker)).Select(RuleHref).Where(href => !writtenRuleHrefs.Contains(href))];
            if (ruleHrefs.Count == 0)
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
                if (!result.Success && result.Error?.Kind != FirewallWriteErrorKind.NotFound)
                {
                    return result;
                }
                Track(changedRuleSets, ruleSetHref);
            }
            return Succeeded(request, $"Deleted the rules {string.Join(", ", ruleHrefs)}.") with { RuleUids = [.. ruleHrefs.Select(ActiveHref)] };
        }

        /// <summary>
        /// Replaces the IP lists the rule sides name by name by their draft hrefs. An FWO IP list that is only in the draft
        /// (created or changed by an earlier task that did not provision it) is provisioned with the task, as the rule needs it.
        /// </summary>
        /// <returns>The names of the IP lists that do not exist or are pending deletion.</returns>
        private async Task<List<string>> ReplaceIpListNamesByHrefs(RenderedFirewallRequest request, JsonObject body)
        {
            List<string> missing = [];
            foreach (JsonObject ipList in RuleSides.Select(side => body[side]).OfType<JsonArray>().SelectMany(actors => actors)
                .Select(actor => actor?[kIpListActor]).OfType<JsonObject>().Where(ipList => ipList[kHrefField] == null))
            {
                string name = Text(ipList[kNameField]);
                JsonObject? found = name.Length > 0 ? await FindIpList(request, name) : null;
                if (found == null || UpdateType(found) == kUpdateTypeDelete)
                {
                    missing.Add(name);
                    continue;
                }
                string href = ValidIpListHref(Text(found[kHrefField]));
                ipList.Remove(kNameField);
                ipList[kHrefField] = href;
                if (IsOwned(found) && UpdateType(found).Length > 0)
                {
                    Track(href);
                }
            }
            return [.. missing.Distinct(StringComparer.Ordinal)];
        }

        /// <summary>A rule that names IP lists the PCE does not have fails and names them, instead of being written without them.</summary>
        private FirewallStepResult MissingIpListsFailure(RenderedFirewallRequest request, List<string> missingIpLists)
        {
            string message = $"The rule '{request.Step.TargetName}' is not written: the IP lists {string.Join(", ", missingIpLists)} do not exist on " +
                $"'{Management.Name}' (or are deleted in the draft policy). Provision them first (they are requested with the connection).";
            Log.WriteWarning(kLogCategory, message);
            FirewallWriteError error = new(FirewallWriteErrorKind.NotFound, message, kStatusNotFound, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusNotFound, message, error);
        }

        /// <summary>
        /// The FWO rule set of the name, created if missing. Returns the rule set, or the failed step if a rule set of the name
        /// is not FWO's or is pending deletion, or if creating it failed.
        /// </summary>
        private async Task<(JsonObject? RuleSet, FirewallStepResult? Failure)> TargetRuleSet(RenderedFirewallRequest request, string name)
        {
            JsonObject? ruleSet = (await FwoRuleSets(request)).FirstOrDefault(candidate => GuardicoreRulesets.AreSame(Text(candidate[kNameField]), name));
            if (ruleSet != null)
            {
                return UpdateType(ruleSet) == kUpdateTypeDelete
                    ? (null, RuleSetFailure(request, $"The rule set '{name}' is deleted in the draft policy of '{Management.Name}'; " +
                        "provision or revert its deletion in the PCE first."))
                    : (ruleSet, null);
            }
            if (await FindNamedRuleSet(request, name))
            {
                return (null, RuleSetFailure(request, $"The rule set '{name}' exists on '{Management.Name}', but FWO did not create it (its external " +
                    $"data set is not '{IllumioWriteDefaults.kExternalDataSet}'). FWO writes its rules to its own rule sets only; rename it in the PCE."));
            }
            return await CreateRuleSet(request, name);
        }

        /// <summary>Whether a rule set of the name exists in the draft policy; the name filter of the PCE matches parts of names.</summary>
        private async Task<bool> FindNamedRuleSet(RenderedFirewallRequest request, string name)
        {
            Dictionary<string, string> query = new() { { kNameField, name } };
            List<JsonObject> ruleSets = await ReadCollection(request, orgPath + IllumioWriteDefaults.kRuleSetsPath, query, $"the rule set '{name}'");
            return ruleSets.Exists(ruleSet => GuardicoreRulesets.AreSame(Text(ruleSet[kNameField]), name));
        }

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
            fwoRuleSets!.Add(body);
            Track(changedRuleSets, href);
            return (body, null);
        }

        /// <summary>
        /// The href of the App label the rule set is scoped to, created if it does not exist (labels have no draft, so a new
        /// label applies at once and stays if the task fails). Returns the href, or the failed step if creating it failed,
        /// e.g. because its key is no label dimension of the PCE.
        /// </summary>
        private async Task<(string? Href, FirewallStepResult? Failure)> AppLabelHref(RenderedFirewallRequest request, DynamicIpLabel label)
        {
            string labelsPath = orgPath + IllumioWriteDefaults.kLabelsPath;
            Dictionary<string, string> query = new() { { kKeyField, label.Key }, { kValueField, label.Value } };
            List<JsonObject> labels = await ReadCollection(request, labelsPath, query, $"the label '{label.Name}'");
            JsonObject? found = labels.Find(candidate => Text(candidate[kKeyField]) == label.Key && Text(candidate[kValueField]) == label.Value);
            if (found != null)
            {
                return (ValidLabelHref(Text(found[kHrefField])), null);
            }
            JsonObject body = new()
            {
                [kKeyField] = label.Key,
                [kValueField] = label.Value,
                [IllumioWriteDefaults.kExternalDataSetField] = IllumioWriteDefaults.kExternalDataSet,
                [IllumioWriteDefaults.kExternalDataReferenceField] = label.Name
            };
            RestRequest createRequest = new(labelsPath, Method.Post);
            createRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(createRequest);
            if (!response.IsSuccessful)
            {
                FirewallStepResult result = ToResult(request, response, false);
                return (null, result with
                {
                    Message = $"The App label '{label.Name}' of the rule set does not exist, and creating it failed " +
                    $"(is '{label.Key}' a label dimension of the PCE?). {result.Message}".Trim()
                });
            }
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': created the App label '{label.Name}'.");
            return (ValidLabelHref(Text(ParseJson(response.Content)?[kHrefField])), null);
        }

        private static FirewallStepResult RuleSetFailure(RenderedFirewallRequest request, string message)
        {
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            FirewallWriteError error = new(FirewallWriteErrorKind.Unsupported, message, kStatusOk, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusOk, message, error);
        }

        /// <summary>
        /// The rules of FWO's rule sets that carry the marker of the connection, without those pending deletion in the draft
        /// (and without the rules of rule sets pending deletion).
        /// </summary>
        private async Task<List<JsonObject>> ConnectionRules(RenderedFirewallRequest request, string marker) =>
            [.. (await FwoRuleSets(request)).Where(ruleSet => UpdateType(ruleSet) != kUpdateTypeDelete)
                .SelectMany(ruleSet => ruleSet[kRulesField] as JsonArray ?? []).OfType<JsonObject>()
                .Where(rule => IllumioRules.BelongsTo(rule, marker) && UpdateType(rule) != kUpdateTypeDelete && RuleHref(rule).Length > 0)];

        /// <summary>The rule sets FWO created, with their rules, read once per client from the draft policy.</summary>
        private async Task<List<JsonObject>> FwoRuleSets(RenderedFirewallRequest request)
        {
            if (fwoRuleSets == null)
            {
                Dictionary<string, string> query = new() { { kExternalDataSetParameter, IllumioWriteDefaults.kExternalDataSet } };
                List<JsonObject> ruleSets = await ReadCollection(request, orgPath + IllumioWriteDefaults.kRuleSetsPath, query, kRuleSetsDescription);
                fwoRuleSets = [.. ruleSets.Where(IsOwned)];
            }
            return fwoRuleSets;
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
                    throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"The PCE job {jobPath} reading {description} failed.");
                }
                await WaitBeforeNextPoll();
            }
            throw new FirewallWriteException(FirewallWriteErrorKind.Unreachable, $"The PCE job {jobPath} reading {description} did not finish in time.");
        }

        private static void AddQuery(RestRequest request, Dictionary<string, string> query)
        {
            foreach ((string name, string value) in query)
            {
                request.AddQueryParameter(name, value);
            }
        }

        /// <summary>
        /// Returns a path the PCE names (a job or its result) after checking that it lies in the org: FWO sends its calls and
        /// credentials to no other path.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the path is no plain path below the org.</exception>
        private string ValidOrgPath(string path)
        {
            bool valid = path.StartsWith(orgPath + "/", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal)
                && !path.Contains("//", StringComparison.Ordinal) && path.IndexOfAny(PathSeparatorsNotAllowed) < 0;
            return valid ? path : throw InvalidHref(path, "path of the org");
        }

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

        private string ValidLabelHref(string href) =>
            IsNumberedPath(href, orgPath + IllumioWriteDefaults.kLabelsPath + "/") ? href : throw InvalidHref(href, "label");

        private static bool IsNumberedPath(string href, string prefix)
        {
            string id = href.StartsWith(prefix, StringComparison.Ordinal) ? href[prefix.Length..] : "";
            return id.Length > 0 && id.All(char.IsAsciiDigit);
        }

        private FirewallWriteException InvalidHref(string href, string kind)
        {
            string shownHref = href.Length > kMaxHrefLengthInMessage ? href[..kMaxHrefLengthInMessage] + "..." : href;
            return new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"The PCE named '{shownHref}' as {kind}, which is not in org path '{orgPath}'.");
        }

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

        private static string StepText(RenderedFirewallRequest request, string placeholder)
        {
            string value = request.Step.Values.GetValueOrDefault(placeholder)?.Value ?? "";
            return value.Length > 0
                ? value
                : throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{request.Operation} on '{request.Step.TargetName}' names no {placeholder}.");
        }
    }
}
