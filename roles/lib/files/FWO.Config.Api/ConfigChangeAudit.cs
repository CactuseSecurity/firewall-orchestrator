using System.Text;
using FWO.Data;
using FWO.Logging;

namespace FWO.Config.Api
{
    /// <summary>
    /// One changed global setting as it is written to the audit log.
    /// </summary>
    /// <param name="Key">Config key of the setting.</param>
    /// <param name="OldValue">Stored value before the change.</param>
    /// <param name="NewValue">Stored value after the change.</param>
    /// <param name="Sensitive">True if the values must not be logged, see <see cref="Data.SensitiveConfigDataAttribute"/>.</param>
    /// <param name="ShowUrlHost">True if the host of a sensitive URL may be logged.</param>
    public record ConfigChangeAuditEntry(string Key, string OldValue, string NewValue, bool Sensitive, bool ShowUrlHost = false);

    /// <summary>
    /// Writes changes of global settings to the audit log.
    /// </summary>
    public static class ConfigChangeAudit
    {
        /// <summary>Title of the audit log entries.</summary>
        public const string kAuditTitle = "Global Settings";

        /// <summary>Maximum number of characters of a value in the audit log, longer values are shortened.</summary>
        public const int kMaxValueLength = 200;

        /// <summary>Shown instead of the values of a sensitive setting.</summary>
        public const string kHiddenValue = "(value hidden)";

        private const string kHiddenUrlParts = "(path and query hidden)";
        private const string kTruncationMarker = "...";

        /// <summary>
        /// Writes one audit log entry listing all changed settings. Nothing is written if there are no changes.
        /// </summary>
        /// <param name="entries">The changed settings.</param>
        /// <param name="actingUser">User who made the changes, named with login name and DN if given.</param>
        public static void Write(IReadOnlyCollection<ConfigChangeAuditEntry> entries, UiUser? actingUser = null)
        {
            if (entries.Count > 0)
            {
                Log.WriteAudit(kAuditTitle, BuildText(entries), actingUser?.Name ?? "", actingUser?.Dn ?? "");
            }
        }

        /// <summary>
        /// Builds the audit text: every changed key with its old and new value, values of sensitive settings hidden.
        /// </summary>
        /// <param name="entries">The changed settings.</param>
        /// <returns>The audit text.</returns>
        public static string BuildText(IReadOnlyCollection<ConfigChangeAuditEntry> entries)
        {
            StringBuilder text = new($"Changed {entries.Count} setting(s): ");
            text.AppendJoin("; ", entries.Select(FormatEntry));
            return text.ToString();
        }

        /// <summary>
        /// Prepares a value for a single log line: control characters such as line breaks become spaces, and values
        /// longer than <see cref="kMaxValueLength"/> are shortened.
        /// </summary>
        /// <param name="value">Value to format.</param>
        /// <returns>The value in quotes.</returns>
        public static string FormatValue(string value)
        {
            string singleLine = new([.. value.Select(character => char.IsControl(character) ? ' ' : character)]);
            if (singleLine.Length > kMaxValueLength)
            {
                singleLine = string.Concat(singleLine.AsSpan(0, kMaxValueLength), kTruncationMarker);
            }
            return $"\"{singleLine}\"";
        }

        /// <summary>
        /// Reduces a URL to its scheme, host and port. A value that is no absolute URL with a host is hidden.
        /// </summary>
        private static string FormatUrlHost(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return FormatValue("");
            }
            bool hasHost = Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? url) && url.Host != "";
            return hasHost ? FormatValue($"{url!.Scheme}://{url.Authority}") : kHiddenValue;
        }

        private static string FormatEntry(ConfigChangeAuditEntry entry)
        {
            if (entry.Sensitive && entry.ShowUrlHost)
            {
                return $"{entry.Key}: {FormatUrlHost(entry.OldValue)} -> {FormatUrlHost(entry.NewValue)} {kHiddenUrlParts}";
            }
            if (entry.Sensitive)
            {
                return $"{entry.Key}: {kHiddenValue}";
            }
            return $"{entry.Key}: {FormatValue(entry.OldValue)} -> {FormatValue(entry.NewValue)}";
        }
    }
}
