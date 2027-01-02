using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class WfStateIconResolverTest
    {
        private const string kMaster = nameof(WfTaskType.master);
        private const string kAccess = nameof(WfTaskType.access);

        // default matrix: planning, verification, review and recertification are not active
        [TestCase(0, WfStateIconType.Draft)]
        [TestCase(49, WfStateIconType.Waiting)]
        [TestCase(50, WfStateIconType.Waiting)]
        [TestCase(60, WfStateIconType.InProgress)]
        [TestCase(99, WfStateIconType.Waiting)]
        [TestCase(200, WfStateIconType.Waiting)]
        [TestCase(210, WfStateIconType.InProgress)]
        [TestCase(249, WfStateIconType.Done)]
        [TestCase(299, WfStateIconType.Done)]
        [TestCase(610, WfStateIconType.Done)]
        [TestCase(620, WfStateIconType.Done)]
        [TestCase(600, WfStateIconType.Done)]
        [TestCase(int.MaxValue, WfStateIconType.Done)]
        public void Resolve_DefaultMatrix_DerivesIcon(int stateId, WfStateIconType expected)
        {
            Assert.That(CreateResolver([], []).Resolve(stateId), Is.EqualTo(expected));
        }

        [Test]
        public void Resolve_CustomStateIds_FollowTheMatrix()
        {
            Dictionary<WorkflowPhases, StateMatrix> phases = new()
            {
                [WorkflowPhases.request] = Phase(1, 2, 3),
                [WorkflowPhases.approval] = Phase(3, 5, 7),
                [WorkflowPhases.implementation] = Phase(7, 8, 9)
            };
            WfStateIconResolver resolver = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = phases });

            Assert.That(new List<int> { 1, 2, 3, 5, 7, 8, 9 }.ConvertAll(stateId => resolver.Resolve(stateId)), Is.EqualTo(new List<WfStateIconType>
            {
                WfStateIconType.Draft, WfStateIconType.InProgress, WfStateIconType.Waiting, WfStateIconType.InProgress, WfStateIconType.Waiting,
                WfStateIconType.InProgress, WfStateIconType.Done
            }));
        }

        [Test]
        public void Resolve_WithoutRequestPhase_WaitsBeforeTheFirstStart()
        {
            Dictionary<WorkflowPhases, StateMatrix> phases = new() { [WorkflowPhases.implementation] = Phase(1, 5, 9) };
            WfStateIconResolver resolver = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = phases });

            Assert.That(resolver.Resolve(2), Is.EqualTo(WfStateIconType.Waiting));
        }

        [TestCase(WorkflowPhases.request, 50, WfStateIconType.Automatic)]
        [TestCase(WorkflowPhases.request, 99, WfStateIconType.Automatic)]
        [TestCase(WorkflowPhases.request, 100, WfStateIconType.Draft)]
        [TestCase(WorkflowPhases.implementation, 50, WfStateIconType.Automatic)]
        [TestCase(WorkflowPhases.implementation, 99, WfStateIconType.Automatic)]
        [TestCase(WorkflowPhases.implementation, 100, WfStateIconType.Waiting)]
        public void Resolve_BelowInputOfFirstActivePhase_FindsNoIcon(WorkflowPhases phase, int stateId, WfStateIconType expected)
        {
            Dictionary<WorkflowPhases, StateMatrix> phases = new() { [phase] = Phase(100, 110, 120) };
            WfStateIconResolver resolver = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = phases });

            Assert.That(resolver.Resolve(stateId), Is.EqualTo(expected));
        }

        [TestCase(WorkflowPhases.request, 110)]
        [TestCase(WorkflowPhases.request, 119)]
        [TestCase(WorkflowPhases.approval, 110)]
        [TestCase(WorkflowPhases.approval, 119)]
        [TestCase(WorkflowPhases.implementation, 110)]
        [TestCase(WorkflowPhases.implementation, 119)]
        public void Resolve_BetweenStartedAndEndState_IsInProgress(WorkflowPhases phase, int stateId)
        {
            // the last phase lies below the tested one, so neither its start nor its end may hide the running phase
            Dictionary<WorkflowPhases, StateMatrix> phases = new()
            {
                [phase] = Phase(100, 110, 120),
                [WorkflowPhases.recertification] = Phase(10, 20, 30)
            };
            WfStateIconResolver resolver = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = phases });

            Assert.That(resolver.Resolve(stateId), Is.EqualTo(WfStateIconType.InProgress));
        }

        [Test]
        public void Resolve_UsesMatrixOfTaskType_AndMasterForUnknownTypes()
        {
            Dictionary<WorkflowPhases, StateMatrix> accessPhases = new() { [WorkflowPhases.implementation] = Phase(0, 50, 100) };
            WfStateIconResolver resolver = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>>
            {
                [kMaster] = DefaultPhases(),
                [kAccess] = accessPhases
            });

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(99, kAccess), Is.EqualTo(WfStateIconType.InProgress));
                Assert.That(resolver.Resolve(99), Is.EqualTo(WfStateIconType.Waiting));
                Assert.That(resolver.Resolve(99, "unknown"), Is.EqualTo(WfStateIconType.Waiting));
            });
        }

        [Test]
        public void Resolve_ExternalStates_OverrideTheMatrix()
        {
            List<WfExtState> extStates =
            [
                new() { Name = nameof(ExtStates.Done), StateId = 600 },
                new() { Name = nameof(ExtStates.Rejected), StateId = 249 },
                new() { Name = nameof(ExtStates.Rejected), StateId = 700 },
                new() { Name = nameof(ExtStates.Done), StateId = 700 },
                new() { Name = nameof(ExtStates.ExtReqRejected), StateId = 210 },
                new() { Name = nameof(ExtStates.Done), StateId = null }
            ];
            WfStateIconResolver resolver = CreateResolver([], extStates);

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(600), Is.EqualTo(WfStateIconType.Done));
                Assert.That(resolver.Resolve(249), Is.EqualTo(WfStateIconType.Rejected));
                Assert.That(resolver.Resolve(700), Is.EqualTo(WfStateIconType.Rejected));
                Assert.That(resolver.Resolve(210), Is.EqualTo(WfStateIconType.InProgress));
            });
        }

        [Test]
        public void Resolve_DiscardTransitionNextToMappedRejection_OnlyMappedStateIsRejected()
        {
            // the default matrix leaves the workflow early both to Discarded (0 and 49 -> 620) and to Rejected (60 -> 610)
            WfStateIconResolver resolver = CreateResolver([], [new() { Name = nameof(ExtStates.Rejected), StateId = 610 }]);

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(620), Is.EqualTo(WfStateIconType.Done));
                Assert.That(resolver.Resolve(610), Is.EqualTo(WfStateIconType.Rejected));
            });
        }

        [Test]
        public void Resolve_ChosenIcon_OverridesExternalStateAndMatrix()
        {
            List<WfState> states =
            [
                new() { Id = 99, IconType = nameof(WfStateIconType.PhaseDone) },
                new() { Id = 210, IconType = nameof(WfStateIconType.Rework) },
                new() { Id = 600, IconType = nameof(WfStateIconType.Discarded) },
                new() { Id = 60, IconType = "NotAnIcon" }
            ];
            WfStateIconResolver resolver = CreateResolver(states, [new() { Name = nameof(ExtStates.Done), StateId = 600 }]);

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(99), Is.EqualTo(WfStateIconType.PhaseDone));
                Assert.That(resolver.Resolve(210), Is.EqualTo(WfStateIconType.Rework));
                Assert.That(resolver.Resolve(600), Is.EqualTo(WfStateIconType.Discarded));
                Assert.That(resolver.Resolve(60), Is.EqualTo(WfStateIconType.InProgress));
            });
        }

        [Test]
        public void Resolve_WithoutMatrixOrActivePhase_FindsNoIcon()
        {
            Dictionary<WorkflowPhases, StateMatrix> phases = new() { [WorkflowPhases.request] = Phase(0, 1, 2, active: false) };
            WfStateIconResolver inactive = new([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = phases });

            Assert.Multiple(() =>
            {
                Assert.That(new WfStateIconResolver().Resolve(1), Is.EqualTo(WfStateIconType.Automatic));
                Assert.That(inactive.Resolve(1), Is.EqualTo(WfStateIconType.Automatic));
            });
        }

        [Test]
        public async Task Load_FailingQuery_KeepsChosenIcons()
        {
            WfStateIconResolver resolver = await WfStateIconResolver.Load(new IconApiConnection(fail: true),
                [new WfState { Id = 1, IconType = nameof(WfStateIconType.Trouble) }], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>>());

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(1), Is.EqualTo(WfStateIconType.Trouble));
                Assert.That(resolver.Resolve(2), Is.EqualTo(WfStateIconType.Automatic));
            });
        }

        [Test]
        public async Task Load_ReadsExternalStatesAndUsesTheGivenMatrices()
        {
            WfStateIconResolver resolver = await WfStateIconResolver.Load(new IconApiConnection(fail: false), [],
                new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = DefaultPhases() });

            Assert.Multiple(() =>
            {
                Assert.That(resolver.Resolve(7), Is.EqualTo(WfStateIconType.Done));
                Assert.That(resolver.Resolve(60), Is.EqualTo(WfStateIconType.InProgress));
            });
        }

        private static WfStateIconResolver CreateResolver(List<WfState> states, List<WfExtState> extStates)
        {
            return new WfStateIconResolver(states, extStates, new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> { [kMaster] = DefaultPhases() });
        }

        private static Dictionary<WorkflowPhases, StateMatrix> DefaultPhases()
        {
            StateMatrix request = Phase(0, 49, 49);
            request.Matrix = new() { [0] = [0, 49, 620], [49] = [49, 620], [620] = [620] };
            StateMatrix approval = Phase(49, 60, 99);
            approval.Matrix = new() { [49] = [60], [60] = [60, 99, 610], [99] = [99], [610] = [610] };
            return new()
            {
                [WorkflowPhases.request] = request,
                [WorkflowPhases.approval] = approval,
                [WorkflowPhases.planning] = Phase(99, 110, 149, active: false),
                [WorkflowPhases.implementation] = Phase(99, 210, 249),
                [WorkflowPhases.recertification] = Phase(299, 310, 349, active: false)
            };
        }

        private static StateMatrix Phase(int input, int started, int end, bool active = true)
        {
            return new() { LowestInputState = input, LowestStartedState = started, LowestEndState = end, Active = active };
        }

        private sealed class IconApiConnection(bool fail) : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (!fail && query == RequestQueries.getExtStates)
                {
                    List<WfExtState> extStates = [new() { Name = nameof(ExtStates.Done), StateId = 7 }];
                    return Task.FromResult((QueryResponseType)(object)extStates);
                }
                throw new InvalidOperationException("Simulated failure");
            }
        }
    }
}
