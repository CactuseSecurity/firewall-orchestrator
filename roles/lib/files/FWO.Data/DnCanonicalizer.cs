using System.Text;

namespace FWO.Data
{
    /// <summary>
    /// Builds a canonical form of a distinguished name for comparisons. The dn is split into its relative distinguished
    /// names at unescaped separators, and each value is decoded and escaped again, so that an escaped separator inside
    /// a value never compares equal to a separator between two names: "cn=a\,ou=b" names one entry, "cn=a,ou=b" two.
    /// </summary>
    public static class DnCanonicalizer
    {
        private const char kEscape = '\\';
        private const char kTypeValueSeparator = '=';
        private const char kMultiValueSeparator = '+';
        private const string kSpecialCharacters = ",+\"\\<>;=";
        private static readonly UTF8Encoding kStrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>
        /// Builds the canonical form of a distinguished name: relative distinguished names separated by commas, the
        /// values of a multi-valued name sorted, attribute types and values in lower case, surrounding spaces removed
        /// and all special characters of the values escaped in one way.
        /// </summary>
        /// <param name="dn">Distinguished name, possibly with escaped or hex-escaped characters.</param>
        /// <returns>The canonical form; empty for an empty dn; null if the dn cannot be decoded, e.g. invalid UTF-8 in
        /// a hex escape or a trailing single backslash.</returns>
        public static string? Canonicalize(string? dn)
        {
            if (string.IsNullOrWhiteSpace(dn))
            {
                return "";
            }

            List<string> canonicalRdns = [];
            foreach (string rdn in SplitUnescaped(dn.Trim(), IsRdnSeparator))
            {
                string? canonicalRdn = CanonicalizeRdn(rdn);
                if (canonicalRdn == null)
                {
                    return null;
                }
                canonicalRdns.Add(canonicalRdn);
            }
            return string.Join(",", canonicalRdns);
        }

        private static bool IsRdnSeparator(char character)
        {
            return character == ',' || character == ';';
        }

        private static string? CanonicalizeRdn(string rdn)
        {
            List<string> canonicalValues = [];
            foreach (string attributeValue in SplitUnescaped(rdn, character => character == kMultiValueSeparator))
            {
                string? canonicalValue = CanonicalizeAttributeValue(attributeValue);
                if (canonicalValue == null)
                {
                    return null;
                }
                canonicalValues.Add(canonicalValue);
            }
            canonicalValues.Sort(StringComparer.Ordinal);
            return string.Join(kMultiValueSeparator, canonicalValues);
        }

        private static string? CanonicalizeAttributeValue(string attributeValue)
        {
            int separatorIndex = IndexOfUnescaped(attributeValue, kTypeValueSeparator);
            if (separatorIndex < 0)
            {
                // a name without type, e.g. a plain group name, is compared by its value only
                return EscapeOrNull(DecodeValue(attributeValue));
            }

            string attributeType = attributeValue[..separatorIndex].Trim().ToLowerInvariant();
            string rawValue = TrimUnescapedSpaces(attributeValue[(separatorIndex + 1)..]);
            if (rawValue.StartsWith('#'))
            {
                // a hex-encoded BER value is kept as written; a literal '#' is escaped and therefore stays distinct
                return attributeType + kTypeValueSeparator + rawValue.ToLowerInvariant();
            }
            return EscapeOrNull(DecodeValue(rawValue)) is string value ? attributeType + kTypeValueSeparator + value : null;
        }

        private static string? EscapeOrNull(string? value)
        {
            return value == null ? null : Escape(value);
        }

        /// <summary>
        /// Removes unescaped surrounding spaces and decodes all escapes, then lower-cases the value.
        /// </summary>
        /// <returns>The decoded value, or null if it is not valid.</returns>
        private static string? DecodeValue(string rawValue)
        {
            string value = TrimUnescapedSpaces(rawValue);
            List<byte> bytes = [];
            StringBuilder plainCharacters = new();
            int index = 0;
            while (index < value.Length)
            {
                if (value[index] != kEscape)
                {
                    plainCharacters.Append(value[index]);
                    index++;
                    continue;
                }
                FlushPlainCharacters(plainCharacters, bytes);
                if (!TryDecodeEscape(value, index, bytes, out index))
                {
                    return null;
                }
            }
            FlushPlainCharacters(plainCharacters, bytes);
            return DecodeUtf8(bytes)?.ToLowerInvariant();
        }

