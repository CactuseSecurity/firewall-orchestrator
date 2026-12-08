using FWO.Data.Labelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The rules for labels as source and destination by the label modelling mode, shared by the modelling save check, the
    /// variance analysis and the firewall write.
    /// </summary>
    [TestFixture]
    internal class ConnectionLabelRulesTest
    {
        private static readonly AppLabelOfApp kOwnApp = new("App", null, "APP-1001");
        private static readonly List<string> kOwnWebServers = ["App: APP-1001", "Role: Web"];
        private static readonly List<string> kWindows = ["OS: Windows"];

        [Test]
        public void IsGroupOfApp_NeedsTheAppLabelOfTheAppForAssignedLabelsOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppBoundLabels.IsGroupOfApp(kOwnWebServers, kOwnApp), Is.True);
                Assert.That(AppBoundLabels.IsGroupOfApp(kWindows, kOwnApp), Is.False);
                Assert.That(AppBoundLabels.IsGroupOfApp(["App: APP-2002", "Role: Web"], kOwnApp), Is.False, "another app");
                Assert.That(AppBoundLabels.IsGroupOfApp(["AppRole: AR1001-001"], kOwnApp), Is.True, "an app role written as label");
                Assert.That(AppBoundLabels.IsGroupOfApp(["AppZone: AZ1001", "NetworkArea: NA10"], kOwnApp), Is.True);
                Assert.That(AppBoundLabels.IsGroupOfApp(["no separator"], kOwnApp), Is.False, "an unreadable name counts as assigned label");
                Assert.That(AppBoundLabels.IsGroupOfApp(kOwnWebServers, new AppLabelOfApp(" ", null, "APP-1001")), Is.False, "no App label key");
                Assert.That(AppBoundLabels.IsGroupOfApp(kOwnWebServers, new AppLabelOfApp("App", null, null)), Is.False, "no app");
            });
        }

        [Test]
        public void Fits_ChecksBothOwnSidesInTheStandardModeAndOneSideInTheAppBoundSideMode()
        {
            LabelledSide ownApp = new(false, false, false, [kOwnWebServers]);
            LabelledSide windows = new(false, false, false, [kWindows]);
            LabelledSide windowsFromInterface = windows with { FromInterface = true };
            LabelledSide areaWithOwnApp = ownApp with { HasAreasOrOtherGroups = true };
            LabelledSide empty = new(false, false, false, []);

            Assert.Multiple(() =>
            {
                Assert.That(ConnectionLabelRules.Fits(ownApp, ownApp, LabelModellingMode.Standard, kOwnApp), Is.True);
                Assert.That(ConnectionLabelRules.Fits(ownApp, windows, LabelModellingMode.Standard, kOwnApp), Is.False);
                Assert.That(ConnectionLabelRules.Fits(ownApp, windowsFromInterface, LabelModellingMode.Standard, kOwnApp), Is.True);
                Assert.That(ConnectionLabelRules.Fits(areaWithOwnApp, empty, LabelModellingMode.Standard, kOwnApp), Is.True, "areas do not matter in the standard mode");
                Assert.That(ConnectionLabelRules.Fits(ownApp, windows, LabelModellingMode.AppBoundSide, kOwnApp), Is.True);
                Assert.That(ConnectionLabelRules.Fits(windows, windows, LabelModellingMode.AppBoundSide, kOwnApp), Is.False);
                Assert.That(ConnectionLabelRules.Fits(areaWithOwnApp, windows, LabelModellingMode.AppBoundSide, kOwnApp), Is.False);
                Assert.That(ConnectionLabelRules.Fits(empty, empty, LabelModellingMode.Standard, kOwnApp), Is.True);
            });
        }
    }
}
