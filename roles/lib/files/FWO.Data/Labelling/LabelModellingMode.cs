namespace FWO.Data.Labelling
{
    /// <summary>
    /// How labels may be used as source and destination of connections and interfaces (config entry labelModellingMode).
    /// Common services are exempt in both modes.
    /// </summary>
    public enum LabelModellingMode
    {
        /// <summary>
        /// Every AND-group of labels of the connection's own sides contains the App label of the app of the connection, so
        /// labels only narrow down the hosts of the own app. A side taken over from an interface belongs to the app of the
        /// interface and was checked when the interface was saved.
        /// </summary>
        Standard = 0,

        /// <summary>
        /// Labels may be used freely as long as one side is restricted to the hosts of an app: it holds no network areas or
        /// other groups, and each of its AND-groups contains an App label or the label of an app role or app zone.
        /// </summary>
        AppBoundSide = 1
    }
}
