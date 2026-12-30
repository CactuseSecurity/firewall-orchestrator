using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Finds the kind of icon of a workflow state: first the icon chosen in the state definition, then the external states
    /// "Done" and "Rejected" mapped to the state, then its position in the state matrix of the task type.
    /// </summary>
    public class WfStateIconResolver
    {
        private readonly Dictionary<int, WfStateIconType> chosenTypes;
        private readonly Dictionary<int, WfStateIconType> externalTypes;
        private readonly IReadOnlyDictionary<string, Dictionary<WorkflowPhases, StateMatrix>> matrices;

        /// <summary>
        /// Creates a resolver without any configuration: it finds no icon for any state.
        /// </summary>
        public WfStateIconResolver() : this([], [], new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>>())
        { }

        /// <summary>
        /// Creates a resolver from already loaded configuration.
        /// </summary>
        /// <param name="states">The workflow states.</param>
        /// <param name="extStates">The mapping of external to internal states.</param>
        /// <param name="matrices">The matrices of all phases by task type; tickets use the master matrix.</param>
        public WfStateIconResolver(IEnumerable<WfState> states, IEnumerable<WfExtState> extStates,
            IReadOnlyDictionary<string, Dictionary<WorkflowPhases, StateMatrix>> matrices)
        {
            chosenTypes = states
                .Select(state => (state.Id, IconType: WfState.ParseIconType(state.IconType)))
                .Where(state => state.IconType != WfStateIconType.Automatic)
                .ToDictionary(state => state.Id, state => state.IconType);
            externalTypes = MapExternalStates(extStates);
            this.matrices = matrices;
        }

        /// <summary>
        /// Loads the external states and the state matrices of all task types. The icons are only decoration: what cannot be
        /// loaded is logged and left out, so the page still shows its tickets.
        /// </summary>
        /// <param name="apiConnection">Connection to load the configuration with.</param>
        /// <param name="states">The workflow states, already loaded.</param>
        public static async Task<WfStateIconResolver> Load(ApiConnection apiConnection, IEnumerable<WfState> states)
        {
            List<WfExtState> extStates = [];
            Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> matrices = [];
            try
            {
                extStates = await apiConnection.SendQueryAsync<List<WfExtState>>(RequestQueries.getExtStates) ?? [];
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Workflow state icons", $"External states could not be loaded: {exception.Message}");
            }
            try
            {
                // one query for the configuration of all task types instead of one per task type
                StateMatrixConfigurationBatch configurationBatch = new();
                foreach (WfTaskType taskType in Enum.GetValues<WfTaskType>())
                {
                    GlobalStateMatrix globalMatrix = GlobalStateMatrix.Create();
                    globalMatrix.ConfigurationBatch = configurationBatch;
                    await globalMatrix.Init(apiConnection, taskType);
                    matrices[taskType.ToString()] = globalMatrix.GlobalMatrix;
                }
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Workflow state icons", $"State matrices could not be loaded: {exception.Message}");
            }
            return new WfStateIconResolver(states, extStates, matrices);
        }

        /// <summary>
        /// Returns the kind of icon of a state, or <see cref="WfStateIconType.Automatic"/> if none can be derived.
        /// </summary>
        /// <param name="stateId">The state.</param>
        /// <param name="taskType">Task type of the object in this state; null for a ticket (master matrix).</param>
        public WfStateIconType Resolve(int stateId, string? taskType = null)
        {
            if (chosenTypes.TryGetValue(stateId, out WfStateIconType chosenType))
            {
                return chosenType;
            }
            if (externalTypes.TryGetValue(stateId, out WfStateIconType externalType))
            {
                return externalType;
            }
            if (matrices.TryGetValue(taskType ?? nameof(WfTaskType.master), out Dictionary<WorkflowPhases, StateMatrix>? phaseMatrices)
                || matrices.TryGetValue(nameof(WfTaskType.master), out phaseMatrices))
            {
                return DeriveFromMatrix(stateId, phaseMatrices);
            }
            return WfStateIconType.Automatic;
        }

        /// <summary>
        /// Maps the internal states of the external states "Done" and "Rejected". A state mapped to both counts as rejected.
        /// </summary>
        private static Dictionary<int, WfStateIconType> MapExternalStates(IEnumerable<WfExtState> extStates)
        {
            Dictionary<int, WfStateIconType> types = [];
            foreach (WfExtState extState in extStates.Where(extState => extState.StateId != null))
            {
                if (extState.Name == nameof(ExtStates.Rejected))
                {
                    types[extState.StateId!.Value] = WfStateIconType.Rejected;
                }
                else if (extState.Name == nameof(ExtStates.Done))
                {
                    types.TryAdd(extState.StateId!.Value, WfStateIconType.Done);
                }
            }
            return types;
        }

        /// <summary>
        /// Derives the icon from the lowest started and end states of the active phases.
        /// </summary>
        private static WfStateIconType DeriveFromMatrix(int stateId, Dictionary<WorkflowPhases, StateMatrix> phaseMatrices)
        {
            List<KeyValuePair<WorkflowPhases, StateMatrix>> activePhases = [.. phaseMatrices.Where(entry => entry.Value.Active).OrderBy(entry => entry.Key)];
            if (activePhases.Count == 0)
            {
                return WfStateIconType.Automatic;
            }
            if (stateId >= activePhases[^1].Value.LowestEndState)
            {
                return DeriveClosedState(stateId, phaseMatrices, activePhases);
            }
            if (activePhases[0].Key == WorkflowPhases.request && stateId < activePhases[0].Value.LowestEndState)
            {
                return WfStateIconType.Draft;
            }
            (WorkflowPhases startedPhase, StateMatrix? startedMatrix) = activePhases.LastOrDefault(entry => entry.Value.LowestStartedState <= stateId);
            if (startedMatrix == null)
            {
                return WfStateIconType.Waiting;
            }
            if (stateId < startedMatrix.LowestEndState)
            {
                return WfStateIconType.InProgress;
            }
            // a submitted request only waits for the next phase, while the end of any other phase is a result
            return stateId == startedMatrix.LowestEndState && startedPhase != WorkflowPhases.request
                ? WfStateIconType.PhaseDone
                : WfStateIconType.Waiting;
        }

        /// <summary>
        /// Derives the icon of a state from the end of the last active phase on. Above the end states of all phases a state lies
        /// outside the regular workflow: it is a rejection if a phase before the last one can lead to it. Any other such state
        /// stays without icon, as the matrix does not tell a success from a rejection.
        /// </summary>
        private static WfStateIconType DeriveClosedState(int stateId, Dictionary<WorkflowPhases, StateMatrix> phaseMatrices,
            List<KeyValuePair<WorkflowPhases, StateMatrix>> activePhases)
        {
            if (stateId <= phaseMatrices.Values.Max(matrix => matrix.LowestEndState))
            {
                return WfStateIconType.Done;
            }
            bool leavesWorkflowEarly = activePhases.SkipLast(1)
                .Any(entry => entry.Value.Matrix.Values.Any(targetStates => targetStates.Contains(stateId)));
            return leavesWorkflowEarly ? WfStateIconType.Rejected : WfStateIconType.Automatic;
        }
    }
}
