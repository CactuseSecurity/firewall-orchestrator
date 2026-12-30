using FWO.Basics;
using System.Text;

namespace FWO.Data
{
    public class DistName
    {
        private sealed class NormalizedDnEqualityComparer : IEqualityComparer<string>
        {
            public bool Equals(string? x, string? y)
            {
                return DnEquals(x, y);
            }

            public int GetHashCode(string obj)
            {
                return NormalizeDnForComparison(obj).GetHashCode(StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Compares distinguished names by their LDAP-normalized form.
        /// </summary>
        public static IEqualityComparer<string> DnComparer { get; } = new NormalizedDnEqualityComparer();

        public string UserName { get; set; }
        public string Role { get; set; }
        public string Group { get; set; }
        public List<string> Root { get; set; }
        public List<string> Path { get; set; }

        public DistName(string? dn)
        {
            UserName = "";
            Role = "";
            Group = "";
            Root = [];
            Path = [];
            string remainingDn = dn ?? "";
            int indexPrefixDelim = remainingDn.IndexOf('=');
            while (indexPrefixDelim > 0)
            {
                string name = remainingDn[..indexPrefixDelim];
                (string value, remainingDn) = ReadDnValue(remainingDn[(indexPrefixDelim + 1)..]);
                AddDnComponent(name, value);
                indexPrefixDelim = remainingDn.IndexOf('=');
            }
        }

        /// <summary>
        /// Assigns a single dn component (e.g. "cn=value") to user name, role, group, path or root.
        /// </summary>
        private void AddDnComponent(string name, string value)
        {
            switch (name.ToLower())
            {
                case "uid":
                case "samaccountname":
                case "userprincipalname":
                case "mail":
                    UserName = value;
                    break;
                case "cn":
                    if (UserName == "")
                    {
                        // the first one may be the user if not delivered as uid or a role or a group
                        UserName = value;
                        Role = value;
                        Group = value;
                    }
                    else
                    {
                        // following ones belong to the path
                        Path.Add(value);
                    }
                    break;
                case "ou":
                case "o":
                case "l":
                case "st":
                case "street":
                    Path.Add(value);
                    break;
                case "dc":
                case "c":
                    Root.Add(value);
                    Path.Add(value);
                    break;
                default:
                    break;
            }
        }

        private static (string value, string remainingDn) ReadDnValue(string dn)
        {
            StringBuilder value = new();
            int index = 0;

            while (index < dn.Length)
            {
                char currentChar = dn[index];

                if (currentChar == ',')
                {
                    return (value.ToString(), dn[(index + 1)..]);
                }

                if (currentChar == '\\')
                {
                    if (TryReadHexEscapedValue(dn, index, out string hexEscapedValue, out int nextIndex))
                    {
                        value.Append(hexEscapedValue);
                        index = nextIndex;
                        continue;
                    }

                    if (index + 1 < dn.Length)
                    {
                        value.Append(dn[index + 1]);
                        index += 2;
                        continue;
                    }
                }

                value.Append(currentChar);
                index++;
            }

            return (value.ToString(), "");
        }

        /// <summary>
        /// Marks the comparison form of a dn that cannot be decoded. A canonical form never contains an unescaped NUL,
        /// so such a dn never compares equal to a valid one.
        /// </summary>
        private const char kUndecodableMarker = '\0';

        /// <summary>
        /// Normalizes a distinguished name for membership comparisons, see <see cref="DnCanonicalizer.Canonicalize"/>.
        /// Equivalent escaped forms normalize alike, while an escaped separator inside a value stays distinct from a
        /// separator between two relative distinguished names.
        /// </summary>
        /// <param name="dn">Distinguished name to normalize.</param>
        /// <returns>Normalized distinguished name; empty for an empty dn. A dn that cannot be decoded gets a form that
        /// matches no valid dn.</returns>
        public static string NormalizeDnForComparison(string? dn)
        {
            return DnCanonicalizer.Canonicalize(dn) ?? kUndecodableMarker + dn!.Trim().ToLowerInvariant();
        }

        /// <summary>
        /// Checks whether two distinguished names refer to the same LDAP object.
        /// </summary>
        /// <param name="leftDn">First distinguished name.</param>
        /// <param name="rightDn">Second distinguished name.</param>
        /// <returns>True when both distinguished names have the same canonical form; false if one of them is empty or
        /// cannot be decoded.</returns>
        public static bool DnEquals(string? leftDn, string? rightDn)
        {
            if (string.IsNullOrWhiteSpace(leftDn) || string.IsNullOrWhiteSpace(rightDn))
            {
                return false;
            }

            string? canonicalLeft = DnCanonicalizer.Canonicalize(leftDn);
            string? canonicalRight = DnCanonicalizer.Canonicalize(rightDn);
            return canonicalLeft != null && canonicalRight != null && string.Equals(canonicalLeft, canonicalRight, StringComparison.Ordinal);
        }

        private static bool TryReadHexEscapedValue(string dn, int currentIndex, out string decodedValue, out int nextIndex)
        {
            decodedValue = "";
            nextIndex = currentIndex;
            if (dn[currentIndex] != '\\' || currentIndex + 2 >= dn.Length || !IsHexPair(dn, currentIndex + 1))
            {
                return false;
            }

            List<byte> escapedBytes = [];
            int scanIndex = currentIndex;

            do
            {
                escapedBytes.Add(Convert.ToByte(dn.Substring(scanIndex + 1, 2), 16));
                scanIndex += 3;
            }
            while (scanIndex + 2 < dn.Length && dn[scanIndex] == '\\' && IsHexPair(dn, scanIndex + 1));

            decodedValue = Encoding.UTF8.GetString([.. escapedBytes]);
            nextIndex = scanIndex;
            return true;
        }

        private static bool IsHexPair(string value, int startIndex)
        {
            return startIndex + 1 < value.Length
                && IsHexCharacter(value[startIndex])
                && IsHexCharacter(value[startIndex + 1]);
        }

        private static bool IsHexCharacter(char character)
        {
            return (character >= '0' && character <= '9')
                || (character >= 'a' && character <= 'f')
                || (character >= 'A' && character <= 'F');
        }

        public bool IsInternal()
        {
            return Root.Contains(GlobalConst.kFwoProdName) && Root.Contains("internal");
        }

        public string GetTenantNameViaLdapTenantLevel(int tenantLevel = 1)
        {
            return (tenantLevel > 0 && Path.Count >= tenantLevel) ? Path[^tenantLevel] : "";
        }
    }
}
