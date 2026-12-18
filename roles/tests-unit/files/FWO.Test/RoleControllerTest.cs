using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using FWO.Middleware.Server.Controllers;
using NUnit.Framework;
using Novell.Directory.Ldap;
using MiddlewareLdap = FWO.Middleware.Server.Ldap;

namespace FWO.Test
{
    [TestFixture]
    internal class RoleControllerTest
    {
        private static readonly string kRoleSearchPath = "ou=roles,dc=fworch,dc=internal";
        private static readonly string kInternalUserSearchPath = "ou=users,dc=fworch,dc=internal";
        private static readonly string kSearchUser = "cn=search,dc=fworch,dc=internal";
        private static readonly string kWriteUser = "cn=write,dc=fworch,dc=internal";
        private static readonly string kSearchPassword = LdapTestSupport.CreateEncryptedSecret("searchpwd");
        private static readonly string kRoleDn = "cn=AppOwners,ou=roles,dc=fworch,dc=internal";
        private static readonly string kApproverRoleDn = "cn=approver,ou=roles,dc=fworch,dc=internal";
        private static readonly string kRoleMemberDn = "uid=user1,ou=users,dc=fworch,dc=internal";
        private static readonly string[] kRoleDescription = { "Application owners" };
        private static readonly string[] kRoleMembers = { kRoleMemberDn };

        [Test]
        public async Task Get_ReturnsRolesFromLdap()
        {
            RecordingLdapClient client = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry(
                        kRoleDn,
                        new LdapAttribute("description", kRoleDescription),
                        new LdapAttribute("uniqueMember", kRoleMembers)))
            };
            MiddlewareLdap ldap = CreateRoleLdap(client);
            RoleController controller = CreateController(ldap, Roles.Admin);

            List<RoleGetReturnParameters> result = await controller.Get();

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Role, Is.EqualTo(kRoleDn));
            Assert.That(result[0].Attributes, Has.Count.EqualTo(2));
            Assert.That(client.SearchCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Get_ReturnsOnlyWorkflowRolesToWorkflowCaller()
        {
            RecordingLdapClient client = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry(kRoleDn,
                        new LdapAttribute("description", kRoleDescription), new LdapAttribute("uniqueMember", kRoleMembers)),
                    LdapTestSupport.CreateEntry(kApproverRoleDn,
                        new LdapAttribute("description", kRoleDescription), new LdapAttribute("uniqueMember", kRoleMembers)))
            };
            RoleController controller = CreateController(CreateRoleLdap(client), Roles.Requester);

            List<RoleGetReturnParameters> result = await controller.Get();

            Assert.That(result.Select(role => role.Role), Is.EqualTo(new List<string> { kApproverRoleDn }));
        }

        [Test]
        public void FilterWorkflowRoles_KeepsWorkflowRolesOnly()
        {
            List<RoleGetReturnParameters> roles =
            [
                new() { Role = "cn=admin,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=auditor,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=modeller,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=requester,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=approver,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=planner,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=implementer,ou=role,dc=fworch,dc=internal" },
                new() { Role = "cn=reviewer,ou=role,dc=fworch,dc=internal" }
            ];

            List<RoleGetReturnParameters> result = RoleController.FilterWorkflowRoles(roles);

            Assert.That(result.Select(role => new DistName(role.Role).Role),
                Is.EquivalentTo((List<string>)[Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer]));
        }

        private static RoleController CreateController(MiddlewareLdap ldap, string callerRole)
        {
            ClaimsIdentity identity = new([new Claim(ClaimTypes.Role, callerRole)], "test", ClaimTypes.Name, ClaimTypes.Role);
            return new RoleController([ldap], new SessionRevocationApiConnection())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
            };
        }

        [Test]
        public async Task AddUser_ReturnsTrueWhenWritableRoleLdapMatches()
        {
            RecordingLdapClient client = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(kRoleDn)
            };
            MiddlewareLdap ldap = CreateWritableRoleLdap(client);
            RoleController controller = new([ldap], new SessionRevocationApiConnection());

            bool result = await controller.AddUser(new RoleAddDeleteUserParameters
            {
                UserDn = "uid=user1,ou=users,dc=fworch,dc=internal",
                Role = kRoleDn
            });

            Assert.That(result, Is.True);
            Assert.That(client.ModifyCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task RemoveUser_ReturnsTrueWhenWritableRoleLdapMatches()
        {
            RecordingLdapClient client = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(
                    kRoleDn,
                    new LdapAttribute("uniqueMember", kRoleMembers))
            };
            MiddlewareLdap ldap = CreateWritableRoleLdap(client);
            RoleController controller = new([ldap], new SessionRevocationApiConnection());

            bool result = await controller.RemoveUser(new RoleAddDeleteUserParameters
            {
                UserDn = "uid=user1,ou=users,dc=fworch,dc=internal",
                Role = kRoleDn
            });

            Assert.That(result, Is.True);
            Assert.That(client.ModifyCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task RemoveUser_EndsTheSessionsOfTheRemovedUser()
        {
            RecordingLdapClient client = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(kRoleDn, new LdapAttribute("uniqueMember", kRoleMembers))
            };
            SessionRevocationApiConnection apiConnection = new();
            apiConnection.LocalUsers.Add(new UiUser { DbId = 11, Dn = kRoleMemberDn });
            RoleController controller = new([CreateWritableRoleLdap(client)], apiConnection);

            bool result = await controller.RemoveUser(new RoleAddDeleteUserParameters { UserDn = kRoleMemberDn, Role = kRoleDn });

            Assert.That(result, Is.True);
            Assert.That(apiConnection.RevokedUserIds, Is.EqualTo(new List<List<int>> { new() { 11 } }));
        }

        [Test]
        public async Task RemoveUser_KeepsTheSessionsWhenNothingWasRemoved()
        {
            SessionRevocationApiConnection apiConnection = new();
            apiConnection.LocalUsers.Add(new UiUser { DbId = 11, Dn = kRoleMemberDn });
            RoleController controller = new([CreateRoleLdap(new RecordingLdapClient())], apiConnection);

            bool result = await controller.RemoveUser(new RoleAddDeleteUserParameters { UserDn = kRoleMemberDn, Role = kRoleDn });

            Assert.That(result, Is.False);
            Assert.That(apiConnection.RevokedUserIds, Is.Empty);
        }

        private static TestableLdap CreateRoleLdap(RecordingLdapClient client)
        {
            return new TestableLdap(client)
            {
                Id = 1,
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                UserSearchPath = kInternalUserSearchPath,
                RoleSearchPath = kRoleSearchPath
            };
        }

        private static TestableLdap CreateWritableRoleLdap(RecordingLdapClient client)
        {
            return new TestableLdap(client)
            {
                Id = 1,
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                WriteUser = kWriteUser,
                WriteUserPwd = "writepwd",
                UserSearchPath = kInternalUserSearchPath,
                RoleSearchPath = kRoleSearchPath
            };
        }
    }
}
