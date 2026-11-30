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

        private static bool IsAppBoundKey(string key, string appKey)
        {
            bool isAppKey = appKey.Length > 0 && string.Equals(key, appKey, StringComparison.Ordinal);
            return isAppKey || string.Equals(key, DynamicIpLabel.kAppRoleKey, StringComparison.Ordinal)
                || string.Equals(key, DynamicIpLabel.kAppZoneKey, StringComparison.Ordinal);
        }
    }
}
