namespace FWO.Data
{
    /// <summary>
    /// The version-agnostic violations of a rule are joined by the rule uid only, so a rule also gets the violations
    /// of rules with the same uid in other managements. Keeps the violations of the rule's own management.
    /// </summary>
    public static class ComplianceViolationScope
    {
        /// <summary>
        /// Removes from every rule the violations that belong to another management than the rule. Rules of a
        /// management without known uid keep their violations, as they cannot be told apart.
        /// </summary>
        /// <param name="rules">Rules with the violations loaded from the database.</param>
        /// <param name="managements">Managements of the rules, with their uids.</param>
        public static void KeepViolationsOfOwnManagement(IEnumerable<Rule> rules, IEnumerable<Management>? managements)
        {
            Dictionary<int, string> managementUids = [];
            foreach (Management management in managements ?? [])
            {
                if (!string.IsNullOrEmpty(management.Uid))
                {
                    managementUids[management.Id] = management.Uid;
                }
            }
            foreach (Rule rule in rules)
            {
                if (rule.Violations.Count > 0 && managementUids.TryGetValue(rule.MgmtId, out string? managementUid))
                {
                    rule.Violations = [.. rule.Violations.Where(violation => violation.MgmtUid == managementUid)];
                }
            }
        }
    }
}
