using FWO.Data.Middleware;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests which time object names are taken in the workflow and in the modelling.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class TimeObjectNameRegistryTest
    {
        private static readonly DateTime kStart = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kEnd = new(2026, 12, 31, 22, 59, 0, DateTimeKind.Utc);
        private static readonly DateTime kOtherStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static TimeObjectNameEntry Entry(string name, DateTime? start, DateTime? end) => new() { Name = name, StartTime = start, EndTime = end };

        private static TimeObjectNameRegistry Workflow(List<TimeObjectNameEntry>? modelled = null, List<TimeObjectNameEntry>? others = null) =>
            new(false, modelled ?? [], (modelled ?? []).Select(entry => entry.Name), others ?? []);

        [Test]
        public void Workflow_ModelledNameIsAlwaysTaken()
        {
            TimeObjectNameRegistry registry = Workflow(modelled: [Entry("20261231", kStart, kEnd)]);
            TimeObjectNameResult result = registry.Check("20261231", kStart, kEnd);
            Assert.Multiple(() =>
            {
                Assert.That(registry.IsTaken("20261231", kStart, kEnd), Is.True);
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.TakenWithOtherPeriod));
                Assert.That(result.Conflict?.Name, Is.EqualTo("20261231"));
            });
        }

        [Test]
        public void Workflow_OtherNameIsSharedWithTheSamePeriodAndTakenWithAnother()
        {
            TimeObjectNameRegistry registry = Workflow(others: [Entry("Q1Ende", kStart, kEnd)]);
            Assert.Multiple(() =>
            {
                Assert.That(registry.Check("q1ende", kStart, kEnd.AddSeconds(59)).Status, Is.EqualTo(TimeObjectNameStatus.SamePeriod));
                Assert.That(registry.Check("Q1Ende", kOtherStart, kEnd).Status, Is.EqualTo(TimeObjectNameStatus.TakenWithOtherPeriod));
                Assert.That(registry.Check("Q1Ende", null, kEnd).Conflict?.StartTime, Is.EqualTo(kStart));
                Assert.That(registry.Check("Q2Ende", kOtherStart, kEnd).Status, Is.EqualTo(TimeObjectNameStatus.Free));
            });
        }

        [Test]
        public void Modelling_TakesOtherModelledNamesAndForeignNamesWhateverTheirPeriod()
        {
            TimeObjectNameRegistry registry = new(true, [Entry("20261231", kOtherStart, kEnd)], ["20261231", "20270131"],
                [Entry("20261130", kStart, kEnd), Entry("20270131", kStart, kEnd)]);
            Assert.Multiple(() =>
            {
                Assert.That(registry.IsTaken("20261231", kStart, kEnd), Is.True, "another modelled time object");
                Assert.That(registry.IsTaken("20261130", kStart, kEnd), Is.True, "foreign name with the same period");
                Assert.That(registry.IsTaken("20270131", kOtherStart, kEnd), Is.False, "own modelled name on the firewall");
                Assert.That(registry.IsTaken("20270228", kStart, kEnd), Is.False);
            });
        }

        [Test]
        public void SamePeriod_ComparesToTheMinuteAndTreatsOpenBoundsAsEqualOnlyToOpenBounds()
        {
            TimeObjectNameEntry openStart = Entry("x", null, kEnd);
            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectNameRegistry.SamePeriod(openStart, null, kEnd.AddSeconds(30)), Is.True);
                Assert.That(TimeObjectNameRegistry.SamePeriod(openStart, kStart, kEnd), Is.False);
                Assert.That(TimeObjectNameRegistry.SamePeriod(Entry("x", kStart, null), kStart, null), Is.True);
                Assert.That(TimeObjectNameRegistry.SamePeriod(openStart, null, kEnd.AddMinutes(1)), Is.False);
            });
        }
    }
}
