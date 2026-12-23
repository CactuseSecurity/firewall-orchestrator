using System.Globalization;

namespace FWO.Basics
{
    /// <summary>
    /// Shows workflow ticket ids with the configured ticket prefix (e.g. FWOT123) and reads ids entered with or without
    /// it. The prefix is display only: the stored ticket id and the routes stay numeric.
    /// </summary>
    public static class TicketIdFormat
    {
        /// <summary>Default ticket prefix.</summary>
        public const string kDefaultPrefix = "FWOT";

        /// <summary>Longest accepted ticket prefix.</summary>
        public const int kMaxPrefixLength = 16;

        /// <summary>
        /// Returns the prefix as shown: trimmed, without characters other than letters, digits, '-' and '_', and cut to
        /// <see cref="kMaxPrefixLength"/> characters; empty for no prefix. A prefix of digits only is not shown, as a plain
        /// ticket id (e.g. 123 with prefix 1) could not be told from a prefixed one.
        /// </summary>
        /// <param name="prefix">The configured prefix.</param>
        public static string NormalizePrefix(string? prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                return "";
            }
            string allowed = new([.. prefix.Trim().Where(IsAllowedPrefixChar)]);
            string cut = allowed.Length > kMaxPrefixLength ? allowed[..kMaxPrefixLength] : allowed;
            return HasNonDigit(cut) ? cut : "";
        }

        /// <summary>
        /// Returns whether the prefix may be stored: at most <see cref="kMaxPrefixLength"/> letters, digits, '-' or '_',
        /// at least one of them no digit; an empty prefix shows the plain number.
        /// </summary>
        /// <param name="prefix">The entered prefix.</param>
        public static bool IsValidPrefix(string? prefix)
        {
            string trimmed = prefix?.Trim() ?? "";
            return trimmed.Length == 0
                || (trimmed.Length <= kMaxPrefixLength && trimmed.All(IsAllowedPrefixChar) && HasNonDigit(trimmed));
        }

        /// <summary>Returns the ticket id with the prefix, e.g. FWOT123; empty for an id that is not positive.</summary>
        /// <param name="ticketId">The numeric ticket id.</param>
        /// <param name="prefix">The configured prefix.</param>
        public static string Format(long ticketId, string? prefix)
        {
            return ticketId > 0 ? NormalizePrefix(prefix) + ticketId.ToString(CultureInfo.InvariantCulture) : "";
        }

        /// <summary>Returns the ticket id with the prefix; empty for no id or an id that is not positive.</summary>
        /// <param name="ticketId">The numeric ticket id, if any.</param>
        /// <param name="prefix">The configured prefix.</param>
        public static string Format(long? ticketId, string? prefix)
        {
            return ticketId is long id ? Format(id, prefix) : "";
        }

        /// <summary>
        /// Reads a ticket id entered with or without the prefix (case-insensitive, surrounding blanks ignored), e.g.
        /// FWOT123, fwot123 or 123.
        /// </summary>
        /// <param name="input">The entered text.</param>
        /// <param name="prefix">The configured prefix.</param>
        /// <param name="ticketId">The numeric ticket id; 0 if the text is no ticket id.</param>
        /// <returns>True if the text is a positive ticket id.</returns>
        public static bool TryParse(string? input, string? prefix, out long ticketId)
        {
            ticketId = 0;
            string text = input?.Trim() ?? "";
            string normalizedPrefix = NormalizePrefix(prefix);
            if (normalizedPrefix.Length > 0 && text.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[normalizedPrefix.Length..].TrimStart();
            }
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) || parsed <= 0)
            {
                return false;
            }
            ticketId = parsed;
            return true;
        }

        private static bool HasNonDigit(string prefix)
        {
            return prefix.Any(character => !char.IsAsciiDigit(character));
        }

        private static bool IsAllowedPrefixChar(char character)
        {
            return char.IsAsciiLetterOrDigit(character) || character == '-' || character == '_';
        }
    }
}
