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
        /// Loads the external states for a resolver. The icons are only decoration: if the external states cannot be loaded,
        /// this is logged and they are left out, so the page still shows its tickets.
        /// </summary>
        /// <param name="apiConnection">Connection to load the external states with.</param>
        /// <param name="states">The workflow states, already loaded.</param>
        /// <param name="matrices">The matrices of all phases by task type, already loaded (see <see cref="WfHandler.PhaseMatrices"/>).</param>
        public static async Task<WfStateIconResolver> Load(ApiConnection apiConnection, IEnumerable<WfState> states,
            IReadOnlyDictionary<string, Dictionary<WorkflowPhases, StateMatrix>> matrices)
        {
            List<WfExtState> extStates = [];
            try
            {
                extStates = await apiConnection.SendQueryAsync<List<WfExtState>>(RequestQueries.getExtStates) ?? [];
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Workflow state icons", $"External states could not be loaded: {exception.Message}");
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
        /// Derives the icon from the lowest input, started and end states of the active phases:
        /// <list type="bullet">
        /// <item>from the started up to the end state of any active phase the object is in progress;</item>
        /// <item>from the end of the last active phase on it is done, also above the end states of all phases: the matrix does not
        /// tell a success from a rejection or a discard, so these need an external state or a chosen icon;</item>
        /// <item>a state below the input of the first active phase belongs to no phase and has no icon;</item>
        /// <item>before the start of an active request phase it is a draft;</item>
        /// <item>otherwise it waits for the next phase, also in the end state of a phase before the last one.</item>
        /// </list>
        /// </summary>
        private static WfStateIconType DeriveFromMatrix(int stateId, Dictionary<WorkflowPhases, StateMatrix> phaseMatrices)
        {
            List<KeyValuePair<WorkflowPhases, StateMatrix>> activePhases = [.. phaseMatrices.Where(entry => entry.Value.Active).OrderBy(entry => entry.Key)];
            if (activePhases.Count == 0)
            {
                return WfStateIconType.Automatic;
            }
            if (activePhases.Any(entry => entry.Value.LowestStartedState <= stateId && stateId < entry.Value.LowestEndState))
            {
                return WfStateIconType.InProgress;
            }
            if (stateId >= activePhases[^1].Value.LowestEndState)
            {
                return WfStateIconType.Done;
            }
            (WorkflowPhases firstPhase, StateMatrix firstMatrix) = activePhases[0];
            if (stateId < firstMatrix.LowestInputState)
            {
                return WfStateIconType.Automatic;
            }
            return firstPhase == WorkflowPhases.request && stateId < firstMatrix.LowestEndState
                ? WfStateIconType.Draft
                : WfStateIconType.Waiting;
        }
    }
}
