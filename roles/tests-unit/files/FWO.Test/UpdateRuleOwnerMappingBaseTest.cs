using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services;
using FWO.Services.EventMediator.Events;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Takeover of the rule changes of an import into the rules to map and the rules to remove. The API delivers no
    /// old version for an inserted rule and no new version for a deleted rule.
    /// </summary>
    [TestFixture]
    internal class UpdateRuleOwnerMappingBaseTest
    {
        [Test]
        public void ProcessRuleChanges_SkipsTheMissingRuleVersion()
        {
            Rule inserted = new() { Id = 1 };
            Rule deleted = new() { Id = 2 };
            Rule changedOld = new() { Id = 3 };
            Rule changedNew = new() { Id = 4 };
            Rule incompleteOld = new() { Id = 5 };
            List<RuleChange> changes =
            [
                new() { ChangeAction = ChangelogActionType.INSERT, OldRule = null, NewRule = inserted },
                new() { ChangeAction = ChangelogActionType.DELETE, OldRule = deleted, NewRule = null },
                new() { ChangeAction = ChangelogActionType.CHANGE, OldRule = changedOld, NewRule = changedNew },
                // inconsistent data must not put a null rule into the lists
                new() { ChangeAction = ChangelogActionType.CHANGE, OldRule = incompleteOld, NewRule = null },
                new() { ChangeAction = ChangelogActionType.REACTIVATE, OldRule = null, NewRule = null }
            ];
            List<Rule> rulesToMap = [];
            List<Rule> rulesToRemove = [];

            bool changesFound = RuleChangeProbe.Process(changes, rulesToMap, rulesToRemove);

            Assert.Multiple(() =>
            {
                Assert.That(changesFound, Is.True);
                Assert.That(rulesToMap, Is.EqualTo(new List<Rule> { inserted, changedNew }));
                Assert.That(rulesToRemove, Is.EqualTo(new List<Rule> { deleted, changedOld, incompleteOld }));
            });
        }

        /// <summary>
        /// Gives the test access to the rule change takeover of the base class.
        /// </summary>
        private sealed class RuleChangeProbe(ApiConnection apiConnection, GlobalConfig globalConfig)
            : UpdateRuleOwnerMappingBase(apiConnection, globalConfig)
        {
            public override OwnerMappingSourceStm Source => OwnerMappingSourceStm.Disabled;

            public override Task<bool> RunAsync(UpdateRuleOwnerMappingEventArgs? eventArgs = null, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(false);
            }

            public static bool Process(List<RuleChange> changes, List<Rule> rulesToMap, List<Rule> rulesToRemove)
            {
                return ProcessRuleChanges(changes, rulesToMap, rulesToRemove);
            }
        }
    }
}
