using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes groups as IP lists to an Illumio Core PCE (REST API v2). The client authenticates every call with the API key
    /// of the export credentials (key id as user, secret as password, HTTP basic auth) in the org named by the config path
    /// of the management, and looks every IP list up by its name in the draft policy first, so that repeated requests change
    /// nothing:
    /// <list type="bullet">
    /// <item>an IP list that does not exist yet is created with the rendered <see cref="FirewallWriteOperation.LabelWrite"/>
    /// call, unless the step names a former value of the label: the IP list of the former name is then renamed in place, so
    /// that the rules keep referencing it,</item>
    /// <item>the entries of an existing IP list are set to the target addresses (see <see cref="IllumioIpRanges.TargetEntries"/>);
    /// an IP list that already has them is left alone,</item>
    /// <item>an IP list is deleted by the rendered <see cref="FirewallWriteOperation.LabelDelete"/> call with its looked up id;
    /// one that does not exist any more counts as deleted,</item>
    /// <item>only IP lists FWO created (external data set <see cref="IllumioWriteDefaults.kExternalDataSet"/>) are changed,
    /// renamed or deleted; an IP list of the same name that FWO did not create fails the step,</item>
    /// <item>an FWO IP list whose draft change is still pending (an earlier task wrote it, but did not provision it, e.g.
    /// after a failed revert or a crash) is provisioned with the task when it already is as requested, as is one pending
    /// deletion that is to be deleted; an FWO IP list pending deletion that is to be written or renamed is restored by
    /// reverting its deletion first.</item>
    /// </list>
    /// Rules are written to the rule sets of the apps, see the rule part of the client (IllumioWriteClientRules.cs), and the
    /// App labels of the apps to the workloads of their app servers, see IllumioWriteClientWorkloads.cs.
    /// All changes go to the draft policy. <see cref="FirewallWriteOperation.Publish"/> provisions exactly the IP lists and
    /// rule sets the session changed or found pending (change_subset), and <see cref="Discard"/> reverts their draft changes
    /// after an error. So pending draft changes of FWO's IP lists and rule sets, also those made by others, are provisioned
    /// or reverted with the task; drafts of IP lists and rule sets FWO did not create are never provisioned.
    /// </summary>
    public partial class IllumioWriteClient : FirewallWriteClient
    {
        private const string kVendor = "Illumio";
        private const string kLogCategory = "Firewall Write";
        private const string kOrgPathPrefix = "/orgs/";
        private const string kChangeSubsetField = "change_subset";
        private const string kIpListsField = "ip_lists";
        private const string kRuleSetsField = "rule_sets";
        private const string kHrefField = "href";
        private const string kNameField = "name";
        private const string kRangesField = "ip_ranges";
        private const string kUpdateTypeField = "update_type";
        private const string kUpdateTypeCreate = "create";
        private const string kUpdateTypeUpdate = "update";
        private const string kUpdateTypeDelete = "delete";
        private const string kMaxResultsParameter = "max_results";
        private const int kMaxResults = 500;
        private const int kDefaultOrgId = 1;
        private const int kStatusOk = 200;
        private const string kPendingDeletionNote = "The IP list is deleted in the draft policy only; the deletion is provisioned with the task.";
        private const int kMaxHrefLengthInMessage = 200;

        private readonly string orgPath;
        private readonly string ipListPathPrefix;
        private readonly List<string> changedIpLists = [];
        private readonly List<string> changedRuleSets = [];
        private string authorization = "";

        /// <summary>Creates a client for the management's host and org.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the config path of the management is no org id.</exception>
        public IllumioWriteClient(Management management, bool checkCertificates = true, int? responseTimeout = null)
            : base(HostUrl(management, IllumioWriteDefaults.kApiBasePath), management, checkCertificates, responseTimeout)
        {
            orgPath = kOrgPathPrefix + OrgId(management).ToString(CultureInfo.InvariantCulture);
            ipListPathPrefix = orgPath + IllumioWriteDefaults.kIpListsPath + "/";
        }

        /// <summary>The IP lists (draft hrefs) the session changed or found pending, and has not provisioned yet.</summary>
        public IReadOnlyList<string> ChangedIpLists => changedIpLists;

        /// <summary>The rule sets (draft hrefs) the session changed or found pending, and has not provisioned yet.</summary>
        public IReadOnlyList<string> ChangedRuleSets => changedRuleSets;

        /// <summary>The number of draft objects (IP lists and rule sets) the task changed so far.</summary>
        private int ChangeCount => changedIpLists.Count + changedRuleSets.Count;

        /// <summary>
        /// Returns the org of a management: its config path, org 1 if that is empty.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the config path is no positive number.</exception>
        public static int OrgId(Management management)
        {
            ArgumentNullException.ThrowIfNull(management);
            string configPath = management.ConfigPath?.Trim() ?? "";
            if (configPath.Length == 0)
            {
                return kDefaultOrgId;
            }
            return int.TryParse(configPath, NumberStyles.None, CultureInfo.InvariantCulture, out int orgId) && orgId > 0
                ? orgId
                : throw new FirewallWriteException(FirewallWriteErrorKind.Configuration,
                    $"The config path '{configPath}' of management '{management.Name}' is no Illumio org id.");
        }

        /// <summary>
        /// Checks the API key: the PCE has no session, so the key is tried on the IP lists of the org, which fails for a
        /// wrong key (401) or an org the key may not read (403, 404).
        /// </summary>
        public override async Task Login()
        {
            (string user, string secret) = ExportCredentials();
            authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}"));
            RestRequest request = new(orgPath + IllumioWriteDefaults.kIpListsPath, Method.Get);
            request.AddQueryParameter(kMaxResultsParameter, "1");
            RestResponse response = await SendAuthenticated(request);
            if (!response.IsSuccessful)
            {
                throw LoginFailure(response, kVendor);
            }
        }

        /// <inheritdoc/>
        protected override void AddAuthentication(RestRequest request)
        {
            request.AddHeader("Authorization", authorization);
        }

        /// <inheritdoc/>
        public override async Task<FirewallStepResult> Execute(RenderedFirewallRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            InOrg(request);
            return request.Operation switch
            {
                FirewallWriteOperation.LabelWrite => request.Step.AssetAddresses is List<string> appServers
                    ? await WriteAppLabel(request, appServers)
                    : await WriteIpList(request),
                FirewallWriteOperation.LabelDelete => request.Step.AssetAddresses != null
                    ? await TakeAppLabelFromWorkloads(request)
                    : await DeleteIpList(request),
                FirewallWriteOperation.RuleCreate => await WriteRule(request),
                FirewallWriteOperation.RuleDelete => await DeleteOtherRules(request),
                FirewallWriteOperation.Publish => await Provision(request),
                _ => throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"{request.Operation} is not supported for {kVendor}.")
            };
        }

        /// <summary>Reverts the draft changes of the IP lists and rule sets the session changed and did not provision.</summary>
        public override async Task Discard()
        {
            if (ChangeCount == 0)
            {
                return;
            }
            RestResponse response = await SendAuthenticated(RevertRequest(changedIpLists, changedRuleSets));
            if (response.IsSuccessful)
            {
                Log.WriteInfo(kLogCategory, $"Reverted the draft changes of {changedIpLists.Count} IP list(s) and {changedRuleSets.Count} rule set(s) on '{Management.Name}'.");
                changedIpLists.Clear();
                changedRuleSets.Clear();
                return;
            }
            Log.WriteWarning(kLogCategory, $"Reverting the draft changes on '{Management.Name}' failed: {(int)response.StatusCode} {FirewallWriteErrors.NativeMessage(response)}");
        }

        /// <summary>The PCE names the reason of a failed call in the token of the first error object of its answer.</summary>
        protected override (FirewallWriteErrorKind? Kind, string? NativeCode) ClassifyVendorError(JsonNode? content)
        {
            string token = content is JsonArray errors ? Text(errors.FirstOrDefault()?["token"]) : Text(content?["token"]);
            return (null, token.Length > 0 ? token : null);
        }

        private void InOrg(RenderedFirewallRequest request)
        {
            if (!request.Path.StartsWith(kOrgPathPrefix, StringComparison.Ordinal))
            {
                request.Path = orgPath + request.Path;
            }
        }

        private async Task<FirewallStepResult> WriteIpList(RenderedFirewallRequest request)
        {
            string name = NameOf(request);
            (JsonObject? ipList, FirewallStepResult? failure) = await FindRestoredIpList(request, name);
            if (failure != null)
            {
                return failure;
            }
            if (ipList == null && FormerName(request) is string formerName)
            {
                (JsonObject? formerList, FirewallStepResult? formerFailure) = await FindRestoredIpList(request, formerName);
                if (formerFailure != null)
                {
                    return formerFailure;
                }
                if (formerList != null)
                {
                    return await RenameIpList(request, formerList, formerName, name);
                }
            }
            if (ipList == null)
            {
                return await CreateIpList(request);
            }
            if (!IsOwned(ipList))
            {
                return NotOwnedFailure(request, name);
            }
            JsonArray? entries = TargetEntries(request, ipList);
            if (entries == null)
            {
                return AlreadyPresent(request, ipList);
            }
            return await UpdateIpList(request, ipList, new JsonObject { [kRangesField] = entries });
        }

        /// <summary>
        /// The result of a write whose IP list already has the requested addresses. If they are only in the draft policy
        /// (created or changed by an earlier task that did not provision them), the IP list is provisioned with the task.
        /// </summary>
        private FirewallStepResult AlreadyPresent(RenderedFirewallRequest request, JsonObject ipList)
        {
            string updateType = UpdateType(ipList);
            if (updateType != kUpdateTypeCreate && updateType != kUpdateTypeUpdate)
            {
                return Succeeded(request, $"{kAlreadyPresentNote} The IP list already has the requested addresses.");
            }
            Track(ValidIpListHref(Text(ipList[kHrefField])));
            return Succeeded(request, $"{kAlreadyPresentNote} The IP list has the requested addresses in the draft policy; " +
                "its pending draft change is provisioned with the task.");
        }

        /// <summary>
        /// Looks an IP list that is to be written or renamed up by its name. An FWO IP list pending deletion in the draft
        /// (deleted by an earlier task that did not provision it) is restored first by reverting its deletion, so that it
        /// is changed in place and not provisioned as deleted. Returns the IP list (null if it does not exist), or the failed
        /// step if the revert failed.
        /// </summary>
        private async Task<(JsonObject? IpList, FirewallStepResult? Failure)> FindRestoredIpList(RenderedFirewallRequest request, string name)
        {
            JsonObject? ipList = await FindIpList(request, name);
            if (ipList == null || !IsOwned(ipList) || UpdateType(ipList) != kUpdateTypeDelete)
            {
                return (ipList, null);
            }
            if (await RevertDeletion(request, ipList, name) is FirewallStepResult revertFailure)
            {
                return (null, revertFailure);
            }
            return (await FindIpList(request, name), null);
        }

        /// <summary>
        /// Reverts the pending draft deletion of an FWO IP list that is to be written, so that it is changed in place and
        /// its rules keep referencing it; null if that worked, else the failed step.
        /// </summary>
        private async Task<FirewallStepResult?> RevertDeletion(RenderedFirewallRequest request, JsonObject ipList, string name)
        {
            string href = ValidIpListHref(Text(ipList[kHrefField]));
            RestResponse response = await SendAuthenticated(RevertRequest([href], []));
            if (response.IsSuccessful)
            {
                Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': reverted the pending draft deletion of the IP list '{name}'.");
                return null;
            }
            FirewallStepResult result = ToResult(request, response, false);
            return result with { Message = $"The IP list '{name}' is pending deletion in the draft policy, and reverting the deletion failed. {result.Message}".Trim() };
        }

        private async Task<FirewallStepResult> CreateIpList(RenderedFirewallRequest request)
        {
            (RestResponse response, FirewallStepResult result) = await Send(request);
            string href = Text(ParseJson(response.Content)?[kHrefField]);
            if (result.Success && href.Length > 0)
            {
                Track(ValidIpListHref(href));
            }
            return result;
        }

        /// <summary>
        /// Sends a rendered call that has no runtime placeholders and returns the answer with the result, as the result
        /// message may be cut off.
        /// </summary>
        private async Task<(RestResponse Response, FirewallStepResult Result)> Send(RenderedFirewallRequest request)
        {
            FirewallTemplateRenderer.EnsureResolved(request);
            RestResponse response = await SendRendered(request);
            return (response, ToResult(request, response, response.IsSuccessful));
        }

        /// <summary>
        /// Renames the IP list of the former name in place, so that the rules keep referencing it, and sets its entries to
        /// the target addresses with the same call.
        /// </summary>
        private async Task<FirewallStepResult> RenameIpList(RenderedFirewallRequest request, JsonObject formerList, string formerName, string name)
        {
            if (!IsOwned(formerList))
            {
                return NotOwnedFailure(request, formerName);
            }
            JsonObject body = new() { [kNameField] = name, [IllumioWriteDefaults.kExternalDataReferenceField] = name };
            if (TargetEntries(request, formerList) is JsonArray entries)
            {
                body[kRangesField] = entries;
            }
            FirewallStepResult result = await UpdateIpList(request, formerList, body);
            return result.Success ? result with { Message = $"Renamed from '{formerName}'. {result.Message}".Trim() } : result;
        }

        private async Task<FirewallStepResult> UpdateIpList(RenderedFirewallRequest request, JsonObject ipList, JsonObject body)
        {
            string href = ValidIpListHref(Text(ipList[kHrefField]));
            RestRequest updateRequest = new(href, Method.Put);
            updateRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
            Log.WriteDebug(kLogCategory, $"{request.Operation}: changing the IP list '{request.Step.TargetName}'");
            RestResponse response = await SendAuthenticated(updateRequest);
            FirewallStepResult result = ToResult(request, response, response.IsSuccessful);
            if (result.Success)
            {
                Track(href);
            }
            return result;
        }

        private async Task<FirewallStepResult> DeleteIpList(RenderedFirewallRequest request)
        {
            string name = NameOf(request);
            JsonObject? ipList = await FindIpList(request, name);
            if (ipList == null)
            {
                return Succeeded(request, $"{kAlreadyDeletedNote} The IP list does not exist.");
            }
            if (!IsOwned(ipList))
            {
                return NotOwnedFailure(request, name);
            }
            string href = ValidIpListHref(Text(ipList[kHrefField]));
            if (UpdateType(ipList) == kUpdateTypeDelete)
            {
                Track(href);
                return Succeeded(request, $"{kAlreadyDeletedNote} {kPendingDeletionNote}");
            }
            Dictionary<string, FirewallPlaceholderValue> values = new()
            {
                { FirewallWritePlaceholders.LabelId, new(href[ipListPathPrefix.Length..], false) }
            };
            FirewallTemplateRenderer.ResolveRuntimePlaceholders(request, values);
            FirewallStepResult result = await base.Execute(request);
            if (result.Error?.Kind == FirewallWriteErrorKind.NotFound)
            {
                return result with { Success = true, Error = null, Message = $"{kAlreadyDeletedNote} {result.Message}" };
            }
            if (result.Success)
            {
                Track(href);
            }
            return result;
        }

        /// <summary>
        /// Provisions the IP lists and rule sets the session changed or found pending, and nothing else: drafts of IP lists
        /// and rule sets FWO did not create stay unprovisioned. Without changes there is nothing to provision.
        /// </summary>
        private async Task<FirewallStepResult> Provision(RenderedFirewallRequest request)
        {
            if (ChangeCount == 0)
            {
                return Succeeded(request, "Nothing to provision: the task changed no IP list and no rule.");
            }
            JsonObject body = ParseJson(request.Body) as JsonObject ?? [];
            body[kChangeSubsetField] = ChangeSubset(changedIpLists, changedRuleSets);
            request.Body = body.ToJsonString();
            (RestResponse response, FirewallStepResult result) = await Send(request);
            if (result.Success)
            {
                string version = Text(ParseJson(response.Content)?["version"]);
                Log.WriteInfo(kLogCategory, $"Provisioned {changedIpLists.Count} IP list(s) and {changedRuleSets.Count} rule set(s) on '{Management.Name}' as policy version {version}.");
                changedIpLists.Clear();
                changedRuleSets.Clear();
            }
            return result;
        }

        /// <summary>
        /// Returns the change subset (<c>{"ip_lists":[{"href":...}],"rule_sets":[{"href":...}]}</c>) of the IP lists and rule
        /// sets, for provision and revert; a kind without objects is left out.
        /// </summary>
        private static JsonObject ChangeSubset(List<string> ipListHrefs, List<string> ruleSetHrefs)
        {
            JsonObject changeSubset = [];
            if (ipListHrefs.Count > 0)
            {
                changeSubset[kIpListsField] = HrefList(ipListHrefs);
            }
            if (ruleSetHrefs.Count > 0)
            {
                changeSubset[kRuleSetsField] = HrefList(ruleSetHrefs);
            }
            return changeSubset;
        }

        private static JsonArray HrefList(List<string> hrefs) => [.. hrefs.Select(href => (JsonNode?)new JsonObject { [kHrefField] = href })];

        /// <summary>Returns the call that reverts the draft changes of the IP lists and rule sets.</summary>
        private RestRequest RevertRequest(List<string> ipListHrefs, List<string> ruleSetHrefs)
        {
            RestRequest request = new(orgPath + IllumioWriteDefaults.kRevertPath, Method.Put);
            request.AddStringBody(new JsonObject { [kChangeSubsetField] = ChangeSubset(ipListHrefs, ruleSetHrefs) }.ToJsonString(), ContentType.Json);
            return request;
        }

        private void Track(string href) => Track(changedIpLists, href);

        private static void Track(List<string> changed, string href)
        {
            if (href.Length > 0 && !changed.Contains(href))
            {
                changed.Add(href);
            }
        }

        /// <summary>
        /// Looks an IP list up by its name in the draft policy; null if it does not exist. The answer also holds IP lists
        /// deleted in the draft only, with update type delete (seen on the lab PCE, #5937). The name filter of the PCE
        /// matches parts of names, so the exact name is picked from the answer, which must hold all matches: an answer of
        /// the most objects the PCE returns at once may be cut off. (X-Total-Count cannot tell, it counts the IP lists
        /// without filter.)
        /// </summary>
        private async Task<JsonObject?> FindIpList(RenderedFirewallRequest request, string name)
        {
            RestRequest listRequest = new(orgPath + IllumioWriteDefaults.kIpListsPath, Method.Get);
            listRequest.AddQueryParameter(kNameField, name);
            listRequest.AddQueryParameter(kMaxResultsParameter, kMaxResults.ToString(CultureInfo.InvariantCulture));
            RestResponse response = await SendAuthenticated(listRequest);
            if (!response.IsSuccessful)
            {
                throw ReadFailure(response, request, $"the IP list '{name}'");
            }
            JsonArray ipLists = ParseJson(response.Content) as JsonArray ?? [];
            if (ipLists.Count >= kMaxResults)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError,
                    $"The PCE returned {ipLists.Count} IP lists whose name contains '{name}', the most it returns at once; there may be more.");
            }
            return ipLists.OfType<JsonObject>().FirstOrDefault(ipList => Text(ipList[kNameField]) == name);
        }

        /// <summary>
        /// Returns the href of an IP list as the PCE names it, after checking that it is a draft IP list of the org
        /// ("/orgs/&lt;org&gt;/sec_policy/draft/ip_lists/&lt;id&gt;"): FWO sends its calls and credentials to no other path.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the href is no draft IP list of the org.</exception>
        private string ValidIpListHref(string href)
        {
            string id = href.StartsWith(ipListPathPrefix, StringComparison.Ordinal) ? href[ipListPathPrefix.Length..] : "";
            if (id.Length == 0 || !id.All(char.IsAsciiDigit))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError,
                    $"The PCE named '{Shortened(href)}' as IP list, which is no draft IP list of org path '{orgPath}'.");
            }
            return href;
        }

        /// <summary>The pending draft change of an IP list: create, update or delete; empty if it has none.</summary>
        private static string UpdateType(JsonObject ipList) => Text(ipList[kUpdateTypeField]);

        private static bool IsOwned(JsonObject ipList) => Text(ipList[IllumioWriteDefaults.kExternalDataSetField]) == IllumioWriteDefaults.kExternalDataSet;

        private static JsonArray? TargetEntries(RenderedFirewallRequest request, JsonObject ipList)
        {
            return IllumioIpRanges.TargetEntries(ipList, GuardicoreLabelCriteria.ParseEntries(request.Step.MembersToAdd),
                GuardicoreLabelCriteria.ParseEntries(request.Step.MembersToRemove), request.Step.ReplacesMembers);
        }

        /// <summary>
        /// The result of a step on an IP list FWO did not create: FWO does not change or delete it, and the task fails and
        /// names it, so that it can be renamed or taken over in the PCE.
        /// </summary>
        private FirewallStepResult NotOwnedFailure(RenderedFirewallRequest request, string name)
        {
            string message = $"The IP list '{name}' exists on '{Management.Name}', but FWO did not create it (its external data set is not " +
                $"'{IllumioWriteDefaults.kExternalDataSet}'). FWO changes and deletes only its own IP lists; rename or delete it in the PCE.";
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            FirewallWriteError error = new(FirewallWriteErrorKind.Unsupported, message, kStatusOk, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusOk, message, error);
        }

        private static string NameOf(RenderedFirewallRequest request)
        {
            string name = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.GroupName)?.Value ?? "";
            return name.Length > 0
                ? name
                : throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{request.Operation} on '{request.Step.TargetName}' names no IP list.");
        }

        private static string? FormerName(RenderedFirewallRequest request)
        {
            string key = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.LabelKey)?.Value ?? "";
            string? formerValue = request.Step.FormerLabelValue;
            return key.Length == 0 || string.IsNullOrWhiteSpace(formerValue) ? null : key + DynamicIpLabel.kKeyValueSeparator + formerValue;
        }

        private static FirewallStepResult Succeeded(RenderedFirewallRequest request, string message)
        {
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': {message}");
            return new FirewallStepResult(request.Operation, request.Step.TargetName, true, kStatusOk, message);
        }

        private static string Text(JsonNode? node)
        {
            if (node is not JsonValue value)
            {
                return "";
            }
            if (value.TryGetValue(out string? text))
            {
                return text;
            }
            return value.TryGetValue(out int count) ? count.ToString(CultureInfo.InvariantCulture) : "";
        }
    }
}
