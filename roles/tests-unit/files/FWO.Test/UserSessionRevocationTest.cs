using FWO.Data;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Test.Helpers;
using NUnit.Framework;
using Novell.Directory.Ldap;

namespace FWO.Test
{
    [TestFixture]
    internal class UserSessionRevocationTest
    {
        private const string kUserSearchPath = "ou=users,dc=fworch,dc=internal";
        private const string kGroupSearchPath = "ou=groups,dc=fworch,dc=internal";
        private const string kGroupDn = "cn=AppOwners,ou=groups,dc=fworch,dc=internal";
        private const string kNestedGroupDn = "cn=Nested,ou=groups,dc=fworch,dc=internal";
        private const string kUserDn = "uid=user1,ou=users,dc=fworch,dc=internal";
        private const string kMemberDn = "uid=member,ou=users,dc=fworch,dc=internal";
        private const string kNestedMemberDn = "uid=nested,ou=users,dc=fworch,dc=internal";
        private const string kUnknownDn = "uid=unknown,ou=users,dc=fworch,dc=internal";
        private const string kReason = "test change";
        private static readonly string kSearchPassword = LdapTestSupport.CreateEncryptedSecret("searchpwd");
        private static readonly string[] kGroupMembers = { kMemberDn, kNestedGroupDn };
        private static readonly string[] kNestedGroupMembers = { kNestedMemberDn };
        private static readonly List<string> kUserDnList = [kUserDn];
        private static readonly List<string> kGroupDnList = [kGroupDn];
        private static readonly List<string> kUnknownDnList = [kUnknownDn];
        private static readonly List<int> kUserIds = [3, 5];

        [Test]
        public async Task ResolveLocalUserIds_MatchesUserDnsIgnoringCase()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);
            List<string> upperCaseDns = [kUserDn.ToUpperInvariant()];

            List<int> userIds = await revocation.ResolveLocalUserIds(upperCaseDns);

