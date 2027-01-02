using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.PathAnalysis;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests the automatic creation of the implementation tasks of an access task whose source is a Flow catalog group,
    /// with the network zone tree algorithm: the gateways of the group members are only known if the group can be read.
    /// </summary>
    [TestFixture]
    internal class WfHandlerAutoPlanGroupResolutionTest
    {
        private const int kGlobalNodeId = 1;
        private const string kCatalogGroupName = "AR-Zone-A";
        private const int kDesignatedMatrixId = 7;

        private static readonly List<int?> kGatewaysOfBothSources =
        [
            PathAnalysisTestData.kAccessADeviceId,
            PathAnalysisTestData.kCoreDeviceId,
            PathAnalysisTestData.kAccessBDeviceId
        ];

        /// <summary>
        /// With the catalog available, the access task gets the gateways of the literal source (zone B) and of the group
        /// member (zone A). With the catalog lookup failing it gets none, not even the fallback task, and the user is
        /// told; so a later run, which only creates the tasks of a request task without any, creates all of them.
        /// </summary>
        [Test]
        public async Task AccessTask_WithAnUnreadableCatalogGroup_CreatesNoTaskUntilTheGroupCanBeRead()
        {
            List<string> messages = [];
            WfReqTask withCatalog = CreateAccessTask();
            WfReqTask withoutCatalog = CreateAccessTask();

            await InvokeAutoCreateImplTasks(CreateHandler(new CatalogFlowGroupResolver(), messages), withCatalog);
            int messagesWithCatalog = messages.Count;
            await InvokeAutoCreateImplTasks(CreateHandler(new FailingFlowGroupResolver(), messages), withoutCatalog);
            List<string> messagesWithoutCatalog = [.. messages.Skip(messagesWithCatalog)];
            await InvokeAutoCreateImplTasks(CreateHandler(new CatalogFlowGroupResolver(), messages), withoutCatalog);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(withCatalog), Is.EquivalentTo(kGatewaysOfBothSources));
                Assert.That(messagesWithCatalog, Is.Zero);
                Assert.That(messagesWithoutCatalog, Is.EqualTo(new List<string> { "No tasks for Access: groups unresolved" }));
                Assert.That(DeviceIds(withoutCatalog), Is.EquivalentTo(kGatewaysOfBothSources), "the next run, with the catalog available");
            });
        }

        /// <summary>A literal source in zone B, a catalog group source with a member in zone A, a destination in zone B.</summary>
        private static WfReqTask CreateAccessTask()
        {
            WfReqTask reqTask = new() { Id = 8, TaskType = WfTaskType.access.ToString(), Title = "Access" };
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = PathAnalysisTestData.kInZoneB });
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), Name = kCatalogGroupName, GroupName = kCatalogGroupName });
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = PathAnalysisTestData.kInZoneB });
            return reqTask;
        }

        private static WfHandler CreateHandler(IFlowGroupResolver resolver, List<string> messages)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, displayName: "Global");
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, true);
            SimulatedGlobalConfig globalConfig = new() { DesignatedZoneMatrixId = kDesignatedMatrixId };
            return new WfHandler(new SimulatedUserConfig { ReqDeviceInput = ReqDeviceInputOptions.never }, api, WorkflowPhases.planning, null,
                displayMessage: (_, _, text, _) => messages.Add(text))
            {
                Devices = [.. kGatewaysOfBothSources.Select(id => new Device { Id = id!.Value, Name = $"gw-{id}" })],
                PathAnalyzerOverride = new NetworkZoneTreePathAnalyzer(PathAnalysisTestData.CreateApiConnection(), globalConfig),
                PathAnalysisFlowGroupResolver = resolver
            };
        }

        private static async Task InvokeAutoCreateImplTasks(WfHandler handler, WfReqTask reqTask)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("AutoCreateImplTasks", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "AutoCreateImplTasks");
            await (Task)method.Invoke(handler, [reqTask])!;
        }

        private static List<int?> DeviceIds(WfReqTask reqTask)
        {
            return [.. reqTask.ImplementationTasks.Select(implTask => implTask.DeviceId)];
        }

        /// <summary>Returns the catalog group with its member in zone A.</summary>
        private sealed class CatalogFlowGroupResolver : IFlowGroupResolver
        {
            public Task<FlowGroupResolutionResult> ResolveFlowGroupMembersAsync(FlowGroupResolutionParameters parameters,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new FlowGroupResolutionResult
                {
                    NetworkGroups =
                    [
                        new FlowNetworkGroupResolution
                        {
                            Name = kCatalogGroupName,
                            Members = [new FlowNetworkMemberResolution { IpStart = PathAnalysisTestData.kInZoneA, IpEnd = PathAnalysisTestData.kInZoneA }]
                        }
                    ]
                });
            }
        }

        private sealed class FailingFlowGroupResolver : IFlowGroupResolver
        {
            public Task<FlowGroupResolutionResult> ResolveFlowGroupMembersAsync(FlowGroupResolutionParameters parameters,
                CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("simulated catalog failure");
            }
        }
    }
}
