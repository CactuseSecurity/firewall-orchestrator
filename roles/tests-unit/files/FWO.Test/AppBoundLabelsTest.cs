using FWO.Data.Labelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards which label groups restrict a side to the hosts of an app: the App label of the configured key, app roles and
    /// app zones; other labels such as "OS: Windows" match the hosts of all apps.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class AppBoundLabelsTest
    {
        private static readonly List<string> kAppAndRole = ["Role", "App"];
        private static readonly List<string> kOsAndStage = ["OS", "Stage"];
        private static readonly List<string> kAppRole = ["AppRole"];
        private static readonly List<string> kAppZone = [" AppZone "];
        private static readonly List<string> kNetworkArea = ["NetworkArea"];
        private static readonly List<string> kLowerCaseApp = ["app"];
        private static readonly List<string> kNoLabels = [];

        [Test]
        public void IsAppBoundGroup_NeedsAnAppAppRoleOrAppZoneLabel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppBoundLabels.IsAppBoundGroup(kAppAndRole, "App"), Is.True);
                Assert.That(AppBoundLabels.IsAppBoundGroup(kAppAndRole, " App "), Is.True, "the configured key is trimmed");
                Assert.That(AppBoundLabels.IsAppBoundGroup(kOsAndStage, "App"), Is.False);
                Assert.That(AppBoundLabels.IsAppBoundGroup(kAppRole, "App"), Is.True);
                Assert.That(AppBoundLabels.IsAppBoundGroup(kAppZone, null), Is.True);
                Assert.That(AppBoundLabels.IsAppBoundGroup(kNetworkArea, "App"), Is.False);
                Assert.That(AppBoundLabels.IsAppBoundGroup(kLowerCaseApp, "App"), Is.False, "keys compare exactly");
                Assert.That(AppBoundLabels.IsAppBoundGroup(kAppAndRole, ""), Is.False, "no App label key configured");
                Assert.That(AppBoundLabels.IsAppBoundGroup(kNoLabels, "App"), Is.False);
            });
        }

        [Test]
        public void IsAppBoundGroup_RejectsNull()
        {
            Assert.Throws<ArgumentNullException>(() => AppBoundLabels.IsAppBoundGroup(null!, "App"));
        }
    }
}
