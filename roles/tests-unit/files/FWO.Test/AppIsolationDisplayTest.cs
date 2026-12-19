using FWO.Data.Middleware;
using FWO.Ui.Pages.NetworkModelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>Guards the text shown after an isolation of an app.</summary>
    [TestFixture]
    [Parallelizable]
    internal class AppIsolationDisplayTest
    {
        /// <summary>The texts of the isolation result, without touching the shared texts of other tests.</summary>
        private sealed class IsolationTexts : SimulatedUserConfig
        {
            public override string GetText(string key) => key switch
            {
                "U9053" => "{0}: {1} changed, {2} unchanged, {3} refused.",
                "U9054" => "No management.",
                _ => base.GetText(key)
            };
        }

        private static IsolationTexts UserConfig() => new();

        [Test]
        public void Summary_NamesEachManagementAndTheReasonOfAFailure()
        {
            List<AppIsolationResult> results =
            [
                new(1, "PCE A", true, 3, 1, 0, "ok"),
                new(2, "PCE B", false, 0, 0, 2, "The PCE refused 2: srv-1, srv-2.")
            ];

            string summary = AppIsolationDisplay.Summary(results, UserConfig());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(summary, Is.EqualTo("PCE A: 3 changed, 1 unchanged, 0 refused. PCE B: 0 changed, 0 unchanged, 2 refused. The PCE refused 2: srv-1, srv-2."));
                Assert.That(AppIsolationDisplay.AllSucceeded(results), Is.False);
                Assert.That(AppIsolationDisplay.AllSucceeded([results[0]]), Is.True);
            }
        }

        [Test]
        public void NoManagement_IsSaidAndNoSuccess()
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(AppIsolationDisplay.Summary([], UserConfig()), Is.EqualTo("No management."));
                Assert.That(AppIsolationDisplay.AllSucceeded([]), Is.False);
            }
        }
    }
}
