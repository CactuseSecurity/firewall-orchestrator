using FWO.Basics;
using FWO.Data.Labelling;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    /// <summary>
    /// IP criteria of Guardicore labels: one criterion per member for a new label, and the smallest change of the IP
    /// criteria of an existing label, leaving read-only and other criteria alone.
    /// </summary>
    [TestFixture]
    internal class GuardicoreLabelCriteriaTest
    {
        private const string kIssueExampleCriteria =
            """[{"field":"numeric_ip_addresses","op":"SUBNET","argument":"1.2.3.4/32"},""" +
            """{"field":"numeric_ip_addresses","op":"SUBNET","argument":"2.3.4.0/24"},""" +
            """{"field":"numeric_ip_addresses","op":"RANGE","argument":"1.1.1.0-1.1.1.17"}]""";

        private static readonly List<string> kIssueExampleMembers = ["1.2.3.4", "2.3.4.0/24", "1.1.1.0-1.1.1.17"];
        private static readonly List<string> kCoveredMember = ["10.0.0.0/24", "10.0.0.5"];
        private static readonly List<IpInterval> kNone = [];

        private static readonly GuardicoreCriterion Host1 = new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "10.0.0.1/32");
        private static readonly GuardicoreCriterion Range1 = new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kRangeOp, "10.0.1.0-10.0.1.17");
        private static readonly GuardicoreCriterion Equals1 = new(GuardicoreLabelCriteria.kIpField, "EQUALS", "10.0.2.1");
        private static readonly List<GuardicoreCriterion> kCurrent =
        [
            Host1, Range1, Equals1,
            new("os_info", "EQUALS", "Linux"),
            new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "172.16.0.0/16", ReadOnly: true)
        ];
        private static readonly List<GuardicoreCriterion> kWithAddedNetwork =
        [
            Host1, Range1, Equals1, new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "10.0.3.0/24")
        ];
        private static readonly List<GuardicoreCriterion> kHostAndRestOfRange =
        [
            Host1, new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "10.0.1.0/28")
        ];
        private static readonly List<GuardicoreCriterion> kHostAndThreeNines =
        [
            Host1, new(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "10.9.9.9/32")
        ];
        private const string kLabelJson = """
            {"id":"lab-1","dynamic_criteria":[
              {"id":"c1","field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.1/32","source":"User"},
              {"id":"c2","field":"os_info","op":"EQUALS","argument":"Linux"},
              {"id":"c4","field":"numeric_ip_addresses","op":"SUBNET","argument":"172.16.0.0/16","read_only":true,"source":"Worksite"}]}
            """;
        private const string kUpdateJson =
            """[{"key":"AppRole","value":"AR1","criteria":[{"field":"os_info","op":"EQUALS","argument":"Linux"},""" +
            """{"field":"numeric_ip_addresses","op":"SUBNET","argument":"172.16.0.0/16"},""" +
            """{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.9.9.9/32"}]}]""";

        private const string kLabelWithAssetJson = """
            {"id":"lab-2","dynamic_criteria":[{"id":"c1","field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.0/31","source":"User"}],
             "static_criteria":[{"field":"id","op":"EQUALS","argument":"asset-1","source":"User"}]}
            """;
        private const string kLabelWithoutAssetJson = """
            {"id":"lab-3","dynamic_criteria":[{"id":"c1","field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.0/31","source":"User"}],
             "static_criteria":[]}
            """;
        private const string kUpdateWithAssetJson =
            """[{"key":"Stage","value":"Prod","criteria":[{"field":"id","op":"EQUALS","argument":"asset-1"},""" +
            """{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.0/31"}]}]""";
        private const string kUpdateWithoutAssetJson =
            """[{"key":"AppRole","value":"AR1","criteria":[{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.0/31"}]}]""";
        private static readonly List<string> kRemovedBlock = ["10.0.0.0/30"];
        private static readonly List<string> kCriterionBlock = ["10.0.0.0/31"];
        private static readonly List<string> kNotRemovableRest = ["10.0.0.2/31"];

        private static List<IpInterval> Entries(params string[] entries) => GuardicoreLabelCriteria.ParseEntries(entries);

        [Test]
        public void PlanUpdate_NamesAddressesToRemoveThatNoIpCriterionHolds()
        {
            GuardicoreLabelUpdate update = GuardicoreLabelCriteria.PlanUpdate(JsonNode.Parse(kLabelWithoutAssetJson)!,
                GuardicoreLabelCriteria.ParseEntries(kCriterionBlock), GuardicoreLabelCriteria.ParseEntries(kRemovedBlock), false, true);
            Assert.Multiple(() =>
            {
                Assert.That(update.IpCriteriaChange, Is.False);
                Assert.That(update.RemovesStaticAssignments, Is.False);
                Assert.That(update.WritesNothing, Is.True);
                Assert.That(update.NotRemovable.Select(IpAddressSet.Format), Is.EqualTo(kNotRemovableRest));
            });
        }

        [Test]
        public void PlanUpdate_RemovesStaticAssignmentsOfOwnedLabels()
        {
            GuardicoreLabelUpdate update = GuardicoreLabelCriteria.PlanUpdate(JsonNode.Parse(kLabelWithAssetJson)!,
                GuardicoreLabelCriteria.ParseEntries(kCriterionBlock), GuardicoreLabelCriteria.ParseEntries(kRemovedBlock), false, true);
            Assert.Multiple(() =>
            {
                Assert.That(update.RemovesStaticAssignments, Is.True);
                Assert.That(update.WritesNothing, Is.False);
                Assert.That(update.NotRemovable, Is.Empty);
                Assert.That(update.IpCriteria.Select(criterion => criterion.Argument), Is.EqualTo(kCriterionBlock));
            });
        }

        [Test]
        public void PlanUpdate_KeepsStaticAssignmentsOfOtherLabels()
        {
            GuardicoreLabelUpdate update = GuardicoreLabelCriteria.PlanUpdate(JsonNode.Parse(kLabelWithAssetJson)!,
                GuardicoreLabelCriteria.ParseEntries(kCriterionBlock), GuardicoreLabelCriteria.ParseEntries(kRemovedBlock), false, false);
            Assert.Multiple(() =>
            {
                Assert.That(update.RemovesStaticAssignments, Is.False);
                Assert.That(update.NotRemovable.Select(IpAddressSet.Format), Is.EqualTo(kNotRemovableRest));
            });
        }

        [Test]
        public void PlanUpdate_OfAReplacedLabelRemovesNothingItDoesNotHold()
        {
            GuardicoreLabelUpdate update = GuardicoreLabelCriteria.PlanUpdate(JsonNode.Parse(kLabelWithoutAssetJson)!,
                GuardicoreLabelCriteria.ParseEntries(kCriterionBlock), kNone, true, true);
            Assert.That(update.WritesNothing && update.NotRemovable.Count == 0, Is.True);
        }

        private const string kLabelWithReadOnlyCriterionJson = """
            {"id":"lab-4","dynamic_criteria":[
              {"id":"c1","field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.1/32","source":"User"},
              {"id":"c2","field":"numeric_ip_addresses","op":"SUBNET","argument":"172.16.0.0/16","read_only":true,"source":"Worksite"}]}
            """;
        private static readonly List<string> kSecondOfBlock = ["10.0.0.2/32"];
        private static readonly List<string> kLastOfBlock = ["10.0.0.3/32"];
        private static readonly List<string> kForeignHost = ["10.5.0.1/32"];
        private static readonly List<string> kKeepingServer = ["server"];
        private static readonly List<string> kLeavingDockerHost = ["docker-host"];
        private static readonly List<string> kAssignedAsset = ["assigned"];
        private static readonly List<string> kForeignAsset = ["foreign"];

        private static GuardicoreLabelUpdate PlanRemoval(string labelJson, string keep, string remove, bool ownsAssignments = true) =>
            GuardicoreLabelCriteria.PlanUpdate(JsonNode.Parse(labelJson)!, Entries(keep), Entries(remove), false, ownsAssignments);

        /// <summary>
        /// Of the addresses no IP criterion holds, those of an asset that still matches an IP criterion of the label are
        /// kept, those of an asset that no longer matches any leave the label with it.
        /// </summary>
        [Test]
        public void SplitNotRemovable_LetsAddressesLeaveWithAssetsThatNoLongerMatch()
        {
            GuardicoreLabelUpdate update = PlanRemoval(kLabelWithoutAssetJson, "10.0.0.0/31", "10.0.0.0/30");
            List<LabelAsset> assets =
            [
                new("a-1", "server", Entries("10.0.0.1", "10.0.0.2")),
                new("a-2", "docker-host", Entries("10.0.0.3", "172.17.0.1")),
                new("a-3", "elsewhere", Entries("192.0.2.1"))
            ];

            GuardicoreNotRemovableSplit split = GuardicoreLabelCriteria.SplitNotRemovable(JsonNode.Parse(kLabelWithoutAssetJson)!, update, assets);

            Assert.Multiple(() =>
            {
                Assert.That(split.Kept.Select(IpAddressSet.Format), Is.EqualTo(kSecondOfBlock));
                Assert.That(split.KeepingAssets, Is.EqualTo(kKeepingServer));
                Assert.That(split.Leaving.Select(IpAddressSet.Format), Is.EqualTo(kLastOfBlock));
                Assert.That(split.LeavingAssets, Is.EqualTo(kLeavingDockerHost));
            });
        }

        /// <summary>A static assignment that is kept keeps the asset in the label; an address no asset holds leaves it.</summary>
        [Test]
        public void SplitNotRemovable_KeepsAssetsOfKeptStaticAssignments()
        {
            GuardicoreLabelUpdate update = PlanRemoval(kLabelWithAssetJson, "10.0.0.0/31", "10.0.0.0/30", ownsAssignments: false);
            List<LabelAsset> assets = [new("asset-1", "assigned", Entries("10.0.0.2", "192.0.2.1"))];

            GuardicoreNotRemovableSplit split = GuardicoreLabelCriteria.SplitNotRemovable(JsonNode.Parse(kLabelWithAssetJson)!, update, assets);

            Assert.Multiple(() =>
            {
                Assert.That(split.Kept.Select(IpAddressSet.Format), Is.EqualTo(kSecondOfBlock));
                Assert.That(split.KeepingAssets, Is.EqualTo(kAssignedAsset));
                Assert.That(split.Leaving.Select(IpAddressSet.Format), Is.EqualTo(kLastOfBlock));
                Assert.That(split.LeavingAssets, Is.Empty);
            });
        }

        /// <summary>A label with a criterion other than an IP address may hold any asset, so all assets keep their addresses.</summary>
        [Test]
        public void SplitNotRemovable_KeepsAllAssetsOfALabelWithOtherCriteria()
        {
            GuardicoreLabelUpdate update = PlanRemoval(kLabelJson, "10.0.0.1", "10.5.0.1");
            List<LabelAsset> assets = [new("a-1", "foreign", Entries("10.5.0.1"))];

            GuardicoreNotRemovableSplit split = GuardicoreLabelCriteria.SplitNotRemovable(JsonNode.Parse(kLabelJson)!, update, assets);

            Assert.Multiple(() =>
            {
                Assert.That(split.Kept.Select(IpAddressSet.Format), Is.EqualTo(kForeignHost));
                Assert.That(split.KeepingAssets, Is.EqualTo(kForeignAsset));
                Assert.That(split.Leaving, Is.Empty);
            });
        }

        /// <summary>A read-only IP criterion of Guardicore, which the write keeps, keeps the assets it holds in the label.</summary>
        [Test]
        public void SplitNotRemovable_KeepsAssetsOfReadOnlyIpCriteria()
        {
            GuardicoreLabelUpdate update = PlanRemoval(kLabelWithReadOnlyCriterionJson, "10.0.0.1", "10.5.0.1");
            List<LabelAsset> assets = [new("a-1", "foreign", Entries("10.5.0.1", "172.16.0.9"))];

            GuardicoreNotRemovableSplit split = GuardicoreLabelCriteria.SplitNotRemovable(JsonNode.Parse(kLabelWithReadOnlyCriterionJson)!, update, assets);

            Assert.Multiple(() =>
            {
                Assert.That(split.Kept.Select(IpAddressSet.Format), Is.EqualTo(kForeignHost));
                Assert.That(split.Leaving, Is.Empty);
            });
        }

        [Test]
        public void UpdateJson_WritesBackStaticAssignmentsUnlessTheyAreRemoved()
        {
            JsonNode label = JsonNode.Parse(kLabelWithAssetJson)!;
            List<GuardicoreCriterion> ipCriteria = GuardicoreLabelCriteria.ReadCriteria(label);
            string kept = GuardicoreLabelCriteria.UpdateJson("Stage", "Prod", label, ipCriteria);
            string removed = GuardicoreLabelCriteria.UpdateJson("AppRole", "AR1", label, ipCriteria, keepStaticAssignments: false);
            Assert.Multiple(() =>
            {
                Assert.That(JsonNode.DeepEquals(JsonNode.Parse(kept), JsonNode.Parse(kUpdateWithAssetJson)), Is.True, kept);
                Assert.That(JsonNode.DeepEquals(JsonNode.Parse(removed), JsonNode.Parse(kUpdateWithoutAssetJson)), Is.True, removed);
            });
        }

        [Test]
        public void CreationJson_WritesOneCriterionPerMemberAsInTheIssue()
        {
            Assert.That(GuardicoreLabelCriteria.CreationJson(GuardicoreLabelCriteria.ParseEntries(kIssueExampleMembers)), Is.EqualTo(kIssueExampleCriteria));
        }

        [Test]
        public void CreationEntries_LeaveOutMembersCoveredByEarlierOnes()
        {
            Assert.That(GuardicoreLabelCriteria.CreationEntries(GuardicoreLabelCriteria.ParseEntries(kCoveredMember)), Has.Count.EqualTo(1));
        }

        [Test]
        public void ParseEntries_RefusesNoAddresses()
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Entries("not an address"));
            Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
        }

        [Test]
        public void TargetIpCriteria_AreNullIfTheLabelHasTheTargetAlready()
        {
            List<IpInterval> sameAddressesOtherNotation = Entries("10.0.0.1", "10.0.1.0/28", "10.0.1.16/31", "10.0.2.1");
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreLabelCriteria.TargetIpCriteria(kCurrent, sameAddressesOtherNotation, kNone, true), Is.Null);
                Assert.That(GuardicoreLabelCriteria.TargetIpCriteria(kCurrent, Entries("10.0.0.1"), kNone, false), Is.Null);
            });
        }

        [Test]
        public void TargetIpCriteria_AddMissingMembersToTheCurrentCriteria()
        {
            List<GuardicoreCriterion>? target = GuardicoreLabelCriteria.TargetIpCriteria(kCurrent, Entries("10.0.0.1", "10.0.3.0/24"), kNone, false);
            Assert.That(target, Is.EqualTo(kWithAddedNetwork));
        }

        [Test]
        public void TargetIpCriteria_RemoveMembersAndKeepTheRestOfAPartlyRemovedCriterion()
        {
            List<GuardicoreCriterion>? target = GuardicoreLabelCriteria.TargetIpCriteria(kCurrent, kNone, Entries("10.0.1.16/31", "10.0.2.1"), false);
            Assert.That(target, Is.EqualTo(kHostAndRestOfRange));
        }

        [Test]
        public void TargetIpCriteria_ReplaceGivesExactlyTheMembers()
        {
            List<GuardicoreCriterion>? target = GuardicoreLabelCriteria.TargetIpCriteria(kCurrent, Entries("10.0.0.1", "10.9.9.9"), kNone, true);
            Assert.That(target, Is.EqualTo(kHostAndThreeNines));
        }

        [Test]
        public void UpdateJson_WritesBackTheCriteriaFwoDoesNotManage()
        {
            string update = GuardicoreLabelCriteria.UpdateJson("AppRole", "AR1", JsonNode.Parse(kLabelJson)!, kHostAndThreeNines.Skip(1));
            Assert.That(JsonNode.DeepEquals(JsonNode.Parse(update), JsonNode.Parse(kUpdateJson)), Is.True, update);
        }

        [Test]
        public void CompoundCriteria_AreDetectedAndNeverWritten()
        {
            JsonNode compound = JsonNode.Parse("""{"dynamic_criteria":[{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.1/32"},""" +
                """{"id":"c3","compound_criteria":[{"field":"name","op":"STARTSWITH","argument":"web"}]}]}""")!;
            JsonNode emptyCompound = JsonNode.Parse("""{"dynamic_criteria":[{"field":"name","op":"EQUALS","argument":"web","compound_criteria":[]}]}""")!;
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreLabelCriteria.HasCompoundCriteria(compound), Is.True);
                Assert.That(GuardicoreLabelCriteria.HasCompoundCriteria(emptyCompound), Is.False);
                Assert.That(GuardicoreLabelCriteria.HasCompoundCriteria(JsonNode.Parse(kLabelJson)), Is.False);
                Assert.That(GuardicoreLabelCriteria.HasCompoundCriteria(null), Is.False);
                Assert.That(() => GuardicoreLabelCriteria.UpdateJson("AppRole", "AR1", compound, []),
                    Throws.TypeOf<FirewallWriteException>().With.Property(nameof(FirewallWriteException.Error)).With.Property(nameof(FirewallWriteError.Kind)).EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(() => GuardicoreLabelCriteria.AssetAssignmentJson("App", "APP-1", compound, ["a-1"]), Throws.TypeOf<FirewallWriteException>());
                Assert.That(GuardicoreLabelCriteria.UpdateJson("Stage", "Prod", emptyCompound, []), Does.Not.Contain("compound_criteria"));
            });
        }

        [Test]
        public void ReadCriteria_ReadsReadOnlyFlags()
        {
            JsonNode label = JsonNode.Parse("""{"dynamic_criteria":[{"id":12,"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.0/8","read_only":true}]}""")!;
            List<GuardicoreCriterion> criteria = GuardicoreLabelCriteria.ReadCriteria(label);
            Assert.Multiple(() =>
            {
                Assert.That(criteria, Has.Count.EqualTo(1));
                Assert.That(criteria[0], Is.EqualTo(new GuardicoreCriterion(GuardicoreLabelCriteria.kIpField, GuardicoreLabelCriteria.kSubnetOp, "10.0.0.0/8", true)));
                Assert.That(GuardicoreLabelCriteria.ReadCriteria(JsonNode.Parse("{}")), Is.Empty);
            });
        }

        private static readonly List<string> kAssetsA1A2 = ["a-1", "a-2"];

        private static JsonNode AssetLabel(string dynamicCriteria, string staticCriteria) =>
            JsonNode.Parse($$"""{"id":"lab-1","key":"App","value":"APP-1","dynamic_criteria":{{dynamicCriteria}},"static_criteria":{{staticCriteria}}}""")!;

        [Test]
        public void HasExactlyAssets_OnlyForTheStaticAssignmentsOfTheAssetsAndNoIpCriteria()
        {
            const string kA1A2 = """[{"field":"id","op":"EQUALS","argument":"a-2"},{"field":"id","op":"EQUALS","argument":"a-1"}]""";
            const string kHost = """[{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.1/32"}]""";
            const string kOther = """[{"field":"name","op":"CONTAINS","argument":"srv"}]""";
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel("[]", kA1A2), kAssetsA1A2), Is.True);
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel(kOther, kA1A2), kAssetsA1A2), Is.True, "criteria FWO does not manage stay");
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel(kHost, kA1A2), kAssetsA1A2), Is.False, "an IP criterion");
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel("[]", kA1A2), ["a-1"]), Is.False, "an asset too many");
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel("[]", "[]"), ["a-1"]), Is.False, "an asset missing");
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(AssetLabel("[]", kOther), []), Is.False, "another static assignment");
                Assert.That(GuardicoreLabelCriteria.HasExactlyAssets(JsonNode.Parse("{}")!, []), Is.True, "a label without criteria and no assets");
            });
        }

        [Test]
        public void AssetAssignmentJson_CreatesALabelWithOneStaticAssignmentPerAsset()
        {
            Assert.That(GuardicoreLabelCriteria.AssetAssignmentJson("App", "APP-1", null, kAssetsA1A2), Is.EqualTo(
                """[{"key":"App","value":"APP-1","criteria":[{"field":"id","op":"EQUALS","argument":"a-1"},{"field":"id","op":"EQUALS","argument":"a-2"}]}]"""));
        }

        [Test]
        public void IncompleteCriteria_NamesTheListsWithFewerCriteriaThanTheirCounter()
        {
            const string kTwoCriteria = """[{"field":"numeric_ip_addresses","op":"SUBNET","argument":"10.0.0.1/32"},{"field":"name","op":"CONTAINS","argument":"srv"}]""";
            const string kOneAssignment = """[{"field":"id","op":"EQUALS","argument":"a-1"}]""";
            JsonNode cutOff = JsonNode.Parse($$"""{"dynamic_criteria":{{kTwoCriteria}},"dynamic_criteria_counter":1500,"static_criteria":{{kOneAssignment}},"static_criteria_counter":3,"implicit_criteria":[],"implicit_criteria_counter":9}""")!;
            JsonNode complete = JsonNode.Parse($$"""{"dynamic_criteria":{{kTwoCriteria}},"dynamic_criteria_counter":2,"static_criteria":{{kOneAssignment}},"static_criteria_counter":1}""")!;

            List<GuardicoreCriteriaCount> incomplete = GuardicoreLabelCriteria.IncompleteCriteria(cutOff);

            Assert.Multiple(() =>
            {
                Assert.That(incomplete, Is.EqualTo((List<GuardicoreCriteriaCount>)[new("dynamic_criteria", 2, 1500), new("static_criteria", 1, 3)]),
                    "the implicit criteria are not written back, so their counter does not matter");
                Assert.That(GuardicoreLabelCriteria.IncompleteCriteria(complete), Is.Empty);
                Assert.That(GuardicoreLabelCriteria.IncompleteCriteria(AssetLabel(kTwoCriteria, kOneAssignment)), Is.Empty, "a label without counters");
                Assert.That(GuardicoreLabelCriteria.IncompleteCriteria(JsonNode.Parse("""{"dynamic_criteria_counter":"many"}""")), Is.Empty, "a counter that is no number");
                Assert.That(GuardicoreLabelCriteria.IncompleteCriteria(JsonNode.Parse("""{"dynamic_criteria_counter":4}""")),
                    Is.EqualTo((List<GuardicoreCriteriaCount>)[new("dynamic_criteria", 0, 4)]), "a label without its criteria list");
                Assert.That(GuardicoreLabelCriteria.IncompleteCriteria(null), Is.Empty);
            });
        }
    }
}
