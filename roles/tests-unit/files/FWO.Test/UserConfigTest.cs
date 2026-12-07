using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UserConfigTest
    {
        [Test]
        public void CanViewSecrets_IsTrueForAdmin()
        {
            SimulatedUserConfig userConfig = CreateUserConfig([Roles.Admin], GlobalConst.kUserRolesSelection);

            Assert.That(userConfig.CanViewSecrets(), Is.True);
        }

        [Test]
        public void CanViewSecrets_IsFalseForAuditor()
        {
            SimulatedUserConfig userConfig = CreateUserConfig([Roles.Auditor], GlobalConst.kUserRolesSelection);

            Assert.That(userConfig.CanViewSecrets(), Is.False);
        }

        [Test]
        public void CanViewSecrets_IsFalseWithoutRoles()
        {
            SimulatedUserConfig userConfig = CreateUserConfig([], GlobalConst.kUserRolesSelection);

            Assert.That(userConfig.CanViewSecrets(), Is.False);
        }

        [Test]
        public void CanViewSecrets_FollowsAdminOrAuditorExecutionMode()
        {
            SimulatedUserConfig adminMode = CreateUserConfig([Roles.Admin, Roles.Auditor], Roles.Admin);
            SimulatedUserConfig auditorMode = CreateUserConfig([Roles.Admin, Roles.Auditor], Roles.Auditor);

            Assert.Multiple(() =>
            {
                Assert.That(adminMode.CanViewSecrets(), Is.True);
                Assert.That(auditorMode.CanViewSecrets(), Is.False);
            });
        }

        [Test]
        public void CanViewSecrets_IsFalseForAdminInUserRolesExecutionMode()
        {
            SimulatedUserConfig userRolesMode = CreateUserConfig([Roles.Admin, Roles.Modeller], GlobalConst.kUserRolesSelection);
            SimulatedUserConfig adminMode = CreateUserConfig([Roles.Admin, Roles.Modeller], Roles.Admin);

            Assert.Multiple(() =>
            {
                Assert.That(userRolesMode.CanViewSecrets(), Is.False);
                Assert.That(adminMode.CanViewSecrets(), Is.True);
            });
        }

        private static SimulatedUserConfig CreateUserConfig(List<string> roles, string executionMode)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = roles;
            userConfig.SetExecutionMode(executionMode);
            return userConfig;
        }
    }
}
