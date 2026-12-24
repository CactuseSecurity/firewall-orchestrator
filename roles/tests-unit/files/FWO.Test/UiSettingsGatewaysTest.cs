using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Middleware.Server;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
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
    internal class UiSettingsGatewaysTest
    {
        [Test]
        public async Task OnInitializedAsync_LoadsDevicesTypesAndManagementsForAdmin()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getDeviceDetails));
                Assert.That(apiConnection.Queries[1], Is.EqualTo(DeviceQueries.getDeviceTypeDetails));
                Assert.That(apiConnection.Queries[2], Is.EqualTo(DeviceQueries.getManagementsDetails));
                Assert.That(GetMember<List<Device>>(component, "devices"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<DeviceType>>(component, "deviceTypes"), Has.Count.EqualTo(3));
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task OnInitializedAsync_LoadsWithoutSecretsForAuditor()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();

            SettingsGateways component = CreateComponent(apiConnection, Roles.Auditor);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getDeviceDetails));
                Assert.That(apiConnection.Queries[1], Is.EqualTo(DeviceQueries.getDeviceTypeDetails));
                Assert.That(apiConnection.Queries[2], Is.EqualTo(DeviceQueries.getManagementDetailsWithoutSecrets));
                Assert.That(GetMember<List<Management>>(component, "managements"), Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void SettingsGateways_DoesNotDependOnTheTokenStore()
        {
            bool injectsTokenService = typeof(SettingsGateways)
                .GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
                .Any(property => property.PropertyType == typeof(TokenService));

            Assert.That(injectsTokenService, Is.False);
        }

        [Test]
        public async Task OnInitializedAsync_ShowsMessageWhenDeviceLoadFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.ThrowOnDeviceQuery = true;

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Fetch gateways"));
                Assert.That(messages[0].Message, Is.Empty);
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void Edit_SwitchesDeviceTypeToMatchingManufacturer()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            SetMember(component, "deviceTypes", new List<DeviceType>
            {
                BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                BuildDeviceType(12, "FortiManager", "7", "Fortinet"),
                BuildDeviceType(20, "Cisco FTD", "7", "Cisco")
            });
            SetMember(component, "managements", new List<Management>
            {
                BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                BuildManagement(2, "cisco-mgr", 20, "Cisco")
            });

            Device device = new()
            {
                Id = 99,
                Name = "gateway99",
                Uid = "gateway99",
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                DeviceType = BuildDeviceType(20, "Cisco FTD", "7", "Cisco")
            };

            InvokePrivateVoid(component, "Edit", device);

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
                Assert.That(GetMember<Device>(component, "actDevice").DeviceType.Id, Is.EqualTo(10));
            });
        }

        [Test]
        public void Add_PreparesNewGatewayFromFirstEntries()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            SetMember(component, "deviceTypes", new List<DeviceType>
            {
                BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                BuildDeviceType(12, "FortiManager", "7", "Fortinet")
            });
            SetMember(component, "managements", new List<Management>
            {
                BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            InvokePrivateVoid(component, "Add");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "AddMode"), Is.True);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
                Assert.That(GetMember<Device>(component, "actDevice").DeviceType.Id, Is.EqualTo(10));
                Assert.That(GetMember<Device>(component, "actDevice").Management.Id, Is.EqualTo(1));
            });
        }

        [Test]
        public void Clone_CreatesEditableCopyWithResetId()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            SetMember(component, "deviceTypes", new List<DeviceType>
            {
                BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                BuildDeviceType(20, "Cisco FTD", "7", "Cisco")
            });
            SetMember(component, "managements", new List<Management>
            {
                BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                BuildManagement(2, "cisco-mgr", 20, "Cisco")
            });

            Device device = new()
            {
                Id = 44,
                Name = "clone-me",
                Uid = "clone-me",
                Management = BuildManagement(2, "cisco-mgr", 20, "Cisco"),
                DeviceType = BuildDeviceType(20, "Cisco FTD", "7", "Cisco")
            };

            InvokePrivateVoid(component, "Clone", device);

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "AddMode"), Is.True);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
                Assert.That(GetMember<Device>(component, "actDevice").Id, Is.EqualTo(0));
                Assert.That(GetMember<Device>(component, "actDevice").Name, Is.EqualTo("clone-me"));
            });
        }

        [Test]
        public async Task Save_ShowsValidationWhenNameMissing()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actDevice", new Device
            {
                Name = "",
                Uid = "gateway-new",
                DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save gateway"));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5102")));
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newDevice), Is.EqualTo(0));
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateDevice), Is.EqualTo(0));
            });
        }

        [Test]
        public async Task Save_AllowsLegacyGatewayNameWithSpaces()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.NewDeviceResult = new ReturnIdWrapper
            {
                ReturnIds = new ReturnId[] { new ReturnId { NewId = 88 } }
            };
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actDevice", new Device
            {
                Name = "legacy gateway",
                Uid = "legacy-gateway",
                DeviceType = BuildDeviceType(7, "Check Point", "R77", "Check Point"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newDevice), Is.EqualTo(1));
                Assert.That(GetMember<List<Device>>(component, "devices"), Has.Count.EqualTo(3));
                Assert.That(GetMember<List<Device>>(component, "devices")[2].Id, Is.EqualTo(88));
            });
        }

        [Test]
        public async Task Save_AddMode_PersistsGatewayAndAddsTenantLink()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.NewDeviceResult = new ReturnIdWrapper
            {
                ReturnIds = new ReturnId[] { new ReturnId { NewId = 77 } }
            };

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actDevice", new Device
            {
                Name = "new-gateway",
                Uid = "new-gateway",
                DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                ImportDisabled = false,
                HideInUi = false
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.newDevice), Is.EqualTo(1));
                Assert.That(apiConnection.Queries.Count(query => query == AuthQueries.addDeviceToTenant), Is.EqualTo(1));
                Assert.That(GetMember<List<Device>>(component, "devices"), Has.Count.EqualTo(3));
                Assert.That(GetMember<List<Device>>(component, "devices")[2].Id, Is.EqualTo(77));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.False);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
            });
        }

        [Test]
        public async Task Save_AddMode_ShowsMessageWhenInsertFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.NewDeviceResult = new ReturnIdWrapper
            {
                ReturnIds = null
            };

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actDevice", new Device
            {
                Name = "new-gateway",
                Uid = "new-gateway",
                DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save gateway"));
                Assert.That(messages[0].Message, Is.EqualTo("Save gateway failed"));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.True);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
            });
        }

        [Test]
        public async Task Save_UpdatesExistingGatewaySuccessfully()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.UpdateDeviceResult = new ReturnId { UpdatedId = 1 };

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Edit", GetMember<List<Device>>(component, "devices")[0]);
            SetMember(component, "actDevice", new Device
            {
                Id = 1,
                Name = "gateway1-renamed",
                Uid = "gateway1-renamed",
                DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateDevice), Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(GetMember<List<Device>>(component, "devices")[0].Name, Is.EqualTo("gateway1-renamed"));
            });
        }

        private static Device FortinetGateway(int id, int? clusterDeviceId = null) => new()
        {
            Id = id,
            Name = $"gateway{id}",
            Uid = $"gateway{id}",
            DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
            Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
            ClusterDeviceId = clusterDeviceId
        };

        [Test]
        public async Task Save_StoresTheClusterOfAGateway()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.Devices.Add(FortinetGateway(3));
            apiConnection.UpdateDeviceResult = new ReturnId { UpdatedId = 1 };
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");
            List<Device> devices = GetMember<List<Device>>(component, "devices");
            InvokePrivateVoid(component, "Edit", devices[0]);
            List<Device> possibleClusters = GetMember<List<Device>>(component, "PossibleClusters");
            InvokePrivateVoid(component, "SetCluster", devices[2]);
            await InvokePrivateTask(component, "Save");
            object? variables = apiConnection.Variables[apiConnection.Queries.LastIndexOf(DeviceQueries.updateDevice)];

            Assert.Multiple(() =>
            {
                Assert.That(possibleClusters.Select(device => device.Id), Is.EqualTo(new List<int> { 3 }), "only gateways of the same management");
                Assert.That(variables?.GetType().GetProperty("clusterDeviceId")?.GetValue(variables), Is.EqualTo(3));
                Assert.That(devices[0].ClusterDeviceId, Is.EqualTo(3));
                Assert.That(InvokePrivateFunc<string>(component, "ClusterName", devices[0]), Is.EqualTo("gateway3"));
                Assert.That(InvokePrivateFunc<string>(component, "ClusterName", devices[2]), Is.Empty);
            });
        }

        [Test]
        public async Task Save_RefusesToNestClusters()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.Devices.Add(FortinetGateway(3, clusterDeviceId: 1));
            apiConnection.Devices.Add(FortinetGateway(4));
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            List<Device> devices = GetMember<List<Device>>(component, "devices");
            InvokePrivateVoid(component, "Edit", devices[0]);
            GetMember<Device>(component, "actDevice").ClusterDeviceId = 4;
            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateDevice), Is.Zero);
                Assert.That(messages.Select(message => message.Message),
                    Is.EqualTo(new List<string> { GetMember<UserConfig>(component, "userConfig").GetText("E5133") }));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
            });
        }

        [Test]
        public async Task Save_RefusesToMoveAClusterWithMembersToAnotherManagement()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.Devices.Add(FortinetGateway(3, clusterDeviceId: 1));
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Edit", GetMember<List<Device>>(component, "devices")[0]);
            GetMember<Device>(component, "actDevice").Management = BuildManagement(2, "cisco-mgr", 20, "Cisco");
            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateDevice), Is.Zero);
                Assert.That(messages.Select(message => message.Message),
                    Is.EqualTo(new List<string> { GetMember<UserConfig>(component, "userConfig").GetText("E5134") }));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
            });
        }

        [Test]
        public async Task ManagementChange_RemovesTheClusterOfTheOtherManagement()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.Devices.Add(FortinetGateway(3, clusterDeviceId: 1));
            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin);

            await InvokePrivateTask(component, "OnInitializedAsync");
            InvokePrivateVoid(component, "Edit", GetMember<List<Device>>(component, "devices")[2]);
            Device? clusterBefore = GetMember<Device?>(component, "SelectedCluster");
            InvokePrivateVoid(component, "setMatchingDevTypes", BuildManagement(2, "cisco-mgr", 20, "Cisco"));

            Assert.Multiple(() =>
            {
                Assert.That(clusterBefore?.Id, Is.EqualTo(1));
                Assert.That(GetMember<Device>(component, "actDevice").ClusterDeviceId, Is.Null);
            });
        }

        [Test]
        public async Task Page_DeleteOfAClusterMakesItsMembersStandAlone()
        {
            RecordingGatewaysApiConnection apiConnection = CreatePageApiConnection();
            Device member = apiConnection.Devices.First(device => device.Name == "gw-rest");
            member.ClusterDeviceId = 1;
            apiConnection.DeleteEchoesId = true;
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, []);
            Assert.That(FindGatewayRow(page, "gw-rest").TextContent, Does.Contain("gw-forti"));

            await ClickRowButton(page, "gw-forti", userConfig.GetText("delete"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr").Any(row => row.TextContent.Contains("gw-forti")), Is.False);
                Assert.That(FindGatewayRow(page, "gw-rest").TextContent, Does.Not.Contain("gw-forti"));
            });
        }

        [Test]
        public async Task Save_UpdateMode_StaysInEditModeWhenUpdateNotAccepted()
        {
            RecordingGatewaysApiConnection apiConnection = CreateApiConnection();
            apiConnection.UpdateDeviceResult = new ReturnId { UpdatedId = 999 };
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];

            SettingsGateways component = CreateComponent(apiConnection, Roles.Admin, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");
            List<Device> devices = GetMember<List<Device>>(component, "devices");
            Device original = new(devices[0]);
            InvokePrivateVoid(component, "Edit", devices[0]);
            SetMember(component, "actDevice", new Device
            {
                Id = 1,
                Name = "gateway1-renamed",
                Uid = "gateway1-renamed",
                DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet")
            });

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.updateDevice), Is.EqualTo(1));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save gateway"));
                Assert.That(messages[0].Message, Is.EqualTo("Save gateway failed"));
                Assert.That(GetMember<List<Device>>(component, "devices")[0].Name, Is.EqualTo(original.Name));
                Assert.That(GetMember<List<Device>>(component, "devices")[0].Uid, Is.EqualTo(original.Uid));
            });
        }

        [Test]
        public async Task Page_EditShowsTheRulebaseFieldsOfEachDeviceType()
        {
            await using BunitContext context = CreatePageContext(CreatePageApiConnection(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, []);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr"), Has.Count.EqualTo(5));
                Assert.That(FindGatewayRow(page, "gw-cisco").TextContent, Does.Contain("cisco-mgr").And.Contain("Cisco FTD"));
            });

            string fortiForm = await OpenEditForm(page, "gw-forti", userConfig);
            string restForm = await OpenEditForm(page, "gw-rest", userConfig);
            string ciscoForm = await OpenEditForm(page, "gw-cisco", userConfig);
            string legacyForm = await OpenEditForm(page, "gw-cp", userConfig);
            string juniperForm = await OpenEditForm(page, "gw-juniper", userConfig);

            Assert.Multiple(() =>
            {
                Assert.That(fortiForm, Does.Not.Contain(userConfig.GetText("local_package")).And.Not.Contain(userConfig.GetText("local_rulebase")));
                Assert.That(restForm, Does.Contain("readonly").And.Contain("access_rules"));
                Assert.That(restForm, Does.Not.Contain(userConfig.GetText("global_package")));
                Assert.That(ciscoForm, Does.Contain(userConfig.GetText("local_package")).And.Contain(userConfig.GetText("global_package")));
                Assert.That(legacyForm, Does.Contain(userConfig.GetText("local_rulebase")));
                Assert.That(juniperForm, Does.Not.Contain(userConfig.GetText("local_package")).And.Not.Contain(userConfig.GetText("local_rulebase")));
            });
        }

        [Test]
        public async Task Page_AddAndClone_SaveNewGateways()
        {
            RecordingGatewaysApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.NewDeviceResult = new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 9 }] };
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, messages);

            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("add_new_gateway")).Click());
            List<string> dropdownIds = [.. page.FindAll(".modal-body input[id^='dropdown-input-']").Select(input => input.Id!)];
            List<string> openedMarkups = [];
            foreach (string dropdownId in dropdownIds)
            {
                await page.InvokeAsync(() => page.Find($"#{dropdownId}").Focus());
                openedMarkups.Add(page.Find(".modal-body").InnerHtml);
            }
            page.FindAll(".modal-body input[type='text']")[0].Change("gw-new");
            page.FindAll(".modal-body input[type='text']")[1].Change("uid-new");
            page.Find(".modal-body textarea").Change("new gateway");
            page.Find("#deviceImportDisabled").Change(true);
            page.Find("#deviceHideInUi").Change(true);
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(openedMarkups[0], Does.Contain("cisco-mgr"));
                Assert.That(openedMarkups[1], Does.Contain("FortiManager"));
                Assert.That(messages, Is.Empty);
                Assert.That(page.FindAll(".modal-body"), Is.Empty);
                Assert.That(FindGatewayRow(page, "gw-new").TextContent, Does.Contain("9"));
                Assert.That(apiConnection.Queries.Count(query => query == AuthQueries.addDeviceToTenant), Is.EqualTo(1));
            });

            await ClickRowButton(page, "gw-cisco", userConfig.GetText("clone"));
            page.FindAll(".modal-body input[type='text']")[0].Change("  gw-copy  ");
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Message, Is.EqualTo(userConfig.GetText("U0001")));
                Assert.That(page.FindAll("tbody tr").Count(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == "gw-copy"), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_SaveFailures_AreReported()
        {
            RecordingGatewaysApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.NewDeviceResult = new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 9 }] };
            apiConnection.ThrowOnTenantLink = true;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, messages);

            await ClickRowButton(page, "gw-forti", userConfig.GetText("clone"));
            page.FindAll(".modal-body input[type='text']")[0].Change("gw-forti-2");
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());
            apiConnection.ThrowOnSave = true;
            await ClickRowButton(page, "gw-forti", userConfig.GetText("edit"));
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Title), Is.EqualTo(new List<string>
                {
                    userConfig.GetText("add_device_to_tenant0"), userConfig.GetText("save_gateway")
                }));
                Assert.That(messages[0].IsError, Is.False);
                Assert.That(messages[1].Exception, Is.InstanceOf<InvalidOperationException>());
                Assert.That(page.FindAll(".modal-body"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_Delete_RemovesTheConfirmedGatewayAndReportsFailures()
        {
            RecordingGatewaysApiConnection apiConnection = CreatePageApiConnection();
            apiConnection.DeleteEchoesId = true;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, messages);

            await ClickRowButton(page, "gw-juniper", userConfig.GetText("delete"));
            Assert.That(page.Markup, Does.Contain($"{userConfig.GetText("U5103")} gw-juniper?"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.That(page.FindAll("tbody tr").Any(row => row.TextContent.Contains("gw-juniper")), Is.False);

            apiConnection.ThrowOnDelete = true;
            await ClickRowButton(page, "gw-cp", userConfig.GetText("delete"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Title, Is.EqualTo(userConfig.GetText("delete_gateway")));
                Assert.That(page.FindAll("tbody tr").Count(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == "gw-cp"), Is.EqualTo(1));
                Assert.That(page.FindComponent<InProgress>().Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task Page_Auditor_CanOpenButNotSaveAGateway()
        {
            await using BunitContext context = CreatePageContext(CreatePageApiConnection(), Roles.Auditor, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsGateways> page = RenderPage(context, []);

            await ClickRowButton(page, "gw-forti", userConfig.GetText("edit"));
            bool saveDisabled = FindButton(page, userConfig.GetText("save")).HasAttribute("disabled");
            await page.InvokeAsync(() => page.Find(".popup-close").Click());

            Assert.Multiple(() =>
            {
                Assert.That(saveDisabled, Is.True);
                Assert.That(page.FindAll(".modal-body"), Is.Empty);
            });
        }

        private static async Task<string> OpenEditForm(IRenderedComponent<SettingsGateways> page, string gatewayName, SimulatedUserConfig userConfig)
        {
            await ClickRowButton(page, gatewayName, userConfig.GetText("edit"));
            string form = page.Find(".modal-body").InnerHtml;
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("cancel")).Click());
            return form;
        }

        private static BunitContext CreatePageContext(RecordingGatewaysApiConnection apiConnection, string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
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

        private static IRenderedComponent<SettingsGateways> RenderPage(BunitContext context, List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, isError) => messages.Add((exception, title, message, isError));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsGateways>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static IElement FindButton(IRenderedComponent<SettingsGateways> page, string text)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == text);
        }

        private static IElement FindGatewayRow(IRenderedComponent<SettingsGateways> page, string gatewayName)
        {
            // the name is the third column, after the actions and the id
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == gatewayName);
        }

        private static async Task ClickRowButton(IRenderedComponent<SettingsGateways> page, string gatewayName, string buttonText)
        {
            await page.InvokeAsync(() => FindGatewayRow(page, gatewayName).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == buttonText).Click());
        }

        /// <summary>
        /// Gateways of one management per manufacturer, with a legacy Check Point type, the FortiOS REST type with its
        /// fixed policy and a manufacturer without rulebase fields.
        /// </summary>
        private static RecordingGatewaysApiConnection CreatePageApiConnection()
        {
            DeviceType checkPointLegacy = BuildDeviceType(7, "Check Point", "R7x", "Check Point");
            DeviceType fortiGate = BuildDeviceType(10, "FortiGate", "7", "Fortinet");
            DeviceType ciscoFtd = BuildDeviceType(20, "Cisco FTD", "7", "Cisco");
            DeviceType fortiRest = BuildDeviceType(25, "FortiOS REST", "7", "Fortinet");
            DeviceType juniper = BuildDeviceType(30, "SRX", "21", "Juniper");
            List<Management> managements =
            [
                BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                BuildManagement(2, "cisco-mgr", 20, "Cisco"),
                BuildManagement(3, "cp-mgr", 7, "Check Point"),
                BuildManagement(4, "juniper-mgr", 30, "Juniper")
            ];
            return new RecordingGatewaysApiConnection
            {
                Devices =
                [
                    new Device { Id = 1, Name = "gw-forti", Uid = "gw-forti", DeviceType = fortiGate, Management = managements[0] },
                    new Device { Id = 2, Name = "gw-cisco", Uid = "gw-cisco", DeviceType = ciscoFtd, Management = managements[1], ImportDisabled = true },
                    new Device { Id = 3, Name = "gw-cp", Uid = "gw-cp", DeviceType = checkPointLegacy, Management = managements[2] },
                    new Device { Id = 4, Name = "gw-rest", Uid = "gw-rest", DeviceType = fortiRest, Management = managements[0] },
                    new Device { Id = 5, Name = "gw-juniper", Uid = "gw-juniper", DeviceType = juniper, Management = managements[3] }
                ],
                DeviceTypes = [ciscoFtd, checkPointLegacy, fortiGate, BuildDeviceType(12, "FortiManager", "7", "Fortinet"), fortiRest, juniper],
                Managements = managements
            };
        }

        private static RecordingGatewaysApiConnection CreateApiConnection()
        {
            return new RecordingGatewaysApiConnection
            {
                Devices =
                [
                    new Device
                    {
                        Id = 1,
                        Name = "gateway1",
                        Uid = "gateway1",
                        DeviceType = BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                        Management = BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                        ImportDisabled = false,
                        HideInUi = false
                    },
                    new Device
                    {
                        Id = 2,
                        Name = "gateway2",
                        Uid = "gateway2",
                        DeviceType = BuildDeviceType(20, "Cisco FTD", "7", "Cisco"),
                        Management = BuildManagement(2, "cisco-mgr", 20, "Cisco"),
                        ImportDisabled = true,
                        HideInUi = true
                    }
                ],
                DeviceTypes =
                [
                    BuildDeviceType(10, "FortiGate", "7", "Fortinet"),
                    BuildDeviceType(12, "FortiManager", "7", "Fortinet"),
                    BuildDeviceType(20, "Cisco FTD", "7", "Cisco")
                ],
                Managements =
                [
                    BuildManagement(1, "fortinet-mgr", 12, "Fortinet"),
                    BuildManagement(2, "cisco-mgr", 20, "Cisco")
                ]
            };
        }

        private static SettingsGateways CreateComponent(RecordingGatewaysApiConnection apiConnection, string role, List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null)
        {
            SettingsGateways component = new();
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

        private static Management BuildManagement(int id, string name, int deviceTypeId, string manufacturer)
        {
            return new Management
            {
                Id = id,
                Name = name,
                Hostname = $"{name}.example.org",
                Port = 443,
                DeviceType = BuildDeviceType(deviceTypeId, $"{manufacturer} manager", "7", manufacturer)
            };
        }

        private static DeviceType BuildDeviceType(int id, string name, string version, string manufacturer)
        {
            return new DeviceType
            {
                Id = id,
                Name = name,
                Version = version,
                Manufacturer = manufacturer,
                IsManagement = true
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

        private static T InvokePrivateFunc<T>(object instance, string methodName, params object?[] args)
        {
            return (T)FindPrivateMethod(instance.GetType(), methodName, args).Invoke(instance, args)!;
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

        private sealed class RecordingGatewaysApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<object?> Variables { get; } = [];
            public List<Device> Devices { get; set; } = [];
            public List<DeviceType> DeviceTypes { get; set; } = [];
            public List<Management> Managements { get; set; } = [];
            public ReturnIdWrapper NewDeviceResult { get; set; } = new();
            public ReturnId UpdateDeviceResult { get; set; } = new();
            public ReturnId DeleteDeviceResult { get; set; } = new();
            public bool ThrowOnDeviceQuery { get; set; }
            public bool ThrowOnSave { get; set; }
            public bool ThrowOnTenantLink { get; set; }
            public bool ThrowOnDelete { get; set; }
            public bool DeleteEchoesId { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                Variables.Add(variables);

                if (ThrowOnDeviceQuery && query == DeviceQueries.getDeviceDetails)
                {
                    throw new InvalidOperationException("gateway load failed");
                }

                if ((ThrowOnSave && (query == DeviceQueries.newDevice || query == DeviceQueries.updateDevice))
                    || (ThrowOnTenantLink && query == AuthQueries.addDeviceToTenant)
                    || (ThrowOnDelete && query == DeviceQueries.deleteDevice))
                {
                    throw new InvalidOperationException("gateway write failed");
                }

                if (DeleteEchoesId && query == DeviceQueries.deleteDevice)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { DeletedId = Convert.ToInt32(variables!.GetType().GetProperty("id")!.GetValue(variables)) });
                }

                if (query == DeviceQueries.getDeviceDetails && typeof(QueryResponseType) == typeof(List<Device>))
                {
                    return Task.FromResult((QueryResponseType)(object)Devices.Select(item => new Device(item)).ToList());
                }

                if (query == DeviceQueries.getDeviceTypeDetails && typeof(QueryResponseType) == typeof(List<DeviceType>))
                {
                    return Task.FromResult((QueryResponseType)(object)DeviceTypes.Select(item => new DeviceType(item)).ToList());
                }

                if ((query == DeviceQueries.getManagementsDetails || query == DeviceQueries.getManagementDetailsWithoutSecrets) &&
                    typeof(QueryResponseType) == typeof(List<Management>))
                {
                    return Task.FromResult((QueryResponseType)(object)Managements.Select(item => new Management(item)).ToList());
                }

                if (query == DeviceQueries.newDevice && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    return Task.FromResult((QueryResponseType)(object)NewDeviceResult);
                }

                if (query == DeviceQueries.updateDevice && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)UpdateDeviceResult);
                }

                if (query == DeviceQueries.deleteDevice && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)DeleteDeviceResult);
                }

                if (query == AuthQueries.addDeviceToTenant && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = Array.Empty<ReturnId>() });
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
