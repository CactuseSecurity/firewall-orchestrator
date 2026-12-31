using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowNamingHelperTest
    {
        [Test]
        public void NormalizeManagementRanking_AppendsMissingManagementsByIdAndDropsDuplicates()
        {
            List<int> ranking = FlowNamingHelper.NormalizeManagementRanking([3, 1, 3, 9], [4, 2, 1, 3]);

            Assert.That(ranking, Is.EqualTo((List<int>)[3, 1, 2, 4]));
        }

        [Test]
        public void NormalizeManagementRanking_WithoutSavedRankingOrdersById()
        {
            List<int> ranking = FlowNamingHelper.NormalizeManagementRanking([], [7, 2, 5, 2, 0]);

            Assert.That(ranking, Is.EqualTo((List<int>)[2, 5, 7]));
        }

        [Test]
        public void NormalizeManagementRanking_PutsANewManagementLast()
        {
            List<int> ranking = FlowNamingHelper.NormalizeManagementRanking([5, 2], [2, 5, 9]);

            Assert.That(ranking, Is.EqualTo((List<int>)[5, 2, 9]));
        }

        [Test]
        public void ParseManagementRanking_ReturnsEmptyListForInvalidJson()
        {
            List<int> ranking = FlowNamingHelper.ParseManagementRanking("not-json");

            Assert.That(ranking, Is.Empty);
        }

        [Test]
        public void ParseManagementRanking_DropsInvalidAndDuplicateIds()
        {
            List<int> ranking = FlowNamingHelper.ParseManagementRanking("[3, 0, -1, 3, 1]");

            Assert.That(ranking, Is.EqualTo((List<int>)[3, 1]));
        }

        [Test]
        public void SerializeManagementRanking_RoundTripsThroughParse()
        {
            string serialized = FlowNamingHelper.SerializeManagementRanking([4, 2, 4]);

            Assert.That(FlowNamingHelper.ParseManagementRanking(serialized), Is.EqualTo((List<int>)[4, 2]));
        }
    }
}
