using FWO.Basics;
using NUnit.Framework;
using System.Collections.Generic;

namespace FWO.Test
{
    [TestFixture]
    public class OwnerResponsibleRoleHelperTest
    {
        [TestCase(Roles.Admin, false)]
        [TestCase(Roles.Auditor, false)]
        [TestCase(Roles.ReporterViewAll, false)]
        [TestCase(Roles.Anonymous, false)]
        [TestCase(Roles.MiddlewareServer, false)]
        [TestCase(Roles.Importer, false)]
        [TestCase(Roles.Reporter, true)]
        [TestCase(Roles.Modeller, true)]
        [TestCase(Roles.Recertifier, true)]
        [TestCase(Roles.Requester, true)]
        public void IsImportAssignableRoleRefusesRolesBeyondOwnerScope(string role, bool expected)
        {
            Assert.That(OwnerResponsibleRoleHelper.IsImportAssignableRole(role), Is.EqualTo(expected));
        }

        [Test]
        public void FilterRolesRemovesModellingAndRecertWhenDisallowed()
        {
            List<string> roles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter];

            List<string> filtered = OwnerResponsibleRoleHelper.FilterRoles(roles, false, false);

            Assert.That(filtered, Is.EquivalentTo(new[] { Roles.Reporter }));
        }

        [Test]
        public void FilterRolesKeepsAllRolesWhenAllowed()
        {
            List<string> roles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter];

            List<string> filtered = OwnerResponsibleRoleHelper.FilterRoles(roles, true, true);

            Assert.That(filtered, Is.EquivalentTo(roles));
        }

        [Test]
        public void FilterRolesRemovesModellingOnlyWhenModellingIsDisallowed()
        {
            List<string> roles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter];

            List<string> filtered = OwnerResponsibleRoleHelper.FilterRoles(roles, false, true);

            Assert.That(filtered, Is.EquivalentTo(new[] { Roles.Recertifier, Roles.Reporter }));
        }

        [Test]
        public void FilterRolesRemovesRecertificationOnlyWhenRecertificationIsDisallowed()
        {
            List<string> roles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter];

            List<string> filtered = OwnerResponsibleRoleHelper.FilterRoles(roles, true, false);

            Assert.That(filtered, Is.EquivalentTo(new[] { Roles.Modeller, Roles.Reporter }));
        }
    }
}
