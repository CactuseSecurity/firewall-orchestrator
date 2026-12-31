using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Checks and generates the names of new time objects, so that they fit Check Point and do not collide with other
    /// time objects. Taken are the names of time objects in the modelling and on the firewalls, of those a request can
    /// select from the Flow catalog, of open tickets, and of implemented tasks no import has seen yet, see
    /// <see cref="TimeObjectNameRegistry"/>. Runs with the rights of the middleware, which may read all of them.
    /// </summary>
    /// <param name="apiConnection">Connection to the API, with read access to all sources.</param>
    /// <param name="convention">Naming convention with prefixes and date format.</param>
    /// <param name="originSuffixes">The configured origin suffixes, see <see cref="TimeObjectNamingHelper.ParseSuffixes"/>.</param>
    /// <param name="installationZone">Zone whose calendar gives the dates in generated names.</param>
    /// <param name="ticketCompletedState">Lowest state of a completed ticket; tickets below it are open.</param>
    /// <param name="rejectedTaskState">State of a rejected implementation task, see <see cref="ImplementationTimeObject.TakesName"/>.</param>
    public class TimeObjectNameService(ApiConnection apiConnection, ModellingNamingConvention convention,
        IReadOnlyDictionary<string, string> originSuffixes, TimeZoneInfo installationZone, int ticketCompletedState, int? rejectedTaskState)
    {
        /// <summary>Most name patterns in one query, so that a request with many time objects does not build a huge one.</summary>
        public const int kMaxPatternsPerQuery = 100;

        private readonly Dictionary<long, StoredTimeObjectNames> storedNamesByExcludedTicket = [];

        /// <summary>The names loaded so far: the patterns they were loaded for, the modelled time objects and all others.</summary>
        private sealed record StoredTimeObjectNames(HashSet<string> Patterns, List<ModellingTimeObject> Modelled, List<TimeObjectNameEntry> Others);

        /// <summary>
        /// Loads the stored names for several names at once. The following calls of <see cref="CheckOrGenerate"/> for them
        /// need no further queries.
        /// </summary>
        /// <param name="parameters">The names that will be checked or generated, all of the same ticket.</param>
        public async Task Preload(IReadOnlyCollection<TimeObjectNameParameters> parameters)
        {
            foreach (IGrouping<long, TimeObjectNameParameters> ticketParameters in parameters.GroupBy(entry => entry.TicketId ?? 0))
            {
                await LoadStoredNames(ticketParameters.Select(Pattern).OfType<string>(), ticketParameters.Key);
            }
        }

        /// <summary>
        /// Checks the entered name, or generates one if none is entered. Names of the modelling are always generated.
        /// For a taken name the result does not tell which time object has it, as the names are read with the rights of the
        /// middleware and not with those of the caller.
        /// </summary>
        /// <param name="parameters">Name, period, origin and the names that do not count or are reserved.</param>
        public async Task<TimeObjectNameResult> CheckOrGenerate(TimeObjectNameParameters parameters)
        {
            if (parameters.StartTime > parameters.EndTime)
            {
                return new TimeObjectNameResult { Name = parameters.Name?.Trim() ?? "", Status = TimeObjectNameStatus.InvalidPeriod };
            }
            return IsGenerated(parameters) ? await Generate(parameters) : await Check(parameters);
        }

        private static bool IsGenerated(TimeObjectNameParameters parameters) =>
            string.IsNullOrWhiteSpace(parameters.Name) || parameters.Origin == TimeObjectOrigin.Modelling;

        private async Task<TimeObjectNameResult> Check(TimeObjectNameParameters parameters)
        {
            string name = EnteredName(parameters);
            if (ModellingTimeObjectNaming.IsTooLong(name))
            {
                return new TimeObjectNameResult { Name = name, Status = TimeObjectNameStatus.TooLong };
            }
            TimeObjectNameRegistry registry = await LoadRegistry(parameters);
            TimeObjectNameResult result = registry.Check(name, parameters.StartTime, parameters.EndTime);
            // the caller may not be allowed to see the time object that has the name, e.g. on a hidden management
            result.Conflict = null;
            return result;
        }

        private async Task<TimeObjectNameResult> Generate(TimeObjectNameParameters parameters)
        {
            TimeObjectNameParts? parts = NameParts(parameters);
            if (parts == null)
            {
                return new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName };
            }
            TimeObjectNameRegistry registry = await LoadRegistry(parameters);
            string? name = ModellingTimeObjectNaming.FreeName(parts,
                candidate => registry.IsTaken(candidate, parameters.StartTime, parameters.EndTime));
            if (name == null)
            {
                return new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName };
            }
            TimeObjectNameResult result = registry.Check(name, parameters.StartTime, parameters.EndTime);
            result.Generated = true;
            return result;
        }

        /// <summary>The entered name with the origin suffix it is stored with.</summary>
        private string EnteredName(TimeObjectNameParameters parameters) =>
            TimeObjectNamingHelper.BuildDisplayName(parameters.Name?.Trim(), parameters.Origin, originSuffixes);

        /// <summary>The parts of a generated name; null for a period without bounds.</summary>
        private TimeObjectNameParts? NameParts(TimeObjectNameParameters parameters) =>
            ModellingTimeObjectNaming.NameParts(StartDate(parameters.StartTime), EndDate(parameters.EndTime),
                Prefix(parameters.Origin), Suffix(parameters.Origin), convention);

        /// <summary>
        /// The pattern of the stored names that matter: the entered name, or every name with the date part of a generated
        /// one. Null if no name can be generated.
        /// </summary>
        private string? Pattern(TimeObjectNameParameters parameters)
        {
            if (!IsGenerated(parameters))
            {
                return WfObjectSearch.ToExactPattern(EnteredName(parameters));
            }
            return NameParts(parameters) is { } parts ? WfObjectSearch.ToContainsPattern(parts.DatePart) : null;
        }

        private async Task<TimeObjectNameRegistry> LoadRegistry(TimeObjectNameParameters parameters)
        {
            // names loaded for other time objects do no harm, as the registry compares whole names
            List<string> patterns = [.. new List<string?> { Pattern(parameters) }.OfType<string>()];
            StoredTimeObjectNames stored = await LoadStoredNames(patterns, parameters.TicketId ?? 0);
            return new TimeObjectNameRegistry(parameters.Origin == TimeObjectOrigin.Modelling,
                stored.Modelled.Where(timeObject => timeObject.Id != parameters.ModellingTimeObjectId).Select(ToEntry),
                stored.Modelled.Select(timeObject => timeObject.Name),
                stored.Others.Concat(parameters.ReservedNames).Where(entry => !string.IsNullOrWhiteSpace(entry.Name)));
        }

        /// <summary>
        /// Loads the stored names matching the patterns that are not loaded yet, with one query per source for up to
        /// <see cref="kMaxPatternsPerQuery"/> patterns, and returns all names loaded for the ticket.
        /// </summary>
        private async Task<StoredTimeObjectNames> LoadStoredNames(IEnumerable<string> patterns, long excludeTicketId)
        {
            if (!storedNamesByExcludedTicket.TryGetValue(excludeTicketId, out StoredTimeObjectNames? stored))
            {
                stored = new StoredTimeObjectNames([], [], []);
                storedNamesByExcludedTicket[excludeTicketId] = stored;
            }
            List<string> missingPatterns = [.. patterns.Distinct().Where(pattern => !stored.Patterns.Contains(pattern))];
            foreach (string[] chunk in missingPatterns.Chunk(kMaxPatternsPerQuery))
            {
                var names = chunk.Select(pattern => new { name = new { _ilike = pattern } }).ToList();
                stored.Modelled.AddRange(await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsByNames, new { names }));
                stored.Others.AddRange(await LoadOtherNames(chunk, excludeTicketId));
                stored.Patterns.UnionWith(chunk);
            }
            return stored;
        }

        private async Task<List<TimeObjectNameEntry>> LoadOtherNames(string[] patterns, long excludeTicketId)
        {
            var firewallNames = patterns.Select(pattern => new { time_obj_name = new { _ilike = pattern } }).ToList();
            var names = patterns.Select(pattern => new { name = new { _ilike = pattern } }).ToList();
            List<TimeObject> firewallObjects = await apiConnection.SendQueryAsync<List<TimeObject>>(
                ModellingQueries.getFirewallTimeObjectsByNames, new { names = firewallNames });
            List<FlowTimeObject> flowObjects = await apiConnection.SendQueryAsync<List<FlowTimeObject>>(
                FlowQueries.getFlowTimeObjects, new { where = new { _or = names } });
            List<WfReqElement> requestElements = await apiConnection.SendQueryAsync<List<WfReqElement>>(
                RequestQueries.getRequestTimeObjectsByNames, new { names, excludeTicketId, ticketCompletedState });
            List<ImplementationTimeObject> implementationElements = await apiConnection.SendQueryAsync<List<ImplementationTimeObject>>(
                RequestQueries.getImplementationTimeObjectsByNames, new { names, excludeTicketId, ticketCompletedState });
            return
            [
                .. firewallObjects.Select(timeObject => Entry(timeObject.Name, timeObject.StartTime, timeObject.EndTime)),
                .. flowObjects.Where(FlowObjectEligibility.IsRequestable).Select(timeObject => Entry(timeObject.Name, timeObject.StartTime, timeObject.EndTime)),
                .. requestElements.Select(element => Entry(element.Name, element.StartTime, element.EndTime)),
                .. implementationElements.Where(element => element.TakesName(ticketCompletedState, rejectedTaskState))
                    .Select(element => Entry(element.Name, element.StartTime, element.EndTime))
            ];
        }

        private TimeObjectNameEntry ToEntry(ModellingTimeObject timeObject) =>
            Entry(timeObject.Name, timeObject.StartInstant(installationZone), timeObject.EndInstant(installationZone));

        private static TimeObjectNameEntry Entry(string? name, DateTime? start, DateTime? end) =>
            new() { Name = name ?? "", StartTime = start, EndTime = end };

        private string Prefix(TimeObjectOrigin origin) =>
            origin == TimeObjectOrigin.Approver ? convention.TimeObjectApproverPrefix : convention.TimeObjectPrefix;

        private string Suffix(TimeObjectOrigin origin) =>
            origin != TimeObjectOrigin.Modelling && originSuffixes.TryGetValue(origin.ToString().ToLowerInvariant(), out string? suffix)
                ? suffix
                : "";

        /// <summary>The day the validity starts, on the calendar of the installation.</summary>
        private DateOnly? StartDate(DateTime? start) =>
            start is DateTime instant ? DateOnly.FromDateTime(FwoTime.Local(instant, installationZone)) : null;

        /// <summary>The last day of the validity, on the calendar of the installation.</summary>
        private DateOnly? EndDate(DateTime? end) =>
            end is DateTime instant ? DateOnly.FromDateTime(TimeObjectPeriodHelper.OnLastValidDay(FwoTime.Local(instant, installationZone))) : null;
    }
}
