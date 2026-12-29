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
    /// time objects. Taken names come from the modelling, the firewalls, the Flow catalog and the tickets, see
    /// <see cref="TimeObjectNameRegistry"/>. Runs with the rights of the middleware, which may read all of them.
    /// </summary>
    /// <param name="apiConnection">Connection to the API, with read access to all four sources.</param>
    /// <param name="convention">Naming convention with prefixes and date format.</param>
    /// <param name="originSuffixes">The configured origin suffixes, see <see cref="TimeObjectNamingHelper.ParseSuffixes"/>.</param>
    /// <param name="installationZone">Zone whose calendar gives the dates in generated names.</param>
    public class TimeObjectNameService(ApiConnection apiConnection, ModellingNamingConvention convention,
        IReadOnlyDictionary<string, string> originSuffixes, TimeZoneInfo installationZone)
    {
        private const string kLikeWildcard = "%";
        private const string kLikeSingleWildcard = "_";
        private const string kLikeEscape = "\\";

        private readonly Dictionary<(string Pattern, long ExcludedTicketId), StoredTimeObjectNames> storedNamesCache = [];

        /// <summary>The stored time objects whose names match a pattern: the modelled ones and all others.</summary>
        private sealed record StoredTimeObjectNames(List<ModellingTimeObject> Modelled, List<TimeObjectNameEntry> Others);

        /// <summary>
        /// Checks the entered name, or generates one if none is entered. Names of the modelling are always generated.
        /// </summary>
        /// <param name="parameters">Name, period, origin and the names that do not count or are reserved.</param>
        public async Task<TimeObjectNameResult> CheckOrGenerate(TimeObjectNameParameters parameters)
        {
            if (parameters.StartTime > parameters.EndTime)
            {
                return new TimeObjectNameResult { Name = parameters.Name?.Trim() ?? "", Status = TimeObjectNameStatus.InvalidPeriod };
            }
            string enteredName = parameters.Name?.Trim() ?? "";
            if (enteredName.Length == 0 || parameters.Origin == TimeObjectOrigin.Modelling)
            {
                return await Generate(parameters);
            }
            return await Check(enteredName, parameters);
        }

        private async Task<TimeObjectNameResult> Check(string enteredName, TimeObjectNameParameters parameters)
        {
            string name = TimeObjectNamingHelper.BuildDisplayName(enteredName, parameters.Origin, originSuffixes);
            if (ModellingTimeObjectNaming.IsTooLong(name))
            {
                return new TimeObjectNameResult { Name = name, Status = TimeObjectNameStatus.TooLong };
            }
            TimeObjectNameRegistry registry = await LoadRegistry(EscapeLike(name), parameters);
            return registry.Check(name, parameters.StartTime, parameters.EndTime);
        }

        private async Task<TimeObjectNameResult> Generate(TimeObjectNameParameters parameters)
        {
            TimeObjectNameParts? parts = ModellingTimeObjectNaming.NameParts(StartDate(parameters.StartTime), EndDate(parameters.EndTime),
                Prefix(parameters.Origin), Suffix(parameters.Origin), convention);
            if (parts == null)
            {
                return new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName };
            }
            TimeObjectNameRegistry registry = await LoadRegistry(kLikeWildcard + EscapeLike(parts.DatePart) + kLikeWildcard, parameters);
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

        private async Task<TimeObjectNameRegistry> LoadRegistry(string pattern, TimeObjectNameParameters parameters)
        {
            StoredTimeObjectNames stored = await LoadStoredNames(pattern, parameters.TicketId ?? 0);
            List<TimeObjectNameEntry> modelled = [.. stored.Modelled
                .Where(timeObject => timeObject.Id != parameters.ModellingTimeObjectId)
                .Select(ToEntry)];
            List<TimeObjectNameEntry> others = [.. stored.Others, .. parameters.ReservedNames];
            return new TimeObjectNameRegistry(parameters.Origin == TimeObjectOrigin.Modelling, modelled,
                stored.Modelled.Select(timeObject => timeObject.Name), others.Where(entry => !string.IsNullOrWhiteSpace(entry.Name)));
        }

        /// <summary>
        /// Loads the stored names matching the pattern, once per pattern and ticket: a request with several time objects
        /// ending on the same day reads them only once.
        /// </summary>
        private async Task<StoredTimeObjectNames> LoadStoredNames(string pattern, long excludedTicketId)
        {
            if (storedNamesCache.TryGetValue((pattern, excludedTicketId), out StoredTimeObjectNames? cached))
            {
                return cached;
            }
            List<ModellingTimeObject> modelledObjects = await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(
                ModellingQueries.getTimeObjectsByName, new { pattern });
            List<TimeObject> firewallObjects = await apiConnection.SendQueryAsync<List<TimeObject>>(
                ModellingQueries.getFirewallTimeObjectsByName, new { pattern });
            List<FlowTimeObject> flowObjects = await apiConnection.SendQueryAsync<List<FlowTimeObject>>(
                FlowQueries.getFlowTimeObjectsByName, new { pattern });
            List<WfReqElement> requestElements = await apiConnection.SendQueryAsync<List<WfReqElement>>(
                RequestQueries.getRequestTimeObjectsByName, new { pattern, excludeTicketId = excludedTicketId });
            StoredTimeObjectNames stored = new(modelledObjects,
            [
                .. firewallObjects.Select(timeObject => Entry(timeObject.Name, timeObject.StartTime, timeObject.EndTime)),
                .. flowObjects.Select(timeObject => Entry(timeObject.Name, timeObject.StartTime, timeObject.EndTime)),
                .. requestElements.Select(element => Entry(element.Name, element.StartTime, element.EndTime))
            ]);
            storedNamesCache[(pattern, excludedTicketId)] = stored;
            return stored;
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

        /// <summary>
        /// The last day of the validity, on the calendar of the installation: an end at midnight belongs to the day before.
        /// </summary>
        private DateOnly? EndDate(DateTime? end)
        {
            if (end is not DateTime instant)
            {
                return null;
            }
            DateTime clock = FwoTime.Local(instant, installationZone);
            DateOnly day = DateOnly.FromDateTime(clock);
            return clock.TimeOfDay == TimeSpan.Zero ? day.AddDays(-1) : day;
        }

        /// <summary>Escapes the characters that are wildcards in a LIKE pattern, so that the text matches as it is.</summary>
        private static string EscapeLike(string text) =>
            text.Replace(kLikeEscape, kLikeEscape + kLikeEscape)
                .Replace(kLikeWildcard, kLikeEscape + kLikeWildcard)
                .Replace(kLikeSingleWildcard, kLikeEscape + kLikeSingleWildcard);
    }
}
