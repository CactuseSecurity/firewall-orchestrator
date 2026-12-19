using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the comparison of the rules of a connection on Illumio, which splits the sides of a connection into one rule per
    /// combination of a source and a destination actor set, each with all services: the rules together implement the
    /// sources and destinations, they are exactly the combinations of their sides, and each has all services.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingVarianceAnalysisIllumioRulesTest
    {
        private const string kRecognitionOption =
            "{\"nwRegardIp\":true,\"nwRegardName\":false,\"nwRegardGroupName\":false,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true," +
            "\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":false}";

        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1" };
        private static readonly ExtStateTestApiConn ExtStateApiConnection = new();
        private static readonly ModellingService Https = new() { Id = 1, Name = "Https", Port = 443, PortEnd = 443, ProtoId = 6 };
        private static readonly NetworkService ProdHttps = new() { Id = 1, Name = "Https", DestinationPort = 443, DestinationPortEnd = 443, ProtoId = 6 };
        private static readonly ModellingAppServer Host = new() { Id = 1, Name = "Host", Ip = "1.2.3.4", IpEnd = "1.2.3.4" };
        private static readonly ModellingAppRole AppRole = new() { Id = 1, Name = "AppRole1", IdString = "AR504711-001", AppServers = [new() { Content = Host }] };

        /// <summary>
        /// The source: the app role (IP list) and the label Role: db, two consumer actor sets. The destination: the app server
        /// (address IP list) and the label group App: 4711 &amp; Role: web, two provider actor sets.
        /// </summary>
        private static ModellingConnection Connection() => new()
        {
            Id = 1,
            Name = "Conn1",
            SourceAppRoles = [new() { Content = AppRole }],
            SourceLabels = [ConnLabel(0, "Role", "db")],
            DestinationAppServers = [new() { Content = Host }],
            DestinationLabels = [ConnLabel(0, "App", "4711"), ConnLabel(0, "Role", "web")],
            Services = [new() { Content = Https }]
        };

        private static ConnectionLabel ConnLabel(int andGroup, string key, string value) =>
            new() { AndGroup = andGroup, Label = new() { Value = value, Key = new() { Name = key } } };

        private static NetworkObject Host32(long id, string ip) => new() { Id = id, Name = ip, IP = ip, IpEnd = ip, Type = new() { Name = ObjectType.Host } };

        private static NetworkObject Group(long id, string name, params NetworkObject[] members) => new()
        {
            Id = id,
            Name = name,
            Type = new() { Name = ObjectType.Group },
            ObjectGroupFlats = [.. members.Select(member => new GroupFlat<NetworkObject> { Object = member })]
        };

        // each call returns new instances, as the import gives every rule its own objects
        private static NetworkObject AppRoleList() => Group(10, "AppRole: AR504711-001", Host32(11, "1.2.3.4/32"));
        private static NetworkObject DbLabel() => Group(20, "Role: db", Host32(21, "10.9.0.1/32"));
        private static NetworkObject ProvidersList() => Group(30, "FWOC1 providers", Host32(31, "1.2.3.4/32"));
        private static NetworkObject WebGroup() => Group(40, "App: 4711 & Role: web", Host32(41, "10.8.0.1/32"));

        private static Rule ProdRule(long id, NetworkObject[] sources, NetworkObject[] destinations, bool withService = true) => new()
        {
            Id = id,
            Uid = $"/orgs/1/sec_policy/active/rule_sets/1/sec_rules/{id}",
            Name = "APP-4711",
            Comment = "FWOC1",
            MgmtId = 1,
            Froms = [.. sources.Select(source => new NetworkLocation(new(), source))],
            Tos = [.. destinations.Select(destination => new NetworkLocation(new(), destination))],
            Services = withService ? [new() { Content = ProdHttps }] : []
        };

        /// <summary>The four rules the writer writes for <see cref="Connection"/>, in its order.</summary>
        private static List<Rule> AllCombinations() =>
        [
            ProdRule(1, [AppRoleList()], [ProvidersList()]),
            ProdRule(2, [AppRoleList()], [WebGroup()]),
            ProdRule(3, [DbLabel()], [ProvidersList()]),
            ProdRule(4, [DbLabel()], [WebGroup()])
        ];

        private static async Task<ModellingVarianceResult> Analyse(List<Rule> rules, int deviceTypeId = FirewallVendors.kIllumioManagement)
        {
            ModellingVarianceAnalysisTestApiConn api = new() { ManagementDeviceTypeId = deviceTypeId, Rules = rules };
            SimulatedUserConfig userConfig = new() { RuleRecognitionOption = kRecognitionOption, ModRolloutNatHeuristic = false, LabelBasedModelling = true };
            ModellingVarianceAnalysis analysis = new(api, new ExtStateHandler(ExtStateApiConnection), userConfig, Application, DefaultInit.DoNothing);
            return await analysis.AnalyseRulesVsModelledConnections([Connection()], new());
        }

        private static List<Rule> DifferingRules(ModellingVarianceResult result)
        {
            Assert.That(result.OkRules, Is.Empty);
            return result.RuleDifferences.Single().ImplementedRules;
        }

        [Test]
        public async Task AllCombinationsOfTheActorSets_ImplementTheConnection()
        {
            ModellingVarianceResult result = await Analyse(AllCombinations());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.RuleDifferences, Is.Empty);
                Assert.That(result.OkRules.Single().ImplementedRules, Has.Count.EqualTo(4));
                Assert.That(result.ConnsNotImplemented, Is.Empty);
            }
        }

        /// <summary>Guardicore writes all sides into each rule, so the same rules each lack part of the connection there.</summary>
        [Test]
        public async Task SameRulesOnGuardicore_AreDifferences()
        {
            ModellingVarianceResult result = await Analyse(AllCombinations(), FirewallVendors.kGuardicoreManagement);

            Assert.That(DifferingRules(result), Has.Count.EqualTo(4));
        }

        [Test]
        public async Task SingleRuleOfAllSides_ImplementsTheConnection()
        {
            ModellingVarianceResult result = await Analyse([ProdRule(1, [AppRoleList(), DbLabel()], [ProvidersList(), WebGroup()])]);

            Assert.That(result.RuleDifferences, Is.Empty);
        }

        /// <summary>The sides of the remaining rules are complete, but the flow from Role: db to the web group is missing.</summary>
        [Test]
        public async Task MissingCombination_IsADifference()
        {
            List<Rule> rules = AllCombinations();
            rules.RemoveAt(3);

            ModellingVarianceResult result = await Analyse(rules);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(DifferingRules(result), Has.Count.EqualTo(3));
                Assert.That(DifferingRules(result).SelectMany(rule => rule.DisregardedFroms.Concat(rule.DisregardedTos)), Is.Empty);
            }
        }

        [Test]
        public async Task RepeatedCombination_IsADifference()
        {
            List<Rule> rules = [.. AllCombinations(), ProdRule(5, [DbLabel()], [WebGroup()])];

            ModellingVarianceResult result = await Analyse(rules);

            Assert.That(DifferingRules(result), Has.Count.EqualTo(5));
        }

        /// <summary>Each rule has to carry all services: a rule without them is a difference, recorded at that rule.</summary>
        [Test]
        public async Task RuleWithoutTheServices_IsADifference()
        {
            List<Rule> rules = AllCombinations();
            rules[2] = ProdRule(3, [DbLabel()], [ProvidersList()], withService: false);

            List<Rule> differing = DifferingRules(await Analyse(rules));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(differing, Has.Count.EqualTo(4));
                Assert.That(differing.Single(rule => rule.Id == 3).DisregardedServices.Select(service => service.DestinationPort), Is.EqualTo((List<int?>)[443]));
                Assert.That(differing.Where(rule => rule.Id != 3).SelectMany(rule => rule.DisregardedServices), Is.Empty);
            }
        }

        /// <summary>A side missing from all rules is recorded once, at the first rule.</summary>
        [Test]
        public async Task MissingSource_IsRecordedAtTheFirstRule()
        {
            List<Rule> rules = AllCombinations();
            rules.RemoveRange(2, 2);

            List<Rule> differing = DifferingRules(await Analyse(rules));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(differing.Single(rule => rule.Id == 1).DisregardedFroms.Select(location => location.Object.Name), Is.EqualTo((List<string>)["Role: db"]));
                Assert.That(differing.Single(rule => rule.Id == 2).DisregardedFroms, Is.Empty);
            }
        }

        /// <summary>A surplus source of a consumer actor set is marked in every rule holding it.</summary>
        [Test]
        public async Task SurplusSource_IsMarkedInEveryRuleHoldingIt()
        {
            NetworkObject Old() => Group(50, "Role: old", Host32(51, "10.7.0.1/32"));
            List<Rule> rules = AllCombinations();
            rules[2] = ProdRule(3, [DbLabel(), Old()], [ProvidersList()]);
            rules[3] = ProdRule(4, [DbLabel(), Old()], [WebGroup()]);

            List<Rule> differing = DifferingRules(await Analyse(rules));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(differing.Where(rule => rule.Id >= 3).Select(rule => rule.Froms.Single(location => location.Object.Name == "Role: old").Object.IsSurplus),
                    Is.All.True);
                Assert.That(differing.SelectMany(rule => rule.Froms).Where(location => location.Object.Name != "Role: old").Select(location => location.Object.IsSurplus),
                    Is.All.False);
            }
        }

        [Test]
        public async Task DisabledRule_IsADifference()
        {
            List<Rule> rules = AllCombinations();
            rules[1].Disabled = true;

            Assert.That(DifferingRules(await Analyse(rules)), Has.Count.EqualTo(4));
        }
    }
}
