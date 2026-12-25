using FWO.Basics;

namespace FWO.Data.Labelling
{
    /// <summary>
    /// An asset of a firewall that segments by labels, e.g. a Guardicore asset (agent) or an Illumio workload, with its addresses.
    /// </summary>
    /// <param name="Id">Id of the asset on the firewall.</param>
    /// <param name="Name">Name of the asset.</param>
    /// <param name="Addresses">Addresses of the asset.</param>
    public sealed record LabelAsset(string Id, string Name, List<IpInterval> Addresses);

    /// <summary>
    /// FWO maintains the App label of an app on firewalls that segment by labels (Guardicore, Illumio): it assigns the label to the
    /// assets of the app servers of the app, i.e. to the assets with an address among those of its app servers. The variance
    /// analysis requests the label with the assets of the import, the firewall writer assigns it to the assets it reads from
    /// the firewall; both match them by <see cref="OfApp"/>.
    /// </summary>
    public static class AppLabelAssets
    {
        /// <summary>Prefix of the uid of the network object group the import makes of an asset, followed by the asset id.</summary>
        public const string kAssetUidPrefix = "asset:";

        /// <summary>Prefix of the uid of the network object group the import makes of an Illumio workload, followed by its id.</summary>
        public const string kWorkloadUidPrefix = "workload:";

        /// <summary>Object type (additional info <c>GrpType</c>) of the group task that writes the App label of an app.</summary>
        public const string kGroupType = "AppLabel";

        /// <summary>True if one of the addresses of the asset lies within the addresses of the app servers.</summary>
        /// <param name="asset">The asset.</param>
        /// <param name="appServerAddresses">The addresses of the app servers of the app.</param>
        public static bool IsOfApp(LabelAsset asset, IpAddressSet appServerAddresses)
        {
            ArgumentNullException.ThrowIfNull(asset);
            ArgumentNullException.ThrowIfNull(appServerAddresses);
            return asset.Addresses.Exists(appServerAddresses.Contains);
        }

        /// <summary>The assets of the app servers of an app, ordered by id, see <see cref="IsOfApp"/>.</summary>
        /// <param name="assets">All assets of the firewall.</param>
        /// <param name="appServerAddresses">The addresses of the app servers of the app.</param>
        public static List<LabelAsset> OfApp(IEnumerable<LabelAsset> assets, IpAddressSet appServerAddresses)
        {
            ArgumentNullException.ThrowIfNull(assets);
            return [.. assets.Where(asset => IsOfApp(asset, appServerAddresses)).OrderBy(asset => asset.Id, StringComparer.Ordinal)];
        }

        /// <summary>
        /// The id of the asset (Guardicore) or workload (Illumio) a network object group of the import stands for; null for
        /// other groups.
        /// </summary>
        /// <param name="uid">Uid of the network object group.</param>
        public static string? AssetIdOfUid(string? uid)
        {
            if (uid == null)
            {
                return null;
            }
            string? prefix = null;
            if (uid.StartsWith(kAssetUidPrefix, StringComparison.Ordinal))
            {
                prefix = kAssetUidPrefix;
            }
            else if (uid.StartsWith(kWorkloadUidPrefix, StringComparison.Ordinal))
            {
                prefix = kWorkloadUidPrefix;
            }
            string assetId = prefix == null ? "" : uid[prefix.Length..];
            return assetId.Length > 0 ? assetId : null;
        }
    }
}
