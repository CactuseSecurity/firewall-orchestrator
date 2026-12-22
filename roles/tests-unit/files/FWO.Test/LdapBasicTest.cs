using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Encryption;
using FWO.Middleware.Server;
using Novell.Directory.Ldap;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    // TestConnection_DoesNotDecryptAStoredSecret installs a process wide main key.
    [NonParallelizable]
    internal class LdapBasicTest
    {
        private const string kClearTextSecret = "theClearTextSecret";
        private static readonly string kUserDn = "uid=user,ou=users,dc=example,dc=com";
        private static readonly List<string> kUserDnList = [kUserDn];
        private static readonly string kSearchUser = "cn=search,dc=example,dc=com";
        private static readonly string kSearchPassword = LdapTestSupport.CreateEncryptedSecret("searchpwd");
        private static readonly string kRoleDn = "cn=AppOwners,ou=roles,dc=example,dc=com";
        private static readonly string kGroupDn = "cn=AppOwners,ou=groups,dc=example,dc=com";
        private static readonly string kGroupMemberDn = "uid=groupmember,ou=users,dc=example,dc=com";
        private static readonly string kMail = "user@example.test";
        private static readonly string kDescription = "Application owners";
        private static readonly string[] kOwnerGroupValues = { "ownergroup" };
        private static readonly string[] kUidValues = { "user" };
        private static readonly string[] kOtherUidValues = { "other" };
        private static readonly string[] kMailValues = { kMail };
        private static readonly string[] kDescriptionValues = { kDescription };
        private static readonly string[] kUniqueMemberValues = { kUserDn };
        private static readonly string[] kGroupMemberValues = { kGroupMemberDn };

        [TestCase(true, LdapModification.Add, false)]
        [TestCase(false, LdapModification.Add, true)]
        [TestCase(true, LdapModification.Delete, true)]
        [TestCase(false, LdapModification.Delete, false)]
        public void ShouldModifyMembershipHandlesAddAndDelete(bool memberExists, int modification, bool expected)
        {
            bool result = Ldap.ShouldModifyMembership(memberExists, modification);

            Assert.That(result, Is.EqualTo(expected));
        }

        [Test]
        public void EscapeFilterValue_EncodesReservedCharacters()
        {
            string escaped = Ldap.EscapeFilterValue("a\\b*(c)\0");

            Assert.That(escaped, Is.EqualTo(@"a\5cb\2a\28c\29\00"));
        }

        [TestCase(null)]
        [TestCase("")]
        public void EscapeFilterValue_ReturnsEmptyForMissingInput(string? input)
        {
            Assert.That(Ldap.EscapeFilterValue(input), Is.Empty);
        }

        [Test]
        public void EscapeSearchPattern_EscapesSegmentsButKeepsWildcards()
        {
            string escaped = Ldap.EscapeSearchPattern("cn=User*(test)");

            Assert.That(escaped, Is.EqualTo(@"cn=User*\28test\29"));
        }

        [TestCase("*")]
        [TestCase("a*")]
        [TestCase(@"a\2a")]
        [TestCase("a\0")]
        [TestCase("a(b)")]
        public async Task Login_RejectsFilterSyntaxBeforeConnecting(string name)
        {
            RecordingLdapClient connection = new();
            global::FWO.Test.TestableLdap ldap = new(connection);

            LdapEntry? entry = await ldap.GetLdapEntry(new UiUser { Name = name, Password = "secret" }, true);

            Assert.That(entry, Is.Null);
            Assert.That(ldap.ConnectCount, Is.Zero);
        }

        [TestCase(LdapType.ActiveDirectory, "(sAMAccountName=user)", "uid=")]
        [TestCase(LdapType.OpenLdap, "(uid=user)", "sAMAccountName=")]
        [TestCase(LdapType.Default, "(|(sAMAccountName=user)(uid=user))", "cn=")]
        public async Task Login_SearchesTheTrimmedNameExactlyInTheLoginAttributeOfTheDirectoryType(LdapType type, string expectedFilterPart, string unexpectedFilterPart)
        {
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults()
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                UserSearchPath = "ou=users,dc=example,dc=com",
                Type = (int)type
            };

            await ldap.GetLdapEntry(new UiUser { Name = " user ", Password = "secret" }, true);

            string filter = connection.SearchCalls[0].Filter;
            Assert.That(filter, Does.Contain(expectedFilterPart));
            Assert.That(filter, Does.Not.Contain(unexpectedFilterPart));
            Assert.That(filter, Does.Not.Contain("userPrincipalName").And.Not.Contain("mail="));
        }

        [Test]
        public async Task Login_DoesNotBindAnEntryWhoseNameDiffersFromTheLoginName()
        {
            // e.g. an entry matched by a second uid value or by uid while its sAMAccountName differs
            LdapEntry entry = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("uid", kOtherUidValues));
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(entry)
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            LdapEntry? result = await ldap.GetLdapEntry(new UiUser { Name = "user", Password = "secret" }, true);

            Assert.That(result, Is.Null);
            Assert.That(connection.BindCalls, Is.Empty);
        }

        [Test]
        public async Task Login_RequiresOneMatchingCanonicalUser()
        {
            LdapEntry user = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("uid", kUidValues));
            LdapEntry other = LdapTestSupport.CreateEntry("uid=other,ou=users,dc=example,dc=com", new LdapAttribute("uid", kUidValues));
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(user, other)
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            LdapEntry? entry = await ldap.GetLdapEntry(new UiUser { Name = "user", Password = "secret" }, true);

            Assert.That(entry, Is.Null);
            Assert.That(connection.BindCalls, Is.Empty);
            Assert.That(connection.SearchCalls[0].Filter, Does.Contain("(uid=user)"));
        }

        [Test]
        public async Task Login_BindsOnlyExactCanonicalUser()
        {
            LdapEntry user = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("uid", kUidValues));
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(user)
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            LdapEntry? entry = await ldap.GetLdapEntry(new UiUser { Name = "user", Password = "secret" }, true);

            Assert.That(entry, Is.SameAs(user));
            Assert.That(connection.BindCalls, Has.Count.EqualTo(1));
            Assert.That(connection.BindCalls[0].User, Is.EqualTo(kUserDn));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Login_CancellationDuringTheSearchIsNoInvalidLogin(bool validateCredentials)
        {
            using CancellationTokenSource cancellation = new();
            RecordingLdapClient connection = new()
            {
                // a closed connection ends the search without results
                SearchResponder = (_, _, _, _, _) =>
                {
                    cancellation.Cancel();
                    return LdapTestSupport.CreateSearchResults();
                }
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            await Assert.CatchAsync<OperationCanceledException>(async () =>
                await ldap.GetLdapEntry(new UiUser { Name = "user", Password = "secret" }, validateCredentials, cancellation.Token));
        }

        [Test]
        public async Task Memberships_CancellationDuringTheLookupIsNoEmptyResult()
        {
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            using CancellationTokenSource cancellation = new();
            RecordingLdapClient connection = new()
            {
                SearchResponder = (_, _, _, _, _) =>
                {
                    cancellation.Cancel();
                    return LdapTestSupport.CreateSearchResults();
                }
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                GroupSearchPath = "ou=groups,dc=example,dc=com"
            };

            await Assert.CatchAsync<OperationCanceledException>(async () =>
                await ldap.GetGroups(kUserDnList, cancellation.Token));
        }

        [Test]
        public async Task Login_CancelledRequestDoesNotConnect()
        {
            RecordingLdapClient connection = new();
            global::FWO.Test.TestableLdap ldap = new(connection);
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await ldap.GetLdapEntry(new UiUser { Name = "user", Password = "secret" }, true, cancellation.Token));
            Assert.That(ldap.ConnectCount, Is.Zero);
        }

        [Test]
        public void AttributeHelpers_ReturnExpectedValuesAndFallbacks()
        {
            LdapEntry richUser = Entry("uid=user,ou=users,dc=example,dc=com",
                ("mail", ["user@example.test"]),
                ("givenName", ["Ada"]),
                ("sn", ["Lovelace"]),
                ("sAMAccountName", ["adal"]),
                ("uid", ["fallback"]));

            LdapEntry uidOnlyUser = Entry("uid=other,ou=users,dc=example,dc=com",
                ("uid", ["otheruser"]));

            LdapEntry emptyUser = Entry("uid=empty,ou=users,dc=example,dc=com");

            Assert.Multiple(() =>
            {
                Assert.That(Ldap.GetEmail(richUser), Is.EqualTo("user@example.test"));
                Assert.That(Ldap.GetFirstName(richUser), Is.EqualTo("Ada"));
                Assert.That(Ldap.GetLastName(richUser), Is.EqualTo("Lovelace"));
                Assert.That(Ldap.GetName(richUser), Is.EqualTo("adal"));
                Assert.That(Ldap.GetName(uidOnlyUser), Is.EqualTo("otheruser"));
                Assert.That(Ldap.GetEmail(emptyUser), Is.Empty);
                Assert.That(Ldap.GetFirstName(emptyUser), Is.Empty);
                Assert.That(Ldap.GetLastName(emptyUser), Is.Empty);
                Assert.That(Ldap.GetName(emptyUser), Is.Empty);
            });
        }

        [Test]
        public void IsGroupEntry_DetectsMembershipAttributesAndObjectClasses()
        {
            LdapEntry memberGroup = Entry("cn=member-group,dc=example,dc=com",
                ("member", ["uid=user,dc=example,dc=com"]));
            LdapEntry uniqueMemberGroup = Entry("cn=unique-group,dc=example,dc=com",
                ("uniqueMember", ["uid=user,dc=example,dc=com"]));
            LdapEntry objectClassGroup = Entry("cn=class-group,dc=example,dc=com",
                ("objectClass", ["top", "groupOfUniqueNames"]));
            LdapEntry plainUser = Entry("uid=user,dc=example,dc=com",
                ("objectClass", ["person"]));

            Assert.Multiple(() =>
            {
                Assert.That(Ldap.IsGroupEntry(memberGroup), Is.True);
                Assert.That(Ldap.IsGroupEntry(uniqueMemberGroup), Is.True);
                Assert.That(Ldap.IsGroupEntry(objectClassGroup), Is.True);
                Assert.That(Ldap.IsGroupEntry(plainUser), Is.False);
            });
        }

        [TestCase(@"cn=Müller \2C (xy),ou=users,dc=example,dc=com", @"cn=Müller \, (xy),ou=users,dc=example,dc=com")]
        [TestCase(@"cn=M\C3\BCller \2C (xy),ou=users,dc=example,dc=com", @"cn=Müller \, (xy),ou=users,dc=example,dc=com")]
        [TestCase(@"CN=User\, Example,OU=Users,DC=Example,DC=COM", @"cn=User\2C Example,ou=users,dc=example,dc=com")]
        public void NormalizeDnForComparison_TreatsEquivalentEscapedDnsAsEqual(string leftDn, string rightDn)
        {
            string normalizedLeft = Ldap.NormalizeDnForComparison(leftDn);
            string normalizedRight = Ldap.NormalizeDnForComparison(rightDn);

            Assert.That(normalizedLeft, Is.EqualTo(normalizedRight));
        }

        [Test]
        public void EnableReferralFollowing_SetsConnectionConstraint()
        {
            FakeLdapConnection connection = new();
            MethodInfo? method = typeof(Ldap).GetMethod("EnableReferralFollowing", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.That(method, Is.Not.Null);

            method!.Invoke(null, [connection]);

            Assert.That(connection.Constraints.ReferralFollowing, Is.True);
        }

        [Test]
        public async Task LookupOperations_ReturnFallbackValuesWhenConnectionFails()
        {
            Ldap ldap = FailingLdap();
            UiUser user = new()
            {
                Name = "user",
                Dn = "uid=user,ou=users,dc=example,dc=com",
                Password = "secret"
            };

            LdapEntry? details = await ldap.GetUserDetailsFromLdap(user.Dn);
            LdapEntry? entry = await ldap.GetLdapEntry(user, validateCredentials: false);
            List<LdapUserGetReturnParameters> allUsers = await ldap.GetAllUsers("user");

            Assert.Multiple(() =>
            {
                Assert.That(details, Is.Null);
                Assert.That(entry, Is.Null);
                Assert.That(allUsers, Is.Empty);
            });
        }

        [Test]
        public async Task MutatingOperations_ReturnFallbackValuesWhenConnectionFails()
        {
            Ldap ldap = FailingLdap();

            string changePassword = await ldap.ChangePassword("uid=user,ou=users,dc=example,dc=com", "old", "new");
            string setPassword = await ldap.SetPassword("uid=user,ou=users,dc=example,dc=com", "new");
            bool added = await ldap.AddUser("uid=user,ou=users,dc=example,dc=com", "pw", "user@example.test");
            bool updated = await ldap.UpdateUser("uid=user,ou=users,dc=example,dc=com", "user@example.test");
            LdapUserDeletion deleted = await ldap.DeleteUser("uid=user,ou=users,dc=example,dc=com", null);

            Assert.Multiple(() =>
            {
                Assert.That(changePassword, Is.Not.Empty);
                Assert.That(setPassword, Is.Not.Empty);
                Assert.That(added, Is.False);
                Assert.That(updated, Is.False);
                Assert.That(deleted, Is.EqualTo(LdapUserDeletion.Failed));
            });
        }

        [Test]
        public async Task GetAllUsers_ReturnsUsersFromSearchResults()
        {
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry(
                        "uid=user1,ou=users,dc=example,dc=com",
                        new LdapAttribute("mail", kMailValues)),
                    LdapTestSupport.CreateEntry(
                        "uid=user2,ou=users,dc=example,dc=com",
                        new LdapAttribute("uid", kUidValues)))
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            List<LdapUserGetReturnParameters> users = await ldap.GetAllUsers("user");

            Assert.That(users, Has.Count.EqualTo(2));
            Assert.That(users[0].UserDn, Does.StartWith("uid=user"));
            Assert.That(connection.SearchCalls, Has.Count.EqualTo(1));
        }

        [TestCase((int)LdapType.ActiveDirectory, "sAMAccountName")]
        [TestCase((int)LdapType.OpenLdap, "uid")]
        [TestCase((int)LdapType.Default, "userPrincipalName")]
        public async Task GetAllUsers_BuildsTheConfiguredDirectoryFilter(int ldapType, string expectedFilterPart)
        {
            RecordingLdapClient connection = new() { SearchResults = LdapTestSupport.CreateSearchResults() };
            TestableLdap ldap = new(connection)
            {
                Type = ldapType,
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                UserSearchPath = "ou=users,dc=example,dc=com"
            };

            await ldap.GetAllUsers("x");

            Assert.That(connection.SearchCalls.Single().Filter, Does.Contain(expectedFilterPart));
        }

        [Test]
        public async Task GetAllRoles_ReturnsRoleObjectsFromSearchResults()
        {
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry(
                        kRoleDn,
                        new LdapAttribute("description", kDescriptionValues),
                        new LdapAttribute("uniqueMember", kUniqueMemberValues)))
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                RoleSearchPath = "ou=roles,dc=example,dc=com"
            };

            List<RoleGetReturnParameters> roles = await ldap.GetAllRoles();

            Assert.That(roles, Has.Count.EqualTo(1));
            Assert.That(roles[0].Role, Is.EqualTo(kRoleDn));
            Assert.That(roles[0].Attributes, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task GetAllInternalGroups_ReturnsGroupObjectsFromSearchResults()
        {
            RecordingLdapClient connection = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry(
                        kGroupDn,
                        new LdapAttribute("uniqueMember", kGroupMemberValues),
                        new LdapAttribute("businessCategory", kOwnerGroupValues)))
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                GroupSearchPath = "ou=groups,dc=example,dc=com"
            };

            List<GroupGetReturnParameters> groups = await ldap.GetAllInternalGroups();

            Assert.That(groups, Has.Count.EqualTo(1));
            Assert.That(groups[0].GroupDn, Is.EqualTo(kGroupDn));
            Assert.That(groups[0].Members, Is.EqualTo(new List<string> { kGroupMemberDn }));
            Assert.That(groups[0].OwnerGroup, Is.True);
        }

        [Test]
        public async Task GetGroupMembers_ReturnsMembersFromReadEntry()
        {
            RecordingLdapClient connection = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(
                    kGroupDn,
                    new LdapAttribute("uniqueMember", kGroupMemberValues))
            };
            global::FWO.Test.TestableLdap ldap = new(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                GroupSearchPath = "ou=groups,dc=example,dc=com"
            };

            List<string> members = await ldap.GetGroupMembers(kGroupDn);

            Assert.That(members, Is.EqualTo(new List<string> { kGroupMemberDn }));
            Assert.That(connection.ReadCalls, Is.EqualTo(new List<string> { kGroupDn }));
        }

        [Test]
        public async Task DeleteUser_DeletesAnUnboundUserByDnWithoutReading()
        {
            RecordingLdapClient client = new();
            global::FWO.Test.TestableLdap ldap = new(client) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };

            LdapUserDeletion deletion = await ldap.DeleteUser(kUserDn, null);

            Assert.Multiple(() =>
            {
                Assert.That(deletion, Is.EqualTo(LdapUserDeletion.Deleted));
                Assert.That(client.ReadCalls, Is.Empty);
                Assert.That(client.DeletedDns, Has.Count.EqualTo(1).And.Contains(kUserDn));
            });
        }

        [Test]
        public async Task DeleteUser_KeepsAMissingBoundEntryAndAnEntryWithoutObjectId()
        {
            RecordingLdapClient missingClient = new();
            global::FWO.Test.TestableLdap missingLdap = new(missingClient) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };
            RecordingLdapClient noIdClient = new() { ReadResult = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("mail", kMail)) };
            global::FWO.Test.TestableLdap noIdLdap = new(noIdClient) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };

            LdapUserDeletion missingDeletion = await missingLdap.DeleteUser(kUserDn, "entryUUID:6f1b6c2e-0c5b-4a55-9e5a-5d3e2c1b0a99");
            LdapUserDeletion noIdDeletion = await noIdLdap.DeleteUser(kUserDn, "entryUUID:6f1b6c2e-0c5b-4a55-9e5a-5d3e2c1b0a99");

            Assert.Multiple(() =>
            {
                Assert.That(missingDeletion, Is.EqualTo(LdapUserDeletion.NotBound));
                Assert.That(noIdDeletion, Is.EqualTo(LdapUserDeletion.NotBound));
                Assert.That(missingClient.DeletedDns, Is.Empty);
                Assert.That(noIdClient.DeletedDns, Is.Empty);
            });
        }

        [Test]
        public async Task DeleteUser_DeletesWhenTheBoundEntryHasTheSameDirectoryObjectId()
        {
            const string objectId = "entryUUID:6f1b6c2e-0c5b-4a55-9e5a-5d3e2c1b0a99";
            RecordingLdapClient client = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("entryUUID", objectId.Split(':')[1]))
            };
            TestableLdap ldap = new(client) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };

            LdapUserDeletion deletion = await ldap.DeleteUser(kUserDn, objectId);

            Assert.That(deletion, Is.EqualTo(LdapUserDeletion.Deleted));
            Assert.That(client.DeletedDns, Is.EqualTo(new List<string> { kUserDn }));
        }

        [Test]
        public async Task AddUpdateAndDeleteGroupReturnExpectedValues()
        {
            RecordingLdapClient addClient = new();
            global::FWO.Test.TestableLdap addLdap = new(addClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd",
                GroupWritePath = "ou=groups,dc=example,dc=com"
            };

            string addedDn = await addLdap.AddGroup("AppOwners", true);
            Assert.That(addedDn, Is.EqualTo(kGroupDn));
            Assert.That(addClient.AddedEntries, Has.Count.EqualTo(1));

            RecordingLdapClient renameClient = new();
            global::FWO.Test.TestableLdap renameLdap = new(renameClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd",
                GroupWritePath = "ou=groups,dc=example,dc=com"
            };

            string updatedDn = await renameLdap.UpdateGroup("OldName", "NewName");
            Assert.That(updatedDn, Is.EqualTo("cn=NewName,ou=groups,dc=example,dc=com"));
            Assert.That(renameClient.RenameCalls, Has.Count.EqualTo(1));

            RecordingLdapClient deleteClient = new();
            global::FWO.Test.TestableLdap deleteLdap = new(deleteClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd",
                GroupWritePath = "ou=groups,dc=example,dc=com"
            };

            bool deleted = await deleteLdap.DeleteGroup("AppOwners");
            Assert.That(deleted, Is.True);
            Assert.That(deleteClient.DeletedDns, Is.EqualTo(new List<string> { kGroupDn }));
        }

        [Test]
        public async Task ChangeAndSetPasswordReturnEmptyOnSuccess()
        {
            RecordingLdapClient changeClient = new();
            global::FWO.Test.TestableLdap changeLdap = new(changeClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd"
            };

            string changeResult = await changeLdap.ChangePassword(kUserDn, "old", "new");
            Assert.That(changeResult, Is.Empty);
            Assert.That(changeClient.SetPasswordCalls, Is.EqualTo(new List<(string, string)> { (kUserDn, "new") }),
                "the new password is set by the write user with the password modify operation, so the directory hashes it");
            Assert.That(changeClient.BindCalls.Select(call => call.User), Is.EqualTo(new List<string> { kUserDn, "cn=write,dc=example,dc=com" }));

            RecordingLdapClient setClient = new();
            global::FWO.Test.TestableLdap setLdap = new(setClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd"
            };

            string setResult = await setLdap.SetPassword(kUserDn, "new");
            Assert.That(setResult, Is.Empty);
            Assert.That(setClient.SetPasswordCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task SetPassword_FallsBackToAPlainModificationWithoutPasswordModifySupport()
        {
            RecordingLdapClient client = new() { SetPasswordException = new LdapException("unsupported", LdapException.ProtocolError, "") };
            global::FWO.Test.TestableLdap ldap = new(client) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };

            string result = await ldap.SetPassword(kUserDn, "new");

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Empty);
                Assert.That(client.ModifyCalls.Single().Mods.Single().Attribute.Name, Is.EqualTo("userPassword"));
            });
        }

        [Test]
        public async Task AddUser_SetsThePasswordSeparatelyAndRemovesTheUserIfThatFails()
        {
            RecordingLdapClient client = new();
            global::FWO.Test.TestableLdap ldap = new(client) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };
            RecordingLdapClient failingClient = new() { SetPasswordException = new LdapException("constraint", LdapException.ConstraintViolation, "") };
            global::FWO.Test.TestableLdap failingLdap = new(failingClient) { WriteUser = "cn=write,dc=example,dc=com", WriteUserPwd = "writepwd" };

            bool added = await ldap.AddUser(kUserDn, "secret", "user@example.com");
            bool failedAdd = await failingLdap.AddUser(kUserDn, "secret", "user@example.com");

            Assert.Multiple(() =>
            {
                Assert.That(added, Is.True);
                Assert.That(client.AddedEntries.Single().GetAttributeSet().ContainsKey("userPassword"), Is.False);
                Assert.That(client.SetPasswordCalls, Is.EqualTo(new List<(string, string)> { (kUserDn, "secret") }));
                Assert.That(failedAdd, Is.False);
                Assert.That(failingClient.DeletedDns, Is.EqualTo(new List<string> { kUserDn }));
            });
        }

        [Test]
        public void PasswordModifyRequestIsEncodedAsInRfc3062()
        {
            byte[] encoded = LdapPasswordModify.EncodeSetPasswordRequest("uid=a", "pw");

            // SEQUENCE { [0] "uid=a", [2] "pw" }
            Assert.That(Convert.ToHexString(encoded), Is.EqualTo("300B8005" + Convert.ToHexString("uid=a"u8.ToArray()) + "8202" + Convert.ToHexString("pw"u8.ToArray())));
        }

        [Test]
        public async Task ChangePassword_CountsInvalidCredentialsAsWrongOldPassword()
        {
            RecordingLdapClient client = new();
            client.RejectedBindUsers.Add(kUserDn);
            global::FWO.Test.TestableLdap ldap = new(client);

            string result = await ldap.ChangePassword(kUserDn, "wrong", "new");

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(Ldap.kWrongOldPassword));
                Assert.That(client.ModifyCalls, Is.Empty);
            });
        }

        [Test]
        public async Task UserEnteredPasswordsAreNeverDecrypted()
        {
            // a stored ciphertext entered as password must not bind with the clear text it protects
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            string encryptedPwd = LdapTestSupport.CreateEncryptedSecret(kClearTextSecret);
            Assert.That(AesEnc.TryDecrypt(encryptedPwd, true), Is.EqualTo(kClearTextSecret),
                "the scope must make the secret decryptable, otherwise this test proves nothing");
            LdapEntry user = LdapTestSupport.CreateEntry(kUserDn, new LdapAttribute("uid", kUidValues));
            RecordingLdapClient loginClient = new() { SearchResults = LdapTestSupport.CreateSearchResults(user) };
            global::FWO.Test.TestableLdap loginLdap = new(loginClient) { UserSearchPath = "ou=users,dc=example,dc=com" };
            RecordingLdapClient changeClient = new();
            global::FWO.Test.TestableLdap changeLdap = new(changeClient);

            await loginLdap.GetLdapEntry(new UiUser { Name = "user", Password = encryptedPwd }, true);
            await changeLdap.ChangePassword(kUserDn, encryptedPwd, "new");

            Assert.Multiple(() =>
            {
                Assert.That(loginClient.BindCalls.Single(call => call.User == kUserDn).Password, Is.EqualTo(encryptedPwd));
                Assert.That(changeClient.BindCalls.Single(call => call.User == kUserDn).Password, Is.EqualTo(encryptedPwd));
            });
        }

        [Test]
        public async Task TestConnection_UsesOverriddenConnectionWithoutNetwork()
        {
            FakeLdapConnection connection = new();
            TestableLdap ldap = new(connection)
            {
                Addresses = ["example.test"],
                Port = 636,
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd"
            };

            await ldap.TestConnection();

            Assert.That(connection.BindCalls, Is.EqualTo(2));
            Assert.That(connection.LastBoundUsers, Does.Contain(kSearchUser));
            Assert.That(connection.LastBoundUsers, Does.Contain("cn=write,dc=example,dc=com"));
        }

        [Test]
        public async Task TestConnection_BindsWithThePasswordsAsTheyWereGiven()
        {
            FakeLdapConnection connection = new();
            TestableLdap ldap = new(connection)
            {
                Addresses = ["example.test"],
                Port = 636,
                SearchUser = kSearchUser,
                SearchUserPwd = "clearTextSearchPwd",
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "clearTextWritePwd"
            };

            await ldap.TestConnection();

            Assert.That(connection.LastBoundPasswords, Is.EqualTo(new List<string> { "clearTextSearchPwd", "clearTextWritePwd" }));
        }

        [Test]
        public void TestConnection_RejectsFailedSearchAndWriteBinds()
        {
            TestableLdap searchLdap = new(new FakeLdapConnection { BindResult = false })
            {
                Addresses = ["example.test"],
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword
            };
            TestableLdap writeLdap = new(new FakeLdapConnection { BindResult = false })
            {
                Addresses = ["example.test"],
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd"
            };

            Assert.Multiple(() =>
            {
                Assert.That(async () => await searchLdap.TestConnection(), Throws.TypeOf<LdapConnectionException>());
                Assert.That(async () => await writeLdap.TestConnection(), Throws.TypeOf<LdapConnectionException>());
            });
        }

        [Test]
        public async Task TestConnection_DoesNotDecryptAStoredSecret()
        {
            // the connection test reaches a server chosen by the caller, so a stored credential
            // must never be turned back into its clear text form here. The scope installs the key
            // the fixture encrypts with, so the decryption path is genuinely available and this
            // asserts that it was not taken - rather than that it could not have been.
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();

            string encryptedPwd = LdapTestSupport.CreateEncryptedSecret(kClearTextSecret);
            Assert.That(encryptedPwd, Is.Not.EqualTo(kClearTextSecret));
            Assert.That(AesEnc.TryDecrypt(encryptedPwd, true), Is.EqualTo(kClearTextSecret),
                "the scope must make the secret decryptable, otherwise this test proves nothing");

            FakeLdapConnection connection = new();
            TestableLdap ldap = new(connection)
            {
                Addresses = ["example.test"],
                Port = 636,
                SearchUser = kSearchUser,
                SearchUserPwd = encryptedPwd
            };

            await ldap.TestConnection();

            Assert.That(connection.LastBoundPasswords, Is.EqualTo(new List<string> { encryptedPwd }));
            Assert.That(connection.LastBoundPasswords, Has.No.Member(kClearTextSecret));
        }

        [Test]
        public async Task GetUserDetailsFromLdap_UsesOverriddenConnectionWithoutNetwork()
        {
            LdapEntry expectedEntry = Entry(kUserDn, ("uid", ["user"]));
            FakeLdapConnection connection = new()
            {
                ReadResult = expectedEntry
            };
            TestableLdap ldap = new(connection)
            {
                Addresses = ["example.test"],
                Port = 389,
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword
            };

            LdapEntry? entry = await ldap.GetUserDetailsFromLdap(kUserDn);

            Assert.That(entry, Is.SameAs(expectedEntry));
            Assert.That(connection.ReadCalls, Is.EqualTo(1));
            Assert.That(connection.BindCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task ReadEntryIfExists_ReturnsNullForMissingDirectoryEntry()
        {
            RecordingLdapClient client = new()
            {
                ReadException = new LdapException("no such object", LdapException.NoSuchObject, null)
            };
            TestableLdap ldap = new(client)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword
            };

            LdapEntry? result = await ldap.ReadEntryIfExists(kUserDn);

            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetLdapEntry_ReturnsNullForFailedCredentialBinds()
        {
            LdapEntry user = Entry(kUserDn, ("cn", ["user"]), ("uid", ["user"]));
            RecordingLdapClient failedClient = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(user),
                BindSucceeds = false
            };
            RecordingLdapClient invalidClient = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(user),
                BindException = new LdapException("invalid credentials", 49, null)
            };

            TestableLdap failedLdap = CreateLoginLdap(failedClient);
            TestableLdap invalidLdap = CreateLoginLdap(invalidClient);
            UiUser login = new() { Name = "user", Password = kSearchPassword };

            Assert.That(await failedLdap.GetLdapEntry(login, true), Is.Null);
            Assert.That(await invalidLdap.GetLdapEntry(login, true), Is.Null);
        }

        [Test]
        public void TestConnection_RejectsAnEmptyServerList()
        {
            TestableLdap ldap = new(new RecordingLdapClient());

            Assert.That(async () => await ldap.TestConnection(), Throws.TypeOf<LdapConnectionException>());
        }

        [Test]
        public async Task GetUserDetailsFromLdap_ReturnsNullWhenTheDirectoryFails()
        {
            RecordingLdapClient client = new() { ReadException = new InvalidOperationException("read failed") };
            TestableLdap ldap = new(client)
            {
                SearchUser = "cn=search,dc=example,dc=com",
                SearchUserPwd = kSearchPassword
            };

            LdapEntry? result = await ldap.GetUserDetailsFromLdap(kUserDn);

            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task GetUserDetailsFromLdap_ReturnsNullForLdapReadErrors()
        {
            RecordingLdapClient client = new() { ReadException = new LdapException("read failed", LdapException.OperationsError, null) };
            TestableLdap ldap = new(client)
            {
                SearchUser = "cn=search,dc=example,dc=com",
                SearchUserPwd = kSearchPassword
            };

            Assert.That(await ldap.GetUserDetailsFromLdap(kUserDn), Is.Null);
        }

        [Test]
        public async Task ChangeAndSetPassword_ReturnAuthenticationErrors()
        {
            RecordingLdapClient changeClient = new() { BindSucceeds = false };
            TestableLdap changeLdap = new(changeClient);
            RecordingLdapClient setClient = new() { BindSucceeds = false };
            TestableLdap setLdap = new(setClient)
            {
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd"
            };

            string changeResult = await changeLdap.ChangePassword(kUserDn, "old", "new");
            string setResult = await setLdap.SetPassword(kUserDn, "new");

            Assert.Multiple(() =>
            {
                Assert.That(changeResult, Is.EqualTo("wrong old password"));
                Assert.That(setResult, Is.EqualTo("error in write user authentication"));
            });
        }

        [Test]
        public async Task UserMutations_ReturnFalseWhenTheDirectoryRejectsTheOperation()
        {
            RecordingLdapClient addClient = new() { ThrowOnAdd = true };
            TestableLdap addLdap = new(addClient) { WriteUser = "cn=write", WriteUserPwd = "password" };
            RecordingLdapClient updateClient = new() { ThrowOnModify = true };
            TestableLdap updateLdap = new(updateClient) { WriteUser = "cn=write", WriteUserPwd = "password" };
            RecordingLdapClient deleteClient = new() { ThrowOnDelete = true };
            TestableLdap deleteLdap = new(deleteClient) { WriteUser = "cn=write", WriteUserPwd = "password" };

            bool added = await addLdap.AddUser(kUserDn, "password", "user@example.test");
            bool updated = await updateLdap.UpdateUser(kUserDn, "user@example.test");
            LdapUserDeletion deleted = await deleteLdap.DeleteUser(kUserDn, null);

            Assert.Multiple(() =>
            {
                Assert.That(added, Is.False);
                Assert.That(updated, Is.False);
                Assert.That(deleted, Is.EqualTo(LdapUserDeletion.Failed));
            });
        }

        [Test]
        public async Task MembershipMutations_HandleMissingAndIdempotentEntries()
        {
            RecordingLdapClient missingClient = new();
            TestableLdap missingLdap = new(missingClient) { WriteUser = "cn=write", WriteUserPwd = "password" };
            RecordingLdapClient existingClient = new()
            {
                ReadResult = LdapTestSupport.CreateEntry("cn=group", new LdapAttribute("uniqueMember", kUserDn))
            };
            TestableLdap existingLdap = new(existingClient) { WriteUser = "cn=write", WriteUserPwd = "password" };

            bool missing = await missingLdap.AddUserToEntry(kUserDn, "cn=missing");
            bool duplicate = await existingLdap.AddUserToEntry(kUserDn, "cn=group");
            bool absent = await existingLdap.RemoveUserFromEntry("uid=other,ou=users,dc=example,dc=com", "cn=group");

            Assert.Multiple(() =>
            {
                Assert.That(missing, Is.False);
                Assert.That(duplicate, Is.True);
                Assert.That(absent, Is.True);
                Assert.That(existingClient.ModifyCalls, Is.Empty);
            });
        }

        private static Ldap FailingLdap()
        {
            return new Ldap
            {
                Addresses = ["127.0.0.1"],
                Port = 1,
                SearchUser = "cn=search,dc=example,dc=com",
                SearchUserPwd = kSearchPassword,
                WriteUser = "cn=write,dc=example,dc=com",
                WriteUserPwd = "writepwd",
                UserSearchPath = "ou=users,dc=example,dc=com",
                RoleSearchPath = "ou=roles,dc=example,dc=com",
                GroupSearchPath = "ou=groups,dc=example,dc=com",
                GroupWritePath = "ou=groups,dc=example,dc=com"
            };
        }

        private static TestableLdap CreateLoginLdap(RecordingLdapClient connection)
        {
            return new TestableLdap(connection)
            {
                SearchUser = kSearchUser,
                SearchUserPwd = kSearchPassword,
                UserSearchPath = "ou=users,dc=example,dc=com",
                Type = (int)LdapType.OpenLdap
            };
        }

        private static LdapEntry Entry(string dn, params (string Name, string[] Values)[] attributes)
        {
            LdapAttributeSet attributeSet = [];
            foreach (var attribute in attributes)
            {
                attributeSet.Add(new LdapAttribute(attribute.Name, attribute.Values));
            }
            return new LdapEntry(dn, attributeSet);
        }

        private sealed class TestableLdap : Ldap
        {
            private readonly ILdapClient connection;

            public TestableLdap(ILdapClient connection)
            {
                this.connection = connection;
            }

            protected override Task<ILdapClient> Connect(CancellationToken cancellationToken = default)
            {
                return Task.FromResult(connection);
            }

            protected override Task<ILdapClient> ConnectToServer(string address, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(connection);
            }
        }

        private sealed class FakeLdapConnection : ILdapClient
        {
            public bool Bound { get; private set; }
            public int BindCalls { get; private set; }
            public int ReadCalls { get; private set; }
            public List<string> LastBoundUsers { get; } = [];
            public List<string> LastBoundPasswords { get; } = [];
            public LdapConstraints SearchConstraints { get; } = new();
            public LdapConstraints Constraints { get; set; } = new();
            public LdapEntry? ReadResult { get; set; }
            public bool BindResult { get; set; } = true;

            public Task BindAsync(string user, string password)
            {
                BindCalls++;
                LastBoundUsers.Add(user);
                LastBoundPasswords.Add(password);
                Bound = BindResult;
                return Task.CompletedTask;
            }

            public Task<LdapEntry?> ReadAsync(string distinguishedName)
            {
                ReadCalls++;
                return Task.FromResult(ReadResult);
            }

            public Task<ILdapSearchResults?> SearchAsync(string? baseDn, int scope, string filter, string[]? attributes, bool typesOnly)
            {
                throw new AssertionException("SearchAsync was not expected in this test.");
            }

            public Task AddAsync(LdapEntry entry)
            {
                throw new AssertionException("AddAsync was not expected in this test.");
            }

            public Task DeleteAsync(string distinguishedName)
            {
                throw new AssertionException("DeleteAsync was not expected in this test.");
            }

            public Task ModifyAsync(string distinguishedName, LdapModification[] mods)
            {
                throw new AssertionException("ModifyAsync was not expected in this test.");
            }

            public Task SetPasswordAsync(string userDn, string newPassword)
            {
                throw new AssertionException("SetPasswordAsync was not expected in this test.");
            }

            public Task RenameAsync(string distinguishedName, string newRdn, bool deleteOldRdn)
            {
                throw new AssertionException("RenameAsync was not expected in this test.");
            }

            public void Dispose()
            { }
        }
    }
}
