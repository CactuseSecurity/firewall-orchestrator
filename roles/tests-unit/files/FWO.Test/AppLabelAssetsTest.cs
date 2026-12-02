using FWO.Basics;
using FWO.Data.Labelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The assets of the app servers of an app, to which FWO assigns its App label, and the assets the import shows as
    /// groups "asset:&lt;id&gt;".
    /// </summary>
    [TestFixture]
    internal class AppLabelAssetsTest
    {
        [Test]
        public void OfApp_AreTheAssetsWithAnAddressAmongTheAppServers()
        {
            IpAddressSet.TryParseInterval("10.0.0.0", "10.0.0.17", out IpInterval range);
            IpAddressSet.TryParseInterval("10.0.0.5", out IpInterval inRange);
            IpAddressSet.TryParseInterval("10.0.0.0/24", out IpInterval wider);
            LabelAsset host = new("b", "host", [inRange]);
            LabelAsset network = new("a", "network", [wider]);
            LabelAsset none = new("c", "none", []);
            IpAddressSet appServers = IpAddressSet.Of([range]);

            Assert.Multiple(() =>
            {
                Assert.That(AppLabelAssets.OfApp([host, network, none], appServers), Is.EqualTo((List<LabelAsset>)[host]),
                    "an asset counts by an address within the app servers only");
                Assert.That(AppLabelAssets.IsOfApp(network, appServers), Is.False, "a network only partly within the app servers");
            });
        }

        [Test]
        public void AssetIdOfUid_IsTheIdAfterThePrefix()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppLabelAssets.AssetIdOfUid("asset:a-1"), Is.EqualTo("a-1"));
                Assert.That(AppLabelAssets.AssetIdOfUid("asset:"), Is.Null);
                Assert.That(AppLabelAssets.AssetIdOfUid("lab-1"), Is.Null);
                Assert.That(AppLabelAssets.AssetIdOfUid(null), Is.Null);
            });
        }
    }
}
