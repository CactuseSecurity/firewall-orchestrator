using FWO.Config.Api;
using FWO.Data.Middleware;

namespace FWO.Ui.Pages.NetworkModelling
{
    /// <summary>The text shown after an isolation of an app: one line per management.</summary>
    public static class AppIsolationDisplay
    {
        /// <summary>
        /// The result per management ("Illumio: 3 workload(s) changed, 1 already in the mode, 0 refused."), followed by the
        /// message of a failed management; the text for no management if the list is empty. The text is plain, the caller
        /// renders it as text.
        /// </summary>
        public static string Summary(List<AppIsolationResult> results, UserConfig userConfig)
        {
            ArgumentNullException.ThrowIfNull(results);
            ArgumentNullException.ThrowIfNull(userConfig);
            if (results.Count == 0)
            {
                return userConfig.GetText("U9054");
            }
            return string.Join(" ", results.Select(result =>
                string.Format(userConfig.GetText("U9053"), result.ManagementName, result.Changed, result.Unchanged, result.Failed)
                + (result.Success ? "" : $" {result.Message}")));
        }

        /// <summary>Whether the app is in the requested mode on every management; false for no management.</summary>
        public static bool AllSucceeded(List<AppIsolationResult> results) => results.Count > 0 && results.TrueForAll(result => result.Success);
    }
}
