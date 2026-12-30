using FWO.Api.Client;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.PathAnalysis;
using FWO.Services.Workflow;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;
using System.Net;

namespace FWO.Test
{
    /// <summary>
    /// Tests the path analysis entry points of the workflow handler: which ticket tasks are used to resolve groups, and
    /// which resolver answers the Flow catalog group requests (the configured one, the registered service, or the
    /// middleware client).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class WfHandlerPathAnalysisTest
    {
        private const string kTicketGroup = "grp-a";
        private const string kCatalogGroup = "app-role";
        private const long kCatalogGroupId = 42;

        private static readonly List<string> kTicketGroupMembers = ["10.1.0.1", "10.1.0.2"];
        private static readonly List<string> kCatalogGroupMembers = ["10.2.0.5"];

        [Test]
        public void PathAnalysisTicketTasks_TaskOfTheActiveTicket_ReturnsTheTicketTasks()
        {
            WfHandler wfHandler = new();
            WfReqTask savedTask = new() { Id = 1, TicketId = 5 };
            WfReqTask unsavedTask = new() { Id = 0, TicketId = 0 };
            wfHandler.ActTicket = new WfTicket { Id = 5, Tasks = [savedTask, unsavedTask] };

            Assert.Multiple(() =>
            {
                Assert.That(wfHandler.PathAnalysisTicketTasks(savedTask), Is.SameAs(wfHandler.ActTicket.Tasks));
                Assert.That(wfHandler.PathAnalysisTicketTasks(unsavedTask), Is.SameAs(wfHandler.ActTicket.Tasks));
            });
        }

        [Test]
        public void PathAnalysisTicketTasks_TaskOfAnotherTicket_ReturnsNoTasks()
        {
            WfHandler wfHandler = new();
            wfHandler.ActTicket = new WfTicket { Id = 5, Tasks = [new WfReqTask { Id = 1, TicketId = 5 }] };

            Assert.That(wfHandler.PathAnalysisTicketTasks(new WfReqTask { Id = 9, TicketId = 6 }), Is.Empty);
        }

        [Test]
        public async Task GetPathAnalysisResult_WithoutApiConnection_ReturnsNoDevices()
        {
            WfHandler wfHandler = new();
            FakeFlowGroupResolver resolver = new(CatalogGroupResult);
            wfHandler.PathAnalysisFlowGroupResolver = resolver;

            List<Device> devices = (await wfHandler.GetPathAnalysisResult(AccessTask(5))).Devices;

            Assert.Multiple(() =>
            {
                Assert.That(devices, Is.Empty);
                Assert.That(resolver.Calls, Is.Empty);
            });
        }

        [Test]
        public async Task GetPathAnalysisResult_AnalyzesTheGroupsOfTheActiveTicketAndTheResolvedCatalogGroups()
        {
            DeviceApiConnection apiConnection = new([new Device { Id = 1, Name = "fw-core" }]);
            WfHandler wfHandler = new(new SimulatedUserConfig(), apiConnection, WorkflowPhases.planning, null);
            FakeFlowGroupResolver resolver = new(CatalogGroupResult);
            wfHandler.PathAnalysisFlowGroupResolver = resolver;
            WfReqTask accessTask = AccessTask(5);
            wfHandler.ActTicket = new WfTicket { Id = 5, Tasks = [GroupTask(5), accessTask] };

            List<Device> devices = (await wfHandler.GetPathAnalysisResult(accessTask)).Devices;

            Assert.Multiple(() =>
            {
                Assert.That(devices.Select(device => device.Name), Is.EqualTo(new List<string> { "fw-core" }));
                Assert.That(resolver.Calls.Single().NetworkGroupIds, Is.EqualTo(new List<long> { kCatalogGroupId }));
                Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(new List<(string, string)>
                {
                    ("10.1.0.1", "10.2.0.5"),
                    ("10.1.0.2", "10.2.0.5")
                }));
            });
        }

        [Test]
        public async Task GetPathAnalysisRanges_ResolvesTheGroupsOfTheActiveTicketAndTheCatalogGroups()
        {
            WfHandler wfHandler = new();
            wfHandler.PathAnalysisFlowGroupResolver = new FakeFlowGroupResolver(CatalogGroupResult);
            WfReqTask accessTask = AccessTask(5);
            wfHandler.ActTicket = new WfTicket { Id = 5, Tasks = [GroupTask(5), accessTask] };

            PathAnalysisRanges ranges = await wfHandler.GetPathAnalysisRanges(accessTask);

            Assert.Multiple(() =>
            {
                Assert.That(ranges.SourceElements.Select(element => element.Name), Is.EqualTo(new List<string> { kTicketGroup }));
                Assert.That(ranges.Sources.Select(range => range.Begin.ToString()), Is.EqualTo(kTicketGroupMembers));
                Assert.That(ranges.DestinationElements.Select(element => element.Name), Is.EqualTo(new List<string> { kCatalogGroup }));
                Assert.That(ranges.Destinations.Select(range => range.Begin.ToString()), Is.EqualTo(kCatalogGroupMembers));
            });
        }

