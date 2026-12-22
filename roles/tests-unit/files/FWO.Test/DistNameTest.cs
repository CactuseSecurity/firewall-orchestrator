using NUnit.Framework;
using NUnit.Framework.Legacy;
using FWO.Basics;
using FWO.Data;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class DistNameTest
    {

        static readonly DistName dn1 = new("");
        static readonly DistName dn2 = new("uid=intuser2,ou=users,ou=tenant2,dc=fworch,dc=internal");
        static readonly DistName dn3 = new("cn=usergroup3,ou=groups,dc=somewhere,dc=de");
        static readonly DistName dn4 = new(@"cn=Mustermann\, Max,ou=users,dc=example,dc=com");
        static readonly DistName dn5 = new(@"cn=Mustermann\2C\20Max,ou=users,dc=example,dc=com");
        static readonly DistName dn6 = new(@"cn=Backslash\5CName,ou=users,dc=example,dc=com");
        static readonly DistName dn7 = new(@"cn=M\C3\BCller,ou=users,dc=example,dc=com");

        [SetUp]
        public void Initialize()
        { }

        [Test]
        public void TestDistName()
        {
            ClassicAssert.AreEqual("", dn1.UserName);
            ClassicAssert.AreEqual("", dn1.Role);
            ClassicAssert.AreEqual("", dn1.Group);
            ClassicAssert.AreEqual(0, dn1.Root.Count);
            ClassicAssert.AreEqual(0, dn1.Path.Count);
            ClassicAssert.AreEqual("", dn1.GetTenantNameViaLdapTenantLevel());
            ClassicAssert.IsFalse(dn1.IsInternal());

            ClassicAssert.AreEqual("intuser2", dn2.UserName);
            ClassicAssert.AreEqual("", dn2.Role);
            ClassicAssert.AreEqual("", dn2.Group);
            ClassicAssert.AreEqual(2, dn2.Root.Count);
            ClassicAssert.AreEqual(4, dn2.Path.Count);
            ClassicAssert.AreEqual("tenant2", dn2.GetTenantNameViaLdapTenantLevel(3));
            ClassicAssert.IsTrue(dn2.IsInternal());

            ClassicAssert.AreEqual("usergroup3", dn3.UserName);
            ClassicAssert.AreEqual("usergroup3", dn3.Role);
            ClassicAssert.AreEqual("usergroup3", dn3.Group);
            ClassicAssert.AreEqual(2, dn3.Root.Count);
            ClassicAssert.AreEqual("somewhere", dn3.Root[0]);
            ClassicAssert.AreEqual(3, dn3.Path.Count);
            ClassicAssert.AreEqual("groups", dn3.Path[0]);
            ClassicAssert.AreEqual("", dn3.GetTenantNameViaLdapTenantLevel(0));
            ClassicAssert.IsFalse(dn3.IsInternal());

            ClassicAssert.AreEqual("Mustermann, Max", dn4.UserName);
            ClassicAssert.AreEqual("Mustermann, Max", dn4.Role);
            ClassicAssert.AreEqual("Mustermann, Max", dn4.Group);
            ClassicAssert.AreEqual(2, dn4.Root.Count);
            ClassicAssert.AreEqual("users", dn4.Path[0]);

            ClassicAssert.AreEqual("Mustermann, Max", dn5.UserName);
            ClassicAssert.AreEqual("Mustermann, Max", dn5.Role);
            ClassicAssert.AreEqual("Mustermann, Max", dn5.Group);
            ClassicAssert.AreEqual("users", dn5.Path[0]);

            ClassicAssert.AreEqual(@"Backslash\Name", dn6.UserName);
            ClassicAssert.AreEqual(@"Backslash\Name", dn6.Role);
            ClassicAssert.AreEqual(@"Backslash\Name", dn6.Group);

            ClassicAssert.AreEqual("Müller", dn7.UserName);
            ClassicAssert.AreEqual("Müller", dn7.Role);
            ClassicAssert.AreEqual("Müller", dn7.Group);
        }

        [TestCase(@"cn=Müller \2C (xy),ou=users,dc=example,dc=com", @"cn=Müller \, (xy),ou=users,dc=example,dc=com")]
        [TestCase(@"cn=M\C3\BCller \2C (xy),ou=users,dc=example,dc=com", @"cn=Müller \, (xy),ou=users,dc=example,dc=com")]
        [TestCase(@"CN=User\, Example,OU=Users,DC=Example,DC=COM", @"cn=User\2C Example,ou=users,dc=example,dc=com")]
        public void NormalizeDnForComparison_TreatsEquivalentEscapedDnsAsEqual(string leftDn, string rightDn)
        {
            string normalizedLeft = DistName.NormalizeDnForComparison(leftDn);
            string normalizedRight = DistName.NormalizeDnForComparison(rightDn);

            Assert.That(normalizedLeft, Is.EqualTo(normalizedRight));
        }

        [TestCase(@"CN=User\, Example,OU=Users,DC=Example,DC=COM", @"cn=User\2C Example,ou=users,dc=example,dc=com")]
        [TestCase(@"cn=M\C3\BCller,ou=users,dc=example,dc=com", @"CN=Müller,OU=Users,DC=Example,DC=COM")]
        public void DnEquals_TreatsCaseAndEscapedDnsAsEqual(string leftDn, string rightDn)
        {
            Assert.That(DistName.DnEquals(leftDn, rightDn), Is.True);
        }

        [TestCase(@"cn=a\,ou=b,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase(@"cn=a\2cou=b,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase(@"cn=a\2Cou=b,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase(@"cn=FWO-Admins\,ou=fwo,ou=groups,dc=corp", "cn=FWO-Admins,ou=fwo,ou=groups,dc=corp")]
        [TestCase(@"cn=a\+sn=b,dc=c", "cn=a+sn=b,dc=c")]
        [TestCase(@"cn=a\;ou=b,dc=c", "cn=a;ou=b,dc=c")]
        [TestCase(@"cn=a\3bou=b,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase(@"cn=a\=b,dc=c", "cn=a,b=,dc=c")]
        [TestCase(@"cn=\ff,dc=c", @"cn=\fe,dc=c")]
        [TestCase(@"cn=\ff,dc=c", @"cn=\ff,dc=c")]
        [TestCase(@"dc=c,cn=a\", @"dc=c,cn=a\")]
        public void DnEquals_KeepsEscapedSeparatorsAndUndecodableDnsApart(string leftDn, string rightDn)
        {
            Assert.That(DistName.DnEquals(leftDn, rightDn), Is.False);
        }

        [TestCase("cn=a, ou=b ,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase("cn=a+sn=b,dc=c", "sn=b+cn=a,dc=c")]
        [TestCase(@"cn=a\2c b,dc=c", @"cn=a\, b,dc=c")]
        [TestCase(@"cn=a\2Cb,dc=c", @"cn=A\,B,DC=C")]
        [TestCase(@"cn=x\ ,dc=c", @"cn=x\20,dc=c")]
        [TestCase(@"cn=\#x,dc=c", @"cn=\23x,dc=c")]
        [TestCase("cn=a;ou=b,dc=c", "cn=a,ou=b,dc=c")]
        [TestCase("AppOwners", "appowners")]
        public void DnEquals_TreatsEquivalentFormsAsEqual(string leftDn, string rightDn)
        {
            Assert.That(DistName.DnEquals(leftDn, rightDn), Is.True);
            Assert.That(DistName.NormalizeDnForComparison(leftDn), Is.EqualTo(DistName.NormalizeDnForComparison(rightDn)));
        }

        [Test]
        public void NormalizeDnForComparison_KeepsUndecodableDnApartFromValidOnes()
        {
            string undecodable = DistName.NormalizeDnForComparison(@"cn=\ff,dc=c");

            Assert.Multiple(() =>
            {
                Assert.That(undecodable, Does.StartWith("\0"));
                Assert.That(undecodable, Is.Not.EqualTo(DistName.NormalizeDnForComparison(@"cn=\fe,dc=c")));
                Assert.That(DistName.DnComparer.Equals(@"cn=\ff,dc=c", @"cn=\ff,dc=c"), Is.False);
            });
        }

        [TestCase(null, null)]
        [TestCase(null, "")]
        [TestCase("", "")]
        [TestCase(" ", "cn=user,dc=example,dc=com")]
        public void DnEquals_DoesNotTreatMissingDnsAsEqual(string? leftDn, string? rightDn)
        {
            Assert.That(DistName.DnEquals(leftDn, rightDn), Is.False);
        }

        [Test]
        public void DnComparer_DeduplicatesCaseAndEscapedDns()
        {
            HashSet<string> dns = new(DistName.DnComparer)
            {
                @"CN=User\, Example,OU=Users,DC=Example,DC=COM",
                @"cn=User\2C Example,ou=users,dc=example,dc=com"
            };

            Assert.That(dns, Has.Count.EqualTo(1));
        }
    }
}
