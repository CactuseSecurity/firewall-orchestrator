using FWO.Data.Workflow;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests reading and writing the task selection of the auto-forward parameters.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class AutoPromoteTaskSelectionTest
    {
        [TestCase("")]
        [TestCase("12")]
        [TestCase("-1")]
        [TestCase("not json")]
        [TestCase("[1,2]")]
        [TestCase("{\"to_state_id\":12}")]
        [TestCase("{\"to_state_id\":12,\"task_selection\":\"unknown\"}")]
        [TestCase("{\"to_state_id\":12,\"task_selection\":1}")]
        [TestCase("{\"to_state_id\":12,\"task_selection\":\"5\"}")]
        [TestCase("{\"to_be_called\":\"PolicyCheck\",\"if_compliant_state\":3,\"if_not_compliant_state\":4}")]
        public void GetAutoPromoteTaskSelection_WithoutManualSelection_ReturnsAll(string externalParams)
        {
            Assert.That(WfStateAction.GetAutoPromoteTaskSelection(externalParams), Is.EqualTo(AutoPromoteTaskSelection.All));
        }

        [TestCase("{\"to_state_id\":12,\"task_selection\":\"Manual\"}")]
        [TestCase("{\"to_state_id\":12,\"task_selection\":\"manual\"}")]
        [TestCase("{\"to_state_id\":12,\"confirm_ui_message\":true,\"task_selection\":\"Manual\"}")]
        public void GetAutoPromoteTaskSelection_WithManualSelection_ReturnsManual(string externalParams)
        {
            Assert.That(WfStateAction.GetAutoPromoteTaskSelection(externalParams), Is.EqualTo(AutoPromoteTaskSelection.Manual));
        }

        [Test]
        public void SimpleAutoPromoteParams_WithManualSelection_RoundTrips()
        {
            string externalParams = JsonSerializer.Serialize(new SimpleAutoPromoteParams { ToStateId = 12, TaskSelection = AutoPromoteTaskSelection.Manual });

            bool parsed = WfStateAction.TryParseAutoPromoteParams(externalParams, out int? toStateId, out ConditionalAutoPromoteParams? conditionalParams);

            Assert.Multiple(() =>
            {
                Assert.That(externalParams, Does.Contain("\"task_selection\":\"Manual\""));
                Assert.That(parsed, Is.True);
                Assert.That(toStateId, Is.EqualTo(12));
                Assert.That(conditionalParams, Is.Null);
                Assert.That(WfStateAction.HasConfirmUiMessage(externalParams), Is.False);
                Assert.That(WfStateAction.GetAutoPromoteTaskSelection(externalParams), Is.EqualTo(AutoPromoteTaskSelection.Manual));
            });
        }

        [Test]
        public void SimpleAutoPromoteParams_NewtonsoftSerialization_WritesSelectionName()
        {
            string externalParams = Newtonsoft.Json.JsonConvert.SerializeObject(new SimpleAutoPromoteParams { ToStateId = 12, TaskSelection = AutoPromoteTaskSelection.Manual });

            Assert.That(WfStateAction.GetAutoPromoteTaskSelection(externalParams), Is.EqualTo(AutoPromoteTaskSelection.Manual));
        }
    }
}