        [Test]
        public async Task GetPathAnalysisRanges_TaskOfAnotherTicket_DoesNotUseTheGroupsOfTheActiveTicket()
        {
            WfHandler wfHandler = new();
            wfHandler.PathAnalysisFlowGroupResolver = new FakeFlowGroupResolver(CatalogGroupResult);
            wfHandler.ActTicket = new WfTicket { Id = 5, Tasks = [GroupTask(5)] };

            PathAnalysisRanges ranges = await wfHandler.GetPathAnalysisRanges(AccessTask(6));

            Assert.Multiple(() =>
            {
                Assert.That(ranges.Sources, Is.Empty);
                Assert.That(ranges.Destinations.Select(range => range.Begin.ToString()), Is.EqualTo(kCatalogGroupMembers));
            });
        }

        [Test]
        public async Task ResolveFlowGroupMembers_UsesTheConfiguredResolverBeforeTheMiddlewareClient()
        {
            GroupResolvingMiddlewareClient client = new(true);
            WfHandler wfHandler = CreateWfHandler(client);
            FakeFlowGroupResolver resolver = new(CatalogGroupResult);
            wfHandler.PathAnalysisFlowGroupResolver = resolver;

            FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

            Assert.Multiple(() =>
            {
                Assert.That(result?.NetworkGroups.Single().Id, Is.EqualTo(kCatalogGroupId));
                Assert.That(resolver.Calls, Has.Count.EqualTo(1));
                Assert.That(client.Calls, Is.Empty);
            });
        }

        [Test]
        public async Task ResolveFlowGroupMembers_InTheMiddlewareWithoutConfiguredResolver_UsesTheRegisteredResolver()
        {
            FakeFlowGroupResolver resolver = new(CatalogGroupResult);
            WfHandler wfHandler = new(new SimulatedUserConfig(), new DeviceApiConnection([]), WorkflowPhases.planning, null);
            IServiceProvider? originalServices = FWO.Services.ServiceProvider.Services;
            FWO.Services.ServiceProvider.Services = new ServiceCollection()
                .AddSingleton<IFlowGroupResolver>(resolver)
                .BuildServiceProvider();

            try
            {
                FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

                Assert.Multiple(() =>
                {
                    Assert.That(result?.NetworkGroups.Single().Name, Is.EqualTo(kCatalogGroup));
                    Assert.That(resolver.Calls, Has.Count.EqualTo(1));
                });
            }
            finally
            {
                FWO.Services.ServiceProvider.Services = originalServices;
            }
        }

        [Test]
        public async Task ResolveFlowGroupMembers_OutsideTheMiddleware_IgnoresARegisteredResolver()
        {
            FakeFlowGroupResolver resolver = new(CatalogGroupResult);
            GroupResolvingMiddlewareClient client = new(true);
            WfHandler wfHandler = CreateWfHandler(client);
            IServiceProvider? originalServices = FWO.Services.ServiceProvider.Services;
            FWO.Services.ServiceProvider.Services = new ServiceCollection()
                .AddSingleton<IFlowGroupResolver>(resolver)
                .BuildServiceProvider();

            try
            {
                FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

                Assert.Multiple(() =>
                {
                    Assert.That(result?.NetworkGroups.Single().Id, Is.EqualTo(kCatalogGroupId));
                    Assert.That(resolver.Calls, Is.Empty);
                    Assert.That(client.Calls, Has.Count.EqualTo(1));
                });
            }
            finally
            {
                FWO.Services.ServiceProvider.Services = originalServices;
            }
        }

        [Test]
        public async Task ResolveFlowGroupMembers_WithoutAnyResolver_ReturnsNull()
        {
            WfHandler wfHandler = new();

            FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

            Assert.That(result, Is.Null);
        }

        [Test]
        public async Task ResolveFlowGroupMembers_SuccessfulMiddlewareRequest_ReturnsItsResult()
        {
            GroupResolvingMiddlewareClient client = new(true);
            WfHandler wfHandler = CreateWfHandler(client);

            FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

            Assert.Multiple(() =>
            {
                Assert.That(result?.NetworkGroups.Single().Id, Is.EqualTo(kCatalogGroupId));
                Assert.That(client.Calls.Single().NetworkGroupIds, Is.EqualTo(new List<long> { kCatalogGroupId }));
            });
        }