        private static bool TryDecodeEscape(string value, int escapeIndex, List<byte> bytes, out int nextIndex)
        {
            nextIndex = escapeIndex + 1;
            if (nextIndex >= value.Length)
            {
                return false;
            }
            if (nextIndex + 1 < value.Length && IsHexCharacter(value[nextIndex]) && IsHexCharacter(value[nextIndex + 1]))
            {
                bytes.Add(Convert.ToByte(value.Substring(nextIndex, 2), 16));
                nextIndex += 2;
                return true;
            }
            bytes.AddRange(Encoding.UTF8.GetBytes(value[nextIndex].ToString()));
            nextIndex++;
            return true;
        }

        private static void FlushPlainCharacters(StringBuilder plainCharacters, List<byte> bytes)
        {
            if (plainCharacters.Length > 0)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(plainCharacters.ToString()));
                plainCharacters.Clear();
            }
        }

        private static string? DecodeUtf8(List<byte> bytes)
        {
            try
            {
                return kStrictUtf8.GetString([.. bytes]);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        /// <summary>
        /// Escapes the special characters of a decoded value, a leading '#' or space and a trailing space.
        /// </summary>
        private static string Escape(string value)
        {
            StringBuilder escaped = new();
            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (character == '\0')
                {
                    escaped.Append("\\00");
                    continue;
                }
                bool atEdge = (index == 0 && (character == '#' || character == ' ')) || (index == value.Length - 1 && character == ' ');
                if (atEdge || kSpecialCharacters.Contains(character))
                {
                    escaped.Append(kEscape);
                }
                escaped.Append(character);
            }
            return escaped.ToString();
        }

        private static string TrimUnescapedSpaces(string value)
        {
            int start = 0;
            while (start < value.Length && value[start] == ' ')
            {
                start++;
            }
            int end = value.Length;
            while (end > start && value[end - 1] == ' ' && !IsEscaped(value, end - 1))
            {
                end--;
            }
            return value[start..end];
        }

        /// <summary>
        /// Checks whether the character at the given index is escaped, i.e. preceded by an odd number of backslashes.
        /// </summary>
        private static bool IsEscaped(string value, int index)
        {
            int backslashes = 0;
            for (int position = index - 1; position >= 0 && value[position] == kEscape; position--)
            {
                backslashes++;
            }
            return backslashes % 2 != 0;
        }

        private static int IndexOfUnescaped(string value, char wanted)
        {
            int index = 0;
            while (index < value.Length)
            {
                if (value[index] == kEscape)
                {
                    // the escaped character cannot be the wanted separator
                    index += 2;
                    continue;
                }
                if (value[index] == wanted)
                {
                    return index;
                }
                index++;
            }
            return -1;
        }

        /// <summary>
        /// Splits at every unescaped separator; escapes stay part of their part.
        /// </summary>
        private static List<string> SplitUnescaped(string value, Func<char, bool> isSeparator)
        {
            List<string> parts = [];
            StringBuilder currentPart = new();
            int index = 0;
            while (index < value.Length)
            {
                char character = value[index];
                if (character == kEscape && index + 1 < value.Length)
                {
                    currentPart.Append(character).Append(value[index + 1]);
                    index += 2;
                    continue;
                }
                if (isSeparator(character))
                {
                    parts.Add(currentPart.ToString());
                    currentPart.Clear();
                }
                else
                {
                    currentPart.Append(character);
                }
                index++;
            }
            parts.Add(currentPart.ToString());
            return parts;
        }

        private static bool IsHexCharacter(char character)
        {
            return char.IsAsciiHexDigit(character);
        }
    }
}