            Assert.That(userIds, Is.EqualTo(new List<int> { 1 }));
        }

        [Test]
        public async Task ResolveLocalUserIds_FollowsNestedGroups()
        {
            RecordingLdapClient client = new()
            {
                ReadResultsByDn =
                {
                    [kGroupDn] = LdapTestSupport.CreateEntry(kGroupDn, new LdapAttribute("uniqueMember", kGroupMembers)),
                    [kNestedGroupDn] = LdapTestSupport.CreateEntry(kNestedGroupDn, new LdapAttribute("uniqueMember", kNestedGroupMembers))
                }
            };
            UserSessionRevocation revocation = new(CreateApiConnection(), [CreateGroupLdap(client)]);

            List<int> userIds = await revocation.ResolveLocalUserIds(kGroupDnList);

            Assert.That(userIds, Is.EquivalentTo([2, 4]));
        }

        [Test]
        public async Task ResolveLocalUserIds_IgnoresDnsWithoutLocalUser()
        {
            UserSessionRevocation revocation = new(CreateApiConnection(), []);

            List<int> userIds = await revocation.ResolveLocalUserIds(kUnknownDnList);

            Assert.That(userIds, Is.Empty);
        }

        [Test]
        public async Task ResolveLocalUserIds_ReturnsNoUserWhenTheUsersCannotBeRead()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            apiConnection.UserQueryException = new InvalidOperationException("api down");
            UserSessionRevocation revocation = new(apiConnection, []);

            List<int> userIds = await revocation.ResolveLocalUserIds(kUserDnList);

            Assert.That(userIds, Is.Empty);
        }

        [Test]
        public async Task RevokeSessions_RevokesTheTokensOfAllGivenUsers()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            apiConnection.RevokedRows = 4;
            UserSessionRevocation revocation = new(apiConnection, []);

            int revoked = await revocation.RevokeSessions(kUserIds, kReason);

            Assert.That(revoked, Is.EqualTo(4));
            Assert.That(apiConnection.RevokedUserIds, Is.EqualTo(new List<List<int>> { kUserIds }));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task RevokeSessions_NamesTheActingUserInTheAuditLog()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            apiConnection.RevokedRows = 2;
            UserSessionRevocation revocation = new(apiConnection, []);

            string log = await ConsoleOutput.CaptureAsync(() => revocation.RevokeSessions(kUserIds, kReason, new AuditActor("jdoe", "uid=jdoe,ou=users,dc=fworch,dc=internal")));

            Assert.That(log, Does.Contain($"{kReason}: ended 2 session(s)").And.Contain("by User: jdoe (DN: uid=jdoe,ou=users,dc=fworch,dc=internal)"));
        }

        [Test]
        public async Task RevokeSessions_SendsNothingWithoutUsers()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);

            int revoked = await revocation.RevokeSessions([], kReason);

            Assert.That(revoked, Is.Zero);
            Assert.That(apiConnection.RevokedUserIds, Is.Empty);
        }

        [Test]
        public async Task RevokeSessions_DoesNotThrowWhenTheRevocationFails()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            apiConnection.RevocationException = new InvalidOperationException("api down");
            UserSessionRevocation revocation = new(apiConnection, []);

            int revoked = await revocation.RevokeSessions(kUserIds, kReason);

            Assert.That(revoked, Is.Zero);
        }

        [Test]
        public async Task RevokeSessionsOfUser_RevokesTheTokensOfTheUser()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);

            await revocation.RevokeSessionsOfUser(7, kReason);

            Assert.That(apiConnection.RevokedUserIds, Is.EqualTo(new List<List<int>> { new() { 7 } }));
        }

        [Test]
        public async Task RevokeOtherSessionsOfUser_KeepsOnlyTheGivenSession()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);

            int? revoked = await revocation.RevokeOtherSessionsOfUser(7, "current-session-token", kReason);

            Assert.Multiple(() =>
            {
                Assert.That(revoked, Is.EqualTo(1));
                Assert.That(apiConnection.KeptSessionRevocations,
                    Is.EqualTo(new List<(int, string)> { (7, AuthManager.GenerateTokenHash("current-session-token")) }));
                Assert.That(apiConnection.RevokedUserIds, Is.Empty);
            });
        }

        [Test]
        public async Task RevokeOtherSessionsOfUser_WithoutSessionToKeepRevokesAllSessions()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);

            await revocation.RevokeOtherSessionsOfUser(7, "", kReason);

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RevokedUserIds, Is.EqualTo(new List<List<int>> { new() { 7 } }));
                Assert.That(apiConnection.KeptSessionRevocations, Is.Empty);
            });
        }

        [TestCase("current-session-token", "other session(s)")]
        [TestCase("", "session(s)")]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task RevokeOtherSessionsOfUser_NamesTheActingUserInTheAuditLog(string keptRefreshToken, string endedSessions)
        {
            UserSessionRevocation revocation = new(CreateApiConnection(), []);
            AuditActor actor = new("jdoe", "uid=jdoe,ou=users,dc=fworch,dc=internal");

            string log = await ConsoleOutput.CaptureAsync(() => revocation.RevokeOtherSessionsOfUser(7, keptRefreshToken, kReason, actor));

            Assert.That(log, Does.Match($"{kReason}: ended \\d+ {System.Text.RegularExpressions.Regex.Escape(endedSessions)}")
                .And.Contain("by User: jdoe (DN: uid=jdoe,ou=users,dc=fworch,dc=internal)"));
        }

        [Test]
        public async Task RevokeOtherSessionsOfUser_DistinguishesFailureFromZeroRows()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            apiConnection.RevocationException = new InvalidOperationException("api down");
            UserSessionRevocation revocation = new(apiConnection, []);

            int? revoked = await revocation.RevokeOtherSessionsOfUser(7, "current-session-token", kReason);

            Assert.That(revoked, Is.Null);
        }

        [Test]
        public async Task RevokeSessionsOfDns_RevokesTheTokensOfTheResolvedUsers()
        {
            SessionRevocationApiConnection apiConnection = CreateApiConnection();
            UserSessionRevocation revocation = new(apiConnection, []);

            await revocation.RevokeSessionsOfDns(kUserDnList, kReason);

            Assert.That(apiConnection.RevokedUserIds, Is.EqualTo(new List<List<int>> { new() { 1 } }));
        }

        internal static SessionRevocationApiConnection CreateApiConnection()
        {
            SessionRevocationApiConnection apiConnection = new();
            apiConnection.LocalUsers.Add(new UiUser { DbId = 1, Dn = kUserDn });
            apiConnection.LocalUsers.Add(new UiUser { DbId = 2, Dn = kMemberDn });
            apiConnection.LocalUsers.Add(new UiUser { DbId = 4, Dn = kNestedMemberDn });
            return apiConnection;
        }

        private static TestableLdap CreateGroupLdap(RecordingLdapClient client)
        {
            return new TestableLdap(client)
            {
                Id = 1,
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = "cn=search,dc=fworch,dc=internal",
                SearchUserPwd = kSearchPassword,
                UserSearchPath = kUserSearchPath,
                GroupSearchPath = kGroupSearchPath,
                GroupWritePath = kGroupSearchPath
            };
        }
    }
}
