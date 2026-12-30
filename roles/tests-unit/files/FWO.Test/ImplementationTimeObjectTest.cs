using FWO.Data;
using FWO.Data.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests how long the time object of an implementation task takes its name: while the ticket is open, and until an
    /// import that started after the implementation has seen the time object.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ImplementationTimeObjectTest
    {
        private const int kCompletedState = 600;
        private static readonly DateTime kStop = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kBeforeStop = kStop.AddHours(-1);
        private static readonly DateTime kAfterStop = kStop.AddHours(1);

        private static ImplementationTimeObject TimeObject(int ticketState, DateTime? stop, ImplementationTimeObjectManagement? management = null) => new()
        {
            Name = "20261231",
            Task = new ImplementationTimeObjectTask
            {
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
                Assert.That(TimeObject(kCompletedState - 1, null).TakesName(kCompletedState), Is.True);
                Assert.That(TimeObject(kCompletedState - 1, kStop, Management(kAfterStop)).TakesName(kCompletedState), Is.True);
            });
        }

        [Test]
        public void TakesName_InACompletedTicketOnlyUntilTheNextImport()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, kStop, Management(null)).TakesName(kCompletedState), Is.True, "never imported");
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop)).TakesName(kCompletedState), Is.True, "imported before");
                Assert.That(TimeObject(kCompletedState, kStop, Management(kAfterStop)).TakesName(kCompletedState), Is.False, "imported after");
            });
        }

        [Test]
        public void TakesName_LooksAtTheImportOfTheSuperManager()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, kStop, Management(null, Management(kAfterStop))).TakesName(kCompletedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop, Management(kAfterStop))).TakesName(kCompletedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kAfterStop, Management(kBeforeStop))).TakesName(kCompletedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop, Management(kBeforeStop, Management(null))).TakesName(kCompletedState), Is.True);
            });
        }

        [Test]
        public void TakesName_NeverAfterARejectionOrWithoutManagement()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObject(kCompletedState, null, Management(kBeforeStop)).TakesName(kCompletedState), Is.False);
                Assert.That(TimeObject(kCompletedState, kStop).TakesName(kCompletedState), Is.False);
                Assert.That(new ImplementationTimeObject().TakesName(kCompletedState), Is.False);
            });
        }

        [Test]
        public void Deserialization_ReadsTheFieldsOfTheQuery()
        {
            const string json = """
                {
                  "name": "20261231", "start_time": null, "end_time": "2026-12-31T22:59:59Z",
                  "impltask": {
                    "stop": "2026-07-01T12:00:00Z",
                    "reqtask": { "ticket": { "state_id": 600 } },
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
                Assert.That(timeObject.Task?.ReqTask?.Ticket?.StateId, Is.EqualTo(kCompletedState));
                Assert.That(timeObject.Task?.Stop?.ToUniversalTime(), Is.EqualTo(kStop));
                Assert.That(timeObject.Task?.Management?.LastImportStart()?.ToUniversalTime(), Is.EqualTo(kAfterStop));
                Assert.That(timeObject.TakesName(kCompletedState), Is.False);
            });
        }
    }
}
