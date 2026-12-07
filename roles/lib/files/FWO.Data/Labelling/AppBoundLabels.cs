namespace FWO.Data.Labelling
{
    /// <summary>
    /// Whether labels restrict a rule or connection side to the hosts of an app. Labels such as "OS: Windows" match the
    /// hosts of all apps, so a connection with labels on both sides could open flows between all of them. A label group
    /// (labels ANDed) is restricted to an app if it contains the App label (the key configured in appLabelKey), which only
    /// the owners of the app may assign, or the label of an app role or app zone, which FWO assigns to the servers of one
    /// app only.
    /// </summary>
    public static class AppBoundLabels
    {
        /// <summary>
        /// True if an AND-group of labels is restricted to the hosts of an app: one of its labels has the App label key or
        /// the key of app roles or app zones. Keys are compared exactly, as FWO writes them.
        /// </summary>
        /// <param name="labelKeys">Keys of the labels of the group.</param>
        /// <param name="appLabelKey">Configured key of the App labels (appLabelKey); empty if App labels are not used.</param>
        public static bool IsAppBoundGroup(IEnumerable<string> labelKeys, string? appLabelKey)
        {
            ArgumentNullException.ThrowIfNull(labelKeys);
            string appKey = appLabelKey?.Trim() ?? "";
            return labelKeys.Any(key => IsAppBoundKey(key.Trim(), appKey));
        }

        /// <summary>
        /// True if an AND-group of labels is restricted to the hosts of the given app in the standard label modelling mode
        /// (see <see cref="LabelModellingMode.Standard"/>): it contains the App label of the app, or no label a user assigns,
        /// i.e. only labels of app roles, app zones and network areas, which stand for these objects (e.g. an app role written
        /// as "AppRole: AR4711-001"). Without App label key or app, a group with an assigned label is never restricted.
        /// </summary>
        /// <param name="labelNames">Names "key: value" of the labels of the group.</param>
        /// <param name="appLabel">The App label settings and the app.</param>
        public static bool IsGroupOfApp(IEnumerable<string> labelNames, AppLabelOfApp appLabel)
        {
            ArgumentNullException.ThrowIfNull(labelNames);
            ArgumentNullException.ThrowIfNull(appLabel);
            List<DynamicIpLabel?> labels = [.. labelNames.Select(DynamicIpLabel.FromName)];
            bool hasAssignedLabel = labels.Exists(label => label == null || !IsObjectKey(label.Key));
            return !hasAssignedLabel || labels.Exists(label => label != null && appLabel.IsAppLabel(label));
        }

        /// <summary>True if the key is one FWO writes for a modelled object: AppRole, AppZone or NetworkArea.</summary>
        private static bool IsObjectKey(string key) =>
            string.Equals(key, DynamicIpLabel.kAppRoleKey, StringComparison.Ordinal)
            || string.Equals(key, DynamicIpLabel.kAppZoneKey, StringComparison.Ordinal)
            || string.Equals(key, DynamicIpLabel.kNetworkAreaKey, StringComparison.Ordinal);

        private static bool IsAppBoundKey(string key, string appKey)
        {
            bool isAppKey = appKey.Length > 0 && string.Equals(key, appKey, StringComparison.Ordinal);
            return isAppKey || string.Equals(key, DynamicIpLabel.kAppRoleKey, StringComparison.Ordinal)
                || string.Equals(key, DynamicIpLabel.kAppZoneKey, StringComparison.Ordinal);
        }
    }
}
