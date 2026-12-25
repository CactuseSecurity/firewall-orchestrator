using System.Collections.ObjectModel;
using FWO.Config.Api;
using FWO.Data.Middleware;

namespace FWO.Ui.Pages.Settings
{
    /// <summary>Texts of the danger zone that removes FWO's objects from a test management.</summary>
    public static class TestManagementResetDisplay
    {
        private static readonly ReadOnlyDictionary<string, string> kKindTextKeys = new Dictionary<string, string>
        {
            { TestResetObjectKinds.kRule, "rule" },
            { TestResetObjectKinds.kRuleSet, "rule_set" },
            { TestResetObjectKinds.kIpList, "ip_list" },
            { TestResetObjectKinds.kWorkloadLabel, "workload_labels" }
        }.AsReadOnly();

        /// <summary>The localized name of the kind of an object; the kind itself if it is unknown.</summary>
        public static string KindName(string kind, UserConfig userConfig) =>
            kKindTextKeys.TryGetValue(kind, out string? key) ? userConfig.GetText(key) : kind;

        /// <summary>
        /// The summary of a preview: the number of objects per kind, and a note if the preview was cut at the most objects
        /// one removal deletes.
        /// </summary>
        public static string PreviewSummary(List<TestResetObject> objects, bool truncated, UserConfig userConfig)
        {
            ArgumentNullException.ThrowIfNull(objects);
            ArgumentNullException.ThrowIfNull(userConfig);
            string counts = string.Format(userConfig.GetText("U5125"), Count(objects, TestResetObjectKinds.kRule), Count(objects, TestResetObjectKinds.kRuleSet),
                Count(objects, TestResetObjectKinds.kIpList), Count(objects, TestResetObjectKinds.kWorkloadLabel));
            return truncated ? $"{counts} {string.Format(userConfig.GetText("U5126"), TestManagementResetLimits.kMaxResetObjects)}" : counts;
        }

        /// <summary>The summary of a removal: deleted, failed and skipped objects, and the message of the management.</summary>
        public static string ResultSummary(TestManagementResetResult result, UserConfig userConfig)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(userConfig);
            return $"{string.Format(userConfig.GetText("U5127"), result.Deleted.Count, result.Failed.Count, result.Skipped)} {result.Message}";
        }

        private static int Count(List<TestResetObject> objects, string kind) => objects.Count(item => item.Kind == kind);
    }
}
