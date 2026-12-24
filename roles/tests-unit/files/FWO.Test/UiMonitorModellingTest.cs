using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Middleware.Client;
using FWO.Services.Modelling;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiMonitorModellingTest
    {
        private static MethodInfo GetPrivateMethod(string name, params Type[] parameterTypes)
        {
            return typeof(MonitorModelling).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance, null, parameterTypes, null)
                ?? throw new MissingMethodException(typeof(MonitorModelling).FullName, name);
        }

        private static T GetPrivateField<T>(MonitorModelling component, string name)
        {
            FieldInfo? field = typeof(MonitorModelling).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorModelling).FullName, name);
            }
            return (T)field.GetValue(component)!;
        }

        private static void SetPrivateField<T>(MonitorModelling component, string name, T value)
        {
            FieldInfo? field = typeof(MonitorModelling).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorModelling).FullName, name);
            }
            field.SetValue(component, value);
        }

        private static void SetPrivateProperty<T>(MonitorModelling component, string name, T value)
        {
            PropertyInfo? property = typeof(MonitorModelling).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorModelling).FullName, name);
            }
            property.SetValue(component, value);
        }

        private static Task InvokePrivateTask(MonitorModelling component, string name, params object[] args)
        {
            Type[] parameterTypes = Array.ConvertAll(args, arg => arg?.GetType() ?? typeof(object));
            return (Task)GetPrivateMethod(name, parameterTypes).Invoke(component, args)!;
        }

        private static MonitorModelling RenderComponent(BunitContext context, ApiConnection apiConnection)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton(apiConnection);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            SimulatedUserConfig userConfig = new();
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorModelling>());
            return component.FindComponent<MonitorModelling>().Instance;
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task RemovingOrphanedObjects_IsAuditedPerObjectWithTheUser()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);
            SetPrivateField(component, "SelectedOwner", new FwoOwner { Id = 3, Name = "App3" });
            ModellingConnection connection = new()
            {
                Id = 21,
                Name = "Conn21",
                SourceAppRoles = [new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 501, Name = "AR501" } }],
                DestinationAppServers = [new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 502, Name = "AS502" } }],
                SourceAreas = [new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 503, Name = "NA503" } }],
                ServiceGroups = [new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 504, Name = "SG504" } }],
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 505, Name = "SVC505" } }]
            };
            List<string> removeMethods = ["RemoveOrphanedAppRole", "RemoveOrphanedAppServer", "RemoveOrphanedNetworkArea",
                "RemoveOrphanedServiceGroup", "RemoveOrphanedService"];

            string log = await ConsoleOutput.CaptureAsync(async () =>
            {
                foreach (string method in removeMethods)
                {
                    await (Task<int>)GetPrivateMethod(method, typeof(ModellingConnection), typeof(bool)).Invoke(component, [connection, false])!;
                }
            });

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Removed orphaned app role AR501 (id=501) from connection Conn21 (id=21) of owner App3 (id=3) by User: admin1 (DN: uid=admin1,dc=fworch)"));
                Assert.That(log, Does.Contain("Removed orphaned app server AS502 (id=502) from connection Conn21"));
                Assert.That(log, Does.Contain("Removed orphaned network area NA503 (id=503) from connection Conn21"));
                Assert.That(log, Does.Contain("Removed orphaned service group SG504 (id=504) from connection Conn21"));
                Assert.That(log, Does.Contain("Removed orphaned service SVC505 (id=505) from connection Conn21"));
            });
        }

        [Test]
        public async Task RemoveOrphanedAppRole_ReturnsCountAndCallsApi()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            ModellingConnection connection = new()
            {
                Id = 21,
                SourceAppRoles =
                [
                    new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 501 } }
                ]
            };

            Task<int> removeTask = (Task<int>)GetPrivateMethod("RemoveOrphanedAppRole", typeof(ModellingConnection), typeof(bool))
                .Invoke(component, new object[] { connection, false })!;
            int removed = await removeTask;

            Assert.That(removed, Is.EqualTo(1));
            Assert.That(apiConn.NwGroupRemovals, Has.Count.EqualTo(1));
            Assert.That(apiConn.NwGroupRemovals[0].NwGroupId, Is.EqualTo(501));
            Assert.That(apiConn.NwGroupRemovals[0].ConnectionId, Is.EqualTo(21));
            Assert.That(apiConn.NwGroupRemovals[0].Field, Is.EqualTo((int)ModellingTypes.ConnectionField.Source));
        }

        [Test]
        public async Task RemoveOrphanedServiceGroup_ReturnsCountAndCallsApi()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            ModellingConnection connection = new()
            {
                Id = 33,
                ServiceGroups =
                [
                    new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 7 } },
                    new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 8 } }
                ]
            };

            Task<int> removeTask = (Task<int>)GetPrivateMethod("RemoveOrphanedServiceGroup", typeof(ModellingConnection), typeof(bool))
                .Invoke(component, new object[] { connection, false })!;
            int removed = await removeTask;

            Assert.That(removed, Is.EqualTo(2));
            Assert.That(apiConn.ServiceGroupRemovals, Has.Count.EqualTo(2));
            Assert.That(apiConn.ServiceGroupRemovals[0].ServiceGroupId, Is.EqualTo(7));
            Assert.That(apiConn.ServiceGroupRemovals[1].ServiceGroupId, Is.EqualTo(8));
        }

        [Test]
        public async Task LoadConnectionsForSelectedObjects_EmptyCollections_ClearSelections()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            SetPrivateField(component, "AppRoles", new List<ModellingAppRole>());
            SetPrivateField(component, "AppServers", new List<ModellingAppServer>());
            SetPrivateField(component, "NetworkAreas", new List<ModellingNetworkArea>());
            SetPrivateField(component, "ServiceGroups", new List<ModellingServiceGroup>());
            SetPrivateField(component, "Services", new List<ModellingService>());

            await InvokePrivateTask(component, "LoadAppRoleConnections");
            await InvokePrivateTask(component, "LoadAppServerConnections");
            await InvokePrivateTask(component, "LoadNetworkAreaConnections");
            await InvokePrivateTask(component, "LoadServiceGroupConnections");
            await InvokePrivateTask(component, "LoadServiceConnections");

            Assert.That(GetPrivateField<ModellingAppRole?>(component, "SelectedAppRole"), Is.Null);
            Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundConnections"), Is.Empty);
            Assert.That(GetPrivateField<ModellingAppServer?>(component, "SelectedAppServer"), Is.Null);
            Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundAppServerConnections"), Is.Empty);
            Assert.That(GetPrivateField<ModellingNetworkArea?>(component, "SelectedNetworkArea"), Is.Null);
            Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundNetworkAreaConnections"), Is.Empty);
            Assert.That(GetPrivateField<ModellingServiceGroup?>(component, "SelectedServiceGroup"), Is.Null);
            Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceGroupConnections"), Is.Empty);
            Assert.That(GetPrivateField<ModellingService?>(component, "SelectedService"), Is.Null);
            Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceConnections"), Is.Empty);
        }

        [Test]
        public async Task RemoveAllOrphans_WithOwners_QueriesAndRestoresOriginalOwner()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);
            await InvokePrivateTask(component, "OnInitializedAsync");

            FwoOwner originalOwner = GetPrivateField<FwoOwner>(component, "SelectedOwner");
            List<FwoOwner> owners =
            [
                originalOwner,
                new FwoOwner { Id = 12, Name = "Owner 2" }
            ];
            SetPrivateField(component, "Owners", owners);
            SetPrivateField(component, "RemoveAllOrphansMode", true);

            await InvokePrivateTask(component, "RemoveAllOrphans");

            Assert.That(GetPrivateField<bool>(component, "RemoveAllOrphansMode"), Is.False);
            Assert.That(GetPrivateField<FwoOwner>(component, "SelectedOwner").Id, Is.EqualTo(originalOwner.Id));
            Assert.That(apiConn.AppRoleQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.AppServerQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.AreaQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.ServiceGroupQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.ServiceQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.ConnectionsQueryCount, Is.EqualTo(2));
            Assert.That(apiConn.ResolvedConnectionsQueryCount, Is.EqualTo(4));
            Assert.That(apiConn.RemoveNwGroupCalls, Is.Zero);
            Assert.That(apiConn.RemoveServiceGroupCalls, Is.Zero);
            Assert.That(apiConn.RemoveServiceCalls, Is.Zero);
        }

        [Test]
        public async Task OwnerChanged_OrphanedView_UsesOrphanedLoaders()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);
            await InvokePrivateTask(component, "OnInitializedAsync");

            int connectionIdQueriesBefore = apiConn.ConnectionIdQueryCount;
            SetPrivateField(component, "orphanedView", true);
            SetPrivateField(component, "HandlerBase", new MonitorModellingHandlerStub(apiConn, new SimulatedUserConfig()));
            FwoOwner newOwner = new() { Id = 77, Name = "Owner 77" };

            await InvokePrivateTask(component, "OwnerChanged", newOwner);

            Assert.That(GetPrivateField<FwoOwner>(component, "SelectedOwner").Id, Is.EqualTo(77));
            Assert.That(apiConn.ConnectionIdQueryCount, Is.EqualTo(connectionIdQueriesBefore));
            Assert.That(apiConn.ConnectionsQueryCount, Is.EqualTo(4));
            Assert.That(apiConn.ResolvedConnectionsQueryCount, Is.EqualTo(2));
        }

        [Test]
        public async Task OnInitializedAsync_LoadsOwnerDataAndInitialSelections()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            Assert.That(apiConn.OwnerQueryCount, Is.EqualTo(1));
            Assert.That(apiConn.AppRoleQueryCount, Is.EqualTo(1));
            Assert.That(apiConn.AppServerQueryCount, Is.EqualTo(1));
            Assert.That(apiConn.AreaQueryCount, Is.EqualTo(1));
            Assert.That(apiConn.ServiceGroupQueryCount, Is.EqualTo(1));
            Assert.That(apiConn.ServiceQueryCount, Is.EqualTo(1));
            Assert.That(GetPrivateField<List<FwoOwner>>(component, "Owners"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<FwoOwner?>(component, "SelectedOwner"), Is.Not.Null);
            Assert.That(GetPrivateField<List<ModellingAppRole>>(component, "AppRoles"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<ModellingAppRole?>(component, "SelectedAppRole"), Is.Not.Null);
            Assert.That(GetPrivateField<List<ModellingAppServer>>(component, "AppServers"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<ModellingAppServer?>(component, "SelectedAppServer"), Is.Not.Null);
            Assert.That(GetPrivateField<List<ModellingNetworkArea>>(component, "NetworkAreas"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<ModellingNetworkArea?>(component, "SelectedNetworkArea"), Is.Not.Null);
            Assert.That(GetPrivateField<List<ModellingServiceGroup>>(component, "ServiceGroups"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<ModellingServiceGroup?>(component, "SelectedServiceGroup"), Is.Not.Null);
            Assert.That(GetPrivateField<List<ModellingService>>(component, "Services"), Has.Count.EqualTo(1));
            Assert.That(GetPrivateField<ModellingService?>(component, "SelectedService"), Is.Not.Null);
        }

        [Test]
        public async Task OwnerChanged_SameOwner_DoesNotReloadData()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            await InvokePrivateTask(component, "OnInitializedAsync");
            FwoOwner selectedOwner = GetPrivateField<FwoOwner>(component, "SelectedOwner");
            int ownerQueriesBefore = apiConn.OwnerQueryCount;
            int roleQueriesBefore = apiConn.AppRoleQueryCount;

            Task ownerChangedTask = (Task)GetPrivateMethod("OwnerChanged", typeof(FwoOwner)).Invoke(component, new object[] { selectedOwner })!;
            await ownerChangedTask;

            Assert.That(apiConn.OwnerQueryCount, Is.EqualTo(ownerQueriesBefore));
            Assert.That(apiConn.AppRoleQueryCount, Is.EqualTo(roleQueriesBefore));
        }

        [Test]
        public async Task RequestRemoveAllOrphans_SetsConfirmationMode()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            GetPrivateMethod("RequestRemoveAllOrphans").Invoke(component, null);

            Assert.That(GetPrivateField<bool>(component, "RemoveAllOrphansMode"), Is.True);
        }

        [Test]
        public async Task RemoveAllOrphans_NoOwners_ReturnsWithoutQueries()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);
            SetPrivateField(component, "Owners", new List<FwoOwner>());
            SetPrivateField(component, "RemoveAllOrphansMode", true);

            await InvokePrivateTask(component, "RemoveAllOrphans");

            Assert.That(apiConn.RemoveNwGroupCalls, Is.Zero);
            Assert.That(apiConn.RemoveServiceGroupCalls, Is.Zero);
            Assert.That(apiConn.RemoveServiceCalls, Is.Zero);
            Assert.That(GetPrivateField<bool>(component, "RemoveAllOrphansMode"), Is.False);
        }

        [Test]
        public async Task ExtractOrphanedServices_FiltersByInterfaceAndKeepsServices()
        {
            MonitorModellingTestApiConn apiConn = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);

            ModellingConnection ignored = new()
            {
                Id = 1,
                UsedInterfaceId = null,
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 100 } }]
            };
            ModellingConnection included = new()
            {
                Id = 2,
                UsedInterfaceId = 5,
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 200 } }],
                ServiceGroups = [new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 300 } }]
            };

            Task<List<ModellingConnection>> extractTask = (Task<List<ModellingConnection>>)GetPrivateMethod("ExtractOrphanedServices", typeof(List<ModellingConnection>))
                .Invoke(component, new object[] { new List<ModellingConnection> { ignored, included } })!;
            List<ModellingConnection> result = await extractTask;

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Id, Is.EqualTo(2));
            Assert.That(result[0].Services, Has.Count.EqualTo(1));
            Assert.That(result[0].ServiceGroups, Is.Empty);
        }

        [Test]
        public async Task RemoveAllOrphans_RemovesMatchingConnectionsAndReportsSummary()
        {
            MonitorModellingTestApiConn apiConn = new();
            apiConn.OwnerConnections =
            [
                new ModellingConnection
                {
                    Id = 100,
                    UsedInterfaceId = 201,
                    SourceAppRoles =
                    [
                        new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 501, GroupType = (int)ModellingTypes.ModObjectType.AppRole } }
                    ],
                    SourceAppServers =
                    [
                        new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 601 } }
                    ]
                }
            ];
            apiConn.ResolvedOwnerConnections =
            [
                new ModellingConnection
                {
                    Id = 200,
                    UsedInterfaceId = 202,
                    SourceAreas =
                    [
                        new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 901 } }
                    ]
                }
            ];
            apiConn.ConnectionByIdResponses = new Dictionary<long, ModellingConnection>
            {
                {
                    201,
                    new ModellingConnection
                    {
                        Id = 201,
                        SourceAppRoles =
                        [
                            new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 1, GroupType = (int)ModellingTypes.ModObjectType.AppRole } }
                        ],
                        SourceAppServers =
                        [
                            new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 2 } }
                        ]
                    }
                },
                {
                    202,
                    new ModellingConnection
                    {
                        Id = 202,
                        SourceAreas =
                        [
                            new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 3 } }
                        ]
                    }
                }
            };

            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, apiConn);
            await InvokePrivateTask(component, "OnInitializedAsync");
            SetPrivateField(component, "HandlerBase", new MonitorModellingHandlerStub(apiConn, new SimulatedUserConfig()));

            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];
            SetPrivateProperty(component, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((exception, title, message, errorFlag) =>
                messages.Add((exception, title, message, errorFlag))));

            await InvokePrivateTask(component, "RemoveAllOrphans");

            Assert.That(apiConn.ConnectionByIdQueryCount, Is.EqualTo(3));
            Assert.That(apiConn.RemoveNwGroupCalls, Is.EqualTo(2));
            Assert.That(apiConn.RemoveAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.RemoveServiceGroupCalls, Is.Zero);
            Assert.That(apiConn.RemoveServiceCalls, Is.Zero);
            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo(new SimulatedUserConfig().GetText("delete")));
            Assert.That(messages[0].ErrorFlag, Is.False);
            Assert.That(messages[0].Message, Does.Contain(new SimulatedUserConfig().GetText("orphaned_entries_removed")));
        }

        [Test]
        public async Task SelectionChanges_ClearResultsAndReloadOrphanedViews()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            int initialOwnerQueries = api.ConnectionsQueryCount;

            SetPrivateField(component, "orphanedView", true);
            await InvokePrivateTask(component, "OnOrphanedViewChanged");
            Assert.That(api.ConnectionsQueryCount, Is.GreaterThan(initialOwnerQueries));

            SetPrivateField(component, "orphanedView", false);
            await InvokePrivateTask(component, "OnOrphanedViewChanged");
            await (Task)GetPrivateMethod("ARChanged", typeof(ModellingAppRole)).Invoke(component, [null])!;
            await (Task)GetPrivateMethod("AppServerChanged", typeof(ModellingAppServer)).Invoke(component, [null])!;
            await (Task)GetPrivateMethod("NetworkAreaChanged", typeof(ModellingNetworkArea)).Invoke(component, [null])!;
            await (Task)GetPrivateMethod("ServiceGroupChanged", typeof(ModellingServiceGroup)).Invoke(component, [null])!;
            await (Task)GetPrivateMethod("ServiceChanged", typeof(ModellingService)).Invoke(component, [null])!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundConnections"), Is.Empty);
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundAppServerConnections"), Is.Empty);
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundNetworkAreaConnections"), Is.Empty);
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceGroupConnections"), Is.Empty);
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceConnections"), Is.Empty);
            });
        }

        [Test]
        public async Task OrphanedSelectionChanges_ReloadMatchingOwnerConnections()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            SetPrivateField(component, "orphanedView", true);

            await (Task)GetPrivateMethod("ARChanged", typeof(ModellingAppRole)).Invoke(component,
                [new ModellingAppRole { Id = 21 }])!;
            await (Task)GetPrivateMethod("AppServerChanged", typeof(ModellingAppServer)).Invoke(component,
                [new ModellingAppServer { Id = 31 }])!;
            await (Task)GetPrivateMethod("NetworkAreaChanged", typeof(ModellingNetworkArea)).Invoke(component,
                [new ModellingNetworkArea { Id = 41 }])!;
            await (Task)GetPrivateMethod("ServiceGroupChanged", typeof(ModellingServiceGroup)).Invoke(component,
                [new ModellingServiceGroup { Id = 51 }])!;
            await (Task)GetPrivateMethod("ServiceChanged", typeof(ModellingService)).Invoke(component,
                [new ModellingService { Id = 61 }])!;

            Assert.Multiple(() =>
            {
                Assert.That(api.ConnectionsQueryCount, Is.GreaterThanOrEqualTo(4));
                Assert.That(api.ResolvedConnectionsQueryCount, Is.GreaterThanOrEqualTo(2));
            });
        }

        [Test]
        public async Task MissingOwnerAndInterfaceHandler_ReturnEmptyConnections()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            SetPrivateField<FwoOwner?>(component, "SelectedOwner", null);
            FieldInfo handlerField = typeof(MonitorModelling).GetField("HandlerBase", BindingFlags.NonPublic | BindingFlags.Instance)!
                ?? throw new MissingFieldException(typeof(MonitorModelling).FullName, "HandlerBase");
            handlerField.SetValue(component, null);

            List<ModellingConnection> ownerConnections = await (Task<List<ModellingConnection>>)GetPrivateMethod("LoadConnectionsForOwner")
                .Invoke(component, null)!;
            List<ModellingConnection> resolvedConnections = await (Task<List<ModellingConnection>>)GetPrivateMethod("LoadResolvedConnectionsForOwner")
                .Invoke(component, null)!;
            await (Task)GetPrivateMethod("ApplyUsedInterfaces", typeof(List<ModellingConnection>)).Invoke(component,
                [new List<ModellingConnection> { new() { UsedInterfaceId = 900 } }])!;

            Assert.Multiple(() =>
            {
                Assert.That(ownerConnections, Is.Empty);
                Assert.That(resolvedConnections, Is.Empty);
                Assert.That(api.ConnectionByIdQueryCount, Is.Zero);
            });
        }

        [Test]
        public async Task ApplyUsedInterfaces_ResolvesOnlyConnectionsWithInterfaceIds()
        {
            MonitorModellingTestApiConn api = new();
            api.ConnectionByIdResponses[900] = new ModellingConnection { Id = 900 };
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            List<ModellingConnection> connections = [new() { Id = 1, UsedInterfaceId = 900 }, new() { Id = 2 }];

            await (Task)GetPrivateMethod("ApplyUsedInterfaces", typeof(List<ModellingConnection>)).Invoke(component,
                [connections])!;

            Assert.That(api.ConnectionByIdQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task FailedOwnerFetch_IsReportedDuringInitialization()
        {
            MonitorModellingTestApiConn api = new() { FailQuery = OwnerQueries.getOwners };
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            List<string> messages = [];
            SetPrivateProperty(component, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((_, title, _, _) => messages.Add(title)));

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.That(messages, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task FailedBulkRemoval_IsReportedAndRestoresOwner()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            api.FailQuery = ModellingQueries.getConnections;
            List<string> messages = [];
            SetPrivateProperty(component, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((_, title, _, _) => messages.Add(title)));

            await InvokePrivateTask(component, "RemoveAllOrphans");

            Assert.That(messages, Does.Contain("Delete"));
        }

        [Test]
        public async Task RenderedOrphanedToggle_ShowsBulkRemovalAction()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            RenderComponent(context, api);
            IRenderedComponent<CascadingAuthenticationState> root = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorModelling>());
            IRenderedComponent<MonitorModelling> page = root.FindComponent<MonitorModelling>();

            Assert.That(page.FindAll("button.btn-danger.ms-2"), Is.Empty);
            await page.Find("#cbx_orphaned").ChangeAsync(true);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "orphanedView"), Is.True);
                Assert.That(page.FindAll("button.btn-danger.ms-2"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task LoadConnectionsByIds_DeduplicatesAndSkipsMissingConnections()
        {
            MonitorModellingTestApiConn api = new();
            api.ConnectionByIdResponses[5] = new ModellingConnection { Id = 5 };
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);

            Task<List<ModellingConnection>> task = (Task<List<ModellingConnection>>)GetPrivateMethod("LoadConnectionsByIds", typeof(IEnumerable<long>))
                .Invoke(component, [new long[] { 5, 5, 6 }])!;
            List<ModellingConnection> found = await task;

            Assert.Multiple(() =>
            {
                Assert.That(found.Select(connection => connection.Id), Is.EqualTo(new long[] { 5 }));
                Assert.That(api.ConnectionByIdQueryCount, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task OrphanedView_ExtractsFieldsFromUsedInterface()
        {
            MonitorModellingTestApiConn api = new();
            ModellingConnection usedInterface = new()
            {
                Id = 900,
                SourceAppRoles = [new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 21, GroupType = (int)ModellingTypes.ModObjectType.AppRole } }],
                SourceAppServers = [new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 31 } }],
                SourceAreas = [new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 41 } }],
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 61 } }],
                ServiceGroups = [new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 51 } }]
            };
            api.ConnectionByIdResponses[900] = usedInterface;
            ModellingConnection connection = new(usedInterface) { Id = 901, UsedInterfaceId = 900 };
            api.OwnerConnections = [connection];
            api.ResolvedOwnerConnections = [connection];
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);

            SetPrivateField(component, "orphanedView", true);
            await InvokePrivateTask(component, "OnOrphanedViewChanged");

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundConnections"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundAppServerConnections"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundNetworkAreaConnections"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceGroupConnections"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<List<ModellingConnection>>(component, "FoundServiceConnections"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task SingleOrphanRemoval_ReloadsEachObjectView()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            ModellingConnection connection = new()
            {
                Id = 99,
                SourceAppRoles = [new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 21 } }],
                SourceAppServers = [new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 31 } }],
                SourceAreas = [new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 41 } }],
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 61 } }],
                ServiceGroups = [new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 51 } }]
            };

            foreach (string method in new[] { "RemoveOrphanedAppRole", "RemoveOrphanedAppServer", "RemoveOrphanedNetworkArea", "RemoveOrphanedServiceGroup", "RemoveOrphanedService" })
            {
                await (Task)GetPrivateMethod(method, typeof(ModellingConnection)).Invoke(component, [connection])!;
            }

            Assert.Multiple(() =>
            {
                Assert.That(api.RemoveNwGroupCalls, Is.EqualTo(2));
                Assert.That(api.RemoveAppServerCalls, Is.EqualTo(1));
                Assert.That(api.RemoveServiceGroupCalls, Is.EqualTo(1));
                Assert.That(api.RemoveServiceCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SelectionQueryFailures_ReportErrors()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            List<string> messages = [];
            SetPrivateProperty(component, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((_, title, _, _) => messages.Add(title)));

            foreach ((string method, Type type, object selection, string query) in new (string, Type, object, string)[]
            {
                ("ARChanged", typeof(ModellingAppRole), new ModellingAppRole { Id = 21 }, ModellingQueries.getConnectionsForNwGroup),
                ("AppServerChanged", typeof(ModellingAppServer), new ModellingAppServer { Id = 31 }, ModellingQueries.getConnectionIdsForAppServer),
                ("NetworkAreaChanged", typeof(ModellingNetworkArea), new ModellingNetworkArea { Id = 41 }, ModellingQueries.getConnectionsResolved),
                ("ServiceGroupChanged", typeof(ModellingServiceGroup), new ModellingServiceGroup { Id = 51 }, ModellingQueries.getConnectionIdsForServiceGroup),
                ("ServiceChanged", typeof(ModellingService), new ModellingService { Id = 61 }, ModellingQueries.getConnectionIdsForService)
            })
            {
                api.FailQuery = query;
                await (Task)GetPrivateMethod(method, type).Invoke(component, [selection])!;
            }

            Assert.That(messages, Is.EqualTo(new List<string> { "Select", "Select", "Select", "Select", "Select" }));
        }

        [Test]
        public async Task RemovalFailures_ReportErrorsWithoutCountingRemovedObjects()
        {
            MonitorModellingTestApiConn api = new();
            await using BunitContext context = new();
            MonitorModelling component = RenderComponent(context, api);
            List<string> messages = [];
            SetPrivateProperty(component, "DisplayMessageInUi", new Action<Exception?, string, string, bool>((_, title, _, _) => messages.Add(title)));
            ModellingConnection connection = new()
            {
                Id = 99,
                SourceAppRoles = [new ModellingAppRoleWrapper { Content = new ModellingAppRole { Id = 21 } }],
                SourceAppServers = [new ModellingAppServerWrapper { Content = new ModellingAppServer { Id = 31 } }],
                SourceAreas = [new ModellingNetworkAreaWrapper { Content = new ModellingNetworkArea { Id = 41 } }],
                Services = [new ModellingServiceWrapper { Content = new ModellingService { Id = 61 } }],
                ServiceGroups = [new ModellingServiceGroupWrapper { Content = new ModellingServiceGroup { Id = 51 } }]
            };

            foreach ((string method, string query) in new (string, string)[]
            {
                ("RemoveOrphanedAppRole", ModellingQueries.removeNwGroupFromConnection),
                ("RemoveOrphanedAppServer", ModellingQueries.removeAppServerFromConnection),
                ("RemoveOrphanedNetworkArea", ModellingQueries.removeNwGroupFromConnection),
                ("RemoveOrphanedServiceGroup", ModellingQueries.removeServiceGroupFromConnection),
                ("RemoveOrphanedService", ModellingQueries.removeServiceFromConnection)
            })
            {
                api.FailQuery = query;
                int removed = await (Task<int>)GetPrivateMethod(method, typeof(ModellingConnection), typeof(bool))
                    .Invoke(component, [connection, false])!;
                Assert.That(removed, Is.Zero);
            }

            Assert.That(messages, Is.EqualTo(new List<string> { "Delete", "Delete", "Delete", "Delete", "Delete" }));
        }
    }

    internal sealed class MonitorModellingTestApiConn : SimulatedApiConnection
    {
        public List<NwGroupRemoval> NwGroupRemovals { get; } = [];
        public List<ServiceGroupRemoval> ServiceGroupRemovals { get; } = [];
        public int OwnerQueryCount { get; private set; }
        public int AppRoleQueryCount { get; private set; }
        public int AppServerQueryCount { get; private set; }
        public int AreaQueryCount { get; private set; }
        public int ServiceGroupQueryCount { get; private set; }
        public int ServiceQueryCount { get; private set; }
        public int ConnectionIdQueryCount { get; private set; }
        public int ConnectionByIdQueryCount { get; private set; }
        public int ConnectionsQueryCount { get; private set; }
        public int ResolvedConnectionsQueryCount { get; private set; }
        public int RemoveNwGroupCalls => NwGroupRemovals.Count;
        public int RemoveAppServerCalls { get; private set; }
        public int RemoveServiceGroupCalls => ServiceGroupRemovals.Count;
        public int RemoveServiceCalls { get; private set; }
        public List<ModellingConnection> OwnerConnections { get; set; } = [];
        public List<ModellingConnection> ResolvedOwnerConnections { get; set; } = [];
        public Dictionary<long, ModellingConnection> ConnectionByIdResponses { get; set; } = [];
        public string? FailQuery { get; set; }
        private static readonly List<FwoOwner> kOwners = [new FwoOwner { Id = 11, Name = "Owner 1" }];
        private static readonly List<ModellingAppRole> kAppRoles = [new ModellingAppRole { Id = 21, Name = "AppRole 1" }];
        private static readonly List<ModellingAppServer> kAppServers = [new ModellingAppServer { Id = 31, Name = "AppServer 1", Ip = "192.0.2.31/32" }];
        private static readonly List<ModellingNetworkArea> kNetworkAreas = [new ModellingNetworkArea { Id = 41, Name = "Area 1" }];
        private static readonly List<ModellingServiceGroup> kServiceGroups = [new ModellingServiceGroup { Id = 51, Name = "ServiceGroup 1" }];
        private static readonly List<ModellingService> kServices = [new ModellingService { Id = 61, Name = "Service 1" }];

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == FailQuery)
            {
                throw new InvalidOperationException("query failed");
            }
            if (typeof(QueryResponseType) == typeof(List<FwoOwner>))
            {
                if (query == OwnerQueries.getOwners)
                {
                    OwnerQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<FwoOwner>(kOwners));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingAppRole>))
            {
                if (query == ModellingQueries.getAppRoles)
                {
                    AppRoleQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingAppRole>(kAppRoles));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingAppServer>))
            {
                if (query == ModellingQueries.getAppServersForOwner)
                {
                    AppServerQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingAppServer>(kAppServers));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingNetworkArea>))
            {
                if (query == ModellingQueries.getAreas)
                {
                    AreaQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingNetworkArea>(kNetworkAreas));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingServiceGroup>))
            {
                if (query == ModellingQueries.getServiceGroupsForApp)
                {
                    ServiceGroupQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingServiceGroup>(kServiceGroups));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingService>))
            {
                if (query == ModellingQueries.getServicesForApp)
                {
                    ServiceQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingService>(kServices));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingConnectionWrapper>))
            {
                if (query == ModellingQueries.getConnectionsForNwGroup)
                {
                    ConnectionIdQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingConnectionWrapper>());
                }
            }

            string queryTypeName = typeof(QueryResponseType).FullName ?? "";
            if (queryTypeName.Contains("ConnectionIdWrapper", StringComparison.Ordinal))
            {
                if (query == ModellingQueries.getConnectionIdsForAppServer
                    || query == ModellingQueries.getConnectionIdsForServiceGroup
                    || query == ModellingQueries.getConnectionIdsForService)
                {
                    ConnectionIdQueryCount++;
                    Type wrapperType = typeof(MonitorModelling).GetNestedType("ConnectionIdWrapper", BindingFlags.NonPublic)
                        ?? throw new MissingMemberException(typeof(MonitorModelling).FullName, "ConnectionIdWrapper");
                    object result = Activator.CreateInstance(typeof(List<>).MakeGenericType(wrapperType))
                        ?? throw new InvalidOperationException("Could not create connection id list.");
                    return Task.FromResult((QueryResponseType)result);
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingConnection>))
            {
                if (query == ModellingQueries.getConnections || query == ModellingQueries.getConnectionsResolved)
                {
                    if (query == ModellingQueries.getConnections)
                    {
                        ConnectionsQueryCount++;
                        return Task.FromResult((QueryResponseType)(object)new List<ModellingConnection>(OwnerConnections));
                    }

                    ResolvedConnectionsQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingConnection>(ResolvedOwnerConnections));
                }
            }

            if (typeof(QueryResponseType) == typeof(List<ModellingConnection>) && query == ModellingQueries.getConnectionById)
            {
                ConnectionByIdQueryCount++;
                long id = GetLong(variables, "id");
                if (ConnectionByIdResponses.TryGetValue(id, out ModellingConnection? response))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingConnection> { response });
                }

                return Task.FromResult((QueryResponseType)(object)new List<ModellingConnection>());
            }

            if (typeof(QueryResponseType) == typeof(ReturnId))
            {
                if (query == ModellingQueries.removeNwGroupFromConnection)
                {
                    long nwGroupId = GetLong(variables, "nwGroupId");
                    long connectionId = GetLong(variables, "connectionId");
                    int field = GetInt(variables, "connectionField");
                    NwGroupRemovals.Add(new NwGroupRemoval(nwGroupId, connectionId, field));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (query == ModellingQueries.removeAppServerFromConnection)
                {
                    RemoveAppServerCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (query == ModellingQueries.removeServiceGroupFromConnection)
                {
                    long serviceGroupId = GetLong(variables, "serviceGroupId");
                    long connectionId = GetLong(variables, "connectionId");
                    ServiceGroupRemovals.Add(new ServiceGroupRemoval(serviceGroupId, connectionId));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (query == ModellingQueries.removeServiceFromConnection)
                {
                    RemoveServiceCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }
            }

            throw new NotImplementedException();
        }

        private static long GetLong(object? variables, string propertyName)
        {
            object? value = variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
            return value != null ? Convert.ToInt64(value) : 0;
        }

        private static int GetInt(object? variables, string propertyName)
        {
            object? value = variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
            return value != null ? Convert.ToInt32(value) : 0;
        }
    }

    internal sealed class MonitorModellingHandlerStub : ModellingHandlerBase
    {
        public MonitorModellingHandlerStub(ApiConnection apiConnection, UserConfig userConfig)
            : base(apiConnection, userConfig, (_, _, _, _) => { })
        {
        }
    }

    internal record NwGroupRemoval(long NwGroupId, long ConnectionId, int Field);
    internal record ServiceGroupRemoval(long ServiceGroupId, long ConnectionId);
}
