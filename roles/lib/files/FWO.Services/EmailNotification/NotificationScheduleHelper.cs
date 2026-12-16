using FWO.Basics;
using FWO.Data;

namespace FWO.Services
{
    /// <summary>
    /// Evaluates notification schedules against the current date.
    /// </summary>
    public static class NotificationScheduleHelper
    {
        /// <summary>
        /// Returns whether the notification is due for sending at the current time.
        /// </summary>
        /// <param name="owner">Owner context used for owner-based deadlines.</param>
        /// <param name="extDeadline">External deadline date, for example a request creation time.</param>
        /// <param name="notification">Notification to evaluate.</param>
        /// <param name="zone">Installation zone used to determine the notification day.</param>
        /// <param name="clock">Optional source of UTC instants.</param>
        /// <returns>True when the notification should be sent now.</returns>
        public static bool IsNotificationDue(FwoOwner? owner, DateTime? extDeadline, FwoNotification notification, TimeZoneInfo? zone = null, TimeProvider? clock = null)
        {
            if (!notification.Active)
            {
                return false;
            }

            if (notification.Deadline == NotificationDeadline.None)
            {
                return true;
            }

            zone ??= TimeZoneInfo.Utc;
            DateTime today = TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone).Date;
            DateTime? lastSent = notification.LastSent is DateTime sent ? FwoTime.Local(sent, zone).Date : null;
            if (extDeadline is DateTime instant && instant.Kind != DateTimeKind.Unspecified)
            {
                extDeadline = FwoTime.Local(instant, zone);
            }
            if (notification.Deadline == NotificationDeadline.RequestDate
                && extDeadline?.Date == today
                && notification.OffsetBeforeDeadline == 0)
            {
                return lastSent == null || lastSent.Value.Date < today;
            }

            DateTime deadline = GetDeadlineDate(notification.Deadline, owner, extDeadline, today);
            return deadline.Date >= today
                ? IsNotificationDueBeforeDeadline(deadline, notification, today, lastSent)
                : IsNotificationDueAfterDeadline(deadline, notification, today, lastSent);
        }

        private static bool IsTimeToSend(DateTime today, DateTime? lastSent, DateTime notifDate)
        {
            return (lastSent == null || ((DateTime)lastSent).Date < notifDate.Date) && notifDate.Date <= today;
        }

        private static bool TryGetConfiguredInterval(SchedulerInterval? interval, out SchedulerInterval configuredInterval)
        {
            if (interval != null)
            {
                configuredInterval = (SchedulerInterval)interval;
                return true;
            }

            // Before- and after-deadline schedules are optional. An unset interval
            // disables only the corresponding phase; it is not an error.
            configuredInterval = default;
            return false;
        }

        private static bool IsNotificationDueBeforeDeadline(DateTime deadline, FwoNotification notification, DateTime today, DateTime? lastSent)
        {
            if (!TryGetConfiguredInterval(notification.IntervalBeforeDeadline, out SchedulerInterval intervalBeforeDeadline))
            {
                return false;
            }

            DateTime notifDate = ApplyIntervalOffset(deadline, intervalBeforeDeadline, -(int)(notification.OffsetBeforeDeadline ?? 0));
            return IsTimeToSend(today, lastSent, notifDate);
        }

        private static bool IsNotificationDueAfterDeadline(DateTime deadline, FwoNotification notification, DateTime today, DateTime? lastSent)
        {
            if (!TryGetConfiguredInterval(notification.RepeatIntervalAfterDeadline, out SchedulerInterval repeatIntervalAfterDeadline))
            {
                return false;
            }

            DateTime nextNotifDate = ApplyIntervalOffset(deadline.Date, repeatIntervalAfterDeadline, (int)(notification.InitialOffsetAfterDeadline ?? 0));
            DateTime currentNotifDate = nextNotifDate;
            int counter = -1;
            while (nextNotifDate <= today && counter++ <= notification.RepetitionsAfterDeadline)
            {
                currentNotifDate = nextNotifDate;
                nextNotifDate = ApplyIntervalOffset(nextNotifDate, repeatIntervalAfterDeadline, (int)(notification.RepeatOffsetAfterDeadline ?? 0));
            }

            return counter <= notification.RepetitionsAfterDeadline && IsTimeToSend(today, lastSent, currentNotifDate);
        }

        private static DateTime GetDeadlineDate(NotificationDeadline deadline, FwoOwner? owner, DateTime? extDeadline, DateTime today)
        {
            if (deadline == NotificationDeadline.RecertDate && owner?.NextRecertDate != null)
            {
                return (DateTime)owner.NextRecertDate;
            }
            else if (deadline == NotificationDeadline.RequestDate && extDeadline != null)
            {
                return (DateTime)extDeadline;
            }
            else if (deadline == NotificationDeadline.RuleExpiry && extDeadline != null)
            {
                return (DateTime)extDeadline;
            }
            else if (deadline == NotificationDeadline.DecommissionDate && owner?.DecommDate != null)
            {
                return (DateTime)owner.DecommDate;
            }
            return today;
        }

        private static DateTime ApplyIntervalOffset(DateTime dateTime, SchedulerInterval interval, long value)
        {
            return interval switch
            {
                SchedulerInterval.Minutes => dateTime.AddMinutes(value),
                SchedulerInterval.Hours => dateTime.AddHours(value),
                SchedulerInterval.Days => dateTime.AddDays(value),
                SchedulerInterval.Weeks => dateTime.AddDays(value * GlobalConst.kDaysPerWeek),
                SchedulerInterval.Months => dateTime.AddMonths((int)value),
                _ => throw new NotSupportedException("Time interval is not supported.")
            };
        }
    }
}
