using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.DeviceAutoDiscovery;
using FWO.Middleware.Client;
using FWO.Middleware.Server;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsManagementsTest
    {
        private sealed class TestSettingsManagements : SettingsManagements
        {
            protected override AutoDiscoveryBase CreateAutoDiscovery(Management management) => new EmptyAutoDiscovery(management);
        }

        private sealed class EmptyAutoDiscovery : AutoDiscoveryBase
        {
            public EmptyAutoDiscovery(Management management) : base(management, new SimulatedApiConnection(), true) { }

            public override Task<List<Management>> Run(CancellationToken cancellationToken = default)
            {
                return Task.FromResult<List<Management>>([]);
            }
        }

        [Test]
        public async Task OnInitializedAsync_LoadsManagementsDeviceTypesAndCredentialsAndShowsCleanupButton()
        {
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    new Management
                    {
                        Id = 1,
                        Name = $"mgmt{GlobalConst.k_demo}",
                        Hostname = "sample.example.org",
                        Port = 443,
                        DeviceType = new DeviceType { Id = 12, Name = "FortiManager", Version = "7", Manufacturer = "Fortinet", IsManagement = true },
                        ImportCredential = new Credential { Id = 1, Name = "Sample cred" }
                    },
                    new Management
                    {
                        Id = 2,
                        Name = "regular-mgmt",
                        Hostname = "regular.example.org",
                        Port = 8443,
                        DeviceType = new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true },
                        ImportCredential = new Credential { Id = 1, Name = "Sample cred" }
                    }
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true },
                    new DeviceType { Id = 12, Name = "FortiManager", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 1, Name = "Sample cred" }
                ]
            };

            SettingsManagements component = CreateDirectComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getManagementsDetails));
                Assert.That(apiConnection.Queries[1], Is.EqualTo(DeviceQueries.getDeviceTypeDetails));
                Assert.That(apiConnection.Queries[2], Is.EqualTo(DeviceQueries.getCredentials));
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<DeviceType>>(component, "deviceTypes"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(1));
                Assert.That(GetMember<List<Management>>(component, "sampleManagements"), Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component, "showCleanupButton"), Is.True);
            });
        }

        [Test]
        public async Task OnInitializedAsync_ShowsMessageWhenManagementLoadFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                ThrowOnManagementsQuery = true
            };

            SettingsManagements component = CreateDirectComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Fetch managements"));
                Assert.That(messages[0].Message, Is.Empty);
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Refresh_LoadsWithoutSecretsForNonAdminRole()
        {
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, $"mgmt{GlobalConst.k_demo}"),
                    BuildManagement(2, "regular-mgmt")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ]
            };

            SettingsManagements component = CreateDirectComponent(apiConnection, Roles.Auditor);

            await InvokePrivateTask(component, "Refresh");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getManagementDetailsWithoutSecrets));
                Assert.That(apiConnection.Queries[1], Is.EqualTo(DeviceQueries.getDeviceTypeDetails));
                Assert.That(apiConnection.Queries[2], Is.EqualTo(DeviceQueries.getCredentialsWithoutSecrets));
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task OnInitializedAsync_LoadsWithSecretsWhenTokenStoreIsEmpty()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements = [BuildManagement(1, "regular-mgmt")],
                DeviceTypes = [new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }],
                Credentials = [new Credential { Id = 5, Name = "Read cred" }]
            };
            TokenService revokedTokenStore = new(new MockMiddlewareClient(), new MockProtectedSessionStorage());
            await revokedTokenStore.RevokeTokens();

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton(revokedTokenStore);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, (exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            });
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(1)));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries.Take(3), Is.EqualTo(new List<string>
                {
                    DeviceQueries.getManagementsDetails,
                    DeviceQueries.getDeviceTypeDetails,
                    DeviceQueries.getCredentials
                }));
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void RequestDelete_ShowsGuardWhenManagementHasDevices()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsManagements component = CreateDirectComponent(out _, messages);
            Management management = BuildManagement(1, "mgmt-with-devices", devices: [new Device()]);
            SetMember(component, "managements", new List<Management> { management });

            InvokePrivateVoid(component, "RequestDelete", management);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Delete management"));
                Assert.That(messages[0].Message, Is.EqualTo("Management has devices"));
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.False);
            });
        }

        [Test]
        public void RequestDelete_AllowsDeleteWhenManagementIsEmpty()
        {
            SettingsManagements component = CreateDirectComponent(out _);
            Management management = BuildManagement(2, "mgmt-empty");
            SetMember(component, "managements", new List<Management> { management });

            InvokePrivateVoid(component, "RequestDelete", management);

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.True);
                Assert.That(GetMember<string>(component, "deleteMessage"), Does.Contain("mgmt-empty"));
            });
        }

        [Test]
        public async Task Save_ShowsValidationWhenRequiredFieldsMissing()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, $"mgmt{GlobalConst.k_demo}")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ]
            };

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, (exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            });
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(1)));

            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);
            SetMember(component, "actManagement", new Management
            {
                Name = "",
                Hostname = "",
                Port = 443,
                DeviceType = GetMember<List<DeviceType>>(component, "deviceTypes")[0],
                ImportCredential = GetMember<List<Credential>>(component, "credentials")[0]
            });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "Save"));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save management"));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5102")));
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newManagement), Is.EqualTo(0));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.True);
            });
        }

        [Test]
        public async Task Save_ShowsValidationWhenPortIsInvalid()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, $"mgmt{GlobalConst.k_demo}")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ]
            };

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, (exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            });
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(1)));

            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);
            SetMember(component, "actManagement", new Management
            {
                Name = "valid-name",
                Hostname = "valid.example.org",
                Port = 0,
                DeviceType = GetMember<List<DeviceType>>(component, "deviceTypes")[0],
                ImportCredential = GetMember<List<Credential>>(component, "credentials")[0]
            });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "Save"));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5103")));
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newManagement), Is.EqualTo(0));
            });
        }

        [Test]
        public async Task Save_ShowsValidationWhenDuplicateManagementExists()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, "existing-mgmt"),
                    BuildManagement(2, "second-mgmt")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ]
            };

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, (exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            });
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2)));

            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);
            SetMember(component, "managements", new List<Management>
            {
                BuildManagement(1, "existing-mgmt"),
                BuildManagement(2, "second-mgmt")
            });
            SetMember(component, "actManagement", new Management
            {
                Name = "existing-mgmt",
                Hostname = "existing-mgmt.example.org",
                Port = 443,
                ConfigPath = "",
                DeviceType = GetMember<List<DeviceType>>(component, "deviceTypes")[0],
                ImportCredential = GetMember<List<Credential>>(component, "credentials")[0]
            });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "Save"));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo("Duplicate management"));
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newManagement), Is.EqualTo(0));
            });
        }

        [Test]
        public async Task Save_UpdatesExistingManagementSuccessfully()
        {
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, "existing-mgmt"),
                    BuildManagement(2, "second-mgmt")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ],
                UpdateManagementResult = new ReturnId { UpdatedId = 1 }
            };

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2)));

            SetMember(component, "AddMode", false);
            SetMember(component, "EditMode", true);
            SetMember(component, "actManagement", new Management
            {
                Id = 1,
                Name = "existing-mgmt-updated",
                Hostname = "existing-mgmt-updated.example.org",
                Port = 8443,
                DeviceType = GetMember<List<DeviceType>>(component, "deviceTypes")[0],
                ImportCredential = GetMember<List<Credential>>(component, "credentials")[0]
            });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "Save"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateManagement), Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(GetMember<List<Management>>(component, "managements")[0].Name, Is.EqualTo("existing-mgmt-updated"));
            });
        }

        [Test]
        public async Task Save_AddMode_PersistsNewManagementAndClearsEditModes()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingManagementsApiConnection apiConnection = new()
            {
                Managements =
                [
                    BuildManagement(1, $"mgmt{GlobalConst.k_demo}"),
                    BuildManagement(2, "existing-mgmt")
                ],
                DeviceTypes =
                [
                    new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true }
                ],
                Credentials =
                [
                    new Credential { Id = 5, Name = "Read cred" }
                ],
                NewManagementResult = new ReturnIdWrapper
                {
                    ReturnIds = [new ReturnId { NewId = 77 }]
                }
            };

            await using BunitContext context = CreateContext();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, (exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            });
            SettingsManagements component = wrapper.FindComponent<SettingsManagements>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2)));

            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);
            SetMember(component, "actManagement", new Management
            {
                Name = "new-management",
                Uid = "new-management",
                Hostname = "new-management.example.org",
                Port = 443,
                DeviceType = GetMember<List<DeviceType>>(component, "deviceTypes")[0],
                ImportCredential = GetMember<List<Credential>>(component, "credentials")[0],
                DebugLevel = 3
            });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "Save"));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newManagement), Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.False);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(3));
                Assert.That(GetMember<List<Management>>(component, "managements")[2].Id, Is.EqualTo(77));
            });
        }

        private static readonly Credential kReadCredential = new() { Id = 1, Name = "read-cred", ImportUser = "reader", Secret = "secret" };
        private static readonly Credential kWriteCredential = new() { Id = 2, Name = "write-cred", ImportUser = "writer", Secret = "secret" };

        [Test]
        public async Task Page_ListsManagementsWithTheirHostsCredentialsAndActions()
        {
            await using BunitContext context = CreatePageContext(CreatePageApiConnection(), Roles.Admin, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsManagements> page = RenderPage(context, []);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr"), Has.Count.EqualTo(8));
                Assert.That(FindManagementRow(page, "dummy").InnerHtml, Does.Contain("<p>-</p>"));
                Assert.That(FindManagementRow(page, "regular").TextContent, Does.Contain("regular.example.org").And.Contain("read-cred"));
                Assert.That(FindManagementRow(page, "adom").TextContent, Does.Contain("fmg"));
                Assert.That(FindRowButtons(page, "fmg", userConfig.GetText("autodiscover")), Has.Count.EqualTo(1));
                Assert.That(FindRowButtons(page, "regular", userConfig.GetText("autodiscover")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_EditShowsTheFieldsOfEachDeviceType()
        {
            await using BunitContext context = CreatePageContext(CreatePageApiConnection(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, []);

            await ClickRowButton(page, "adom", userConfig.GetText("edit"));
            string adomForm = page.Find(".modal-body").InnerHtml;
            List<string> dropdownIds = [.. page.FindAll(".modal-body input[id^='dropdown-input-']").Select(input => input.Id!)];
            List<string> openedMarkups = [];
            foreach (string dropdownId in dropdownIds)
            {
                await page.InvokeAsync(() => page.Find($"#{dropdownId}").Focus());
                openedMarkups.Add(page.Find(".modal-body").InnerHtml);
            }
            await page.InvokeAsync(() => page.Find(".popup-close").Click());

            string dummyForm = await OpenEditForm(page, "dummy", userConfig);
            string azureForm = await OpenEditForm(page, "azure", userConfig);
            string regularForm = await OpenEditForm(page, "regular", userConfig);
            string fortiManagerForm = await OpenEditForm(page, "fmg", userConfig);

            Assert.Multiple(() =>
            {
                Assert.That(adomForm, Does.Contain(userConfig.GetText("super_manager")).And.Contain("ext-adom"));
                Assert.That(dropdownIds, Has.Count.EqualTo(4));
                Assert.That(openedMarkups[0], Does.Contain("FortiManager"));
                Assert.That(openedMarkups[1], Does.Contain("write-cred"));
                Assert.That(openedMarkups[2], Does.Contain("read-cred"));
                Assert.That(openedMarkups[3], Does.Contain("fmg"));
                Assert.That(page.FindAll(".modal-body"), Is.Empty);
                Assert.That(dummyForm, Does.Not.Contain(userConfig.GetText("hostname")));
                Assert.That(azureForm, Does.Contain(userConfig.GetText("cloud_sub_id")).And.Contain(userConfig.GetText("cloud_tenant_id")));
                Assert.That(regularForm, Does.Contain(userConfig.GetText("hostname")).And.Contain(userConfig.GetText("domain_uid")));
                Assert.That(fortiManagerForm, Does.Not.Contain(userConfig.GetText("domain_uid")));
            });
        }

        [Test]
        public async Task Page_AddAndClone_SaveNewManagements()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.NewManagementResult = new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 21 }] };
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, messages);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_new_management")).Single().Click());
            SetFormInput(page, userConfig.GetText("name") + "*:", "new-mgmt");
            SetFormInput(page, userConfig.GetText("hostname") + "*:", "new.example.org");
            SetFormInput(page, userConfig.GetText("port") + "*:", "8443");
            page.Find(".modal-body textarea").Change("added");
            page.FindAll(".modal-body input[type='text']").Single(input => input.ParentElement!.PreviousElementSibling?.TextContent.Trim() == userConfig.GetText("id") + ":"
                && input.ParentElement.ParentElement!.TextContent.Contains(userConfig.GetText("ext_mgt_data"))).Change("ext-new");
            page.Find("#managementImportDisabled").Change(false);
            page.Find("#managementHideInUi").Change(true);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(page.FindAll(".modal-body"), Is.Empty);
                Assert.That(FindManagementRow(page, "new-mgmt").TextContent, Does.Contain("21"));
                Assert.That(GetStringVariable(apiConnection, DeviceQueries.newManagement, "extMgtData"), Does.Contain("ext-new"));
            });

            await ClickRowButton(page, "regular", userConfig.GetText("clone"));
            SetFormInput(page, userConfig.GetText("name") + "*:", "  regular-copy  ");
            SetFormInput(page, userConfig.GetText("hostname") + "*:", "copy.example.org");
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Message, Is.EqualTo(userConfig.GetText("U0001")));
                Assert.That(page.FindAll("tbody tr").Count(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == "regular-copy"), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_SaveFailureAndAddWithoutTypes_AreHandled()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.ThrowOnSave = true;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, messages);

            await ClickRowButton(page, "regular", userConfig.GetText("edit"));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Title, Is.EqualTo(userConfig.GetText("save_management")));
                Assert.That(messages.Single().Exception, Is.InstanceOf<InvalidOperationException>());
                Assert.That(page.FindAll(".modal-body"), Has.Count.EqualTo(1));
            });

            await using BunitContext emptyContext = CreatePageContext(new RecordingManagementsApiConnection(), Roles.Auditor, out _);
            IRenderedComponent<SettingsManagements> emptyPage = RenderPage(emptyContext, []);
            await emptyPage.InvokeAsync(() => FindButtons(emptyPage, userConfig.GetText("add_new_management")).Single().Click());

            Assert.That(FindButtons(emptyPage, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task Page_DeleteAndSampleCleanup_RemoveTheConfirmedManagements()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.DeleteEchoesId = true;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, messages);

            await ClickRowButton(page, "regular", userConfig.GetText("delete"));
            Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5101") + "regular?"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());
            Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5102")));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr").Any(row => row.TextContent.Contains("regular.example.org")), Is.False);
                Assert.That(page.FindAll("tbody tr").Any(row => row.TextContent.Contains(GlobalConst.k_demo)), Is.False);
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Is.Empty);
            });

            apiConnection.ThrowOnDelete = true;
            await ClickRowButton(page, "dummy", userConfig.GetText("delete"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Title, Is.EqualTo(userConfig.GetText("delete_management")));
                Assert.That(page.FindAll("tbody tr").Count(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == "dummy"), Is.EqualTo(1));
                Assert.That(page.FindComponent<InProgress>().Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task Page_AutoDiscover_ShowsTheFoundChangesAndRefreshesWhenClosed()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = context.Render<TestSettingsManagements>(parameters =>
            {
                parameters.AddCascadingValue((Action<Exception?, string, string, bool>)((exception, title, message, isError) => messages.Add((exception, title, message, isError))));
                parameters.AddCascadingValue(context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync());
            });

            await ClickRowButton(page, "mds", userConfig.GetText("autodiscover"));
            Stub<AutoDiscovery> discovery = page.FindComponent<Stub<AutoDiscovery>>().Instance;
            int loadsBeforeClosing = apiConnection.Queries.Count(query => query == DeviceQueries.getCredentials);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(discovery.Parameters.Get(p => p.Display), Is.True);
                Assert.That(discovery.Parameters.Get(p => p.Actions), Is.Empty);
                Assert.That(GetStringVariable(apiConnection, MonitorQueries.addAutodiscoveryLogEntry, "description"), Is.EqualTo(userConfig.GetText("found_no_changes")));
            });

            await page.InvokeAsync(() => discovery.Parameters.Get(p => p.Closing).InvokeAsync(true));

            Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.getCredentials), Is.EqualTo(loadsBeforeClosing + 1));
        }

        [Test]
        public async Task Page_AutoDiscover_ReportsUnsupportedTypesAndFailedLogins()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            Management azureManagement = apiConnection.Managements.Single(management => management.Name == "azure");
            azureManagement.CloudTenantId = "tenant";
            azureManagement.CloudSubscriptionId = "subscription";
            azureManagement.ConfigPath = "resource-group";
            azureManagement.ImportCredential = new Credential(kReadCredential) { ImportUser = "" };
            apiConnection.ThrowOnLogEntry = true;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, messages);

            await ClickRowButton(page, "legacy-mds", userConfig.GetText("autodiscover"));
            apiConnection.ThrowOnLogEntry = false;
            apiConnection.LogEntryWithoutIds = true;
            // Azure rejects the empty client id before opening a network connection.
            await page.InvokeAsync(() => FindRowButtons(page, "azure", userConfig.GetText("autodiscover")).Single().ClickAsync(new MouseEventArgs()));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Title), Is.EqualTo(new List<string> { userConfig.GetText("autodiscovery"), userConfig.GetText("E5295") }));
                Assert.That(messages[0].Exception, Is.InstanceOf<NotSupportedException>());
                Assert.That(messages[1].Exception, Is.InstanceOf<MailKit.Security.AuthenticationException>());
                Assert.That(messages[1].Message, Is.EqualTo(userConfig.GetText("E5294")));
                Assert.That(page.FindComponent<Stub<AutoDiscovery>>().Instance.Parameters.Get(p => p.Display), Is.False);
                Assert.That(page.FindComponent<InProgress>().Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task Page_SaveWithInvalidDebugLevelOrLegacyNameWithSpace_IsRejected()
        {
            RecordingManagementsApiConnection apiConnection = CreatePageApiConnection();
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsManagements> page = RenderPage(context, messages);

            await ClickRowButton(page, "regular", userConfig.GetText("edit"));
            SetFormInput(page, userConfig.GetText("debug_level") + " (0-9):", "12");
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());
            // the device type dropdown offers no legacy type here, so the check gets a legacy management directly
            Management legacyManagement = new()
            {
                Name = "legacy mgmt",
                Hostname = "legacy.example.org",
                Port = 443,
                DeviceType = new DeviceType { Id = 7, Name = "Check Point", Manufacturer = "Check Point" }
            };
            bool legacyAccepted = (bool)typeof(SettingsManagements).GetMethod("CheckValues", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(page.Instance, [legacyManagement, "check"])!;

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(new List<string> { userConfig.GetText("E5104"), userConfig.GetText("E5109") }));
                Assert.That(legacyAccepted, Is.False);
                Assert.That(apiConnection.Queries, Does.Not.Contain(DeviceQueries.updateManagement));
            });
        }

        private static async Task<string> OpenEditForm(IRenderedComponent<SettingsManagements> page, string managementName, SimulatedUserConfig userConfig)
        {
            await ClickRowButton(page, managementName, userConfig.GetText("edit"));
            string form = page.Find(".modal-body").InnerHtml;
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());
            return form;
        }

        private static BunitContext CreatePageContext(RecordingManagementsApiConnection apiConnection, string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the autodiscovery result popup and the danger zone have tests of their own
            context.ComponentFactories.AddStub<AutoDiscovery>();
            context.ComponentFactories.AddStub<TestManagementResetZone>();
            userConfig = new() { ModIconify = false };
            userConfig.User.DbId = 7;
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            return context;
        }

        private static IRenderedComponent<SettingsManagements> RenderPage(
            BunitContext context,
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, isError) => messages.Add((exception, title, message, isError));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsManagements>(parameters =>
            {
                parameters.AddCascadingValue(displayMessage);
                parameters.AddCascadingValue(authState);
            });
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsManagements> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static IElement FindManagementRow(IRenderedComponent<SettingsManagements> page, string managementName)
        {
            // the name is the third column, after the actions and the id
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == managementName);
        }

        private static List<IElement> FindRowButtons(IRenderedComponent<SettingsManagements> page, string managementName, string text)
        {
            return [.. FindManagementRow(page, managementName).QuerySelectorAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static async Task ClickRowButton(IRenderedComponent<SettingsManagements> page, string managementName, string buttonText)
        {
            await page.InvokeAsync(() => FindRowButtons(page, managementName, buttonText).Single().Click());
        }

        private static void SetFormInput(IRenderedComponent<SettingsManagements> page, string labelText, string value)
        {
            page.FindAll(".modal-body .form-group.row")
                .Single(row => row.QuerySelector("label")?.TextContent.Trim() == labelText)
                .QuerySelector("input")!.Change(value);
        }

        private static string? GetStringVariable(RecordingManagementsApiConnection apiConnection, string query, string name)
        {
            object? variables = apiConnection.Variables[apiConnection.Queries.LastIndexOf(query)];
            return variables?.GetType().GetProperty(name)?.GetValue(variables)?.ToString();
        }

        /// <summary>
        /// Managements of each kind the page distinguishes: a sample, a regular and a dummy router management, an ADOM
        /// below a FortiManager, Check Point MDS that can be discovered offline or not at all, and an Azure management.
        /// </summary>
        private static RecordingManagementsApiConnection CreatePageApiConnection()
        {
            DeviceType fortiGate = new() { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true };
            DeviceType fortiAdom = new() { Id = 11, Name = "FortiADOM", Version = "7", Manufacturer = "Fortinet", IsManagement = true };
            DeviceType fortiManager = new() { Id = 12, Name = "FortiManager", Version = "7", Manufacturer = "Fortinet", IsManagement = true };
            // the discovery of this name needs no login
            DeviceType checkPointMds = new() { Id = 13, Name = "CheckPoint", Version = "R8x", Manufacturer = "Check Point", IsManagement = true };
            DeviceType dummyRouter = new() { Id = 14, Name = "DummyRouter", Version = "1", Manufacturer = "DummyRouter", IsManagement = true };
            DeviceType azure = new() { Id = DeviceType.kAzureManagementTypeId, Name = "Azure", Version = "1", Manufacturer = "Microsoft", IsManagement = true };
            return new RecordingManagementsApiConnection
            {
                Managements =
                [
                    new() { Id = 1, Name = $"sample{GlobalConst.k_demo}", Hostname = "sample.example.org", Port = 443, DeviceType = fortiGate, ImportCredential = kReadCredential },
                    new() { Id = 2, Name = "regular", Hostname = "regular.example.org", Port = 443, DeviceType = fortiGate, ImportCredential = kReadCredential, ExportCredential = kWriteCredential, DebugLevel = 3 },
                    new() { Id = 3, Name = "dummy", Hostname = "", DeviceType = dummyRouter, ImportCredential = kReadCredential },
                    new() { Id = 4, Name = "adom", Hostname = "adom.example.org", Port = 443, DeviceType = fortiAdom, ImportCredential = kReadCredential, SuperManagerId = 5,
                        ExtMgtData = """{"id":"ext-adom","name":"Adom"}""" },
                    new() { Id = 5, Name = "fmg", Hostname = "127.0.0.1", Port = 1, DeviceType = fortiManager, ImportCredential = kReadCredential },
                    new() { Id = 6, Name = "mds", Hostname = "mds.example.org", Port = 443, DeviceType = checkPointMds, ImportCredential = kReadCredential },
                    new() { Id = 7, Name = "legacy-mds", Hostname = "legacy.example.org", Port = 443, ImportCredential = kReadCredential,
                        DeviceType = new DeviceType { Id = 13, Name = "Legacy MDS", Manufacturer = "Check Point", IsManagement = true } },
                    new() { Id = 8, Name = "azure", Hostname = "management.azure.com", Port = 443, DeviceType = azure, ImportCredential = kReadCredential }
                ],
                DeviceTypes = [fortiGate, fortiAdom, fortiManager, checkPointMds, dummyRouter, azure],
                Credentials = [kReadCredential, kWriteCredential]
            };
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            return context;
        }

        private static SimulatedUserConfig CreateUserConfig(string role)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.DbId = 7;
            userConfig.User.Roles = [role];
            return userConfig;
        }

        private static SettingsManagements CreateDirectComponent(RecordingManagementsApiConnection apiConnection, string role, List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null)
        {
            SettingsManagements component = new();
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "userConfig", new SimulatedUserConfig
            {
                User =
                {
                    DbId = 7,
                    Roles = [role]
                }
            });
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages?.Add((exception, title, message, isError));
            }));
            return component;
        }

        private static SettingsManagements CreateDirectComponent(out RecordingManagementsApiConnection apiConnection, List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null)
        {
            apiConnection = new RecordingManagementsApiConnection();
            return CreateDirectComponent(apiConnection, Roles.Admin, messages);
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(BunitContext context, Action<Exception?, string, string, bool>? displayMessageInUi = null)
        {
            Action<Exception?, string, string, bool> callback = displayMessageInUi ?? ((_, _, _, _) => { });
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, callback)
                    .AddChildContent<SettingsManagements>()));
        }

        private static Management BuildManagement(int id, string name, Device[]? devices = null)
        {
            return new Management
            {
                Id = id,
                Name = name,
                Hostname = $"{name}.example.org",
                Port = 443,
                DeviceType = new DeviceType { Id = 10, Name = "FortiGate", Version = "7", Manufacturer = "Fortinet", IsManagement = true },
                ImportCredential = new Credential { Id = 5, Name = "Read cred" },
                Devices = devices ?? []
            };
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

        private static void InvokePrivateVoid(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = FindPrivateMethod(instance.GetType(), methodName, args);
            method.Invoke(instance, args);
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
                    object? arg = args[i];
                    Type parameterType = parameters[i].ParameterType;
                    if (arg == null)
                    {
                        if (parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) == null)
                        {
                            matches = false;
                            break;
                        }
                    }
                    else if (!parameterType.IsAssignableFrom(arg.GetType()))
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

        private sealed class EmptyStringLocalizer<T> : IStringLocalizer<T>
        {
            public LocalizedString this[string name] => new(name, name, resourceNotFound: true);

            public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments), resourceNotFound: true);

            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];

        }

        private sealed class RecordingManagementsApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<object?> Variables { get; } = [];
            public List<Management> Managements { get; set; } = [];
            public List<DeviceType> DeviceTypes { get; set; } = [];
            public List<Credential> Credentials { get; set; } = [];
            public ReturnIdWrapper NewManagementResult { get; set; } = new();
            public ReturnId UpdateManagementResult { get; set; } = new();
            public ReturnId DeleteManagementResult { get; set; } = new();
            public bool ThrowOnManagementsQuery { get; set; }
            public bool ThrowOnSave { get; set; }
            public bool ThrowOnDelete { get; set; }
            public bool DeleteEchoesId { get; set; }
            public bool ThrowOnLogEntry { get; set; }
            public bool LogEntryWithoutIds { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                Variables.Add(variables);

                if (ThrowOnManagementsQuery && query == DeviceQueries.getManagementsDetails)
                {
                    throw new InvalidOperationException("management load failed");
                }

                if ((ThrowOnSave && (query == DeviceQueries.newManagement || query == DeviceQueries.updateManagement))
                    || (ThrowOnDelete && query == DeviceQueries.deleteManagement)
                    || (ThrowOnLogEntry && query == MonitorQueries.addAutodiscoveryLogEntry))
                {
                    throw new InvalidOperationException("management write failed");
                }

                if (DeleteEchoesId && query == DeviceQueries.deleteManagement)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { DeletedId = Convert.ToInt32(variables!.GetType().GetProperty("id")!.GetValue(variables)) });
                }

                if (LogEntryWithoutIds && query == MonitorQueries.addAutodiscoveryLogEntry)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper());
                }

                if ((query == DeviceQueries.getManagementsDetails || query == DeviceQueries.getManagementDetailsWithoutSecrets) &&
                    typeof(QueryResponseType) == typeof(List<Management>))
                {
                    return Task.FromResult((QueryResponseType)(object)Managements.Select(item => new Management(item)).ToList());
                }

                if (query == DeviceQueries.getDeviceTypeDetails && typeof(QueryResponseType) == typeof(List<DeviceType>))
                {
                    return Task.FromResult((QueryResponseType)(object)DeviceTypes.Select(item => new DeviceType(item)).ToList());
                }

                if ((query == DeviceQueries.getCredentials || query == DeviceQueries.getCredentialsWithoutSecrets) &&
                    typeof(QueryResponseType) == typeof(List<Credential>))
                {
                    return Task.FromResult((QueryResponseType)(object)Credentials.Select(item => new Credential(item)).ToList());
                }

                if (query == DeviceQueries.getDeviceDetails && typeof(QueryResponseType) == typeof(List<Device>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<Device>());
                }

                if (query == DeviceQueries.newManagement && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    return Task.FromResult((QueryResponseType)(object)NewManagementResult);
                }

                if (query == DeviceQueries.updateManagement && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)UpdateManagementResult);
                }

                if (query == DeviceQueries.deleteManagement && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)DeleteManagementResult);
                }

                if (query == MonitorQueries.addAutodiscoveryLogEntry && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [] });
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
