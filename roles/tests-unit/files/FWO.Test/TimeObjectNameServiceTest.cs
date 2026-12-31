using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests checking and generating names of new time objects against the modelling, the firewalls, the Flow catalog
    /// and the tickets.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class TimeObjectNameServiceTest
    {
        private const int kTicketCompletedState = 249;
        private const int kDoneState = 600;
        private const int kRejectedState = 610;
        private static readonly DateTime kStart = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kEnd = new(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        private static readonly DateTime kOtherStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private sealed class NameApiConnection : SimulatedApiConnection
        {
            public List<ModellingTimeObject> Modelled { get; set; } = [];
            public List<TimeObject> Firewall { get; set; } = [];
            public List<FlowTimeObject> Flow { get; set; } = [];
            public List<WfReqElement> Requested { get; set; } = [];
            public List<ImplementationTimeObject> Implemented { get; set; } = [];
            public List<string> Queries { get; } = [];
            public Dictionary<string, object?> VariablesByQuery { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                VariablesByQuery[query] = variables;
                object result = query switch
                {
                    _ when query == ModellingQueries.getTimeObjectsByNames => Modelled,
                    _ when query == ModellingQueries.getFirewallTimeObjectsByNames => Firewall,
                    _ when query == FlowQueries.getFlowTimeObjects => Flow,
                    _ when query == RequestQueries.getRequestTimeObjectsByNames => Requested,
                    _ when query == RequestQueries.getImplementationTimeObjectsByNames => Implemented,
                    _ => throw new AssertionException($"Unexpected query: {query}")
                };
                return Task.FromResult((QueryResponseType)result);
            }

            public object? Variable(string query, string name)
            {
                object? variables = VariablesByQuery.GetValueOrDefault(query);
                return variables?.GetType().GetProperty(name)?.GetValue(variables);
            }

            /// <summary>The name patterns the query was last sent with, read from the column it compares.</summary>
            public List<string?> Patterns(string query, string column = "name") =>
                Patterns(JsonSerializer.SerializeToElement(Variable(query, "names")), column);

            /// <summary>The name patterns the Flow catalog was last asked for, which takes a whole filter.</summary>
            public List<string?> FlowPatterns() =>
                Patterns(JsonSerializer.SerializeToElement(Variable(FlowQueries.getFlowTimeObjects, "where")).GetProperty("_or"), "name");

            private static List<string?> Patterns(JsonElement conditions, string column) =>
                [.. conditions.EnumerateArray().Select(condition => condition.GetProperty(column).GetProperty("_ilike").GetString())];
        }

        private static TimeObjectNameService Service(NameApiConnection api, string suffixes = "", string prefix = "", string approverPrefix = "",
            TimeZoneInfo? zone = null)
        {
            ModellingNamingConvention convention = new() { TimeObjectPrefix = prefix, TimeObjectApproverPrefix = approverPrefix };
            return new TimeObjectNameService(api, convention, TimeObjectNamingHelper.ParseSuffixes(suffixes), zone ?? TimeZoneInfo.Utc,
                kTicketCompletedState, kRejectedState);
        }

        private static TimeObjectNameParameters Request(string? name = null, TimeObjectOrigin origin = TimeObjectOrigin.Requester,
            DateTime? start = null, DateTime? end = null) =>
            new() { Name = name, Origin = origin, StartTime = start ?? kStart, EndTime = end ?? kEnd };

        [Test]
        public async Task Generate_UsesPrefixEndDateAndSuffixOfTheOrigin()
        {
            NameApiConnection api = new();
            TimeObjectNameService service = Service(api, "{\"requester\":\"_A\",\"approver\":\"_G\"}", "r", "g");

            TimeObjectNameResult requested = await service.CheckOrGenerate(Request());
            TimeObjectNameResult approved = await service.CheckOrGenerate(Request(origin: TimeObjectOrigin.Approver));

            Assert.Multiple(() =>
            {
                Assert.That(requested.Name, Is.EqualTo("r20261231_A"));
                Assert.That(requested.Status, Is.EqualTo(TimeObjectNameStatus.Free));
                Assert.That(requested.Generated, Is.True);
                Assert.That(approved.Name, Is.EqualTo("g20261231_G"));
                Assert.That(api.Patterns(ModellingQueries.getTimeObjectsByNames), Is.EqualTo((List<string?>)["%20261231%"]));
                Assert.That(api.Patterns(ModellingQueries.getFirewallTimeObjectsByNames, "time_obj_name"), Is.EqualTo((List<string?>)["%20261231%"]));
            });
        }

        [Test]
        public async Task Generate_CountsUpAgainstOtherPeriodsAndSharesTheSamePeriod()
        {
            NameApiConnection api = new()
            {
                Firewall = [new TimeObject { Name = "20261231", StartTime = kOtherStart, EndTime = kEnd }],
                Flow = [new FlowTimeObject { Name = "20261231_2", StartTime = kStart, EndTime = kEnd, ShowInRequestModule = true }]
            };

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request());

            Assert.Multiple(() =>
            {
                Assert.That(result.Name, Is.EqualTo("20261231_2"));
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.SamePeriod));
            });
        }

        /// <summary>A Flow time object takes its name as long as a request can select it; hiding it frees the name.</summary>
        [TestCase(true, FlowState.Requested, false, "20261231_2")]
        [TestCase(true, FlowState.Implemented, false, "20261231_2")]
        [TestCase(false, FlowState.Implemented, false, "20261231")]
        [TestCase(true, FlowState.Denied, false, "20261231")]
        [TestCase(true, FlowState.Implemented, true, "20261231")]
        public async Task Generate_AvoidsOnlyFlowNamesARequestCanSelect(bool shown, string state, bool removed, string expectedName)
        {
            NameApiConnection api = new()
            {
                Flow =
                [
                    new FlowTimeObject
                    {
                        Name = "20261231",
                        StartTime = kOtherStart,
                        EndTime = kEnd,
                        ShowInRequestModule = shown,
                        State = state,
                        RemovedDate = removed ? kStart : null
                    }
                ]
            };

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request());

            Assert.That(result.Name, Is.EqualTo(expectedName));
        }

        [Test]
        public async Task Generate_AvoidsModelledNamesTicketNamesAndReservedNames()
        {
            NameApiConnection api = new()
            {
                Modelled = [new ModellingTimeObject { Id = 1, Name = "20261231", StartDate = new DateOnly(2026, 7, 1), EndDate = new DateOnly(2026, 12, 31) }],
                Requested = [new WfReqElement { Name = "20261231_2", StartTime = kOtherStart, EndTime = kEnd }]
            };
            TimeObjectNameParameters parameters = Request();
            parameters.TicketId = 7;
            parameters.ReservedNames = [new TimeObjectNameEntry { Name = "20261231_3", StartTime = null, EndTime = kEnd }];

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(parameters);

            Assert.Multiple(() =>
            {
                Assert.That(result.Name, Is.EqualTo("20261231_4"));
                Assert.That(api.Variable(RequestQueries.getRequestTimeObjectsByNames, "excludeTicketId"), Is.EqualTo(7L));
                Assert.That(api.Variable(RequestQueries.getRequestTimeObjectsByNames, "ticketCompletedState"), Is.EqualTo(kTicketCompletedState));
                Assert.That(api.Variable(RequestQueries.getImplementationTimeObjectsByNames, "excludeTicketId"), Is.EqualTo(7L));
                Assert.That(api.Variable(RequestQueries.getImplementationTimeObjectsByNames, "ticketCompletedState"), Is.EqualTo(kTicketCompletedState));
            });
        }

        [Test]
        public async Task Generate_NamesAnOpenEndByItsStartDateAndRefusesAPeriodWithoutBounds()
        {
            NameApiConnection api = new();
            TimeObjectNameService service = Service(api);

            TimeObjectNameResult openEnd = await service.CheckOrGenerate(new TimeObjectNameParameters { StartTime = kStart });
            TimeObjectNameResult noBounds = await service.CheckOrGenerate(new TimeObjectNameParameters());

            Assert.Multiple(() =>
            {
                Assert.That(openEnd.Name, Is.EqualTo("20260701-"));
                Assert.That(noBounds.Status, Is.EqualTo(TimeObjectNameStatus.NoFreeName));
                Assert.That(noBounds.Name, Is.Empty);
            });
        }

        [Test]
        public async Task Generate_ReturnsNoFreeNameIfDateAndSuffixLeaveNoRoom()
        {
            TimeObjectNameResult result = await Service(new NameApiConnection(), "{\"requester\":\"_request\"}").CheckOrGenerate(Request());
            Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.NoFreeName));
        }

        [Test]
        public async Task Generate_TakesTheLastValidDayOnTheCalendarOfTheInstallation()
        {
            TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            DateTime midnightInBerlin = new(2026, 12, 31, 23, 0, 0, DateTimeKind.Utc);
            DateTime lateEveningInBerlin = new(2026, 12, 31, 22, 59, 0, DateTimeKind.Utc);
            TimeObjectNameService service = Service(new NameApiConnection(), zone: berlin);

            TimeObjectNameResult exclusiveEnd = await service.CheckOrGenerate(Request(end: midnightInBerlin));
            TimeObjectNameResult inclusiveEnd = await service.CheckOrGenerate(Request(end: lateEveningInBerlin));

            Assert.Multiple(() =>
            {
                Assert.That(exclusiveEnd.Name, Is.EqualTo("20261231"));
                Assert.That(inclusiveEnd.Name, Is.EqualTo("20261231"));
            });
        }

        [Test]
        public async Task Generate_ForTheModellingIgnoresTheNameTheSuffixAndTheOwnTimeObject()
        {
            NameApiConnection api = new()
            {
                Modelled = [new ModellingTimeObject { Id = 3, Name = "20261231", EndDate = new DateOnly(2026, 12, 31) }],
                Firewall = [new TimeObject { Name = "20261231", StartTime = kOtherStart, EndTime = kEnd }]
            };
            TimeObjectNameParameters parameters = Request("ignored", TimeObjectOrigin.Modelling);
            parameters.ModellingTimeObjectId = 3;

            TimeObjectNameResult result = await Service(api, "{\"requester\":\"_A\"}").CheckOrGenerate(parameters);

            Assert.That(result.Name, Is.EqualTo("20261231"));
        }

        [Test]
        public async Task CheckOrGenerate_RefusesAReversedPeriodWithoutReadingNames()
        {
            NameApiConnection api = new();

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request(start: kEnd, end: kStart));

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.InvalidPeriod));
                Assert.That(api.VariablesByQuery, Is.Empty);
            });
        }

        [Test]
        public async Task Check_AddsTheSuffixAndRefusesTooLongNames()
        {
            NameApiConnection api = new();
            TimeObjectNameService service = Service(api, "{\"requester\":\"_A\"}");

            TimeObjectNameResult fits = await service.CheckOrGenerate(Request(" Q1Ende "));
            TimeObjectNameResult tooLong = await service.CheckOrGenerate(Request("ProjektQ1x"));

            Assert.Multiple(() =>
            {
                Assert.That(fits.Name, Is.EqualTo("Q1Ende_A"));
                Assert.That(fits.Status, Is.EqualTo(TimeObjectNameStatus.Free));
                Assert.That(fits.Generated, Is.False);
                Assert.That(tooLong.Name, Is.EqualTo("ProjektQ1x_A"));
                Assert.That(tooLong.Status, Is.EqualTo(TimeObjectNameStatus.TooLong));
            });
        }

        private static IEnumerable<TestCaseData> SourcesWithATakenName()
        {
            yield return new TestCaseData(new NameApiConnection
            {
                Firewall = [new TimeObject { Name = "Q1Ende", StartTime = kOtherStart, EndTime = kEnd }]
            }).SetArgDisplayNames("firewall");
            yield return new TestCaseData(new NameApiConnection
            {
                Flow = [new FlowTimeObject { Name = "Q1Ende", StartTime = kOtherStart, EndTime = kEnd, ShowInRequestModule = true }]
            }).SetArgDisplayNames("Flow catalog");
            yield return new TestCaseData(new NameApiConnection
            {
                Modelled = [new ModellingTimeObject { Id = 1, Name = "Q1Ende", StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2026, 12, 31) }]
            }).SetArgDisplayNames("modelling");
            yield return new TestCaseData(new NameApiConnection
            {
                Requested = [new WfReqElement { Name = "Q1Ende", StartTime = kOtherStart, EndTime = kEnd }]
            }).SetArgDisplayNames("request task");
            yield return new TestCaseData(new NameApiConnection
            {
                Implemented =
                [
                    new ImplementationTimeObject
                    {
                        Name = "Q1Ende",
                        StartTime = kOtherStart,
                        EndTime = kEnd,
                        Task = new ImplementationTimeObjectTask
                        {
                            ReqTask = new ImplementationTimeObjectRequest { Ticket = new ImplementationTimeObjectTicket() }
                        }
                    }
                ]
            }).SetArgDisplayNames("implementation task");
        }

        /// <summary>
        /// The names are read with the rights of the middleware, so the caller learns that a name is taken, but nothing about
        /// the time object that has it, which can belong to a management hidden from the caller.
        /// </summary>
        [TestCaseSource(nameof(SourcesWithATakenName))]
        public async Task Check_RefusesATakenNameWithoutTellingWhichTimeObjectHasIt(object apiConnection)
        {
            TimeObjectNameResult result = await Service((NameApiConnection)apiConnection).CheckOrGenerate(Request("Q1Ende"));

            Assert.Multiple(() =>
            {
                Assert.That(result.Name, Is.EqualTo("Q1Ende"));
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.TakenWithOtherPeriod));
                Assert.That(result.IsUsable, Is.False);
                Assert.That(result.Conflict, Is.Null);
            });
        }

        [Test]
        public async Task Check_MatchesWildcardCharactersLiterally()
        {
            NameApiConnection api = new();

            await Service(api).CheckOrGenerate(Request("a_b%c\\"));

            Assert.That(api.FlowPatterns(), Is.EqualTo((List<string?>)["a\\_b\\%c\\\\"]));
        }

        /// <summary>The management has not been imported since the tasks were finished.</summary>
        [TestCase(kTicketCompletedState - 1, false, "20261231_2", TestName = "Generate_AvoidsNamesGivenInThePlanningOfAnOpenTicket")]
        [TestCase(kTicketCompletedState, true, "20261231_2", TestName = "Generate_AvoidsNamesOfAnImplementedTicketNotImportedYet")]
        [TestCase(kDoneState, true, "20261231_2", TestName = "Generate_AvoidsNamesOfADoneTicketNotImportedYet")]
        [TestCase(kRejectedState, true, "20261231", TestName = "Generate_ReusesNamesOfATicketRejectedAfterThePlanningAtOnce")]
        public async Task Generate_TakesTheNamesOfImplementationTasksIntoAccount(int state, bool finished, string expectedName)
        {
            NameApiConnection api = new()
            {
                Implemented =
                [
                    new ImplementationTimeObject
                    {
                        Name = "20261231",
                        StartTime = kOtherStart,
                        EndTime = kEnd,
                        Task = new ImplementationTimeObjectTask
                        {
                            StateId = state,
                            Stop = finished ? kStart : null,
                            Management = new ImplementationTimeObjectManagement(),
                            ReqTask = new ImplementationTimeObjectRequest { Ticket = new ImplementationTimeObjectTicket { StateId = state } }
                        }
                    }
                ]
            };

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request());

            Assert.That(result.Name, Is.EqualTo(expectedName));
        }

        [Test]
        public async Task Preload_AsksEverySourceOnceForManyNames()
        {
            NameApiConnection api = new() { Firewall = [new TimeObject { Name = "NAME5", StartTime = kOtherStart, EndTime = kEnd }] };
            TimeObjectNameService service = Service(api);
            List<TimeObjectNameParameters> requests = [.. Enumerable.Range(1, 20).Select(number => Request($"name{number}")), Request(), new()];

            await service.Preload(requests);
            int queriesOfPreload = api.Queries.Count;
            List<TimeObjectNameResult> results = [];
            foreach (TimeObjectNameParameters request in requests)
            {
                results.Add(await service.CheckOrGenerate(request));
            }

            Assert.Multiple(() =>
            {
                Assert.That(queriesOfPreload, Is.EqualTo(5));
                Assert.That(api.Queries, Has.Count.EqualTo(5));
                Assert.That(api.FlowPatterns(), Has.Count.EqualTo(21));
                Assert.That(results.Where(result => !result.IsUsable).Select(result => result.Name), Is.EqualTo((List<string>)["name5", ""]));
            });
        }

        [Test]
        public async Task Preload_SplitsVeryManyNamesIntoSeveralQueries()
        {
            NameApiConnection api = new();
            int nameCount = TimeObjectNameService.kMaxPatternsPerQuery + 1;

            await Service(api).Preload([.. Enumerable.Range(1, nameCount).Select(number => Request($"name{number}"))]);

            Assert.Multiple(() =>
            {
                Assert.That(api.Queries.Count(query => query == RequestQueries.getRequestTimeObjectsByNames), Is.EqualTo(2));
                Assert.That(api.Patterns(RequestQueries.getRequestTimeObjectsByNames), Is.EqualTo((List<string?>)[$"name{nameCount}"]));
            });
        }
    }
}
