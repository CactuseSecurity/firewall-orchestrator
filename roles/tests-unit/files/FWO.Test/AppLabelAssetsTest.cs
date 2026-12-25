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
        private static IpInterval Interval(string notation, string? end = null)
        {
            Assert.That(IpAddressSet.TryParseInterval(notation, end, out IpInterval interval), Is.True, notation);
            return interval;
        }

        [Test]
        public void OfApp_AreTheAssetsWithAnAddressAmongTheAppServers()
        {
            IpInterval range = Interval("10.0.0.0", "10.0.0.17");
            IpInterval inRange = Interval("10.0.0.5");
            IpInterval wider = Interval("10.0.0.0/24");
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
                Assert.That(AppLabelAssets.AssetIdOfUid("workload:5d1c-9a"), Is.EqualTo("5d1c-9a"));
                Assert.That(AppLabelAssets.AssetIdOfUid("workload:"), Is.Null);
                Assert.That(AppLabelAssets.AssetIdOfUid("lab-1"), Is.Null);
                Assert.That(AppLabelAssets.AssetIdOfUid(null), Is.Null);
            });
        }
    }
}
