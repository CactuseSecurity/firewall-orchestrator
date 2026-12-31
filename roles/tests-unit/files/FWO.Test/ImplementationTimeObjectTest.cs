using FWO.Data;
using FWO.Data.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests how long the time object of an implementation task takes its name: while the ticket is open, and until an
    /// import that started after the implementation has seen the time object, unless the task was rejected.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ImplementationTimeObjectTest
    {
        private const int kCompletedState = 249;
        private const int kDecertifiedState = 400;
        private const int kDoneState = 600;
        private const int kRejectedState = 610;
        private static readonly DateTime kStop = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kBeforeStop = kStop.AddHours(-1);
        private static readonly DateTime kAfterStop = kStop.AddHours(1);

        private static ImplementationTimeObject TimeObject(int ticketState, DateTime? stop, ImplementationTimeObjectManagement? management = null,
            int taskState = kCompletedState) => new()
            {
                Name = "20261231",
                Task = new ImplementationTimeObjectTask
                {
                    StateId = taskState,
                    Stop = stop,
                    Management = management,
                    ReqTask = new ImplementationTimeObjectRequest { Ticket = new ImplementationTimeObjectTicket { StateId = ticketState } }
                }
            };

        private static ImplementationTimeObjectManagement Management(DateTime? importStart, ImplementationTimeObjectManagement? superManager = null) => new()
        {
            Imports = importStart == null ? [] : [new ImportControl { StartTime = importStart }],
            SuperManager = superManager
        };

        [Test]
        public void TakesName_InAnOpenTicketWithOrWithoutImplementation()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState - 1, null).TakesName(kCompletedState, kRejectedState), Is.True);
                Assert.That(TimeObject(kCompletedState - 1, kStop, Management(kAfterStop)).TakesName(kCompletedState, kRejectedState), Is.True);
            });
        }

        [Test]
        public void TakesName_InACompletedTicketOnlyUntilTheNextImport()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, kStop, Management(null)).TakesName(kCompletedState, kRejectedState), Is.True, "never imported");
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop)).TakesName(kCompletedState, kRejectedState), Is.True, "imported before");
                Assert.That(TimeObject(kCompletedState, kStop, Management(kAfterStop)).TakesName(kCompletedState, kRejectedState), Is.False, "imported after");
            });
        }

        [Test]
        public void TakesName_LooksAtTheImportOfTheSuperManager()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, kStop, Management(null, Management(kAfterStop))).TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop, Management(kAfterStop))).TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kAfterStop, Management(kBeforeStop))).TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop, Management(null))).TakesName(kCompletedState, kRejectedState), Is.True);
            });
        }

        /// <summary>A task planned by hand may have no management; it is then implemented on the one of the request task.</summary>
        [Test]
        public void TakesName_WithoutOwnManagementUntilTheNextImportOfTheRequestedOne()
        {
            ImplementationTimeObject notImported = TimeObject(kCompletedState, kStop);
            notImported.Task!.ReqTask!.Management = Management(kBeforeStop);
            ImplementationTimeObject imported = TimeObject(kCompletedState, kStop);
            imported.Task!.ReqTask!.Management = Management(null, Management(kAfterStop));
            ImplementationTimeObject importedOnOwnManagement = TimeObject(kCompletedState, kStop, Management(kAfterStop));
            importedOnOwnManagement.Task!.ReqTask!.Management = Management(kBeforeStop);

            Assert.Multiple(() =>
            {
                Assert.That(notImported.TakesName(kCompletedState, kRejectedState), Is.True);
                Assert.That(imported.TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(importedOnOwnManagement.TakesName(kCompletedState, kRejectedState), Is.False);
            });
        }

        /// <summary>
        /// A rejected task has a stop like an implemented one, but there is nothing an import could find. The state of the
        /// task decides, as a completed ticket may contain implemented and rejected tasks. Tasks in other final states were
        /// implemented, whatever the number of the state, and without a known rejected state every task counts as such.
        /// </summary>
        [TestCase(kRejectedState, kCompletedState - 1, kRejectedState, true, TestName = "TakesName_OfARejectedTaskWhileTheTicketIsOpen")]
        [TestCase(kRejectedState, kRejectedState, kRejectedState, false, TestName = "TakesName_NotOfARejectedTaskInARejectedTicket")]
        [TestCase(kRejectedState, kCompletedState, kRejectedState, false, TestName = "TakesName_NotOfARejectedTaskInAnImplementedTicket")]
        [TestCase(kRejectedState, kRejectedState, null, true, TestName = "TakesName_OfARejectedTaskWithoutKnownRejectedState")]
        [TestCase(kDecertifiedState, kDecertifiedState, kRejectedState, true, TestName = "TakesName_OfADecertifiedTask")]
        [TestCase(kDoneState, kDoneState, kRejectedState, true, TestName = "TakesName_OfADoneTask")]
        public void TakesName_DependsOnTheStateOfTheTask(int taskState, int ticketState, int? rejectedTaskState, bool takesName)
        {
            ImplementationTimeObject timeObject = TimeObject(ticketState, kStop, Management(kBeforeStop), taskState);

            Assert.That(timeObject.TakesName(kCompletedState, rejectedTaskState), Is.EqualTo(takesName));
        }

        [Test]
        public void TakesName_NotOfAnUnfinishedTaskInACompletedTicketOrWithoutManagement()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, null, Management(kBeforeStop)).TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop).TakesName(kCompletedState, kRejectedState), Is.False);
                Assert.That(new ImplementationTimeObject().TakesName(kCompletedState, kRejectedState), Is.False);
            });
        }

        [Test]
        public void Deserialization_ReadsTheFieldsOfTheQuery()
        {
            const string json = """
                {
                  "name": "20261231", "start_time": null, "end_time": "2026-12-31T22:59:59Z",
                  "impltask": {
                    "state_id": 610,
                    "stop": "2026-07-01T12:00:00Z",
                    "reqtask": {
                      "ticket": { "state_id": 249 },
                      "management": { "import_controls": [{ "start_time": "2026-07-01T11:00:00Z" }], "management": null }
                    },
                    "management": {
                      "import_controls": [],
                      "management": { "import_controls": [{ "start_time": "2026-07-01T13:00:00Z" }] }
                    }
                  }
                }
                """;

            ImplementationTimeObject timeObject = Newtonsoft.Json.JsonConvert.DeserializeObject<ImplementationTimeObject>(json)!;

            Assert.Multiple(() =>
            {
                Assert.That(timeObject.Name, Is.EqualTo("20261231"));
                Assert.That(timeObject.Task?.StateId, Is.EqualTo(kRejectedState));
                Assert.That(timeObject.Task?.ReqTask?.Ticket?.StateId, Is.EqualTo(kCompletedState));
                Assert.That(timeObject.Task?.Stop?.ToUniversalTime(), Is.EqualTo(kStop));
                Assert.That(timeObject.Task?.Management?.LastImportStart()?.ToUniversalTime(), Is.EqualTo(kAfterStop));
                Assert.That(timeObject.Task?.ReqTask?.Management?.LastImportStart()?.ToUniversalTime(), Is.EqualTo(kBeforeStop));
                Assert.That(timeObject.TakesName(kCompletedState, kRejectedState), Is.False);
            });
        }
    }
}
