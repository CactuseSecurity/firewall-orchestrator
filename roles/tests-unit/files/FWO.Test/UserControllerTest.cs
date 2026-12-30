using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Novell.Directory.Ldap;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class UserControllerTest
    {
        private static readonly List<int> kFirstTwoUserIds = [3, 5];
        private static readonly List<int> kLastUserId = [9];
        private const int kUserLdapId = 2;
        private const int kOtherLdapId = 3;
        private const string kUserSearchPath = "ou=users,dc=fworch,dc=internal";
        private const string kOtherUserSearchPath = "ou=users,dc=example,dc=com";
        private const string kBoundObjectUuid = "6f1b6c2e-0c5b-4a55-9e5a-5d3e2c1b0a99";
        private const string kReplacementObjectUuid = "0d4c2b1a-9e8f-4a7b-8c6d-5e4f3a2b1c0d";

        private sealed class UserApiConnection : SimulatedApiConnection
        {
            public UiUser[] Users { get; set; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == AuthQueries.getUsers)
                {
                    return Task.FromResult((T)(object)Users);
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        [Test]
        public void ChangePasswordRequiresAuthorization()
        {
            MethodInfo method = typeof(UserController).GetMethod(nameof(UserController.ChangePassword))!;

            AuthorizeAttribute? authorizeAttribute = method.GetCustomAttribute<AuthorizeAttribute>();

            Assert.That(authorizeAttribute, Is.Not.Null);
        }

        [Test]
        public async Task ChangePasswordRejectsAnonymousCaller()
        {
            UserController controller = CreateController(CreateUser(1), new ClaimsPrincipal(new ClaimsIdentity()));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(1));

            Assert.That(result.Result, Is.TypeOf<UnauthorizedResult>());
        }

        [Test]
        public async Task ChangePasswordRejectsDifferentNonAdminUser()
        {
            UserController controller = CreateController(CreateUser(2), CreatePrincipal(1));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(2));

            Assert.That(result.Result, Is.TypeOf<ForbidResult>());
        }

        [Test]
        public async Task ChangePasswordAllowsCallerForOwnUser()
        {
            UserController controller = CreateController(CreateUser(1), CreatePrincipal(1));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(1));

            Assert.That(result.Value, Is.Empty);
        }

        [Test]
        public async Task ChangePasswordAllowsAdminForDifferentUser()
        {
            UserController controller = CreateController(CreateUser(2), CreatePrincipal(1, Roles.Admin));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(2));

            Assert.That(result.Value, Is.Empty);
        }

        private static UserController CreateController(UiUser user, ClaimsPrincipal principal)
        {
            UserApiConnection apiConnection = new() { Users = [user] };
            List<Ldap> readOnlyLdapOfUser = [new Ldap { Id = kUserLdapId }];
            UserController controller = new(readOnlyLdapOfUser, apiConnection, new SimulatedGlobalConfig())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = principal }
                }
            };
            return controller;
        }

        private static UiUser CreateUser(int id)
        {
            return new UiUser { DbId = id, Dn = $"uid=user{id},ou=user,dc=fworch,dc=internal", LdapConnection = new() { Id = kUserLdapId } };
        }

        private static ClaimsPrincipal CreatePrincipal(int userId, params string[] roles)
        {
            List<Claim> claims =
            [
                new("x-hasura-user-id", userId.ToString())
            ];
            claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test", ClaimTypes.Name, ClaimTypes.Role));
        }

        private static UserChangePasswordParameters CreateParameters(int userId)
        {
            return new UserChangePasswordParameters
            {
                UserId = userId,
                OldPassword = "old-password",
                NewPassword = "new-long-enough-password"
            };
        }
        [Test]
        public async Task GetReturnsOnlyPersistedUsers()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users =
                [
                    new() { DbId = 0, Name = "transient" },
                    new() { DbId = 7, Name = "persisted", Dn = "uid=persisted,dc=fworch,dc=internal", Email = "persisted@test" }
                ]
            };
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            List<UserGetReturnParameters> result = (await controller.Get(new PagingParameters())).Value!;

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].UserId, Is.EqualTo(7));
            Assert.That(result[0].Name, Is.EqualTo("persisted"));
        }

        [Test]
        public async Task GetPagesTheUsersOrderedByIdAndSetsTheHasMoreHeader()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users =
                [
                    new() { DbId = 9, Name = "third" },
                    new() { DbId = 3, Name = "first" },
                    new() { DbId = 5, Name = "second" }
                ]
            };
            UserController firstPageController = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));
            UserController lastPageController = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            List<UserGetReturnParameters> firstPage = (await firstPageController.Get(new PagingParameters { Limit = 2 })).Value!;
            List<UserGetReturnParameters> lastPage = (await lastPageController.Get(new PagingParameters { Limit = 2, Offset = 2 })).Value!;

            Assert.Multiple(() =>
            {
                Assert.That(firstPage.Select(user => user.UserId), Is.EqualTo(kFirstTwoUserIds));
                Assert.That(firstPageController.HttpContext.Response.Headers["X-Has-More"].ToString(), Is.EqualTo("true"));
                Assert.That(lastPage.Select(user => user.UserId), Is.EqualTo(kLastUserId));
                Assert.That(lastPageController.HttpContext.Response.Headers["X-Has-More"].ToString(), Is.EqualTo("false"));
            });
        }

        [TestCase(0, null)]
        [TestCase(GlobalConst.kDefaultMaxRestResponseObjectLimit + 1, null)]
        [TestCase(null, -1)]
        public async Task GetRejectsPagingOutOfRange(int? limit, int? offset)
        {
            UserController controller = CreateController(new UserControllerTestApiConnection(), PrincipalWithRoles(Roles.Admin));

            ActionResult<List<UserGetReturnParameters>> users = await controller.Get(new PagingParameters { Limit = limit, Offset = offset });
            ActionResult<List<LdapUserGetReturnParameters>> ldapUsers = await controller.Get(new LdapUserGetParameters { LdapId = 99, Limit = limit, Offset = offset });

            Assert.Multiple(() =>
            {
                Assert.That(users.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(((BadRequestObjectResult)users.Result!).Value, Is.TypeOf<ValidationProblemDetails>());
                Assert.That(ldapUsers.Result, Is.TypeOf<BadRequestObjectResult>());
            });
        }

        [Test]
        public async Task GetLdapUsersReturnsEmptyListForUnknownLdap()
        {
            UserController controller = CreateController(new UserControllerTestApiConnection(), PrincipalWithRoles(Roles.Admin));

            List<LdapUserGetReturnParameters> result = (await controller.Get(new LdapUserGetParameters
            {
                LdapId = 99,
                SearchPattern = "user"
            })).Value!;

            Assert.That(result, Is.Empty);
        }

        [Test]
        public async Task AddReturnsZeroWithoutWritableLdap()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(
                [new Ldap { Id = 2 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                LdapId = 2,
                UserDn = "uid=newuser,dc=fworch,dc=internal",
                Password = "long-enough-password",
                TenantId = 1
            });

            Assert.That(result, Is.Zero);
            Assert.That(apiConnection.UserQueryCount, Is.Zero);
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
            Assert.That(apiConnection.ReturnIdWrapperQueryCount, Is.Zero);
        }

        [Test]
        public async Task AddReturnsZeroWhenLdapIdDoesNotMatchConfiguredLdap()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(
                [new Ldap { Id = 3 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                LdapId = 2,
                UserDn = "uid=newuser,dc=fworch,dc=internal",
                Password = "long-enough-password",
                TenantId = 1
            });

            Assert.That(result, Is.Zero);
            Assert.That(apiConnection.UserQueryCount, Is.Zero);
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
            Assert.That(apiConnection.ReturnIdWrapperQueryCount, Is.Zero);
        }

        [Test]
        public async Task ChangeThrowsForUnknownUser()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            {
                await controller.Change(new UserEditParameters
                {
                    UserId = 42,
                    Email = "new@test"
                });
            });

            Assert.That(exception?.Message, Is.EqualTo("Wrong UserId"));
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task ChangeReturnsFalseWhenLdapIdDoesNotMatchConfiguredLdap()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [CreateUser(42)]
            };
            UserController controller = CreateController(
                [new Ldap { Id = 3 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Change(new UserEditParameters
            {
                UserId = 42,
                LdapId = 2,
                Email = "new@test"
            });

            Assert.That(result, Is.False);
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task ChangeDoesNotUpdateLocalDbWithoutWritableLdapUpdate()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [new() { DbId = 42, Dn = "uid=user,dc=fworch,dc=internal" }]
            };
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Change(new UserEditParameters
            {
                UserId = 42,
                Email = "new@test"
            });

            Assert.That(result, Is.False);
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task DeleteRemovesLocalUserWhenMatchedLdapIsReadOnly()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [CreateUser(42)]
            };
            UserController controller = CreateController(
                [new Ldap { Id = 2 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters
            {
                LdapId = 2,
                UserId = 42
            });

            Assert.That(result, Is.True);
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastVariablesText, Does.Contain("42"));
        }

        [Test]
        public async Task DeleteReturnsFalseWhenLdapIdDoesNotMatchConfiguredLdap()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [new() { DbId = 42, Dn = "uid=user,dc=fworch,dc=internal" }]
            };
            UserController controller = CreateController(
                [new Ldap { Id = 3 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters
            {
                LdapId = 2,
                UserId = 42
            });

            Assert.That(result, Is.False);
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task DeleteThrowsForUnknownUserBeforeLocalDelete()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            {
                await controller.Delete(new UserDeleteParameters
                {
                    UserId = 42
                });
            });

            Assert.That(exception?.Message, Is.EqualTo("Wrong UserId"));
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task DeleteAllGroupsAndRolesReturnsFalseWithoutWritableRoleOrGroupLdap()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [new() { DbId = 42, Dn = "uid=user,dc=fworch,dc=internal" }]
            };
            UserController controller = CreateController(
                [new Ldap { Id = 2 }],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.DeleteAllGroupsAndRoles(new UserDeleteAllEntriesParameters
            {
                UserId = 42
            });

            Assert.That(result, Is.False);
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task DeleteAllGroupsAndRolesEndsTheSessionsOfTheUser()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [new() { DbId = 42, Dn = "uid=user,ou=users,dc=fworch,dc=internal" }]
            };
            TestableLdap roleLdap = new(new RecordingLdapClient())
            {
                Id = kUserLdapId,
                Addresses = ["ldap.example.test"],
                Port = 389,
                SearchUser = "cn=search,dc=fworch,dc=internal",
                SearchUserPwd = LdapTestSupport.CreateEncryptedSecret("searchpwd"),
                WriteUser = "cn=write,dc=fworch,dc=internal",
                WriteUserPwd = "writepwd",
                UserSearchPath = kUserSearchPath,
                RoleSearchPath = "ou=roles,dc=fworch,dc=internal"
            };
            UserController controller = CreateController([roleLdap], apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.DeleteAllGroupsAndRoles(new UserDeleteAllEntriesParameters
            {
                UserId = 42
            });

            Assert.That(result, Is.True);
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.revokeRefreshTokensOfUsers));
        }

        [Test]
        public async Task ChangePasswordRejectsAuditorModeBeforeUserLookup()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Auditor, Roles.Approver));

            ActionResult<string> result = await controller.ChangePassword(new UserChangePasswordParameters
            {
                UserId = 1,
                ExecutionMode = Roles.Auditor
            });

            Assert.That(result.Result, Is.TypeOf<UnauthorizedResult>());
            Assert.That(apiConnection.UserQueryCount, Is.Zero);
        }

        [Test]
        public async Task ChangePasswordInUserRolesModeDoesNotRejectAuditorWithWorkflowRole()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Auditor, Roles.Approver));

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            {
                await controller.ChangePassword(new UserChangePasswordParameters
                {
                    UserId = 1,
                    ExecutionMode = GlobalConst.kUserRolesSelection
                });
            });

            Assert.That(exception?.Message, Is.EqualTo("Wrong UserId"));
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ChangePasswordWithoutExecutionModeStillRejectsSingleAuditor()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Auditor));

            ActionResult<string> result = await controller.ChangePassword(new UserChangePasswordParameters
            {
                UserId = 1
            });

            Assert.That(result.Result, Is.TypeOf<UnauthorizedResult>());
            Assert.That(apiConnection.UserQueryCount, Is.Zero);
        }

        [Test]
        public async Task ResetPasswordThrowsForUnknownUser()
        {
            UserControllerTestApiConnection apiConnection = new();
            UserController controller = CreateController(apiConnection, PrincipalWithRoles(Roles.Admin));

            ArgumentException? exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            {
                await controller.ResetPassword(new UserResetPasswordParameters
                {
                    UserId = 42,
                    NewPassword = "new-long-enough-password"
                });
            });

            Assert.That(exception?.Message, Is.EqualTo("Wrong UserId"));
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ChangePasswordOfOwnUserEndsAllOtherSessionsAndKeepsTheCurrentOne()
        {
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], apiConnection, CreatePrincipal(42));
            UserChangePasswordParameters parameters = CreateParameters(42);
            parameters.CurrentRefreshToken = "current-session-token";

            ActionResult<string> result = await controller.ChangePassword(parameters);

            string revocationVariables = apiConnection.QueryVariables.Single(call => call.Query == AuthQueries.revokeOtherRefreshTokensOfUser).Variables?.ToString() ?? "";
            Assert.Multiple(() =>
            {
                Assert.That(result.Value, Is.Empty);
                Assert.That(revocationVariables, Does.Contain("userId = 42"));
                Assert.That(revocationVariables, Does.Contain($"keptTokenHash = {AuthManager.GenerateTokenHash("current-session-token")}"));
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeRefreshTokensOfUsers));
            });
        }

        [Test]
        public async Task ChangePasswordOfOwnUserWithoutCurrentSessionEndsAllSessions()
        {
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], apiConnection, CreatePrincipal(42));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(42));

            Assert.Multiple(() =>
            {
                Assert.That(result.Value, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.revokeRefreshTokensOfUsers));
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeOtherRefreshTokensOfUser));
            });
        }

        [Test]
        public async Task ChangePasswordByAdminForOtherUserEndsAllSessionsOfThatUser()
        {
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], apiConnection,
                CreatePrincipal(1, Roles.Admin));
            UserChangePasswordParameters parameters = CreateParameters(42);
            parameters.CurrentRefreshToken = "admin-session-token";

            ActionResult<string> result = await controller.ChangePassword(parameters);

            List<int> revokedUserIds = RevokedUserIds(apiConnection);
            Assert.Multiple(() =>
            {
                Assert.That(result.Value, Is.Empty);
                Assert.That(revokedUserIds, Is.EqualTo(new List<int> { 42 }));
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeOtherRefreshTokensOfUser));
            });
        }

        [TestCase(false, 1)]
        [TestCase(true, 1)]
        [TestCase(false, 2)]
        [TestCase(true, 2)]
        public async Task PasswordWriteRetriesOnlyRevocationAndReportsPersistentFailure(bool reset, int failures)
        {
            RecordingLdapClient ldap = new();
            UserControllerTestApiConnection api = new() { Users = [CreateUser(42)], RevocationFailuresRemaining = failures };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, ldap)], api,
                reset ? PrincipalWithRoles(Roles.Admin) : CreatePrincipal(42));
            UserChangePasswordParameters parameters = CreateParameters(42);
            parameters.CurrentRefreshToken = "current-session-token";

            ActionResult<string> result = reset
                ? await controller.ResetPassword(new UserResetPasswordParameters { UserId = 42, NewPassword = parameters.NewPassword })
                : await controller.ChangePassword(parameters);

            string mutation = reset ? AuthQueries.revokeRefreshTokensOfUsers : AuthQueries.revokeOtherRefreshTokensOfUser;
            Assert.Multiple(() =>
            {
                Assert.That(ldap.ModifyCalls, Has.Count.EqualTo(1));
                Assert.That(api.Queries.Count(query => query == mutation), Is.EqualTo(2));
                Assert.That(api.Queries.Count(query => query == AuthQueries.updateUserPasswordChange), Is.EqualTo(1));
            });
            if (failures == 2)
            {
                ObjectResult warning = (ObjectResult)result.Result!;
                Assert.Multiple(() =>
                {
                    Assert.That(warning.StatusCode, Is.EqualTo(StatusCodes.Status424FailedDependency));
                    Assert.That(warning.Value, Does.Contain(reset ? "password was reset" : "password was changed")
                        .And.Contain("may still be active")
                        .And.Contain(reset ? "Resetting the password again ends them" : "by resetting the password"));
                    Assert.That(warning.Value, Does.Not.Contain("current-session-token"));
                });
            }
            else if (reset)
            {
                Assert.That(result.Result, Is.TypeOf<OkResult>());
            }
            else
            {
                Assert.That(result.Value, Is.Empty);
            }
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ResetPasswordIsAuditedEvenIfTheSessionRevocationFails()
        {
            UserControllerTestApiConnection api = new() { Users = [CreateUser(42)], RevocationFailuresRemaining = 2 };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], api, PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = null!;
            string log = await ConsoleOutput.CaptureAsync(async () => result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                NewPassword = "new-long-enough-password"
            }));

            Assert.Multiple(() =>
            {
                Assert.That((result.Result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status424FailedDependency));
                Assert.That(log, Does.Contain($"Password of user {CreateUser(42).Dn} reset in Ldap Id: {kUserLdapId}"));
                Assert.That(log, Does.Contain("by User: admin1 (DN: uid=admin1,dc=fworch)"));
            });
        }

        [Test]
        public async Task ChangePasswordFailedInLdapEndsNoSession()
        {
            RecordingLdapClient ldapClient = new() { ModifyException = new LdapException("modify failed", LdapException.UnwillingToPerform, "") };
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, ldapClient)], apiConnection, CreatePrincipal(42));

            ActionResult<string> result = await controller.ChangePassword(CreateParameters(42));

            Assert.Multiple(() =>
            {
                Assert.That(result.Value, Is.Not.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeRefreshTokensOfUsers));
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeOtherRefreshTokensOfUser));
            });
        }

        [Test]
        public async Task ChangePasswordRejectsTooLongCurrentRefreshTokenBeforeUserLookup()
        {
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], apiConnection, CreatePrincipal(42));
            UserChangePasswordParameters parameters = CreateParameters(42);
            parameters.CurrentRefreshToken = new string('t', SessionCheckParameters.kMaxRefreshTokenLength + 1);

            ActionResult<string> result = await controller.ChangePassword(parameters);

            BadRequestObjectResult badRequest = (BadRequestObjectResult)result.Result!;
            ValidationProblemDetails problem = (ValidationProblemDetails)badRequest.Value!;
            Assert.Multiple(() =>
            {
                Assert.That(problem.Errors["currentRefreshToken"], Is.EqualTo(new[] { UserChangePasswordParameters.kCurrentRefreshTokenDescription }));
                Assert.That(apiConnection.UserQueryCount, Is.Zero);
            });
        }

        [Test]
        public async Task ResetPasswordEndsAllSessionsOfTheUser()
        {
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, new RecordingLdapClient())], apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                NewPassword = "new-long-enough-password"
            });

            List<int> revokedUserIds = RevokedUserIds(apiConnection);
            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<OkResult>());
                Assert.That(revokedUserIds, Is.EqualTo(new List<int> { 42 }));
            });
        }

        [Test]
        public async Task ResetPasswordFailedInLdapEndsNoSession()
        {
            RecordingLdapClient ldapClient = new() { ModifyException = new LdapException("modify failed", LdapException.UnwillingToPerform, "") };
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            UserController controller = CreateController([CreateWritableLdap(kUserLdapId, ldapClient)], apiConnection, PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                NewPassword = "new-long-enough-password"
            });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<ObjectResult>());
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.revokeRefreshTokensOfUsers));
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ResetPasswordReturnsOkWithoutWritableLdapOfTheUser()
        {
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = [CreateUser(42)]
            };
            List<Ldap> ldaps = [new Ldap { Id = kUserLdapId }];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = null!;
            string log = await ConsoleOutput.CaptureAsync(async () => result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                NewPassword = "new-long-enough-password"
            }));

            Assert.That(result.Result, Is.TypeOf<OkResult>());
            Assert.That(log, Does.Not.Contain("ResetPassword"), "nothing was changed, so nothing is audited");
            Assert.That(apiConnection.UserQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.ReturnIdQueryCount, Is.Zero);
        }

        [Test]
        public async Task AddReturnsNewIdWhenWritableLdapAndDatabaseInsertSucceed()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                AddUserResult = new ReturnIdWrapper
                {
                    ReturnIds = new ReturnId[] { new() { NewId = 77 } }
                }
            };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                LdapId = 2,
                UserDn = "uid=newuser,ou=users,dc=fworch,dc=internal",
                Password = "long-enough-password",
                Email = "new@test",
                TenantId = 1
            });

            Assert.That(result, Is.EqualTo(77));
            Assert.That(apiConnection.ReturnIdWrapperQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.upsertUiUser));
            Assert.That(ldapClient.AddedEntries, Has.Count.EqualTo(1));
        }

        /// <summary>
        /// Without a given LDAP the user is added to the writable one, and the local user has to be
        /// bound to that directory: a local user without directory is matched by no login, as the
        /// same dn may exist in another LDAP connection (SEC-11).
        /// </summary>
        [Test]
        public async Task AddWithoutLdapIdBindsLocalUserToTheLdapThatAddedIt()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                AddUserResult = new ReturnIdWrapper
                {
                    ReturnIds = new ReturnId[] { new() { NewId = 78 } }
                }
            };
            UserController controller = CreateController(
                [new() { Id = 1 }, CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                LdapId = 0,
                UserDn = "uid=newuser,ou=users,dc=fworch,dc=internal",
                Password = "long-enough-password",
                TenantId = 1
            });

            Assert.That(result, Is.EqualTo(78));
            Assert.That(apiConnection.LastVariablesText, Does.Contain("ldapConnectionId = 2 "));
        }

        [Test]
        public async Task ChangeReturnsTrueWhenWritableLdapAndDatabaseUpdateSucceed()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = new UiUser[] { CreateUser(42) }
            };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Change(new UserEditParameters
            {
                UserId = 42,
                LdapId = 2,
                Email = "new@test"
            });

            Assert.That(result, Is.True);
            Assert.That(apiConnection.ReturnIdQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.updateUserEmail));
            Assert.That(ldapClient.ModifyCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ChangePasswordReturnsEmptyStringAndUpdatesPasswordChanged()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = new UiUser[] { CreateUser(42) }
            };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = await controller.ChangePassword(new UserChangePasswordParameters
            {
                UserId = 42,
                LdapId = 2,
                OldPassword = "old-password",
                NewPassword = "new-long-enough-password"
            });

            Assert.That(result.Value, Is.Empty);
            // one write ends the sessions of the user, one records the password change
            Assert.That(apiConnection.ReturnIdQueryCount, Is.EqualTo(2));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.revokeRefreshTokensOfUsers));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.updateUserPasswordChange));
            Assert.That(ldapClient.ModifyCalls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ChangePasswordRejectsTheLdapOfAnotherDirectory()
        {
            RecordingLdapClient ownClient = new();
            RecordingLdapClient otherClient = new();
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ownClient), CreateWritableLdap(kOtherLdapId, otherClient, kOtherUserSearchPath)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                CreatePrincipal(42));

            ActionResult<string> result = await controller.ChangePassword(new UserChangePasswordParameters
            {
                UserId = 42,
                LdapId = kOtherLdapId,
                OldPassword = "old-password",
                NewPassword = "new-long-enough-password"
            });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(ownClient.ModifyCalls, Is.Empty);
                Assert.That(otherClient.ModifyCalls, Is.Empty);
                Assert.That(otherClient.BindCalls, Is.Empty);
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ResetPasswordWithoutLdapIdChangesOnlyTheDirectoryOfTheUser()
        {
            RecordingLdapClient ownClient = new();
            RecordingLdapClient otherClient = new();
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            List<Ldap> ldaps = [CreateWritableLdap(kOtherLdapId, otherClient, kOtherUserSearchPath), CreateWritableLdap(kUserLdapId, ownClient)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = null!;
            string log = await ConsoleOutput.CaptureAsync(async () => result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                NewPassword = "new-long-enough-password"
            }));

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<OkResult>());
                Assert.That(log, Does.Contain($"Password of user {CreateUser(42).Dn} reset in Ldap Id: {kUserLdapId}"));
                Assert.That(log, Does.Contain("by User: admin1 (DN: uid=admin1,dc=fworch)"));
                Assert.That(ownClient.ModifyCalls, Has.Count.EqualTo(1));
                Assert.That(otherClient.ModifyCalls, Is.Empty);
            });
        }

        [Test]
        public async Task ResetPasswordRejectsTheLdapOfAnotherDirectory()
        {
            RecordingLdapClient otherClient = new();
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, new RecordingLdapClient()), CreateWritableLdap(kOtherLdapId, otherClient, kOtherUserSearchPath)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                LdapId = kOtherLdapId,
                NewPassword = "new-long-enough-password"
            });

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(otherClient.ModifyCalls, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.updateUserPasswordChange));
            });
        }

        [Test]
        public async Task DeleteWithoutLdapIdDeletesOnlyInTheDirectoryOfTheUser()
        {
            RecordingLdapClient ownClient = new();
            RecordingLdapClient otherClient = new();
            UserControllerTestApiConnection apiConnection = new() { Users = [CreateUser(42)] };
            List<Ldap> ldaps = [CreateWritableLdap(kOtherLdapId, otherClient, kOtherUserSearchPath), CreateWritableLdap(kUserLdapId, ownClient)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(ownClient.DeletedDns, Has.Count.EqualTo(1));
                Assert.That(otherClient.DeletedDns, Is.Empty);
            });
        }

        [Test]
        public async Task AddWithoutLdapIdRejectsSeveralWritableLdaps()
        {
            RecordingLdapClient firstClient = new();
            RecordingLdapClient secondClient = new();
            UserControllerTestApiConnection apiConnection = new();
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, firstClient), CreateWritableLdap(kOtherLdapId, secondClient, kOtherUserSearchPath)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                UserDn = "uid=newuser,ou=users,dc=fworch,dc=internal",
                Password = "long-enough-password",
                TenantId = 1
            });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Zero);
                Assert.That(firstClient.AddedEntries, Is.Empty);
                Assert.That(secondClient.AddedEntries, Is.Empty);
                Assert.That(apiConnection.ReturnIdWrapperQueryCount, Is.Zero);
            });
        }

        [Test]
        public async Task AddRejectsADnOutsideThePathsOfTheLdap()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new();
            List<Ldap> ldaps = [CreateWritableLdap(kOtherLdapId, ldapClient, kOtherUserSearchPath)];
            UserController controller = CreateController(
                ldaps,
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int result = await controller.Add(new UserAddParameters
            {
                LdapId = kOtherLdapId,
                UserDn = "uid=newuser,ou=users,dc=fworch,dc=internal",
                Password = "long-enough-password",
                TenantId = 1
            });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Zero);
                Assert.That(ldapClient.AddedEntries, Is.Empty);
            });
        }

        [Test]
        public async Task ResetPasswordReturnsOkAndUpdatesPasswordChanged()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = new UiUser[] { CreateUser(42) }
            };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            ActionResult<string> result = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                LdapId = 2,
                NewPassword = "new-long-enough-password"
            });

            Assert.That(result.Result, Is.TypeOf<OkResult>());
            // one write ends the sessions of the user, one records the password change
            Assert.That(apiConnection.ReturnIdQueryCount, Is.EqualTo(2));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.revokeRefreshTokensOfUsers));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.updateUserPasswordChange));
            Assert.That(ldapClient.ModifyCalls, Has.Count.EqualTo(1));
        }

        /// <summary>
        /// The password policy is enforced by the middleware, not only by the UI (fwo-ui-actionfilter-002).
        /// </summary>
        [Test]
        public async Task PasswordEndpointsRejectPasswordsViolatingThePolicy()
        {
            RecordingLdapClient ldapClient = new();
            UiUser[] users = [CreateUser(42)];
            UserControllerTestApiConnection apiConnection = new() { Users = users };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            int addResult = await controller.Add(new UserAddParameters
            {
                LdapId = 2,
                UserDn = "uid=newuser,ou=users,dc=fworch,dc=internal",
                Password = "short",
                TenantId = 1
            });
            ActionResult<string> changeResult = await controller.ChangePassword(new UserChangePasswordParameters
            {
                UserId = 42,
                LdapId = 2,
                OldPassword = "old-password",
                NewPassword = "short"
            });
            ActionResult<string> resetResult = await controller.ResetPassword(new UserResetPasswordParameters
            {
                UserId = 42,
                LdapId = 2,
                NewPassword = "short"
            });

            Assert.Multiple(() =>
            {
                Assert.That(addResult, Is.Zero);
                Assert.That(changeResult.Value, Is.Not.Empty);
                Assert.That(resetResult.Result, Is.TypeOf<ObjectResult>());
                Assert.That(ldapClient.AddedEntries, Is.Empty);
                Assert.That(ldapClient.ModifyCalls, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.updateUserPasswordChange));
            });
        }

        [Test]
        public async Task DeleteReturnsTrueWhenWritableLdapAndDatabaseDeleteSucceed()
        {
            RecordingLdapClient ldapClient = new();
            UserControllerTestApiConnection apiConnection = new()
            {
                Users = new UiUser[] { CreateUser(42) }
            };
            UserController controller = CreateController(
                [CreateWritableLdap(2, ldapClient)],
                apiConnection,
                PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters
            {
                LdapId = 2,
                UserId = 42
            });

            Assert.That(result, Is.True);
            Assert.That(apiConnection.ReturnIdQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.deleteUser));
            Assert.That(ldapClient.DeletedDns, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task DeleteKeepsTheEntryOfAnotherAccountThatTookTheDn()
        {
            UiUser boundUser = CreateBoundUser(42);
            RecordingLdapClient ldapClient = new() { ReadResult = CreateDirectoryEntry(boundUser.Dn, kReplacementObjectUuid) };
            UserControllerTestApiConnection apiConnection = new() { Users = [boundUser] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ldapClient)];
            UserController controller = CreateController(ldaps, apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { LdapId = kUserLdapId, UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(ldapClient.ReadCalls, Has.Count.EqualTo(1).And.Contains(boundUser.Dn));
                Assert.That(ldapClient.DeletedDns, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getUserByDbId));
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.deleteUser));
            });
        }

        [Test]
        public async Task DeleteRemovesOnlyTheLocalUserWhenTheBoundEntryIsGone()
        {
            UiUser boundUser = CreateBoundUser(42);
            RecordingLdapClient ldapClient = new() { ReadException = new LdapException("no such object", LdapException.NoSuchObject, null) };
            UserControllerTestApiConnection apiConnection = new() { Users = [boundUser] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ldapClient)];
            UserController controller = CreateController(ldaps, apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { LdapId = kUserLdapId, UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(ldapClient.DeletedDns, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.deleteUser));
            });
        }

        [Test]
        public async Task DeleteRemovesTheEntryThatStillIsTheBoundObject()
        {
            UiUser boundUser = CreateBoundUser(42);
            RecordingLdapClient ldapClient = new() { ReadResult = CreateDirectoryEntry(boundUser.Dn, kBoundObjectUuid.ToUpperInvariant()) };
            UserControllerTestApiConnection apiConnection = new() { Users = [boundUser] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ldapClient)];
            UserController controller = CreateController(ldaps, apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { LdapId = kUserLdapId, UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(ldapClient.DeletedDns, Has.Count.EqualTo(1).And.Contains(boundUser.Dn));
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.deleteUser));
            });
        }

        [Test]
        public async Task DeleteKeepsTheLocalUserWhenTheDirectoryCannotBeRead()
        {
            UiUser boundUser = CreateBoundUser(42);
            RecordingLdapClient ldapClient = new() { ReadException = new LdapException("busy", LdapException.Busy, null) };
            UserControllerTestApiConnection apiConnection = new() { Users = [boundUser] };
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ldapClient)];
            UserController controller = CreateController(ldaps, apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { LdapId = kUserLdapId, UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(ldapClient.DeletedDns, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(AuthQueries.deleteUser));
            });
        }

        [Test]
        public async Task DeleteKeepsTheLocalUserWhenItsBindingCannotBeRead()
        {
            RecordingLdapClient ldapClient = new();
            List<Ldap> ldaps = [CreateWritableLdap(kUserLdapId, ldapClient)];
            BindingQueryFailingApiConnection apiConnection = new() { Users = [CreateBoundUser(42)] };
            UserController controller = CreateController(ldaps, apiConnection, PrincipalWithRoles(Roles.Admin));

            bool result = await controller.Delete(new UserDeleteParameters { LdapId = kUserLdapId, UserId = 42 });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(ldapClient.ReadCalls, Is.Empty);
                Assert.That(ldapClient.DeletedDns, Is.Empty);
            });
        }

        private static UiUser CreateBoundUser(int id)
        {
            UiUser user = CreateUser(id);
            user.DirectoryObjectId = $"{LdapDirectoryObjectId.kEntryUuid}:{kBoundObjectUuid}";
            return user;
        }

        private static LdapEntry CreateDirectoryEntry(string dn, string entryUuid)
        {
            return LdapTestSupport.CreateEntry(dn, new LdapAttribute(LdapDirectoryObjectId.kEntryUuid, entryUuid));
        }

        private sealed class BindingQueryFailingApiConnection : SimulatedApiConnection
        {
            public UiUser[] Users { get; set; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == AuthQueries.getUsers)
                {
                    return Task.FromResult((T)(object)Users);
                }
                throw new InvalidOperationException("query failed");
            }
        }

        private static UserController CreateController(ApiConnection apiConnection, ClaimsPrincipal user)
        {
            return CreateController([], apiConnection, user);
        }

        private static UserController CreateController(List<Ldap> ldaps, ApiConnection apiConnection, ClaimsPrincipal user)
        {
            return new UserController(ldaps, apiConnection, new SimulatedGlobalConfig())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = user
                    }
                }
            };
        }

        private static List<int> RevokedUserIds(UserControllerTestApiConnection apiConnection)
        {
            object? variables = apiConnection.QueryVariables.Single(call => call.Query == AuthQueries.revokeRefreshTokensOfUsers).Variables;
            object? userIds = variables?.GetType().GetProperty("userIds")?.GetValue(variables);
            return userIds is IEnumerable<int> ids ? [.. ids] : [];
        }

        private static ClaimsPrincipal PrincipalWithRoles(params string[] roles)
        {
            List<Claim> claims =
            [
                new("x-hasura-user-id", "1"),
                new(AuditActor.kNameClaim, "admin1"),
                new(AuditActor.kDnClaim, "uid=admin1,dc=fworch")
            ];
            claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
            return new ClaimsPrincipal(new ClaimsIdentity(
                claims,
                "test",
                ClaimTypes.Name,
                ClaimTypes.Role));
        }

        private static TestableLdap CreateWritableLdap(int id, RecordingLdapClient client, string userSearchPath = kUserSearchPath)
        {
            return new TestableLdap(client)
            {
                Id = id,
                Addresses = ["ldap.example.test"],
                Port = 389,
                UserSearchPath = userSearchPath,
                WriteUser = "cn=write,dc=fworch,dc=internal",
                WriteUserPwd = "writepwd"
            };
        }
    }

    internal sealed class UserControllerTestApiConnection : SimulatedApiConnection
    {
        public int RevocationFailuresRemaining { get; set; }
        public int UserQueryCount { get; private set; }
        public int ReturnIdQueryCount { get; private set; }
        public int ReturnIdWrapperQueryCount { get; private set; }
        public List<string> Queries { get; } = [];
        public List<(string Query, object? Variables)> QueryVariables { get; } = [];
        public string LastVariablesText { get; private set; } = "";
        public UiUser[] Users { get; set; } = [];
        public ReturnIdWrapper AddUserResult { get; set; } = new();

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            QueryVariables.Add((query, variables));
            if (RevocationFailuresRemaining > 0 && (query == AuthQueries.revokeOtherRefreshTokensOfUser || query == AuthQueries.revokeRefreshTokensOfUsers))
            {
                RevocationFailuresRemaining--;
                throw new HttpRequestException("API unavailable");
            }
            if (typeof(QueryResponseType) == typeof(UiUser[]))
            {
                UserQueryCount++;
                return Task.FromResult((QueryResponseType)(object)Users);
            }
            if (typeof(QueryResponseType) == typeof(ReturnId))
            {
                ReturnIdQueryCount++;
                LastVariablesText = variables?.ToString() ?? "";
                return Task.FromResult((QueryResponseType)(object)new ReturnId());
            }
            if (typeof(QueryResponseType) == typeof(ReturnIdWrapper))
            {
                ReturnIdWrapperQueryCount++;
                LastVariablesText = variables?.ToString() ?? "";
                return Task.FromResult((QueryResponseType)(object)AddUserResult);
            }

            throw new NotImplementedException();
        }
    }
}
