using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Generic;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Reflection;
using System.Linq;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsResponsiblesTest
    {
        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(SettingsResponsibles).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(SettingsResponsibles).FullName, name);
        }

        private static void SetPrivateField<T>(SettingsResponsibles component, string fieldName, T value)
        {
            FieldInfo? field = typeof(SettingsResponsibles).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsResponsibles).FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        private static T GetPrivateField<T>(SettingsResponsibles component, string fieldName)
        {
            FieldInfo? field = typeof(SettingsResponsibles).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsResponsibles).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static void SetInjectedUserConfig(SettingsResponsibles component, UserConfig userConfig)
        {
            PropertyInfo? prop = typeof(SettingsResponsibles).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.PropertyType == typeof(UserConfig));
            if (prop == null)
            {
                throw new MissingMemberException(typeof(SettingsResponsibles).FullName, "userConfig");
            }
            prop.SetValue(component, userConfig);
        }

        private static void SetInjectedApiConnection(SettingsResponsibles component, ApiConnection apiConnection)
        {
            PropertyInfo? prop = typeof(SettingsResponsibles).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.PropertyType == typeof(ApiConnection));
            if (prop == null)
            {
                throw new MissingMemberException(typeof(SettingsResponsibles).FullName, "apiConnection");
            }
            prop.SetValue(component, apiConnection);
        }

        [TestCase(Roles.Auditor, false)]
        [TestCase(Roles.Admin, true)]
        public void Render_EditOpensForAdminAndAuditorButOnlyAdminCanWrite(string role, bool writeAllowed)
        {
            using BunitContext context = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 20, Name = "Old", Active = false, SortOrder = 20 });
            EditOwnerTestUserConfig userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));

            IRenderedComponent<SettingsResponsibles> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsResponsibles>()).FindComponent<SettingsResponsibles>();

            page.WaitForAssertion(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("add_responsible_type")).Single().HasAttribute("disabled"), Is.False);
                Assert.That(FindButtons(page, userConfig.GetText("edit")).All(button => !button.HasAttribute("disabled")), Is.True);
                Assert.That(FindButtons(page, userConfig.GetText("delete")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
                Assert.That(FindButtons(page, userConfig.GetText("reactivate")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
            });

            FindButtons(page, userConfig.GetText("edit"))[0].Click();

            page.WaitForAssertion(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.True);
                Assert.That(FindButtons(page, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
            });
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsResponsibles> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        [Test]
        public async Task RequestDeleteResponsibleType_UsesDeactivateMessage_WhenTypeIsInUseAndActive()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.InUseTypeIds.Add(10);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            Task task = (Task)GetPrivateMethod("RequestDeleteResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]])!;
            await task;

            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.True);
            string message = GetPrivateField<string>(component, "deleteTypeMessage");
            Assert.That(message, Does.Contain("Main"));
            Assert.That(message.ToLowerInvariant(), Does.StartWith("deactivate"));
        }

        [Test]
        public async Task DeleteResponsibleType_Deactivates_WhenTypeIsInUse()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 11, Name = "Supporting", Active = true, SortOrder = 20 };
            apiConn.ResponsibleTypes.Add(type);
            apiConn.InUseTypeIds.Add(11);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "actType", new OwnerResponsibleType
            {
                Id = type.Id,
                Name = type.Name,
                Active = type.Active,
                SortOrder = type.SortOrder,
                AllowModelling = type.AllowModelling,
                AllowRecertification = type.AllowRecertification
            });
            SetPrivateField(component, "DeleteTypeMode", true);

            Task task = (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(component, null)!;
            await task;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.DeleteCalls, Is.EqualTo(0));
            Assert.That(apiConn.ResponsibleTypes.First(t => t.Id == 11).Active, Is.False);
            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.False);
        }

        [Test]
        public async Task DeleteResponsibleType_Deletes_WhenTypeIsNotInUse()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 12, Name = "Escalation", Active = true, SortOrder = 30 };
            apiConn.ResponsibleTypes.Add(type);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "actType", new OwnerResponsibleType
            {
                Id = type.Id,
                Name = type.Name,
                Active = type.Active,
                SortOrder = type.SortOrder,
                AllowModelling = type.AllowModelling,
                AllowRecertification = type.AllowRecertification
            });
            SetPrivateField(component, "DeleteTypeMode", true);

            Task task = (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(component, null)!;
            await task;

            Assert.That(apiConn.DeleteCalls, Is.EqualTo(1));
            Assert.That(apiConn.UpdateCalls, Is.EqualTo(0));
            Assert.That(apiConn.ResponsibleTypes.Any(t => t.Id == 12), Is.False);
            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.False);
        }

        [Test]
        public async Task ReactivateResponsibleType_UpdatesActiveFlag()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 13, Name = "Optional", Active = false, SortOrder = 40 };
            apiConn.ResponsibleTypes.Add(type);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            Task task = (Task)GetPrivateMethod("ReactivateResponsibleType").Invoke(component, [type])!;
            await task;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.ResponsibleTypes.First(t => t.Id == 13).Active, Is.True);
        }

        private static SettingsResponsiblesTestApiConn CreateGenericApi()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10, AllowRecertification = true });
            apiConn.GenericKeyConfigs.Add(new GenericKeyConfig { DevTypId = 1001, DeviceType = new DeviceType { Name = "Skyhigh Web Gateway", Version = "12ff" } });
            apiConn.GenericKeyConfigs.Add(new GenericKeyConfig { DevTypId = 1002 });
            apiConn.GenericDevTypes.Add(new GenericRecertDevType { OwnerResponsibleTypeId = 10, DevTypId = 1001 });
            return apiConn;
        }

        [Test]
        public async Task EditResponsibleType_PreselectsAndSavesGenericDevTypes()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            IEnumerable<GenericKeyConfig> preselected = GetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes");
            SetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes", [.. apiConn.GenericKeyConfigs]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            object? variables = apiConn.SetDevTypeCalls.Single();
            List<object> devTypes = (List<object>)variables!.GetType().GetProperty("devTypes")!.GetValue(variables)!;
            Assert.Multiple(() =>
            {
                Assert.That(preselected.Select(keyConfig => keyConfig.DevTypId), Is.EqualTo([1001]));
                Assert.That(variables.GetType().GetProperty("ownerResponsibleTypeId")!.GetValue(variables), Is.EqualTo(10));
                Assert.That(devTypes, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task SaveResponsibleType_WithoutGenericRecertificationModuleKeepsAssignments()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig { AvailableModules = "[1,2,3,4,5,6]" });
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<GenericKeyConfig>>(component, "genericDevTypes"), Is.Empty);
                Assert.That(GetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes"), Is.Empty);
                Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
                Assert.That(apiConn.SetDevTypeCalls, Is.Empty);
            });
        }

        [Test]
        public async Task SaveResponsibleType_WithoutGenericDeviceTypesWritesNoAssignments()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true });
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetDevTypeCalls, Is.Empty);
        }

        [Test]
        public async Task Page_ShowsGenericDevTypesOfResponsibleTypes()
        {
            await using BunitContext context = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            EditOwnerTestUserConfig userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [Roles.Admin];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));

            IRenderedComponent<SettingsResponsibles> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsResponsibles>()).FindComponent<SettingsResponsibles>();

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Skyhigh Web Gateway 12ff")));
        }
    }

    internal sealed class SettingsResponsiblesTestApiConn : SimulatedApiConnection
    {
        public List<OwnerResponsibleType> ResponsibleTypes { get; } = [];
        public HashSet<int> InUseTypeIds { get; } = [];
        public List<GenericKeyConfig> GenericKeyConfigs { get; } = [];
        public List<GenericRecertDevType> GenericDevTypes { get; } = [];
        public List<object?> SetDevTypeCalls { get; } = [];
        public int UpdateCalls { get; private set; }
        public int DeleteCalls { get; private set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == OwnerQueries.getOwnersForResponsibleType)
            {
                int typeId = GetAnonymousInt(variables, "responsibleTypeId");
                List<FwoOwner> owners = InUseTypeIds.Contains(typeId) ? [new FwoOwner { Id = 1 }] : [];
                return Task.FromResult((QueryResponseType)(object)owners);
            }

            if (query == OwnerQueries.updateOwnerResponsibleType)
            {
                ++UpdateCalls;
                int typeId = GetAnonymousInt(variables, "id");
                bool active = GetAnonymousBool(variables, "active");
                OwnerResponsibleType? type = ResponsibleTypes.FirstOrDefault(t => t.Id == typeId);
                if (type != null)
                {
                    type.Active = active;
                    type.Name = GetAnonymousString(variables, "name");
                    type.SortOrder = GetAnonymousInt(variables, "sort_order");
                    type.AllowModelling = GetAnonymousBool(variables, "allow_modelling");
                    type.AllowRecertification = GetAnonymousBool(variables, "allow_recertification");
                }
                return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedId = typeId });
            }

            if (query == OwnerQueries.deleteOwnerResponsibleType)
            {
                ++DeleteCalls;
                int typeId = GetAnonymousInt(variables, "id");
                ResponsibleTypes.RemoveAll(type => type.Id == typeId);
                ReturnIdWrapper wrapper = new()
                {
                    ReturnIds = [new ReturnId { DeletedId = typeId }]
                };
                return Task.FromResult((QueryResponseType)(object)wrapper);
            }

            if (query == OwnerQueries.getOwnerResponsibleTypes)
            {
                List<OwnerResponsibleType> copy = [.. ResponsibleTypes
                    .Select(type => new OwnerResponsibleType
                    {
                        Id = type.Id,
                        Name = type.Name,
                        Active = type.Active,
                        SortOrder = type.SortOrder,
                        AllowModelling = type.AllowModelling,
                        AllowRecertification = type.AllowRecertification
                    })];
                return Task.FromResult((QueryResponseType)(object)copy);
            }

            if (query == GenericQueries.getGenericKeyConfigs)
            {
                return Task.FromResult((QueryResponseType)(object)GenericKeyConfigs);
            }

            if (query == GenericQueries.getGenericRecertDevTypes)
            {
                return Task.FromResult((QueryResponseType)(object)GenericDevTypes);
            }

            if (query == GenericQueries.setGenericRecertDevTypes)
            {
                SetDevTypeCalls.Add(variables);
                return Task.FromResult((QueryResponseType)new object());
            }

            throw new NotImplementedException($"Query not implemented in SettingsResponsibles test api: {query}");
        }

        private static int GetAnonymousInt(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value is int intValue ? intValue : 0;
        }

        private static bool GetAnonymousBool(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value is bool boolValue && boolValue;
        }

        private static string GetAnonymousString(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value as string ?? "";
        }

        private static object? GetAnonymousValue(object? variables, string propertyName)
        {
            if (variables == null)
            {
                return null;
            }
            PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            return property?.GetValue(variables);
        }
    }
}
