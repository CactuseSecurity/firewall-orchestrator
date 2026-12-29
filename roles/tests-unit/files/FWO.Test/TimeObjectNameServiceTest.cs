using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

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
        private static readonly DateTime kStart = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kEnd = new(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        private static readonly DateTime kOtherStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private sealed class NameApiConnection : SimulatedApiConnection
        {
            public List<ModellingTimeObject> Modelled { get; set; } = [];
            public List<TimeObject> Firewall { get; set; } = [];
            public List<FlowTimeObject> Flow { get; set; } = [];
            public List<WfReqElement> Requested { get; set; } = [];
            public Dictionary<string, object?> VariablesByQuery { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                VariablesByQuery[query] = variables;
                object result = query switch
                {
                    _ when query == ModellingQueries.getTimeObjectsByName => Modelled,
                    _ when query == ModellingQueries.getFirewallTimeObjectsByName => Firewall,
                    _ when query == FlowQueries.getFlowTimeObjectsByName => Flow,
                    _ when query == RequestQueries.getRequestTimeObjectsByName => Requested,
                    _ => throw new AssertionException($"Unexpected query: {query}")
                };
                return Task.FromResult((QueryResponseType)result);
            }

            public object? Variable(string query, string name)
            {
                object? variables = VariablesByQuery.GetValueOrDefault(query);
                return variables?.GetType().GetProperty(name)?.GetValue(variables);
            }
        }

        private static TimeObjectNameService Service(NameApiConnection api, string suffixes = "", string prefix = "", string approverPrefix = "",
            TimeZoneInfo? zone = null)
        {
            ModellingNamingConvention convention = new() { TimeObjectPrefix = prefix, TimeObjectApproverPrefix = approverPrefix };
            return new TimeObjectNameService(api, convention, TimeObjectNamingHelper.ParseSuffixes(suffixes), zone ?? TimeZoneInfo.Utc);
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
                Assert.That(api.Variable(ModellingQueries.getTimeObjectsByName, "pattern"), Is.EqualTo("%20261231%"));
            });
        }

        [Test]
        public async Task Generate_CountsUpAgainstOtherPeriodsAndSharesTheSamePeriod()
        {
            NameApiConnection api = new()
            {
                Firewall = [new TimeObject { Name = "20261231", StartTime = kOtherStart, EndTime = kEnd }],
                Flow = [new FlowTimeObject { Name = "20261231_2", StartTime = kStart, EndTime = kEnd }]
            };

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request());

            Assert.Multiple(() =>
            {
                Assert.That(result.Name, Is.EqualTo("20261231_2"));
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.SamePeriod));
            });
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
                Assert.That(api.Variable(RequestQueries.getRequestTimeObjectsByName, "excludeTicketId"), Is.EqualTo(7L));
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

        [Test]
        public async Task Check_ReportsTheTimeObjectWithAnotherPeriod()
        {
            NameApiConnection api = new() { Firewall = [new TimeObject { Name = "Q1Ende", StartTime = kOtherStart, EndTime = kEnd }] };

            TimeObjectNameResult result = await Service(api).CheckOrGenerate(Request("Q1Ende"));

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(TimeObjectNameStatus.TakenWithOtherPeriod));
                Assert.That(result.Conflict?.StartTime, Is.EqualTo(kOtherStart));
                Assert.That(result.IsUsable, Is.False);
            });
        }

        [Test]
        public async Task Check_MatchesWildcardCharactersLiterally()
        {
            NameApiConnection api = new();

            await Service(api).CheckOrGenerate(Request("a_b%c\\"));

            Assert.That(api.Variable(FlowQueries.getFlowTimeObjectsByName, "pattern"), Is.EqualTo("a\\_b\\%c\\\\"));
        }
    }
}
