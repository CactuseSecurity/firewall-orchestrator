using FWO.Basics;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class WorkflowStateIconsTest
    {
        [Test]
        public void Get_Done_ReturnsGreenCheck()
        {
            Assert.That(WorkflowStateIcons.Get(WfStateIconType.Done)?.CssClass, Is.EqualTo($"{Icons.Check} text-success"));
        }

        [TestCase(WfStateIconType.Rejected, "text-danger")]
        [TestCase(WfStateIconType.InProgress, "text-primary")]
        [TestCase(WfStateIconType.Trouble, "text-warning")]
        public void Get_ReturnsColorOfType(WfStateIconType iconType, string expectedColor)
        {
            Assert.That(WorkflowStateIcons.Get(iconType)?.ColorClass, Is.EqualTo(expectedColor));
        }

        [Test]
        public void Get_OnlyAutomaticHasNoIcon()
        {
            List<WfStateIconType> typesWithoutIcon = [.. Enum.GetValues<WfStateIconType>().Where(iconType => WorkflowStateIcons.Get(iconType) == null)];

            Assert.That(typesWithoutIcon, Is.EqualTo(new List<WfStateIconType> { WfStateIconType.Automatic }));
        }
    }
}
