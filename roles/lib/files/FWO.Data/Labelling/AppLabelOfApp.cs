namespace FWO.Data.Labelling
{
    /// <summary>
    /// The App label of one app: the configured App label key (appLabelKey) with a value that stands for the external app id
    /// of the app by the configured value format (appLabelValueFormat, see <see cref="LabelValueFormat.Matches"/>), so that a
    /// renamed app keeps its App label.
    /// </summary>
    /// <param name="AppLabelKey">Configured key of the App labels; empty if App labels are not used.</param>
    /// <param name="AppLabelValueFormat">Configured format of the App label values; empty for the default.</param>
    /// <param name="ExtAppId">External app id of the app; empty if the app has none.</param>
    public sealed record AppLabelOfApp(string? AppLabelKey, string? AppLabelValueFormat, string? ExtAppId)
    {
        /// <summary>True if the label is the App label of the app.</summary>
        /// <param name="label">A label.</param>
        public bool IsAppLabel(DynamicIpLabel label)
        {
            ArgumentNullException.ThrowIfNull(label);
            string appKey = AppLabelKey?.Trim() ?? "";
            return appKey.Length > 0 && string.Equals(label.Key.Trim(), appKey, StringComparison.Ordinal)
                && new LabelValueFormat(AppLabelValueFormat).Matches(label.Value, ExtAppId);
        }

        /// <summary>True if a label of this key and value is the App label of the app.</summary>
        /// <param name="key">Key of the label.</param>
        /// <param name="value">Value of the label.</param>
        public bool IsAppLabel(string key, string value) => IsAppLabel(new DynamicIpLabel(key, value));
    }
}
