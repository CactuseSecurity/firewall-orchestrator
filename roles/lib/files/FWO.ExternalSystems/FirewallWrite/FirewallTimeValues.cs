using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using System.Globalization;
using System.Text.Json;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Builds the steps and placeholder values of time objects: the time object steps of object tasks and the time objects
    /// of rules. Start and end are written as clock readings of the management's time zone with minute precision, as the
    /// importer reads them back (<see cref="FirewallWriteContext.ManagementZone"/>). A time object without start starts
    /// now, one without end never ends; the date and time placeholders of such a side hold the start (now) so that a
    /// template using them stays valid.
    /// </summary>
    public static class FirewallTimeValues
    {
        private const string kDateFormat = "dd-MMM-yyyy";
        private const string kTimeFormat = "HH:mm";
        private const string kIsoFormat = "yyyy-MM-dd'T'HH:mm";
        private const string kTrue = "true";
        private const string kFalse = "false";
        private const string kTimeNotWritten = "the task restricts the rule in time; without it the rule would apply at all times";
        private const string kNoTimeObjects = "the rules of this firewall have no time objects";
        private const string kTimeFieldName = "time";

        /// <summary>Whether an element describes a time object.</summary>
        public static bool IsTimeElement(WfImplElement element) => element.Field == nameof(ElemFieldType.time);

        /// <summary>Whether a rule task adds or removes a time object of its rule; unchanged time elements change nothing.</summary>
        public static bool ChangesRuleTime(WfImplTask implTask) =>
            implTask.ImplElements.Any(element => IsTimeElement(element) && element.ImplAction != nameof(RequestAction.unchanged));

        /// <summary>Whether a rule task asks for a time object on its rule: a time element that is not removed.</summary>
        public static bool HasRuleTime(WfImplTask implTask) =>
            implTask.ImplElements.Any(element => IsTimeElement(element) && element.ImplAction != nameof(RequestAction.delete));

        /// <summary>
        /// Refuses a rule task that asks for a time object on a firewall whose rules have none, so that the rule is not
        /// written without its time restriction.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown with <see cref="FirewallWriteErrorKind.Unsupported"/>.</exception>
        public static void EnsureNoRuleTime(WfImplTask implTask, string firewallDescription)
        {
            if (HasRuleTime(implTask))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"Implementation task {implTask.Id} restricts its rule in time, but the rules of {firewallDescription} have no time objects.");
            }
        }

        /// <summary>Creates the step that creates, modifies or deletes the time object of an element.</summary>
        /// <param name="element">The time element.</param>
        /// <param name="action">Create, modify or delete.</param>
        /// <param name="profile">The vendor profile.</param>
        /// <param name="comment">Comment of the time object.</param>
        /// <param name="zone">Time zone of the management, in which start and end are written.</param>
        /// <exception cref="FirewallWriteException">Thrown for an unsupported action, a missing or too long name or an end before the start.</exception>
        public static FirewallWriteStep TimeStep(WfImplElement element, string action, FirewallVendorProfile profile, string comment, TimeZoneInfo zone)
        {
            string name = TimeName(element, profile);
            FirewallWriteOperation operation = action switch
            {
                nameof(RequestAction.create) => FirewallWriteOperation.TimeCreate,
                nameof(RequestAction.modify) => FirewallWriteOperation.TimeModify,
                nameof(RequestAction.delete) => FirewallWriteOperation.TimeDelete,
                _ => throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Unsupported time object action '{action}'.")
            };
            FirewallWriteStep step = new FirewallWriteStep(operation) { TargetName = name }
                .SetText(FirewallWritePlaceholders.TimeName, name)
                .SetText(FirewallWritePlaceholders.Comment, comment);
            if (operation != FirewallWriteOperation.TimeDelete)
            {
                SetPeriod(step, element, zone);
            }
            return step;
        }

        /// <summary>
        /// Sets the time objects of a new rule: the names of its time elements that are not removed, else the vendor's
        /// "any" time. If the rule asks for a time object, the template must use the time list, so that the time
        /// restriction is never dropped.
        /// </summary>
        /// <param name="step">The rule step.</param>
        /// <param name="implTask">The rule task.</param>
        /// <param name="profile">The vendor profile.</param>
        public static void SetRuleTimes(FirewallWriteStep step, WfImplTask implTask, FirewallVendorProfile profile)
        {
            List<string> names = RuleTimeNames(implTask, profile);
            if (names.Count == 0)
            {
                step.SetMissing(FirewallWritePlaceholders.RuleTimes, kNoTimeObjects, FirewallWriteErrorKind.Unsupported);
            }
            else
            {
                step.SetStringList(FirewallWritePlaceholders.RuleTimes, names);
            }
            if (HasRuleTime(implTask))
            {
                step.Require(FirewallWritePlaceholders.RuleTimes, kTimeNotWritten);
            }
        }

        /// <summary>
        /// Sets the time field of a rule change: the whole field with the time objects of the rule, e.g.
        /// <c>,"time":["fwoT1"]</c>, if the task adds or removes a time object, else nothing, so that a change of other
        /// fields keeps the time of the rule, also one set by hand. The template of a task that changes the time must use
        /// the field, so that a restriction is neither dropped nor kept against the request.
        /// </summary>
        /// <param name="step">The rule step.</param>
        /// <param name="implTask">The rule task.</param>
        /// <param name="profile">The vendor profile.</param>
        public static void SetRuleTimeField(FirewallWriteStep step, WfImplTask implTask, FirewallVendorProfile profile)
        {
            if (!ChangesRuleTime(implTask))
            {
                step.SetText(FirewallWritePlaceholders.RuleTimeField, "");
                return;
            }
            List<string> names = RuleTimeNames(implTask, profile);
            if (names.Count == 0)
            {
                step.SetMissing(FirewallWritePlaceholders.RuleTimeField, kNoTimeObjects, FirewallWriteErrorKind.Unsupported);
            }
            else
            {
                step.SetJson(FirewallWritePlaceholders.RuleTimeField, $",\"{kTimeFieldName}\":{JsonSerializer.Serialize(names)}");
            }
            step.Require(FirewallWritePlaceholders.RuleTimeField, kTimeNotWritten);
        }

        /// <summary>The names of the time elements of a rule task that are not removed, else the vendor's "any" time, if it has one.</summary>
        private static List<string> RuleTimeNames(WfImplTask implTask, FirewallVendorProfile profile)
        {
            List<string> names = [.. implTask.ImplElements
                .Where(element => IsTimeElement(element) && element.ImplAction != nameof(RequestAction.delete))
                .Select(element => TimeName(element, profile))
                .Distinct()];
            if (names.Count == 0 && profile.AnyTimeName != null)
            {
                names.Add(profile.AnyTimeName);
            }
            return names;
        }

        /// <summary>
        /// Returns the name a time element is written and referenced by. Fails for an element without name and for a name
        /// longer than the vendor accepts, before anything is sent.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for a missing or too long name.</exception>
        public static string TimeName(WfImplElement element, FirewallVendorProfile profile)
        {
            if (string.IsNullOrWhiteSpace(element.Name))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Time element '{element.Id}' has no object name.");
            }
            string name = profile.NormalizeName(element.Name.Trim());
            if (profile.MaxTimeNameLength is int maxLength && name.Length > maxLength)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"The time object name '{name}' has {name.Length} characters, but the firewall accepts at most {maxLength}. Shorten the name in the task.");
            }
            return name;
        }

        /// <summary>Sets the start and end placeholders of a time object step from the times of its element.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the end is not after the start.</exception>
        private static void SetPeriod(FirewallWriteStep step, WfImplElement element, TimeZoneInfo zone)
        {
            DateTime? start = element.StartTime is DateTime startInstant ? FwoTime.Local(startInstant, zone) : null;
            DateTime? end = element.EndTime is DateTime endInstant ? FwoTime.Local(endInstant, zone) : null;
            if (start != null && end != null && TruncateToMinute(end.Value) <= TruncateToMinute(start.Value))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"The time object '{step.TargetName}' ends ({end.Value:g}) before it starts ({start.Value:g}).");
            }
            DateTime startValue = start ?? FwoTime.Local(DateTime.UtcNow, zone);
            DateTime endValue = end ?? startValue;
            step.SetText(FirewallWritePlaceholders.TimeStartNow, start == null ? kTrue : kFalse)
                .SetText(FirewallWritePlaceholders.TimeStartDate, startValue.ToString(kDateFormat, CultureInfo.InvariantCulture))
                .SetText(FirewallWritePlaceholders.TimeStartTime, startValue.ToString(kTimeFormat, CultureInfo.InvariantCulture))
                .SetText(FirewallWritePlaceholders.TimeStartIso, startValue.ToString(kIsoFormat, CultureInfo.InvariantCulture))
                .SetText(FirewallWritePlaceholders.TimeEndNever, end == null ? kTrue : kFalse)
                .SetText(FirewallWritePlaceholders.TimeEndDate, endValue.ToString(kDateFormat, CultureInfo.InvariantCulture))
                .SetText(FirewallWritePlaceholders.TimeEndTime, endValue.ToString(kTimeFormat, CultureInfo.InvariantCulture))
                .SetText(FirewallWritePlaceholders.TimeEndIso, endValue.ToString(kIsoFormat, CultureInfo.InvariantCulture));
        }

        private static DateTime TruncateToMinute(DateTime value) =>
            new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, value.Kind);
    }
}
