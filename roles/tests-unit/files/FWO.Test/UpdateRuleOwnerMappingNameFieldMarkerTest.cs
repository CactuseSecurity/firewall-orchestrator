using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Enums;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.EventMediator.Events;
using FWO.Services.Labelling;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Where the name field mapping reads the marker of the modelled connection: managements that write labels
    /// (Guardicore, Illumio) keep it in the comment of the rules in their allow section, as their rules are named by the
    /// ruleset, all others in the rule name. The runs go through the public entry point up to the App label of the rule,
    /// which only a mapped rule gets.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UpdateRuleOwnerMappingNameFieldMarkerTest
    {
        private const string kMarker = "FWOC";
        private const string kRuleSetName = "Billing (APP-20)";
        private const string kAppId = "APP-20";
        private const long kRuleId = 101;
        private const long kPreviousRuleId = 100;
        private const int kOwnerId = 20;
        private const int kConnectionId = 501;
        private const int kManagementId = 7;
        private const long kImportControlId = 88;
        private const string kGuardicoreAllowRulebase = "04 Allow Billing (APP-20)";
        private const string kIllumioAllowRulebase = "3 Allow Billing (APP-20)";
        private const string kNewVersionBlock = " new:";
        private const string kNoActiveOwnerWarning = "marker points to connection 502, which has no active owner";
        private const string kNameOrCommentFilter = "_or:[{rule_name:{_is_null:false}}{rule_comment:{_is_null:false}}]";

        /// <summary>The runs that map rules, each reading the rules with a query of its own.</summary>
        public enum MappingRun
        {
            FullReinitialize,
            RuleImport,
            OwnerImport
        }

        [SetUp]
        public void RequestFullLabelSync()
        {
            RuleAppLabelSync.RequestFullSync();
        }

        [Test]
        public async Task LabelManagementRule_IsMappedAndLabelledByTheMarkerInItsComment(
            [Values(DeviceTypeIds.kGuardicoreManagement, DeviceTypeIds.kIllumioManagement)] int deviceTypeId,
            [Values] MappingRun mappingRun,
            [Values("FWOC501", "see FWOC501 [worksite: Berlin]")] string comment)
        {
            NameFieldMappingFake api = new(deviceTypeId, kRuleSetName, comment);

            bool result = await Run(api, mappingRun);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(api.MappedPairs, Is.EqualTo(new List<(long, int)> { (kRuleId, kOwnerId) }));
                Assert.That(api.LabelledRules, Is.EqualTo(new List<(long, string)> { (kRuleId, kAppId) }));
            });
        }

        [Test]
        public async Task LabelManagementRuleWithoutName_IsMappedByTheMarkerInItsComment([Values] MappingRun mappingRun)
        {
            // the Guardicore importer leaves the name of a rule without ruleset empty
            NameFieldMappingFake api = new(DeviceTypeIds.kGuardicoreManagement, null, "FWOC501");

            await Run(api, mappingRun);

            Assert.That(api.MappedPairs, Is.EqualTo(new List<(long, int)> { (kRuleId, kOwnerId) }));
        }

        [TestCase("FWOC501 ruleset", null, TestName = "a marker in the ruleset name")]
        [TestCase(kRuleSetName, "XFWOC501", TestName = "a marker as part of another word")]
        [TestCase(kRuleSetName, "FWOC502", TestName = "a marker of an unknown connection")]
        [TestCase(kRuleSetName, "FWOC99999999999", TestName = "a connection id out of range")]
        public async Task LabelManagementRule_IsNotMappedBy(string ruleName, string? comment)
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kIllumioManagement, ruleName, comment);

            bool result = await Run(api, MappingRun.RuleImport);

            AssertRanWithoutMapping(api, result);
        }

        [Test]
        public async Task LabelManagementRuleOutsideTheAllowSection_IsNotMapped([Values] MappingRun mappingRun,
            [Values("01 Override Allow Billing (APP-20)", "03 Override Block Billing (APP-20)", "05 Alert")] string rulebaseName)
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "exception for FWOC501", rulebaseName);

            bool result = await Run(api, mappingRun);

            AssertRanWithoutMapping(api, result);
        }

        [Test]
        public async Task IllumioDenyRule_IsNotMapped([Values] MappingRun mappingRun,
            [Values("1 Override Deny Billing (APP-20)", "2 Deny Billing (APP-20)")] string rulebaseName)
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kIllumioManagement, kRuleSetName, "exception for FWOC501", rulebaseName);

            bool result = await Run(api, mappingRun);

            AssertRanWithoutMapping(api, result);
        }

        [Test]
        public async Task RuleMovedToAnotherSection_LosesItsMapping()
        {
            NameFieldMappingFake api = MovedRule(kGuardicoreAllowRulebase, "01 Override Allow Billing (APP-20)");
            api.ActiveMappings.Add(new RuleOwner { RuleId = kPreviousRuleId, OwnerId = kOwnerId });

            bool result = await Run(api, MappingRun.RuleImport);

            AssertRanWithoutMapping(api, result);
            Assert.That(api.RemovedPairs, Is.EqualTo(new List<(long, int)> { (kPreviousRuleId, kOwnerId) }));
        }

        [Test]
        public async Task RuleMovedIntoTheAllowSection_IsMapped()
        {
            NameFieldMappingFake api = MovedRule("01 Override Allow Billing (APP-20)", kGuardicoreAllowRulebase);

            await Run(api, MappingRun.RuleImport);

            Assert.Multiple(() =>
            {
                Assert.That(api.MappedPairs, Is.EqualTo(new List<(long, int)> { (kRuleId, kOwnerId) }));
                Assert.That(api.RemovedPairs, Is.Empty);
            });
        }

        [Test]
        public async Task RulesOfSeveralManagements_AreEachMappedWhereTheirManagementKeepsTheMarker([Values] MappingRun mappingRun)
        {
            NameFieldMappingFake api = new(
            [
                new(101, 7, DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "FWOC501", kGuardicoreAllowRulebase),
                new(102, 7, DeviceTypeIds.kGuardicoreManagement, "FWOC501 ruleset", null, kGuardicoreAllowRulebase),
                new(103, 8, DeviceTypeIds.kCheckPointR8x, "FWOC501 allow", null, "Network"),
                new(104, 8, DeviceTypeIds.kCheckPointR8x, "allow", "FWOC501", "Network"),
                new(105, 9, DeviceTypeIds.kIllumioManagement, kRuleSetName, "FWOC501", kIllumioAllowRulebase),
                new(106, 9, DeviceTypeIds.kIllumioManagement, kRuleSetName, "FWOC501", kGuardicoreAllowRulebase)
            ]);

            bool result = await Run(api, mappingRun);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(api.MappedPairs, Is.EqualTo(new List<(long, int)> { (101, kOwnerId), (103, kOwnerId), (105, kOwnerId) }));
            });
        }

        [Test]
        public async Task LabelManagementRule_IsNotMappedWithoutConfiguredMarker()
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "501");

            bool result = await Run(api, MappingRun.RuleImport, marker: "");

            AssertRanWithoutMapping(api, result);
        }

        [Test]
        public async Task RuleOfOtherManagement_IsMappedByItsNameOnly([Values] MappingRun mappingRun)
        {
            NameFieldMappingFake markerInName = new(DeviceTypeIds.kCheckPointR8x, "FWOC501 allow", "FWOC502");
            NameFieldMappingFake markerInComment = new(DeviceTypeIds.kCheckPointR8x, "allow", "FWOC501");

            await Run(markerInName, mappingRun);
            bool resultOfMarkerInComment = await Run(markerInComment, mappingRun);

            Assert.That(markerInName.MappedPairs, Is.EqualTo(new List<(long, int)> { (kRuleId, kOwnerId) }));
            AssertRanWithoutMapping(markerInComment, resultOfMarkerInComment);
        }

        [Test]
        public async Task MarkerOfUnknownConnection_IsOnlyWarnedAboutWhenAllConnectionsAreLoaded([Values] MappingRun mappingRun,
            [Values(DeviceTypeIds.kGuardicoreManagement, DeviceTypeIds.kCheckPointR8x)] int deviceTypeId)
        {
            // an owner import only loads the connections of the changed owners, so the marker may be that of another owner
            NameFieldMappingFake api = new(deviceTypeId, "FWOC502", "FWOC502");

            string log = await ConsoleOutput.CaptureAsync(() => Run(api, mappingRun));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("checked 1 rules, created 0 mappings"), "the rule has to be looked at");
                Assert.That(log.Contains(kNoActiveOwnerWarning, StringComparison.Ordinal), Is.EqualTo(mappingRun != MappingRun.OwnerImport));
            });
        }

        [Test]
        public async Task MarkerOfAnotherOwner_IsLoggedForDebuggingInAnOwnerImport()
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "FWOC502");

            string log = await ConsoleOutput.CaptureAsync(() => Run(api, MappingRun.OwnerImport, logLevel: RuleOwnerMappingLogLevel.Debug));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("marker points to connection 502, which belongs to none of the changed owners"));
                Assert.That(log, Does.Contain("1 rules of connections of other owners"));
                Assert.That(log, Does.Not.Contain(kNoActiveOwnerWarning));
            });
        }

        /// <summary>A backend with a rule whose new version lies in another rulebase than the previous one.</summary>
        private static NameFieldMappingFake MovedRule(string previousRulebase, string rulebase)
        {
            StoredRule previous = new(kPreviousRuleId, kManagementId, DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "FWOC501", previousRulebase);
            return new NameFieldMappingFake([previous with { RuleId = kRuleId, RulebaseName = rulebase }]) { PreviousVersion = previous };
        }

        private static void AssertRanWithoutMapping(NameFieldMappingFake api, bool result)
        {
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True, "the run has to succeed, a failed run maps nothing either");
                Assert.That(api.MappedPairs, Is.Empty);
                Assert.That(api.LabelledRules, Is.Empty);
            });
        }

        private static async Task<bool> Run(NameFieldMappingFake api, MappingRun mappingRun, string marker = kMarker,
            RuleOwnerMappingLogLevel logLevel = RuleOwnerMappingLogLevel.Warning)
        {
            GlobalConfig globalConfig = new()
            {
                ModModelledMarker = marker,
                RuleOwnerMappingLogLevel = logLevel,
                AppLabelKey = "App",
                OwnerSoruceMappingID = (int)OwnerMappingSourceStm.NameField
            };
            UpdateRuleOwnerMappingNameField service = new(api, globalConfig);
            if (mappingRun == MappingRun.FullReinitialize)
            {
                return await service.RunAsync(new UpdateRuleOwnerMappingEventArgs { isFullReInitialize = true, TriggeredByChange = true });
            }
            api.PendingImport = new ImportControl
            {
                ControlId = kImportControlId,
                ImportTypeId = mappingRun == MappingRun.RuleImport ? ImportType.RULE : ImportType.OWNER
            };
            return await service.RunAsync();
        }

        /// <summary>A rule of the simulated backend with its management.</summary>
        private sealed record StoredRule(long RuleId, int ManagementId, int DeviceTypeId, string? Name, string? Comment, string RulebaseName);

        /// <summary>
        /// Simulated backend with rules of one or several managements and one modelled connection. It returns only the
        /// fields of the rules the query selects, so that a field missing in a query is missing in the mapping as well. The
        /// App label queries are answered by <see cref="AppLabelTestApiConnection"/> from the mappings the run inserted.
        /// </summary>
        private sealed class NameFieldMappingFake(List<StoredRule> storedRules) : SimulatedApiConnection
        {
            private readonly AppLabelTestApiConnection labels = new();

            /// <summary>A backend with a single rule, by default in the allow section of its management.</summary>
            public NameFieldMappingFake(int deviceTypeId, string? ruleName, string? ruleComment, string? rulebaseName = null)
                : this([new StoredRule(kRuleId, kManagementId, deviceTypeId, ruleName, ruleComment, rulebaseName ?? AllowRulebase(deviceTypeId))])
            { }

            private static string AllowRulebase(int deviceTypeId) =>
                deviceTypeId == DeviceTypeIds.kIllumioManagement ? kIllumioAllowRulebase : kGuardicoreAllowRulebase;

            public ImportControl? PendingImport { get; set; }

            /// <summary>The version of the rule before the import, null for an added rule.</summary>
            public StoredRule? PreviousVersion { get; init; }

            /// <summary>The mappings that are active before the run.</summary>
            public List<RuleOwner> ActiveMappings { get; } = [];

            public List<(long RuleId, int OwnerId)> RemovedPairs { get; } = [];

            public List<(long RuleId, int OwnerId)> MappedPairs { get; } = [];

            public List<(long RuleId, string AppId)> LabelledRules =>
                [.. labels.AddedRuleLabels.Select(label => (label.ruleId, labels.LabelIdsByAppId.Single(appLabel => appLabel.Value == label.labelId).Key))];

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                object? answer = ReadRules(query) ?? ReadOwners(query, variables) ?? AnswerRunControl(query) ?? WriteMappings(query, variables);
                return answer != null
                    ? (QueryResponseType)answer
                    : await labels.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            }

            private object? ReadRules(string query)
            {
                if (query == RuleQueries.getRulesForOwnerMappingNameField)
                {
                    List<Rule> rules = [.. storedRules.Where(rule => IsReturnedByFullRun(query, rule)).Select(rule => SelectedRule(query, rule))];
                    return rules;
                }
                if (query == RuleQueries.getRulesForRuleOwnerNameField)
                {
                    return storedRules.ConvertAll(rule => SelectedRule(query, rule));
                }
                if (query == RuleQueries.getChangedRulesForRuleOwnerMappingNameField)
                {
                    return storedRules.ConvertAll(rule => ChangeOf(query, rule));
                }
                if (query == RuleQueries.countActiveRulesForOwnerMapping)
                {
                    return new AggregateCount { Aggregate = new Aggregate { Count = storedRules.Count } };
                }
                return query == DeviceQueries.getUsedMgmDeviceTypes ? UsedManagements() : null;
            }

            /// <summary>The change of a rule; each version has only the fields its own block of the query selects.</summary>
            private RuleChange ChangeOf(string query, StoredRule rule)
            {
                int newVersionStart = query.IndexOf(kNewVersionBlock, StringComparison.Ordinal);
                Assert.That(newVersionStart, Is.Positive, "the query selects no new version of the rules");
                return new RuleChange
                {
                    ChangeAction = PreviousVersion == null ? ChangelogActionType.INSERT : ChangelogActionType.CHANGE,
                    OldRule = PreviousVersion == null ? null : SelectedRule(query[..newVersionStart], PreviousVersion),
                    NewRule = SelectedRule(query[newVersionStart..], rule)
                };
            }

            private List<Management> UsedManagements() =>
                [.. storedRules.DistinctBy(rule => rule.ManagementId)
                    .Select(rule => new Management { Id = rule.ManagementId, DeviceType = new DeviceType { Id = rule.DeviceTypeId } })];

            private object? ReadOwners(string query, object? variables)
            {
                if (query == OwnerQueries.getRuleOwnerToRemoveByRule)
                {
                    List<long> ruleIds = (List<long>)AppLabelTestApiConnection.Value(variables, "ruleIds")!;
                    return ActiveMappings.FindAll(mapping => ruleIds.Contains(mapping.RuleId));
                }
                if (query == ModellingQueries.getOwnersForRuleOwnerNameField || query == ModellingQueries.getOwnersForRuleOwnerNameFieldFilteredByOwner)
                {
                    return new List<ModellingConnection> { new() { Id = kConnectionId, AppId = kOwnerId } };
                }
                if (query == OwnerQueries.getChangedOwnersForRuleOwnerMappingNameField)
                {
                    return new List<OwnerChange> { new() { ChangeAction = ChangelogActionType.INSERT, NewOwner = new FwoOwner { Id = kOwnerId } } };
                }
                return query == OwnerQueries.getRuleOwnerToRemoveByOwner ? new List<RuleOwner>() : null;
            }

            private object? AnswerRunControl(string query)
            {
                if (query == ImportQueries.getPendingRuleOwnerImports)
                {
                    List<ImportControl> pendingImports = PendingImport == null ? [] : [PendingImport];
                    return pendingImports;
                }
                if (query == ImportQueries.addImportForRuleOwner)
                {
                    return new InsertImportControl { Returning = [new ImportControl { ControlId = kImportControlId }] };
                }
                if (query == ImportQueries.updateImportControlForRuleOwnerInc || query == ImportQueries.updateImportControlForRuleOwnerFull)
                {
                    return new ImportControl();
                }
                if (query == OwnerQueries.setAllActiveRuleOwnersRemoved)
                {
                    return new UpdateRuleOwner();
                }
                if (query == ConfigQueries.getConfigItemByKey)
                {
                    return new List<ConfigItem>();
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return new List<Alert>();
                }
                if (query == MonitorQueries.addLogEntry || query == MonitorQueries.addAlert)
                {
                    return new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] };
                }
                return query == ConfigQueries.upsertConfigItem ? new object() : null;
            }

            private RuleOwnerMutationWrapper? WriteMappings(string query, object? variables)
            {
                if (query == OwnerQueries.setAffectedRuleOwnersRemoved)
                {
                    foreach (object mapping in (System.Collections.IEnumerable)AppLabelTestApiConnection.Value(variables, "objects")!)
                    {
                        RemovedPairs.Add(((long)EqualsValue(mapping, "rule_id"), (int)EqualsValue(mapping, "owner_id")));
                    }
                    return new RuleOwnerMutationWrapper();
                }
                if (query != OwnerQueries.insertRuleOwners)
                {
                    return null;
                }
                foreach (RuleOwner mapping in (List<RuleOwner>)AppLabelTestApiConnection.Value(variables, "objects")!)
                {
                    MappedPairs.Add((mapping.RuleId, mapping.OwnerId));
                    labels.ActiveRuleOwnerApps.Add(new RuleOwnerApp
                    {
                        RuleId = mapping.RuleId,
                        Owner = new RuleOwnerAppOwner { Id = mapping.OwnerId, AppIdExternal = kAppId }
                    });
                }
                return new RuleOwnerMutationWrapper();
            }

            /// <summary>The value a field of a mutation filter has to equal.</summary>
            private static object EqualsValue(object filter, string field) =>
                AppLabelTestApiConnection.Value(AppLabelTestApiConnection.Value(filter, field), "_eq")!;

            /// <summary>Whether the rule passes the filter of the full run: it has a name or, if the query asks for it, a comment.</summary>
            private static bool IsReturnedByFullRun(string query, StoredRule rule)
            {
                bool acceptsComment = Compact(query).Contains(kNameOrCommentFilter, StringComparison.Ordinal);
                return rule.Name != null || (acceptsComment && rule.Comment != null);
            }

            private static Rule SelectedRule(string query, StoredRule rule)
            {
                return new Rule
                {
                    Id = rule.RuleId,
                    Name = Selects(query, "rule_name") ? rule.Name : "",
                    Comment = Selects(query, "rule_comment") ? rule.Comment : "",
                    MgmtId = Selects(query, "mgm_id") ? rule.ManagementId : 0,
                    Rulebase = new Rulebase { Name = SelectsRulebaseName(query) ? rule.RulebaseName : "" },
                    Metadata = new RuleMetadata { Id = rule.RuleId + 1000 }
                };
            }

            /// <summary>Whether a query selects the name of the rulebase of the rule.</summary>
            private static bool SelectsRulebaseName(string query) => Compact(query).Contains("rulebase{name}", StringComparison.Ordinal);

            /// <summary>The query without whitespace and commas, so that its formatting does not matter.</summary>
            private static string Compact(string query) => string.Concat(query.Where(character => !char.IsWhiteSpace(character) && character != ','));

            /// <summary>Whether a query selects a field; a field of a filter is followed by a colon.</summary>
            private static bool Selects(string query, string field) => Regex.IsMatch(query, $@"\b{field}\b(?!\s*:)");
        }
    }
}
