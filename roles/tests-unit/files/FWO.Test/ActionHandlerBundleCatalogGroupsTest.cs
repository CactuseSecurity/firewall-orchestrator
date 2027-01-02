using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Clean-zone bundling of tasks whose elements refer to existing groups without an address of their own.
    /// </summary>
    internal partial class ActionHandlerTest
    {
        private const string kExistingAppRole = "AR-Existing";

        [Test]
        public async Task BundleTasks_WithCleanZones_ResolvesExistingGroupsThroughTheFlowGroupResolver()
        {
            (WfTicket ticket, WfReqTask groupTask, WfReqTask hostTask) = CreateCatalogGroupBundleTicket();
            FakeFlowGroupResolver resolver = new(_ => CatalogGroupResult("10.0.0.8"));
            ActionHandler handler = new(new ActionHandlerTestApiConn { MatrixNetworkZones = CreateBundleNetworkZones() }, CreateBundleWfHandler(null))
            {
                FlowGroupResolver = resolver
            };

            await handler.BundleTasks(CleanZoneBundleAction(), ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Calls.SelectMany(call => call.NetworkGroupNames), Is.EqualTo(new List<string> { kExistingAppRole }));
                Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.EqualTo("bundle-1-2"));
                Assert.That(hostTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.EqualTo("bundle-1-2"));
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZones_DoesNotBundleWhenTheGroupResolverFails()
        {
            (WfTicket ticket, WfReqTask groupTask, WfReqTask hostTask) = CreateCatalogGroupBundleTicket();
            ActionHandler handler = new(new ActionHandlerTestApiConn { MatrixNetworkZones = CreateBundleNetworkZones() }, CreateBundleWfHandler(null))
            {
                FlowGroupResolver = new FakeFlowGroupResolver(_ => throw new InvalidOperationException("catalog unavailable"))
            };

            await handler.BundleTasks(CleanZoneBundleAction(), ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
                Assert.That(hostTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZonesWithoutAnyGroupResolver_DoesNotBundleTheGroupTask()
        {
            (WfTicket ticket, WfReqTask groupTask, _) = CreateCatalogGroupBundleTicket();
            ActionHandler handler = new(new ActionHandlerTestApiConn { MatrixNetworkZones = CreateBundleNetworkZones() }, CreateBundleWfHandler(null));

            await handler.BundleTasks(CleanZoneBundleAction(), ticket, WfObjectScopes.Ticket, null, null);

            Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task BundleTasks_WithCleanZonesOutsideTheMiddleware_ResolvesExistingGroupsThroughTheMiddlewareClient(bool successful)
        {
            (WfTicket ticket, WfReqTask groupTask, _) = CreateCatalogGroupBundleTicket();
            GroupResolvingMiddlewareClient client = new(successful);
            ActionHandler handler = new(new ActionHandlerTestApiConn { MatrixNetworkZones = CreateBundleNetworkZones() }, CreateBundleWfHandler(client));

            await handler.BundleTasks(CleanZoneBundleAction(), ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(client.Calls, Has.Count.EqualTo(1));
                Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), successful ? Is.EqualTo("bundle-1-2") : Is.Empty);
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZones_DoesNotBundleATaskWhoseNameLookupFailedAfterItsIdLookupSucceeded()
        {
            (WfTicket ticket, WfReqTask groupTask, WfReqTask hostTask) = CreateCatalogGroupBundleTicket();
            int sourceIndex = groupTask.Elements.FindIndex(element => element.Field == ElemFieldType.source.ToString());
            groupTask.Elements[sourceIndex] = new WfReqElement
            {
                TaskId = 1,
                Field = ElemFieldType.source.ToString(),
                Name = "AR-ById",
                GroupName = "AR-ById",
                FlowNetworkGroupId = 3,
                RequestAction = RequestAction.create.ToString()
            };
            groupTask.Elements.Add(new WfReqElement
            {
                TaskId = 1,
                Field = ElemFieldType.source.ToString(),
                Name = kExistingAppRole,
                GroupName = kExistingAppRole,
                RequestAction = RequestAction.create.ToString()
            });
            IdOnlyMiddlewareClient client = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn { MatrixNetworkZones = CreateBundleNetworkZones() }, CreateBundleWfHandler(client));

            await handler.BundleTasks(CleanZoneBundleAction(), ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(client.Calls.Select(call => call.NetworkGroupIds.Count > 0 ? "id" : "name"), Is.EqualTo(new List<string> { "id", "name" }));
                Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
                Assert.That(hostTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
            });
        }

        private static (WfTicket Ticket, WfReqTask GroupTask, WfReqTask HostTask) CreateCatalogGroupBundleTicket()
        {
            WfReqTask groupTask = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            int sourceIndex = groupTask.Elements.FindIndex(element => element.Field == ElemFieldType.source.ToString());
            groupTask.Elements[sourceIndex] = new WfReqElement
            {
                TaskId = 1,
                Field = ElemFieldType.source.ToString(),
                Name = kExistingAppRole,
                GroupName = kExistingAppRole,
                RequestAction = RequestAction.create.ToString()
            };
            WfReqTask hostTask = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.1");
            WfTicket ticket = CreateTicket(groupTask, hostTask);
            ticket.Id = 7;
            return (ticket, groupTask, hostTask);
        }

        private static WfHandler CreateBundleWfHandler(MiddlewareClient? middlewareClient)
        {
            if (middlewareClient == null)
            {
                WfHandler wfHandler = new();
                wfHandler.userConfig.DesignatedZoneMatrixId = 21;
                return wfHandler;
            }
            SimulatedUserConfig userConfig = new() { DesignatedZoneMatrixId = 21 };
            return new WfHandler((_, _, _, _) => { }, userConfig, new ClaimsPrincipal(), new ActionHandlerTestApiConn(), middlewareClient, WorkflowPhases.approval);
        }

        private static WfStateAction CleanZoneBundleAction()
        {
            return new WfStateAction
            {
                Name = "Bundle",
                ExternalParams = new BundleTasksActionParams { BundleType = BundleTaskType.TwoOutOfThree, CleanZones = true }.ToExternalParams()
            };
        }

        private static FlowGroupResolutionResult CatalogGroupResult(string memberIp)
        {
            return new FlowGroupResolutionResult
            {
                NetworkGroups =
                [
                    new FlowNetworkGroupResolution { Id = 3, Name = kExistingAppRole, Members = [new() { IpStart = memberIp, IpEnd = memberIp }] }
                ]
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

        private sealed class GroupResolvingMiddlewareClient(bool successful) : MiddlewareClient("http://localhost/")
        {
            public List<FlowGroupResolutionParameters> Calls { get; } = [];

            public override Task<RestResponse<FlowGroupResolutionResult>> ResolveFlowGroupMembers(FlowGroupResolutionParameters parameters)
            {
                Calls.Add(parameters);
                return Task.FromResult(new RestResponse<FlowGroupResolutionResult>(new RestRequest())
                {
                    StatusCode = successful ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = successful,
                    Data = successful ? CatalogGroupResult("10.0.0.8") : null
                });
            }
        }

        /// <summary>Answers lookups by id with the catalog group of that id and rejects lookups by name.</summary>
        private sealed class IdOnlyMiddlewareClient() : MiddlewareClient("http://localhost/")
        {
            public List<FlowGroupResolutionParameters> Calls { get; } = [];

            public override Task<RestResponse<FlowGroupResolutionResult>> ResolveFlowGroupMembers(FlowGroupResolutionParameters parameters)
            {
                Calls.Add(parameters);
                bool byId = parameters.NetworkGroupIds.Count > 0;
                return Task.FromResult(new RestResponse<FlowGroupResolutionResult>(new RestRequest())
                {
                    StatusCode = byId ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = byId,
                    Data = byId ? CatalogGroupResult("10.0.0.8") : null
                });
            }
        }
    }
}
