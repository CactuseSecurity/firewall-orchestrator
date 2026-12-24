using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Security.Claims;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal partial class UiFlowSettingsPagesTest
    {
        private static readonly long[] kUnmappedNetworkCandidateIds = [13, 14];
        private static readonly string[] kUnmappedNetworkCandidateTypes = ["host", "host"];


        [Test]
        public async Task FlowServiceObjectsAndGroupsAndTimeObjectsPages_AuditorCannotResolveDuplicates()
        {
            await using BunitContext context = CreateContext(out _, Roles.Auditor);

            IRenderedComponent<SettingsFlowServiceObjects> serviceObjects = RenderPage<SettingsFlowServiceObjects>(context);
            IRenderedComponent<SettingsFlowServiceGroups> serviceGroups = RenderPage<SettingsFlowServiceGroups>(context);
            IRenderedComponent<SettingsFlowTimeObjects> timeObjects = RenderPage<SettingsFlowTimeObjects>(context);

            serviceObjects.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(serviceObjects, kBulkVisibilityButtonKeys);
                Assert.That(serviceObjects.FindComponent<FlowDuplicateResolver<NetworkService>>().Instance.CanResolve, Is.False);
            });
            serviceGroups.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(serviceGroups, kBulkVisibilityButtonKeys);
                Assert.That(serviceGroups.FindComponent<FlowDuplicateResolver<NetworkService>>().Instance.CanResolve, Is.False);
            });
            timeObjects.WaitForAssertion(() =>
            {
                AssertButtonsDisabled(timeObjects, kBulkVisibilityButtonKeys);
                Assert.That(timeObjects.FindComponent<FlowDuplicateResolver<TimeObject>>().Instance.CanResolve, Is.False);
            });
        }

        private static readonly List<string> kAssignConfirmButtonKeys = ["assign"];
        private static readonly List<string> kMappingsButtonKeys = ["mappings"];

        private static FlowSyncSkipCauseEntry CreateServiceSkipCause()
        {
            return new FlowSyncSkipCauseEntry
            {
                Id = 1,
                ManagementId = 10,
                ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                BlockedRuleCount = 3,
                SoleBlockerRuleCount = 2,
                Management = new Management { Id = 10, Name = "Management" },
                Service = new NetworkService { Id = 11, Name = "Service A", Uid = "svc-a", ProtoId = 6 }
            };
        }

        /// <summary>
        /// Custom flow service object 123, to which "Mapped Service" (13) of management 10 is mapped without being leading.
        /// </summary>
        private static FlowSvcObject CreateCustomFlowSvcObject123()
        {
            return new FlowSvcObject { Id = 123, Name = "Custom Mapped", ProtoId = 6, Hash = FlowHashGenerator.GenerateRandomHash(), State = FlowState.Implemented };
        }


        private static readonly List<string> kCreateNewButtonKeys = ["create_new"];
        private static readonly List<string> kAssignButtonKeys = ["assign_to_existing"];
        private static readonly List<string> kMakeLeadingButtonKeys = ["make_leading"];
        private static readonly List<string> kCreateServiceButtonKeys = ["create_custom_service_object"];
        private static readonly List<string> kCreateNetworkButtonKeys = ["create_custom_network_object"];
        private static readonly List<string> kUpdateNowButtonKeys = ["update_flow_data_now"];

        private static readonly List<string> kBulkVisibilityButtonKeys = ["show_in_request_module", "disable"];
        private static readonly List<string> kGeneralWriteButtonKeys = ["save", "rename_flow_objects", "reset_flow_db"];
        internal static readonly string[] kExpectedFlowObjectNames =
            {
                "Network name", "Network group name", "Service name", "Service group name", "Time name"
            };

        private static List<IElement> FindButtons<TComponent>(IRenderedComponent<TComponent> component, List<string> textKeys)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            // iconified buttons carry their text only in the tooltip of the icon, so the inner html is searched
            SimulatedUserConfig userConfig = new();
            List<string> texts = [.. textKeys.Select(userConfig.GetText)];
            return [.. component.FindAll("button").Where(button => texts.Any(text => button.InnerHtml.Contains(text, StringComparison.Ordinal)))];
        }

        private static void AssertButtonsDisabled<TComponent>(IRenderedComponent<TComponent> component, List<string> textKeys)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            List<IElement> buttons = FindButtons(component, textKeys);
            Assert.That(buttons, Has.Count.GreaterThanOrEqualTo(textKeys.Count));
            Assert.That(buttons.All(button => button.HasAttribute("disabled")), Is.True);
        }

        private static readonly List<string> kRemoveButtonKeys = ["remove"];

        /// <summary>
        /// Searches the catalog for the flow group and opens its mappings: two groups of the same management, none of
        /// them leading.
        /// </summary>
        private static void OpenCatalogMappings<TComponent>(IRenderedComponent<TComponent> component, string flowGroupId)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            component.WaitForAssertion(() => Assert.That(component.FindAll("input.form-control[type='text']"), Is.Not.Empty));
            component.FindAll("input.form-control[type='text']")[0].Input(flowGroupId);
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMappingsButtonKeys), Is.Not.Empty));
            FindButtons(component, kMappingsButtonKeys)[0].Click();
            component.WaitForAssertion(() => Assert.That(FindButtons(component, kMakeLeadingButtonKeys), Has.Count.EqualTo(2)));
        }

        [Test]
        public async Task FlowNetworkObjectsPage_RenameQuestionLiesAboveTheMappingsDialog()
        {
            await using BunitContext context = CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection);
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowNwObjectNamingCandidates] = CreateCandidateNamedByHand(100);

            AssertRenameQuestionLiesAboveMappings(RenderPage<SettingsFlowNetworkObjects>(context), "100");
        }

        [Test]
        public async Task FlowNetworkGroupsPage_RenameQuestionLiesAboveTheMappingsDialog()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowNwGroupNamingCandidates] = CreateCandidateNamedByHand(300);

            AssertRenameQuestionLiesAboveMappings(RenderPage<SettingsFlowNetworkGroups>(context), "300");
        }

        [Test]
        public async Task FlowServiceObjectsPage_RenameQuestionLiesAboveTheMappingsDialog()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowSvcObjectNamingCandidates] = CreateCandidateNamedByHand(100);

            AssertRenameQuestionLiesAboveMappings(RenderPage<SettingsFlowServiceObjects>(context), "100");
        }

        [Test]
        public async Task FlowServiceGroupsPage_RenameQuestionLiesAboveTheMappingsDialog()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowSvcGroupNamingCandidates] = CreateCandidateNamedByHand(200);

            AssertRenameQuestionLiesAboveMappings(RenderPage<SettingsFlowServiceGroups>(context), "200");
        }

        [Test]
        public async Task FlowTimeObjectsPage_RenameQuestionLiesAboveTheMappingsDialog()
        {
            await using BunitContext context = CreateContext(out FlowSettingsPagesTestApiConn apiConnection);
            apiConnection.NamingCandidatesByQuery[FlowQueries.getFlowTimeObjectNamingCandidates] = CreateCandidateNamedByHand(400);

            AssertRenameQuestionLiesAboveMappings(RenderPage<SettingsFlowTimeObjects>(context), "400");
        }

        private static List<FlowNamingCandidate> CreateCandidateNamedByHand(long flowObjectId)
        {
            return
            [
                new FlowNamingCandidate
                {
                    Id = flowObjectId,
                    Name = "chosen-by-hand",
                    Mappings = [new() { ManagementId = 10, Name = "leading-name", FlowActive = true }]
                }
            ];
        }

        /// <summary>
        /// Opens the mappings of the flow object and changes its leading object, so the page asks whether the name chosen
        /// by hand is replaced. All popups have the same z-index: the last one in the page lies on top.
        /// </summary>
        private static void AssertRenameQuestionLiesAboveMappings<TComponent>(IRenderedComponent<TComponent> component, string flowObjectId)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            SimulatedUserConfig userConfig = new();
            OpenCatalogMappings(component, flowObjectId);
            FindButtons(component, kMakeLeadingButtonKeys)[^1].Click();

            component.WaitForAssertion(() =>
            {
                List<string> openPopups = [.. component.FindAll(".modal-backdrop .popup-title h5").Select(title => title.TextContent)];
                Assert.That(openPopups, Is.EqualTo(new List<string> { userConfig.GetText("mappings"), userConfig.GetText("rename_flow_object") }));
            });
        }

        private static List<IElement> FindZoneGroupRowControls(IRenderedComponent<SettingsFlowGeneral> component)
        {
            IElement patternRow = component.FindAll("table")
                .First(table => table.QuerySelector("input.form-check-input") != null)
                .QuerySelectorAll("tbody tr")[0];
            return [.. patternRow.QuerySelectorAll("select, input, button")];
        }

        private static List<(string Title, string Message, bool IsError)> CaptureUiMessages(SettingsFlowGeneral page)
        {
            List<(string Title, string Message, bool IsError)> uiMessages = [];
            SetMember(page, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)(
                (_, title, message, isError) => uiMessages.Add((title, message, isError))));
            return uiMessages;
        }

        private static List<FlowZoneGroupPattern> GetZoneGroupPatterns(SettingsFlowGeneral page)
        {
            return (List<FlowZoneGroupPattern>)GetMember(page, "zoneGroupPatterns")!;
        }

        private static async Task InvokeZoneGroupMethod(IRenderedComponent<SettingsFlowGeneral> component, string methodName)
        {
            MethodInfo? method = typeof(SettingsFlowGeneral).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing method {methodName}.");
            await component.InvokeAsync(async () =>
            {
                object? invocationResult = method!.Invoke(component.Instance, null);
                if (invocationResult is Task task)
                {
                    await task;
                }
            });
        }

        private static BunitContext CreateContext()
        {
            return CreateContext(out _);
        }

        private static BunitContext CreateContext(out FlowSettingsPagesTestApiConn apiConnection, string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowSettingsPagesTestApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [role] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(role));
            return context;
        }

        private static List<NetworkObject> GetFilteredCandidates(object selection, MethodInfo filteredCandidatesMethod)
        {
            return ((System.Collections.IEnumerable)filteredCandidatesMethod.Invoke(selection, null)!)
                .Cast<NetworkObject>()
                .ToList();
        }

        private static BunitContext CreateCustomServiceCreateContext(
            out FlowServiceObjectsCustomCreateApiConn apiConnection,
            FlowSvcObject? existingFlowSvcObject = null,
            NetworkService? customServiceCandidate = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsCustomCreateApiConn(existingFlowSvcObject, customServiceCandidate);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateProtocolOnlyServiceCreateContext(out FlowServiceObjectsProtocolOnlyApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsProtocolOnlyApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateCustomServiceReuseContext(out FlowServiceObjectsCustomCreateApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsCustomCreateApiConn(
                existingFlowSvcObject: new FlowSvcObject
                {
                    Id = 777,
                    Name = "Existing HTTP Service",
                    PortStart = 80,
                    PortEnd = 80,
                    ProtoId = 6,
                    Hash = FlowHashGenerator.GenerateSvcObjectHash(6, 80, 80),
                    State = FlowState.Implemented,
                    ShowInRequestModule = true
                });
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateDuplicateResolverContext(out FlowServiceObjectsDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateUnnamedDuplicateResolverContext(out FlowServiceObjectsUnnamedDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            apiConnection = new FlowServiceObjectsUnnamedDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateNetworkDuplicateResolverContext(out FlowNetworkObjectsDuplicateResolverApiConn apiConnection)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            apiConnection = new FlowNetworkObjectsDuplicateResolverApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [Roles.Admin] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(Roles.Admin));
            return context;
        }

        private static BunitContext CreateNetworkObjectsContext(out FlowNetworkObjectsNamingApiConn apiConnection, string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            apiConnection = new FlowNetworkObjectsNamingApiConn();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                User = { Roles = [role] }
            });
            context.Services.AddSingleton<AuthenticationStateProvider>(new FlowSettingsPagesAuthStateProvider(role));
            return context;
        }

        private static IRenderedComponent<TComponent> RenderPage<TComponent>(BunitContext context)
            where TComponent : Microsoft.AspNetCore.Components.IComponent
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<TComponent>())
                .FindComponent<TComponent>();
        }

        private static object? GetMember(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return property.GetValue(instance);
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, $"Missing member {memberName}.");
            return field!.GetValue(instance);
        }

        private static void SetMember(object instance, string memberName, object? value)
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

            throw new MissingFieldException(type.FullName, memberName);
        }

        private sealed class FlowSettingsPagesAuthStateProvider(params string[] roles) : AuthenticationStateProvider
        {
            private readonly ClaimsPrincipal principal = new(new ClaimsIdentity(
                Array.ConvertAll(roles, role => new Claim(ClaimTypes.Role, role)),
                authenticationType: "Test",
                nameType: ClaimTypes.Name,
                roleType: ClaimTypes.Role));

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(new AuthenticationState(principal));
            }
        }
    }

    internal sealed class FlowSettingsPagesTestApiConn : SimulatedApiConnection
    {
        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly FlowSvcGroup flowSvcGroup = new()
        {
            Id = 200,
            Name = "Flow Service Group",
            State = FlowState.Requested,
            ShowInRequestModule = true,
            SvcGroupMembers =
            [
                new FlowSvcGroupMember
                {
                    SvcObject = new FlowSvcObject
                    {
                        Id = 100,
                        PortStart = 80,
                        PortEnd = 80,
                        ProtoId = 6
                    }
                }
            ]
        };

        private readonly FlowNwGroup flowNwGroup = new()
        {
            Id = 300,
            Name = "Flow Network Group",
            State = FlowState.Requested,
            ShowInRequestModule = true,
            NwGroupMembers =
            [
                new FlowNwGroupMember
                {
                    NwObject = new FlowNwObject
                    {
                        Id = 301,
                        IpStart = "10.0.0.1",
                        IpEnd = "10.0.0.1"
                    }
                },
                new FlowNwGroupMember
                {
                    NwObject = new FlowNwObject
                    {
                        Id = 302,
                        IpStart = "10.0.0.2",
                        IpEnd = "10.0.0.2"
                    }
                }
            ]
        };

        private readonly FlowTimeObject flowTimeObject = new()
        {
            Id = 400,
            Name = "Flow Time Object",
            StartTime = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
            EndTime = new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc),
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management"
        };

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcgrpId, bool ActiveOnMgm)> ServiceGroupMappingCalls { get; } = [];
        public List<(long ObjectId, long FlowNwgrpId, bool ActiveOnMgm)> NetworkGroupMappingCalls { get; } = [];
        public List<(long TimeObjectId, long FlowTimeobjId, bool ActiveOnMgm)> TimeObjectMappingCalls { get; } = [];
        public string? FailingQuery { get; set; }
        /// <summary>Naming candidates per naming query of FlowNaming; a naming query without an entry finds none.</summary>
        public Dictionary<string, List<FlowNamingCandidate>> NamingCandidatesByQuery { get; } = [];
        /// <summary>Names written by FlowNaming: mutation, flow object id, new name.</summary>
        public List<(string Mutation, long Id, string Name)> RenamedFlowObjects { get; } = [];
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public List<FlowSyncRequest> Requests { get; set; } = [];
        public List<FlowSyncStatus> Statuses { get; set; } = [];
        public List<string> FlowSyncRequestMutations { get; } = [];
        public List<string> InsertedTimeObjectNames { get; } = [];

        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        private readonly Management serviceManagement = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowServiceGroupId = 200,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowServiceGroupId = 200,
                    FlowActive = false
                }
            ]
        };

        private readonly Management networkManagement = new()
        {
            Id = 10,
            Name = "Management",
            Objects =
            [
                new()
                {
                    Id = 21,
                    Name = "Object A",
                    Uid = "obj-a",
                    IP = "10.0.0.1/32",
                    FlowNetworkGroupId = 300,
                    FlowActive = false
                },
                new()
                {
                    Id = 22,
                    Name = "Object B",
                    Uid = "obj-b",
                    IP = "10.0.0.2/32",
                    FlowNetworkGroupId = 300,
                    FlowActive = false
                }
            ]
        };

        private readonly Management timeManagement = new()
        {
            Id = 10,
            Name = "Management",
            TimeObjects =
            [
                new()
                {
                    Id = 31,
                    Name = "Time A",
                    Uid = "time-a",
                    StartTime = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
                    EndTime = new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = 400,
                    FlowActive = false
                },
                new()
                {
                    Id = 32,
                    Name = "Time B",
                    Uid = "time-b",
                    StartTime = new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc),
                    EndTime = new DateTime(2026, 5, 1, 19, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = 400,
                    FlowActive = false
                },
                new()
                {
                    Id = 33,
                    Name = "Recurring",
                    Uid = "time-recurring",
                    FlowTimeObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [serviceManagement, networkManagement, timeManagement]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                if (query == FlowMutations.setFlowSvcGroupLeading)
                {
                    ServiceGroupMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                else if (query == FlowMutations.setFlowNwGroupLeading)
                {
                    NetworkGroupMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                else
                {
                    TimeObjectMappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                }
                return Task.FromResult((QueryResponseType)new object());
            }

            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowNamingApiConn.AnswerNaming(query, variables, NamingCandidatesByQuery, RenamedFlowObjects) is object namingResult)
            {
                return Task.FromResult((QueryResponseType)namingResult);
            }

            if (query == FlowMutations.updateFlowNwGroup || query == FlowMutations.updateFlowSvcGroup ||
                query == FlowMutations.updateFlowTimeObject || query == FlowMutations.updateFlowSvcObject ||
                query == FlowMutations.updateFlowNwObject)
            {
                object updated = Activator.CreateInstance<QueryResponseType>()!;
                PropertyInfo? idProperty = typeof(QueryResponseType).GetProperty("Id");
                string idKey = query == FlowMutations.updateFlowNwGroup ? "nwgroupId" :
                    query == FlowMutations.updateFlowSvcGroup ? "svcgroupId" :
                    query == FlowMutations.updateFlowTimeObject ? "timeobjId" :
                    query == FlowMutations.updateFlowSvcObject ? "svcobjId" : "nwobjId";
                idProperty?.SetValue(updated, GetAnonymousProperty<long>(variables, idKey));
                typeof(QueryResponseType).GetProperty("Name")?.SetValue(updated, GetAnonymousProperty<string>(variables, "name"));
                typeof(QueryResponseType).GetProperty("ShowInRequestModule")?.SetValue(updated, GetAnonymousProperty<bool>(variables, "showInRequestModule"));
                return Task.FromResult((QueryResponseType)updated);
            }

            if (query == FlowMutations.upsertFlowSvcGroupMapping)
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcgrpId = GetAnonymousProperty<long>(variables, "flowSvcgrpId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                ServiceGroupMappingCalls.Add((serviceId, flowSvcgrpId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkService))
                {
                    // the catalog mappings do not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    Active = true,
                    Removed = null,
                    FlowServiceGroupId = flowSvcgrpId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowMutations.upsertFlowNwGroupMapping)
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                long flowNwgrpId = GetAnonymousProperty<long>(variables, "flowNwgrpId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                NetworkGroupMappingCalls.Add((objectId, flowNwgrpId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkObject))
                {
                    // the catalog mappings do not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 21 ? "Object A" : "Object B",
                    Uid = objectId == 21 ? "obj-a" : "obj-b",
                    IP = objectId == 21 ? "10.0.0.1/32" : "10.0.0.2/32",
                    IpEnd = "",
                    Active = true,
                    Removed = null,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkGroupId = flowNwgrpId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowMutations.upsertFlowTimeObjectMapping && typeof(QueryResponseType) == typeof(TimeObject))
            {
                long timeObjectId = GetAnonymousProperty<long>(variables, "timeObjId");
                long flowTimeobjId = GetAnonymousProperty<long>(variables, "flowTimeobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                TimeObjectMappingCalls.Add((timeObjectId, flowTimeobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new TimeObject
                {
                    Id = timeObjectId,
                    Name = timeObjectId == 31 ? "Time A" : "Time B",
                    Uid = timeObjectId == 31 ? "time-a" : "time-b",
                    StartTime = timeObjectId == 31
                        ? new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc)
                        : new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc),
                    EndTime = timeObjectId == 31
                        ? new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc)
                        : new DateTime(2026, 5, 1, 19, 0, 0, DateTimeKind.Utc),
                    FlowTimeObjectId = flowTimeobjId,
                    FlowActive = activeOnMgm
                });
            }

            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowSyncRequests)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncRequest>(Requests));
            }
            if (query == FlowQueries.getFlowSyncStatus)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncStatus>(Statuses));
            }
            if (query == FlowMutations.requestFlowSync || query == FlowMutations.requestFlowSyncNow)
            {
                FlowSyncRequestMutations.Add(query);
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }
            if (query == FlowQueries.insertFlowTimeObjects)
            {
                object insertedObject = ((System.Collections.IEnumerable)GetAnonymousProperty<object>(variables, "objects")).Cast<object>().Single();
                InsertedTimeObjectNames.Add(GetAnonymousProperty<string>(insertedObject, "name"));
                return Task.FromResult((QueryResponseType)(object)new FlowTimeObjectInsertResult { Returning = [new FlowTimeObject { Id = 500 }] });
            }

            object result = query switch
            {
                string q when q == FlowQueries.getFlowServiceObjects => new List<FlowSvcObject> { flowSvcObject },
                string q when q == FlowQueries.getFlowServiceGroups => new List<FlowSvcGroup> { flowSvcGroup },
                string q when q == FlowQueries.getFlowAddressGroups => new List<FlowNwGroup> { flowNwGroup },
                string q when q == FlowQueries.getFlowTimeObjects => new List<FlowTimeObject> { flowTimeObject },
                string q when q == StmQueries.getIpProtocols => new List<IpProtocol>(kIpProtocols),
                string q when q == FlowQueries.getFlowSelectableManagements => new List<Management> { management },
                string q when q == FlowQueries.getFlowCustomServiceCandidates || q == FlowQueries.getFlowCustomServiceNamingCandidates => new List<Management> { serviceManagement },
                string q when q == FlowQueries.getFlowCustomObjectCandidates || q == FlowQueries.getFlowCustomObjectNamingCandidates => new List<Management> { networkManagement },
                string q when q == FlowQueries.getFlowCustomTimeObjectCandidates || q == FlowQueries.getFlowCustomTimeObjectNamingCandidates => new List<Management> { timeManagement },
                _ => throw new InvalidOperationException($"Unexpected query: {query}")
            };

            return Task.FromResult((QueryResponseType)result);
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }
}
