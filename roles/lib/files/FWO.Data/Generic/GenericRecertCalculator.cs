using FWO.Basics;

namespace FWO.Data.Generic
{
    /// <summary>
    /// Recertification state of generic config items.
    /// A decision applies to the item (management and uid), not only to the version it was made for.
    /// The due date is computed from the latest decision, as the database stores no due date a client could set:
    /// <list type="bullet">
    /// <item>no decision: the initial recertification period after the item was first seen,</item>
    /// <item>recertified: the owner's recertification interval (or the general period) after the recertification,</item>
    /// <item>decertified: the decertification date, so an item that is still active stays due until it is removed
    /// from the device or recertified.</item>
    /// </list>
    /// </summary>
    public static class GenericRecertCalculator
    {
        /// <summary>
        /// Sets <see cref="GenericConfigItem.LastRecertification"/> and <see cref="GenericConfigItem.NextRecertDate"/>
        /// of all items from the latest recertification decision of each item.
        /// </summary>
        public static void ApplyRecertifications(IEnumerable<GenericConfigItem> items, IEnumerable<GenericRecertification> recertifications,
            int initialRecertPeriodDays, int recertPeriodDays)
        {
            Dictionary<(int, string), GenericRecertification> latestDecisions = [];
            foreach (GenericRecertification recertification in recertifications)
            {
                (int, string) itemKey = (recertification.MgmId, recertification.ItemUid);
                if (!latestDecisions.TryGetValue(itemKey, out GenericRecertification? latest) || IsLater(recertification, latest))
                {
                    latestDecisions[itemKey] = recertification;
                }
            }

            foreach (GenericConfigItem item in items)
            {
                latestDecisions.TryGetValue((item.MgmId, item.ItemUid), out GenericRecertification? latest);
                item.LastRecertification = latest;
                item.NextRecertDate = CalcDueDate(item, latest, initialRecertPeriodDays, recertPeriodDays);
            }
        }

        /// <summary>
        /// Due date of an item from its latest decision, see <see cref="GenericRecertCalculator"/>.
        /// </summary>
        public static DateTime CalcDueDate(GenericConfigItem item, GenericRecertification? latestDecision, int initialRecertPeriodDays, int recertPeriodDays)
        {
            if (latestDecision == null)
            {
                return item.FirstSeen.AddDays(initialRecertPeriodDays);
            }
            return latestDecision.Recertified
                ? CalcNextRecertDate(latestDecision.RecertDate, item.Owner?.RecertInterval, recertPeriodDays)
                : latestDecision.RecertDate;
        }

        /// <summary>
        /// Next due date after a recertification today: the owner's interval, or the general recertification period.
        /// </summary>
        public static DateTime CalcNextRecertDate(DateTime recertDate, int? ownerRecertInterval, int recertPeriodDays)
        {
            int intervalDays = ownerRecertInterval is > 0 ? ownerRecertInterval.Value : recertPeriodDays;
            return recertDate.AddDays(intervalDays);
        }

        /// <summary>
        /// Whether an item is due within the given number of days (overdue items included).
        /// Both instants are compared in UTC, so a local reference time gives the same result as its UTC equivalent.
        /// </summary>
        public static bool IsDueWithin(GenericConfigItem item, DateTime now, int lookAheadDays)
        {
            return item.NextRecertDate != null && FwoTime.Utc(item.NextRecertDate.Value) <= FwoTime.Utc(now).AddDays(lookAheadDays);
        }

        /// <summary>
        /// Whether an item counts as unused: last used before the cut date, or never used and first seen
        /// before the creation tolerance date. All instants are compared in UTC.
        /// </summary>
        public static bool IsUnused(GenericConfigItem item, DateTime cutDate, DateTime creationToleranceDate)
        {
            return item.LastUsed != null
                ? FwoTime.Utc(item.LastUsed.Value) <= FwoTime.Utc(cutDate)
                : FwoTime.Utc(item.FirstSeen) <= FwoTime.Utc(creationToleranceDate);
        }

        private static bool IsLater(GenericRecertification candidate, GenericRecertification current)
        {
            return candidate.RecertDate > current.RecertDate || (candidate.RecertDate == current.RecertDate && candidate.Id > current.Id);
        }
    }
}
