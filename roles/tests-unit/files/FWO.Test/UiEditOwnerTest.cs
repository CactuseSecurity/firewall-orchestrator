using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Net;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiEditOwnerTest
    {
        private static readonly string[] kExpectedRolesForOwnerTwo = ["roleB", "roleC"];
        private static readonly string[] kExpectedRolesForOwnerOne = ["roleA"];
        private static readonly int[] kExpectedParsedKeys = [1, 2];
        private static readonly string[] kExpectedSupportingRoles = ["modeller", "recertifier"];

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(EditOwner).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(EditOwner).FullName, name);
        }

        private static MethodInfo GetPrivateStaticMethod(string name)
        {
            return typeof(EditOwner).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(EditOwner).FullName, name);
        }

        private static void SetPrivateField<T>(EditOwner component, string fieldName, T value)
        {
            FieldInfo? field = typeof(EditOwner).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(EditOwner).FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        private static void SetPrivateProperty<T>(EditOwner component, string propertyName, T value)
        {
            PropertyInfo? property = typeof(EditOwner).GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(EditOwner).FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        private static string? GetStringVariable(object? variables, string name)
        {
            return variables?.GetType().GetProperty(name)?.GetValue(variables) as string;
        }

        private static IRenderedComponent<EditOwner> RenderEditOwner(
            BunitContext context,
            FwoOwner owner,
            bool readOnly,
            List<OwnerResponsibleType>? responsibleTypes = null,
            List<FwoOwner>? existingOwners = null,
            List<OwnerLifeCycleState>? ownerLifeCycleStates = null,
            EditOwnerTestApiConn? apiConn = null,
            IEventMediator? eventMediator = null)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new UiEditOwnerAuthStateProvider());
            context.Services.AddSingleton<ApiConnection>(apiConn ?? new EditOwnerTestApiConn());
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(new EditOwnerTestUserConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<IEventMediator>(eventMediator ?? new EventMediator());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<EditOwner>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.Readonly, readOnly)
                    .Add(p => p.ActOwner, owner)
                    .Add(p => p.OwnerResponsibleTypes, responsibleTypes ?? [])
                    .Add(p => p.Tenants, [])
                    .Add(p => p.OwnerLifeCycleStates, ownerLifeCycleStates ?? [])
                    .Add(p => p.ExistingOwners, existingOwners ?? [])));

            return wrapper.FindComponent<EditOwner>();
        }

        [Test]
        public async Task EditOwner_EditableMode_BindsCriticalityInput()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A", Criticality = "high" };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false);

            var criticalityInput = editOwner.FindAll("input.form-control.form-control-sm")
                .First(i => i.GetAttribute("value") == "high");
            criticalityInput.Change("very-high");

            Assert.That(owner.Criticality, Is.EqualTo("very-high"));
        }

        [Test]
        public async Task EditOwner_ReadonlyMode_ShowsCriticalityAsText()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A", Criticality = "high" };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: true);

            Assert.That(editOwner.Markup, Does.Contain("Criticality"));
            Assert.That(editOwner.Markup, Does.Contain("high"));
        }

        [Test]
        public async Task EditOwner_AddOwnerResponsible_AddsDnAndClearsInput()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            List<OwnerResponsibleType> types =
            [
                new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "main", Active = true }
            ];
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, responsibleTypes: types);

            SetPrivateField(editOwner.Instance, "NewOwnerResponsibleDnByType", new Dictionary<int, string>
            {
                [GlobalConst.kOwnerResponsibleTypeMain] = "cn=main,dc=test"
            });

            GetPrivateMethod("AddOwnerResponsible").Invoke(editOwner.Instance, [GlobalConst.kOwnerResponsibleTypeMain]);

            Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeMain), Has.Count.EqualTo(1));
            Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeMain)[0], Is.EqualTo("cn=main,dc=test"));

            FieldInfo field = typeof(EditOwner).GetField("NewOwnerResponsibleDnByType", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Dictionary<int, string> state = (Dictionary<int, string>)field.GetValue(editOwner.Instance)!;
            Assert.That(state[GlobalConst.kOwnerResponsibleTypeMain], Is.EqualTo(""));
        }

        [Test]
        public void EditOwner_MainResponsibleType_IsRequired()
        {
            OwnerResponsibleType type = new() { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "main", Active = true };
            bool required = (bool)GetPrivateStaticMethod("IsRequiredResponsibleType").Invoke(null, [type])!;
            Assert.That(required, Is.True);
        }

        [Test]
        public void EditOwner_SupportingResponsibleType_IsNotRequired()
        {
            OwnerResponsibleType type = new() { Id = GlobalConst.kOwnerResponsibleTypeSupporting, Name = "supporting", Active = true };
            bool required = (bool)GetPrivateStaticMethod("IsRequiredResponsibleType").Invoke(null, [type])!;
            Assert.That(required, Is.False);
        }

        [Test]
        public async Task EditOwner_SupportingResponsibleLabel_HasNoMandatoryMarker()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            List<OwnerResponsibleType> types =
            [
                new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "main", Active = true },
                new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeSupporting, Name = "supporting", Active = true }
            ];
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, responsibleTypes: types);

            string mainLabel = (string)GetPrivateMethod("GetResponsibleTypeEditLabel")
                .Invoke(editOwner.Instance, [types[0]])!;
            string supportingLabel = (string)GetPrivateMethod("GetResponsibleTypeEditLabel")
                .Invoke(editOwner.Instance, [types[1]])!;

            Assert.That(mainLabel, Does.EndWith("*"));
            Assert.That(supportingLabel, Does.Not.Contain("*"));
        }

        [Test]
        public async Task EditOwner_AddOwnerResponsible_DoesNotDuplicateExistingDn()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, "cn=main,dc=test");
            List<OwnerResponsibleType> types =
            [
                new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "main", Active = true }
            ];
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, responsibleTypes: types);

            SetPrivateField(editOwner.Instance, "NewOwnerResponsibleDnByType", new Dictionary<int, string>
            {
                [GlobalConst.kOwnerResponsibleTypeMain] = "cn=main,dc=test"
            });

            GetPrivateMethod("AddOwnerResponsible").Invoke(editOwner.Instance, [GlobalConst.kOwnerResponsibleTypeMain]);

            Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeMain), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task EditOwner_AddOwnerResponsible_EmptyDn_DoesNothing()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            List<OwnerResponsibleType> types =
            [
                new OwnerResponsibleType { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "main", Active = true }
            ];
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, responsibleTypes: types);

            SetPrivateField(editOwner.Instance, "NewOwnerResponsibleDnByType", new Dictionary<int, string>
            {
                [GlobalConst.kOwnerResponsibleTypeMain] = "   "
            });

            GetPrivateMethod("AddOwnerResponsible").Invoke(editOwner.Instance, [GlobalConst.kOwnerResponsibleTypeMain]);

            Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeMain), Is.Empty);
        }

        [Test]
        public async Task EditOwner_CheckValues_FailsWithoutAnyResponsibles()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false);

            bool valid = (bool)GetPrivateMethod("CheckValues").Invoke(editOwner.Instance, null)!;

            Assert.That(valid, Is.False);
        }

        [Test]
        public async Task EditOwner_CheckValues_FailsWithoutName()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "" };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, "cn=main,dc=test");
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false);

            bool valid = (bool)GetPrivateMethod("CheckValues").Invoke(editOwner.Instance, null)!;

            Assert.That(valid, Is.False);
        }

        [Test]
        public async Task EditOwner_CheckValues_FailsForDuplicateOwnerNameInAddMode()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, "cn=main,dc=test");
            List<FwoOwner> existing = [new() { Id = 42, Name = "Owner A" }];

            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, existingOwners: existing);

            bool valid = (bool)GetPrivateMethod("CheckValues").Invoke(editOwner.Instance, null)!;

            Assert.That(valid, Is.False);
        }

        [Test]
        public async Task EditOwner_PrepareOwnerForSave_MapsSelectionsAndNormalizesRecertParams()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "Owner A" };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false);

            SetPrivateField(editOwner.Instance, "SelectedTenant", new Tenant { Id = 11, Name = "Tenant A" });
            SetPrivateField(editOwner.Instance, "SelectedOwnerLifeCycleState", new OwnerLifeCycleState { Id = 5, Name = "prod" });
            SetPrivateField(editOwner.Instance, "ActRecCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Weeks,
                RecertCheckOffset = 2,
                RecertCheckDayOfMonth = 0
            });
            SetPrivateField(editOwner.Instance, "SelectedDayOfWeek", DayOfWeek.Friday);

            GetPrivateMethod("PrepareOwnerForSave").Invoke(editOwner.Instance, null);

            Assert.That(owner.TenantId, Is.EqualTo(11));
            Assert.That(owner.OwnerLifeCycleStateId, Is.EqualTo(5));
            Assert.That(owner.RecertCheckParamString, Is.Not.Null.And.Not.Empty);

            RecertCheckParams? parsed = System.Text.Json.JsonSerializer.Deserialize<RecertCheckParams>(owner.RecertCheckParamString!);
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.RecertCheckWeekday, Is.EqualTo((int)DayOfWeek.Friday));
            Assert.That(parsed.RecertCheckDayOfMonth, Is.Null);
        }

        [Test]
        public async Task EditOwner_HandleSave_InitializesRecertForNewActiveOwner()
        {
            await using Bunit.TestContext context = new();
            EditOwnerTestApiConn apiConn = new();
            FwoOwner owner = new()
            {
                Id = FwoOwner.kNewOwnerId,
                Name = "Owner A",
                RecertActive = true,
                RecertInterval = 30
            };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, "cn=main,dc=test");

            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, apiConn: apiConn);
            SetPrivateField(editOwner.Instance, "RoleDnByName", new Dictionary<string, string> { ["dummy"] = "cn=dummy,dc=test" });
            SetPrivateField(editOwner.Instance, "RoleUsersByName", new Dictionary<string, HashSet<string>> { ["dummy"] = [] });

            await (Task)GetPrivateMethod("HandleSave").Invoke(editOwner.Instance, null)!;

            Assert.That(owner.Id, Is.EqualTo(apiConn.CreatedOwnerId));
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task EditOwner_HasRelevantOwnerMappingChanges_ReturnsTrue_ForLifecycleActivityChange()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = 5, Name = "Owner A", OwnerLifeCycleStateId = 1 };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, ownerLifeCycleStates:
            [
                new() { Id = 1, Name = "inactive", ActiveState = false },
                new() { Id = 2, Name = "active", ActiveState = true }
            ]);
            owner.OwnerLifeCycleStateId = 2;

            bool changed = (bool)GetPrivateMethod("HasRelevantOwnerMappingChanges").Invoke(editOwner.Instance, null)!;

            Assert.That(changed, Is.True);
        }

        [Test]
        public async Task EditOwner_HasRelevantOwnerMappingChanges_ReturnsTrue_ForOwnedIpChange()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = 6, Name = "Owner B", OwnerLifeCycleStateId = 1 };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false);

            List<NwObjectElement> originalIps = [new("10.0.0.1/32", 1)];
            List<NwObjectElement> currentIps = [new("10.0.0.2/32", 1)];
            SetPrivateField(editOwner.Instance, "OriginalOwnedIpKeys", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "10.0.0.1/32|10.0.0.1/32" });
            SetPrivateField(editOwner.Instance, "ActIpAddresses", currentIps);

            bool changed = (bool)GetPrivateMethod("HasRelevantOwnerMappingChanges").Invoke(editOwner.Instance, null)!;

            Assert.That(changed, Is.True);
        }

        [Test]
        public async Task EditOwner_AddNetworkOwners_StoresNameForEveryIp()
        {
            await using BunitContext context = new();
            EditOwnerTestApiConn apiConn = new();
            FwoOwner owner = new() { Id = 9, Name = "Owner E" };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, apiConn: apiConn);

            List<NwObjectElement> ipsToAdd =
            [
                new NwObjectElement("10.0.6.10/32", 0),
                new NwObjectElement("10.0.1.128/32-10.0.1.255/32", 0)
            ];
            SetPrivateField(editOwner.Instance, "IpsToAdd", ipsToAdd);

            await (Task)GetPrivateMethod("AddNetworkOwners").Invoke(editOwner.Instance, null)!;

            List<string?> names = apiConn.NetworkOwnershipVariables.ConvertAll(variables => GetStringVariable(variables, "name"));
            Assert.That(names, Is.EqualTo(new List<string?> { "10.0.6.10", "10.0.1.128/25" }));
        }

        [Test]
        public async Task EditOwner_ReinitializeRuleOwnerMapping_MarksTheRebuildAsTriggeredByChange()
        {
            await using BunitContext context = new();
            RecordingEventMediator eventMediator = new();
            FwoOwner owner = new() { Id = 7, Name = "Owner C", OwnerLifeCycleStateId = 1 };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, eventMediator: eventMediator);

            List<NwObjectElement> currentIps = [new("10.0.0.2/32", 1)];
            SetPrivateField(editOwner.Instance, "OriginalOwnedIpKeys", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "10.0.0.1/32|10.0.0.1/32" });
            SetPrivateField(editOwner.Instance, "ActIpAddresses", currentIps);

            Task reinitialize = (Task)GetPrivateMethod("ReinitializeRuleOwnerMappingIfNeeded").Invoke(editOwner.Instance, null)!;

            // the publish is synchronous, so the event is recorded before the method awaits the rebuild
            PublishedEventRecord published = eventMediator.PublishedEvents.Single();
            UpdateRuleOwnerMappingEventArgs args = ((UpdateRuleOwnerMappingEvent)published.Event).EventArgs;
            args.Completion!.SetResult(true);
            await reinitialize;

            Assert.That(published.Name, Is.EqualTo("UpdateOwnerRuleMappings"));
            Assert.That(args.isFullReInitialize, Is.True);
            // without this flag the rebuild the admin just asked for is reported as drift of the incremental
            // mapping, because HasRelevantOwnerMappingChanges is true exactly when the rebuilt state will
            // differ from the stored one - see IndicatesDrift in UpdateRuleOwnerMappingBase
            Assert.That(args.TriggeredByChange, Is.True);
        }

        [Test]
        public async Task EditOwner_ReinitializeRuleOwnerMapping_PublishesNothing_WhenNoMappingRelevantChange()
        {
            await using BunitContext context = new();
            RecordingEventMediator eventMediator = new();
            FwoOwner owner = new() { Id = 8, Name = "Owner D", OwnerLifeCycleStateId = 1 };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, eventMediator: eventMediator);

            await (Task)GetPrivateMethod("ReinitializeRuleOwnerMappingIfNeeded").Invoke(editOwner.Instance, null)!;

            Assert.That(eventMediator.PublishedEvents, Is.Empty);
        }

        [Test]
        public async Task EditOwner_GetDecommDateAfterLifecycleChange_SetsDateForDeactivateAndClearsForReactivate()
        {
            await using BunitContext context = new();
            FwoOwner owner = new() { Id = 7, Name = "Owner C", OwnerLifeCycleStateId = 1 };
            IRenderedComponent<EditOwner> editOwner = RenderEditOwner(context, owner, readOnly: false, ownerLifeCycleStates:
            [
                new() { Id = 1, Name = "active", ActiveState = true },
                new() { Id = 2, Name = "inactive", ActiveState = false }
            ]);

            owner.OwnerLifeCycleStateId = 2;
            DateTime? decommDate = (DateTime?)GetPrivateMethod("GetDecommDateAfterLifecycleChange").Invoke(editOwner.Instance, null);
            Assert.That(decommDate, Is.Not.Null);

            SetPrivateProperty(editOwner.Instance, "OriginalOwnerLifeCycleStateId", 2);
            owner.DecommDate = DateTime.UtcNow.AddDays(-1);
            owner.OwnerLifeCycleStateId = 1;
            DateTime? reactivatedDate = (DateTime?)GetPrivateMethod("GetDecommDateAfterLifecycleChange").Invoke(editOwner.Instance, null);
            Assert.That(reactivatedDate, Is.Null);
        }

        [Test]
        public void EditOwner_FormatOwnerResponsibles_UsesUserOrGroupNameAndJoins()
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
        public void EditOwner_FormatOwnerResponsibles_IgnoresEmptyEntries()
        {
            string formatted = (string)GetPrivateStaticMethod("FormatOwnerResponsibles").Invoke(null, [new List<string> { "", "   " }])!;

            Assert.That(formatted, Is.EqualTo(""));
        }

        [Test]
        public void EditOwner_FormatOwnerResponsibles_ShowsFullNameWhenCnContainsEscapedComma()
        {
            string dnUser = @"CN=Mustermann\, Max,OU=Users,DC=example,DC=com";

            string formatted = (string)GetPrivateStaticMethod("FormatOwnerResponsibles").Invoke(null, [new List<string> { dnUser }])!;

            Assert.That(formatted, Is.EqualTo("Mustermann, Max"));
        }

        [Test]
        public void EditOwner_NormalizeDnForRoleComparison_NormalizesHexEscapedComma()
        {
            string dnUser = @"CN=Mustermann\2C\20Max,OU=Users,DC=example,DC=com";

            string normalized = (string)GetPrivateStaticMethod("NormalizeDnForRoleComparison").Invoke(null, [dnUser])!;

            Assert.That(normalized, Is.EqualTo("cn=mustermann, max,ou=users,dc=example,dc=com"));
        }

        [Test]
        public void EditOwner_NormalizeDnForRoleComparison_LeavesBackslashEscapedCommaUntouched()
        {
            string dnUser = @"CN=Mustermann\, Max,OU=Users,DC=example,DC=com";

            string normalized = (string)GetPrivateStaticMethod("NormalizeDnForRoleComparison").Invoke(null, [dnUser])!;

            Assert.That(normalized, Is.EqualTo("cn=mustermann, max,ou=users,dc=example,dc=com"));
        }

        [Test]
        public void EditOwner_ParseRolesWithImport_ParsesLegacyArrayToSupportingType()
        {
            string rolesJson = "[\"modeller\", \"recertifier\"]";

            Dictionary<int, List<string>> parsed =
                (Dictionary<int, List<string>>)GetPrivateStaticMethod("ParseRolesWithImport").Invoke(null, [rolesJson])!;

            Assert.That(parsed.ContainsKey(GlobalConst.kOwnerResponsibleTypeSupporting), Is.True);
            Assert.That(parsed[GlobalConst.kOwnerResponsibleTypeSupporting], Is.EquivalentTo(kExpectedSupportingRoles));
        }

        [Test]
        public void EditOwner_ParseRolesWithImport_ParsesMappingByResponsibleType()
        {
            string rolesJson = "{\"1\":[\"roleA\"],\"2\":[\"roleB\",\"roleC\"]}";

            Dictionary<int, List<string>> parsed =
                (Dictionary<int, List<string>>)GetPrivateStaticMethod("ParseRolesWithImport").Invoke(null, [rolesJson])!;

            Assert.That(parsed.Keys, Is.EquivalentTo(kExpectedParsedKeys));
            Assert.That(parsed[1], Is.EquivalentTo(kExpectedRolesForOwnerOne));
            Assert.That(parsed[2], Is.EquivalentTo(kExpectedRolesForOwnerTwo));
        }

        [Test]
        public void EditOwner_ParseRolesWithImport_ReturnsEmptyForWhitespaceInput()
        {
            Dictionary<int, List<string>> parsed =
                (Dictionary<int, List<string>>)GetPrivateStaticMethod("ParseRolesWithImport").Invoke(null, ["   "])!;

            Assert.That(parsed, Is.Empty);
        }

        private const string kAnnaDn = "uid=anna,ou=people,dc=example,dc=com";
        private const string kOpsGroupDn = "cn=ops,ou=groups,dc=example,dc=com";
        private const string kDoraDn = "uid=dora,ou=people,dc=example,dc=com";
        private const string kModellerRoleDn = "cn=modeller,ou=role,dc=fworch,dc=internal";
        private const string kPopupRolesJson = $$"""
            [
                { "Role": "{{kModellerRoleDn}}", "Attributes": [{ "Key": "description", "Value": "Modellers" }] },
                { "Role": "cn=recertifier,ou=role,dc=fworch,dc=internal", "Attributes": [{ "Key": "user", "Value": "{{kAnnaDn}}" }] }
            ]
            """;
        private const string kRolesWithImportJson = """{"1":["modeller","recertifier","unknownrole"],"2":["modeller"],"x":["modeller"]}""";

        private static readonly List<OwnerResponsibleType> kPopupResponsibleTypes =
        [
            new() { Id = GlobalConst.kOwnerResponsibleTypeMain, Name = "Main", Active = true, AllowModelling = true, AllowRecertification = true },
            new() { Id = GlobalConst.kOwnerResponsibleTypeSupporting, Name = "Supporting", Active = true },
            new() { Id = 5, Name = "Deputy", Active = false }
        ];
        private static readonly List<OwnerLifeCycleState> kPopupLifeCycleStates =
        [
            new() { Id = 1, Name = "Productive", ActiveState = true },
            new() { Id = 2, Name = "Retired", ActiveState = false }
        ];
        private static readonly List<Tenant> kPopupTenants = [new() { Id = 3, Name = "Tenant Three" }];
        private static readonly List<string> kSupportingAfterSearch = [kOpsGroupDn, kDoraDn];
        private static readonly List<string> kMainAfterSearch = ["cn=admins,ou=groups,dc=example,dc=com", "uid=erik,ou=people,dc=example,dc=com"];

        private readonly List<(string Title, string Text, Exception? Error)> popupMessages = [];
        private readonly List<bool> popupDisplayChanges = [];
        private int popupSavedCount;
        private int popupCancelCount;

        [SetUp]
        public void SetUpPopup()
        {
            popupMessages.Clear();
            popupDisplayChanges.Clear();
            popupSavedCount = 0;
            popupCancelCount = 0;
        }

        [Test]
        public async Task Popup_ReadonlyWeeklyView_ShowsTheOwnerAsText()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(),
                Roles.Admin, out EditOwnerTestUserConfig userConfig, allowManualOwnerAdmin: true);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner(), readOnly: true);

            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain(userConfig.GetText("owner")));
                Assert.That(popup.Markup, Does.Contain("App One"));
                Assert.That(popup.Markup, Does.Contain("Productive"));
                Assert.That(popup.Markup, Does.Contain("Tenant Three"));
                Assert.That(popup.Markup, Does.Contain("anna"));
                Assert.That(popup.Markup, Does.Contain($"Deputy ({userConfig.GetText("inactive")}):"));
                Assert.That(popup.Markup, Does.Contain(userConfig.GetText(nameof(DayOfWeek.Tuesday))));
                Assert.That(popup.Markup, Does.Contain("costCenter"));
                Assert.That(popup.Find("#cbx_comm_svc_possible").HasAttribute("disabled"), Is.True);
                Assert.That(popup.Find("#cbx_recert_activated").HasAttribute("disabled"), Is.True);
                Assert.That(popup.FindAll(".custom-modal-footer button.btn-primary"), Is.Empty);
                Assert.That(popup.FindComponent<Stub<RuleSelector>>().Instance.Parameters.Get(p => p.Readonly), Is.True);
                Assert.That(popup.FindAll("input[type='text']"), Is.Empty);
            });
        }

        [Test]
        public async Task Popup_ReadonlyViewWithoutManualOwnerAdmin_ShowsDayOfMonthUndefinedWeekdayAndSave()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(),
                Roles.Admin, out EditOwnerTestUserConfig userConfig);
            FwoOwner monthlyOwner = CreatePopupOwner(new RecertCheckParams { RecertCheckInterval = SchedulerInterval.Months, RecertCheckDayOfMonth = 27 });
            monthlyOwner.TenantId = null;
            FwoOwner weeklyOwner = CreatePopupOwner(new RecertCheckParams { RecertCheckInterval = SchedulerInterval.Weeks });
            weeklyOwner.OwnerLifeCycleStateId = 99;

            IRenderedComponent<EditOwner> monthlyPopup = RenderPopup(context, monthlyOwner, readOnly: true);
            IRenderedComponent<EditOwner> weeklyPopup = RenderPopup(context, weeklyOwner, readOnly: true);

            Assert.Multiple(() =>
            {
                Assert.That(monthlyPopup.Markup, Does.Contain("<label>27</label>"));
                Assert.That(monthlyPopup.Markup, Does.Not.Contain("Tenant Three"));
                Assert.That(monthlyPopup.Find("#cbx_comm_svc_possible").HasAttribute("disabled"), Is.False);
                Assert.That(monthlyPopup.FindAll(".custom-modal-footer button.btn-primary"), Has.Count.EqualTo(1));
                Assert.That(weeklyPopup.Markup, Does.Contain($"<label>{userConfig.GetText("undefined")}</label>"));
                Assert.That(weeklyPopup.Markup, Does.Not.Contain("Productive"));
            });
        }

        [Test]
        public async Task Popup_EditableView_OffersTheChoicesOfAllDropdowns()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(),
                Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            List<string> dropdownIds = [.. popup.FindAll("input[id^='dropdown-input-']").Select(input => input.Id!)];
            List<string> openedMarkups = [];
            foreach (string dropdownId in dropdownIds)
            {
                await popup.InvokeAsync(() => popup.Find($"#{dropdownId}").Focus());
                openedMarkups.Add(popup.Markup);
            }

            Assert.Multiple(() =>
            {
                Assert.That(dropdownIds, Has.Count.EqualTo(4));
                Assert.That(openedMarkups[0], Does.Contain(kPopupLifeCycleStates[1].Display(userConfig.GetText("inactive"))));
                Assert.That(openedMarkups[1], Does.Contain("Tenant Three"));
                Assert.That(openedMarkups[2], Does.Contain(userConfig.GetText(nameof(SchedulerInterval.Weeks))));
                Assert.That(openedMarkups[3], Does.Contain(userConfig.GetText(nameof(DayOfWeek.Friday))));
                Assert.That(popup.FindAll(".d-flex.gap-1")[2].QuerySelectorAll("button").All(button => button.HasAttribute("disabled")), Is.True);
            });

            IRenderedComponent<EditOwner> monthlyPopup = RenderPopup(context,
                CreatePopupOwner(new RecertCheckParams { RecertCheckInterval = SchedulerInterval.Months, RecertCheckDayOfMonth = 27 }));

            Assert.That(monthlyPopup.Find("input[type='number'][max='31']").GetAttribute("value"), Is.EqualTo("27"));
        }

        [Test]
        public async Task Popup_SearchUserAndGroup_AddTheFoundResponsiblesToTheChosenType()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(),
                Roles.Admin, out _);
            FwoOwner owner = CreatePopupOwner();
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner);

            await popup.InvokeAsync(() => popup.FindAll(".d-flex.gap-1")[1].QuerySelectorAll("button")[1].Click());
            Stub<SearchUser> search = popup.FindComponent<Stub<SearchUser>>().Instance;
            Assert.Multiple(() =>
            {
                Assert.That(search.Parameters.Get(p => p.Display), Is.True);
                Assert.That(search.Parameters.Get(p => p.UserSearchMode), Is.True);
                Assert.That(search.Parameters.Get(p => p.Title), Is.EqualTo("App One"));
            });
            await popup.InvokeAsync(() => search.Parameters.Get(p => p.AddUser)(new UiUser { Dn = kDoraDn }));

            await popup.InvokeAsync(() => popup.FindAll(".d-flex.gap-1")[0].QuerySelectorAll("button")[2].Click());
            search = popup.FindComponent<Stub<SearchUser>>().Instance;
            Assert.That(search.Parameters.Get(p => p.GroupSearchMode), Is.True);
            await popup.InvokeAsync(() => search.Parameters.Get(p => p.AddGroup)("cn=admins,ou=groups,dc=example,dc=com"));

            popup.FindAll(".d-flex.gap-1")[0].QuerySelector("input")!.Change("uid=erik,ou=people,dc=example,dc=com");
            await popup.InvokeAsync(() => popup.FindAll(".d-flex.gap-1")[0].QuerySelectorAll("button")[0].Click());
            await popup.InvokeAsync(() => popup.FindAll("button.btn-outline-danger")[0].Click());

            Assert.Multiple(() =>
            {
                Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeSupporting), Is.EquivalentTo(kSupportingAfterSearch));
                Assert.That(owner.GetOwnerResponsiblesByType(GlobalConst.kOwnerResponsibleTypeMain),
                    Is.EquivalentTo(kMainAfterSearch));
            });
        }

        [Test]
        public async Task Popup_SaveExistingOwner_StoresOwnerRulesIpsRolesAndAppLabelChange()
        {
            EditOwnerPopupApiConn apiConn = new() { RolesWithImportJson = kRolesWithImportJson };
            RoutedMiddlewareHandler middleware = CreatePopupMiddleware();
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreatePopupContext(apiConn, middleware, mediator, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            FwoOwner owner = CreatePopupOwner();
            owner.RecertActive = false;
            List<FwoOwner> existingOwners = [new FwoOwner { Id = 10, Name = "App One", ExtAppId = "APP-1" }];
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner, existingOwners: existingOwners);

            Stub<RuleSelector> rules = popup.FindComponent<Stub<RuleSelector>>().Instance;
            Stub<IpSelector> ips = popup.FindComponent<Stub<IpSelector>>().Instance;
            rules.Parameters.Get(p => p.RulesToAdd).Add(new Rule { Id = 6, Metadata = new() { Id = 13 } });
            rules.Parameters.Get(p => p.RulesToDelete).Add(rules.Parameters.Get(p => p.SelectedRules).Single());
            ips.Parameters.Get(p => p.IpsToAdd).Add(new NwObjectElement("10.0.0.9", 0) { Name = "db" });
            ips.Parameters.Get(p => p.IpsToDelete).Add(ips.Parameters.Get(p => p.IpAddresses).Single());
            popup.FindAll("input").Single(input => input.GetAttribute("value") == "APP-1").Change("APP-2");
            popup.Find("#cbx_recert_activated").Change(true);

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages, Is.Empty);
                Assert.That(apiConn.Count(OwnerQueries.updateOwner), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.newOwnerResponsibles), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.deleteRuleOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.newRuleOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.deleteNetworkOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.newNetworkOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(ImportQueries.addImportForOwner), Is.EqualTo(1));
                Assert.That(apiConn.Count(ImportQueries.updateImportControlForRuleOwnerFull), Is.EqualTo(1));
                Assert.That(apiConn.Count(RecertQueries.getOwnerRecert), Is.EqualTo(1));
                Assert.That(middleware.CountRequests(HttpMethod.Post, "Role/User"), Is.EqualTo(1));
                Assert.That(middleware.Requests.Single(request => request.Path == "Role/User").Body, Does.Contain(kModellerRoleDn).And.Contain(kAnnaDn));
                Assert.That(mediator.PublishCount, Is.EqualTo(1));
                Assert.That(mediator.LastArgs!.isFullReInitialize, Is.True);
                Assert.That(existingOwners.Single(), Is.SameAs(owner));
                Assert.That(owner.ExtAppId, Is.EqualTo("APP-2"));
                Assert.That(popupSavedCount, Is.EqualTo(1));
                Assert.That(popupDisplayChanges, Is.EqualTo(new List<bool> { false }));
            });
        }

        [Test]
        public async Task Popup_SaveWithFailingRoleRebuildAndChangeRecord_ReportsEachFailure()
        {
            EditOwnerPopupApiConn apiConn = new() { RolesWithImportJson = """["modeller"]""", FailChangeRecord = true };
            RoutedMiddlewareHandler middleware = CreatePopupMiddleware("false");
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Failure };
            await using BunitContext context = CreatePopupContext(apiConn, middleware, mediator, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            List<OwnerResponsibleType> modellingTypes = [.. kPopupResponsibleTypes.Select(type => new OwnerResponsibleType
            {
                Id = type.Id, Name = type.Name, Active = type.Active, AllowModelling = true, AllowRecertification = type.AllowRecertification
            })];
            FwoOwner owner = CreatePopupOwner();
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner, existingOwners: [new FwoOwner { Id = 10, Name = "App One", ExtAppId = "APP-0" }],
                responsibleTypes: modellingTypes);
            SetPrivateField(popup.Instance, "SelectedOwnerLifeCycleState", kPopupLifeCycleStates[1]);

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Select(message => message.Text), Is.EqualTo(new List<string>
                {
                    userConfig.GetText("E5255"), "", userConfig.GetText("E5502")
                }));
                Assert.That(popupMessages[1].Error, Is.InstanceOf<InvalidOperationException>());
                Assert.That(owner.OwnerLifeCycleStateId, Is.EqualTo(2));
                Assert.That(owner.DecommDate, Is.Not.Null);
                Assert.That(mediator.PublishCount, Is.EqualTo(1));
                Assert.That(popupSavedCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Popup_SaveWithMismatchingUpdatedId_ReportsAndSkipsTheDependentUpdates()
        {
            EditOwnerPopupApiConn apiConn = new() { UpdatedIdOffset = 1 };
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner(), existingOwners: [new FwoOwner { Id = 10, Name = "App One" }]);

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single().Text, Is.EqualTo(userConfig.GetText("E5291")));
                Assert.That(apiConn.Count(OwnerQueries.deleteOwnerResponsibles), Is.Zero);
            });
        }

        [Test]
        public async Task Popup_SaveNewOwner_AddsItWithTheReturnedIdAndStartsItsRecertification()
        {
            EditOwnerPopupApiConn apiConn = new();
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), mediator, Roles.Admin, out _);
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "New App", RecertActive = true };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, kAnnaDn);
            List<FwoOwner> existingOwners = [];
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner, existingOwners: existingOwners);
            popup.FindComponent<Stub<RuleSelector>>().Instance.Parameters.Get(p => p.RulesToAdd).Add(new Rule { Id = 6, Metadata = new() { Id = 13 } });
            popup.FindComponent<Stub<IpSelector>>().Instance.Parameters.Get(p => p.IpsToAdd).Add(new NwObjectElement("10.0.0.9", 0) { Name = "db" });

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages, Is.Empty);
                Assert.That(apiConn.Count(OwnerQueries.getNetworkOwnerships), Is.Zero);
                Assert.That(owner.Id, Is.EqualTo(42));
                Assert.That(existingOwners.Single(), Is.SameAs(owner));
                Assert.That(apiConn.Count(OwnerQueries.newRuleOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.newNetworkOwnership), Is.EqualTo(1));
                Assert.That(apiConn.Count(RecertQueries.getOwnerRecert), Is.EqualTo(1));
                Assert.That(mediator.PublishCount, Is.EqualTo(1));
                Assert.That(popupSavedCount, Is.EqualTo(1));
            });
        }

        /// <summary>Another owner can be the default owner, the super-owner is updated then as well and never created again.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task Popup_SaveSuperOwner_UpdatesItAndOffersNoRulesOrNetworks(bool isDefault)
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            FwoOwner superOwner = new() { Id = FwoOwner.kSuperOwnerId, Name = "super-owner", IsDefault = isDefault };
            superOwner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, kAnnaDn);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, superOwner, existingOwners: [superOwner]);
            int ownershipSelectors = popup.FindComponents<Stub<RuleSelector>>().Count + popup.FindComponents<Stub<IpSelector>>().Count;

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(ownershipSelectors, Is.Zero);
                Assert.That(popupMessages, Is.Empty);
                Assert.That(apiConn.Count(OwnerQueries.newOwner), Is.Zero);
                Assert.That(apiConn.Count(OwnerQueries.updateOwner), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Popup_DefaultOwnerWithRulesOfItsOwn_OffersRulesAndNetworks()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            FwoOwner owner = CreatePopupOwner();
            owner.IsDefault = true;

            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner);

            Assert.That(popup.FindComponents<Stub<RuleSelector>>(), Has.Count.EqualTo(1));
            Assert.That(popup.FindComponents<Stub<IpSelector>>(), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Popup_SaveNewOwnerWithoutReturnedId_Reports()
        {
            EditOwnerPopupApiConn apiConn = new() { ReturnNoNewOwnerIds = true };
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "New App" };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, kAnnaDn);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner);

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single(), Is.EqualTo((userConfig.GetText("add_owner"), userConfig.GetText("E5291"), (Exception?)null)));
                Assert.That(apiConn.Count(OwnerQueries.newOwnerResponsibles), Is.Zero);
            });
        }

        [Test]
        public async Task Popup_SaveWithInvalidAdditionalInfo_ReportsAndKeepsThePopupOpen()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());
            popup.Find("textarea").Change("{ invalid");

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single().Text, Is.EqualTo(userConfig.GetText("E5296")));
                Assert.That(apiConn.Count(OwnerQueries.updateOwner), Is.Zero);
                Assert.That(popupDisplayChanges, Is.Empty);
            });
        }

        [Test]
        public async Task Popup_SaveWithPaddedName_ReportsTheShorteningAndSaves()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            FwoOwner owner = CreatePopupOwner();
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner, existingOwners: [new FwoOwner { Id = 10, Name = "App One", ExtAppId = "APP-1" }]);
            popup.FindAll("input").Single(input => input.GetAttribute("value") == "App One").Change("  App One  ");

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single().Text, Is.EqualTo(userConfig.GetText("U0001")));
                Assert.That(owner.Name, Is.EqualTo("App One"));
                Assert.That(apiConn.Count(OwnerQueries.updateOwner), Is.EqualTo(1));
                Assert.That(apiConn.Count(ImportQueries.addImportForOwner), Is.Zero);
            });
        }

        [Test]
        public async Task Popup_SaveWithoutResponsibles_ReportsAndKeepsThePopupOpen()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, new FwoOwner { Id = FwoOwner.kNewOwnerId, Name = "New App" });

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single().Text, Is.EqualTo(userConfig.GetText("E5292")));
                Assert.That(apiConn.Count(OwnerQueries.newOwner), Is.Zero);
                Assert.That(popupDisplayChanges, Is.Empty);
            });
        }

        [Test]
        public async Task Popup_SaveFailure_ShowsTheErrorAndKeepsThePopupOpen()
        {
            EditOwnerPopupApiConn apiConn = new() { FailUpdate = true };
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupMessages.Single().Title, Is.EqualTo(userConfig.GetText("edit_owner")));
                Assert.That(popupMessages.Single().Error, Is.InstanceOf<InvalidOperationException>());
                Assert.That(popupSavedCount, Is.Zero);
                Assert.That(popupDisplayChanges, Is.Empty);
            });
        }

        [Test]
        public async Task Popup_CancelAndCloseIcon_CloseThePopup()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            await popup.InvokeAsync(() => popup.Find(".custom-modal-footer button.btn-secondary").Click());
            await popup.InvokeAsync(() => popup.Find(".popup-close").Click());

            Assert.Multiple(() =>
            {
                Assert.That(popupCancelCount, Is.EqualTo(1));
                Assert.That(popupDisplayChanges, Is.EqualTo(new List<bool> { false, false }));
                Assert.That(apiConn.Count(OwnerQueries.updateOwner), Is.Zero);
            });
        }

        [Test]
        public async Task Popup_Reopening_LoadsTheOwnerOnlyWhenShownAgainOrChanged()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            FwoOwner owner = CreatePopupOwner();
            IRenderedComponent<EditOwner> popup = RenderPopup(context, owner, display: false);
            int loadsWhileHidden = apiConn.Count(OwnerQueries.getNetworkOwnerships);

            popup.Render(parameters => parameters.Add(p => p.Display, true));
            popup.Render(parameters => parameters.Add(p => p.Readonly, true));
            int loadsAfterRerender = apiConn.Count(OwnerQueries.getNetworkOwnerships);
            popup.Render(parameters => parameters.Add(p => p.Display, false));
            popup.Render(parameters => parameters.Add(p => p.Display, true));
            popup.Render(parameters => parameters.Add(p => p.ActOwner, CreatePopupOwner()));

            Assert.Multiple(() =>
            {
                Assert.That(loadsWhileHidden, Is.Zero);
                Assert.That(loadsAfterRerender, Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.getNetworkOwnerships), Is.EqualTo(3));
            });
        }

        [Test]
        public async Task Popup_Auditor_SeesADisabledSaveButton()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Auditor, out _);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            Assert.That(popup.Find(".custom-modal-footer button.btn-primary").HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task AddRoleToLdap_RoleMissingInTheCache_AddsTheUserToANewCacheEntry()
        {
            await using BunitContext context = CreatePopupContext(new EditOwnerPopupApiConn(), CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            await popup.InvokeAsync(() => (Task)GetPrivateMethod("AddRoleToLdap").Invoke(popup.Instance, [kDoraDn, kModellerRoleDn, "modeller"])!);

            Dictionary<string, HashSet<string>> roleUsers = (Dictionary<string, HashSet<string>>)typeof(EditOwner)
                .GetField("RoleUsersByName", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(popup.Instance)!;
            Assert.That(roleUsers["modeller"], Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UpdateOwnerResponsiblesInDb_WithoutResponsibles_OnlyDeletesTheOldOnes()
        {
            EditOwnerPopupApiConn apiConn = new();
            await using BunitContext context = CreatePopupContext(apiConn, CreatePopupMiddleware(), new OwnerMappingEventMediator(), Roles.Admin, out _);
            IRenderedComponent<EditOwner> popup = RenderPopup(context, CreatePopupOwner());

            await popup.InvokeAsync(() => (Task)GetPrivateMethod("UpdateOwnerResponsiblesInDb").Invoke(popup.Instance, [new FwoOwner { Id = 10, OwnerResponsibles = [] }])!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(OwnerQueries.deleteOwnerResponsibles), Is.EqualTo(1));
                Assert.That(apiConn.Count(OwnerQueries.newOwnerResponsibles), Is.Zero);
                Assert.That(GetPrivateStaticMethod("NormalizeDnForRoleComparison").Invoke(null, [" "]), Is.EqualTo(""));
            });
        }

        private IRenderedComponent<EditOwner> RenderPopup(BunitContext context, FwoOwner owner, bool readOnly = false, List<FwoOwner>? existingOwners = null, bool display = true,
            List<OwnerResponsibleType>? responsibleTypes = null)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, text, _) => popupMessages.Add((title, text, exception));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<EditOwner>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState)
                .Add(p => p.Display, display)
                .Add(p => p.DisplayChanged, (bool shown) => popupDisplayChanges.Add(shown))
                .Add(p => p.Readonly, readOnly)
                .Add(p => p.ActOwner, owner)
                .Add(p => p.OwnerResponsibleTypes, responsibleTypes ?? kPopupResponsibleTypes)
                .Add(p => p.Tenants, kPopupTenants)
                .Add(p => p.OwnerLifeCycleStates, kPopupLifeCycleStates)
                .Add(p => p.ExistingOwners, existingOwners ?? [])
                .Add(p => p.OnSaved, () => popupSavedCount++)
                .Add(p => p.OnCancel, () => popupCancelCount++));
        }

        private static BunitContext CreatePopupContext(EditOwnerPopupApiConn apiConn, RoutedMiddlewareHandler middleware, OwnerMappingEventMediator mediator,
            string role, out EditOwnerTestUserConfig userConfig, bool allowManualOwnerAdmin = false)
        {
            BunitContext context = new();
            // the user search and the rule and IP selectors have tests of their own
            context.ComponentFactories.AddStub<SearchUser>();
            context.ComponentFactories.AddStub<RuleSelector>();
            context.ComponentFactories.AddStub<IpSelector>();
            userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = allowManualOwnerAdmin };
            userConfig.User.Roles = [role];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(middleware);
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<IEventMediator>(mediator);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            return context;
        }

        private static RoutedMiddlewareHandler CreatePopupMiddleware(string addUserToRoleResult = "true")
        {
            return new RoutedMiddlewareHandler()
                .Respond(HttpMethod.Get, "Role", HttpStatusCode.OK, kPopupRolesJson)
                .Respond(HttpMethod.Post, "Role/User", HttpStatusCode.OK, addUserToRoleResult);
        }

        private static FwoOwner CreatePopupOwner(RecertCheckParams? recertCheckParams = null)
        {
            FwoOwner owner = new()
            {
                Id = 10,
                Name = "App One",
                ExtAppId = "APP-1",
                TenantId = 3,
                OwnerLifeCycleStateId = 1,
                Criticality = "high",
                RecertInterval = 90,
                RecertActive = true,
                ImportSource = "manual",
                AdditionalInfo = new() { ["costCenter"] = "4711" },
                RecertCheckParamString = System.Text.Json.JsonSerializer.Serialize(recertCheckParams
                    ?? new RecertCheckParams { RecertCheckInterval = SchedulerInterval.Weeks, RecertCheckOffset = 2, RecertCheckWeekday = (int)DayOfWeek.Tuesday })
            };
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeMain, kAnnaDn);
            owner.AddOwnerResponsible(GlobalConst.kOwnerResponsibleTypeSupporting, kOpsGroupDn);
            owner.AddOwnerResponsible(5, kDoraDn);
            return owner;
        }

        /// <summary>
        /// API connection answering the queries of the owner editor: one owned IP and one owned rule, the owner
        /// writes, the role import configuration, the app label change record and the owner recertification.
        /// </summary>
        private sealed class EditOwnerPopupApiConn : SimulatedApiConnection
        {
            public string RolesWithImportJson { get; set; } = "";
            public bool ReturnNoNewOwnerIds { get; set; }
            public int UpdatedIdOffset { get; set; }
            public bool FailUpdate { get; set; }
            public bool FailChangeRecord { get; set; }
            public List<string> Queries { get; } = [];

            public int Count(string query)
            {
                return Queries.Count(sent => sent == query);
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                object? result = query switch
                {
                    _ when query == OwnerQueries.getNetworkOwnerships => new List<NwObjectElement> { new("10.0.0.7", 0) { ElemId = 7, Name = "web" } },
                    _ when query == OwnerQueries.getRuleOwnerships => Newtonsoft.Json.JsonConvert.DeserializeObject<QueryResponseType>("""[{"rule_id":5,"rule_metadata_id":12}]"""),
                    _ when query == OwnerQueries.newOwner => new ReturnIdWrapper { ReturnIds = ReturnNoNewOwnerIds ? null : [new ReturnId { NewId = 42 }] },
                    _ when query == OwnerQueries.updateOwner => FailUpdate
                        ? throw new InvalidOperationException("update failed")
                        : new ReturnId { UpdatedId = Convert.ToInt32(variables!.GetType().GetProperty("id")!.GetValue(variables)) + UpdatedIdOffset },
                    _ when query == ConfigQueries.getConfigItemByKey => GetRolesWithImportConfig(),
                    _ when query == ImportQueries.addImportForOwner => FailChangeRecord
                        ? throw new InvalidOperationException("change record failed")
                        : new InsertImportControl { Returning = [new ImportControl { ControlId = 900 }] },
                    _ when query == RecertQueries.getOwnerRecert => new List<OwnerRecertification>(),
                    _ when query == RecertQueries.recertifyOwner => new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1234 }] },
                    _ when query == OwnerQueries.setOwnerLastRecert => new ReturnId { UpdatedId = 10 },
                    _ when query == OwnerQueries.deleteOwnerResponsibles
                        || query == OwnerQueries.newOwnerResponsibles
                        || query == OwnerQueries.newRuleOwnership
                        || query == OwnerQueries.deleteRuleOwnership
                        || query == OwnerQueries.newNetworkOwnership
                        || query == OwnerQueries.deleteNetworkOwnership
                        || query == OwnerQueries.updateChangelogOwner
                        || query == ImportQueries.updateImportControlForRuleOwnerFull => Activator.CreateInstance<QueryResponseType>(),
                    // the app label synchronization catches and logs this
                    _ => throw new NotImplementedException(query)
                };
                return Task.FromResult((QueryResponseType)result!);
            }

            private List<ConfigItem> GetRolesWithImportConfig()
            {
                return RolesWithImportJson == "" ? [] : [new() { Key = "rolesWithAppDataImport", Value = RolesWithImportJson }];
            }
        }
    }

    internal sealed class UiEditOwnerAuthStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal()));
        }
    }

    internal sealed class EditOwnerTestUserConfig : SimulatedUserConfig
    {
        public override string GetText(string key)
        {
            return DummyTranslate.TryGetValue(key, out string? value) ? value : key;
        }
    }

    internal sealed class EditOwnerTestApiConn : SimulatedApiConnection
    {
        public int CreatedOwnerId { get; set; } = 77;
        public int GetOwnerRecertCalls { get; private set; }
        public int RecertifyOwnerCalls { get; private set; }
        public int SetOwnerLastRecertCalls { get; private set; }
        public List<object?> NetworkOwnershipVariables { get; } = [];

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == OwnerQueries.getNetworkOwnerships)
            {
                return Task.FromResult((QueryResponseType)(object)new List<NwObjectElement>());
            }

            if (query == OwnerQueries.getRuleOwnerships)
            {
                return Task.FromResult(Activator.CreateInstance<QueryResponseType>());
            }

            if (query == OwnerQueries.newOwner)
            {
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                {
                    ReturnIds = [new ReturnId { NewId = CreatedOwnerId }]
                });
            }

            if (query == OwnerQueries.updateOwner)
            {
                return Task.FromResult((QueryResponseType)(object)new ReturnId
                {
                    UpdatedId = GetIntVariable(variables, "id")
                });
            }

            if (query == OwnerQueries.newNetworkOwnership)
            {
                NetworkOwnershipVariables.Add(variables);
                return Task.FromResult(Activator.CreateInstance<QueryResponseType>());
            }

            if (query == OwnerQueries.deleteOwnerResponsibles
                || query == OwnerQueries.newOwnerResponsibles
                || query == OwnerQueries.newRuleOwnership
                || query == OwnerQueries.deleteRuleOwnership
                || query == OwnerQueries.deleteNetworkOwnership)
            {
                return Task.FromResult(Activator.CreateInstance<QueryResponseType>());
            }

            if (query == ConfigQueries.getConfigItemByKey)
            {
                return Task.FromResult((QueryResponseType)(object)new List<ConfigItem>());
            }

            if (query == RecertQueries.getOwnerRecert)
            {
                GetOwnerRecertCalls++;
                return Task.FromResult((QueryResponseType)(object)new List<OwnerRecertification>());
            }

            if (query == RecertQueries.recertifyOwner)
            {
                RecertifyOwnerCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                {
                    ReturnIds = [new ReturnId { NewIdLong = 1234 }]
                });
            }

            if (query == OwnerQueries.setOwnerLastRecert)
            {
                SetOwnerLastRecertCalls++;
                return Task.FromResult((QueryResponseType)(object)new ReturnId
                {
                    UpdatedId = GetIntVariable(variables, "id")
                });
            }

            throw new NotImplementedException();
        }

        private static int GetIntVariable(object? variables, string name)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(name);
            object? value = property?.GetValue(variables);
            return Convert.ToInt32(value);
        }
    }
}
