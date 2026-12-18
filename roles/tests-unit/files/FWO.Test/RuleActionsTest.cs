using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class RuleActionsTest
    {
        [TestCase(RuleActions.Accept)]
        [TestCase("inform")]
        [TestCase("ask")]
        [TestCase("client auth")]
        [TestCase("permit")]
        [TestCase("user auth")]
        public void PermittingActionsAreRecognized(string action)
        {
            Assert.That(RuleActions.IsPermittingAction(action), Is.True);
        }

        [TestCase(RuleActions.Drop)]
        [TestCase(RuleActions.Deny)]
        [TestCase(RuleActions.Reject)]
        [TestCase(RuleActions.InnerLayer)]
        [TestCase("")]
        [TestCase(null)]
        public void ActionsThatDoNotLetTrafficPassAreNotPermitting(string? action)
        {
            Assert.That(RuleActions.IsPermittingAction(action), Is.False);
        }
    }
}