        [TestCase(false, true, TestName = "ResolveFlowGroupMembers_FailingMiddlewareRequest_ReturnsNull")]
        [TestCase(true, false, TestName = "ResolveFlowGroupMembers_MiddlewareResponseWithoutData_ReturnsNull")]
        public async Task ResolveFlowGroupMembers_UnusableMiddlewareResponse_ReturnsNull(bool successful, bool withData)
        {
            GroupResolvingMiddlewareClient client = new(successful, withData);
            WfHandler wfHandler = CreateWfHandler(client);

            FlowGroupResolutionResult? result = await wfHandler.ResolveFlowGroupMembers(CatalogGroupRequest());

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Null);
                Assert.That(client.Calls, Has.Count.EqualTo(1));
            });
        }

        private static WfHandler CreateWfHandler(MiddlewareClient middlewareClient)
        {
            return new WfHandler((_, _, _, _) => { }, new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(),
                new DeviceApiConnection([]), middlewareClient, WorkflowPhases.planning);
        }

        private static FlowGroupResolutionParameters CatalogGroupRequest()
        {
            return new FlowGroupResolutionParameters { NetworkGroupIds = [kCatalogGroupId] };
        }

        private static FlowGroupResolutionResult CatalogGroupResult(FlowGroupResolutionParameters _)
        {
            return new FlowGroupResolutionResult
            {
                NetworkGroups =
                [
                    new FlowNetworkGroupResolution
                    {
                        Id = kCatalogGroupId,
                        Name = kCatalogGroup,
                        Members = [.. kCatalogGroupMembers.Select(ip => new FlowNetworkMemberResolution { IpStart = ip, IpEnd = ip })]
                    }
                ]
            };
        }

        /// <summary>An access task from the ticket group to the catalog group.</summary>
        private static WfReqTask AccessTask(long ticketId)
        {
            return new WfReqTask
            {
                Id = 2,
                TicketId = ticketId,
                TaskType = WfTaskType.access.ToString(),
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = kTicketGroup, Name = kTicketGroup },
                    new WfReqElement
                    {
                        Field = ElemFieldType.destination.ToString(),
                        FlowNetworkGroupId = kCatalogGroupId,
                        GroupName = kCatalogGroup,
                        Name = kCatalogGroup
                    }
                ]
            };
        }

        /// <summary>A task ordering the ticket group; a member marked for removal is left out.</summary>
        private static WfReqTask GroupTask(long ticketId)
        {
            WfReqTask task = new()
            {
                Id = 1,
                TicketId = ticketId,
                TaskType = WfTaskType.group_create.ToString(),
                Elements =
                [
                    .. kTicketGroupMembers.Select(ip => GroupMember(ip, RequestAction.create)),
                    GroupMember("10.1.0.9", RequestAction.delete)
                ]
            };
            task.SetAddInfo(AdditionalInfoKeys.GrpName, kTicketGroup);
            return task;
        }

        private static WfReqElement GroupMember(string ip, RequestAction action)
        {
            return new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                Cidr = new Cidr(ip),
                GroupName = kTicketGroup,
                RequestAction = action.ToString()
            };
        }

        private sealed class FakeFlowGroupResolver(Func<FlowGroupResolutionParameters, FlowGroupResolutionResult> resolve) : IFlowGroupResolver
        {
            public List<FlowGroupResolutionParameters> Calls { get; } = [];

            public Task<FlowGroupResolutionResult> ResolveFlowGroupMembersAsync(FlowGroupResolutionParameters parameters,
                CancellationToken cancellationToken = default)
            {
                Calls.Add(parameters);
                return Task.FromResult(resolve(parameters));
            }
        }

        private sealed class GroupResolvingMiddlewareClient(bool successful, bool withData = true) : MiddlewareClient("http://localhost/")
        {
            public List<FlowGroupResolutionParameters> Calls { get; } = [];

            public override Task<RestResponse<FlowGroupResolutionResult>> ResolveFlowGroupMembers(FlowGroupResolutionParameters parameters)
            {
                Calls.Add(parameters);
                return Task.FromResult(new RestResponse<FlowGroupResolutionResult>(new RestRequest())
                {
                    StatusCode = successful ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
                    StatusDescription = successful ? "OK" : "Forbidden",
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = successful,
                    Data = successful && withData ? CatalogGroupResult(parameters) : null
                });
            }
        }

        /// <summary>Records every analyzed path and answers each with the same devices.</summary>
        private sealed class DeviceApiConnection(List<Device> devices) : SimulatedApiConnection
        {
            public List<(string Source, string Destination)> AnalyzedPairs { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                string source = variables?.GetType().GetProperty("src")?.GetValue(variables)?.ToString() ?? string.Empty;
                string destination = variables?.GetType().GetProperty("dst")?.GetValue(variables)?.ToString() ?? string.Empty;
                AnalyzedPairs.Add((source, destination));
                return Task.FromResult((QueryResponseType)(object)devices);
            }
        }
    }
}
