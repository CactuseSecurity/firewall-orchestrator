using FWO.Basics;
using FWO.Data;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Request;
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
    internal class UiAssignObjectTest
    {
        private const string kOwnerGroupsBody = """
            [
              { "GroupDn": "cn=ModellerGroup_Alpha,ou=groups,dc=fworch,dc=internal", "OwnerGroup": true,
                "Members": ["uid=alice,ou=users,dc=fworch,dc=internal", "uid=bob,ou=users,dc=fworch,dc=internal"] },
              { "GroupDn": "cn=ModellerGroup_Beta,ou=groups,dc=fworch,dc=internal", "OwnerGroup": true,
                "Members": ["uid=carol,ou=users,dc=fworch,dc=internal"] }
            ]
            """;

        private const string kRolesBody = """
            [
              { "Role": "cn=reviewer,ou=roles,dc=fworch,dc=internal",
                "Attributes": [ { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" },
                                { "Key": "user", "Value": "uid=bob,ou=users,dc=fworch,dc=internal" } ] },
              { "Role": "cn=approver,ou=roles,dc=fworch,dc=internal",
                "Attributes": [ { "Key": "user", "Value": "UID=ALICE,ou=users,dc=fworch,dc=internal" },
                                { "Key": "user", "Value": "uid=dave,ou=users,dc=fworch,dc=internal" } ] }
            ]
            """;

        [Test]
        public async Task InitOwnerGroupMembers_MatchingGroup_SuppliesMembers()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsBody = kOwnerGroupsBody }, out List<UiMessage> messages);

            await InvokeTask(component, "InitOwnerGroupMembers", new FwoOwner { Name = "Alpha" });

            List<UiUser> list = GetMember<List<UiUser>>(component, "userAndGroupList");
            Assert.Multiple(() =>
            {
                Assert.That(list.Select(u => u.Dn), Is.EqualTo(new List<string> { "uid=alice,ou=users,dc=fworch,dc=internal", "uid=bob,ou=users,dc=fworch,dc=internal" }));
                Assert.That(list.Select(u => u.Name), Is.EqualTo(new List<string> { "alice", "bob" }));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task InitOwnerGroupMembers_NoMatchingGroup_LeavesListUnchanged()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsBody = kOwnerGroupsBody }, out _);
            UiUser existing = new() { Dn = "uid=x,dc=y", Name = "x" };
            GetMember<List<UiUser>>(component, "userAndGroupList").Add(existing);

            await InvokeTask(component, "InitOwnerGroupMembers", new FwoOwner { Name = "Gamma" });

            Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList"), Is.EqualTo(new List<UiUser> { existing }));
        }

        [Test]
        public async Task InitOwnerGroupMembers_NonOkResponse_LeavesListUnchanged()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsStatus = HttpStatusCode.InternalServerError, GroupsBody = kOwnerGroupsBody }, out List<UiMessage> messages);

            await InvokeTask(component, "InitOwnerGroupMembers", new FwoOwner { Name = "Alpha" });

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList"), Is.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task AddRoleMembers_CollectsMembersOfAllRolesEachDnOnce()
        {
            AssignObject component = CreateComponent(new PathHandler { RolesBody = kRolesBody }, out _);
            SetMember(component, "RoleList", new List<string> { "reviewer", "approver" });

            await InvokeTask(component, "AddRoleMembers");

            List<UiUser> list = GetMember<List<UiUser>>(component, "userAndGroupList");
            Assert.That(list.Select(u => u.Name), Is.EqualTo(new List<string> { "alice", "bob", "dave" }));
        }

        [Test]
        public async Task AddRoleMembers_UnknownRole_AddsNothing()
        {
            AssignObject component = CreateComponent(new PathHandler { RolesBody = kRolesBody }, out _);
            SetMember(component, "RoleList", new List<string> { "nonexistent" });

            await InvokeTask(component, "AddRoleMembers");

            Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList"), Is.Empty);
        }

        [Test]
        public async Task InitGroupList_OwnerBasedWithOwner_UsesOwnerGroup()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsBody = kOwnerGroupsBody, RolesBody = kRolesBody }, out _);
            SetMember<FwoOwner?>(component, "Owner", new FwoOwner { Name = "Beta" });
            SetMember(component, "RoleList", new List<string> { "reviewer" });

            await InvokeTask(component, "InitGroupList");

            Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList").Select(u => u.Name), Is.EqualTo(new List<string> { "carol" }));
        }

        [Test]
        public async Task InitGroupList_NotOwnerBased_UsesRoleMembers()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsBody = kOwnerGroupsBody, RolesBody = kRolesBody }, out _, ownerBased: false);
            SetMember<FwoOwner?>(component, "Owner", new FwoOwner { Name = "Beta" });
            SetMember(component, "RoleList", new List<string> { "reviewer" });

            await InvokeTask(component, "InitGroupList");

            Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList").Select(u => u.Name), Is.EqualTo(new List<string> { "alice", "bob" }));
        }

        [Test]
        public async Task InitGroupList_OwnerBasedWithoutOwner_UsesRoleMembers()
        {
            AssignObject component = CreateComponent(new PathHandler { GroupsBody = kOwnerGroupsBody, RolesBody = kRolesBody }, out _);
            SetMember<FwoOwner?>(component, "Owner", null);
            SetMember(component, "RoleList", new List<string> { "approver" });

            await InvokeTask(component, "InitGroupList");

            Assert.That(GetMember<List<UiUser>>(component, "userAndGroupList").Select(u => u.Name), Is.EqualTo(new List<string> { "ALICE", "dave" }));
        }

        [Test]
        public async Task InitGroupList_MiddlewareThrows_ShowsFetchRequestsMessage()
        {
            AssignObject component = CreateComponent(new PathHandler(), out List<UiMessage> messages);
            SetMember(component, "RoleList", new List<string> { "reviewer" });
            GetMember<FWO.Middleware.Client.MiddlewareClient>(component, "middlewareClient").Dispose();

            await InvokeTask(component, "InitGroupList");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception, Is.Not.Null);
                Assert.That(messages[0].Title, Is.EqualTo(GetMember<SimulatedUserConfig>(component, "userConfig").GetText("fetch_requests")));
                Assert.That(messages[0].IsError, Is.True);
            });
        }

        private static AssignObject CreateComponent(PathHandler handler, out List<UiMessage> messages, bool ownerBased = true)
        {
            List<UiMessage> collected = [];
            messages = collected;
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(handler);
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.ReqOwnerBased = ownerBased;

            AssignObject component = new();
            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                collected.Add(new UiMessage(exception, title, message, isError));
            }));
            return component;
        }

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

        private static async Task InvokeTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            await (Task)method.Invoke(instance, args)!;
        }

        private sealed record UiMessage(Exception? Exception, string Title, string Message, bool IsError);

        private sealed class PathHandler : HttpMessageHandler
        {
            public HttpStatusCode GroupsStatus { get; set; } = HttpStatusCode.OK;
            public string GroupsBody { get; set; } = "[]";
            public string RolesBody { get; set; } = "[]";

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (request.Method == HttpMethod.Get && path.EndsWith("/Group", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(GroupsStatus, GroupsBody));
                }
                if (request.Method == HttpMethod.Get && path.EndsWith("/Role", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(HttpStatusCode.OK, RolesBody));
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
