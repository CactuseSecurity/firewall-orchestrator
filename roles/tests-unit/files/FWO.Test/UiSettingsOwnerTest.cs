using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Net;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsOwnerTest
    {
        private const string kUserDn = "CN=Max Mustermann,OU=Users,DC=example,DC=com";
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(SettingsOwner).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(SettingsOwner).FullName, name);
        }

        private static MethodInfo GetPrivateStaticMethod(string name)
        {
            return typeof(SettingsOwner).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(SettingsOwner).FullName, name);
        }

        private static void SetPrivateField<T>(SettingsOwner component, string fieldName, T value)
        {
            FieldInfo? field = typeof(SettingsOwner).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsOwner).FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        private static T GetPrivateField<T>(SettingsOwner component, string fieldName)
        {
            FieldInfo? field = typeof(SettingsOwner).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsOwner).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static T GetPrivateProperty<T>(SettingsOwner component, string propertyName)
        {
            PropertyInfo? property = typeof(SettingsOwner).GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(SettingsOwner).FullName, propertyName);
            }
            return (T)property.GetValue(component)!;
        }

        private static void SetInjectedUserConfig(SettingsOwner component, EditOwnerTestUserConfig userConfig)
        {
            PropertyInfo? prop = typeof(SettingsOwner).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.PropertyType == typeof(FWO.Config.Api.UserConfig)
                    && (p.Name.Equals("userConfig", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Equals("UserConfig", StringComparison.OrdinalIgnoreCase)));
            if (prop != null)
            {
                prop.SetValue(component, userConfig);
                return;
            }

            FieldInfo? field = typeof(SettingsOwner).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(f => f.FieldType == typeof(FWO.Config.Api.UserConfig));
            if (field != null)
            {
                field.SetValue(component, userConfig);
                return;
            }

            throw new MissingFieldException(typeof(SettingsOwner).FullName, "userConfig/UserConfig");
        }

        [Test]
        public void AnalyseSampleOwners_ShowsCleanup_WhenDemoOwnersExist()
        {
            SettingsOwner component = new();
            SetPrivateField(component, "Owners", new List<FwoOwner>
            {
                new() { Id = 1, Name = $"App{GlobalConst.k_demo}" },
                new() { Id = 2, Name = "RegularApp" }
            });

            GetPrivateMethod("AnalyseSampleOwners").Invoke(component, null);

            Assert.That(GetPrivateField<bool>(component, "ShowCleanupButton"), Is.True);
            Assert.That(GetPrivateField<List<FwoOwner>>(component, "SampleOwners"), Has.Count.EqualTo(1));
        }

        [Test]
        public void AnalyseSampleOwners_HidesCleanup_WhenNoDemoOwnersExist()
        {
            SettingsOwner component = new();
            SetPrivateField(component, "Owners", new List<FwoOwner>
            {
                new() { Id = 1, Name = "RegularApp1" },
                new() { Id = 2, Name = "RegularApp2" }
            });

            GetPrivateMethod("AnalyseSampleOwners").Invoke(component, null);

            Assert.That(GetPrivateField<bool>(component, "ShowCleanupButton"), Is.False);
            Assert.That(GetPrivateField<List<FwoOwner>>(component, "SampleOwners"), Is.Empty);
        }

        [Test]
        public void OpenOwnerMapping_SetsOwnerMappingMode()
        {
            SettingsOwner component = new();

            GetPrivateMethod("OpenOwnerMapping").Invoke(component, null);

            Assert.That(GetPrivateField<bool>(component, "OwnerMappingMode"), Is.True);
        }

        [Test]
        public void RequestDeleteOwner_SetsCurrentOwnerAndDeleteMode()
        {
            SettingsOwner component = new();
            FwoOwner owner = new() { Id = 77, Name = "OwnerX" };

            GetPrivateMethod("RequestDeleteOwner").Invoke(component, [owner]);

            Assert.That(GetPrivateField<bool>(component, "DeleteOwnerMode"), Is.True);
            Assert.That(GetPrivateField<FwoOwner>(component, "ActOwner").Id, Is.EqualTo(77));
        }

        [Test]
        public async Task HandleOwnerSaved_ResetsEditFlags_AndReanalysesSamples()
        {
            SettingsOwner component = new();
            SetPrivateField(component, "Owners", new List<FwoOwner>
            {
                new() { Id = 1, Name = $"Demo{GlobalConst.k_demo}" }
            });
            SetPrivateField(component, "EditOwnerMode", true);
            SetPrivateField(component, "Readonly", true);
            SetPrivateField(component, "OwnerSearchTerm", "demo");

            Task task = (Task)GetPrivateMethod("HandleOwnerSaved").Invoke(component, null)!;
            await task;

            Assert.That(GetPrivateField<bool>(component, "EditOwnerMode"), Is.False);
            Assert.That(GetPrivateField<bool>(component, "Readonly"), Is.False);
            Assert.That(GetPrivateField<bool>(component, "ShowCleanupButton"), Is.True);
            Assert.That(GetPrivateField<string>(component, "OwnerSearchTerm"), Is.Empty);
        }

        [Test]
        public async Task CancelOwnerEdit_ResetsEditFlags()
        {
            SettingsOwner component = new();
            SetPrivateField(component, "EditOwnerMode", true);
            SetPrivateField(component, "Readonly", true);

            Task task = (Task)GetPrivateMethod("CancelOwnerEdit").Invoke(component, null)!;
            await task;

            Assert.That(GetPrivateField<bool>(component, "EditOwnerMode"), Is.False);
            Assert.That(GetPrivateField<bool>(component, "Readonly"), Is.False);
        }

        [Test]
        public void RequestRemoveSampleData_EnablesCleanupModeAndMessage()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            GetPrivateMethod("RequestRemoveSampleData").Invoke(component, null);

            Assert.That(GetPrivateField<bool>(component, "CleanupMode"), Is.True);
            Assert.That(GetPrivateField<string>(component, "CleanupMessage"), Is.EqualTo("U5218"));
        }

        [Test]
        public void FormatOwnerResponsibles_FormatsAndJoinsValues()
        {
            string dnUser = "CN=Max Mustermann,OU=Users,DC=example,DC=com";
            string dnGroup = "CN=NetOps,OU=Groups,DC=example,DC=com";
            string dnRaw = "invalid-dn";

            string formatted = (string)GetPrivateStaticMethod("FormatOwnerResponsibles").Invoke(null, [new List<string> { dnUser, dnGroup, dnRaw }])!;

            Assert.That(formatted, Does.Contain("Max Mustermann"));
            Assert.That(formatted, Does.Contain("NetOps"));
            Assert.That(formatted, Does.Contain("invalid-dn"));
            Assert.That(formatted, Does.Contain(","));
        }

        [Test]
        public void FormatOwnerResponsibles_ShowsFullNameWhenCnContainsEscapedComma()
        {
            string dnUser = @"CN=Mustermann\, Max,OU=Users,DC=example,DC=com";

            string formatted = (string)GetPrivateStaticMethod("FormatOwnerResponsibles").Invoke(null, [new List<string> { dnUser }])!;

            Assert.That(formatted, Is.EqualTo("Mustermann, Max"));
        }

        [Test]
        public void OrderActiveResponsibleTypes_FiltersInactiveAndSorts()
        {
            List<OwnerResponsibleType> input =
            [
                new() { Id = 10, Name = "Zulu", SortOrder = 2, Active = true },
                new() { Id = 20, Name = "Alpha", SortOrder = 2, Active = true },
                new() { Id = 30, Name = "Inactive", SortOrder = 1, Active = false },
                new() { Id = 40, Name = "Beta", SortOrder = 1, Active = true }
            ];

            SettingsOwner component = new();
            List<OwnerResponsibleType> result = (List<OwnerResponsibleType>)GetPrivateMethod("OrderActiveResponsibleTypes")
                .Invoke(component, [input])!;

            Assert.That(result.Select(type => type.Id).ToList(), Is.EqualTo(new List<int> { 40, 20, 10 }));
            Assert.That(result.All(type => type.Active), Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsTrue_WhenOwnerNameMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerSearchTerm", "finance");
            FwoOwner owner = new() { Id = 1, Name = "Finance App" };

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsTrue_WhenResponsibleMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerResponsibleTypes", new List<OwnerResponsibleType>
            {
                new() { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "Main", Active = true }
            });
            SetPrivateField(component, "OwnerSearchTerm", "max mustermann");
            FwoOwner owner = new() { Id = 2, Name = "Payments" };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, "CN=Max Mustermann,OU=Users,DC=example,DC=com");

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsTrue_WhenTenantMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant> { new() { Id = 7, Name = "Shared Services" } });
            SetPrivateField(component, "OwnerSearchTerm", "shared");
            FwoOwner owner = new() { Id = 3, Name = "Payments", TenantId = 7 };

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsTrue_WhenLifeCycleStateMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { new() { Id = 5, Name = "Manual", ActiveState = true } });
            SetPrivateField(component, "OwnerSearchTerm", "manual");
            FwoOwner owner = new() { Id = 4, Name = "Payments", OwnerLifeCycleStateId = 5 };

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsTrue_WhenImportSourceMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerSearchTerm", "manual");
            FwoOwner owner = new() { Id = 5, Name = "Payments", ImportSource = "manual" };

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.True);
        }

        [Test]
        public void MatchesOwnerSearch_IgnoresResponsiblesOfInactiveTypes()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerResponsibleTypes", new List<OwnerResponsibleType>
            {
                new() { Id = 1, Name = "Main", Active = true },
                new() { Id = 2, Name = "Legacy", Active = true }
            });
            SetPrivateField(component, "OwnerSearchTerm", "hidden");
            FwoOwner owner = new() { Id = 6, Name = "Payments" };
            owner.AddOwnerResponsible(3, "CN=Hidden User,OU=Users,DC=example,DC=com");

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.False);
        }

        [Test]
        public void FilteredOwners_ReturnsAllOwners_WhenSearchIsEmpty()
        {
            SettingsOwner component = new();
            List<FwoOwner> owners =
            [
                new() { Id = 1, Name = "Finance" },
                new() { Id = 2, Name = "Payments" }
            ];
            SetPrivateField(component, "Owners", owners);
            SetPrivateField(component, "OwnerSearchTerm", "");

            IEnumerable<FwoOwner> filteredOwners = GetPrivateProperty<IEnumerable<FwoOwner>>(component, "FilteredOwners");

            Assert.That(filteredOwners.Select(owner => owner.Id).ToList(), Is.EqualTo(new List<int> { 1, 2 }));
        }

        [Test]
        public void FilteredOwners_ReturnsMatchingOwners_WhenSearchIsSet()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState>());
            SetPrivateField(component, "OwnerResponsibleTypes", new List<OwnerResponsibleType>());
            List<FwoOwner> owners =
            [
                new() { Id = 1, Name = "Finance" },
                new() { Id = 2, Name = "Payments", ImportSource = "manual" }
            ];
            SetPrivateField(component, "Owners", owners);
            SetPrivateField(component, "OwnerSearchTerm", "manual");

            IEnumerable<FwoOwner> filteredOwners = GetPrivateProperty<IEnumerable<FwoOwner>>(component, "FilteredOwners");

            Assert.That(filteredOwners.Select(owner => owner.Id).ToList(), Is.EqualTo(new List<int> { 2 }));
        }

        [Test]
        public void GetOwnerLifeCycleStateDisplay_ReturnsInactiveSuffix_WhenStateIsInactive()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState>
            {
                new() { Id = 8, Name = "Archived", ActiveState = false }
            });
            FwoOwner owner = new() { Id = 7, Name = "Legacy", OwnerLifeCycleStateId = 8 };

            string display = (string)GetPrivateMethod("GetOwnerLifeCycleStateDisplay").Invoke(component, [owner])!;

            Assert.That(display, Is.EqualTo("Archived (Inactive)"));
        }

        [Test]
        public void GetOwnerLifeCycleStateDisplay_ReturnsEmpty_WhenStateIsMissing()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState>());
            FwoOwner owner = new() { Id = 8, Name = "Legacy", OwnerLifeCycleStateId = 99 };

            string display = (string)GetPrivateMethod("GetOwnerLifeCycleStateDisplay").Invoke(component, [owner])!;

            Assert.That(display, Is.Empty);
        }

        [Test]
        public void MatchesOwnerSearch_ReturnsFalse_WhenNoFieldMatches()
        {
            SettingsOwner component = new();
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "Tenants", new List<Tenant>());
            SetPrivateField(component, "OwnerSearchTerm", "security");
            FwoOwner owner = new() { Id = 4, Name = "Payments", ExtAppId = "APP-3" };

            bool result = (bool)GetPrivateMethod("MatchesOwnerSearch").Invoke(component, [owner])!;

            Assert.That(result, Is.False);
        }
        [Test]
        public async Task Render_ShowsOwnersWithLifeCycleResponsiblesAndTenant()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            TenantMiddlewareHandler middleware = new() { Tenants = [new TenantGetReturnParameters { Id = 7, Name = "Shared Services" }] };
            await using BunitContext context = CreatePageContext(apiConn, middleware, Roles.Admin, out EditOwnerTestUserConfig userConfig);

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Payments")));
            Assert.Multiple(() =>
            {
                Assert.That(page.Markup, Does.Contain("Production"));
                Assert.That(page.Markup, Does.Contain("Max Mustermann"));
                Assert.That(page.Markup, Does.Contain("Shared Services"));
                Assert.That(page.Markup, Does.Contain("Main"));
                Assert.That(page.Markup, Does.Not.Contain("Legacy"));
                Assert.That(FindButtons(page, userConfig.GetText("add_owner")), Has.Count.EqualTo(1));
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1));
                Assert.That(FindButtons(page, userConfig.GetText("details")), Has.Count.EqualTo(3));
                Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(3));
                // the super-owner cannot be deleted
                Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2));
                Assert.That(FindButtons(page, userConfig.GetText("delete")).All(button => !button.HasAttribute("disabled")), Is.True);
                Assert.That(GetPrivateField<List<Tenant>>(page.Instance, "Tenants").Single().Name, Is.EqualTo("Shared Services"));
            });
        }

        [Test]
        public async Task Render_ShowsLoadingUntilOwnersAreFetched()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            apiConn.PendingFetch = new TaskCompletionSource<bool>();
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out _);

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Has.Count.EqualTo(1));
            await page.InvokeAsync(() => apiConn.PendingFetch.SetResult(true));
            page.WaitForAssertion(() => Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Is.Empty));
        }

        [Test]
        public async Task Render_TenantFetchFailureIsReported()
        {
            TenantMiddlewareHandler middleware = new() { GetStatus = HttpStatusCode.InternalServerError };
            await using BunitContext context = CreatePageContext(CreateApiConn(), middleware, Roles.Admin, out EditOwnerTestUserConfig userConfig);

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Payments")));
            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<Tenant>>(page.Instance, "Tenants"), Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("get_tenant_data") && message.Message == userConfig.GetText("E5284")));
            });
        }

        [Test]
        public async Task Render_OwnerFetchErrorIsReported()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            apiConn.ThrowOnQuery = OwnerQueries.getOwners;
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("owner_mapping")), Has.Count.EqualTo(1)));
            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("fetch_data")));
        }

        [Test]
        public async Task Render_AuditorSeesDisabledDeleteButtons()
        {
            await using BunitContext context = CreatePageContext(CreateApiConn(), new TenantMiddlewareHandler(), Roles.Auditor, out EditOwnerTestUserConfig userConfig);

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2)));
            Assert.That(FindButtons(page, userConfig.GetText("delete")).All(button => button.HasAttribute("disabled")), Is.True);
        }

        [Test]
        public async Task Render_WithoutManualOwnerAdminOnlyShowsDetails()
        {
            await using BunitContext context = CreatePageContext(CreateApiConn(), new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            userConfig.AllowManualOwnerAdmin = false;

            IRenderedComponent<SettingsOwner> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("details")), Has.Count.EqualTo(3)));
            Assert.Multiple(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("add_owner")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("edit")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("delete")), Is.Empty);
            });
        }

        [Test]
        public async Task SearchInput_FiltersOwners()
        {
            await using BunitContext context = CreatePageContext(CreateApiConn(), new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("details")), Has.Count.EqualTo(3)));

            await page.InvokeAsync(() => page.Find("#searchOwner").Input("payments"));

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("details")), Has.Count.EqualTo(1)));
            Assert.That(page.Markup, Does.Not.Contain($"Sample{GlobalConst.k_demo}"));
        }

        [Test]
        public async Task AddDetailsAndEditButtons_OpenOwnerEditor()
        {
            await using BunitContext context = CreatePageContext(CreateApiConn(), new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("details")), Has.Count.EqualTo(3)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_owner")).Single().Click());
            IRenderedComponent<Stub<EditOwner>> editor = page.FindComponent<Stub<EditOwner>>();
            Assert.Multiple(() =>
            {
                Assert.That(editor.Instance.Parameters.Get(x => x.Display), Is.True);
                Assert.That(editor.Instance.Parameters.Get(x => x.Readonly), Is.False);
                Assert.That(editor.Instance.Parameters.Get(x => x.ActOwner).IsNew, Is.True);
                Assert.That(editor.Instance.Parameters.Get(x => x.ActOwner).OwnerResponsibles, Is.Not.Null);
            });
            await page.InvokeAsync(() => editor.Instance.Parameters.Get(x => x.OnCancel).InvokeAsync());
            Assert.That(GetPrivateField<bool>(page.Instance, "EditOwnerMode"), Is.False);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("details"))[1].Click());
            editor = page.FindComponent<Stub<EditOwner>>();
            Assert.Multiple(() =>
            {
                Assert.That(editor.Instance.Parameters.Get(x => x.Readonly), Is.True);
                Assert.That(editor.Instance.Parameters.Get(x => x.ActOwner).Name, Is.EqualTo("Payments"));
            });
            await page.InvokeAsync(() => editor.Instance.Parameters.Get(x => x.OnCancel).InvokeAsync());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[1].Click());
            editor = page.FindComponent<Stub<EditOwner>>();
            Assert.Multiple(() =>
            {
                Assert.That(editor.Instance.Parameters.Get(x => x.Display), Is.True);
                Assert.That(editor.Instance.Parameters.Get(x => x.Readonly), Is.False);
                Assert.That(editor.Instance.Parameters.Get(x => x.ActOwner).Name, Is.EqualTo("Payments"));
            });
            await page.InvokeAsync(() => editor.Instance.Parameters.Get(x => x.OnSaved).InvokeAsync());
            Assert.That(GetPrivateField<bool>(page.Instance, "EditOwnerMode"), Is.False);
        }

        [Test]
        public async Task OwnerMappingButton_OpensOwnerMapping()
        {
            await using BunitContext context = CreatePageContext(CreateApiConn(), new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("owner_mapping")), Has.Count.EqualTo(1)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("owner_mapping")).Single().Click());

            Assert.That(page.FindComponent<Stub<OwnerMapping>>().Instance.Parameters.Get(x => x.Display), Is.True);
        }

        [Test]
        public async Task DeleteButton_ConfirmDeletesOwner()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete"))[0].Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5217") + "Payments?")));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "DeleteOwnerMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeletedOwnerIds, Is.EqualTo(new List<int> { 2 }));
                Assert.That(GetPrivateField<List<FwoOwner>>(page.Instance, "Owners").Any(owner => owner.Name == "Payments"), Is.False);
            });
        }

        [Test]
        public async Task DeleteOwner_ApiErrorIsReported()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            apiConn.ThrowOnQuery = OwnerQueries.deleteOwner;
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete"))[0].Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<FwoOwner>>(page.Instance, "Owners"), Has.Count.EqualTo(3));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("delete_owner")));
            });
        }

        /// <summary>The settings reference the default owner by ID without a foreign key, so the page has to protect it.</summary>
        [Test]
        public async Task DeleteOwner_KeepsTheDefaultOwnerOfADeviceType()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            apiConn.DeviceTypesByDefaultOwner[2] = ["Skyhigh Web Gateway 12ff"];
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete"))[0].Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeletedOwnerIds, Is.Empty);
                Assert.That(GetPrivateField<List<FwoOwner>>(page.Instance, "Owners"), Has.Count.EqualTo(3));
                Assert.That(GetPrivateField<bool>(page.Instance, "DeleteOwnerMode"), Is.False);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(message => message.Error
                    && message.Message == $"{userConfig.GetText("E5135")} (Payments: Skyhigh Web Gateway 12ff)"));
            });
        }

        /// <summary>An ordinary owner can be the default owner of the firewall rules; the super-owner stays protected as fallback.</summary>
        [Test]
        public async Task DeleteOwner_KeepsTheDefaultOwnerOfFirewallRules()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2)));
            // selected in the recertification settings after the page was loaded
            apiConn.Owners.ForEach(owner => owner.IsDefault = owner.Name == "Payments");
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete"))[0].Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeletedOwnerIds, Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(2));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(message => message.Error
                    && message.Message == $"{userConfig.GetText("E5136")} (Payments)"));
            });
        }

        [Test]
        public async Task RemoveSampleData_KeepsOfferingTheCleanupForAProtectedOwner()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            apiConn.DeviceTypesByDefaultOwner[3] = ["Skyhigh Web Gateway 12ff"];
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeletedOwnerIds, Is.Empty);
                Assert.That(GetPrivateField<bool>(page.Instance, "CleanupMode"), Is.False);
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task RemoveSampleDataButton_ConfirmDeletesSampleOwners()
        {
            SettingsOwnerTestApiConn apiConn = CreateApiConn();
            await using BunitContext context = CreatePageContext(apiConn, new TenantMiddlewareHandler(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsOwner> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5218"))));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Is.Empty));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeletedOwnerIds, Is.EqualTo(new List<int> { 3 }));
                Assert.That(GetPrivateField<bool>(page.Instance, "CleanupMode"), Is.False);
                Assert.That(GetPrivateField<List<FwoOwner>>(page.Instance, "Owners").Select(owner => owner.Id).ToList(), Is.EqualTo(new List<int> { FwoOwner.kSuperOwnerId, 2 }));
            });
        }

        [Test]
        public void GetTenantName_ReturnsEmptyForOwnerWithoutOrWithUnknownTenant()
        {
            SettingsOwner component = new();
            SetPrivateField(component, "Tenants", new List<Tenant> { new() { Id = 7, Name = "Shared Services" } });

            string withoutTenant = (string)GetPrivateMethod("GetTenantName").Invoke(component, [new FwoOwner { TenantId = null }])!;
            string unknownTenant = (string)GetPrivateMethod("GetTenantName").Invoke(component, [new FwoOwner { TenantId = 99 }])!;

            Assert.Multiple(() =>
            {
                Assert.That(withoutTenant, Is.Empty);
                Assert.That(unknownTenant, Is.Empty);
            });
        }

        private static SettingsOwnerTestApiConn CreateApiConn()
        {
            FwoOwner superOwner = new() { Id = FwoOwner.kSuperOwnerId, Name = "Default", IsDefault = true };
            FwoOwner payments = new() { Id = 2, Name = "Payments", OwnerLifeCycleStateId = 5, TenantId = 7, ExtAppId = "APP-2" };
            payments.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, kUserDn);
            FwoOwner sample = new() { Id = 3, Name = $"Sample{GlobalConst.k_demo}" };
            return new SettingsOwnerTestApiConn
            {
                Owners = [superOwner, payments, sample],
                LifeCycleStates = [new OwnerLifeCycleState { Id = 5, Name = "Production", ActiveState = true }],
                ResponsibleTypes =
                [
                    new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "Main", Active = true, SortOrder = 10 },
                    new OwnerResponsibleType { Id = 99, Name = "Legacy", Active = false, SortOrder = 20 }
                ]
            };
        }

        private IRenderedComponent<SettingsOwner> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsOwner>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreatePageContext(ApiConnection apiConn, TenantMiddlewareHandler middleware, string role, out EditOwnerTestUserConfig userConfig)
        {
            BunitContext context = new();
            // the owner editor and the owner mapping popup have tests of their own
            context.ComponentFactories.AddStub<EditOwner>();
            context.ComponentFactories.AddStub<OwnerMapping>();
            userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [role];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(middleware);
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<IEventMediator>(new RecordingEventMediator());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            return context;
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsOwner> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        /// <summary>
        /// API connection answering the owner, life cycle state and responsible type queries of the owner settings page.
        /// </summary>
        private sealed class SettingsOwnerTestApiConn : SimulatedApiConnection
        {
            public List<FwoOwner> Owners { get; set; } = [];
            public List<OwnerLifeCycleState> LifeCycleStates { get; set; } = [];
            public List<OwnerResponsibleType> ResponsibleTypes { get; set; } = [];
            public List<int> DeletedOwnerIds { get; } = [];

            /// <summary>Names of the device types by the ID of their default owner.</summary>
            public Dictionary<int, List<string>> DeviceTypesByDefaultOwner { get; } = [];
            public string? ThrowOnQuery { get; set; }
            public TaskCompletionSource<bool>? PendingFetch { get; set; }

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ThrowOnQuery)
                {
                    throw new InvalidOperationException($"Simulated failure of {query}");
                }
                if (query == OwnerQueries.getOwners && PendingFetch != null)
                {
                    await PendingFetch.Task;
                }
                return Answer<QueryResponseType>(query, variables);
            }

            private QueryResponseType Answer<QueryResponseType>(string query, object? variables)
            {
                if (query == OwnerQueries.getOwners || query == OwnerQueries.getOwnerReferences)
                {
                    return (QueryResponseType)(object)Owners.Select(owner => new FwoOwner(owner)).ToList();
                }
                if (query == OwnerQueries.getOwnerLifeCycleStates)
                {
                    return (QueryResponseType)(object)LifeCycleStates;
                }
                if (query == OwnerQueries.getOwnerResponsibleTypes)
                {
                    return (QueryResponseType)(object)ResponsibleTypes;
                }
                if (query == DeviceSpecificSettingsQueries.getNodesUsingDefaultOwner)
                {
                    int ownerId = (int)variables!.GetType().GetProperty("ownerId")!.GetValue(variables)!;
                    return (QueryResponseType)(object)DeviceTypesByDefaultOwner.GetValueOrDefault(ownerId, [])
                        .ConvertAll(name => new DeviceSpecificConfigNodeData { ObjectKey = "1001", DisplayName = name });
                }
                if (query == DeviceQueries.getAllManagementNames)
                {
                    return (QueryResponseType)(object)new List<Management> { new() { Id = 1, DeviceType = new DeviceType { Id = 1001 } } };
                }
                if (query == OwnerQueries.deleteOwner)
                {
                    int id = (int)variables!.GetType().GetProperty("id")!.GetValue(variables)!;
                    DeletedOwnerIds.Add(id);
                    return (QueryResponseType)(object)new ReturnId { DeletedId = id };
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }
    }
}
