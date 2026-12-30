using System.Globalization;
using FWO.Basics.Exceptions;
using Novell.Directory.Ldap;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Reads whether the directory entry of a user marks the account as disabled, locked by an administrator or expired.
    /// A login with password is refused by the directory itself in these cases, but a token refresh or a delegated token
    /// only reads the entry, so the middleware has to check the state there.
    /// Lockouts after failed password attempts are deliberately not treated as disabled: they end on their own and anyone
    /// who knows the user name can cause them, so ending the sessions on them would let others log a user out.
    /// </summary>
    public static class LdapAccountState
    {
        /// <summary>Active Directory: account control flags of the user.</summary>
        public const string kUserAccountControl = "userAccountControl";
        /// <summary>Active Directory: expiry of the account as Windows file time; 0 or the maximum value mean never.</summary>
        public const string kAccountExpires = "accountExpires";
        /// <summary>OpenLDAP password policy: time the account was locked; the special value marks a lock by an administrator.</summary>
        public const string kPwdAccountLockedTime = "pwdAccountLockedTime";
        /// <summary>OpenLDAP password policy (2.5 and later): time after which the account may no longer be used.</summary>
        public const string kPwdEndTime = "pwdEndTime";
        /// <summary>389 Directory Server / Red Hat Directory Server: account inactivated by an administrator.</summary>
        public const string kNsAccountLock = "nsAccountLock";

        /// <summary>
        /// Operational attributes that a read with "*" does not return and that must therefore be requested explicitly.
        /// </summary>
        public static readonly IReadOnlyList<string> OperationalAttributeNames = [kPwdAccountLockedTime, kPwdEndTime, kNsAccountLock];

        private const int kAccountDisableFlag = 0x2;
        private const string kAdministrativeLockTime = "000001010000Z";
        private const string kGeneralizedTimeFormat = "yyyyMMddHHmmssZ";
        private const string kGeneralizedTimeFractionFormat = "yyyyMMddHHmmss.FFFFFFFZ";
        private static readonly string[] kGeneralizedTimeFormats = [kGeneralizedTimeFormat, kGeneralizedTimeFractionFormat];

        /// <summary>
        /// Throws if the directory entry marks the account as disabled, locked by an administrator or expired.
        /// </summary>
        /// <param name="entry">Directory entry of the user, read with <see cref="LdapDirectoryObjectId.BuildUserAttributeList"/>.</param>
        /// <param name="nowUtc">Current time, to decide whether the account has expired.</param>
        /// <exception cref="AccountDisabledException">Thrown if the account may not be used.</exception>
        public static void ThrowIfDisabled(LdapEntry entry, DateTime nowUtc)
        {
            string? reason = GetDisabledReason(entry, nowUtc);
            if (reason != null)
            {
                throw new AccountDisabledException($"A0009 The account is {reason}.");
            }
        }

        /// <summary>
        /// Describes why the directory entry marks the account as unusable.
        /// </summary>
        /// <param name="entry">Directory entry of the user.</param>
        /// <param name="nowUtc">Current time, to decide whether the account has expired.</param>
        /// <returns>The reason, or null if the account may be used.</returns>
        public static string? GetDisabledReason(LdapEntry entry, DateTime nowUtc)
        {
            if (IsAdDisabled(entry))
            {
                return "disabled in the directory";
            }
            if (IsAdministrativelyLocked(entry))
            {
                return "locked by an administrator";
            }
            if (HasExpired(entry, nowUtc))
            {
                return "expired";
            }
            return null;
        }

        private static bool IsAdDisabled(LdapEntry entry)
        {
            string? control = GetValue(entry, kUserAccountControl);
            return long.TryParse(control, NumberStyles.Integer, CultureInfo.InvariantCulture, out long flags) && (flags & kAccountDisableFlag) != 0;
        }

        private static bool IsAdministrativelyLocked(LdapEntry entry)
        {
            bool nsLocked = string.Equals(GetValue(entry, kNsAccountLock), "true", StringComparison.OrdinalIgnoreCase);
            bool ppolicyLocked = string.Equals(GetValue(entry, kPwdAccountLockedTime), kAdministrativeLockTime, StringComparison.Ordinal);
            return nsLocked || ppolicyLocked;
        }

        private static bool HasExpired(LdapEntry entry, DateTime nowUtc)
        {
            return IsPast(ParseFileTime(GetValue(entry, kAccountExpires)), nowUtc)
                || IsPast(ParseGeneralizedTime(GetValue(entry, kPwdEndTime)), nowUtc);
        }

        private static bool IsPast(DateTime? time, DateTime nowUtc)
        {
            return time.HasValue && time.Value <= nowUtc;
        }

        /// <summary>
        /// Parses an Active Directory file time; 0 and the maximum value mean that the account never expires.
        /// </summary>
        private static DateTime? ParseFileTime(string? value)
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long fileTime)
                || fileTime <= 0 || fileTime == long.MaxValue)
            {
                return null;
            }
            try
            {
                return DateTime.FromFileTimeUtc(fileTime);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        private static DateTime? ParseGeneralizedTime(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            return DateTime.TryParseExact(value.Trim(), kGeneralizedTimeFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime time) ? time : null;
        }

        private static string? GetValue(LdapEntry entry, string attributeName)
        {
            LdapAttribute? attribute = entry.GetAttributeSet().Values
                .FirstOrDefault(candidate => string.Equals(candidate.Name, attributeName, StringComparison.OrdinalIgnoreCase));
            return attribute?.StringValue?.Trim();
        }
    }
}
