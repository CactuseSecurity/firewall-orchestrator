using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests how the workflow checks and generates time object names through the middleware, and the texts shown for
    /// names that may not be used.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerTimeObjectNamesTest
    {
        // far ahead, as a start in the past is stored as "at once"
        private static readonly DateTime kStart = new(2096, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kEnd = new(2096, 11, 30, 22, 59, 0, DateTimeKind.Utc);

        private static WfReqTask TimeTask(int id, int taskNumber, string? name, long? timeObjId = null) => new()
        {
            Id = id,
            TaskNumber = taskNumber,
            TaskType = WfTaskType.object_create.ToString(),
            Elements =
            [
                new WfReqElement
                {
                    Field = ElemFieldType.time.ToString(),
                    RequestAction = RequestAction.create.ToString(),
                    Name = name,
                    StartTime = kStart,
                    EndTime = kEnd,
                    TimeObjId = timeObjId
                }
            ]
        };

        [Test]
        public async Task CheckOrGenerate_WritesTheNameAndReservesTheOtherTimeObjectsOfTheTicket()
        {
            WfReqTask ownTask = TimeTask(1, 1, "");
            WfReqTask otherTask = TimeTask(2, 2, "Q1Ende");
            WfReqTask accessTask = new() { Id = 3, TaskNumber = 3, TaskType = WfTaskType.access.ToString() };
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new()
            {
                ActTicket = new WfTicket { Id = 9, Tasks = [ownTask, otherTask, accessTask] },
                MiddlewareClient = middlewareClient
            };
            WfReqTask editedCopy = new(ownTask);

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(editedCopy, TimeObjectOrigin.Approver);

            TimeObjectNameParameters call = middlewareClient.Calls.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result?.Generated, Is.True);
                Assert.That(editedCopy.Elements.Single().Name, Is.EqualTo(TimeObjectNameMiddlewareClient.kGeneratedName));
                Assert.That(call.Origin, Is.EqualTo(TimeObjectOrigin.Approver));
                Assert.That(call.TicketId, Is.EqualTo(9));
                Assert.That(call.StartTime, Is.EqualTo(kStart));
                Assert.That(call.ReservedNames.Select(entry => entry.Name), Is.EqualTo((List<string>)["Q1Ende"]));
            });
        }

        [Test]
        public async Task CheckOrGenerate_ReservesTheNamesGivenInThePlanningOfTheTicket()
        {
            WfReqTask ownTask = TimeTask(1, 1, "Q1Ende");
            ownTask.ImplementationTasks = [PlannedTimeTask("OwnName")];
            WfReqTask otherTask = TimeTask(2, 2, "Q2Ende");
            otherTask.ImplementationTasks = [PlannedTimeTask("Planned")];
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new() { ActTicket = new WfTicket { Id = 9, Tasks = [ownTask, otherTask] }, MiddlewareClient = middlewareClient };

            await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.That(middlewareClient.Calls.Single().ReservedNames.Select(entry => entry.Name), Is.EqualTo((List<string>)["Q2Ende", "Planned"]));
        }

        /// <summary>
        /// A time object has one implementation task per management. Its name is sent once, so that the names of all time
        /// objects of the ticket fit into the call.
        /// </summary>
        [Test]
        public async Task CheckOrGenerate_ReservesEveryNameOnceForManyManagements()
        {
            const int managementCount = TimeObjectNameParameters.kMaxReservedNames;
            WfReqTask ownTask = TimeTask(1, 1, "Own");
            WfReqTask firstTask = TimeTask(2, 2, "First");
            firstTask.ImplementationTasks = [.. Enumerable.Range(1, managementCount).Select(_ => PlannedTimeTask("First"))];
            WfReqTask lastTask = TimeTask(3, 3, "Last");
            lastTask.ImplementationTasks = [.. Enumerable.Range(1, managementCount).Select(_ => PlannedTimeTask("Renamed"))];
            WfReqTask otherPeriodTask = TimeTask(4, 4, "First");
            otherPeriodTask.Elements.Single().StartTime = null;
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new()
            {
                ActTicket = new WfTicket { Id = 9, Tasks = [ownTask, firstTask, lastTask, otherPeriodTask] },
                MiddlewareClient = middlewareClient
            };

            await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.That(middlewareClient.Calls.Single().ReservedNames.Select(entry => (entry.Name, entry.StartTime)),
                Is.EqualTo((List<(string, DateTime?)>)[("First", kStart), ("Last", kStart), ("Renamed", kStart), ("First", null)]));
        }

        /// <summary>A ticket with the task that needs a name and more other time objects than fit into one call.</summary>
        private static WfTicket TicketWithMoreNamesThanOneCallTakes(WfReqTask ownTask, params WfReqTask[] lastTasks)
        {
            IEnumerable<WfReqTask> firstTasks = Enumerable.Range(2, TimeObjectNameParameters.kMaxReservedNames).Select(number => TimeTask(number, number, $"T{number}"));
            return new WfTicket { Id = 9, Tasks = [ownTask, .. firstTasks, .. lastTasks] };
        }

        private static WfReqTask TimeTaskWithoutStart(int id, string name)
        {
            WfReqTask task = TimeTask(id, id, name);
            task.Elements.Single().StartTime = null;
            return task;
        }

        [Test]
        public async Task CheckOrGenerate_RefusesAnEnteredNameOfTheTicketThatDoesNotFitIntoTheCall()
        {
            WfReqTask ownTask = TimeTask(1, 1, "q1ende");
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new()
            {
                ActTicket = TicketWithMoreNamesThanOneCallTakes(ownTask, TimeTaskWithoutStart(900, "Q1Ende")),
                MiddlewareClient = middlewareClient
            };

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(result?.Status, Is.EqualTo(TimeObjectNameStatus.TakenWithOtherPeriod));
                Assert.That(result?.Conflict?.Name, Is.EqualTo("Q1Ende"));
                Assert.That(middlewareClient.Calls.Single().ReservedNames, Has.Count.EqualTo(TimeObjectNameParameters.kMaxReservedNames));
            });
        }

        /// <summary>
        /// The middleware does not tell which time object has a taken name. The user may see those of the own ticket, so
        /// only for them the result names the time object. Another reason of the middleware stays.
        /// </summary>
        [TestCase("Q1Ende", TimeObjectNameStatus.TakenWithOtherPeriod, true)]
        [TestCase("Q2Ende", TimeObjectNameStatus.TakenWithOtherPeriod, false)]
        [TestCase("Q1Ende", TimeObjectNameStatus.TooLong, false)]
        public async Task CheckOrGenerate_NamesTheTimeObjectWithATakenNameOnlyIfItIsPartOfTheTicket(string otherName, TimeObjectNameStatus answer,
            bool named)
        {
            WfReqTask ownTask = TimeTask(1, 1, "Q1Ende");
            WfHandler handler = new()
            {
                ActTicket = new WfTicket { Id = 9, Tasks = [ownTask, TimeTaskWithoutStart(2, otherName)] },
                MiddlewareClient = new TimeObjectNameMiddlewareClient(parameters => Task.FromResult(
                    new TimeObjectNameResult { Name = parameters.Name ?? "", Status = answer }))
            };

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(result?.Status, Is.EqualTo(answer));
                Assert.That(result?.Conflict?.EndTime, Is.EqualTo(named ? kEnd : null));
            });
        }

        [Test]
        public async Task CheckOrGenerate_SharesANameWithTheSamePeriodThatDoesNotFitIntoTheCall()
        {
            WfReqTask ownTask = TimeTask(1, 1, "Q1Ende");
            WfHandler handler = new()
            {
                ActTicket = TicketWithMoreNamesThanOneCallTakes(ownTask, TimeTask(900, 900, "Q1Ende")),
                MiddlewareClient = new TimeObjectNameMiddlewareClient()
            };

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.That(result?.IsUsable, Is.True);
        }

        /// <summary>The names the ticket already has are sent first in the next call, so the generator skips them.</summary>
        [Test]
        public async Task CheckOrGenerate_GeneratesAnotherNameIfTheTicketHasItOutsideTheCall()
        {
            const string secondName = TimeObjectNameMiddlewareClient.kGeneratedName + "_2";
            const string thirdName = TimeObjectNameMiddlewareClient.kGeneratedName + "_3";
            WfReqTask ownTask = TimeTask(1, 1, "");
            TimeObjectNameMiddlewareClient middlewareClient = new(parameters => Task.FromResult(new TimeObjectNameResult
            {
                Name = ((List<string>)[TimeObjectNameMiddlewareClient.kGeneratedName, secondName, thirdName])
                    .First(name => parameters.ReservedNames.All(entry => entry.Name != name)),
                Generated = true
            }));
            WfHandler handler = new()
            {
                ActTicket = TicketWithMoreNamesThanOneCallTakes(ownTask, TimeTaskWithoutStart(900, TimeObjectNameMiddlewareClient.kGeneratedName),
                    TimeTaskWithoutStart(901, secondName)),
                MiddlewareClient = middlewareClient
            };

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(result?.IsUsable, Is.True);
                Assert.That(ownTask.Elements.Single().Name, Is.EqualTo(thirdName));
                Assert.That(middlewareClient.Calls, Has.Count.EqualTo(3));
                Assert.That(middlewareClient.Calls.Select(call => call.ReservedNames.Count), Is.All.EqualTo(TimeObjectNameParameters.kMaxReservedNames));
            });
        }

        [Test]
        public async Task CheckOrGenerate_EndsWithoutNameIfTheMiddlewareKeepsGeneratingANameOfTheTicket()
        {
            WfReqTask ownTask = TimeTask(1, 1, "");
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new()
            {
                ActTicket = TicketWithMoreNamesThanOneCallTakes(ownTask, TimeTaskWithoutStart(900, TimeObjectNameMiddlewareClient.kGeneratedName)),
                MiddlewareClient = middlewareClient
            };

            TimeObjectNameResult? result = await handler.CheckOrGenerateTimeObjectName(ownTask, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(result?.Status, Is.EqualTo(TimeObjectNameStatus.NoFreeName));
                Assert.That(ownTask.Elements.Single().Name, Is.Empty);
                Assert.That(middlewareClient.Calls, Has.Count.EqualTo(2));
            });
        }

        private static WfImplTask PlannedTimeTask(string name) => new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = name, StartTime = kStart, EndTime = kEnd }]
        };

        [Test]
        public async Task CheckOrGenerate_StoresAPastStartAsAtOnceOnlyWithAUsableName()
        {
            DateTime pastStart = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            WfReqTask accepted = TimeTask(1, 1, "Q1Ende");
            accepted.Elements.Single().StartTime = pastStart;
            WfReqTask refused = TimeTask(2, 2, "Q1Ende");
            refused.Elements.Single().StartTime = pastStart;
            WfReqTask withoutEnd = TimeTask(3, 3, "Q1Ende");
            withoutEnd.Elements.Single().StartTime = pastStart;
            withoutEnd.Elements.Single().EndTime = null;
            TimeObjectNameMiddlewareClient accepting = new();
            WfHandler acceptingHandler = new() { ActTicket = new WfTicket(), MiddlewareClient = accepting };
            WfHandler refusingHandler = new()
            {
                ActTicket = new WfTicket(),
                MiddlewareClient = new TimeObjectNameMiddlewareClient(_ => Task.FromResult(new TimeObjectNameResult { Status = TimeObjectNameStatus.TooLong }))
            };

            await acceptingHandler.CheckOrGenerateTimeObjectName(accepted, TimeObjectOrigin.Requester);
            await acceptingHandler.CheckOrGenerateTimeObjectName(withoutEnd, TimeObjectOrigin.Requester);
            await refusingHandler.CheckOrGenerateTimeObjectName(refused, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(accepting.Calls.Select(call => call.StartTime), Is.EqualTo((List<DateTime?>)[null, pastStart]));
                Assert.That(accepted.Elements.Single().StartTime, Is.Null);
                Assert.That(withoutEnd.Elements.Single().StartTime, Is.EqualTo(pastStart));
                Assert.That(refused.Elements.Single().StartTime, Is.EqualTo(pastStart));
            });
        }

        [Test]
        public async Task CheckOrGenerate_KeepsTheNameOfSelectedTimeObjectsAndOfOtherTasks()
        {
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new() { ActTicket = new WfTicket(), MiddlewareClient = middlewareClient };
            WfReqTask selected = TimeTask(1, 1, "imported", timeObjId: 77);
            WfReqTask access = new() { TaskType = WfTaskType.access.ToString(), Elements = [new WfReqElement { Field = ElemFieldType.time.ToString() }] };

            TimeObjectNameResult? selectedResult = await handler.CheckOrGenerateTimeObjectName(selected, TimeObjectOrigin.Requester);
            TimeObjectNameResult? accessResult = await handler.CheckOrGenerateTimeObjectName(access, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(selectedResult, Is.Null);
                Assert.That(accessResult, Is.Null);
                Assert.That(middlewareClient.Calls, Is.Empty);
            });
        }

        [Test]
        public async Task CheckOrGenerate_KeepsARefusedNameAndFailsWithoutWorkingMiddleware()
        {
            WfReqTask task = TimeTask(1, 1, "Q1Ende");
            WfHandler refusing = new()
            {
                ActTicket = new WfTicket { Tasks = [task] },
                MiddlewareClient = new TimeObjectNameMiddlewareClient(_ => Task.FromResult(
                    new TimeObjectNameResult { Name = "Q1Ende_A", Status = TimeObjectNameStatus.TooLong }))
            };
            WfHandler failing = new() { ActTicket = new WfTicket(), MiddlewareClient = new TimeObjectNameMiddlewareClient { Fails = true } };
            WfHandler missing = new() { ActTicket = new WfTicket() };

            TimeObjectNameResult? refused = await refusing.CheckOrGenerateTimeObjectName(task, TimeObjectOrigin.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(refused?.IsUsable, Is.False);
                Assert.That(task.Elements.Single().Name, Is.EqualTo("Q1Ende"));
                Assert.ThrowsAsync<InvalidOperationException>(async () => await failing.CheckOrGenerateTimeObjectName(TimeTask(1, 1, ""), TimeObjectOrigin.Requester));
                Assert.ThrowsAsync<InvalidOperationException>(async () => await missing.CheckOrGenerateTimeObjectName(TimeTask(1, 1, ""), TimeObjectOrigin.Requester));
            });
        }

        [Test]
        public async Task CheckOrGenerate_RefusesAReversedPeriodWithoutAskingTheMiddleware()
        {
            TimeObjectNameMiddlewareClient middlewareClient = new();
            WfHandler handler = new() { ActTicket = new WfTicket(), MiddlewareClient = middlewareClient };

            TimeObjectNameResult result = await handler.CheckOrGenerateTimeObjectName("Q1Ende", kEnd, kStart, TimeObjectOrigin.Approver, null);

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.InvalidPeriod));
                Assert.That(middlewareClient.Calls, Is.Empty);
                Assert.That(TimeObjectNameMessages.Text(result, new SimulatedUserConfig()), Is.EqualTo("E5119"));
            });
        }

        [Test]
        public void Messages_NameTheReasonAndThePeriodOfTheTimeObjectInTheTicket()
        {
            SimulatedUserConfig userConfig = new();
            TimeObjectNameEntry conflict = new() { Name = "Q1Ende", StartTime = kStart, EndTime = kEnd };

            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectNameMessages.Text(new TimeObjectNameResult { Status = TimeObjectNameStatus.TooLong }, userConfig), Is.EqualTo("E5135"));
                Assert.That(TimeObjectNameMessages.Text(new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName }, userConfig), Is.EqualTo("E5137"));
                Assert.That(TimeObjectNameMessages.Text(new TimeObjectNameResult { Status = TimeObjectNameStatus.TakenWithOtherPeriod, Conflict = conflict }, userConfig),
                    Does.StartWith("E5136 time_object_in_ticket: ").And.Contain(userConfig.FormatTime(kEnd)));
                Assert.That(TimeObjectNameMessages.Text(new TimeObjectNameResult { Status = TimeObjectNameStatus.TakenWithOtherPeriod }, userConfig), Is.EqualTo("E5136"));
                Assert.That(TimeObjectNameMessages.WithLengthHint("ProjektQ1Ende", userConfig), Is.EqualTo("ProjektQ1Ende (time_object_name_too_long)"));
                Assert.That(TimeObjectNameMessages.WithLengthHint("Q1Ende", userConfig), Is.EqualTo("Q1Ende"));
                Assert.That(TimeObjectNameMessages.WithLengthHint(null, userConfig), Is.Empty);
            });
        }
    }
}
