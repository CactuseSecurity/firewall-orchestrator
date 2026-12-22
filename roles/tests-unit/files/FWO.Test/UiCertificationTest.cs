using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Recert;
using FWO.Report;
using FWO.Services.RuleTreeBuilder;
using FWO.Ui.Pages;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using NSubstitute;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class UiCertificationTest
    {
        [SetUp]
        public void SetUp()
        {
        }

        private static Certification CreateComponent(
            SimulatedUserConfig userConfig,
            SimulatedApiConnection? apiConnection = null,
            Task<AuthenticationState>? authenticationStateTask = null)
        {
            Certification component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "apiConnection", apiConnection ?? new NoopCertificationApiConnection());
            SetMember(component, "middlewareClient", new MiddlewareClient("http://localhost/"));
            SetMember(component, "ruleTreeBuilder", Substitute.For<IRuleTreeBuilder>());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, _, _) => { }));
            SetMember(component, "authenticationStateTask", authenticationStateTask ?? Task.FromResult(new AuthenticationState(new ClaimsPrincipal())));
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

        private static object? InvokePrivate(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            return method.Invoke(instance, args);
        }

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            Task task = (Task)(InvokePrivate(instance, methodName, args)
                ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        [Test]
        public void CanWriteSelectedOwner_RespectsAdminAndOwnerAssignments()
        {
            SimulatedUserConfig adminUserConfig = new();
            adminUserConfig.User.Roles = [Roles.Admin];
            Certification adminComponent = CreateComponent(adminUserConfig);
            SetMember(adminComponent, "selectedOwner", new FwoOwner { Id = 7, Name = "Owner A" });
            SetMember(adminComponent, "recertifiableOwnerIds", new HashSet<int>());

            bool adminCanWrite = (bool)InvokePrivate(adminComponent, "CanWriteSelectedOwner")!;

            SimulatedUserConfig recertifierUserConfig = new();
            recertifierUserConfig.User.Roles = [Roles.Recertifier];
            Certification recertifierComponent = CreateComponent(recertifierUserConfig);
            SetMember(recertifierComponent, "selectedOwner", new FwoOwner { Id = 7, Name = "Owner A" });
            SetMember(recertifierComponent, "recertifiableOwnerIds", new HashSet<int> { 8 });

            bool recertifierCanWrite = (bool)InvokePrivate(recertifierComponent, "CanWriteSelectedOwner")!;

            Assert.Multiple(() =>
            {
                Assert.That(adminCanWrite, Is.True);
                Assert.That(recertifierCanWrite, Is.False);
            });
        }

        [Test]
        public void ShowNoRecertifiableOwnersHint_OnlyShowsForRecertifierWithoutAssignments()
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Recertifier];
            Certification component = CreateComponent(userConfig);
            SetMember(component, "collectedOwnerships", new List<FwoOwner> { new() { Id = 1, Name = "Owner A" } });
            SetMember(component, "recertifiableOwnerIds", new HashSet<int>());

            bool showHint = (bool)InvokePrivate(component, "ShowNoRecertifiableOwnersHint")!;

            Assert.That(showHint, Is.True);
        }

        [Test]
        public void PrepareReportParams_UsesSelectedOwnerAndLookAheadDays()
        {
            SimulatedUserConfig userConfig = new();
            Certification component = CreateComponent(userConfig);
            DeviceFilter deviceFilter = new();
            FwoOwner selectedOwner = new() { Id = 42, Name = "Owner A" };

            SetMember(component, "deviceFilter", deviceFilter);
            SetMember(component, "selectedOwner", selectedOwner);
            SetMember(component, "recertLookAheadDays", 21);

            ReportParams reportParams = (ReportParams)InvokePrivate(component, "prepareReportParams")!;

            Assert.Multiple(() =>
            {
                Assert.That(reportParams.ReportType, Is.EqualTo((int)ReportType.Recertification));
                Assert.That(reportParams.DeviceFilter, Is.SameAs(deviceFilter));
                Assert.That(reportParams.RecertFilter.RecertOwnerList, Is.EqualTo(new List<int> { 42 }));
                Assert.That(reportParams.RecertFilter.RecertShowAnyMatch, Is.True);
                Assert.That(reportParams.RecertFilter.RecertificationDisplayPeriod, Is.EqualTo(21));
            });
        }

        [Test]
        public void PrepareReportParams_LeavesOwnerListEmptyWhenNothingIsSelected()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "recertLookAheadDays", 9);

            ReportParams reportParams = (ReportParams)InvokePrivate(component, "prepareReportParams")!;

            Assert.Multiple(() =>
            {
                Assert.That(reportParams.RecertFilter.RecertOwnerList, Is.Empty);
                Assert.That(reportParams.RecertFilter.RecertificationDisplayPeriod, Is.EqualTo(9));
            });
        }

        [Test]
        public void AnalyzeSelected_CollectsOnlyRecertAndDecertRules()
        {
            SimulatedUserConfig userConfig = new();
            Certification component = CreateComponent(userConfig);
            Rule recertRule = CreateRule(1, recert: true);
            Rule decertRule = CreateRule(2, recert: false, toBeRemoved: true);
            Rule untouchedRule = CreateRule(3, recert: false);

            SetMember(component, "managementsReport", new List<ManagementReport>
            {
                new()
                {
                    Id = 11,
                    Rulebases = CreateRulebases(recertRule, decertRule, untouchedRule)
                }
            });

            InvokePrivate(component, "AnalyzeSelected");

            List<Rule> certifications = GetMember<List<Rule>>(component, "Certifications");
            Assert.Multiple(() =>
            {
                Assert.That(certifications, Has.Count.EqualTo(2));
                Assert.That(certifications, Does.Contain(recertRule));
                Assert.That(certifications, Does.Contain(decertRule));
                Assert.That(certifications, Does.Not.Contain(untouchedRule));
            });
        }

        [Test]
        public void PostProcessReport_StopsAtFirstContainedRule()
        {
            SimulatedUserConfig userConfig = new();
            Certification component = CreateComponent(userConfig);

            SetMember(component, "managementsReport", new List<ManagementReport>
            {
                new()
                {
                    Id = 11,
                    Rulebases = CreateRulebases(CreateRule(1, recert: true))
                }
            });

            InvokePrivate(component, "postProcessReport");

            bool rulesFound = GetMember<bool>(component, "rulesFound");
            Assert.That(rulesFound, Is.True);
        }

        [Test]
        public void PostProcessReport_LeavesRulesFoundFalseForEmptyReport()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());

            SetMember(component, "managementsReport", new List<ManagementReport>());

            InvokePrivate(component, "postProcessReport");

            bool rulesFound = GetMember<bool>(component, "rulesFound");
            Assert.That(rulesFound, Is.False);
        }

        [Test]
        public void PostProcessReport_SkipsRulebasesWithoutRules()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "managementsReport", new List<ManagementReport>
            {
                new() { Id = 11, Rulebases = CreateRulebases() },
                new() { Id = 12, Rulebases = CreateRulebases(CreateRule(2, recert: false)) }
            });

            InvokePrivate(component, "postProcessReport");

            Assert.That(GetMember<bool>(component, "rulesFound"), Is.True);
        }

        [Test]
        public void PostProcessReport_LeavesRulesFoundFalseForRulebasesWithoutRules()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "rulesFound", true);
            SetMember(component, "managementsReport", new List<ManagementReport>
            {
                new() { Id = 11, Rulebases = CreateRulebases() }
            });

            InvokePrivate(component, "postProcessReport");

            Assert.That(GetMember<bool>(component, "rulesFound"), Is.False);
        }

        [Test]
        public void Dispose_CancelsRunningGenerationAndCanBeCalledTwice()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            CancellationToken token = GetMember<CancellationTokenSource>(component, "tokenSource").Token;

            component.Dispose();

            Assert.Multiple(() =>
            {
                Assert.That(token.IsCancellationRequested, Is.True);
                Assert.That(component.Dispose, Throws.Nothing);
            });
        }

        [Test]
        public async Task GenerateRecertificationReport_ShowsWarningWhenNoDeviceIsSelected()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));

            await InvokePrivateTask(component, "GenerateRecertificationReport");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("No device selected"));
                Assert.That(messages[0].Message, Is.EqualTo("No device selected"));
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
                Assert.That(GetMember<bool>(component, "rulesFound"), Is.False);
            });
        }

        [Test]
        public async Task OnInitializedAsync_LoadsOwnersDevicesAndDisplayPeriod()
        {
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.Owners =
            [
                new() { Id = 1, Name = "Owner A" }
            ];
            apiConnection.DeviceManagements =
            [
                new() { Id = 4, Name = "Mgmt A" }
            ];

            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.RecertificationDisplayPeriod = 17;
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<IRuleTreeBuilder>(Substitute.For<IRuleTreeBuilder>());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, _, _, _) => { })
                    .AddChildContent<Certification>()));
            Certification component = wrapper.FindComponent<Certification>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(apiConnection.CountQuery(OwnerQueries.getOwners), Is.EqualTo(2)));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.CountQuery(DeviceQueries.getDevicesByManagement), Is.EqualTo(1));
                Assert.That(GetMember<List<FwoOwner>>(component, "ownerList"), Has.Count.EqualTo(1));
                Assert.That(GetMember<List<FwoOwner>>(component, "collectedOwnerships"), Has.Count.EqualTo(1));
                Assert.That(GetMember<DeviceFilter>(component, "deviceFilter").Managements, Has.Count.EqualTo(1));
                Assert.That(GetMember<int>(component, "recertLookAheadDays"), Is.EqualTo(17));
            });

            await wrapper.InvokeAsync(() => context.Services.GetRequiredService<DomEventService>().InvokeNavbarHeightChanged(48));
            IRenderedComponent<Certification> rendered = wrapper.FindComponent<Certification>();
            rendered.WaitForAssertion(() => Assert.That(rendered.FindAll("#lsb-content button"), Is.Not.Empty));
            Assert.That(rendered.Markup, Does.Contain("Owner A"));

            SetMember(component, "processing", true);
            SetMember(component, "rulesFound", true);
            SetMember(component, "AddCommentMode", true);
            RenderedComponentRenderExtensions.Render(rendered, _ => { });

            Assert.Multiple(() =>
            {
                Assert.That(rendered.FindAll("#lsb-content button.btn-danger"), Has.Count.EqualTo(1));
                Assert.That(rendered.FindAll(".popup-outer #comment"), Has.Count.EqualTo(1));
                Assert.That(rendered.FindAll(".popup-outer .custom-modal-footer button"), Has.Count.EqualTo(2));
                Assert.That(rendered.FindAll(".sticky-marker-60 button:not([disabled])"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task RecertifierOwnerControlsSwitchBetweenDropdownAndReadonlyOwner()
        {
            FwoOwner ownerA = new() { Id = 7, Name = "Owner A" };
            FwoOwner ownerB = new() { Id = 8, Name = "Owner B", RecertInterval = 14 };
            RecordingCertificationApiConnection apiConnection = new()
            {
                Owners = [ownerA, ownerB],
                EditableOwners = [ownerA, ownerB]
            };
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Recertifier];
            userConfig.User.Ownerships = [7, 8];
            userConfig.User.RecertOwnerships = [8];
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Recertifier));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<IRuleTreeBuilder>(Substitute.For<IRuleTreeBuilder>());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, _, _, _) => { })
                    .AddChildContent<Certification>()));
            IRenderedComponent<Certification> rendered = wrapper.FindComponent<Certification>();
            await wrapper.InvokeAsync(() => context.Services.GetRequiredService<DomEventService>().InvokeNavbarHeightChanged(48));
            rendered.WaitForAssertion(() => Assert.That(rendered.FindAll("#lsb-content .dropdown-menu"), Is.Not.Empty));
            Assert.That(GetMember<FwoOwner?>(rendered.Instance, "selectedOwner")?.Id, Is.EqualTo(8));

            SetMember(rendered.Instance, "collectedOwnerships", new List<FwoOwner> { ownerB });
            RenderedComponentRenderExtensions.Render(rendered, _ => { });

            Assert.That(rendered.Find("#lsb-content input[readonly]").GetAttribute("value"), Is.EqualTo("Owner B"));
        }

        [TestCase("[1,2,3,4,5,6,7]", true)]
        [TestCase("[1,2,3,4,5,6]", false)]
        public async Task Render_ShowsGenericSectionOnlyWithGenericRecertificationModule(string availableModules, bool expectSection)
        {
            RecordingCertificationApiConnection apiConnection = new();
            SimulatedUserConfig userConfig = new() { AvailableModules = availableModules };
            userConfig.User.Roles = [Roles.Admin];
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<IRuleTreeBuilder>(Substitute.For<IRuleTreeBuilder>());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, _, _, _) => { })
                    .AddChildContent<Certification>()));
            Certification component = wrapper.FindComponent<Certification>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(apiConnection.CountQuery(DeviceQueries.getDevicesByManagement), Is.EqualTo(1)));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "showGenericRecert"), Is.EqualTo(expectSection));
                Assert.That(wrapper.FindComponents<GenericRecertSection>(), Has.Count.EqualTo(expectSection ? 1 : 0));
                Assert.That(apiConnection.CountQuery(GenericQueries.getGenericKeyConfigs) > 0, Is.EqualTo(expectSection));
            });
        }

        [Test]
        public async Task OnInitializedAsync_ShowsErrorWhenLoadingFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            FailingCertificationApiConnection apiConnection = new();
            SimulatedUserConfig userConfig = new();
            Certification component = CreateComponent(userConfig, apiConnection, CreateAuthenticationTask(Roles.Admin));
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Object Fetch"));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(GetMember<List<FwoOwner>>(component, "ownerList"), Is.Empty);
            });
        }

        [Test]
        public async Task CollectOwnerships_AdminUsesAllOwnersAndSelectsFirst()
        {
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.Owners =
            [
                new() { Id = 7, Name = "Owner A" },
                new() { Id = 9, Name = "Owner B" }
            ];

            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            Certification component = CreateComponent(userConfig, apiConnection, CreateAuthenticationTask(Roles.Admin));

            await InvokePrivateTask(component, "CollectOwnerships");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.CountQuery(OwnerQueries.getOwners), Is.EqualTo(1));
                Assert.That(GetMember<List<FwoOwner>>(component, "collectedOwnerships"), Has.Count.EqualTo(2));
                Assert.That(GetMember<FwoOwner?>(component, "selectedOwner")?.Id, Is.EqualTo(7));
                Assert.That(GetMember<HashSet<int>>(component, "recertifiableOwnerIds"), Is.EquivalentTo(new HashSet<int> { 7, 9 }));
            });
        }

        [Test]
        public async Task CollectOwnerships_ResolvesClaimBasedOwnersForRecertifier()
        {
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.EditableOwners =
            [
                new() { Id = 7, Name = "Owner A" },
                new() { Id = 8, Name = "Owner B" }
            ];

            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Recertifier];
            userConfig.User.Ownerships = [];
            userConfig.User.RecertOwnerships = [];
            Certification component = CreateComponent(userConfig, apiConnection, CreateAuthenticationTaskWithClaims(
                new Claim("x-hasura-editable-owners", "{7,8}"),
                new Claim("x-hasura-recertifiable-owners", "{8}")));

            await InvokePrivateTask(component, "CollectOwnerships");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.CountQuery(OwnerQueries.getEditableOwners), Is.EqualTo(1));
                Assert.That(GetMember<List<FwoOwner>>(component, "collectedOwnerships"), Has.Count.EqualTo(2));
                Assert.That(GetMember<FwoOwner?>(component, "selectedOwner")?.Id, Is.EqualTo(8));
                Assert.That(GetMember<HashSet<int>>(component, "recertifiableOwnerIds"), Is.EquivalentTo(new HashSet<int> { 8 }));
            });
        }

        [Test]
        public async Task CollectOwnerships_DoesNotQueryEditableOwnersWhenNoReadableOwnersExist()
        {
            RecordingCertificationApiConnection apiConnection = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Recertifier];
            userConfig.User.Ownerships = [];
            userConfig.User.RecertOwnerships = [];
            Certification component = CreateComponent(userConfig, apiConnection, CreateAuthenticationTask(Roles.Recertifier));

            await InvokePrivateTask(component, "CollectOwnerships");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.CountQuery(OwnerQueries.getEditableOwners), Is.EqualTo(0));
                Assert.That(GetMember<List<FwoOwner>>(component, "collectedOwnerships"), Is.Empty);
                Assert.That(GetMember<FwoOwner?>(component, "selectedOwner"), Is.Null);
            });
        }

        [Test]
        public async Task GenerateRecertificationReport_ReplacesTheTokenSourceOfThePreviousGeneration()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            DeviceFilter deviceFilter = new() { Managements = [new ManagementSelect { Devices = [new DeviceSelect { Selected = true }] }] };
            SetMember(component, "deviceFilter", deviceFilter);
            CancellationTokenSource previousTokenSource = GetMember<CancellationTokenSource>(component, "tokenSource");

            await InvokePrivateTask(component, "GenerateRecertificationReport");

            CancellationTokenSource currentTokenSource = GetMember<CancellationTokenSource>(component, "tokenSource");
            Assert.Multiple(() =>
            {
                Assert.That(currentTokenSource, Is.Not.SameAs(previousTokenSource));
                Assert.That(currentTokenSource.IsCancellationRequested, Is.False);
                Assert.That(() => previousTokenSource.Token, Throws.TypeOf<ObjectDisposedException>());
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
            });
        }

        [Test]
        public async Task GenerateRecertificationReport_LeavingThePageDuringGenerationChangesNothing()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            CancellingCertificationApiConnection apiConnection = new();
            Certification component = CreateGeneratingComponent(apiConnection, messages);
            List<ManagementReport> shownManagements = GetMember<List<ManagementReport>>(component, "managementsReport");
            apiConnection.OnQuery = component.Dispose;

            await InvokePrivateTask(component, "GenerateRecertificationReport");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.QueryCount, Is.GreaterThan(0));
                Assert.That(messages, Is.Empty);
                Assert.That(GetMember<List<ManagementReport>>(component, "managementsReport"), Is.SameAs(shownManagements));
            });
        }

        [Test]
        public async Task GenerateRecertificationReport_StoppedGenerationShowsThePartialReport()
        {
            // the "no rules found" decision is covered by ApplyGeneratedReport_WarnsAboutMissingRulesOnlyForAFinishedGeneration;
            // without a render handle this test never reaches the point where the warning is shown
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            CancellingCertificationApiConnection apiConnection = new();
            Certification component = CreateGeneratingComponent(apiConnection, messages);
            List<ManagementReport> shownManagements = GetMember<List<ManagementReport>>(component, "managementsReport");
            apiConnection.OnQuery = () => InvokePrivate(component, "CancelGeneration");

            await InvokePrivateTask(component, "GenerateRecertificationReport");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.QueryCount, Is.GreaterThan(0));
                Assert.That(messages.Select(message => message.Message), Does.Contain("Canceled"));
                Assert.That(GetMember<List<ManagementReport>>(component, "managementsReport"), Is.Not.SameAs(shownManagements));
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
            });
        }

        [TestCase(false, false, true)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(true, true, false)]
        public void ApplyGeneratedReport_WarnsAboutMissingRulesOnlyForAFinishedGeneration(bool cancelled, bool hasRules, bool expectedWarning)
        {
            SimulatedUserConfig userConfig = new();
            Certification component = CreateComponent(userConfig);
            Rule[] rules = hasRules ? [CreateRule(1, recert: true)] : [];
            ReportBase report = ReportBase.ConstructReport(new ReportTemplate("", new ReportParams((int)ReportType.Recertification, new DeviceFilter())), userConfig);
            report.ReportData.ManagementData = [new() { Rulebases = CreateRulebases(rules) }];
            SetMember(component, "currentReport", report);
            SetMember(component, "processing", true);

            bool showWarning = (bool)InvokePrivate(component, "ApplyGeneratedReport", new CancellationToken(cancelled))!;

            Assert.Multiple(() =>
            {
                Assert.That(showWarning, Is.EqualTo(expectedWarning));
                Assert.That(GetMember<List<ManagementReport>>(component, "managementsReport"), Is.SameAs(report.ReportData.ManagementData));
                Assert.That(GetMember<bool>(component, "rulesFound"), Is.EqualTo(hasRules));
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
            });
        }

        /// <summary>
        /// A failed generation (e.g. a query timeout) has already shown its error: the rules of the previous selection
        /// must not stay on screen or selected, and the "no rules found" warning must not hide the failure.
        /// </summary>
        [Test]
        public void ApplyGeneratedReport_FailedGenerationClearsThePreviousRules()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            Rule previousRule = CreateRule(1, recert: true);
            SetMember(component, "managementsReport", new List<ManagementReport> { new() { Rulebases = CreateRulebases(previousRule) } });
            SetMember(component, "selectedRules", new List<Rule> { previousRule });
            SetMember(component, "rulesFound", true);
            SetMember(component, "currentReport", (ReportBase?)null);
            SetMember(component, "processing", true);

            bool showWarning = (bool)InvokePrivate(component, "ApplyGeneratedReport", CancellationToken.None)!;

            Assert.Multiple(() =>
            {
                Assert.That(showWarning, Is.False, "the failure is shown instead of the no rules found warning");
                Assert.That(GetMember<List<ManagementReport>>(component, "managementsReport"), Is.Empty);
                Assert.That(GetMember<List<Rule>>(component, "selectedRules"), Is.Empty);
                Assert.That(GetMember<bool>(component, "rulesFound"), Is.False);
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
            });
        }

        [Test]
        public async Task GenerateRecertificationReport_TimedOutGenerationShowsTheErrorAndClearsThePreviousRules()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            // a query timeout surfaces as a cancellation that the user did not request
            CancellingCertificationApiConnection apiConnection = new();
            Certification component = CreateGeneratingComponent(apiConnection, messages);
            SetMember(component, "managementsReport", new List<ManagementReport> { new() { Rulebases = CreateRulebases(CreateRule(1, recert: true)) } });
            SetMember(component, "rulesFound", true);

            await InvokePrivateTask(component, "GenerateRecertificationReport");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.QueryCount, Is.GreaterThan(0));
                Assert.That(messages.Count(message => message.Exception is OperationCanceledException && message.IsError), Is.EqualTo(1),
                    "the failed generation is reported to the user");
                Assert.That(GetMember<List<ManagementReport>>(component, "managementsReport"), Is.Empty);
                Assert.That(GetMember<bool>(component, "rulesFound"), Is.False);
                Assert.That(GetMember<bool>(component, "processing"), Is.False);
            });
        }

        [Test]
        public void Dispose_LogsAFailingCancellationAndStillReleasesTheTokenSource()
        {
            Certification component = CreateComponent(new SimulatedUserConfig());
            CancellationTokenSource tokenSource = GetMember<CancellationTokenSource>(component, "tokenSource");
            tokenSource.Token.Register(() => throw new InvalidOperationException("cancellation callback failed"));

            Assert.Multiple(() =>
            {
                Assert.That(component.Dispose, Throws.Nothing);
                Assert.That(tokenSource.IsCancellationRequested, Is.True);
                Assert.That(() => tokenSource.Token, Throws.TypeOf<ObjectDisposedException>());
            });
        }

        [Test]
        public void CancelGeneration_CancelsTokenAndShowsMessage()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));

            InvokePrivate(component, "CancelGeneration");

            CancellationTokenSource tokenSource = GetMember<CancellationTokenSource>(component, "tokenSource");
            Assert.Multiple(() =>
            {
                Assert.That(tokenSource.IsCancellationRequested, Is.True);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Report data fetch"));
                Assert.That(messages[0].Message, Is.EqualTo("Canceled"));
            });
        }

        [Test]
        public void RequestExecuteSelected_SetsCommentModeForAllowedOwner()
        {
            Certification component = CreateExecutableComponent(out _, out _);

            InvokePrivate(component, "RequestExecuteSelected");

            bool addCommentMode = GetMember<bool>(component, "AddCommentMode");
            Assert.That(addCommentMode, Is.True);
        }

        [Test]
        public void RequestExecuteSelected_ShowsErrorWhenOwnerCannotBeWritten()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            Certification component = CreateComponent(new SimulatedUserConfig());
            SetMember(component, "selectedOwner", new FwoOwner { Id = 7, Name = "Owner A" });
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));

            InvokePrivate(component, "RequestExecuteSelected");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "AddCommentMode"), Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Execute selected"));
                Assert.That(messages[0].Message, Is.EqualTo("You are not allowed to execute selected rules."));
            });
        }

        [Test]
        public async Task ExecuteSelected_ShowsErrorWhenOwnerCannotBeWritten()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCertificationApiConnection apiConnection = new();
            Certification component = CreateExecutableComponent(out _, out _, apiConnection, messages);
            SetMember(component, "selectedOwner", new FwoOwner { Id = 99, Name = "Other Owner" });
            SetMember(component, "recertifiableOwnerIds", new HashSet<int> { 7 });

            await InvokePrivateTask(component, "ExecuteSelected");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.Empty);
                Assert.That(messages.Any(entry => entry.Title == "Execute selected" && entry.Message == "You are not allowed to execute selected rules."), Is.True);
            });
        }

        [Test]
        public void Cancel_HidesCommentPopup()
        {
            Certification component = CreateExecutableComponent(out _, out _);
            SetMember(component, "AddCommentMode", true);

            InvokePrivate(component, "Cancel");

            Assert.That(GetMember<bool>(component, "AddCommentMode"), Is.False);
        }

        [Test]
        public async Task ExecuteSelected_ShowsErrorWhenCommentIsRequired()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCertificationApiConnection apiConnection = new();
            Certification component = CreateExecutableComponent(out SimulatedUserConfig userConfig, out FwoOwner selectedOwner, apiConnection, messages);
            userConfig.CommentRequired = true;
            SetMember(component, "AddCommentMode", true);
            SetMember(component, "actComment", "   ");

            await InvokePrivateTask(component, "ExecuteSelected");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.Empty);
                Assert.That(messages.Any(entry => entry.Message == "Comment required"), Is.True);
                Assert.That(GetMember<bool>(component, "AddCommentMode"), Is.True);
            });
        }

        [Test]
        public async Task DoRecerts_WithNoCertificationsWritesZeroSummary()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCertificationApiConnection apiConnection = new();
            Certification component = CreateExecutableComponent(out _, out _, apiConnection, messages);
            SetMember(component, "Certifications", new List<Rule>());

            await InvokePrivateTask(component, "DoRecerts");

            Dictionary<int, List<string>> deleteList = GetMember<Dictionary<int, List<string>>>(component, "deleteList");
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.Empty);
                Assert.That(deleteList, Is.Empty);
                Assert.That(messages.Any(entry => entry.Title == "Execute selected" && entry.Message == "Recerts executed 0, Decerts executed 0"), Is.True);
            });
        }

        [Test]
        public async Task RecertifyRuleAndCollectDeletion_LeavesDeleteListEmptyWhenRecertsRemainOpen()
        {
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.OpenRecertsByRuleId[2] = [new()];
            Certification component = CreateExecutableComponent(out _, out _, apiConnection);
            SetMember(component, "actComment", "needs action");
            SetMember(component, "deleteList", new Dictionary<int, List<string>>());
            Rule rule = CreateRule(2, recert: false, toBeRemoved: true);
            RecertHandler recertHandler = new(apiConnection, new SimulatedUserConfig());

            bool result = await (Task<bool>)InvokePrivate(component, "RecertifyRuleAndCollectDeletion", recertHandler, rule)!;

            Dictionary<int, List<string>> deleteList = GetMember<Dictionary<int, List<string>>>(component, "deleteList");
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.CountQuery(RecertQueries.getOpenRecertsForRule), Is.EqualTo(1));
                Assert.That(deleteList, Is.Empty);
            });
        }

        [Test]
        public async Task RecertifyRuleAndCollectDeletion_ReturnsFalseWhenRecertificationFails()
        {
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.RecertifyRowsByRuleId[3] = 0;
            Certification component = CreateExecutableComponent(out _, out _, apiConnection);
            SetMember(component, "actComment", "needs action");
            SetMember(component, "deleteList", new Dictionary<int, List<string>>());
            Rule rule = CreateRule(3, recert: false, toBeRemoved: true);
            RecertHandler recertHandler = new(apiConnection, new SimulatedUserConfig());

            bool result = await (Task<bool>)InvokePrivate(component, "RecertifyRuleAndCollectDeletion", recertHandler, rule)!;

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.CountQuery(RecertQueries.getOpenRecertsForRule), Is.EqualTo(0));
                Assert.That(GetMember<Dictionary<int, List<string>>>(component, "deleteList"), Is.Empty);
            });
        }

        [Test]
        public async Task ExecuteSelected_ProcessesCertificationsAndAddsDeletionCandidates()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCertificationApiConnection apiConnection = new();
            apiConnection.OpenRecertsByRuleId[2] = [];
            Certification component = CreateExecutableComponent(out SimulatedUserConfig userConfig, out _, apiConnection, messages);
            userConfig.CommentRequired = false;
            SetMember(component, "actComment", "needs\"sanitizing\"");
            SetMember(component, "managementsReport", ManagementWithLinkedRulebase(
                CreateRule(1, recert: true),
                CreateRule(2, recert: false, toBeRemoved: true)));

            await InvokePrivateTask(component, "ExecuteSelected");

            Dictionary<int, List<string>> deleteList = GetMember<Dictionary<int, List<string>>>(component, "deleteList");
            Assert.Multiple(() =>
            {
                Assert.That(messages.Any(entry => entry.Message == "Input text..."), Is.True);
                Assert.That(messages.Any(entry => entry.Message == "Recerts executed 1, Decerts executed 1"), Is.True);
                Assert.That(messages.Any(entry => entry.Message == "No device selected"), Is.True);
                Assert.That(apiConnection.CountQuery(RecertQueries.recertify), Is.EqualTo(2));
                Assert.That(apiConnection.CountQuery(RecertQueries.prepareNextRecertification), Is.EqualTo(1));
                Assert.That(apiConnection.CountQuery(RecertQueries.getOpenRecertsForRule), Is.EqualTo(1));
                // the deletion is collected for the gateway using the rulebase, not for the rulebase
                Assert.That(deleteList.Keys, Is.EqualTo(new List<int> { kGatewayId }));
                Assert.That(deleteList.Values.Single(), Is.EqualTo(new List<string> { "rule-2" }));
            });
        }

        [Test]
        public async Task ExecuteSelected_CreatesTheDecertificationDeleteTicketForTheGatewayOfTheRule()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            DecertTicketApiConnection apiConnection = new();
            Certification component = CreateExecutableComponent(out SimulatedUserConfig userConfig, out _, apiConnection, messages);
            userConfig.RecAutoCreateDeleteTicket = true;
            userConfig.RecDeleteRuleTicketTitle = "Delete ticket";
            SetMember(component, "managementsReport", ManagementWithLinkedRulebase(CreateRule(2, recert: false, toBeRemoved: true)));

            await InvokePrivateTask(component, "ExecuteSelected");

            object ticketVariables = apiConnection.Variables[apiConnection.Queries.IndexOf(RequestQueries.newTicket)]!;
            WfTicketWriter ticket = (WfTicketWriter)ReadVariable(ticketVariables, "requestTasks")!;
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == RequestQueries.newTicket), Is.EqualTo(1));
                Assert.That((string)ReadVariable(ticketVariables, "title")!, Is.EqualTo("Delete ticket FW1"));
                Assert.That(ticket.Tasks.SelectMany(task => task.Elements.WfElementList).Select(element => (element.DeviceId, element.RuleUid)),
                    Is.EqualTo(new List<(int?, string?)> { (kGatewayId, "rule-2") }));
            });
        }

        [Test]
        public async Task ExecuteSelected_CreatesNoDeleteTicketForARuleActiveOnNoGateway()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            DecertTicketApiConnection apiConnection = new();
            Certification component = CreateExecutableComponent(out SimulatedUserConfig userConfig, out _, apiConnection, messages);
            userConfig.RecAutoCreateDeleteTicket = true;
            List<ManagementReport> managements = ManagementWithLinkedRulebase(CreateRule(2, recert: false, toBeRemoved: true));
            managements[0].Devices = [];
            SetMember(component, "managementsReport", managements);

            await InvokePrivateTask(component, "ExecuteSelected");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Not.Contain(RequestQueries.newTicket));
                Assert.That(messages.Select(entry => entry.Message), Does.Contain(userConfig.GetText("E4005") + "rule-2"));
            });
        }

        /// <summary>
        /// Reads a query variable, whether the variables were passed as dictionary or as anonymous object.
        /// </summary>
        private static object? ReadVariable(object variables, string name)
        {
            return variables is IDictionary<string, object?> dictionary
                ? dictionary[name]
                : variables.GetType().GetProperty(name)?.GetValue(variables);
        }

        private const int kGatewayId = 5;
        private const int kDecertRulebaseId = 101;

        /// <summary>
        /// A management whose gateway 5 ("FW1" in the ticket test harness) uses the rulebase holding the given rules.
        /// Gateway and rulebase ids differ on purpose, as they come from separate id sequences.
        /// </summary>
        private static List<ManagementReport> ManagementWithLinkedRulebase(params Rule[] rules)
        {
            return
            [
                new ManagementReport
                {
                    Id = 11,
                    Rulebases = [new RulebaseReport { Id = kDecertRulebaseId, Rules = rules }],
                    Devices =
                    [
                        new DeviceReport
                        {
                            Id = kGatewayId,
                            Name = "FW1",
                            RulebaseLinks = [new RulebaseLink { GatewayId = kGatewayId, NextRulebaseId = kDecertRulebaseId, IsInitial = true }]
                        }
                    ]
                }
            ];
        }

        /// <summary>
        /// Ticket test harness that also answers the recertification queries of the certification page.
        /// </summary>
        private sealed class DecertTicketApiConnection : TicketCreatorTest.TicketCreatorTestApiConn
        {
            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RecertQueries.recertify)
                {
                    Queries.Add(query);
                    Variables.Add(variables);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RecertQueries.prepareNextRecertification)
                {
                    Queries.Add(query);
                    Variables.Add(variables);
                    return Task.FromResult(default(T)!);
                }
                if (query == RecertQueries.getOpenRecertsForRule)
                {
                    Queries.Add(query);
                    Variables.Add(variables);
                    return Task.FromResult((T)(object)new List<Recertification>());
                }
                return base.SendQueryAsync<T>(query, variables, operationName, chunkingOptions);
            }
        }

        private static Task<AuthenticationState> CreateAuthenticationTask(params string[] roles)
        {
            ClaimsIdentity identity = new(
                roles.Select(role => new Claim(ClaimTypes.Role, role)),
                authenticationType: "Test",
                nameType: ClaimTypes.Name,
                roleType: ClaimTypes.Role);
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
        }

        private static Task<AuthenticationState> CreateAuthenticationTaskWithClaims(params Claim[] claims)
        {
            ClaimsIdentity identity = new(
                claims,
                authenticationType: "Test",
                nameType: ClaimTypes.Name,
                roleType: ClaimTypes.Role);
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
        }

        private static Certification CreateExecutableComponent(
            out SimulatedUserConfig userConfig,
            out FwoOwner selectedOwner,
            SimulatedApiConnection? apiConnection = null,
            List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null)
        {
            userConfig = new SimulatedUserConfig
            {
                CommentRequired = false
            };
            userConfig.User.Roles = [Roles.Recertifier];
            selectedOwner = new FwoOwner
            {
                Id = 7,
                Name = "Owner A",
                RecertInterval = 14
            };
            Certification component = CreateComponent(userConfig, apiConnection, CreateAuthenticationTask(Roles.Recertifier));
            SetMember(component, "selectedOwner", selectedOwner);
            SetMember(component, "recertifiableOwnerIds", new HashSet<int> { selectedOwner.Id });
            SetMember(component, "collectedOwnerships", new List<FwoOwner> { selectedOwner });
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages?.Add((exception, title, message, isError));
            }));
            return component;
        }

        private static RulebaseReport[] CreateRulebases(params Rule[] rules)
        {
            RulebaseReport[] rulebases = new RulebaseReport[1];
            Rule[] copiedRules = new Rule[rules.Length];
            for (int index = 0; index < rules.Length; index++)
            {
                copiedRules[index] = rules[index];
            }

            rulebases[0] = new RulebaseReport
            {
                Id = 22,
                Rules = copiedRules
            };
            return rulebases;
        }

        private static Rule CreateRule(long id, bool recert, bool toBeRemoved = false)
        {
            return new Rule
            {
                Id = id,
                RulebaseId = 101,
                Uid = $"rule-{id}",
                Metadata = new RuleMetadata
                {
                    Recert = recert,
                    ToBeRemoved = toBeRemoved
                }
            };
        }

        private sealed class NoopCertificationApiConnection : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                throw new InvalidOperationException($"Unexpected query: {query}");
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new InvalidOperationException("Unexpected subscription request");
            }
        }

        private static Certification CreateGeneratingComponent(
            SimulatedApiConnection apiConnection,
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            Certification component = CreateComponent(new SimulatedUserConfig(), apiConnection);
            SetMember(component, "deviceFilter", new DeviceFilter { Managements = [new ManagementSelect { Devices = [new DeviceSelect { Selected = true }] }] });
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));
            return component;
        }

        /// <summary>
        /// Simulates the user stopping the generation or leaving the page while the report data is fetched.
        /// </summary>
        private sealed class CancellingCertificationApiConnection : SimulatedApiConnection
        {
            public Action OnQuery { get; set; } = () => { };
            public int QueryCount { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                QueryCount++;
                OnQuery();
                throw new OperationCanceledException();
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new InvalidOperationException("Unexpected subscription request");
            }
        }

        private sealed class FailingCertificationApiConnection : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                throw new InvalidOperationException("Load failure");
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new InvalidOperationException("Unexpected subscription request");
            }
        }

        private sealed class RecordingCertificationApiConnection : SimulatedApiConnection
        {
            public List<(string Query, object? Variables)> Queries { get; } = [];
            public List<FwoOwner> Owners { get; set; } = [];
            public List<FwoOwner> EditableOwners { get; set; } = [];
            public List<ManagementSelect> DeviceManagements { get; set; } = [];
            public Dictionary<long, int> RecertifyRowsByRuleId { get; } = [];
            public Dictionary<long, List<Recertification>> OpenRecertsByRuleId { get; } = [];

            public int CountQuery(string query)
            {
                return Queries.Count(item => item.Query == query);
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add((query, variables));

                if (query == OwnerQueries.getOwners && typeof(QueryResponseType) == typeof(List<FwoOwner>))
                {
                    return Task.FromResult((QueryResponseType)(object)Owners);
                }

                if (query == OwnerQueries.getEditableOwners && typeof(QueryResponseType) == typeof(List<FwoOwner>))
                {
                    return Task.FromResult((QueryResponseType)(object)EditableOwners);
                }

                if (query == DeviceQueries.getDevicesByManagement && typeof(QueryResponseType) == typeof(List<ManagementSelect>))
                {
                    return Task.FromResult((QueryResponseType)(object)DeviceManagements);
                }

                if (query == RecertQueries.recertify && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    long ruleId = GetLongProperty(variables, "ruleId");
                    int affectedRows = RecertifyRowsByRuleId.TryGetValue(ruleId, out int rows) ? rows : 1;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = affectedRows });
                }

                if (query == RecertQueries.prepareNextRecertification)
                {
                    return Task.FromResult(default(QueryResponseType)!);
                }

                if (query == RecertQueries.getOpenRecertsForRule && typeof(QueryResponseType) == typeof(List<Recertification>))
                {
                    long ruleId = GetLongProperty(variables, "ruleId");
                    if (OpenRecertsByRuleId.TryGetValue(ruleId, out List<Recertification>? recerts))
                    {
                        return Task.FromResult((QueryResponseType)(object)recerts);
                    }
                    return Task.FromResult((QueryResponseType)(object)new List<Recertification>());
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }

            private static long GetLongProperty(object? variables, string propertyName)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
                return property != null ? Convert.ToInt64(property.GetValue(variables)!) : 0;
            }
        }
    }
}
