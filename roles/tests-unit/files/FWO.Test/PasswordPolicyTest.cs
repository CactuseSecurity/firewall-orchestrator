using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    public class PasswordPolicyTest
    {
        [TestCaseSource(nameof(InvalidPasswordCases))]
        public void CheckPolicy_ReturnsExpectedFailure(string password, Action<GlobalConfig> configureGlobalConfig, string expectedError)
        {
            GlobalConfig globalConfig = CreateGlobalConfig();
            configureGlobalConfig(globalConfig);
            SimulatedUserConfig userConfig = new();

            bool result = PasswordPolicy.CheckPolicy(password, globalConfig, userConfig, out string errorMsg);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(errorMsg, Is.EqualTo(expectedError));
            });
        }

        [Test]
        public void CheckPolicy_ReturnsTrueForValidPassword()
        {
            GlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.PwMinLength = 8;
            globalConfig.PwUpperCaseRequired = true;
            globalConfig.PwLowerCaseRequired = true;
            globalConfig.PwNumberRequired = true;
            globalConfig.PwSpecialCharactersRequired = true;
            SimulatedUserConfig userConfig = new();

            bool result = PasswordPolicy.CheckPolicy("Abc1!def", globalConfig, userConfig, out string errorMsg);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(errorMsg, Is.Empty);
            });
        }

        [TestCase('!')]
        [TestCase('?')]
        [TestCase('(')]
        [TestCase(')')]
        [TestCase('{')]
        [TestCase('}')]
        [TestCase('=')]
        [TestCase('~')]
        [TestCase('$')]
        [TestCase('%')]
        [TestCase('&')]
        [TestCase('#')]
        [TestCase('*')]
        [TestCase('-')]
        [TestCase('+')]
        [TestCase('.')]
        [TestCase(',')]
        [TestCase('_')]
        public void CheckPolicy_AcceptsEveryListedSpecialCharacter(char specialCharacter)
        {
            GlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.PwSpecialCharactersRequired = true;
            SimulatedUserConfig userConfig = new();

            bool result = PasswordPolicy.CheckPolicy($"abcd{specialCharacter}efg", globalConfig, userConfig, out string errorMsg);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(errorMsg, Is.Empty);
            });
        }

        [Test]
        public void DefaultPolicy_RequiresLengthOnly()
        {
            ConfigData defaults = new();

            Assert.Multiple(() =>
            {
                Assert.That(defaults.PwMinLength, Is.EqualTo(15));
                Assert.That(defaults.PwUpperCaseRequired, Is.False);
                Assert.That(defaults.PwLowerCaseRequired, Is.False);
                Assert.That(defaults.PwNumberRequired, Is.False);
                Assert.That(defaults.PwSpecialCharactersRequired, Is.False);
            });
        }

        [Test]
        public void DefaultPolicy_RejectsShortAndAcceptsLongPassword()
        {
            SimulatedGlobalConfig globalConfig = new();
            SimulatedUserConfig userConfig = new();

            bool shortResult = PasswordPolicy.CheckPolicy(new string('a', 14), globalConfig, userConfig, out string shortError);
            bool longResult = PasswordPolicy.CheckPolicy(new string('a', 15), globalConfig, userConfig, out string longError);

            Assert.Multiple(() =>
            {
                Assert.That(shortResult, Is.False);
                Assert.That(shortError, Is.EqualTo("E5411" + 15));
                Assert.That(longResult, Is.True);
                Assert.That(longError, Is.Empty);
            });
        }

        private static IEnumerable<TestCaseData> InvalidPasswordCases()
        {
            yield return new TestCaseData("Ab1!", new Action<GlobalConfig>(config => config.PwMinLength = 8), "E5411" + 8);
            yield return new TestCaseData("abcdef1!", new Action<GlobalConfig>(config =>
            {
                config.PwUpperCaseRequired = true;
            }), "E5412");
            yield return new TestCaseData("ABCDEF1!", new Action<GlobalConfig>(config =>
            {
                config.PwLowerCaseRequired = true;
            }), "E5413");
            yield return new TestCaseData("Abcdefgh!", new Action<GlobalConfig>(config =>
            {
                config.PwNumberRequired = true;
            }), "E5414");
            yield return new TestCaseData("Abcdef12", new Action<GlobalConfig>(config =>
            {
                config.PwSpecialCharactersRequired = true;
            }), "E5415");
        }

        private static SimulatedGlobalConfig CreateGlobalConfig()
        {
            return new SimulatedGlobalConfig
            {
                PwMinLength = 4,
                PwUpperCaseRequired = false,
                PwLowerCaseRequired = false,
                PwNumberRequired = false,
                PwSpecialCharactersRequired = false
            };
        }
    }
}
