using FWO.Basics;
using FWO.Data;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSearchUserTest
    {
        private const string kUsersBody = """
            [
              { "UserDn": "uid=alice,ou=users,dc=fworch,dc=internal" },
              { "UserDn": "uid=bob,ou=users,dc=fworch,dc=internal" }
            ]
            """;
        private const string kGroupsBody = """["cn=grp1,ou=groups,dc=fworch,dc=internal", "cn=grp2,ou=groups,dc=fworch,dc=internal"]""";

        [Test]
        public async Task SearchInLdap_TooShortPattern_ShowsErrorAndDoesNotSearch()
        {
            PathHandler handler = new();
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "ab");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Is.Empty);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5252") + "3"));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo("ab"));
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
            });
        }

        [Test]
        public async Task SearchInLdap_UserMode_SearchesOnlyUsersAndResetsPattern()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(1));
                Assert.That(handler.Requests[0], Does.EndWith("User/Get"));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.Empty);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo(""));
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.True);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_GroupMode_SearchesOnlyGroups()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: false, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(1));
                Assert.That(handler.Requests[0], Does.EndWith("Group/Get"));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_BothModes_SearchesUsersAndGroups()
        {
            PathHandler handler = new()
            {
                UsersStatus = HttpStatusCode.OK,
                UsersBody = kUsersBody,
                GroupsStatus = HttpStatusCode.OK,
                GroupsBody = kGroupsBody
            };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(2));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapUsers_Ok_FillsDnAndNameFromDistName()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchLdapUsers");

            List<UiUser> users = GetMember<List<UiUser>>(component, "ldapUsers");
            Assert.Multiple(() =>
            {
                Assert.That(users.Select(u => u.Dn), Is.EqualTo(new List<string> { "uid=alice,ou=users,dc=fworch,dc=internal", "uid=bob,ou=users,dc=fworch,dc=internal" }));
                Assert.That(users.Select(u => u.Name), Is.EqualTo(new List<string> { "alice", "bob" }));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapUsers_ClearsPreviousResultsBeforeSearching()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = "[]" };
            SearchUser component = CreateComponent(handler, out _, userMode: true, groupMode: false);
            GetMember<List<UiUser>>(component, "ldapUsers").Add(new UiUser { Dn = "uid=old,dc=x", Name = "old" });

            await InvokeTask(component, "SearchLdapUsers");

            Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
        }

        [TestCase(HttpStatusCode.InternalServerError, "[]")]
        [TestCase(HttpStatusCode.OK, "null")]
        public async Task SearchLdapUsers_FailureOrNullData_ShowsE5208(HttpStatusCode status, string body)
        {
            PathHandler handler = new() { UsersStatus = status, UsersBody = body };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: false);
            GetMember<List<UiUser>>(component, "ldapUsers").Add(new UiUser { Dn = "uid=old,dc=x", Name = "old" });

            await InvokeTask(component, "SearchLdapUsers");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5208")));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapGroups_Ok_SetsGroups()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: false, groupMode: true);

            await InvokeTask(component, "SearchLdapGroups");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.EqualTo(new List<string> { "cn=grp1,ou=groups,dc=fworch,dc=internal", "cn=grp2,ou=groups,dc=fworch,dc=internal" }));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapGroups_Failure_ShowsE5231()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.BadGateway, GroupsBody = "[]" };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: false, groupMode: true);

            await InvokeTask(component, "SearchLdapGroups");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5231")));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_MiddlewareThrows_ShowsFetchUsersAndResetsState()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");
            GetMember<MiddlewareClient>(component, "middlewareClient").Dispose();

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(GetUserConfig(component).GetText("fetch_users")));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.False);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo(""));
            });
        }

        [Test]
        public async Task SearchInLdap_AllSearchesFail_ClosesSelection()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.InternalServerError, GroupsStatus = HttpStatusCode.BadGateway };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(2));
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
            });
        }

        [Test]
        public async Task SearchInLdap_OneSearchSucceeds_KeepsSelectionOpen()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.InternalServerError, GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> messages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.True);
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
            });
        }

        private static SearchUser CreateComponent(PathHandler handler, out List<UiMessage> messages, bool userMode, bool groupMode)
        {
            List<UiMessage> collected = [];
            messages = collected;
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(handler);
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];

            SearchUser component = new();
            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                collected.Add(new UiMessage(exception, title, message, isError));
            }));
            SetMember(component, "UserSearchMode", userMode);
            SetMember(component, "GroupSearchMode", groupMode);
            SetMember(component, "selectedLdap", new UiLdapConnection { Id = 5, PatternLength = 3 });
            return component;
        }

        private static SimulatedUserConfig GetUserConfig(SearchUser component) => GetMember<SimulatedUserConfig>(component, "userConfig");

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, flags);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }
            FieldInfo field = type.GetField(memberName, flags) ?? throw new MissingMemberException(type.FullName, memberName);
            field.SetValue(instance, value);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, flags);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }
            FieldInfo field = type.GetField(memberName, flags) ?? throw new MissingMemberException(type.FullName, memberName);
            return (T)field.GetValue(instance)!;
        }

        private static async Task InvokeTask(object instance, string methodName)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            await (Task)method.Invoke(instance, null)!;
        }

        private sealed record UiMessage(Exception? Exception, string Title, string Message, bool IsError);

        private sealed class PathHandler : HttpMessageHandler
        {
            public HttpStatusCode UsersStatus { get; set; } = HttpStatusCode.OK;
            public string UsersBody { get; set; } = "[]";
            public HttpStatusCode GroupsStatus { get; set; } = HttpStatusCode.OK;
            public string GroupsBody { get; set; } = "[]";
            public List<string> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                Requests.Add(path);
                if (path.EndsWith("User/Get", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(UsersStatus, UsersBody));
                }
                if (path.EndsWith("Group/Get", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(GroupsStatus, GroupsBody));
                }
                throw new InvalidOperationException($"Unexpected middleware call: {request.Method} {path}");
            }

            private static HttpResponseMessage Json(HttpStatusCode status, string body)
            {
                HttpContent content = new StringContent(body, Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return new HttpResponseMessage(status) { Content = content };
            }
        }
    }
}
