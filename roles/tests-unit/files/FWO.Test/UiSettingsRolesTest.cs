using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Events;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsRolesTest
    {
        [Test]
        public async Task OnInitializedAsync_LoadsRolesFromMiddleware()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "description", "Value": "Application owners" },
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" },
                      { "Key": "user", "Value": "uid=bob,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """);
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out RecordingEventMediator eventMediator);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(GetMember<List<Role>>(component, "roles"), Has.Count.EqualTo(1));
                Assert.That(GetMember<List<Role>>(component, "roles")[0].Name, Is.EqualTo("AppOwners"));
                Assert.That(GetMember<List<Role>>(component, "roles")[0].UserList(), Is.EqualTo("alice, bob"));
                Assert.That(eventMediator.PublishedEvents, Is.Empty);
            });
        }

        [Test]
        public async Task OnInitializedAsync_ShowsMessageWhenNoRolesAreReturned()
        {
            RecordingRoleMiddlewareHandler handler = new("[]");
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out _);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Fetch roles"));
            Assert.That(messages[0].Message, Is.EqualTo("No roles found"));
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public async Task AddUserFromLdap_AddsUserAndPublishesPermissionChange()
        {
            RecordingRoleMiddlewareHandler handler = new(rolesJson: """
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "description", "Value": "Application owners" },
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """)
            {
                AddUserStatusCode = HttpStatusCode.OK,
                AddUserResponseBody = "true"
            };
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out RecordingEventMediator eventMediator);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);
            SetMember(component, "AddMode", true);

            await InvokePrivateTask(component, "AddUserFromLdap", new UiUser { Dn = "uid=bob,ou=users,dc=fworch,dc=internal", Name = "bob" });

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(handler.AddUserCalls, Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.False);
                Assert.That(GetMember<List<Role>>(component, "roles")[0].UserList(), Is.EqualTo("alice, bob"));
                Assert.That(eventMediator.PublishedEvents, Has.Count.EqualTo(1));
                Assert.That(eventMediator.PublishedEvents[0].Name, Is.EqualTo(nameof(PermissionChangedEvent)));
            });
        }

        [Test]
        public async Task AddGroupFromLdap_AddsGroupAndPublishesPermissionChange()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": []
                  }
                ]
                """)
            {
                AddUserStatusCode = HttpStatusCode.OK,
                AddUserResponseBody = "true"
            };
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out RecordingEventMediator eventMediator);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);
            SetMember(component, "AddMode", true);

            await InvokePrivateTask(component, "AddGroupFromLdap", "cn=AppAdmins,ou=groups,dc=fworch,dc=internal");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(handler.AddUserCalls, Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.False);
                Assert.That(GetMember<List<Role>>(component, "roles")[0].UserList(), Is.EqualTo("AppAdmins"));
                Assert.That(eventMediator.PublishedEvents, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AddUserToRole_ShowsValidationAndDuplicateErrors()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """);
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out _);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);

            await InvokePrivateTask(component, "AddUserToRole", (UiUser?)null);
            await InvokePrivateTask(component, "AddUserToRole", new UiUser { Dn = "uid=alice,ou=users,dc=fworch,dc=internal", Name = "alice" });

            Assert.That(messages, Has.Count.EqualTo(2));
            Assert.That(messages[0].Title, Is.EqualTo("Assign user/group to role"));
            Assert.That(messages[0].Message, Is.EqualTo("Missing user or group"));
            Assert.That(messages[1].Message, Is.EqualTo("Duplicate assignment"));
            Assert.That(handler.AddUserCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task AddUserToRole_ShowsMiddlewareErrorWhenAssignmentFails()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": []
                  }
                ]
                """)
            {
                AddUserStatusCode = HttpStatusCode.InternalServerError,
                AddUserResponseBody = "false"
            };
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out _);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);

            await InvokePrivateTask(component, "AddUserFromLdap", new UiUser { Dn = "uid=bob,ou=users,dc=fworch,dc=internal", Name = "bob" });

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Assign user/group to role"));
            Assert.That(messages[0].Message, Is.EqualTo("Assignment failed"));
            Assert.That(messages[0].IsError, Is.True);
            Assert.That(handler.AddUserCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task RemoveUser_ShowsValidationAndGuardErrors()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=Admin,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """);
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out _);

            await InvokePrivateTask(component, "OnInitializedAsync");
            Role adminRole = GetMember<List<Role>>(component, "roles")[0];
            adminRole.Name = Roles.Admin;
            SetMember(component, "actRole", adminRole);

            await InvokePrivateTask(component, "RemoveUser", new UiUser());
            await InvokePrivateTask(component, "RemoveUser", new UiUser { Dn = "uid=alice,ou=users,dc=fworch,dc=internal", Name = "alice" });

            Assert.That(messages, Has.Count.EqualTo(2));
            Assert.That(messages[0].Title, Is.EqualTo("Remove user/group from role"));
            Assert.That(messages[0].Message, Is.EqualTo("Missing DN"));
            Assert.That(messages[1].Message, Is.EqualTo("Admin role must keep one user"));
            Assert.That(handler.RemoveUserCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task RemoveUserFromRole_PublishesPermissionChange()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """)
            {
                RemoveUserStatusCode = HttpStatusCode.OK,
                RemoveUserResponseBody = "true"
            };
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out RecordingEventMediator eventMediator);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);
            SetMember(component, "RemoveUserMode", true);
            UiSessionTracker sessionTracker = new();
            int sessionChecks = 0;
            sessionTracker.SessionCheckRequested += () => sessionChecks++;
            SetMember(component, "SessionTracker", sessionTracker);

            UiUser userToRemove = GetMember<List<Role>>(component, "roles")[0].Users[0];
            await InvokePrivateTask(component, "RemoveUser", userToRemove);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(handler.RemoveUserCalls, Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "RemoveUserMode"), Is.False);
                Assert.That(GetMember<List<Role>>(component, "roles")[0].Users, Is.Empty);
                Assert.That(eventMediator.PublishedEvents, Has.Count.EqualTo(1));
                Assert.That(sessionChecks, Is.EqualTo(1), "the sessions of the removed user have to be checked at once");
            });
        }

        [Test]
        public async Task RemoveUserFromRole_ShowsMiddlewareErrorWhenRemovalFails()
        {
            RecordingRoleMiddlewareHandler handler = new("""
                [
                  {
                    "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                    "Attributes": [
                      { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                    ]
                  }
                ]
                """)
            {
                RemoveUserStatusCode = HttpStatusCode.InternalServerError,
                RemoveUserResponseBody = "false"
            };
            SettingsRoles component = CreateComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages, out _);

            await InvokePrivateTask(component, "OnInitializedAsync");
            SetMember(component, "actRole", GetMember<List<Role>>(component, "roles")[0]);

            await InvokePrivateTask(component, "RemoveUser", new UiUser { Dn = "uid=alice,ou=users,dc=fworch,dc=internal", Name = "alice" });

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Remove user/group from role"));
            Assert.That(messages[0].Message, Is.EqualTo("Removal failed"));
            Assert.That(messages[0].IsError, Is.True);
            Assert.That(handler.RemoveUserCalls, Is.EqualTo(1));
        }

        private const string kPageRolesJson = $$"""
            [
              {
                "Role": "cn=AppOwners,ou=roles,dc=fworch,dc=internal",
                "Attributes": [
                  { "Key": "description", "Value": "Application owners" },
                  { "Key": "user", "Value": "uid=alice,ou=users,dc=fworch,dc=internal" }
                ]
              },
              { "Role": "cn=Reporters,ou=roles,dc=fworch,dc=internal", "Attributes": [] },
              { "Role": "cn={{Roles.MiddlewareServer}},ou=roles,dc=fworch,dc=internal", "Attributes": [] },
              { "Role": "cn={{Roles.Anonymous}},ou=roles,dc=fworch,dc=internal", "Attributes": [] }
            ]
            """;

        [Test]
        public async Task Page_ListsTheRolesWithTheActionsTheyAllow()
        {
            await using BunitContext context = CreatePageContext(new RecordingRoleMiddlewareHandler(kPageRolesJson), out SimulatedUserConfig userConfig, out _);

            IRenderedComponent<SettingsRoles> page = RenderPage(context, []);

            IElement ownersRow = FindRoleRow(page, "AppOwners");
            IElement reportersRow = FindRoleRow(page, "Reporters");
            Assert.Multiple(() =>
            {
                Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5215")));
                Assert.That(ownersRow.TextContent, Does.Contain("alice").And.Contain(userConfig.GetText("Application owners")));
                Assert.That(FindRowButton(ownersRow, userConfig.GetText("remove_user_group")).HasAttribute("disabled"), Is.False);
                Assert.That(FindRowButton(reportersRow, userConfig.GetText("remove_user_group")).HasAttribute("disabled"), Is.True);
                Assert.That(FindRoleRow(page, Roles.MiddlewareServer).TextContent, Does.Contain(userConfig.GetText("U5206")));
                Assert.That(FindRoleRow(page, Roles.Anonymous).QuerySelectorAll("button"), Is.Empty);
            });
        }

        [Test]
        public async Task Page_AssignAndRemove_UseTheSearchAndRemovePopups()
        {
            RecordingRoleMiddlewareHandler handler = new(kPageRolesJson);
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(handler, out SimulatedUserConfig userConfig, out RecordingEventMediator eventMediator);
            IRenderedComponent<SettingsRoles> page = RenderPage(context, messages);

            await page.InvokeAsync(() => FindRowButton(FindRoleRow(page, "AppOwners"), userConfig.GetText("assign_user_group")).Click());
            Stub<SearchUser> search = page.FindComponent<Stub<SearchUser>>().Instance;
            Assert.Multiple(() =>
            {
                Assert.That(search.Parameters.Get(p => p.Display), Is.True);
                Assert.That(search.Parameters.Get(p => p.Title), Is.EqualTo("AppOwners"));
            });
            await page.InvokeAsync(() => search.Parameters.Get(p => p.AddUser)(new UiUser { Dn = "uid=bob,ou=users,dc=fworch,dc=internal", Name = "bob" }));
            page.Render();

            Assert.That(FindRoleRow(page, "AppOwners").TextContent, Does.Contain("alice, bob"));

            await page.InvokeAsync(() => FindRowButton(FindRoleRow(page, "AppOwners"), userConfig.GetText("remove_user_group")).Click());
            Stub<RemoveUser> remove = page.FindComponent<Stub<RemoveUser>>().Instance;
            List<UiUser> members = remove.Parameters.Get(p => p.Users);
            Assert.Multiple(() =>
            {
                Assert.That(remove.Parameters.Get(p => p.Display), Is.True);
                Assert.That(members.Select(member => member.Name), Is.EqualTo(new List<string> { "alice", "bob" }));
            });
            await page.InvokeAsync(() => remove.Parameters.Get(p => p.Remove)(members[0]));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(handler.AddUserCalls, Is.EqualTo(1));
                Assert.That(handler.RemoveUserCalls, Is.EqualTo(1));
                Assert.That(eventMediator.PublishedEvents, Has.Count.EqualTo(2));
                Assert.That(FindRoleRow(page, "AppOwners").TextContent, Does.Not.Contain("alice"));
            });
        }

        [Test]
        public async Task Page_UnreachableMiddleware_ReportsTheErrors()
        {
            RecordingRoleMiddlewareHandler handler = new(kPageRolesJson);
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(handler, out SimulatedUserConfig userConfig, out _);
            IRenderedComponent<SettingsRoles> page = RenderPage(context, messages);
            await page.InvokeAsync(() => FindRowButton(FindRoleRow(page, "AppOwners"), userConfig.GetText("assign_user_group")).Click());
            await page.InvokeAsync(() => FindRowButton(FindRoleRow(page, "AppOwners"), userConfig.GetText("remove_user_group")).Click());
            // the middleware client swallows transport errors, so a missing client stands in for an unexpected failure
            SetMember<MiddlewareClient?>(page.Instance, "middlewareClient", null);

            await page.InvokeAsync(() => page.FindComponent<Stub<SearchUser>>().Instance.Parameters.Get(p => p.AddGroup)("cn=ops,ou=groups,dc=fworch,dc=internal"));
            await page.InvokeAsync(() => page.FindComponent<Stub<RemoveUser>>().Instance.Parameters.Get(p => p.Remove)(new UiUser { Dn = "uid=alice,ou=users,dc=fworch,dc=internal" }));
            await page.InvokeAsync(() => InvokePrivateTask(page.Instance, "OnInitializedAsync"));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Title), Is.EqualTo(new List<string>
                {
                    userConfig.GetText("assign_user_group_to_role"), userConfig.GetText("remove_user_group_from_role"), userConfig.GetText("fetch_data")
                }));
                Assert.That(messages.All(message => message.Exception is NullReferenceException), Is.True);
                Assert.That(handler.AddUserCalls, Is.Zero);
            });
        }

        private static BunitContext CreatePageContext(RecordingRoleMiddlewareHandler handler, out SimulatedUserConfig userConfig, out RecordingEventMediator eventMediator)
        {
            BunitContext context = new();
            // the user search and the removal popup have tests of their own
            context.ComponentFactories.AddStub<SearchUser>();
            context.ComponentFactories.AddStub<RemoveUser>();
            userConfig = new() { ModIconify = false };
            userConfig.User.Roles = [Roles.Admin];
            eventMediator = new RecordingEventMediator();
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(handler);
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<FWO.Services.EventMediator.Interfaces.IEventMediator>(eventMediator);
            context.Services.AddSingleton(new UiSessionTracker());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            return context;
        }

        private static IRenderedComponent<SettingsRoles> RenderPage(BunitContext context, List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, isError) => messages.Add((exception, title, message, isError));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsRoles>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static IElement FindRoleRow(IRenderedComponent<SettingsRoles> page, string roleName)
        {
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td").Any(cell => cell.TextContent.Trim() == roleName));
        }

        private static IElement FindRowButton(IElement row, string text)
        {
            return row.QuerySelectorAll("button").Single(button => button.TextContent.Trim() == text);
        }

        private static SettingsRoles CreateComponent(
            RecordingRoleMiddlewareHandler handler,
            out List<(Exception? Exception, string Title, string Message, bool IsError)> messages,
            out RecordingEventMediator eventMediator)
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> capturedMessages = [];
            eventMediator = new RecordingEventMediator();
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(handler);
            SettingsRoles component = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.User.Name = "role-test-user";
            userConfig.User.Dn = "uid=role-test-user,ou=users,dc=fworch,dc=internal";

            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "SessionTracker", new UiSessionTracker());
            SetMember(component, "apiConnection", new SimulatedApiConnection());
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "EventMediator", eventMediator);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                capturedMessages.Add((exception, title, message, isError));
            }));
            messages = capturedMessages;
            return component;
        }

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                return (T)field.GetValue(instance)!;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = FindPrivateMethod(instance.GetType(), methodName, args);
            Task task = (Task)(method.Invoke(instance, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private static MethodInfo FindPrivateMethod(Type type, string methodName, object?[] args)
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
                         .Where(m => m.Name == methodName))
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != args.Length)
                {
                    continue;
                }

                bool matches = true;
                for (int i = 0; i < parameters.Length; i++)
                {
                    Type parameterType = parameters[i].ParameterType;
                    object? arg = args[i];

                    if (arg == null)
                    {
                        if (parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) == null)
                        {
                            matches = false;
                            break;
                        }

                        continue;
                    }

                    if (!parameterType.IsAssignableFrom(arg.GetType()))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return method;
                }
            }

            throw new MissingMethodException(type.FullName, methodName);
        }

        private sealed class RecordingRoleMiddlewareHandler : HttpMessageHandler
        {
            private readonly string rolesJson;
            public int AddUserCalls { get; private set; }
            public int RemoveUserCalls { get; private set; }
            public HttpStatusCode AddUserStatusCode { get; set; } = HttpStatusCode.OK;
            public string AddUserResponseBody { get; set; } = "true";
            public HttpStatusCode RemoveUserStatusCode { get; set; } = HttpStatusCode.OK;
            public string RemoveUserResponseBody { get; set; } = "true";

            public RecordingRoleMiddlewareHandler(string rolesJson)
            {
                this.rolesJson = rolesJson;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (request.Method == HttpMethod.Get && path.EndsWith("/Role", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, rolesJson));
                }

                if (request.Method == HttpMethod.Post && path.EndsWith("/Role/User", StringComparison.OrdinalIgnoreCase))
                {
                    AddUserCalls++;
                    return Task.FromResult(JsonResponse(AddUserStatusCode, AddUserResponseBody));
                }

                if (request.Method == HttpMethod.Delete && path.EndsWith("/Role/User", StringComparison.OrdinalIgnoreCase))
                {
                    RemoveUserCalls++;
                    return Task.FromResult(JsonResponse(RemoveUserStatusCode, RemoveUserResponseBody));
                }

                throw new InvalidOperationException($"Unexpected middleware call: {request.Method} {path}");
            }

            private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string body)
            {
                return new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
