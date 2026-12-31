using FWO.Basics;
using FWO.Data.Middleware;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Decides which time object names are taken.
    /// In the workflow, the name of a modelled time object is always taken, because the modelling may change its period
    /// later; any other name is taken by a time object with another period and shared by time objects with the same
    /// period, as Check Point uses an existing time object with the same period.
    /// In the modelling, the name of another modelled time object is taken, and so is every other name that no modelled
    /// time object has, whatever its period; the modelling takes over time objects with the same period itself.
    /// </summary>
    public sealed class TimeObjectNameRegistry
    {
        private readonly bool forModelling;
        private readonly ILookup<string, TimeObjectNameEntry> modelled;
        private readonly HashSet<string> allModelledNames;
        private readonly ILookup<string, TimeObjectNameEntry> others;

        /// <summary>Creates the registry from the names found.</summary>
        /// <param name="forModelling">Whether the name is for a modelled time object.</param>
        /// <param name="modelled">The modelled time objects, without the one that is renamed.</param>
        /// <param name="allModelledNames">The names of all modelled time objects, including the one that is renamed.</param>
        /// <param name="others">Time objects on the firewalls, in the Flow catalog, in tickets and new ones of the same ticket.</param>
        public TimeObjectNameRegistry(bool forModelling, IEnumerable<TimeObjectNameEntry> modelled, IEnumerable<string> allModelledNames,
            IEnumerable<TimeObjectNameEntry> others)
        {
            this.forModelling = forModelling;
            this.modelled = ByName(modelled);
            this.allModelledNames = new(allModelledNames, StringComparer.OrdinalIgnoreCase);
            this.others = ByName(others);
        }

        private static ILookup<string, TimeObjectNameEntry> ByName(IEnumerable<TimeObjectNameEntry> entries) =>
            entries.ToLookup(entry => entry.Name.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a time object with the given period may not get the name.</summary>
        /// <param name="name">The name.</param>
        /// <param name="start">Start of the validity of the time object, null for "immediately".</param>
        /// <param name="end">End of the validity of the time object, null for "never ends".</param>
        public bool IsTaken(string name, DateTime? start, DateTime? end) => Conflict(name, start, end) != null;

        /// <summary>Checks a name for a time object with the given period.</summary>
        /// <param name="name">The name, including the origin suffix.</param>
        /// <param name="start">Start of the validity of the time object, null for "immediately".</param>
        /// <param name="end">End of the validity of the time object, null for "never ends".</param>
        public TimeObjectNameResult Check(string name, DateTime? start, DateTime? end)
        {
            TimeObjectNameEntry? conflict = Conflict(name, start, end);
            if (conflict != null)
            {
                return new TimeObjectNameResult { Name = name, Status = TimeObjectNameStatus.TakenWithOtherPeriod, Conflict = conflict };
            }
            bool shared = others[name.Trim()].Any();
            return new TimeObjectNameResult { Name = name, Status = shared ? TimeObjectNameStatus.SamePeriod : TimeObjectNameStatus.Free };
        }

        /// <summary>Whether two periods are the same to the minute, as Check Point compares them.</summary>
        /// <param name="entry">The time object with its period.</param>
        /// <param name="start">Start of the other period, null for "immediately".</param>
        /// <param name="end">End of the other period, null for "never ends".</param>
        public static bool SamePeriod(TimeObjectNameEntry entry, DateTime? start, DateTime? end) =>
            SameMinute(entry.StartTime, start) && SameMinute(entry.EndTime, end);

        private TimeObjectNameEntry? Conflict(string name, DateTime? start, DateTime? end)
        {
            TimeObjectNameEntry? modelledEntry = modelled[name.Trim()].FirstOrDefault();
            if (modelledEntry != null)
            {
                return modelledEntry;
            }
            return forModelling
                ? others[name.Trim()].FirstOrDefault(entry => !allModelledNames.Contains(entry.Name))
                : others[name.Trim()].FirstOrDefault(entry => !SamePeriod(entry, start, end));
        }

        private static bool SameMinute(DateTime? left, DateTime? right)
        {
            if (left == null || right == null)
            {
                return left == right;
            }
            return ToMinute(FwoTime.Utc(left.Value)) == ToMinute(FwoTime.Utc(right.Value));
        }

        private static DateTime ToMinute(DateTime instant) =>
            new(instant.Year, instant.Month, instant.Day, instant.Hour, instant.Minute, 0, DateTimeKind.Utc);
    }
}
