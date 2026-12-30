using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class DnCanonicalizerTest
    {
        [TestCase(null, "")]
        [TestCase("  ", "")]
        [TestCase(@" CN = Doe\, John , OU=Users ", @"cn=doe\, john,ou=users")]
        [TestCase(@"cn=a\2C b\3Bc,dc=x", @"cn=a\, b\;c,dc=x")]
        [TestCase("sn=b+cn=a,dc=x", "cn=a+sn=b,dc=x")]
        [TestCase(@"cn=\23lead\20,dc=x", @"cn=\#lead\ ,dc=x")]
        [TestCase(@"cn=a\3Db\22\3C\3E,dc=x", @"cn=a\=b\""\<\>,dc=x")]
        [TestCase(@"cn=a\00b,dc=x", @"cn=a\00b,dc=x")]
        [TestCase("cn=#04024869,dc=x", "cn=#04024869,dc=x")]
        [TestCase(@"cn=M\C3\BCller,dc=x", "cn=müller,dc=x")]
        [TestCase("Group Name", "group name")]
        public void Canonicalize_BuildsOneFormPerDn(string? dn, string expected)
        {
            Assert.That(DnCanonicalizer.Canonicalize(dn), Is.EqualTo(expected));
        }

        [Test]
        public void Canonicalize_KeepsBerValueApartFromLiteralHash()
        {
            Assert.That(DnCanonicalizer.Canonicalize("cn=#0402,dc=x"), Is.Not.EqualTo(DnCanonicalizer.Canonicalize(@"cn=\#0402,dc=x")));
        }

        [TestCase(@"cn=a\,b+sn=\#x\ ,dc=x")]
        [TestCase(@"cn=a\00b,dc=x")]
        [TestCase("cn=#0402,dc=x")]
        public void Canonicalize_IsStableWhenAppliedTwice(string dn)
        {
            string? canonical = DnCanonicalizer.Canonicalize(dn);

            Assert.That(DnCanonicalizer.Canonicalize(canonical), Is.EqualTo(canonical));
        }

        [TestCase(@"cn=\ff,dc=x")]
        [TestCase(@"cn=\C3,dc=x")]
        [TestCase(@"dc=x,cn=a\")]
        public void Canonicalize_ReturnsNullForUndecodableDn(string dn)
        {
            Assert.That(DnCanonicalizer.Canonicalize(dn), Is.Null);
        }
    }
}
