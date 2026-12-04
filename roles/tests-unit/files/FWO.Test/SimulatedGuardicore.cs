using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// A Guardicore that keeps its labels, segmentation rules and policy revisions in memory and answers the REST calls of
    /// the Guardicore write client as the real API (v4.0) documents them: label lookup (cut off at 128 criteria per list without criteria_limit) and bulk create/update (criteria of
    /// the field id are static asset assignments, kept apart as static_criteria), label delete, asset and rule list (paged by
    /// start_at and max_results only), rule create, replace, delete and undelete (by POST), and revisions. It also returns
    /// its state as the importer would import it: labels as groups of their addresses (of their IP criteria and of the
    /// assets assigned to them), assets as groups "asset:&lt;id&gt;" and rules with label groups, subnets and services.
    /// </summary>
    internal sealed class SimulatedGuardicore
    {
        private const string kAuthenticatePath = "/api/v3.0/authenticate";
        private const string kLabelsPath = "/api/v4.0/labels";
        private const string kLabelsBulkPath = "/api/v4.0/labels/bulk";
        private const string kAssetsPath = "/api/v4.0/assets";
        private const string kAssetIdField = "id";
        private const string kRulesPath = "/api/v4.0/visibility/policy/rules";
        private const string kRuleDeletePath = kRulesPath + "/delete/";
        private const string kRuleUndeletePath = kRulesPath + "/undelete/";
        private const string kRevisionsPath = "/api/v4.0/visibility/policy/revisions";
        private const int kTcp = 6;
        private const int kUdp = 17;
        private const int kIcmp = 1;
        /// <summary>The criteria per label the label list returns without criteria_limit, as Centra v52.8 does.</summary>
        private const int kDefaultCriteriaLimit = 128;
        private static readonly string[] CriteriaLists = ["dynamic_criteria", "static_criteria"];

        private int nextId = 1;

        /// <summary>Labels by id: key, value and dynamic criteria.</summary>
        public Dictionary<string, JsonObject> Labels { get; } = [];

        /// <summary>Assets (agents) by id: name and the addresses of their network interfaces.</summary>
        public Dictionary<string, JsonObject> Assets { get; } = [];

        /// <summary>Segmentation rules by id, as written.</summary>
        public Dictionary<string, JsonObject> Rules { get; } = [];

        /// <summary>Rules deleted by id, which an undelete brings back.</summary>
        public Dictionary<string, JsonObject> DeletedRules { get; } = [];

        /// <summary>Published policy revisions, with their comments.</summary>
        public List<string> Revisions { get; } = [];

        /// <summary>The simulation recording every call, to be passed to the simulated write client.</summary>
        public FirewallSimulation Simulation { get; } = new();

        public SimulatedGuardicore()
        {
            Simulation.Handler = Answer;
        }

        /// <summary>Adds a label with one SUBNET criterion per address, e.g. a label of the app data import.</summary>
        public string AddLabel(string key, string value, params string[] subnets)
        {
            string id = NewId("lab");
            JsonArray criteria = [.. subnets.Select(subnet => (JsonNode)Criterion("SUBNET", subnet))];
            Labels[id] = new JsonObject { ["id"] = id, ["key"] = key, ["value"] = value, ["dynamic_criteria"] = criteria };
            return id;
        }

        /// <summary>Adds an asset (agent) with the given addresses on one network interface.</summary>
        public string AddAsset(string name, params string[] addresses)
        {
            string id = NewId("asset");
            JsonArray nics = [new JsonObject { ["ip_addresses"] = new JsonArray([.. addresses.Select(address => (JsonNode)JsonValue.Create(address))]) }];
            Assets[id] = new JsonObject { ["id"] = id, ["name"] = name, ["nics"] = nics };
            return id;
        }

        /// <summary>The ids of the assets a label is statically assigned to.</summary>
        public List<string> AssignedAssets(string key, string value)
        {
            JsonObject label = Labels.Values.Single(label => GuardicoreText(label["key"]) == key && GuardicoreText(label["value"]) == value);
            return [.. StaticAssignments(label)];
        }

        /// <summary>The calls that changed the policy or labels: everything but logins and reads.</summary>
        public List<RecordedFirewallRequest> Writes() =>
            [.. Simulation.Requests.Where(request => request.Method != Method.Get && request.Resource != kAuthenticatePath)];

        /// <summary>
        /// The labels as the importer imports them: groups named "key: value" with one member per criterion and per address
        /// of the assets statically assigned to them.
        /// </summary>
        public List<NetworkObject> ImportedLabels() => [.. Labels.Values.Select((label, index) => new NetworkObject
        {
            Id = 1000 + index,
            Name = LabelName(label),
            Type = new() { Name = ObjectType.Group },
            ObjectGroupFlats = [.. Criteria(label).Concat(StaticAssignments(label).SelectMany(AssetAddresses)).Distinct()
                .Select((address, member) => new GroupFlat<NetworkObject> { Object = AddressObject(2000 + (index * 100) + member, address) })]
        })];

        /// <summary>The assets as the importer imports them: groups with the uid "asset:&lt;id&gt;" and one member per address.</summary>
        public List<NetworkObject> ImportedAssets() => [.. Assets.Values.Select((asset, index) => new NetworkObject
        {
            Id = 3000 + index,
            Uid = "asset:" + GuardicoreText(asset["id"]),
            Name = GuardicoreText(asset["name"]),
            Type = new() { Name = ObjectType.Group },
            ObjectGroupFlats = [.. AssetAddresses(GuardicoreText(asset["id"]))
                .Select((address, member) => new GroupFlat<NetworkObject> { Object = AddressObject(4000 + (index * 100) + member, address) })]
        })];

        /// <summary>
        /// The rules as the importer imports them for a management: the ruleset as rule name, the comment, label groups
        /// (ANDed labels named as one group), subnets and one service per port, range or protocol without ports; the
        /// importer assigns them to the gateway it creates for the Guardicore management.
        /// </summary>
        public List<Rule> ImportedRules(int managementId, Device gateway) => [.. Rules.Values.Select((rule, index) => new Rule
        {
            Id = 5000 + index,
            Uid = GuardicoreText(rule["id"]),
            Name = GuardicoreText(rule["ruleset_name"]),
            Comment = GuardicoreText(rule["comments"]),
            MgmtId = managementId,
            Rulebase = new() { Name = $"05 Allow {GuardicoreText(rule["ruleset_name"])}" },
            Action = "accept",
            EnforcingGateways = [new() { Content = gateway }],
            Froms = [.. Side(rule["source"], 6000 + (index * 100))],
            Tos = [.. Side(rule["destination"], 7000 + (index * 100))],
            Services = [.. Services(rule, 8000 + (index * 100)).Select(service => new ServiceWrapper { Content = service })]
        })];

        private RestResponse Answer(RecordedFirewallRequest request)
        {
            string resource = request.Resource;
            return (request.Method, resource) switch
            {
                (_, kAuthenticatePath) => FirewallWriteTestSupport.Ok("""{"access_token":"tok"}"""),
                (Method.Get, kLabelsPath) => FirewallWriteTestSupport.Ok(FindLabels(request).ToJsonString()),
                (Method.Post, kLabelsBulkPath) => FirewallWriteTestSupport.Ok(WriteLabels(request.Body).ToJsonString()),
                (Method.Delete, _) when resource.StartsWith(kLabelsPath + "/", StringComparison.Ordinal) => Delete(Labels, resource[(kLabelsPath.Length + 1)..]),
                (Method.Get, kAssetsPath) => FirewallWriteTestSupport.Ok(Page(Assets.Values, request).ToJsonString()),
                (Method.Get, kRulesPath) => FirewallWriteTestSupport.Ok(RulePage(request).ToJsonString()),
                (Method.Post, kRulesPath) => FirewallWriteTestSupport.Ok(CreateRule(request.Body).ToJsonString()),
                (Method.Post, _) when resource.StartsWith(kRuleDeletePath, StringComparison.Ordinal) => MoveRule(Rules, DeletedRules, resource[kRuleDeletePath.Length..]),
                (Method.Post, _) when resource.StartsWith(kRuleUndeletePath, StringComparison.Ordinal) => MoveRule(DeletedRules, Rules, resource[kRuleUndeletePath.Length..]),
                (Method.Put, _) when resource.StartsWith(kRulesPath + "/", StringComparison.Ordinal) => ReplaceRule(resource[(kRulesPath.Length + 1)..], request.Body),
                (Method.Post, kRevisionsPath) => Publish(request.Body),
                _ => throw new InvalidOperationException($"Unexpected call {request.Method} {resource}")
            };
        }

        private JsonObject FindLabels(RecordedFirewallRequest request)
        {
            string key = request.QueryParameters.GetValueOrDefault("key") ?? "";
            string value = request.QueryParameters.GetValueOrDefault("value") ?? "";
            int criteriaLimit = int.Parse(request.QueryParameters.GetValueOrDefault("criteria_limit") ?? kDefaultCriteriaLimit.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);
            List<JsonObject> found = [.. Labels.Values.Where(label => GuardicoreText(label["key"]) == key && GuardicoreText(label["value"]) == value)];
            return new JsonObject
            {
                ["objects"] = new JsonArray([.. found.Select(label => (JsonNode?)ListedLabel(label, criteriaLimit))]),
                ["total_count"] = found.Count
            };
        }

        /// <summary>
        /// A label as the label list returns it: each criteria list cut off at the criteria limit, with a counter that names
        /// the number of criteria the label has.
        /// </summary>
        private static JsonObject ListedLabel(JsonObject label, int criteriaLimit)
        {
            JsonObject listed = label.DeepClone().AsObject();
            foreach (string list in CriteriaLists)
            {
                JsonArray criteria = label[list] as JsonArray ?? [];
                listed[list] = new JsonArray([.. criteria.Take(criteriaLimit).Select(criterion => criterion?.DeepClone())]);
                listed[list + "_counter"] = criteria.Count;
            }
            return listed;
        }

        /// <summary>Creates or updates (override) the labels of a bulk call by key and value; the criteria replace the old ones.</summary>
        private JsonObject WriteLabels(string? body)
        {
            JsonArray written = [];
            foreach (JsonObject item in JsonNode.Parse(body!)!.AsArray().OfType<JsonObject>())
            {
                string key = GuardicoreText(item["key"]);
                string value = GuardicoreText(item["value"]);
                string id = Labels.FirstOrDefault(label => GuardicoreText(label.Value["key"]) == key && GuardicoreText(label.Value["value"]) == value).Key
                    ?? NewId("lab");
                List<JsonNode?> criteria = [.. item["criteria"]!.AsArray().Select(criterion => criterion?.DeepClone())];
                Labels[id] = new JsonObject
                {
                    ["id"] = id,
                    ["key"] = key,
                    ["value"] = value,
                    ["dynamic_criteria"] = new JsonArray([.. criteria.Where(criterion => GuardicoreText(criterion?["field"]) != kAssetIdField)]),
                    ["static_criteria"] = new JsonArray([.. criteria.Where(criterion => GuardicoreText(criterion?["field"]) == kAssetIdField)])
                };
                written.Add(id);
            }
            return new JsonObject { ["succeeded"] = written, ["failed"] = new JsonArray() };
        }

        /// <summary>A page of the rule list; like the documented API it reads start_at and max_results, not offset and limit.</summary>
        private JsonObject RulePage(RecordedFirewallRequest request) => Page(Rules.Values, request);

        /// <summary>A page of a list, read by start_at and max_results.</summary>
        private static JsonObject Page(Dictionary<string, JsonObject>.ValueCollection objects, RecordedFirewallRequest request)
        {
            int start = int.Parse(request.QueryParameters.GetValueOrDefault("start_at") ?? "0", CultureInfo.InvariantCulture);
            int size = int.Parse(request.QueryParameters.GetValueOrDefault("max_results") ?? "128", CultureInfo.InvariantCulture);
            return new JsonObject
            {
                ["objects"] = new JsonArray([.. objects.Skip(start).Take(size).Select(item => item.DeepClone())]),
                ["total_count"] = objects.Count
            };
        }

        /// <summary>Deletes or undeletes a rule by moving it between the rules and the deleted rules.</summary>
        private static RestResponse MoveRule(Dictionary<string, JsonObject> from, Dictionary<string, JsonObject> to, string id)
        {
            if (!from.Remove(id, out JsonObject? rule))
            {
                return FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.NotFound, """{"error":"not found"}""");
            }
            to[id] = rule;
            return FirewallWriteTestSupport.Ok($$"""{"id":"{{id}}"}""");
        }

        private JsonObject CreateRule(string? body)
        {
            string id = NewId("rule");
            JsonObject rule = JsonNode.Parse(body!)!.AsObject();
            rule["id"] = id;
            Rules[id] = rule;
            return new JsonObject { ["id"] = id };
        }

        private RestResponse ReplaceRule(string id, string? body)
        {
            if (!Rules.ContainsKey(id))
            {
                return FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.NotFound, """{"error":"not found"}""");
            }
            JsonObject rule = JsonNode.Parse(body!)!.AsObject();
            rule["id"] = id;
            Rules[id] = rule;
            return FirewallWriteTestSupport.Ok("{}");
        }

        private static RestResponse Delete(Dictionary<string, JsonObject> objects, string id) => objects.Remove(id)
            ? FirewallWriteTestSupport.Ok("{}")
            : FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.NotFound, """{"error":"not found"}""");

        private RestResponse Publish(string? body)
        {
            Revisions.Add(GuardicoreText(JsonNode.Parse(body!)?["comments"]));
            return FirewallWriteTestSupport.Ok("{}");
        }

        private List<NetworkLocation> Side(JsonNode? side, long firstId)
        {
            List<NetworkLocation> locations = [];
            foreach (JsonNode? andGroup in side?["labels"]?["or_labels"]?.AsArray() ?? [])
            {
                List<string> names = [.. (andGroup?["and_labels"]?.AsArray() ?? []).Select(id => LabelName(Labels[GuardicoreText(id)]))];
                locations.Add(new(new(), new NetworkObject { Id = firstId + locations.Count, Name = LabelAndGroups.GroupName(names), Type = new() { Name = ObjectType.Group } }));
            }
            foreach (JsonNode? subnet in side?["subnets"]?.AsArray() ?? [])
            {
                locations.Add(new(new(), AddressObject(firstId + locations.Count, GuardicoreText(subnet))));
            }
            return locations;
        }

        private static List<NetworkService> Services(JsonObject rule, long firstId)
        {
            int protoId = GuardicoreText(rule["ip_protocols"]?[0]) switch { "TCP" => kTcp, "UDP" => kUdp, _ => kIcmp };
            List<NetworkService> services = [];
            foreach (JsonNode? port in rule["ports"]?.AsArray() ?? [])
            {
                int number = port!.GetValue<int>();
                services.Add(new() { Id = firstId + services.Count, Name = $"{protoId}/{number}", ProtoId = protoId, DestinationPort = number, DestinationPortEnd = number });
            }
            foreach (JsonNode? range in rule["port_ranges"]?.AsArray() ?? [])
            {
                int start = range!["start"]!.GetValue<int>();
                int end = range["end"]!.GetValue<int>();
                services.Add(new() { Id = firstId + services.Count, Name = $"{protoId}/{start}-{end}", ProtoId = protoId, DestinationPort = start, DestinationPortEnd = end });
            }
            if (services.Count == 0)
            {
                services.Add(new() { Id = firstId, Name = $"{protoId}", ProtoId = protoId });
            }
            return services;
        }

        /// <summary>A host, network or range object of a criterion argument ("1.2.3.4/32", "10.0.0.0/28" or "a-b").</summary>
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

        private static List<string> Criteria(JsonObject label) =>
            [.. (label["dynamic_criteria"]?.AsArray() ?? []).Select(criterion => GuardicoreText(criterion?["argument"]))];

        private static List<string> StaticAssignments(JsonObject label) =>
            [.. (label["static_criteria"]?.AsArray() ?? []).Select(criterion => GuardicoreText(criterion?["argument"]))];

        /// <summary>The addresses of an asset as host blocks; none for an asset that does not exist.</summary>
        private List<string> AssetAddresses(string assetId) => Assets.TryGetValue(assetId, out JsonObject? asset)
            ? [.. (asset["nics"]?.AsArray() ?? []).SelectMany(nic => nic?["ip_addresses"]?.AsArray() ?? []).Select(address => GuardicoreText(address) + "/32")]
            : [];

        private static JsonObject Criterion(string op, string argument) =>
            new() { ["field"] = "numeric_ip_addresses", ["op"] = op, ["argument"] = argument };

        private static string LabelName(JsonObject label) => $"{GuardicoreText(label["key"])}: {GuardicoreText(label["value"])}";

        private static string GuardicoreText(JsonNode? node) => FWO.ExternalSystems.FirewallWrite.GuardicoreLabelCriteria.Text(node);

        private string NewId(string prefix) => $"{prefix}-{(nextId++).ToString(CultureInfo.InvariantCulture)}";
    }
}
