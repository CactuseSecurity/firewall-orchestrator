using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.WorkflowConfigurationComponentTestSupport;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class EditWorkflowVisibilityGroupsComponentTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];
        private readonly List<bool> displayChanges = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
            displayChanges.Clear();
        }

        [Test]
        public async Task Render_ListsGroupsWithMembersAndLoadsThemOncePerOpening()
        {
            VisibilityGroupApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, out _);

            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);
            popup.Render(parameters => parameters.Add(p => p.Display, true));

            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain("Operators"));
                Assert.That(popup.Markup, Does.Contain("cn=a, cn=b"));
                Assert.That(apiConn.FetchCount, Is.EqualTo(1));
            });

            popup.Render(parameters => parameters.Add(p => p.Display, false));
            Assert.That(popup.FindAll("tbody tr"), Is.Empty);
        }

        [Test]
        public async Task Render_FetchErrorIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new VisibilityGroupApiConn { ThrowOnFetch = true }, out SimulatedUserConfig userConfig);

            RenderPopup(context);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("fetch_data") && message.Error));
        }

        [Test]
        public async Task AddGroup_SavesTheNewGroupWithItsMembers()
        {
            VisibilityGroupApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("add")).Click());
            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain(userConfig.GetText("add_visibility_group")));
                Assert.That(FindButton(popup, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
                Assert.That(popup.Find(".input-group .btn-success").HasAttribute("disabled"), Is.True);
            });

            // a name used by another group cannot be saved
            await popup.InvokeAsync(() => popup.Find(".modal-body .form-group.row input").Change("operators"));
            Assert.That(FindButton(popup, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);

            await popup.InvokeAsync(() => popup.Find(".modal-body .form-group.row input").Change(" Auditors "));
            await popup.InvokeAsync(() => popup.Find(".modal-body textarea").Change(" Read only "));
            await AddMemberThroughEditor(popup, "cn=first");
            await AddMemberThroughEditor(popup, "cn=second");
            await popup.InvokeAsync(() => popup.FindAll(".border-bottom .btn-danger")[0].Click());
            await popup.InvokeAsync(() => popup.Find(".input-group .btn-secondary").Click());
            Assert.That(popup.FindComponent<Stub<SearchUser>>().Instance.Parameters.Get(p => p.Display), Is.True);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Operations, Is.EqualTo(new List<string> { "create", "replace" }));
                Assert.That(apiConn.LastVariablesJson, Does.Contain("cn=second").And.Not.Contain("cn=first"));
                Assert.That(apiConn.FetchCount, Is.EqualTo(2));
                Assert.That(popup.FindAll(".modal-body textarea"), Is.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task EditGroup_UpdatesTheGroupAndRemovesMembers()
        {
            VisibilityGroupApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await ClickRowButton(popup, userConfig.GetText("edit"));
            Assert.That(popup.Markup, Does.Contain(userConfig.GetText("edit_visibility_group")));
            await popup.InvokeAsync(() => popup.FindAll(".border-bottom .btn-danger")[0].Click());
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Operations, Is.EqualTo(new List<string> { "update", "replace" }));
                Assert.That(apiConn.LastVariablesJson, Does.Contain("cn=a"));
            });
        }

        [Test]
        public async Task EditGroup_SaveErrorIsReportedAndCancelClosesTheEditor()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new VisibilityGroupApiConn { ThrowOnSave = true }, out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await ClickRowButton(popup, userConfig.GetText("edit"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());
            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("edit_visibility_group") && message.Error));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("cancel")).Click());
            Assert.That(popup.FindAll(".modal-body textarea"), Is.Empty);
        }

        [Test]
        public async Task Auditor_SeesADisabledSaveButton()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new VisibilityGroupApiConn(), out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await ClickRowButton(popup, userConfig.GetText("edit"));

            Assert.That(FindButton(popup, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task DeleteGroup_DeletesTheConfirmedGroupAndReportsErrors()
        {
            VisibilityGroupApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await ClickRowButton(popup, userConfig.GetText("delete"));
            Assert.That(popup.Markup, Does.Contain($"{userConfig.GetText("delete_visibility_group_message")} Operators?"));
            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer .btn-danger").Click());
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Operations, Is.EqualTo(new List<string> { "delete" }));
                Assert.That(apiConn.FetchCount, Is.EqualTo(2));
            });

            apiConn.ThrowOnDelete = true;
            await ClickRowButton(popup, userConfig.GetText("delete"));
            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer .btn-danger").Click());
            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("delete_visibility_group") && message.Error));
        }

        [Test]
        public async Task Close_OkButtonAndCloseIconHideThePopup()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new VisibilityGroupApiConn(), out SimulatedUserConfig userConfig);
            IRenderedComponent<EditWorkflowVisibilityGroups> popup = RenderPopup(context);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("ok")).Click());
            Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));

            IRenderedComponent<EditWorkflowVisibilityGroups> secondPopup = RenderPopup(context);
            await secondPopup.InvokeAsync(() => secondPopup.Find(".popup-close").Click());
            Assert.That(displayChanges, Is.EqualTo(new List<bool> { false, false }));
        }

        private IRenderedComponent<EditWorkflowVisibilityGroups> RenderPopup(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<EditWorkflowVisibilityGroups>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState)
                .Add(p => p.Display, true)
                .Add(p => p.DisplayChanged, (bool display) => displayChanges.Add(display)));
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConn, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the member search has tests of its own
            context.ComponentFactories.AddStub<SearchUser>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindButton(IRenderedComponent<EditWorkflowVisibilityGroups> popup, string text)
        {
            return popup.FindAll("button").Single(button => button.TextContent.Trim() == text);
        }

        private static async Task ClickRowButton(IRenderedComponent<EditWorkflowVisibilityGroups> popup, string text)
        {
            await popup.InvokeAsync(() => popup.Find("tbody tr").QuerySelectorAll("button").Single(button => button.TextContent.Trim() == text).Click());
        }

        private static async Task AddMemberThroughEditor(IRenderedComponent<EditWorkflowVisibilityGroups> popup, string memberDn)
        {
            await popup.InvokeAsync(() => popup.Find(".input-group input").Change(memberDn));
            await popup.InvokeAsync(() => popup.Find(".input-group .btn-success").Click());
        }

        /// <summary>
        /// API connection holding one visibility group and recording the write operations.
        /// </summary>
        private sealed class VisibilityGroupApiConn : SimulatedApiConnection
        {
            public int FetchCount { get; private set; }
            public List<string> Operations { get; } = [];
            public string LastVariablesJson { get; private set; } = "";
            public bool ThrowOnFetch { get; init; }
            public bool ThrowOnSave { get; init; }
            public bool ThrowOnDelete { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getWorkflowVisibilityGroups)
                {
                    FetchCount++;
                    if (ThrowOnFetch)
                    {
                        throw new InvalidOperationException("fetch failed");
                    }
                    return Task.FromResult((QueryResponseType)(object)new List<WorkflowVisibilityGroup> { GroupWithMembers(1, "Operators", "cn=a", "cn=b") });
                }
                string operation = query == RequestQueries.createWorkflowVisibilityGroup ? "create"
                    : query == RequestQueries.updateWorkflowVisibilityGroup ? "update"
                    : query == RequestQueries.replaceWorkflowVisibilityGroupMembers ? "replace"
                    : query == RequestQueries.deleteWorkflowVisibilityGroup ? "delete"
                    : throw new NotImplementedException($"Unhandled query {query}");
                if ((ThrowOnSave && operation is "create" or "update") || (ThrowOnDelete && operation == "delete"))
                {
                    throw new InvalidOperationException($"{operation} failed");
                }
                Operations.Add(operation);
                LastVariablesJson = Newtonsoft.Json.JsonConvert.SerializeObject(variables);
                object result = operation == "replace" ? new object() : new ReturnId { NewId = 9 };
                return Task.FromResult((QueryResponseType)result);
            }

            private static WorkflowVisibilityGroup GroupWithMembers(int id, string name, params string[] dns) => new()
            {
                Id = id,
                Name = name,
                Description = "Group description",
                Members = dns.Select(dn => new WorkflowVisibilityGroupMember { VisibilityGroupId = id, MemberDn = dn }).ToList()
            };
        }

        private static readonly string[] kSingleMemberDns = ["cn=a"];
        private static readonly string[] kNormalizedMemberDns = ["CN=User,DC=example", "CN=Second,DC=example", "CN=NestedGroup,DC=example"];

        [TestCase(null, null)]
        [TestCase("", null)]
        [TestCase("   ", null)]
        [TestCase("  Description  ", "Description")]
        public void NormalizeOptional_TrimsOrReturnsNull(string? input, string? expected)
        {
            Assert.That(InvokeStatic("NormalizeOptional", input), Is.EqualTo(expected));
        }

        [Test]
        public void Clone_CopiesMembersWithoutSharingMutableCollections()
        {
            WorkflowVisibilityGroup source = new()
            {
                Id = 7,
                Name = "Operators",
                Description = "Original",
                Members = [new() { VisibilityGroupId = 7, MemberDn = "cn=a" }]
            };

            WorkflowVisibilityGroup clone = (WorkflowVisibilityGroup)InvokeStatic("Clone", source)!;
            clone.Name = "Changed";
            clone.Members[0].MemberDn = "cn=b";
            clone.Members.Add(new() { MemberDn = "cn=c" });

            Assert.Multiple(() =>
            {
                Assert.That(clone.Id, Is.EqualTo(7));
                Assert.That(clone.Description, Is.EqualTo("Original"));
                Assert.That(source.Name, Is.EqualTo("Operators"));
                Assert.That(source.Members.Select(member => member.MemberDn), Is.EqualTo(kSingleMemberDns));
            });
        }

        [Test]
        public async Task MemberInputs_NormalizeAndDeduplicateUsersAndNestedGroups()
        {
            EditWorkflowVisibilityGroups component = new();

            Invoke(component, "AddMemberDn", " CN=User,DC=example ");
            Invoke(component, "AddMemberDn", "cn=user,dc=example");
            await InvokeAsync(component, "AddUserMember", new UiUser { Dn = "CN=Second,DC=example" });
            await InvokeAsync(component, "AddGroupMember", "CN=NestedGroup,DC=example");
            Invoke(component, "AddMemberDn", "   ");

            WorkflowVisibilityGroup group = GetField<WorkflowVisibilityGroup>(component, "editGroup");
            Assert.That(group.Members.Select(member => member.MemberDn), Is.EqualTo(kNormalizedMemberDns));
        }

        [Test]
        public void AddMember_UsesManualInputAndClearsIt()
        {
            EditWorkflowVisibilityGroups component = new();
            SetField(component, "newMemberDn", " cn=manual ");

            Invoke(component, "AddMember");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<WorkflowVisibilityGroup>(component, "editGroup").Members[0].MemberDn, Is.EqualTo("cn=manual"));
                Assert.That(GetField<string>(component, "newMemberDn"), Is.Empty);
            });
        }

        [Test]
        public void CanSave_RequiresNameAndRejectsOtherGroupNameCaseInsensitively()
        {
            EditWorkflowVisibilityGroups component = new();
            SetField(component, "groups", new List<WorkflowVisibilityGroup>
            {
                new() { Id = 1, Name = "Existing" },
                new() { Id = 2, Name = "Current" }
            });
            WorkflowVisibilityGroup edit = new() { Id = 2, Name = "   " };
            SetField(component, "editGroup", edit);
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.False);

            edit.Name = " existing ";
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.False);

            edit.Name = " current ";
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.True);

            edit.Name = "Unique";
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.True);
        }

        [Test]
        public void AddAndEditGroup_InitializeIndependentEditorState()
        {
            EditWorkflowVisibilityGroups component = new();
            Invoke(component, "AddGroup");
            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "EditMode"), Is.True);
                Assert.That(GetField<WorkflowVisibilityGroup>(component, "editGroup").Id, Is.Zero);
            });

            WorkflowVisibilityGroup source = new() { Id = 4, Name = "Source", Members = [new() { MemberDn = "cn=a" }] };
            Invoke(component, "EditGroup", source);
            GetField<WorkflowVisibilityGroup>(component, "editGroup").Members.Clear();

            Assert.Multiple(() =>
            {
                Assert.That(source.Members, Has.Count.EqualTo(1));
                Assert.That(GetField<WorkflowVisibilityGroup>(component, "originalGroup").Members, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void CloseEditor_ResetsTransientEditorState()
        {
            EditWorkflowVisibilityGroups component = new();
            SetField(component, "EditMode", true);
            SetField(component, "SearchMemberMode", true);
            SetField(component, "newMemberDn", "pending");

            Invoke(component, "CloseEditor");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "EditMode"), Is.False);
                Assert.That(GetField<bool>(component, "SearchMemberMode"), Is.False);
                Assert.That(GetField<string>(component, "newMemberDn"), Is.Empty);
            });
        }

        [Test]
        public async Task SaveMembers_SendsOnlyCaseInsensitiveSetDifferences()
        {
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.replaceWorkflowVisibilityGroupMembers, new object());
            EditWorkflowVisibilityGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "originalGroup", GroupWithMembers(8, "cn=keep", "cn=remove"));
            SetField(component, "editGroup", GroupWithMembers(8, "CN=KEEP", " cn=add "));

            await InvokeAsync(component, "SaveMembers", 8);

            JObject variables = JObject.FromObject(api.Calls.Single().Variables!);
            Assert.Multiple(() =>
            {
                Assert.That((string?)variables["removedMembers"]?[0]?["member_dn"]?["_eq"], Is.EqualTo("cn=remove"));
                Assert.That((int?)variables["removedMembers"]?[0]?["visibility_group_id"]?["_eq"], Is.EqualTo(8));
                Assert.That((string?)variables["members"]?[0]?["member_dn"], Is.EqualTo("cn=add"));
                Assert.That((int?)variables["members"]?[0]?["visibility_group_id"], Is.EqualTo(8));
            });
        }

        [Test]
        public async Task SaveMembers_DoesNotCallApiWhenSetsAreEqual()
        {
            RecordingWorkflowApiConnection api = new();
            EditWorkflowVisibilityGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetField(component, "originalGroup", GroupWithMembers(3, "cn=a"));
            SetField(component, "editGroup", GroupWithMembers(3, " CN=A "));

            await InvokeAsync(component, "SaveMembers", 3);

            Assert.That(api.Calls, Is.Empty);
        }

        [TestCase(0, "createWorkflowVisibilityGroup", false)]
        [TestCase(12, "updateWorkflowVisibilityGroup", true)]
        public async Task Save_UsesCorrectCreateOrUpdateVariableShape(int groupId, string expectedOperation, bool expectsId)
        {
            RecordingWorkflowApiConnection api = new();
            string mutation = groupId == 0 ? RequestQueries.createWorkflowVisibilityGroup : RequestQueries.updateWorkflowVisibilityGroup;
            api.Respond(mutation, new ReturnId { NewId = 12, UpdatedId = groupId });
            api.Respond(RequestQueries.getWorkflowVisibilityGroups, new List<WorkflowVisibilityGroup>());
            EditWorkflowVisibilityGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "editGroup", new WorkflowVisibilityGroup
            {
                Id = groupId,
                Name = "  Group  ",
                Description = "   "
            });
            SetField(component, "originalGroup", new WorkflowVisibilityGroup { Id = groupId });

            await InvokeAsync(component, "Save");

            (string Query, object? Variables, Type ResponseType) mutationCall = api.Calls.First(call => call.Query == mutation);
            JObject variables = JObject.FromObject(mutationCall.Variables!);
            Assert.Multiple(() =>
            {
                Assert.That(mutationCall.Query, Does.Contain(expectedOperation));
                Assert.That((string?)variables["name"], Is.EqualTo("Group"));
                Assert.That(variables["description"]?.Type, Is.EqualTo(JTokenType.Null));
                Assert.That(variables["isActive"], Is.Null);
                Assert.That(variables["id"] != null, Is.EqualTo(expectsId));
            });
        }

        private static WorkflowVisibilityGroup GroupWithMembers(int id, params string[] dns) => new()
        {
            Id = id,
            Members = dns.Select(dn => new WorkflowVisibilityGroupMember { VisibilityGroupId = id, MemberDn = dn }).ToList()
        };

        private static object? InvokeStatic(string methodName, params object?[] parameters)
        {
            MethodInfo method = typeof(EditWorkflowVisibilityGroups).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(EditWorkflowVisibilityGroups).FullName, methodName);
            return method.Invoke(null, parameters);
        }
    }
}
