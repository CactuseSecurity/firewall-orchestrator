using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Pages.Compliance;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class UiEditPolicyTest
    {
        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(EditPolicy).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance) ??
                throw new MissingMethodException(typeof(EditPolicy).FullName, name);
        }

        private static void SetPrivateField<T>(EditPolicy component, string fieldName, T value)
        {
            FieldInfo? field = typeof(EditPolicy).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(EditPolicy).FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        [Test]
        public async Task Save_AddModeWithEmptyName_DoesNotInsertPolicy()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new TestAuthStateProvider());
            EditPolicyTestApiConn apiConn = new();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            CompliancePolicy policy = new() { Name = "" };
            List<CompliancePolicy> policies = [];

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditPolicy>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.AddMode, true)
                    .Add(p => p.Policy, policy)
                    .Add(p => p.Policies, policies)));
            EditPolicy editPolicy = component.FindComponent<EditPolicy>().Instance;

            Task saveTask = (Task)GetPrivateMethod("Save").Invoke(editPolicy, null)!;
            await saveTask;

            Assert.That(apiConn.AddPolicyCalls, Is.EqualTo(0));
            Assert.That(policies, Is.Empty);
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Save_AddMode_InsertsPolicyAndCriteria()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new TestAuthStateProvider());
            EditPolicyTestApiConn apiConn = new();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(CreateAdminConfig());

            CompliancePolicy policy = new() { Name = "Policy" };
            List<CompliancePolicy> policies = [];
            ComplianceCriterion criterion = new() { Id = 5, Name = "Crit" };

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditPolicy>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.AddMode, true)
                    .Add(p => p.Policy, policy)
                    .Add(p => p.Policies, policies)));
            EditPolicy editPolicy = component.FindComponent<EditPolicy>().Instance;

            SetPrivateField(editPolicy, "CriteriaToAdd", new List<ComplianceCriterion> { criterion });

            string log = await ConsoleOutput.CaptureAsync(() => (Task)GetPrivateMethod("Save").Invoke(editPolicy, null)!);

            Assert.That(log, Does.Contain("Added policy Policy (id=12) with criteria [Crit (id=5)] by User: admin1 (DN: uid=admin1,dc=fworch)"));
            Assert.That(apiConn.AddPolicyCalls, Is.EqualTo(1));
            Assert.That(apiConn.AddCritToPolicyCalls, Is.EqualTo(1));
            Assert.That(policies, Has.Count.EqualTo(1));
            Assert.That(policy.Id, Is.EqualTo(12));
            Assert.That(policy.Criteria, Has.Count.EqualTo(1));
            Assert.That(policy.Criteria[0].Content.Id, Is.EqualTo(criterion.Id));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Save_EditMode_RemovesCriteria()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new TestAuthStateProvider());
            EditPolicyTestApiConn apiConn = new();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(CreateAdminConfig());

            ComplianceCriterion criterion = new() { Id = 7, Name = "Crit" };
            CompliancePolicy policy = new()
            {
                Id = 42,
                Name = "Policy",
                Criteria = [new ComplianceCriterionWrapper { Content = criterion }]
            };

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditPolicy>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.AddMode, false)
                    .Add(p => p.Policy, policy)
                    .Add(p => p.Policies, [policy])));
            EditPolicy editPolicy = component.FindComponent<EditPolicy>().Instance;

            SetPrivateField(editPolicy, "CriteriaToDelete", new List<ComplianceCriterion> { criterion });

            string log = await ConsoleOutput.CaptureAsync(() => (Task)GetPrivateMethod("Save").Invoke(editPolicy, null)!);

            Assert.That(log, Does.Contain("Changed criteria of policy Policy (id=42): added [], removed [Crit (id=7)] by User: admin1 (DN: uid=admin1,dc=fworch)"));
            Assert.That(apiConn.RemoveCritFromPolicyCalls, Is.EqualTo(1));
            Assert.That(policy.Criteria, Is.Empty);
        }

        [Test]
        public async Task SelectableCriteria_ExcludesExistingAndPending()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new TestAuthStateProvider());
            EditPolicyTestApiConn apiConn = new();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            ComplianceCriterion crit1 = new() { Id = 1, Name = "Crit1" };
            ComplianceCriterion crit2 = new() { Id = 2, Name = "Crit2" };
            CompliancePolicy policy = new()
            {
                Criteria = [new ComplianceCriterionWrapper { Content = crit1 }]
            };

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditPolicy>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.Policy, policy)));
            EditPolicy editPolicy = component.FindComponent<EditPolicy>().Instance;

            SetPrivateField(editPolicy, "AllCriteria", new List<ComplianceCriterion> { crit1, crit2 });
            SetPrivateField(editPolicy, "CriteriaToAdd", new List<ComplianceCriterion> { crit2 });

            List<ComplianceCriterion> selectable = (List<ComplianceCriterion>)GetPrivateMethod("SelectableCriteria").Invoke(editPolicy, null)!;

            Assert.That(selectable, Is.Empty);
        }

        [Test]
        public async Task SelectableCriteria_CriterionOfPolicyLoadedSeparately_IsExcludedById()
        {
            EditPolicyTestApiConn api = new()
            {
                Criteria = [new ComplianceCriterion { Id = 1, Name = "Crit1" }, new ComplianceCriterion { Id = 2, Name = "Crit2" }]
            };
            await using BunitContext context = CreateEditorContext(api);
            CompliancePolicy policy = new()
            {
                Id = 3,
                Name = "Policy",
                Criteria = [new ComplianceCriterionWrapper { Content = new ComplianceCriterion { Id = 1, Name = "Crit1" } }]
            };
            EditPolicy editor = RenderEditor(context, policy, addMode: false).Instance;

            List<ComplianceCriterion> selectable = (List<ComplianceCriterion>)GetPrivateMethod("SelectableCriteria").Invoke(editor, null)!;

            List<int> expectedIds = [2];
            Assert.That(selectable.Select(criterion => criterion.Id), Is.EqualTo(expectedIds));
        }

        [Test]
        public async Task AddCrit_CriterionAlreadyInPolicy_IsNotAddedAgain()
        {
            EditPolicyTestApiConn api = new() { Criteria = [new ComplianceCriterion { Id = 1, Name = "Crit1" }] };
            await using BunitContext context = CreateEditorContext(api);
            CompliancePolicy policy = new()
            {
                Id = 3,
                Name = "Policy",
                Criteria = [new ComplianceCriterionWrapper { Content = new ComplianceCriterion { Id = 1, Name = "Crit1" } }]
            };
            IRenderedComponent<EditPolicy> rendered = RenderEditor(context, policy, addMode: false);
            EditPolicy editor = rendered.Instance;

            SetPrivateField(editor, "SelectedCrit", new ComplianceCriterion { Id = 1, Name = "Crit1" });
            GetPrivateMethod("AddCrit").Invoke(editor, null);
            await rendered.InvokeAsync(async () => await (Task)GetPrivateMethod("Save").Invoke(editor, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<ComplianceCriterion>>(editor, "CriteriaToAdd"), Is.Empty);
                Assert.That(api.AddCritToPolicyCalls, Is.Zero);
                Assert.That(policy.Criteria, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Save_SecondClickWhileSaving_AddsCriterionOnlyOnce()
        {
            TaskCompletionSource releaseAdd = new(TaskCreationOptions.RunContinuationsAsynchronously);
            EditPolicyTestApiConn api = new() { AddCritToPolicyGate = releaseAdd.Task };
            await using BunitContext context = CreateEditorContext(api);
            CompliancePolicy policy = new() { Id = 3, Name = "Policy" };
            EditPolicy editor = RenderEditor(context, policy, addMode: false).Instance;
            SetPrivateField(editor, "CriteriaToAdd", new List<ComplianceCriterion> { new() { Id = 1, Name = "Crit1" } });

            Task firstSave = (Task)GetPrivateMethod("Save").Invoke(editor, null)!;
            bool lockedWhileSaving = GetPrivateField<bool>(editor, "workInProgress");
            Task secondSave = (Task)GetPrivateMethod("Save").Invoke(editor, null)!;
            await secondSave;
            int callsBeforeRelease = api.AddCritToPolicyCalls;
            releaseAdd.SetResult();
            await firstSave;

            Assert.Multiple(() =>
            {
                Assert.That(lockedWhileSaving, Is.True);
                Assert.That(callsBeforeRelease, Is.EqualTo(1));
                Assert.That(api.AddCritToPolicyCalls, Is.EqualTo(1));
                Assert.That(policy.Criteria, Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(editor, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task CriteriaLoadFailureLeavesEditorAvailable()
        {
            EditPolicyTestApiConn api = new() { ThrowOnGetCriteria = true };
            await using BunitContext context = CreateEditorContext(api);
            IRenderedComponent<EditPolicy> rendered = RenderEditor(context, new CompliancePolicy { Name = "Draft" }, addMode: true);

            Assert.That(api.GetCriteriaCalls, Is.EqualTo(1));
            Assert.That(rendered.FindAll("input[name='txtbPolicyName']"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AddingCriterionResetsSelectionAndPendingListsOnReopen()
        {
            ComplianceCriterion criterion = new() { Id = 5, Name = "Criterion" };
            EditPolicyTestApiConn api = new() { Criteria = [criterion] };
            await using BunitContext context = CreateEditorContext(api);
            IRenderedComponent<EditPolicy> rendered = RenderEditor(context, new CompliancePolicy { Name = "Draft" }, addMode: true);
            EditPolicy editor = rendered.Instance;

            SetPrivateField(editor, "SelectedCrit", criterion);
            GetPrivateMethod("AddCrit").Invoke(editor, null);
            List<ComplianceCriterion> pending = GetPrivateField<List<ComplianceCriterion>>(editor, "CriteriaToAdd");
            Assert.That(pending, Is.EqualTo(new[] { criterion }));
            GetPrivateMethod("AddCrit").Invoke(editor, null);
            Assert.That(pending, Has.Count.EqualTo(1));

            RenderedComponentRenderExtensions.Render(rendered, _ => { });
            Assert.That(GetPrivateField<List<ComplianceCriterion>>(editor, "CriteriaToAdd"), Is.Empty);
            Assert.That(GetPrivateField<ComplianceCriterion>(editor, "SelectedCrit").Id, Is.Zero);
        }

        [Test]
        public async Task SaveFailureKeepsEditorOpen()
        {
            EditPolicyTestApiConn api = new() { ThrowOnAddPolicy = true };
            await using BunitContext context = CreateEditorContext(api);
            IRenderedComponent<EditPolicy> rendered = RenderEditor(context, new CompliancePolicy { Name = "Draft" }, addMode: true);

            await rendered.InvokeAsync(async () => await (Task)GetPrivateMethod("Save").Invoke(rendered.Instance, null)!);

            Assert.That(api.AddPolicyCalls, Is.EqualTo(1));
            Assert.That(rendered.Instance.Display, Is.True);
        }

        [TestCase(true, "Added policy Draft (id=12) with criteria [First (id=5)]")]
        [TestCase(false, "Changed criteria of policy Draft (id=42): added [First (id=5)], removed []")]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task SaveFailureAuditsTheCriteriaStoredBefore(bool addMode, string expectedEntry)
        {
            EditPolicyTestApiConn api = new() { FailingAddCritToPolicyCall = 2 };
            await using BunitContext context = CreateEditorContext(api);
            IRenderedComponent<EditPolicy> rendered = RenderEditor(context, new CompliancePolicy { Id = 42, Name = "Draft" }, addMode);
            SetPrivateField(rendered.Instance, "CriteriaToAdd", new List<ComplianceCriterion> { new() { Id = 5, Name = "First" }, new() { Id = 6, Name = "Second" } });

            string log = await ConsoleOutput.CaptureAsync(() => rendered.InvokeAsync(async () => await (Task)GetPrivateMethod("Save").Invoke(rendered.Instance, null)!));

            Assert.That(log, Does.Contain(expectedEntry));
        }

        private static T GetPrivateField<T>(EditPolicy component, string name) =>
            (T)typeof(EditPolicy).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(component)!;

        private static SimulatedUserConfig CreateAdminConfig()
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            return userConfig;
        }

        private static BunitContext CreateEditorContext(EditPolicyTestApiConn api)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(api);
            context.Services.AddSingleton<DomEventService>();
            SimulatedUserConfig config = new();
            config.User.Roles = [Roles.Admin];
            context.Services.AddSingleton<UserConfig>(config);
            return context;
        }

        private static IRenderedComponent<EditPolicy> RenderEditor(BunitContext context, CompliancePolicy policy, bool addMode)
        {
            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditPolicy>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.AddMode, addMode)
                    .Add(p => p.Policy, policy)));
            return wrapper.FindComponent<EditPolicy>();
        }
    }

    internal sealed class EditPolicyTestApiConn : SimulatedApiConnection
    {
        public int AddPolicyCalls { get; private set; }
        public int AddCritToPolicyCalls { get; private set; }
        public int RemoveCritFromPolicyCalls { get; private set; }
        public int GetCriteriaCalls { get; private set; }
        public List<ComplianceCriterion> Criteria { get; set; } = [];
        public bool ThrowOnGetCriteria { get; set; }
        public bool ThrowOnAddPolicy { get; set; }
        public int FailingAddCritToPolicyCall { get; set; }
        public Task? AddCritToPolicyGate { get; set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            Type responseType = typeof(QueryResponseType);
            if (responseType == typeof(List<ComplianceCriterion>) && query == ComplianceQueries.getCriteria)
            {
                GetCriteriaCalls++;
                if (ThrowOnGetCriteria)
                {
                    throw new InvalidOperationException("Criteria unavailable");
                }
                return Task.FromResult((QueryResponseType)(object)Criteria);
            }

            if (responseType == typeof(ReturnIdWrapper))
            {
                if (query == ComplianceQueries.addPolicy)
                {
                    AddPolicyCalls++;
                    if (ThrowOnAddPolicy)
                    {
                        throw new InvalidOperationException("Policy creation failed");
                    }
                    ReturnIdWrapper wrapper = new() { ReturnIds = [new ReturnId { InsertedId = 12 }] };
                    return Task.FromResult((QueryResponseType)(object)wrapper);
                }
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId()] });
            }

            if (responseType == typeof(ReturnId))
            {
                if (query == ComplianceQueries.addCritToPolicy)
                {
                    AddCritToPolicyCalls++;
                    if (AddCritToPolicyCalls == FailingAddCritToPolicyCall)
                    {
                        throw new InvalidOperationException("Adding the criterion failed");
                    }
                    if (AddCritToPolicyGate != null)
                    {
                        return AddCritToPolicyGate.ContinueWith(_ => (QueryResponseType)(object)new ReturnId(), TaskScheduler.Default);
                    }
                }
                else if (query == ComplianceQueries.removeCritFromPolicy)
                {
                    RemoveCritFromPolicyCalls++;
                }
                return Task.FromResult((QueryResponseType)(object)new ReturnId());
            }

            throw new NotImplementedException();
        }
    }

    internal sealed class TestAuthStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            return Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal()));
        }
    }

}
