using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Workflow;
using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Services.Workflow
{
    public class StateMatrix
    {
        [JsonProperty("matrix"), JsonPropertyName("matrix")]
        public Dictionary<int, List<int>> Matrix { get; set; } = [];

        [JsonProperty("derived_states"), JsonPropertyName("derived_states")]
        public Dictionary<int, int> DerivedStates { get; set; } = [];

        [JsonProperty("lowest_input_state"), JsonPropertyName("lowest_input_state")]
        public int LowestInputState { get; set; }

        [JsonProperty("lowest_start_state"), JsonPropertyName("lowest_start_state")]
        public int LowestStartedState { get; set; }

        [JsonProperty("lowest_end_state"), JsonPropertyName("lowest_end_state")]
        public int LowestEndState { get; set; }

        [JsonProperty("active"), JsonPropertyName("active")]
        public bool Active { get; set; }

        [JsonProperty("phase_visibility_mode"), JsonPropertyName("phase_visibility_mode")]
        public PhaseVisibilityMode VisibilityMode { get; set; } = PhaseVisibilityMode.AnyTask;

        [JsonProperty("promotion_mode"), JsonPropertyName("promotion_mode")]
        public PromotionMode PromotionMode { get; set; } = PromotionMode.Both;

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public Dictionary<int, List<int>> StateVisibilityGroupIds { get; set; } = [];

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public HashSet<int> ExclusiveVisibilityGroupIds { get; set; } = [];

        public HashSet<int> AutomaticOnlyStates { get; set; } = [];
        public Dictionary<WorkflowPhases, bool> PhaseActive = [];
        public bool IsLastActivePhase = true;
        /// <summary>Lowest input state of the implementation phase.</summary>
        public int MinImplTasksNeeded;
        public int MinTicketCompleted;
        public int ApprovalLowestEndState;

        /// <summary>
        /// Outcomes of the approval phase: the states of the approval phase matrix from its lowest end state on (e.g. 99
        /// "approved" and 610 "rejected"). An approval ends in one of these states.
        /// </summary>
        public HashSet<int> ApprovalEndStates = [];

        /// <summary>
        /// Highest lowest end state of all phases. The regular workflow of a task runs through the phases up to this state; a
        /// state above it lies outside this flow, e.g. a task that was rejected or discarded.
        /// </summary>
        public int HighestPhaseEndState;

        /// <summary>
        /// Lowest end state of the implementation phase: a task in this state or above is implemented or finished
        /// otherwise, e.g. rejected, so it is not written to a firewall or handed to an external ticket system again.
        /// </summary>
        public int ImplementationLowestEndState;

        /// <summary>
        /// Lowest end state of the planning phase if the planning phase is active; null otherwise. Implementation tasks of
        /// a request task below this state are still being planned, so they are not written to a firewall yet.
        /// </summary>
        public int? PlanningLowestEndState;

        /// <summary>
        /// Lowest state in which a request task is ready for the implementation: the lowest input state of the
        /// implementation, raised to the end state of an active planning or verification phase.
        /// </summary>
        public int ImplementationReadyState;

        public async Task Init(WorkflowPhases phase, ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
        {
            await Init(phase, apiConnection, await apiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates), taskType);
        }

        /// <summary>
        /// Initializes the state matrix from workflow config and an already loaded state list.
        /// </summary>
        /// <param name="phase">The workflow phase.</param>
        /// <param name="apiConnection">Connection to load the configuration with.</param>
        /// <param name="preloadedStates">The workflow states.</param>
        /// <param name="taskType">The task type.</param>
        /// <param name="configurationBatch">Loads the configuration of all task types at once; null to load only this task type.</param>
        /// <returns>The loaded matrices of all phases of the task type.</returns>
        public async Task<Dictionary<WorkflowPhases, StateMatrix>> Init(WorkflowPhases phase, ApiConnection apiConnection, List<WfState> preloadedStates, WfTaskType taskType = WfTaskType.master,
            StateMatrixConfigurationBatch? configurationBatch = null)
        {
            GlobalStateMatrix glbStateMatrix = GlobalStateMatrix.Create();
            glbStateMatrix.ConfigurationBatch = configurationBatch;
            await glbStateMatrix.Init(apiConnection, taskType);
            Matrix = glbStateMatrix.GlobalMatrix[phase].Matrix;
            DerivedStates = glbStateMatrix.GlobalMatrix[phase].DerivedStates;
            LowestInputState = glbStateMatrix.GlobalMatrix[phase].LowestInputState;
            LowestStartedState = glbStateMatrix.GlobalMatrix[phase].LowestStartedState;
            LowestEndState = glbStateMatrix.GlobalMatrix[phase].LowestEndState;
            Active = glbStateMatrix.GlobalMatrix[phase].Active;
            VisibilityMode = glbStateMatrix.GlobalMatrix[phase].VisibilityMode;
            PromotionMode = glbStateMatrix.GlobalMatrix[phase].PromotionMode;
            StateVisibilityGroupIds = glbStateMatrix.GlobalMatrix[phase].StateVisibilityGroupIds.ToDictionary(entry => entry.Key, entry => entry.Value.ToList());
            ExclusiveVisibilityGroupIds = [.. glbStateMatrix.GlobalMatrix[phase].ExclusiveVisibilityGroupIds];
            AutomaticOnlyStates = preloadedStates.Where(state => state.AutomaticOnly).Select(state => state.Id).ToHashSet();
            ApprovalLowestEndState = glbStateMatrix.GlobalMatrix[WorkflowPhases.approval].LowestEndState;
            ApprovalEndStates = GetApprovalEndStates(glbStateMatrix.GlobalMatrix[WorkflowPhases.approval]);
            HighestPhaseEndState = glbStateMatrix.GlobalMatrix.Values.Select(phaseMatrix => phaseMatrix.LowestEndState).DefaultIfEmpty().Max();
            foreach (var phas in glbStateMatrix.GlobalMatrix)
            {
                PhaseActive.Add(phas.Key, glbStateMatrix.GlobalMatrix[phas.Key].Active);
                if (glbStateMatrix.GlobalMatrix[phas.Key].Active && phas.Key > phase)
                {
                    IsLastActivePhase = false;
                }
            }
            MinImplTasksNeeded = glbStateMatrix.GlobalMatrix[WorkflowPhases.implementation].LowestInputState;
            WorkflowPhases lastActivePhase = PhaseActive
                .Where(entry => entry.Value)
                .Select(entry => entry.Key)
                .DefaultIfEmpty(phase)
                .Max();
            MinTicketCompleted = glbStateMatrix.GlobalMatrix[lastActivePhase].LowestEndState;
            ImplementationLowestEndState = glbStateMatrix.GlobalMatrix.TryGetValue(WorkflowPhases.implementation, out StateMatrix? implementationMatrix)
                ? implementationMatrix.LowestEndState
                : MinTicketCompleted;
            bool planningActive = PhaseActive.TryGetValue(WorkflowPhases.planning, out bool active) && active;
            PlanningLowestEndState = planningActive && glbStateMatrix.GlobalMatrix.TryGetValue(WorkflowPhases.planning, out StateMatrix? planningMatrix)
                ? planningMatrix.LowestEndState
                : null;
            ImplementationReadyState = GetImplementationReadyState(glbStateMatrix.GlobalMatrix, MinImplTasksNeeded);
            return glbStateMatrix.GlobalMatrix;
        }

        /// <summary>
        /// Returns the state a pending approval takes when its request task moves into the given state without the approval
        /// being decided. Only the configured matrices are used, no particular state:
        /// <list type="bullet">
        /// <item>a state before the end of the approval phase is taken over, so the approval follows its request task;</item>
        /// <item>an outcome of the approval phase (see <see cref="ApprovalEndStates"/>, e.g. a rejection) is taken over;</item>
        /// <item>a state above <see cref="HighestPhaseEndState"/> is outside the regular workflow (e.g. a discarded task) and is
        /// taken over, so no approval is made up for a task that has not passed the approval;</item>
        /// <item>any other state lies in a phase after the approval, so the task has passed it: the approval is approved.</item>
        /// </list>
        /// </summary>
        /// <param name="requestTaskState">New state of the request task.</param>
        public int GetApprovalStateForRequestTask(int requestTaskState)
        {
            if (requestTaskState < ApprovalLowestEndState
                || ApprovalEndStates.Contains(requestTaskState)
                || requestTaskState > HighestPhaseEndState)
            {
                return requestTaskState;
            }
            return ApprovalLowestEndState;
        }

        /// <summary>
        /// Whether an approval in the given state is decided, i.e. approved or in another outcome of the approval phase. A
        /// decided approval gets an approval date and an approver; an approval closed in a state outside the regular workflow
        /// (e.g. because its request task was discarded) does not, as nobody decided it.
        /// </summary>
        /// <param name="approvalState">State of the approval.</param>
        public bool IsApprovalDecision(int approvalState)
        {
            return approvalState == ApprovalLowestEndState || ApprovalEndStates.Contains(approvalState);
        }

        /// <summary>
        /// Returns the states of the approval phase matrix (sources and targets of its transitions) from its lowest end state on.
        /// </summary>
        /// <param name="approvalMatrix">Matrix of the approval phase.</param>
        public static HashSet<int> GetApprovalEndStates(StateMatrix approvalMatrix)
        {
            return [.. approvalMatrix.Matrix.Keys
                .Concat(approvalMatrix.Matrix.Values.SelectMany(targetStates => targetStates))
                .Where(state => state >= approvalMatrix.LowestEndState)];
        }

        /// <summary>
        /// The lowest input state of the implementation, raised to the highest end state of the active phases between
        /// the approval and the implementation.
        /// </summary>
        /// <param name="phaseMatrices">Matrices of all phases.</param>
        /// <param name="implementationInputState">Lowest input state of the implementation.</param>
        public static int GetImplementationReadyState(Dictionary<WorkflowPhases, StateMatrix> phaseMatrices, int implementationInputState)
        {
            return phaseMatrices
                .Where(entry => entry.Key > WorkflowPhases.approval && entry.Key < WorkflowPhases.implementation && entry.Value.Active)
                .Select(entry => entry.Value.LowestEndState)
                .Append(implementationInputState)
                .Max();
        }

        public bool getNextActivePhase(ref WorkflowPhases phase)
        {
            foreach (var tmpPhase in PhaseActive.OrderBy(entry => entry.Key))
            {
                if (tmpPhase.Key > phase && tmpPhase.Value)
                {
                    phase = tmpPhase.Key;
                    return true;
                }
            }
            return false;
        }

        public List<int> getAllowedTransitions(int stateIn, bool allowAutomaticOnlyStates = false)
        {
            if (!Matrix.TryGetValue(stateIn, out List<int>? value))
            {
                return [];
            }

            if (allowAutomaticOnlyStates)
            {
                return value;
            }

            return value.Where(stateId => !AutomaticOnlyStates.Contains(stateId)).ToList();
        }

        /// <summary>
        /// Returns the visibility groups that protect the given state.
        /// </summary>
        public List<int> GetVisibilityGroupIds(int stateId)
        {
            return StateVisibilityGroupIds.TryGetValue(stateId, out List<int>? visibilityGroupIds)
                ? visibilityGroupIds
                : [];
        }

        /// <summary>
        /// Returns true when the given visibility-group ids grant access to the state.
        /// </summary>
        public bool CanAccessState(int stateId, IEnumerable<int> userVisibilityGroupIds)
        {
            return CanAccessState(stateId, userVisibilityGroupIds, ExclusiveVisibilityGroupIds);
        }

        /// <summary>
        /// Returns true when the given visibility-group ids grant access to the state.
        /// </summary>
        public bool CanAccessState(int stateId, IEnumerable<int> userVisibilityGroupIds, IEnumerable<int>? exclusiveVisibilityGroupIds)
        {
            List<int> requiredGroupIds = GetVisibilityGroupIds(stateId);
            if (requiredGroupIds.Count == 0)
            {
                // Untagged states stay visible unless the user belongs to any exclusive visibility group.
                return !HasExclusiveVisibilityGroupMembership(userVisibilityGroupIds, exclusiveVisibilityGroupIds);
            }

            HashSet<int> allowedGroupIds = userVisibilityGroupIds as HashSet<int> ?? userVisibilityGroupIds.ToHashSet();
            return requiredGroupIds.Any(allowedGroupIds.Contains);
        }

        private bool HasExclusiveVisibilityGroupMembership(IEnumerable<int> userVisibilityGroupIds, IEnumerable<int>? exclusiveVisibilityGroupIds)
        {
            IEnumerable<int> groupsToCheck = exclusiveVisibilityGroupIds ?? ExclusiveVisibilityGroupIds;
            if (!groupsToCheck.Any())
            {
                return false;
            }

            HashSet<int> allowedGroupIds = userVisibilityGroupIds as HashSet<int> ?? userVisibilityGroupIds.ToHashSet();
            return groupsToCheck.Any(allowedGroupIds.Contains);
        }

        public int getDerivedStateFromSubStates(List<int> statesIn)
        {
            if (statesIn.Count == 0)
            {
                return 0;
            }
            int stateOut;
            DerivedStateTracking tracking = new(LowestInputState, 0, LowestEndState, int.MaxValue);
            TaskCounters counters = new();
            foreach (int state in statesIn)
            {
                UpdateDerivedStateTracking(state, ref tracking, ref counters);
            }

            if (counters.BackAssignedTasks > 0)
            {
                stateOut = tracking.BackAssignedState;
            }
            else if (counters.InWorkTasks > 0)
            {
                stateOut = tracking.InWorkState;
            }
            else if (counters.FinishedTasks == statesIn.Count)
            {
                stateOut = tracking.MinFinishedState;
            }
            else if (counters.OpenTasks == statesIn.Count)
            {
                stateOut = tracking.InitState;
            }
            else
            {
                stateOut = LowestStartedState;
            }

            if (DerivedStates.TryGetValue(stateOut, out int derivedState))
            {
                return derivedState;
            }
            return stateOut;
        }

        private readonly record struct DerivedStateTracking(int BackAssignedState, int InitState, int InWorkState, int MinFinishedState);

        private struct TaskCounters
        {
            public int BackAssignedTasks;
            public int OpenTasks;
            public int InWorkTasks;
            public int FinishedTasks;
        }

        private void UpdateDerivedStateTracking(int state, ref DerivedStateTracking tracking, ref TaskCounters counters)
        {
            if (state < LowestInputState)
            {
                counters.BackAssignedTasks++;
                tracking = tracking with { BackAssignedState = Math.Min(state, tracking.BackAssignedState) };
            }
            else if (state < LowestStartedState)
            {
                counters.OpenTasks++;
                tracking = tracking with { InitState = state };
            }
            else if (state < LowestEndState)
            {
                counters.InWorkTasks++;
                tracking = tracking with { InWorkState = Math.Min(state, tracking.InWorkState) };
            }
            else
            {
                counters.FinishedTasks++;
                tracking = tracking with { MinFinishedState = Math.Min(state, tracking.MinFinishedState) };
            }
        }
    }

    public class GlobalStateMatrix
    {
        public static Func<GlobalStateMatrix> Factory { get; set; } = () => new GlobalStateMatrix();

        public static GlobalStateMatrix Create()
        {
            return Factory();
        }

        [JsonProperty("config_value"), JsonPropertyName("config_value")]
        public Dictionary<WorkflowPhases, StateMatrix> GlobalMatrix { get; set; } = [];

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public int ConfigurationId { get; private set; }

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public string ConfigurationName { get; private set; } = "";

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public Dictionary<WorkflowPhases, StateMatrixPhaseBinding> PhaseBindings { get; private set; } = [];

        internal Dictionary<WorkflowPhases, StateMatrix> OriginalGlobalMatrix { get; private set; } = [];

        /// <summary>
        /// Loads the active configuration of all task types at once for the matrices of one initialization; null to load
        /// only the task type of this matrix. Not used for a named configuration.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public StateMatrixConfigurationBatch? ConfigurationBatch { get; set; }

        public virtual async Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
        {
            await Load(apiConnection, taskType, null);
        }

        /// <summary>
        /// Initializes the matrix from a specifically named workflow configuration.
        /// </summary>
        public virtual async Task Init(ApiConnection apiConnection, WfTaskType taskType, string configurationName)
        {
            await Load(apiConnection, taskType, configurationName);
        }

        private async Task Load(ApiConnection apiConnection, WfTaskType taskType, string? configurationName)
        {
            StateMatrixConfigurationSnapshot snapshot = configurationName == null && ConfigurationBatch != null
                ? await ConfigurationBatch.Take(apiConnection, taskType)
                : await StateMatrixConfigurationRepository.Load(apiConnection, taskType, configurationName);
            ConfigurationId = snapshot.ConfigurationId;
            ConfigurationName = snapshot.ConfigurationName;
            GlobalMatrix = snapshot.Matrices;
            PhaseBindings = snapshot.PhaseBindings;
            OriginalGlobalMatrix = CloneMatrices(GlobalMatrix);
        }

        /// <summary>
        /// Persists this task-type matrix into its currently bound workflow configuration.
        /// </summary>
        public virtual async Task Save(ApiConnection apiConnection)
        {
            await StateMatrixConfigurationRepository.Update(apiConnection, this);
        }

        /// <summary>
        /// Determines whether deferred phase or derived-state values differ from the loaded snapshot.
        /// Transition values are persisted separately and are intentionally ignored.
        /// </summary>
        public bool HasUnsavedChanges()
        {
            if (OriginalGlobalMatrix.Count == 0)
            {
                return false;
            }
            if (GlobalMatrix.Count != OriginalGlobalMatrix.Count)
            {
                return true;
            }
            return GlobalMatrix.Any(entry => !OriginalGlobalMatrix.TryGetValue(entry.Key, out StateMatrix? original)
                || HasChangedDeferredValues(entry.Value, original));
        }

        internal void AcceptChanges(Dictionary<WorkflowPhases, Dictionary<(int FromStateId, int ToStateId), int>> transitionSortOrders)
        {
            foreach ((WorkflowPhases phase, Dictionary<(int FromStateId, int ToStateId), int> sortOrders) in transitionSortOrders)
            {
                PhaseBindings[phase].TransitionSortOrders.Clear();
                foreach (((int fromStateId, int toStateId), int sortOrder) in sortOrders)
                {
                    PhaseBindings[phase].TransitionSortOrders[(fromStateId, toStateId)] = sortOrder;
                }
            }
            OriginalGlobalMatrix = CloneMatrices(GlobalMatrix);
        }

        private static Dictionary<WorkflowPhases, StateMatrix> CloneMatrices(Dictionary<WorkflowPhases, StateMatrix> source)
        {
            return source.ToDictionary(
                entry => entry.Key,
                entry => CloneMatrix(entry.Value));
        }

        private static StateMatrix CloneMatrix(StateMatrix source)
        {
            return new()
            {
                Matrix = source.Matrix.ToDictionary(entry => entry.Key, entry => entry.Value.ToList()),
                DerivedStates = new Dictionary<int, int>(source.DerivedStates),
                LowestInputState = source.LowestInputState,
                LowestStartedState = source.LowestStartedState,
                LowestEndState = source.LowestEndState,
                Active = source.Active,
                VisibilityMode = source.VisibilityMode,
                PromotionMode = source.PromotionMode,
                StateVisibilityGroupIds = source.StateVisibilityGroupIds.ToDictionary(entry => entry.Key, entry => entry.Value.ToList()),
                ExclusiveVisibilityGroupIds = [.. source.ExclusiveVisibilityGroupIds]
            };
        }

        private static bool HasChangedDeferredValues(StateMatrix current, StateMatrix original)
        {
            return current.Active != original.Active
                || current.VisibilityMode != original.VisibilityMode
                || current.PromotionMode != original.PromotionMode
                || current.LowestInputState != original.LowestInputState
                || current.LowestStartedState != original.LowestStartedState
                || current.LowestEndState != original.LowestEndState
                || !SparseDerivedStates(current).OrderBy(entry => entry.Key).SequenceEqual(
                    SparseDerivedStates(original).OrderBy(entry => entry.Key));
        }

        private static IEnumerable<KeyValuePair<int, int>> SparseDerivedStates(StateMatrix matrix) =>
            matrix.DerivedStates.Where(entry => entry.Key != entry.Value);
    }

    public class StateMatrixDict
    {
        public Dictionary<string, StateMatrix> Matrices { get; set; } = [];

        /// <summary>
        /// The matrices of all phases by task type, as loaded by the last initialization. Read only: they share their values
        /// with <see cref="Matrices"/>.
        /// </summary>
        public IReadOnlyDictionary<string, Dictionary<WorkflowPhases, StateMatrix>> PhaseMatrices { get; private set; } =
            new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>>();

        public async Task Init(WorkflowPhases phase, ApiConnection apiConnection)
        {
            await Init(phase, apiConnection, await apiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates));
        }

        /// <summary>
        /// Initializes all task-type matrices with an already loaded state list.
        /// </summary>
        public async Task Init(WorkflowPhases phase, ApiConnection apiConnection, List<WfState> preloadedStates)
        {
            Dictionary<string, StateMatrix> matrices = [];
            Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>> phaseMatrices = [];
            // one query for the configuration of all task types instead of one per task type
            StateMatrixConfigurationBatch configurationBatch = new();
            foreach (WfTaskType taskType in Enum.GetValues<WfTaskType>())
            {
                StateMatrix stateMatrix = new();
                matrices.Add(taskType.ToString(), stateMatrix);
                phaseMatrices.Add(taskType.ToString(), await stateMatrix.Init(phase, apiConnection, preloadedStates, taskType, configurationBatch));
            }
            Matrices = matrices;
            PhaseMatrices = phaseMatrices;
        }

        /// <summary>
        /// The highest state over all task types in which a request task is ready for the implementation, see
        /// <see cref="StateMatrix.ImplementationReadyState"/>; 0 without matrices.
        /// </summary>
        public int GetHighestImplementationReadyState()
        {
            return Matrices.Values.Select(matrix => matrix.ImplementationReadyState).DefaultIfEmpty(0).Max();
        }

        /// <summary>
        /// Whether the lowest input state of the implementation is below the state ready for the implementation in any
        /// task type, i.e. an active planning or verification ends later. Request tasks promoted to it would stay there.
        /// </summary>
        public bool HasImplementationInputStateBelowReadyState()
        {
            return Matrices.Values.Any(matrix => matrix.MinImplTasksNeeded < matrix.ImplementationReadyState);
        }
    }
}
