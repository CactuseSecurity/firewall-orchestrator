using FWO.Data.Modelling;
using NUnit.Framework;
using NUnit.Framework.Legacy;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class ModellingNamingConventionTest
    {
        private const string kNamingConventionWithNulls = "{\"networkAreaRequired\":true,\"fixedPartLength\":4,\"freePartLength\":5," +
            "\"networkAreaPattern\":null,\"appRolePattern\":null,\"applicationZone\":null," +
            "\"appServerPrefix\":null,\"networkPrefix\":null,\"ipRangePrefix\":null}";

        /// <summary>
        /// Verifies that stored null patterns are replaced during deserialization.
        /// </summary>
        [Test]
        public void FromJson_WithNullPatterns_ReturnsNormalizedConvention()
        {
            ModellingNamingConvention namingConvention = ModellingNamingConvention.FromJson(kNamingConventionWithNulls);

            Assert.Multiple(() =>
            {
                Assert.That(namingConvention.NetworkAreaPattern, Is.Empty);
                Assert.That(namingConvention.AppRolePattern, Is.Empty);
                Assert.That(namingConvention.AppZone, Is.Empty);
                Assert.That(namingConvention.AppServerPrefix, Is.Empty);
                Assert.That(namingConvention.NetworkPrefix, Is.Empty);
                Assert.That(namingConvention.IpRangePrefix, Is.Empty);
                Assert.That(namingConvention.NetworkAreaRequired, Is.True);
                Assert.That(namingConvention.FixedPartLength, Is.EqualTo(4));
                Assert.That(namingConvention.FreePartLength, Is.EqualTo(5));
            });
        }

        /// <summary>
        /// Verifies that a missing or blank config value results in a default convention.
        /// </summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void FromJson_WithoutContent_ReturnsDefaultConvention(string? json)
        {
            ModellingNamingConvention namingConvention = ModellingNamingConvention.FromJson(json);

            Assert.Multiple(() =>
            {
                Assert.That(namingConvention.NetworkAreaPattern, Is.Empty);
                Assert.That(namingConvention.AppRolePattern, Is.Empty);
                Assert.That(namingConvention.FixedPartLength, Is.Zero);
            });
        }

        /// <summary>
        /// Verifies that a stored json null value results in a default convention.
        /// </summary>
        [Test]
        public void FromJson_WithJsonNull_ReturnsDefaultConvention()
        {
            ModellingNamingConvention namingConvention = ModellingNamingConvention.FromJson("null");

            ClassicAssert.AreEqual("", namingConvention.AppRolePattern);
        }

        /// <summary>
        /// Verifies that the settings are preserved for a valid convention.
        /// </summary>
        [Test]
        public void FromJson_WithCompleteConvention_KeepsValues()
        {
            ModellingNamingConvention namingConvention = ModellingNamingConvention.FromJson(
                "{\"networkAreaRequired\":true,\"useAppPart\":true,\"fixedPartLength\":4,\"freePartLength\":5," +
                "\"networkAreaPattern\":\"NA\",\"appRolePattern\":\"AR\",\"applicationZone\":\"AZ\"}");

            Assert.Multiple(() =>
            {
                Assert.That(namingConvention.NetworkAreaPattern, Is.EqualTo("NA"));
                Assert.That(namingConvention.AppRolePattern, Is.EqualTo("AR"));
                Assert.That(namingConvention.AppZone, Is.EqualTo("AZ"));
                Assert.That(namingConvention.UseAppPart, Is.True);
                Assert.That(namingConvention.IsFixedPartLengthValid(), Is.True);
            });
        }

        /// <summary>
        /// Verifies that negative lengths of a hand edited config are repaired.
        /// </summary>
        [Test]
        public void Normalize_WithNegativeLengths_ResetsThemToZero()
        {
            ModellingNamingConvention namingConvention = new()
            {
                FixedPartLength = -3,
                FreePartLength = -1
            };

            namingConvention.Normalize();

            Assert.Multiple(() =>
            {
                Assert.That(namingConvention.FixedPartLength, Is.Zero);
                Assert.That(namingConvention.FreePartLength, Is.Zero);
            });
        }

        /// <summary>
        /// Verifies that a fixed part which does not exceed the network area pattern is detected.
        /// At equal length no area specific position is left over.
        /// </summary>
        [TestCase(0, "", false)]
        [TestCase(1, "", true)]
        [TestCase(0, "NA", false)]
        [TestCase(1, "NA", false)]
        [TestCase(2, "NA", false)]
        [TestCase(3, "NA", true)]
        [TestCase(4, "NA", true)]
        public void IsFixedPartLengthValid_ChecksNetworkAreaPattern(int fixedPartLength, string networkAreaPattern, bool expectedResult)
        {
            ModellingNamingConvention namingConvention = new()
            {
                FixedPartLength = fixedPartLength,
                NetworkAreaPattern = networkAreaPattern
            };

            ClassicAssert.AreEqual(expectedResult, namingConvention.IsFixedPartLengthValid());
        }

        /// <summary>
        /// Verifies that an app role pattern of a different length than the network area pattern is detected.
        /// A longer one pushes the area specific content out of the fixed part, a shorter one leaves the
        /// converted identifier too short, so that it is padded with a filler.
        /// </summary>
        [TestCase("NA", "AR", true)]
        [TestCase("NET", "ARO", true)]
        [TestCase("", "", true)]
        [TestCase("NA", "A", false)]
        [TestCase("NA", "", false)]
        [TestCase("NET", "AR", false)]
        [TestCase("NA", "ARX", false)]
        [TestCase("", "AR", false)]
        public void IsAppRolePatternLengthValid_ComparesWithNetworkAreaPattern(string networkAreaPattern, string appRolePattern, bool expectedResult)
        {
            ModellingNamingConvention namingConvention = new()
            {
                FixedPartLength = 4,
                NetworkAreaPattern = networkAreaPattern,
                AppRolePattern = appRolePattern
            };

            ClassicAssert.AreEqual(expectedResult, namingConvention.IsAppRolePatternLengthValid());
        }

        /// <summary>
        /// Verifies that both length rules are combined and only applied when network areas are used.
        /// </summary>
        [TestCase(true, 4, "NA", "AR", true)]
        [TestCase(true, 1, "NA", "AR", false)]
        [TestCase(true, 2, "NA", "AR", false)]
        [TestCase(true, 4, "NA", "ARX", false)]
        [TestCase(true, 5, "NET", "AR", false)]
        [TestCase(false, 1, "NA", "ARX", true)]
        [TestCase(false, 0, "NA", "AR", true)]
        [TestCase(false, 2, "NA", "AR", true)]
        public void IsAreaConversionValid_CombinesRules(bool networkAreaRequired, int fixedPartLength,
            string networkAreaPattern, string appRolePattern, bool expectedResult)
        {
            ModellingNamingConvention namingConvention = new()
            {
                NetworkAreaRequired = networkAreaRequired,
                FixedPartLength = fixedPartLength,
                NetworkAreaPattern = networkAreaPattern,
                AppRolePattern = appRolePattern
            };

            ClassicAssert.AreEqual(expectedResult, namingConvention.IsAreaConversionValid());
        }

        /// <summary>
        /// Verifies that null patterns do not break the combined check.
        /// </summary>
        [Test]
        public void IsAreaConversionValid_WithNullPatterns_ReturnsTrue()
        {
            ModellingNamingConvention namingConvention = new()
            {
                NetworkAreaRequired = true,
                FixedPartLength = 4,
                NetworkAreaPattern = null!,
                AppRolePattern = null!
            };

            ClassicAssert.IsTrue(namingConvention.IsAreaConversionValid());
        }

        /// <summary>
        /// Verifies that a null network area pattern does not break the validity check,
        /// while a fixed part of length zero still leaves no position for the area.
        /// </summary>
        [TestCase(0, false)]
        [TestCase(1, true)]
        public void IsFixedPartLengthValid_WithNullPattern_ChecksRemainingPositions(int fixedPartLength, bool expectedResult)
        {
            ModellingNamingConvention namingConvention = new()
            {
                FixedPartLength = fixedPartLength,
                NetworkAreaPattern = null!
            };

            ClassicAssert.AreEqual(expectedResult, namingConvention.IsFixedPartLengthValid());
        }

        /// <summary>
        /// Verifies that conventions stored before service group ids and time object names existed get their defaults,
        /// and that invalid time object settings are repaired.
        /// </summary>
        [Test]
        public void FromJson_WithoutServiceGroupAndTimeObjectSettings_UsesDefaults()
        {
            ModellingNamingConvention old = ModellingNamingConvention.FromJson("{\"useAppPart\":true,\"freePartLength\":3}");
            ModellingNamingConvention invalid = ModellingNamingConvention.FromJson(
                "{\"serviceGroupPattern\":null,\"timeObjectDateFormat\":\"MM/dd\",\"timeObjectPrefix\":\"abcdefghi\",\"timeObjectApproverPrefix\":null}");
            ModellingNamingConvention tooLong = ModellingNamingConvention.FromJson("{\"timeObjectDateFormat\":\"yyMMdd\",\"timeObjectPrefix\":\" abcdefgh \"}");
            ModellingNamingConvention approver = ModellingNamingConvention.FromJson("{\"timeObjectApproverPrefix\":\"apr\"}");

            Assert.Multiple(() =>
            {
                Assert.That(old.ServiceGroupPattern, Is.EqualTo("SG"));
                Assert.That(old.TimeObjectDateFormat, Is.EqualTo("yyyyMMdd"));
                Assert.That(old.TimeObjectPrefix, Is.Empty);
                Assert.That(old.TimeObjectApproverPrefix, Is.Empty);
                Assert.That(invalid.ServiceGroupPattern, Is.EqualTo("SG"));
                Assert.That(invalid.TimeObjectDateFormat, Is.EqualTo("yyyyMMdd"));
                Assert.That(invalid.TimeObjectPrefix, Is.EqualTo("abc"));
                Assert.That(invalid.TimeObjectApproverPrefix, Is.Empty);
                Assert.That(tooLong.TimeObjectPrefix, Is.EqualTo("abcde"));
                Assert.That(approver.TimeObjectApproverPrefix, Is.EqualTo("apr"), "the approver prefix is stored, though not used yet");
            });
        }

        /// <summary>
        /// Verifies that service group ids use the service group pattern as fixed part and the app and free part of the convention.
        /// </summary>
        [Test]
        public void ForServiceGroups_UsesThePatternAsFixedPart()
        {
            ModellingNamingConvention convention = new() { UseAppPart = true, FixedPartLength = 4, FreePartLength = 3, ServiceGroupPattern = "SGX" };
            ModellingNamingConvention serviceGroups = convention.ForServiceGroups();
            ModellingManagedIdString idString = new() { NamingConvention = serviceGroups };
            idString.FixedPart = serviceGroups.ServiceGroupPattern;
            idString.SetAppPartFromExtId("APP-1234");
            idString.FreePart = "001";

            Assert.Multiple(() =>
            {
                Assert.That(serviceGroups.FixedPartLength, Is.EqualTo(3));
                Assert.That(serviceGroups.FreePartLength, Is.EqualTo(3));
                Assert.That(serviceGroups.UseAppPart, Is.True);
                Assert.That(idString.Whole, Is.EqualTo("SGX01234-001"));
                Assert.That(idString.CombinedFixPart, Is.EqualTo("SGX01234"));
            });
        }

        [Test]
        public void Normalize_ShortensTheApproverPrefixLikeThePrefix()
        {
            ModellingNamingConvention convention = new() { TimeObjectDateFormat = "yyyyMMdd", TimeObjectApproverPrefix = " approver " };
            convention.Normalize();
            Assert.That(convention.TimeObjectApproverPrefix, Is.EqualTo("app"));
        }
    }
}
