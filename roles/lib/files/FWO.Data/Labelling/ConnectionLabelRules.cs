namespace FWO.Data.Labelling
{
    /// <summary>
    /// What a side of a connection or interface holds, as far as the rules for labels need it.
    /// </summary>
    /// <param name="HasAppObjects">True if the side holds app servers or app roles, which are restricted to their app.</param>
    /// <param name="HasAreasOrOtherGroups">True if the side holds network areas or other groups.</param>
    /// <param name="FromInterface">True if the side is taken over from a used interface and belongs to the app of the interface.</param>
    /// <param name="LabelGroups">The AND-groups of the labels of the side, each by the names "key: value" of its labels.</param>
    public sealed record LabelledSide(bool HasAppObjects, bool HasAreasOrOtherGroups, bool FromInterface, List<List<string>> LabelGroups);

    /// <summary>
    /// The rules for labels as source and destination of a connection or interface by the label modelling mode (see
    /// <see cref="LabelModellingMode"/>), so that an app owner cannot open flows between the hosts of all apps, e.g.
    /// "OS: Windows" to "OS: Windows". Modelling checks them when a connection is saved and the variance analysis flags
    /// saved connections that do not fit (any more, e.g. after the mode was changed). Common services are not checked.
    /// </summary>
    public static class ConnectionLabelRules
    {
        /// <summary>
        /// True if the labels of the connection fit the mode: without labels always; in the standard mode if each label
        /// group of the own sides contains the App label of the app of the connection; in the app-bound side mode if one
        /// side is restricted to an app.
        /// </summary>
        /// <param name="source">The source side.</param>
        /// <param name="destination">The destination side.</param>
        /// <param name="mode">The configured label modelling mode.</param>
        /// <param name="appLabel">The App label settings and the app of the connection.</param>
        public static bool Fits(LabelledSide source, LabelledSide destination, LabelModellingMode mode, AppLabelOfApp appLabel)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(destination);
            ArgumentNullException.ThrowIfNull(appLabel);
            if (source.LabelGroups.Count == 0 && destination.LabelGroups.Count == 0)
            {
                return true;
            }
            if (mode == LabelModellingMode.Standard)
            {
                return IsOwnSideOfApp(source, appLabel) && IsOwnSideOfApp(destination, appLabel);
            }
            return IsSideAppBound(source, appLabel.AppLabelKey) || IsSideAppBound(destination, appLabel.AppLabelKey);
        }

        /// <summary>
        /// Standard mode: each label group of the side contains the App label of the app. A side taken over from an
        /// interface belongs to the app of the interface and was checked when the interface was saved.
        /// </summary>
        private static bool IsOwnSideOfApp(LabelledSide side, AppLabelOfApp appLabel) =>
            side.FromInterface || side.LabelGroups.TrueForAll(group => AppBoundLabels.IsGroupOfApp(group, appLabel));

        /// <summary>
        /// App-bound side mode: the side has content, holds no network areas and other groups, and each of its label groups
        /// contains an App label or the label of an app role or app zone (see <see cref="AppBoundLabels.IsAppBoundGroup"/>).
        /// </summary>
        private static bool IsSideAppBound(LabelledSide side, string? appLabelKey)
        {
            bool labelsAppBound = side.LabelGroups.TrueForAll(group => AppBoundLabels.IsAppBoundGroup(group.Select(LabelKey), appLabelKey));
            return (side.HasAppObjects || side.LabelGroups.Count > 0) && !side.HasAreasOrOtherGroups && labelsAppBound;
        }

        private static string LabelKey(string labelName) => DynamicIpLabel.FromName(labelName)?.Key ?? "";
    }
}
