using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// An Illumio PCE (org 1) that keeps its labels, workloads and policy in memory and answers the REST calls of the Illumio
    /// write client (API v2): labels and workloads, which have no draft, and IP lists and rule sets with their rules in a draft
    /// and an active policy. Provisioning (with a change subset) copies the named draft objects to the active policy, a
    /// revert (sec_policy/delete) restores them from it. It also returns the active policy as the importer imports it:
    /// IP lists, labels, AND-groups of labels and workloads ("workload:&lt;id&gt;") as groups, and the rules of the rule sets
    /// with their sides resolved as the importer resolves them (labels ANDed with the scope of the rule set).
    /// </summary>
    internal sealed class SimulatedIllumio
    {
        public const string kOrg = "/orgs/1";
        private const string kLabelsPath = kOrg + "/labels";
        private const string kWorkloadsPath = kOrg + "/workloads";
        private const string kBulkUpdatePath = kWorkloadsPath + "/bulk_update";
        private const string kJobsPath = kOrg + "/jobs/";
        private const string kDatafilesPath = kOrg + "/datafiles/";
        private const string kPreferHeader = "Prefer";
        private const string kMaxResultsParameter = "max_results";
        private const string kIpListsPath = kOrg + "/sec_policy/draft/ip_lists";
        private const string kRuleSetsPath = kOrg + "/sec_policy/draft/rule_sets";
        public const string kActiveRuleSetsPath = kOrg + "/sec_policy/active/rule_sets";
        private const string kLabelGroupsPath = kOrg + "/sec_policy/draft/label_groups";
        private const string kActiveLabelGroupsPath = kOrg + "/sec_policy/active/label_groups";
        private const string kProvisionPath = kOrg + "/sec_policy";
        private const string kRevertPath = kOrg + "/sec_policy/delete";
        private const string kRulesSegment = "/sec_rules";
        private const string kUpdateType = "update_type";
        private const string kCreate = "create";
        private const string kUpdate = "update";
        private const string kDelete = "delete";
        private const string kAndSeparator = "&";
        private const string kExternalDataSet = "external_data_set";
        private const string kFwo = "FWO";
        private const int kTcp = 6;
        private const int kUdp = 17;

        private int nextId = 1;
        private int policyVersion;
        private readonly Dictionary<string, long> objectIds = [];
        private readonly Dictionary<string, string> datafiles = [];

        /// <summary>Labels by href: key and value.</summary>
        public Dictionary<string, JsonObject> Labels { get; } = [];

        /// <summary>Workloads by href: name, interfaces and labels.</summary>
        public Dictionary<string, JsonObject> Workloads { get; } = [];

        /// <summary>IP lists of the draft policy by href, with their update type while not provisioned.</summary>
        public Dictionary<string, JsonObject> DraftIpLists { get; } = [];

        /// <summary>IP lists of the active policy by their draft href.</summary>
        public Dictionary<string, JsonObject> ActiveIpLists { get; } = [];

        /// <summary>Rule sets of the draft policy by href, with their rules.</summary>
        public Dictionary<string, JsonObject> DraftRuleSets { get; } = [];

        /// <summary>Rule sets of the active policy by their draft href.</summary>
        public Dictionary<string, JsonObject> ActiveRuleSets { get; } = [];

        /// <summary>Label groups by their draft href, the same in the draft and the active policy.</summary>
        public Dictionary<string, JsonObject> LabelGroups { get; } = [];

        /// <summary>The change subsets provisioned, in order.</summary>
        public List<JsonObject> Provisions { get; } = [];

        /// <summary>The change subsets reverted, in order.</summary>
        public List<JsonObject> Reverts { get; } = [];

        /// <summary>The simulation recording every call, to be passed to the simulated write client.</summary>
        public FirewallSimulation Simulation { get; } = new();

        public SimulatedIllumio()
        {
            Simulation.Handler = Answer;
        }

        /// <summary>Adds a label, e.g. one of the labelling of the workloads.</summary>
        public string AddLabel(string key, string value)
        {
            string href = NewHref(kLabelsPath);
            Labels[href] = new JsonObject { ["href"] = href, ["key"] = key, ["value"] = value };
            return href;
        }

        /// <summary>Adds a workload with one interface per address and the given labels.</summary>
        public string AddWorkload(string name, string[] addresses, params string[] labelHrefs)
        {
            string href = NewHref(kWorkloadsPath);
            Workloads[href] = new JsonObject
            {
                ["href"] = href,
                ["name"] = name,
                ["interfaces"] = new JsonArray([.. addresses.Select(address => (JsonNode)new JsonObject { ["address"] = address })]),
                ["labels"] = new JsonArray([.. labelHrefs.Select(labelHref => (JsonNode)new JsonObject { ["href"] = labelHref })]),
                ["enforcement_mode"] = "visibility_only",
                ["deleted"] = false
            };
            return href;
        }

        /// <summary>Adds a provisioned IP list of others (no external data set), e.g. one of the security team.</summary>
        public string AddForeignIpList(string name, params string[] addresses)
        {
            string href = NewHref(kIpListsPath);
            JsonObject ipList = new() { ["href"] = href, ["name"] = name, ["ip_ranges"] = Ranges(addresses) };
            ActiveIpLists[href] = ipList;
            DraftIpLists[href] = (JsonObject)ipList.DeepClone();
            return href;
        }

        /// <summary>Adds a label FWO created (external data set FWO), e.g. an App label.</summary>
        public string AddFwoLabel(string key, string value)
        {
            string href = AddLabel(key, value);
            Labels[href][kExternalDataSet] = kFwo;
            return href;
        }

        /// <summary>Adds a provisioned IP list, created by FWO (external data set FWO) or by others.</summary>
        public string AddIpList(string name, bool fwo, params string[] addresses)
        {
            string href = fwo ? NewHref(kIpListsPath) : AddForeignIpList(name, addresses);
            if (fwo)
            {
                JsonObject ipList = new() { ["href"] = href, ["name"] = name, ["ip_ranges"] = Ranges(addresses), [kExternalDataSet] = kFwo };
                ActiveIpLists[href] = ipList;
                DraftIpLists[href] = (JsonObject)ipList.DeepClone();
            }
            return href;
        }

        /// <summary>Adds a provisioned rule set, created by FWO (external data set FWO) or by others, without rules.</summary>
        public string AddRuleSet(string name, bool fwo)
        {
            string href = NewHref(kRuleSetsPath);
            JsonObject ruleSet = new() { ["href"] = href, ["name"] = name, ["enabled"] = true, ["scopes"] = new JsonArray(), ["rules"] = new JsonArray() };
            if (fwo)
            {
                ruleSet[kExternalDataSet] = kFwo;
            }
            ActiveRuleSets[href] = ruleSet;
            DraftRuleSets[href] = (JsonObject)ruleSet.DeepClone();
            return href;
        }

        /// <summary>
        /// Adds a rule to a rule set, provisioned or (draft only) created in the draft: the description (e.g. a connection
        /// marker) and the IP lists of its consumers; the providers are all workloads.
        /// </summary>
        public string AddRule(string ruleSetHref, string description, bool provisioned, params string[] consumerIpLists)
        {
            string href = NewHref(ruleSetHref + kRulesSegment);
            JsonObject rule = new()
            {
                ["href"] = href,
                ["description"] = description,
                ["enabled"] = true,
                ["consumers"] = new JsonArray([.. consumerIpLists.Select(ipList => (JsonNode)new JsonObject { ["ip_list"] = new JsonObject { ["href"] = ipList } })]),
                ["providers"] = new JsonArray(new JsonObject { ["actors"] = "ams" }),
                ["ingress_services"] = new JsonArray()
            };
            if (provisioned)
            {
                ((JsonArray)ActiveRuleSets[ruleSetHref]["rules"]!).Add(rule.DeepClone());
            }
            else
            {
                rule[kUpdateType] = kCreate;
                MarkChanged(DraftRuleSets[ruleSetHref]);
            }
            ((JsonArray)DraftRuleSets[ruleSetHref]["rules"]!).Add(rule);
            return href;
        }

        /// <summary>
        /// Adds a provisioned rule of another kind to a rule set, as somebody in the PCE UI: a deny rule (collection
        /// deny_rules) or an iptables rule (ip_tables_rules), with the IP lists as consumers.
        /// </summary>
        public string AddOtherRule(string ruleSetHref, string collection, params string[] consumerIpLists)
        {
            string href = NewHref($"{ruleSetHref}/{collection}");
            JsonObject rule = new()
            {
                ["href"] = href,
                ["description"] = "manual",
                ["enabled"] = true,
                ["consumers"] = new JsonArray([.. consumerIpLists.Select(ipList => (JsonNode)new JsonObject { ["ip_list"] = new JsonObject { ["href"] = ipList } })]),
                ["providers"] = new JsonArray(new JsonObject { ["actors"] = "ams" })
            };
            foreach (JsonObject ruleSet in new List<JsonObject> { DraftRuleSets[ruleSetHref], ActiveRuleSets[ruleSetHref] })
            {
                if (ruleSet[collection] is not JsonArray rules)
                {
                    rules = [];
                    ruleSet[collection] = rules;
                }
                rules.Add(rule.DeepClone());
            }
            return href;
        }

        /// <summary>Scopes a provisioned rule set to a label, as FWO does with the App label; an excluded label is one the scope leaves out.</summary>
        public void AddScope(string ruleSetHref, string labelHref, bool exclusion = false)
        {
            foreach (JsonObject ruleSet in new List<JsonObject> { DraftRuleSets[ruleSetHref], ActiveRuleSets[ruleSetHref] })
            {
                ((JsonArray)ruleSet["scopes"]!).Add(new JsonArray(new JsonObject { ["label"] = new JsonObject { ["href"] = labelHref }, ["exclusion"] = exclusion }));
            }
        }

        /// <summary>
        /// Adds a provisioned rule with one label or label group as actor: a rule of the collection (e.g. deny_rules) with the
        /// actor in the field (e.g. providers), named by the kind (label or label_group).
        /// </summary>
        public void AddActorRule(string ruleSetHref, string collection, string field, string kind, string href)
        {
            JsonObject rule = new()
            {
                ["href"] = NewHref(ruleSetHref + (collection == "rules" ? kRulesSegment : "/" + collection)),
                ["description"] = "manual",
                ["enabled"] = true,
                [field] = new JsonArray(new JsonObject { [kind] = new JsonObject { ["href"] = href } })
            };
            foreach (JsonObject ruleSet in new List<JsonObject> { DraftRuleSets[ruleSetHref], ActiveRuleSets[ruleSetHref] })
            {
                if (ruleSet[collection] is not JsonArray rules)
                {
                    rules = [];
                    ruleSet[collection] = rules;
                }
                rules.Add(rule.DeepClone());
            }
        }

        /// <summary>Adds a provisioned label group of labels and nested label groups.</summary>
        public string AddLabelGroup(List<string> labelHrefs, List<string> subGroupHrefs)
        {
            string href = NewHref(kLabelGroupsPath);
            LabelGroups[href] = new JsonObject { ["href"] = href, ["labels"] = References(labelHrefs), ["sub_groups"] = References(subGroupHrefs) };
            return href;
        }

        private static JsonArray References(List<string> hrefs) => [.. hrefs.Select(href => (JsonNode)new JsonObject { ["href"] = href })];

        /// <summary>Changes an IP list in the draft only, as somebody in the PCE UI who does not provision.</summary>
        public void ChangeInDraft(string href, params string[] addresses)
        {
            DraftIpLists[href]["ip_ranges"] = Ranges(addresses);
            DraftIpLists[href][kUpdateType] = kUpdate;
        }

        /// <summary>Workloads (hrefs) whose enforcement mode the PCE refuses to change.</summary>
        public HashSet<string> RefusingWorkloads { get; } = [];

        /// <summary>The enforcement mode of the workload of the given href.</summary>
        public string EnforcementModeOf(string workloadHref) => Text(Workloads[workloadHref]["enforcement_mode"]);

        /// <summary>
        /// Sets the enforcement mode of the listed workloads; answers one status per workload: "updated", or
        /// "validation_failure" for a refusing or unknown workload.
        /// </summary>
        private RestResponse BulkUpdate(string? body)
        {
            JsonArray results = [];
            foreach (JsonObject item in JsonNode.Parse(body!)!.AsArray().OfType<JsonObject>())
            {
                string href = Text(item["href"]);
                bool updated = Workloads.TryGetValue(href, out JsonObject? workload) && !RefusingWorkloads.Contains(href);
                if (updated)
                {
                    workload!["enforcement_mode"] = item["enforcement_mode"]?.DeepClone();
                }
                results.Add(new JsonObject { ["href"] = href, ["status"] = updated ? "updated" : "validation_failure" });
            }
            return FirewallWriteTestSupport.Ok(results.ToJsonString());
        }

        /// <summary>The names ("key: value") of the labels the workload of the given href carries.</summary>
        public List<string> LabelNamesOf(string workloadHref) =>
            [.. ((JsonArray)Workloads[workloadHref]["labels"]!).Select(label => LabelName(Labels[Text(label!["href"])]))];

        /// <summary>The calls that changed something: everything but reads.</summary>
        public List<RecordedFirewallRequest> Writes() => [.. Simulation.Requests.Where(request => request.Method != Method.Get)];

        /// <summary>The active rules with the given description, e.g. the rules of a connection.</summary>
        public List<JsonObject> ActiveRules(string description) =>
            [.. ActiveRuleSets.Values.SelectMany(RulesOf).Where(rule => Text(rule["description"]) == description)];

        /// <summary>Whether the draft holds changes not provisioned yet.</summary>
        public bool HasPendingDraft =>
            DraftIpLists.Values.Any(IsPending) || DraftRuleSets.Values.Any(IsPending);

        private static bool IsPending(JsonObject item) => item[kUpdateType] != null;

        /// <summary>
        /// Answers a call as the PCE does: a read asking for an asynchronous answer starts a job, whose result (a datafile)
        /// holds the whole answer; a synchronous read returns at most <c>max_results</c> objects.
        /// </summary>
        private RestResponse Answer(RecordedFirewallRequest request)
        {
            if (request.Headers.ContainsKey(kPreferHeader))
            {
                return StartJob(request);
            }
            if (request.Method == Method.Get && request.Resource.StartsWith(kJobsPath, StringComparison.Ordinal))
            {
                return FirewallWriteTestSupport.Ok(new JsonObject { ["status"] = "done", ["result"] = new JsonObject { ["href"] = kDatafilesPath + request.Resource[kJobsPath.Length..] } }.ToJsonString());
            }
            if (request.Method == Method.Get && request.Resource.StartsWith(kDatafilesPath, StringComparison.Ordinal))
            {
                return FirewallWriteTestSupport.Ok(datafiles[request.Resource[kDatafilesPath.Length..]]);
            }
            RestResponse response = Route(request);
            return request.Method == Method.Get && request.QueryParameters.TryGetValue(kMaxResultsParameter, out string? maxResults)
                ? Capped(response, int.Parse(maxResults, CultureInfo.InvariantCulture))
                : response;
        }

        /// <summary>Starts a job reading the whole answer of the call and points to it.</summary>
        private RestResponse StartJob(RecordedFirewallRequest request)
        {
            string id = (nextId++).ToString(CultureInfo.InvariantCulture);
            datafiles[id] = Route(request).Content ?? "[]";
            return new RestResponse(new RestRequest())
            {
                StatusCode = HttpStatusCode.Accepted,
                IsSuccessStatusCode = true,
                ResponseStatus = ResponseStatus.Completed,
                Content = "",
                Headers = [new HeaderParameter("Location", kJobsPath + id)]
            };
        }

        /// <summary>The first objects of a list answer, as a synchronous read of the PCE returns.</summary>
        private static RestResponse Capped(RestResponse response, int maxResults) =>
            JsonNode.Parse(response.Content ?? "") is JsonArray list && list.Count > maxResults
                ? FirewallWriteTestSupport.Ok(new JsonArray([.. list.Take(maxResults).Select(item => item?.DeepClone())]).ToJsonString())
                : response;

        /// <summary>Answers a call by the kind of object it addresses.</summary>
        private RestResponse Route(RecordedFirewallRequest request)
        {
            string resource = request.Resource;
            return (request.Method, resource) switch
            {
                _ when resource.StartsWith(kIpListsPath, StringComparison.Ordinal) => IpListCall(request),
                _ when resource.StartsWith(kRuleSetsPath, StringComparison.Ordinal) => RuleSetCall(request),
                _ when resource.StartsWith(kLabelsPath, StringComparison.Ordinal) || resource.StartsWith(kWorkloadsPath, StringComparison.Ordinal) =>
                    ObjectCall(request),
                (Method.Get, kActiveRuleSetsPath) => ActiveList(ActiveRuleSets.Values),
                (Method.Get, kLabelGroupsPath) => List(LabelGroups.Values),
                (Method.Get, kActiveLabelGroupsPath) => ActiveList(LabelGroups.Values),
                (Method.Post, kProvisionPath) => Provision(request.Body),
                (Method.Put, kRevertPath) => Revert(request.Body),
                _ => Unexpected(request)
            };
        }

        /// <summary>Answers a call on the IP lists of the draft policy.</summary>
        private RestResponse IpListCall(RecordedFirewallRequest request) => (request.Method, request.Resource) switch
        {
            (Method.Get, kIpListsPath) => List(DraftIpLists.Values.Where(ipList => Text(ipList["name"]).Contains(Query(request, "name"), StringComparison.Ordinal))),
            (Method.Post, kIpListsPath) => Create(DraftIpLists, kIpListsPath, request.Body),
            (Method.Put, _) => Update(DraftIpLists, request.Resource, request.Body),
            (Method.Delete, _) => DeleteDraft(DraftIpLists, ActiveIpLists, request.Resource),
            _ => Unexpected(request)
        };

        /// <summary>Answers a call on the rule sets of the draft policy and their rules.</summary>
        private RestResponse RuleSetCall(RecordedFirewallRequest request)
        {
            string resource = request.Resource;
            return (request.Method, resource) switch
            {
                (Method.Get, kRuleSetsPath) => List(DraftRuleSets.Values),
                (Method.Post, kRuleSetsPath) => CreateRuleSet(request.Body),
                (Method.Post, _) when resource.EndsWith(kRulesSegment, StringComparison.Ordinal) => CreateRule(resource[..^kRulesSegment.Length], request.Body),
                _ when resource.Contains(kRulesSegment + "/", StringComparison.Ordinal) => RuleCall(request),
                (Method.Delete, _) => DeleteDraft(DraftRuleSets, ActiveRuleSets, resource),
                _ => Unexpected(request)
            };
        }

        /// <summary>Answers a call on labels or workloads, which have no draft.</summary>
        private RestResponse ObjectCall(RecordedFirewallRequest request) => (request.Method, request.Resource) switch
        {
            (Method.Get, kLabelsPath) => List(Labels.Values.Where(label => (Query(request, "key").Length == 0 || Text(label["key"]) == Query(request, "key"))
                && Text(label["value"]).Contains(Query(request, "value"), StringComparison.Ordinal))),
            (Method.Post, kLabelsPath) => CreateLabel(request.Body),
            (Method.Get, kWorkloadsPath) => List(Workloads.Values),
            (Method.Put, kBulkUpdatePath) => BulkUpdate(request.Body),
            (Method.Put, _) => Change(request.Resource.StartsWith(kLabelsPath, StringComparison.Ordinal) ? Labels : Workloads, request.Resource, request.Body),
            _ => Unexpected(request)
        };

        private static RestResponse Unexpected(RecordedFirewallRequest request) =>
            throw new InvalidOperationException($"Unexpected call {request.Method} {request.Resource}");

        private RestResponse Create(Dictionary<string, JsonObject> objects, string collection, string? body)
        {
            string href = NewHref(collection);
            JsonObject created = JsonNode.Parse(body!)!.AsObject();
            created["href"] = href;
            created[kUpdateType] = kCreate;
            objects[href] = created;
            return Created(href);
        }

        /// <summary>Changes a draft object: the fields of the body replace its fields, and it becomes pending (unless created in the draft).</summary>
        private static RestResponse Update(Dictionary<string, JsonObject> objects, string href, string? body)
        {
            if (!objects.TryGetValue(href, out JsonObject? item))
            {
                return NotFound();
            }
            foreach ((string field, JsonNode? value) in JsonNode.Parse(body!)!.AsObject())
            {
                item[field] = value?.DeepClone();
            }
            item[kUpdateType] = Text(item[kUpdateType]) == kCreate ? kCreate : kUpdate;
            return FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "");
        }

        /// <summary>Changes an object without draft (label, workload).</summary>
        private static RestResponse Change(Dictionary<string, JsonObject> objects, string href, string? body)
        {
            if (!objects.TryGetValue(href, out JsonObject? item))
            {
                return NotFound();
            }
            foreach ((string field, JsonNode? value) in JsonNode.Parse(body!)!.AsObject())
            {
                item[field] = value?.DeepClone();
            }
            return FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "");
        }

        /// <summary>
        /// Deletes an IP list or rule set in the draft: one created in the draft only is gone, a provisioned one is pending
        /// deletion.
        /// </summary>
        private static RestResponse DeleteDraft(Dictionary<string, JsonObject> draft, Dictionary<string, JsonObject> active, string href)
        {
            if (!draft.TryGetValue(href, out JsonObject? item))
            {
                return NotFound();
            }
            if (active.ContainsKey(href))
            {
                item[kUpdateType] = kDelete;
            }
            else
            {
                draft.Remove(href);
            }
            return FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "");
        }

        private RestResponse CreateRuleSet(string? body)
        {
            RestResponse response = Create(DraftRuleSets, kRuleSetsPath, body);
            JsonObject ruleSet = DraftRuleSets[Text(JsonNode.Parse(response.Content!)!["href"])];
            ruleSet["enabled"] = true;
            ruleSet["rules"] = new JsonArray();
            return response;
        }

        private RestResponse CreateRule(string ruleSetHref, string? body)
        {
            if (!DraftRuleSets.TryGetValue(ruleSetHref, out JsonObject? ruleSet))
            {
                return NotFound();
            }
            string href = NewHref(ruleSetHref + kRulesSegment);
            JsonObject rule = JsonNode.Parse(body!)!.AsObject();
            rule["href"] = href;
            rule[kUpdateType] = kCreate;
            ((JsonArray)ruleSet["rules"]!).Add(rule);
            MarkChanged(ruleSet);
            return Created(href);
        }

        /// <summary>Reads, changes or deletes a rule of a draft rule set.</summary>
        private RestResponse RuleCall(RecordedFirewallRequest request)
        {
            string ruleSetHref = request.Resource[..request.Resource.IndexOf(kRulesSegment + "/", StringComparison.Ordinal)];
            JsonArray? rules = DraftRuleSets.GetValueOrDefault(ruleSetHref)?["rules"] as JsonArray;
            JsonObject? rule = rules?.OfType<JsonObject>().FirstOrDefault(item => Text(item["href"]) == request.Resource);
            if (rule == null)
            {
                return NotFound();
            }
            switch (request.Method)
            {
                case Method.Get:
                    return FirewallWriteTestSupport.Ok(rule.ToJsonString());
                case Method.Delete:
                    rules!.Remove(rule);
                    break;
                default:
                    foreach ((string field, JsonNode? value) in JsonNode.Parse(request.Body!)!.AsObject())
                    {
                        rule[field] = value?.DeepClone();
                    }
                    rule[kUpdateType] = Text(rule[kUpdateType]) == kCreate ? kCreate : kUpdate;
                    break;
            }
            MarkChanged(DraftRuleSets[ruleSetHref]);
            return FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "");
        }

        private static void MarkChanged(JsonObject ruleSet) => ruleSet[kUpdateType] = Text(ruleSet[kUpdateType]) == kCreate ? kCreate : kUpdate;

        private RestResponse CreateLabel(string? body)
        {
            JsonObject label = JsonNode.Parse(body!)!.AsObject();
            string href = AddLabel(Text(label["key"]), Text(label["value"]));
            Labels[href][kExternalDataSet] = label[kExternalDataSet]?.DeepClone();
            return Created(href);
        }

        /// <summary>Provisions the IP lists and rule sets of the change subset: the active policy gets their draft state.</summary>
        private RestResponse Provision(string? body)
        {
            JsonObject changeSubset = JsonNode.Parse(body!)!["change_subset"]!.AsObject();
            Provisions.Add(changeSubset);
            foreach (string href in Hrefs(changeSubset, "ip_lists"))
            {
                Publish(DraftIpLists, ActiveIpLists, href);
            }
            foreach (string href in Hrefs(changeSubset, "rule_sets"))
            {
                Publish(DraftRuleSets, ActiveRuleSets, href);
            }
            return FirewallWriteTestSupport.Response(HttpStatusCode.Created, new JsonObject { ["version"] = ++policyVersion }.ToJsonString());
        }

        private static void Publish(Dictionary<string, JsonObject> draft, Dictionary<string, JsonObject> active, string href)
        {
            if (!draft.TryGetValue(href, out JsonObject? item))
            {
                return;
            }
            if (Text(item[kUpdateType]) == kDelete)
            {
                draft.Remove(href);
                active.Remove(href);
                return;
            }
            item[kUpdateType] = null;
            foreach (JsonObject rule in RulesOf(item))
            {
                rule[kUpdateType] = null;
            }
            active[href] = (JsonObject)item.DeepClone();
        }

        /// <summary>Reverts the draft changes of the IP lists and rule sets of the change subset to their active state.</summary>
        private RestResponse Revert(string? body)
        {
            JsonObject changeSubset = JsonNode.Parse(body!)!["change_subset"]!.AsObject();
            Reverts.Add(changeSubset);
            foreach (string href in Hrefs(changeSubset, "ip_lists"))
            {
                Restore(DraftIpLists, ActiveIpLists, href);
            }
            foreach (string href in Hrefs(changeSubset, "rule_sets"))
            {
                Restore(DraftRuleSets, ActiveRuleSets, href);
            }
            return FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "");
        }

        private static void Restore(Dictionary<string, JsonObject> draft, Dictionary<string, JsonObject> active, string href)
        {
            if (active.TryGetValue(href, out JsonObject? provisioned))
            {
                draft[href] = (JsonObject)provisioned.DeepClone();
            }
            else
            {
                draft.Remove(href);
            }
        }

        private static IEnumerable<string> Hrefs(JsonObject changeSubset, string kind) =>
            (changeSubset[kind] as JsonArray ?? []).Select(item => Text(item?["href"]));

        // ---- the active policy as the importer imports it ----

        /// <summary>
        /// The groups of the import: the active IP lists (one member per range), the workloads ("workload:&lt;id&gt;", one
        /// member per interface address), the labels (the workloads carrying them as members) and the AND-groups the active
        /// rules use.
        /// </summary>
        public List<NetworkObject> ImportedGroups()
        {
            List<NetworkObject> groups = [.. ActiveIpLists.Values.Select(ipList => Group(ActiveHref(Text(ipList["href"])), Text(ipList["name"]), [], RangesOf(ipList)))];
            groups.AddRange(Workloads.Values.Where(workload => workload["deleted"]?.GetValue<bool>() != true)
                .Select(workload => Group(WorkloadUid(workload), Text(workload["name"]), [], AddressesOf(workload))));
            groups.AddRange(Labels.Keys.Select(href => LabelGroup(new Dictionary<string, string> { [Text(Labels[href]["key"])] = href })));
            groups.AddRange(ActiveRuleSets.Values.SelectMany(ruleSet => RulesOf(ruleSet).SelectMany(rule => RuleLabelGroups(ruleSet, rule)))
                .Where(andGroup => andGroup.Count > 1).DistinctBy(GroupUid).Select(LabelGroup));
            return groups;
        }

        /// <summary>
        /// The active rules as the importer imports them: the rule set as rule name and "3 Allow &lt;rule set&gt;" as
        /// rulebase, the description (with the note "[extra-scope]") as comment, consumers as sources and providers as
        /// destinations, and one service per ingress service.
        /// </summary>
        public List<Rule> ImportedRules(int managementId, Device gateway)
        {
            List<Rule> rules = [];
            foreach (JsonObject ruleSet in ActiveRuleSets.Values)
            {
                foreach (JsonObject rule in RulesOf(ruleSet))
                {
                    bool extraScope = rule["unscoped_consumers"]?.GetValue<bool>() == true;
                    rules.Add(new Rule
                    {
                        Id = 5000 + rules.Count,
                        Uid = ActiveHref(Text(rule["href"])),
                        Name = Text(ruleSet["name"]),
                        Comment = extraScope ? $"{Text(rule["description"])} [extra-scope]" : Text(rule["description"]),
                        MgmtId = managementId,
                        Rulebase = new() { Name = $"3 Allow {Text(ruleSet["name"])}" },
                        Action = "accept",
                        Disabled = !(rule["enabled"]?.GetValue<bool>() == true && ruleSet["enabled"]?.GetValue<bool>() == true),
                        EnforcingGateways = [new() { Content = gateway }],
                        Froms = [.. Side(rule["consumers"], extraScope ? null : Scope(ruleSet)).Select(group => new NetworkLocation(new(), group))],
                        Tos = [.. Side(rule["providers"], Scope(ruleSet)).Select(group => new NetworkLocation(new(), group))],
                        Services = [.. Services(rule).Select(service => new ServiceWrapper { Content = service })]
                    });
                }
            }
            return rules;
        }

        /// <summary>The AND-groups of the labels of the rule set scopes (label key → href); null for a rule set without scope labels.</summary>
        private List<Dictionary<string, string>>? Scope(JsonObject ruleSet)
        {
            List<Dictionary<string, string>> scopes = [.. (ruleSet["scopes"] as JsonArray ?? []).Select(scope => (scope as JsonArray ?? [])
                .Select(actor => Text(actor?["label"]?["href"])).Where(href => href.Length > 0).ToDictionary(href => Text(Labels[href]["key"]), href => href))
                .Where(scope => scope.Count > 0)];
            return scopes.Count > 0 ? scopes : null;
        }

        /// <summary>The objects of a rule side: one per AND-group of its labels (restricted by the scope) and one per IP list.</summary>
        private List<NetworkObject> Side(JsonNode? actors, List<Dictionary<string, string>>? scope)
        {
            List<JsonObject> actorList = [.. (actors as JsonArray ?? []).OfType<JsonObject>()];
            List<NetworkObject> objects = [.. SideLabelGroups(actorList, scope).Select(LabelGroup)];
            foreach (JsonObject actor in actorList.Where(actor => actor["ip_list"] != null))
            {
                JsonObject ipList = ActiveIpLists[Text(actor["ip_list"]!["href"])];
                objects.Add(Group(ActiveHref(Text(ipList["href"])), Text(ipList["name"]), [], RangesOf(ipList)));
            }
            return objects;
        }

        /// <summary>The AND-groups of the label actors of a side (labels of one key ORed, of different keys ANDed), ANDed with the scope.</summary>
        private List<Dictionary<string, string>> SideLabelGroups(List<JsonObject> actors, List<Dictionary<string, string>>? scope)
        {
            List<Dictionary<string, string>> groups = [];
            List<string> labelHrefs = [.. actors.Select(actor => Text(actor["label"]?["href"])).Where(href => href.Length > 0)];
            if (labelHrefs.Count > 0)
            {
                groups = [[]];
                foreach (IGrouping<string, string> key in labelHrefs.GroupBy(href => Text(Labels[href]["key"])).OrderBy(key => key.Key, StringComparer.Ordinal))
                {
                    groups = [.. groups.SelectMany(group => key.Select(href => new Dictionary<string, string>(group) { [key.Key] = href }))];
                }
                groups = scope == null ? groups : [.. scope.SelectMany(scopeGroup => groups.Select(group => Merged(scopeGroup, group))).OfType<Dictionary<string, string>>()];
            }
            if (actors.Exists(actor => Text(actor["actors"]) == "ams") && scope != null)
            {
                groups.AddRange(scope);
            }
            return [.. groups.DistinctBy(GroupUid).OrderBy(GroupUid, StringComparer.Ordinal)];
        }

        private IEnumerable<Dictionary<string, string>> RuleLabelGroups(JsonObject ruleSet, JsonObject rule)
        {
            bool extraScope = rule["unscoped_consumers"]?.GetValue<bool>() == true;
            List<JsonObject> consumers = [.. (rule["consumers"] as JsonArray ?? []).OfType<JsonObject>()];
            List<JsonObject> providers = [.. (rule["providers"] as JsonArray ?? []).OfType<JsonObject>()];
            return SideLabelGroups(consumers, extraScope ? null : Scope(ruleSet)).Concat(SideLabelGroups(providers, Scope(ruleSet)));
        }

        /// <summary>The AND of two AND-groups; null if they need different labels of one key, which no workload carries.</summary>
        private static Dictionary<string, string>? Merged(Dictionary<string, string> first, Dictionary<string, string> second)
        {
            Dictionary<string, string> merged = new(first);
            foreach ((string key, string href) in second)
            {
                if (merged.TryGetValue(key, out string? other) && other != href)
                {
                    return null;
                }
                merged[key] = href;
            }
            return merged;
        }

        /// <summary>
        /// The group of a label or an AND-group of labels: uid the href (hrefs joined by "&amp;"), named by its sorted label
        /// names, with the workloads carrying all its labels as members.
        /// </summary>
        private NetworkObject LabelGroup(Dictionary<string, string> andGroup)
        {
            List<JsonObject> carriers = [.. Workloads.Values.Where(workload => andGroup.Values.All(href => CarriedLabels(workload).Contains(href)))];
            string name = LabelAndGroups.GroupName(andGroup.Values.Select(href => LabelName(Labels[href])));
            return Group(GroupUid(andGroup), name, [.. carriers.Select(WorkloadUid)], [.. carriers.SelectMany(AddressesOf)]);
        }

        private static string GroupUid(Dictionary<string, string> andGroup) => string.Join(kAndSeparator, andGroup.Values.Order(StringComparer.Ordinal));

        private NetworkObject Group(string uid, string name, List<string> memberRefs, List<string> addresses) => new()
        {
            Id = ObjectId(uid),
            Uid = uid,
            Name = name,
            Type = new() { Name = ObjectType.Group },
            MemberRefs = string.Join("|", memberRefs),
            ObjectGroupFlats = [.. addresses.Distinct().Select(address => new GroupFlat<NetworkObject> { Object = AddressObject(ObjectId(address), address) })]
        };

        private long ObjectId(string uid)
        {
            if (!objectIds.TryGetValue(uid, out long id))
            {
                id = 1000 + objectIds.Count;
                objectIds[uid] = id;
            }
            return id;
        }

        private static List<NetworkService> Services(JsonObject rule)
        {
            List<NetworkService> services = [];
            foreach (JsonObject entry in (rule["ingress_services"] as JsonArray ?? []).OfType<JsonObject>())
            {
                int proto = entry["proto"]!.GetValue<int>();
                bool hasPorts = proto is kTcp or kUdp;
                int? port = hasPorts ? entry["port"]?.GetValue<int>() ?? 0 : null;
                int? toPort = hasPorts ? entry["to_port"]?.GetValue<int>() ?? (entry["port"] == null ? GlobalConst.kMaxPortNumber : port) : null;
                services.Add(new NetworkService { Id = 8000 + services.Count, Name = $"{proto}/{port}-{toPort}", ProtoId = proto, DestinationPort = port, DestinationPortEnd = toPort });
            }
            return services;
        }

        private static List<string> RangesOf(JsonObject ipList) =>
            [.. (ipList["ip_ranges"] as JsonArray ?? []).OfType<JsonObject>().Where(range => range["exclusion"]?.GetValue<bool>() != true)
                .Select(range => range["to_ip"] is JsonNode toIp ? $"{Text(range["from_ip"])}-{Text(toIp)}" : Text(range["from_ip"]))];

        private static List<string> AddressesOf(JsonObject workload) =>
            [.. (workload["interfaces"] as JsonArray ?? []).Select(entry => Text(entry?["address"]) + "/32")];

        private static List<string> CarriedLabels(JsonObject workload) =>
            [.. (workload["labels"] as JsonArray ?? []).Select(label => Text(label?["href"]))];

        private static string WorkloadUid(JsonObject workload) => "workload:" + Text(workload["href"]).Split('/')[^1];

        private static IEnumerable<JsonObject> RulesOf(JsonObject ruleSet) => (ruleSet["rules"] as JsonArray ?? []).OfType<JsonObject>();

        private static string ActiveHref(string draftHref) => draftHref.Replace("/draft/", "/active/", StringComparison.Ordinal);

        /// <summary>A host, network or range object of an address ("1.2.3.4", "10.0.0.0/28" or "a-b").</summary>
        private static NetworkObject AddressObject(long id, string address)
        {
            if (!IpAddressSet.TryParseInterval(address, out IpInterval interval))
            {
                throw new InvalidOperationException($"Unexpected address {address}");
            }
            string start = IpAddressSet.Format(new IpInterval(interval.Family, interval.Start, interval.Start));
            string end = IpAddressSet.Format(new IpInterval(interval.Family, interval.End, interval.End));
            return new NetworkObject { Id = id, Name = address, IP = start, IpEnd = end, Type = new() { Name = interval.Start == interval.End ? ObjectType.Host : ObjectType.Network } };
        }

        private static JsonArray Ranges(string[] addresses) => [.. addresses.Select(address => (JsonNode)new JsonObject { ["from_ip"] = address })];

        private static string LabelName(JsonObject label) => $"{Text(label["key"])}: {Text(label["value"])}";

        private static RestResponse List(IEnumerable<JsonObject> objects) =>
            FirewallWriteTestSupport.Ok(new JsonArray([.. objects.Select(item => item.DeepClone())]).ToJsonString());

        /// <summary>A list of the active policy, whose objects have active hrefs.</summary>
        private static RestResponse ActiveList(IEnumerable<JsonObject> objects) =>
            FirewallWriteTestSupport.Ok(ActiveHref(new JsonArray([.. objects.Select(item => item.DeepClone())]).ToJsonString()));

        private static RestResponse Created(string href) => FirewallWriteTestSupport.Response(HttpStatusCode.Created, new JsonObject { ["href"] = href }.ToJsonString());

        private static RestResponse NotFound() => FirewallWriteTestSupport.Response(HttpStatusCode.NotFound, """{"error":"not found"}""");

        private static string Query(RecordedFirewallRequest request, string name) => request.QueryParameters.GetValueOrDefault(name, "");

        private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : node?.ToString() ?? "";

        private string NewHref(string collection) => $"{collection}/{(nextId++).ToString(CultureInfo.InvariantCulture)}";
    }
}
