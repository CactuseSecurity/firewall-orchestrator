using FWO.Basics.Exceptions;
using FWO.Middleware.Server;
using Novell.Directory.Ldap;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class LdapAccountStateTest
    {
        private const string kUserDn = "uid=user,ou=users,dc=fworch,dc=internal";
        private static readonly DateTime kNow = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        private static LdapEntry Entry(params LdapAttribute[] attributes)
        {
            List<LdapAttribute> allAttributes = [new LdapAttribute("uid", "user"), .. attributes];
            return LdapTestSupport.CreateEntry(kUserDn, [.. allAttributes]);
        }

        private static string FileTime(DateTime time)
        {
            return time.ToFileTimeUtc().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        [Test]
        public void EntryWithoutStateAttributesIsUsable()
        {
            Assert.That(LdapAccountState.GetDisabledReason(Entry(), kNow), Is.Null);
        }

        [TestCase("514", true)]
        [TestCase("66050", true)]
        [TestCase("512", false)]
        [TestCase("66048", false)]
        [TestCase("not-a-number", false)]
        public void ActiveDirectoryDisableFlagIsDetected(string userAccountControl, bool disabled)
        {
            string? reason = LdapAccountState.GetDisabledReason(Entry(new LdapAttribute(LdapAccountState.kUserAccountControl, userAccountControl)), kNow);

            Assert.That(reason, disabled ? Is.EqualTo("disabled in the directory") : Is.Null);
        }

        [Test]
        public void ActiveDirectoryAccountExpiryIsDetected()
        {
            LdapEntry expired = Entry(new LdapAttribute(LdapAccountState.kAccountExpires, FileTime(kNow.AddMinutes(-1))));
            LdapEntry notExpired = Entry(new LdapAttribute(LdapAccountState.kAccountExpires, FileTime(kNow.AddDays(1))));

            Assert.Multiple(() =>
            {
                Assert.That(LdapAccountState.GetDisabledReason(expired, kNow), Is.EqualTo("expired"));
                Assert.That(LdapAccountState.GetDisabledReason(notExpired, kNow), Is.Null);
            });
        }

        [TestCase("0")]
        [TestCase("9223372036854775807")]
        [TestCase("")]
        [TestCase("-5")]
        public void ActiveDirectoryNeverExpiringValuesAreUsable(string accountExpires)
        {
            Assert.That(LdapAccountState.GetDisabledReason(Entry(new LdapAttribute(LdapAccountState.kAccountExpires, accountExpires)), kNow), Is.Null);
        }

        [TestCase("000001010000Z", true)]
        [TestCase("20261211101500Z", false)]
        public void OnlyAnAdministrativePasswordPolicyLockDisablesTheAccount(string lockedTime, bool disabled)
        {
            string? reason = LdapAccountState.GetDisabledReason(Entry(new LdapAttribute(LdapAccountState.kPwdAccountLockedTime, lockedTime)), kNow);

            Assert.That(reason, disabled ? Is.EqualTo("locked by an administrator") : Is.Null);
        }

        [TestCase("TRUE", true)]
        [TestCase("true", true)]
        [TestCase("false", false)]
        public void DirectoryServerAccountLockIsDetected(string accountLock, bool disabled)
        {
            string? reason = LdapAccountState.GetDisabledReason(Entry(new LdapAttribute(LdapAccountState.kNsAccountLock, accountLock)), kNow);

            Assert.That(reason, disabled ? Is.EqualTo("locked by an administrator") : Is.Null);
        }

        [TestCase("20261212115959Z", true)]
        [TestCase("20261212115959.5Z", true)]
        [TestCase("20261212120001Z", false)]
        [TestCase("garbage", false)]
        public void PasswordPolicyEndTimeIsDetected(string endTime, bool expired)
        {
            string? reason = LdapAccountState.GetDisabledReason(Entry(new LdapAttribute(LdapAccountState.kPwdEndTime, endTime)), kNow);

            Assert.That(reason, expired ? Is.EqualTo("expired") : Is.Null);
        }

        [Test]
        public void ThrowIfDisabledRaisesAccountDisabledWithoutTheDn()
        {
            LdapEntry disabled = Entry(new LdapAttribute(LdapAccountState.kUserAccountControl, "514"));

            AccountDisabledException? exception = Assert.Throws<AccountDisabledException>(() => LdapAccountState.ThrowIfDisabled(disabled, kNow));

            Assert.Multiple(() =>
            {
                Assert.That(exception?.Message, Does.StartWith("A0009 "));
                Assert.That(exception?.Message, Does.Not.Contain(kUserDn));
                Assert.DoesNotThrow(() => LdapAccountState.ThrowIfDisabled(Entry(), kNow));
            });
        }
    }
}
