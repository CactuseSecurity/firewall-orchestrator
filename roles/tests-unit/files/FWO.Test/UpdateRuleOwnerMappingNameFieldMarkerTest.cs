using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.EventMediator.Events;
using FWO.Services.Labelling;
using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Where the name field mapping reads the marker of the modelled connection: managements that write labels
    /// (Guardicore, Illumio) keep it in the rule comment, as their rules are named by the ruleset, all others in the
    /// rule name. The runs go through the public entry point up to the App label of the rule, which only a mapped rule gets.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UpdateRuleOwnerMappingNameFieldMarkerTest
    {
        private const string kMarker = "FWOC";
        private const string kRuleSetName = "Billing (APP-20)";
        private const string kAppId = "APP-20";
        private const long kRuleId = 101;
        private const int kOwnerId = 20;
        private const int kConnectionId = 501;
        private const int kManagementId = 7;
        private const long kImportControlId = 88;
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

            await Run(api, MappingRun.RuleImport);

            Assert.That(api.MappedPairs, Is.Empty);
        }

        [Test]
        public async Task LabelManagementRule_IsNotMappedWithoutConfiguredMarker()
        {
            NameFieldMappingFake api = new(DeviceTypeIds.kGuardicoreManagement, kRuleSetName, "501");

            await Run(api, MappingRun.RuleImport, marker: "");

            Assert.That(api.MappedPairs, Is.Empty);
        }

        [Test]
        public async Task RuleOfOtherManagement_IsMappedByItsNameOnly([Values] MappingRun mappingRun)
        {
            NameFieldMappingFake markerInName = new(DeviceTypeIds.kCheckPointR8x, "FWOC501 allow", "FWOC502");
            NameFieldMappingFake markerInComment = new(DeviceTypeIds.kCheckPointR8x, "allow", "FWOC501");

            await Run(markerInName, mappingRun);
            await Run(markerInComment, mappingRun);

            Assert.Multiple(() =>
            {
                Assert.That(markerInName.MappedPairs, Is.EqualTo(new List<(long, int)> { (kRuleId, kOwnerId) }));
                Assert.That(markerInComment.MappedPairs, Is.Empty);
            });
        }

        private static async Task<bool> Run(NameFieldMappingFake api, MappingRun mappingRun, string marker = kMarker)
        {
            GlobalConfig globalConfig = new()
            {
                ModModelledMarker = marker,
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

        /// <summary>
        /// Simulated backend with one rule of one management and one modelled connection. It returns only the fields of the
        /// rule the query selects, so that a field missing in a query is missing in the mapping as well. The App label
        /// queries are answered by <see cref="AppLabelTestApiConnection"/> from the mappings the run inserted.
        /// </summary>
        private sealed class NameFieldMappingFake(int deviceTypeId, string? ruleName, string? ruleComment) : SimulatedApiConnection
        {
            private readonly AppLabelTestApiConnection labels = new();

            public ImportControl? PendingImport { get; set; }

            public List<(long RuleId, int OwnerId)> MappedPairs { get; } = [];

            public List<(long RuleId, string AppId)> LabelledRules =>
                [.. labels.AddedRuleLabels.Select(label => (label.ruleId, labels.LabelIdsByAppId.Single(appLabel => appLabel.Value == label.labelId).Key))];

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                object? answer = ReadRules(query) ?? ReadOwners(query) ?? AnswerRunControl(query) ?? InsertMappings(query, variables);
                return answer != null
                    ? (QueryResponseType)answer
                    : await labels.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            }

            private object? ReadRules(string query)
            {
                if (query == RuleQueries.getRulesForOwnerMappingNameField)
                {
                    List<Rule> rules = IsReturnedByFullRun(query) ? [SelectedRule(query)] : [];
                    return rules;
                }
                if (query == RuleQueries.getRulesForRuleOwnerNameField)
                {
                    return new List<Rule> { SelectedRule(query) };
                }
                if (query == RuleQueries.getChangedRulesForRuleOwnerMappingNameField)
                {
                    return new List<RuleChange> { new() { ChangeAction = ChangelogActionType.INSERT, NewRule = SelectedRule(query) } };
                }
                if (query == RuleQueries.countActiveRulesForOwnerMapping)
                {
                    return new AggregateCount { Aggregate = new Aggregate { Count = 1 } };
                }
                return query == DeviceQueries.getUsedMgmDeviceTypes
                    ? new List<Management> { new() { Id = kManagementId, DeviceType = new DeviceType { Id = deviceTypeId } } }
                    : null;
            }

            private static object? ReadOwners(string query)
            {
                if (query == ModellingQueries.getOwnersForRuleOwnerNameField || query == ModellingQueries.getOwnersForRuleOwnerNameFieldFilteredByOwner)
                {
                    return new List<ModellingConnection> { new() { Id = kConnectionId, AppId = kOwnerId } };
                }
                if (query == OwnerQueries.getChangedOwnersForRuleOwnerMappingNameField)
                {
                    return new List<OwnerChange> { new() { ChangeAction = ChangelogActionType.INSERT, NewOwner = new FwoOwner { Id = kOwnerId } } };
                }
                return query == OwnerQueries.getRuleOwnerToRemoveByRule || query == OwnerQueries.getRuleOwnerToRemoveByOwner ? new List<RuleOwner>() : null;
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

            private RuleOwnerMutationWrapper? InsertMappings(string query, object? variables)
            {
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

            /// <summary>Whether the rule passes the filter of the full run: it has a name or, if the query asks for it, a comment.</summary>
            private bool IsReturnedByFullRun(string query)
            {
                string compactQuery = string.Concat(query.Where(character => !char.IsWhiteSpace(character) && character != ','));
                bool acceptsComment = compactQuery.Contains(kNameOrCommentFilter, StringComparison.Ordinal);
                return ruleName != null || (acceptsComment && ruleComment != null);
            }

            private Rule SelectedRule(string query)
            {
                return new Rule
                {
                    Id = kRuleId,
                    Name = Selects(query, "rule_name") ? ruleName : "",
                    Comment = Selects(query, "rule_comment") ? ruleComment : "",
                    MgmtId = Selects(query, "mgm_id") ? kManagementId : 0,
                    Metadata = new RuleMetadata { Id = kRuleId + 1000 }
                };
            }

            /// <summary>Whether a query selects a field; a field of a filter is followed by a colon.</summary>
            private static bool Selects(string query, string field) => Regex.IsMatch(query, $@"\b{field}\b(?!\s*:)");
        }
    }
}
