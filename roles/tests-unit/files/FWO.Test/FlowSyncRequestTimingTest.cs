using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncRequestTimingTest
    {
        private static readonly DateTime kNow = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

        [Test]
        public void IsDue_WaitsWhileMappingsKeepComingIn()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow.AddMinutes(-5), LastRequestedAt = kNow.AddMinutes(-1) };

            Assert.That(FlowSyncRequestTiming.IsDue(request, kNow), Is.False);
        }

        [Test]
        public void IsDue_AfterTheQuietPeriod()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow.AddMinutes(-3), LastRequestedAt = kNow - FlowSyncRequestTiming.kQuietPeriod };

            Assert.That(FlowSyncRequestTiming.IsDue(request, kNow), Is.True);
        }

        [Test]
        public void IsDue_AtTheLatestAfterTheMaximumWait()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow - FlowSyncRequestTiming.kMaxWait, LastRequestedAt = kNow.AddSeconds(-10) };

            Assert.That(FlowSyncRequestTiming.IsDue(request, kNow), Is.True);
        }

        [Test]
        public void IsDue_AtOnceWhenTheAdminAskedForIt()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow, LastRequestedAt = kNow, RunNow = true };

            Assert.That(FlowSyncRequestTiming.IsDue(request, kNow), Is.True);
        }

        [Test]
        public void IsDue_ComparesLocalTimestampsInUtc()
        {
            DateTime lastRequestLocal = (kNow - FlowSyncRequestTiming.kQuietPeriod).ToLocalTime();
            FlowSyncRequest request = new() { FirstRequestedAt = lastRequestLocal, LastRequestedAt = lastRequestLocal };

            Assert.That(FlowSyncRequestTiming.IsDue(request, kNow), Is.True);
        }

        [Test]
        public void GetDueManagementIds_ReturnsOnlyDueManagementsOnce()
        {
            List<FlowSyncRequest> requests =
            [
                new() { ManagementId = 1, FirstRequestedAt = kNow, LastRequestedAt = kNow, RunNow = true },
                new() { ManagementId = 2, FirstRequestedAt = kNow, LastRequestedAt = kNow },
                new() { ManagementId = 1, FirstRequestedAt = kNow, LastRequestedAt = kNow, RunNow = true }
            ];

            Assert.That(FlowSyncRequestTiming.GetDueManagementIds(requests, kNow), Is.EqualTo(new List<int> { 1 }));
        }

        [Test]
        public void GetDueTimeUtc_IsTheEndOfTheQuietPeriod()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow.AddMinutes(-3), LastRequestedAt = kNow.AddMinutes(-1) };

            Assert.That(FlowSyncRequestTiming.GetDueTimeUtc(request), Is.EqualTo(kNow.AddMinutes(-1) + FlowSyncRequestTiming.kQuietPeriod));
        }

        [Test]
        public void GetDueTimeUtc_IsAtTheLatestTheEndOfTheMaximumWait()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow.AddMinutes(-9), LastRequestedAt = kNow };

            Assert.That(FlowSyncRequestTiming.GetDueTimeUtc(request), Is.EqualTo(kNow.AddMinutes(-9) + FlowSyncRequestTiming.kMaxWait));
        }

        [Test]
        public void GetDueTimeUtc_IsTheRequestTimeWhenTheAdminAskedToRunNow()
        {
            FlowSyncRequest request = new() { FirstRequestedAt = kNow.AddMinutes(-1), LastRequestedAt = kNow, RunNow = true };

            Assert.That(FlowSyncRequestTiming.GetDueTimeUtc(request), Is.EqualTo(kNow));
        }
    }
}
