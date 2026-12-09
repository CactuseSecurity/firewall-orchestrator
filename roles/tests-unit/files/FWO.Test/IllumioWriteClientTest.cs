using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    /// <summary>
    /// Writing groups as Illumio IP lists through the firewall writer: IP lists are looked up by name in the draft policy,
    /// created as FWO's, changed only where they differ, renamed in place, deleted by id, and exactly the changed lists are
    /// provisioned; IP lists FWO did not create are never changed.
    /// </summary>
    [TestFixture]
    internal class IllumioWriteClientTest
    {
        private const string kIpListsPath = "/orgs/1/sec_policy/draft/ip_lists";
        private const string kIpListHref = kIpListsPath + "/17";
        private const string kProvisionPath = "/orgs/1/sec_policy";
        private const string kRevertPath = "/orgs/1/sec_policy/delete";
        private const string kAppRoleName = "AR4711-001";
        private const string kIpListName = "AppRole: " + kAppRoleName;
        private const string kFormerIpListName = "AppRole: Old (AR4711-001)";
        private const string kNewIpListName = "AppRole: Billing (AR4711-001)";
        private const string kNoIpLists = "[]";

        private static readonly List<string> kChangedIpList = [kIpListHref];
        private static readonly List<string> kModifiedRanges = ["10.0.0.1/32", "10.0.0.3/32"];

        private static string IpLists(string name, string dataSet = "FWO", params string[] ranges) => IpListsWithHref(kIpListHref, name, dataSet, ranges);

        private static string IpListsWithHref(string href, string name, string dataSet, params string[] ranges)
        {
            JsonArray entries = [.. ranges.Select(range => (JsonNode?)new JsonObject { ["from_ip"] = range })];
            JsonObject ipList = new() { ["href"] = href, ["name"] = name, ["ip_ranges"] = entries, ["external_data_set"] = dataSet };
            JsonArray ipLists = [ipList];
            return ipLists.ToJsonString();
        }

        /// <summary>A PCE whose draft policy holds the given IP lists (as answer to every name lookup).</summary>
        private static FirewallSimulation Simulation(Func<string, string>? ipListsByName = null)
        {
            Func<string, string> lookup = ipListsByName ?? (_ => kNoIpLists);
            FirewallSimulation simulation = new();
            simulation.Handler = request => (request.Method, request.Resource) switch
            {
                (Method.Get, kIpListsPath) => FirewallWriteTestSupport.Ok(lookup(request.QueryParameters.GetValueOrDefault("name", ""))),
                (Method.Post, kIpListsPath) => FirewallWriteTestSupport.Response(HttpStatusCode.Created, $$"""{"href":"{{kIpListHref}}"}"""),
                (Method.Post, kProvisionPath) => FirewallWriteTestSupport.Response(HttpStatusCode.Created, """{"version":4}"""),
                _ => FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "")
            };
            return simulation;
        }

        private static FirewallWriteContext Context(string configPath = "") =>
            FirewallWriteTestSupport.Context(FirewallVendors.kIllumioManagement, configPath: configPath) with { GroupObjectType = ModellingTypes.ModObjectType.AppRole };

        private static Task<ModifyFirewallResult> Write(FirewallSimulation simulation, WfImplTask task, FirewallWriteContext? context = null) =>
            new FirewallWriter(new FixedFirewallWriteDataSource(context ?? Context()), new SimulatedFirewallWriteClientFactory(simulation)).ModifyFirewall(task);

        private static WfImplElement Member(string ip, string? ipEnd = null, RequestAction action = RequestAction.create)
        {
            WfImplElement member = FirewallWriteTestSupport.Network(ip, ip, ipEnd, action: action);
            member.GroupName = kAppRoleName;
            return member;
        }

        private static List<RecordedFirewallRequest> Writes(FirewallSimulation simulation) =>
            [.. simulation.Requests.Where(request => request.Method != Method.Get)];

        private static List<string> Ranges(string? body) =>
            [.. JsonNode.Parse(body!)!["ip_ranges"]!.AsArray().Select(entry => entry!["from_ip"]!.GetValue<string>())];

        private static List<string> ChangeSubset(RecordedFirewallRequest request) =>
            [.. JsonNode.Parse(request.Body!)!["change_subset"]!["ip_lists"]!.AsArray().Select(ipList => ipList!["href"]!.GetValue<string>())];

        [Test]
        public async Task GroupCreate_CreatesAnFwoIpListAndProvisionsExactlyIt()
        {
            FirewallSimulation simulation = Simulation();
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create,
                Member("10.0.0.1"), Member("10.0.1.0/24"), Member("10.0.2.1", "10.0.2.9")));

            RecordedFirewallRequest login = simulation.Requests[0];
            RecordedFirewallRequest lookup = simulation.Requests[1];
            List<RecordedFirewallRequest> writes = Writes(simulation);
            JsonNode create = JsonNode.Parse(writes[0].Body!)!;
            string expectedAuthorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("writer:secret"));
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(login.QueryParameters["max_results"], Is.EqualTo("1"));
                Assert.That(login.Headers["Authorization"], Is.EqualTo(expectedAuthorization));
                Assert.That(lookup.QueryParameters["name"], Is.EqualTo(kIpListName));
                Assert.That(lookup.QueryParameters["max_results"], Is.EqualTo("500"));
                Assert.That(writes, Has.Count.EqualTo(2));
                Assert.That(writes[0].Method, Is.EqualTo(Method.Post));
                Assert.That(writes[0].Resource, Is.EqualTo(kIpListsPath));
                Assert.That(create["name"]!.GetValue<string>(), Is.EqualTo(kIpListName));
                Assert.That(create["external_data_set"]!.GetValue<string>(), Is.EqualTo("FWO"));
                Assert.That(create["external_data_reference"]!.GetValue<string>(), Is.EqualTo(kIpListName));
                Assert.That(create["ip_ranges"]!.ToJsonString(),
                    Is.EqualTo("""[{"from_ip":"10.0.0.1/32"},{"from_ip":"10.0.1.0/24"},{"from_ip":"10.0.2.1","to_ip":"10.0.2.9"}]"""));
                Assert.That(writes[1].Resource, Is.EqualTo(kProvisionPath));
                Assert.That(ChangeSubset(writes[1]), Is.EqualTo(kChangedIpList));
                Assert.That(JsonNode.Parse(writes[1].Body!)!["update_description"]!.GetValue<string>(), Is.EqualTo("FWO ticket 3, task 1"));
            });
        }

        /// <summary>The PCE stores a single address without its /32, as the lab PCE showed (#5932): it is still the same address.</summary>
        [Test]
        public async Task RepeatedRequest_WritesAndProvisionsNothing()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "FWO", "10.0.0.1"));
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.Steps[0].Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message, Does.StartWith("Nothing to provision"));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        [Test]
        public async Task GroupModify_SetsTheRangesOfTheIpList()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "FWO", "10.0.0.1/32", "10.0.0.2/32"));
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify,
                Member("10.0.0.1", action: RequestAction.unchanged), Member("10.0.0.3"), Member("10.0.0.2", action: RequestAction.delete)));

            List<RecordedFirewallRequest> writes = Writes(simulation);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes[0].Method, Is.EqualTo(Method.Put));
                Assert.That(writes[0].Resource, Is.EqualTo(kIpListHref));
                Assert.That(Ranges(writes[0].Body), Is.EqualTo(kModifiedRanges));
                Assert.That(JsonNode.Parse(writes[0].Body!)!["name"], Is.Null, "only the ranges change");
                Assert.That(ChangeSubset(writes[1]), Is.EqualTo(kChangedIpList));
            });
        }

        [Test]
        public async Task IpListsFwoDidNotCreate_AreNotChanged()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "", "10.0.0.2/32"));
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.Steps.Single().Message, Does.Contain("FWO did not create it"));
                Assert.That(result.Error?.NativeMessage, Does.Contain("FWO did not create it"));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        /// <summary>FWO sends its calls, and with them the API key, only to draft IP lists of its org, whatever href the PCE names.</summary>
        [TestCase("https://elsewhere.example.com/api/v2/orgs/1/sec_policy/draft/ip_lists/17")]
        [TestCase("//elsewhere.example.com/orgs/1/sec_policy/draft/ip_lists/17")]
        [TestCase("/orgs/2/sec_policy/draft/ip_lists/17")]
        [TestCase("/orgs/1/sec_policy/active/ip_lists/17")]
        [TestCase("/orgs/1/sec_policy/draft/ip_lists/../17")]
        [TestCase("/orgs/1/sec_policy/draft/ip_lists/")]
        public async Task IpListsWithAnUnexpectedHref_AreNeitherChangedNorDeleted(string href)
        {
            FirewallSimulation modifySimulation = Simulation(_ => IpListsWithHref(href, kIpListName, "FWO", "10.0.0.2/32"));
            FirewallSimulation deleteSimulation = Simulation(_ => IpListsWithHref(href, kIpListName, "FWO", "10.0.0.2/32"));

            ModifyFirewallResult modified = await Write(modifySimulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify, Member("10.0.0.1")));
            ModifyFirewallResult deleted = await Write(deleteSimulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete,
                Member("10.0.0.2", action: RequestAction.delete)));

            Assert.Multiple(() =>
            {
                Assert.That(modified.Success, Is.False);
                Assert.That(modified.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.FirewallError));
                Assert.That(modified.Message, Does.Contain("no draft IP list"));
                Assert.That(Writes(modifySimulation), Is.Empty);
                Assert.That(deleted.Success, Is.False);
                Assert.That(deleted.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.FirewallError));
                Assert.That(Writes(deleteSimulation), Is.Empty);
            });
        }

        [Test]
        public async Task GroupDelete_OfAnIpListFwoDidNotCreate_DeletesNothing()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "other"));
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete, Member("10.0.0.1", action: RequestAction.delete)));

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        [Test]
        public async Task RenamedGroup_RenamesTheFormerIpListInPlace()
        {
            FirewallSimulation simulation = Simulation(name => name == kFormerIpListName ? IpLists(kFormerIpListName, "FWO", "10.0.0.1/32") : kNoIpLists);
            FirewallWriteContext context = Context() with { LabelName = kNewIpListName, FormerLabelName = kFormerIpListName };
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify,
                Member("10.0.0.1", action: RequestAction.unchanged), Member("10.0.0.3")), context);

            List<RecordedFirewallRequest> writes = Writes(simulation);
            JsonNode body = JsonNode.Parse(writes[0].Body!)!;
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes[0].Method, Is.EqualTo(Method.Put));
                Assert.That(writes[0].Resource, Is.EqualTo(kIpListHref));
                Assert.That(body["name"]!.GetValue<string>(), Is.EqualTo(kNewIpListName));
                Assert.That(body["external_data_reference"]!.GetValue<string>(), Is.EqualTo(kNewIpListName));
                Assert.That(Ranges(writes[0].Body), Is.EqualTo(kModifiedRanges));
                Assert.That(result.Steps[0].Message, Does.StartWith($"Renamed from '{kFormerIpListName}'."));
                Assert.That(writes.Exists(request => request.Method == Method.Post && request.Resource == kIpListsPath), Is.False, "not created");
            });
        }

        [Test]
        public async Task RenamedGroup_WithUnchangedMembers_OnlyRenames()
        {
            FirewallSimulation simulation = Simulation(name => name == kFormerIpListName ? IpLists(kFormerIpListName, "FWO", "10.0.0.1/32") : kNoIpLists);
            FirewallWriteContext context = Context() with { LabelName = kNewIpListName, FormerLabelName = kFormerIpListName };
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify,
                Member("10.0.0.1", action: RequestAction.unchanged)), context);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(JsonNode.Parse(Writes(simulation)[0].Body!)!["ip_ranges"], Is.Null);
            });
        }

        [Test]
        public async Task RenamedGroup_WhoseFormerIpListFwoDidNotCreate_IsNotRenamed()
        {
            FirewallSimulation simulation = Simulation(name => name == kFormerIpListName ? IpLists(kFormerIpListName, "", "10.0.0.1/32") : kNoIpLists);
            FirewallWriteContext context = Context() with { LabelName = kNewIpListName, FormerLabelName = kFormerIpListName };
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_modify, Member("10.0.0.1")), context);

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.Steps.Single().Message, Does.Contain(kFormerIpListName));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        [Test]
        public async Task GroupDelete_DeletesTheIpListByItsIdAndProvisionsTheDeletion()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "FWO", "10.0.0.1/32"));
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete, Member("10.0.0.1", action: RequestAction.delete)));

            List<RecordedFirewallRequest> writes = Writes(simulation);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes[0].Method, Is.EqualTo(Method.Delete));
                Assert.That(writes[0].Resource, Is.EqualTo(kIpListHref));
                Assert.That(ChangeSubset(writes[1]), Is.EqualTo(kChangedIpList));
            });
        }

        [Test]
        public async Task GroupDelete_OfAMissingIpListSucceedsWithoutDeleting()
        {
            FirewallSimulation simulation = Simulation();
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete, Member("10.0.0.1", action: RequestAction.delete)));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.Steps[0].Message, Does.StartWith(FirewallWriteClient.kAlreadyDeletedNote));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        [Test]
        public async Task GroupDelete_ThatIsGoneMeanwhileCountsAsDeleted()
        {
            FirewallSimulation simulation = Simulation(_ => IpLists(kIpListName, "FWO", "10.0.0.1/32"));
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Delete
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotFound, """[{"token":"not_found"}]""") : answer(request);
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete, Member("10.0.0.1", action: RequestAction.delete)));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.Steps[0].Message, Does.StartWith(FirewallWriteClient.kAlreadyDeletedNote));
                Assert.That(Writes(simulation).Exists(request => request.Resource == kProvisionPath), Is.False, "nothing to provision");
            });
        }

        [Test]
        public async Task FailedProvision_RevertsTheDraftChanges()
        {
            FirewallSimulation simulation = Simulation();
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kProvisionPath
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"missing_dependencies","message":"a rule set is missing"}]""")
                : answer(request);
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            RecordedFirewallRequest revert = simulation.Requests.Single(request => request.Resource == kRevertPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.NativeCode, Is.EqualTo("missing_dependencies"));
                Assert.That(revert.Method, Is.EqualTo(Method.Put));
                Assert.That(ChangeSubset(revert), Is.EqualTo(kChangedIpList));
            });
        }

        [Test]
        public async Task FailedWrite_BeforeAnyChange_RevertsNothing()
        {
            FirewallSimulation simulation = Simulation();
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kIpListsPath
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"name_must_be_unique"}]""")
                : answer(request);
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(simulation.Requests.Exists(request => request.Resource == kRevertPath), Is.False);
            });
        }

        [Test]
        public async Task FailedLogin_IsAnAuthenticationError()
        {
            FirewallSimulation simulation = new() { Handler = _ => FirewallWriteTestSupport.Response(HttpStatusCode.Unauthorized, "") };
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Authentication));
                Assert.That(simulation.Requests, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task FailedLookup_FailsTheTaskWithoutWriting()
        {
            FirewallSimulation simulation = Simulation();
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.QueryParameters.ContainsKey("name")
                ? FirewallWriteTestSupport.Response(HttpStatusCode.ServiceUnavailable, "") : answer(request);
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.IsRetryable, Is.True);
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        /// <summary>The PCE returns at most 500 objects at once, so an answer of 500 matches may be cut off.</summary>
        [Test]
        public async Task LookupWithTheMostMatchesThePceReturns_FailsTheTask()
        {
            JsonArray fullPage = [.. Enumerable.Range(1, 500).Select(index => (JsonNode?)new JsonObject { ["href"] = $"{kIpListsPath}/{index}", ["name"] = $"{kIpListName} {index}" })];
            FirewallSimulation simulation = Simulation(_ => fullPage.ToJsonString());
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.FirewallError));
                Assert.That(result.Message, Does.Contain("500"));
                Assert.That(Writes(simulation), Is.Empty);
            });
        }

        /// <summary>
        /// X-Total-Count counts all IP lists of the org, whatever the name filter (seen on the lab PCE, #5932), so a total
        /// above the matches returned is no sign of a cut off answer.
        /// </summary>
        [Test]
        public async Task LookupWithATotalAboveTheMatches_FindsTheIpList()
        {
            FirewallSimulation simulation = Simulation();
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.QueryParameters.ContainsKey("name")
                ? new RestResponse(new RestRequest())
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    Content = IpLists(kIpListName, "FWO", "10.0.0.1/32"),
                    Headers = [new HeaderParameter("X-Total-Count", "2")]
                }
                : answer(request);
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.Steps[0].Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
            });
        }

        [Test]
        public async Task ConfigPath_NamesTheOrg()
        {
            FirewallSimulation simulation = new() { Handler = _ => FirewallWriteTestSupport.Ok(kNoIpLists) };
            await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_delete, Member("10.0.0.1", action: RequestAction.delete)), Context(" 3 "));

            Assert.That(simulation.Requests.Select(request => request.Resource), Is.All.StartsWith("/orgs/3/"));
        }

        [TestCase("abc")]
        [TestCase("0")]
        [TestCase("-1")]
        public void ConfigPath_ThatIsNoOrgId_IsAConfigurationError(string configPath)
        {
            Management management = FirewallWriteTestSupport.Management(FirewallVendors.kIllumioManagement, configPath);

            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => IllumioWriteClient.OrgId(management));
            Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.Configuration));
        }

        [Test]
        public void ConfigPath_ThatIsEmpty_IsOrgOne()
        {
            Assert.That(IllumioWriteClient.OrgId(FirewallWriteTestSupport.Management(FirewallVendors.kIllumioManagement)), Is.EqualTo(1));
        }

        [Test]
        public async Task ObjectTasks_WriteNothing()
        {
            FirewallSimulation simulation = Simulation();
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.object_create, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True);
                Assert.That(simulation.Requests, Is.Empty);
            });
        }

        /// <summary>Rules come with #5933: until then an access task is refused before anything is sent.</summary>
        [Test]
        public async Task RuleTasks_AreNotWrittenYet()
        {
            FirewallSimulation simulation = Simulation();
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.access, Member("10.0.0.1")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.Message, Does.Contain("Rules cannot be written to Illumio yet"));
                Assert.That(simulation.Requests, Is.Empty);
            });
        }

        /// <summary>App labels come with #5935: until then a task assigning one is refused before anything is sent.</summary>
        [Test]
        public async Task AppLabelTasks_AreNotWrittenYet()
        {
            FirewallSimulation simulation = Simulation();
            Assert.That(IpAddressSet.TryParseInterval("10.0.0.1", out IpInterval appServer), Is.True);
            FirewallWriteContext context = Context() with { AppLabelAppServers = [appServer], AppLabelKey = "App" };
            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.group_create, Member("10.0.0.1")), context);

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.Message, Does.Contain("App labels cannot be assigned"));
                Assert.That(simulation.Requests, Is.Empty);
            });
        }

        [Test]
        public void ShippedCalls_AreTheIpListAndProvisionCalls()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirewallWriteDefaults.Get(FirewallVendors.kIllumioManagement, FirewallWriteOperation.LabelWrite)?.Endpoint,
                    Is.EqualTo("POST /sec_policy/draft/ip_lists"));
                Assert.That(FirewallWriteDefaults.Get(FirewallVendors.kIllumioManagement, FirewallWriteOperation.LabelDelete)?.Endpoint,
                    Is.EqualTo("DELETE /sec_policy/draft/ip_lists/@@LABEL_ID@@"));
                Assert.That(FirewallWriteDefaults.Get(FirewallVendors.kIllumioManagement, FirewallWriteOperation.Publish)?.Endpoint,
                    Is.EqualTo("POST /sec_policy"));
            });
        }
    }
}
