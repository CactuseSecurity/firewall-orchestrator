using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class FlowGroupRemapLogTest
    {
        [Test]
        public void BuildDuplicateMessages_NamesRemappedGroupThatIsNotLeading()
        {
            List<FlowMappingUpdate> updates = [new() { Id = 10, Name = "g-web", FlowId = 502, FlowActive = false, PreviousFlowId = 501 }];

            List<string> messages = FlowGroupRemapLog.BuildDuplicateMessages(7, "service group", updates);

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0], Is.EqualTo("The service group g-web (10) of management 7 changed its members and was mapped " +
                "from flow group 501 to flow group 502, to which other service groups of this management are mapped as well. " +
                "It is not leading there: check the leading service group under the duplicate service groups of the management."));
        }

        [Test]
        public void BuildDuplicateMessages_SkipsLeadingRemapsAndFirstMappings()
        {
            List<FlowMappingUpdate> updates =
            [
                // remapped and leading: no duplicate
                new() { Id = 10, Name = "remapped", FlowId = 502, FlowActive = true, PreviousFlowId = 501 },
                // first mapping of a group that shares its flow group: the existing duplicate handling applies
                new() { Id = 11, Name = "first", FlowId = 502, FlowActive = false, PreviousFlowId = null }
            ];

            List<string> messages = FlowGroupRemapLog.BuildDuplicateMessages(7, "network group", updates);

            Assert.That(messages, Is.Empty);
        }
    }
}
