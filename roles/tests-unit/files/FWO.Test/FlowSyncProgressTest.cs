using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncProgressTest
    {
        private static readonly DateTime kNow = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

        [Test]
        public void Build_RequestWithoutStartedSyncIsWaitingUntilItIsDue()
        {
            FlowSyncRequest request = new() { ManagementId = 7, FirstRequestedAt = kNow.AddMinutes(-1), LastRequestedAt = kNow.AddMinutes(-1) };

            FlowSyncProgress progress = FlowSyncProgress.Build([request], [], kNow);

            FlowSyncPendingUpdate update = progress.PendingUpdates.Single();
            Assert.That(update.State, Is.EqualTo(FlowSyncUpdateState.Waiting));
            Assert.That(update.TimeUtc, Is.EqualTo(kNow.AddMinutes(-1) + FlowSyncRequestTiming.kQuietPeriod));
            Assert.That(progress.IsUpdating, Is.True);
        }

        [Test]
        public void Build_RequestIsRunningOnceTheSyncStartedAfterIt()
        {
            FlowSyncRequest request = new() { ManagementId = 7, FirstRequestedAt = kNow.AddMinutes(-3), LastRequestedAt = kNow.AddMinutes(-3), RunNow = true };
            FlowSyncStatus status = new() { ManagementId = 7, LastStartedAt = kNow.AddMinutes(-2), LastFinishedAt = kNow.AddHours(-1), LastSucceeded = true };

            FlowSyncProgress progress = FlowSyncProgress.Build([request], [status], kNow);

            FlowSyncPendingUpdate update = progress.PendingUpdates.Single();
            Assert.That(update.State, Is.EqualTo(FlowSyncUpdateState.Running));
            Assert.That(update.TimeUtc, Is.EqualTo(kNow.AddMinutes(-2)));
        }

        [Test]
        public void Build_RequestSavedDuringARunningSyncWaitsForTheNextOne()
        {
            FlowSyncRequest request = new() { ManagementId = 7, FirstRequestedAt = kNow.AddMinutes(-1), LastRequestedAt = kNow.AddMinutes(-1) };
            FlowSyncStatus status = new() { ManagementId = 7, LastStartedAt = kNow.AddMinutes(-2) };

            FlowSyncProgress progress = FlowSyncProgress.Build([request], [status], kNow);

            Assert.That(progress.PendingUpdates.Single().State, Is.EqualTo(FlowSyncUpdateState.Waiting));
        }

        [Test]
        public void Build_ShowsSyncsAfterImportsAsRunningButNotStaleOnes()
        {
            FlowSyncStatus running = new() { ManagementId = 7, LastStartedAt = kNow.AddMinutes(-1), LastFinishedAt = kNow.AddHours(-1) };
            FlowSyncStatus stale = new() { ManagementId = 8, LastStartedAt = kNow - FlowSyncProgress.kMaxRunningTime - TimeSpan.FromMinutes(1) };

            FlowSyncProgress progress = FlowSyncProgress.Build([], [running, stale], kNow);

            Assert.That(progress.PendingUpdates.Select(update => update.ManagementId), Is.EqualTo(new List<int> { 7 }));
            Assert.That(progress.PendingUpdates[0].State, Is.EqualTo(FlowSyncUpdateState.Running));
        }

        [Test]
        public void Build_ListsRunningUpdatesFirst()
        {
            FlowSyncRequest waiting = new() { ManagementId = 7, FirstRequestedAt = kNow.AddMinutes(-1), LastRequestedAt = kNow.AddMinutes(-1) };
            FlowSyncRequest running = new() { ManagementId = 8, FirstRequestedAt = kNow.AddMinutes(-5), LastRequestedAt = kNow.AddMinutes(-5) };
            FlowSyncStatus runningStatus = new() { ManagementId = 8, LastStartedAt = kNow.AddMinutes(-2) };

            FlowSyncProgress progress = FlowSyncProgress.Build([waiting, running], [runningStatus], kNow);

            Assert.That(progress.PendingUpdates.Select(update => update.ManagementId), Is.EqualTo(new List<int> { 8, 7 }));
        }

        [Test]
        public void Build_ReturnsTheLastFinishAndTheFailedManagements()
        {
            FlowSyncStatus succeeded = new() { ManagementId = 7, LastStartedAt = kNow.AddMinutes(-10), LastFinishedAt = kNow.AddMinutes(-9), LastSucceeded = true };
            FlowSyncStatus failed = new() { ManagementId = 8, LastStartedAt = kNow.AddMinutes(-8), LastFinishedAt = kNow.AddMinutes(-7), LastSucceeded = false };
            FlowSyncStatus failedButRunningAgain = new() { ManagementId = 9, LastStartedAt = kNow.AddMinutes(-1), LastFinishedAt = kNow.AddMinutes(-20), LastSucceeded = false };

            FlowSyncProgress progress = FlowSyncProgress.Build([], [succeeded, failed, failedButRunningAgain], kNow);

            Assert.That(progress.LastFinishedUtc, Is.EqualTo(kNow.AddMinutes(-7)));
            Assert.That(progress.FailedManagementIds, Is.EqualTo(new List<int> { 8 }));
        }

        [Test]
        public void Build_WithoutRequestsAndSyncsIsIdle()
        {
            FlowSyncProgress progress = FlowSyncProgress.Build([], [], kNow);

            Assert.That(progress.IsUpdating, Is.False);
            Assert.That(progress.LastFinishedUtc, Is.Null);
            Assert.That(progress.FailedManagementIds, Is.Empty);
        }
    }
}
