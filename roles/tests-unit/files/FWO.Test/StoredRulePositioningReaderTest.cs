using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class StoredRulePositioningReaderTest
    {
        /// <summary>Answers the read of the stored rule positions with given tasks and records its variables.</summary>
        internal sealed class RulePositioningReadApiConn : SimulatedApiConnection
        {
            public List<WfImplTask>? StoredTasks { get; set; } = [];
            public bool ThrowOnRead { get; set; }
            public List<object?> ReadVariables { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Assert.That(query, Is.EqualTo(RequestQueries.getImplTasksRulePositioning));
                ReadVariables.Add(variables);
                if (ThrowOnRead)
                {
                    throw new InvalidOperationException("rule positions could not be read");
                }
                return Task.FromResult((T)(object)StoredTasks!);
            }

            /// <summary>The ids of the tasks read last.</summary>
            public List<long>? LastReadIds() =>
                ReadVariables.LastOrDefault()?.GetType().GetProperty("ids")?.GetValue(ReadVariables.Last()) as List<long>;
        }

        internal static CheckPointRulePosition NewPosition(string layer) =>
            new(layer, CheckPointPositionAnchorKind.Bottom, null, ProvisioningPositioningAlgorithm.DefaultEndOfRulebase);

        [Test]
        public async Task Refresh_ReadsEachStoredTaskOnceAndTakesItsPositionOver()
        {
            WfImplTask pending = new() { Id = 7, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            WfImplTask unsaved = new() { RulePositioningStatus = RulePositioningTaskStatus.kPending };
            RulePositioningReadApiConn apiConn = new()
            {
                StoredTasks = [new WfImplTask { Id = 7, RulePosition = NewPosition("layer"), RulePositioningStatus = RulePositioningTaskStatus.kStored }]
            };

            int changed = await StoredRulePositioningReader.Refresh(apiConn, [pending, pending, unsaved]);

            List<long> expectedIds = [7];
            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.EqualTo(1), "the same task given twice is changed once");
                Assert.That(apiConn.LastReadIds(), Is.EqualTo(expectedIds), "an unsaved task has no stored position");
                Assert.That(pending.RulePosition, Is.Not.Null);
                Assert.That(pending.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kStored));
                Assert.That(unsaved.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kPending));
            });
        }

        [Test]
        public async Task Refresh_WithoutStoredTasksReadsNothing()
        {
            RulePositioningReadApiConn apiConn = new();

            int changed = await StoredRulePositioningReader.Refresh(apiConn, [new WfImplTask()]);

            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.Zero);
                Assert.That(apiConn.ReadVariables, Is.Empty);
            });
        }

        [Test]
        public async Task Refresh_WithoutAnswerChangesNothing()
        {
            WfImplTask pending = new() { Id = 7, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            RulePositioningReadApiConn apiConn = new() { StoredTasks = null };

            int changed = await StoredRulePositioningReader.Refresh(apiConn, [pending]);

            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.Zero);
                Assert.That(pending.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kPending));
            });
        }

        [Test]
        public void TakeOver_CountsOnlyTasksWhosePositioningChanged()
        {
            DateTime time = new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
            WfImplTask unchanged = new() { Id = 1, RulePositioningStatus = RulePositioningTaskStatus.kPending, RulePositioningTime = time };
            WfImplTask newPosition = new() { Id = 2, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            WfImplTask newStatus = new() { Id = 3, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            WfImplTask newFailure = new() { Id = 4, RulePositioningStatus = RulePositioningTaskStatus.kFailed, RulePositioningFailure = "A" };
            WfImplTask newAttempt = new() { Id = 5, RulePositioningStatus = RulePositioningTaskStatus.kTimedOut, RulePositioningAttempts = 1 };
            WfImplTask newTime = new() { Id = 6, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            WfImplTask notStored = new() { Id = 9, RulePositioningStatus = RulePositioningTaskStatus.kPending };
            List<WfImplTask> stored =
            [
                new() { Id = 1, RulePositioningStatus = RulePositioningTaskStatus.kPending, RulePositioningTime = time },
                new() { Id = 1, RulePositioningStatus = RulePositioningTaskStatus.kStored, RulePosition = NewPosition("duplicate") },
                new() { Id = 2, RulePositioningStatus = RulePositioningTaskStatus.kPending, RulePosition = NewPosition("layer") },
                new() { Id = 3, RulePositioningStatus = RulePositioningTaskStatus.kTimedOut },
                new() { Id = 4, RulePositioningStatus = RulePositioningTaskStatus.kFailed, RulePositioningFailure = "B" },
                new() { Id = 5, RulePositioningStatus = RulePositioningTaskStatus.kTimedOut, RulePositioningAttempts = 2 },
                new() { Id = 6, RulePositioningStatus = RulePositioningTaskStatus.kPending, RulePositioningTime = time }
            ];

            int changed = StoredRulePositioningReader.TakeOver([unchanged, newPosition, newStatus, newFailure, newAttempt, newTime, notStored], stored);

            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.EqualTo(5));
                Assert.That(unchanged.RulePosition, Is.Null, "the first stored copy of a task counts");
                Assert.That(newPosition.RulePosition, Is.Not.Null);
                Assert.That(newFailure.RulePositioningFailure, Is.EqualTo("B"));
                Assert.That(newAttempt.RulePositioningAttempts, Is.EqualTo(2));
                Assert.That(newTime.RulePositioningTime, Is.EqualTo(time));
                Assert.That(notStored.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kPending));
            });
        }

        [TestCase(RulePositioningTaskStatus.kPending, 0, false, true)]
        [TestCase(RulePositioningTaskStatus.kPending, 0, true, false)]
        [TestCase(RulePositioningTaskStatus.kTimedOut, RulePositioningTaskStatus.kMaxAttempts - 1, false, true)]
        [TestCase(RulePositioningTaskStatus.kTimedOut, RulePositioningTaskStatus.kMaxAttempts, false, false)]
        [TestCase(RulePositioningTaskStatus.kFailed, 1, false, false)]
        [TestCase(RulePositioningTaskStatus.kStored, 1, true, false)]
        [TestCase(null, 0, false, false)]
        public void AwaitsRulePositionCalculation_WhileRunningOrRetried(string? status, int attempts, bool hasPosition, bool awaits)
        {
            WfImplTask implementationTask = new()
            {
                RulePositioningStatus = status,
                RulePositioningAttempts = attempts,
                RulePosition = hasPosition ? NewPosition("layer") : null
            };

            Assert.That(implementationTask.AwaitsRulePositionCalculation(), Is.EqualTo(awaits));
        }
    }
}
