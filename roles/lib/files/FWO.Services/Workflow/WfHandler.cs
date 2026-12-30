using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Client;
using System.Security.Authentication;
using System.Text.Json;

namespace FWO.Services.Workflow
{
    public enum ObjAction
    {
        display,
        edit,
        add,
        approve,
        plan,
        implement,
        review,
        displayAssign,
        displayApprovals,
        displayApprove,
        displayPromote,
        displayDelete,
        displaySaveTicket,
        displayComment,
        displayCleanup,
        displayPathAnalysis
    }

    public partial class WfHandler
    {
        public List<WfTicket> TicketList { get; set; } = [];
        public WfTicket ActTicket { get; set; } = new();
        public WfReqTask ActReqTask { get; set; } = new();
        public WfImplTask ActImplTask { get; set; } = new();
        public WfApproval ActApproval { get; set; } = new();

        public WorkflowPhases Phase = WorkflowPhases.request;
        public List<Device> Devices = [];

        /// <summary>
        /// Managements visible to the user, used to show the target management of implementation tasks. Only loaded
        /// in the ui, as the middleware server does not display implementation tasks.
        /// </summary>
        public List<Management> Managements = [];
        public List<FwoOwner> AllOwners { get; set; } = [];
        public List<WfPriority> PrioList = [];
        public List<WfImplTask> AllTicketImplTasks = [];
        public List<WfImplTask> AllVisibleImplTasks = [];
        public StateMatrix ActStateMatrix = new();
        public StateMatrix MasterStateMatrix = new();
        public ActionHandler? ActionHandler;
        public bool ReadOnlyMode = false;
        public bool ApproveReqTaskMode = false;
        public bool DisplayApproveMode = false;
        public bool DisplayPromoteReqTaskMode = false;
        public bool DisplayPromoteImplTaskMode = false;

        /// <summary>
        /// Database id of the authenticated user this handler acts for, null when it acts for automation.
        /// Handed to the change history writer so entries made outside the UI stay resolvable to a user record.
        /// </summary>
        public int? ChangerId { get; set; }

        public bool InitDone = false;

        /// <summary>The workflow states, loaded by the initialization.</summary>
        public List<WfState> States { get; private set; } = [];

        private bool ticketListAllStates = false;
        private bool ticketListFullTickets = false;
        /// <summary>Counts the ticket list loads, so that a load overtaken by a later one does not overwrite its result.</summary>
        private int ticketListLoadCount = 0;
        private Action<Exception?, string, string, bool> DisplayMessageInUi { get; set; } = DefaultInit.DoNothing;
        public UserConfig userConfig;
        public System.Security.Claims.ClaimsPrincipal? AuthUser;

        /// <summary>
        /// True when the workflow engine acts on its own behalf - background jobs and the external request
        /// chain - instead of on behalf of a signed-in user. Visibility groups restrict what a user is shown,
        /// so they must not narrow what the engine itself loads, promotes and derives ticket states from.
        /// Stays false wherever a user reads or edits workflow data, the UI and the workflow REST controller's
        /// ticket endpoints included, where visibility is an authorization boundary rather than a display rule.
        /// The only user-triggered exception is the middleware's workflow action endpoint: it authorizes the caller
        /// on the object that triggered the request first, and the configured actions then work on the whole ticket,
        /// so a request task hidden from the caller still gets its implementation tasks and external requests.
        /// </summary>
        public bool SystemContext { get; init; }
        private readonly ApiConnection? apiConnection;
        public readonly MiddlewareClient? MiddlewareClient;
        public readonly IRequestedRulePolicyChecker? RequestedRulePolicyChecker;
        public readonly IWorkflowRecipientResolver? WorkflowRecipientResolver = null;
        private readonly StateMatrixDict stateMatrixDict = new();
        private WfDbAccess? dbAcc;

        private ObjAction contOption = ObjAction.display;
        private bool InitOngoing = false;
        private readonly bool usedInMwServer = false;
        private readonly List<UserGroup>? UserGroups = null;
        private bool ReloadTasks = false;


        public WfHandler()
        {
            userConfig = new();
        }

        /// <summary>
        /// constructor for use in UI
        /// </summary>
        public WfHandler(Action<Exception?, string, string, bool> displayMessageInUi, UserConfig userConfig,
            System.Security.Claims.ClaimsPrincipal authUser, ApiConnection apiConnection, MiddlewareClient middlewareClient, WorkflowPhases phase,
            IRequestedRulePolicyChecker? requestedRulePolicyChecker = null)
        {
            DisplayMessageInUi = displayMessageInUi;
            this.userConfig = userConfig;
            this.apiConnection = apiConnection;
            Phase = phase;
            MiddlewareClient = middlewareClient;
            RequestedRulePolicyChecker = requestedRulePolicyChecker;
            AuthUser = authUser;
        }

        /// <summary>
        /// constructor for use in middleware server
        /// </summary>
        public WfHandler(UserConfig userConfig, ApiConnection apiConnection, WorkflowPhases phase, List<UserGroup>? userGroups,
            IRequestedRulePolicyChecker? requestedRulePolicyChecker = null, Action<Exception?, string, string, bool>? displayMessage = null,
            IWorkflowRecipientResolver? workflowRecipientResolver = null)
        {
            DisplayMessageInUi = displayMessage ?? LogMessage;
            this.userConfig = userConfig;
            this.apiConnection = apiConnection;
            Phase = phase;
            UserGroups = userGroups;
            RequestedRulePolicyChecker = requestedRulePolicyChecker;
            WorkflowRecipientResolver = workflowRecipientResolver;
            usedInMwServer = true;
        }

        public async Task<bool> Init(bool fetchData = false, List<int>? ownerIds = null, bool allStates = false, bool fullTickets = false)
        {
            try
            {
                if (!InitOngoing && apiConnection != null)
                {
                    Log.WriteDebug("Init start:  ", $"{DateTime.Now:hh:mm:ss,fff}");
                    InitOngoing = true;
                    await RunWithWorkflowRole(apiConnection, async () => await LoadInitialData(apiConnection, fetchData, ownerIds, allStates, fullTickets));
                    Log.WriteDebug("Init stop:   ", $"{DateTime.Now:hh:mm:ss,fff}");
                    InitDone = true;
                    return true;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("init_environment"), "", true);
            }
            finally
            {
                InitOngoing = false;
            }
            return false;
        }

        public async Task<bool> InitForActionExecution()
        {
            try
            {
                if (!InitOngoing && apiConnection != null)
                {
                    Log.WriteDebug("Init action start:  ", $"{DateTime.Now:hh:mm:ss,fff}");
                    InitOngoing = true;
                    if (usedInMwServer)
                    {
                        await apiConnection.RunWithRole(Roles.MiddlewareServer, async () =>
                        {
                            List<WfState> states = await apiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates);
                            States = states;
                            ActionHandler = new(apiConnection, this, UserGroups, usedInMwServer, RequestedRulePolicyChecker, WorkflowRecipientResolver);
                            await ActionHandler.Init(states);
                            dbAcc = new WfDbAccess(DisplayMessageInUi, userConfig, apiConnection, ActionHandler, true, Phase, false) { ChangerId = ChangerId };
                            await stateMatrixDict.Init(Phase, apiConnection, states);
                            MasterStateMatrix = stateMatrixDict.Matrices[WfTaskType.master.ToString()];
                            await EnsureDevicesLoaded();
                            await LoadIgnoredInWorkflows(apiConnection);
                        });
                    }
                    else
                    {
                        return await Init();
                    }
                    Log.WriteDebug("Init action stop:   ", $"{DateTime.Now:hh:mm:ss,fff}");
                    InitDone = true;
                    return true;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("init_environment"), "", true);
            }
            finally
            {
                InitOngoing = false;
            }
            return false;
        }

        /// <summary>
        /// Loads only the workflow states and the state matrices of the phase, without action handler and ticket access:
        /// enough to decide with <see cref="RestrictToVisibleParts"/> what the user may see of an already loaded ticket.
        /// </summary>
        /// <returns>True if the state matrices could be loaded.</returns>
        public async Task<bool> InitStateMatrices()
        {
            if (apiConnection == null)
            {
                return false;
            }
            try
            {
                if (usedInMwServer)
                {
                    await apiConnection.RunWithRole(Roles.MiddlewareServer, async () => await LoadStateMatrices(apiConnection));
                }
                else
                {
                    await LoadStateMatrices(apiConnection);
                }
                return true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("init_environment"), "", true);
            }
            return false;
        }

        private async Task LoadStateMatrices(ApiConnection activeApiConnection)
        {
            List<WfState> states = await activeApiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates);
            await stateMatrixDict.Init(Phase, activeApiConnection, states);
            MasterStateMatrix = stateMatrixDict.Matrices[WfTaskType.master.ToString()];
        }

        /// <summary>
        /// Loads the ticket list with the owners and options of the last <see cref="Init"/>. Pages initialize without the
        /// tickets and load them with this afterwards, so that they are displayed before the ticket list arrives. Tickets
        /// opened or added in the meantime are kept, see <see cref="KeepTicketsInUse"/>.
        /// </summary>
        /// <returns>True if the ticket list was loaded, false if it failed or a reload overtook it.</returns>
        public async Task<bool> LoadTicketList()
        {
            if (!InitDone || InitOngoing || apiConnection == null)
            {
                return false;
            }
            try
            {
                int loadCount = ++ticketListLoadCount;
                // a copy, as tickets added while loading go into the list itself (see AddTicket)
                List<WfTicket> ticketsBeforeLoad = [.. TicketList];
                List<WfTicket> tickets = [];
                await RunWithWorkflowRole(apiConnection, async () => tickets = await FetchTicketList(ticketListAllStates, ticketListFullTickets));
                if (loadCount != ticketListLoadCount)
                {
                    return false;
                }
                TicketList = KeepTicketsInUse(tickets,
                    [.. TicketList.Where(ticket => !ticketsBeforeLoad.Any(ticketBefore => ReferenceEquals(ticketBefore, ticket)))]);
                return true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
                return false;
            }
        }

        /// <summary>
        /// Puts the tickets the user worked with while the list was loading into the loaded list: the active ticket, e.g. of
        /// a direct ticket link, replaces its loaded copy, as a reload of a single ticket does, and tickets added to the list
        /// in the meantime stay in it.
        /// </summary>
        /// <param name="loadedTickets">The loaded ticket list.</param>
        /// <param name="addedTickets">The tickets added to the list while it was loading.</param>
        private List<WfTicket> KeepTicketsInUse(List<WfTicket> loadedTickets, List<WfTicket> addedTickets)
        {
            int activeIndex = loadedTickets.FindIndex(ticket => ticket.Id == ActTicket.Id);
            if (ActTicket.Id > 0 && activeIndex >= 0)
            {
                loadedTickets[activeIndex] = ActTicket;
            }
            foreach (WfTicket addedTicket in addedTickets)
            {
                int index = loadedTickets.FindIndex(ticket => ticket.Id == addedTicket.Id);
                if (index >= 0)
                {
                    loadedTickets[index] = addedTicket;
                }
                else
                {
                    loadedTickets.Add(addedTicket);
                }
            }
            return loadedTickets;
        }

        /// <summary>
        /// Runs a database access with the middleware server role in the middleware, otherwise with the best workflow role of the user.
        /// </summary>
        private async Task RunWithWorkflowRole(ApiConnection activeApiConnection, Func<Task> action)
        {
            if (usedInMwServer)
            {
                await activeApiConnection.RunWithRole(Roles.MiddlewareServer, action);
            }
            else if (AuthUser != null)
            {
                await activeApiConnection.RunWithBestRole(AuthUser, [Roles.Admin, Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer, Roles.Modeller, Roles.Auditor],
                    action);
            }
            else
            {
                throw new AuthenticationException("No AuthUser set");
            }
        }

        private async Task FetchAndSetTicketList()
        {
            int loadCount = ++ticketListLoadCount;
            List<WfTicket> tickets = await FetchTicketList(ticketListAllStates, ticketListFullTickets);
            if (loadCount == ticketListLoadCount)
            {
                TicketList = tickets;
            }
        }

        private async Task LoadInitialData(ApiConnection activeApiConnection, bool fetchData, List<int>? ownerIds, bool allStates, bool fullTickets)
        {
            List<WfState> states = await activeApiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates);
            States = states;
            ActionHandler = new(activeApiConnection, this, UserGroups, usedInMwServer, RequestedRulePolicyChecker, WorkflowRecipientResolver);
            await ActionHandler.Init(states);
            // Init() also runs this path in the middleware server, so the UI context has to follow
            // usedInMwServer: automated changes must never be classified as audit proof critical.
            dbAcc = new WfDbAccess(DisplayMessageInUi, userConfig, activeApiConnection, ActionHandler,
                AuthUser == null || userConfig.CanUseAnyRole(Roles.Admin, Roles.Auditor), Phase, !usedInMwServer)
            { ChangerId = ChangerId };
            Devices = await activeApiConnection.SendQueryAsync<List<Device>>(DeviceQueries.getDeviceDetails);
            if (!usedInMwServer)
            {
                await LoadVisibleManagements(activeApiConnection);
            }
            await LoadIgnoredInWorkflows(activeApiConnection);
            AllOwners = await activeApiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwners);
            await stateMatrixDict.Init(Phase, activeApiConnection, states);
            MasterStateMatrix = stateMatrixDict.Matrices[WfTaskType.master.ToString()];
            await LoadOwnerScope(activeApiConnection, ownerIds);
            ticketListAllStates = allStates;
            ticketListFullTickets = fullTickets;
            if (fetchData)
            {
                await FetchAndSetTicketList();
            }
            ReloadTasks = !fullTickets;
            PrioList = System.Text.Json.JsonSerializer.Deserialize<List<WfPriority>>(userConfig.ReqPriorities) ?? throw new JsonException("Config data could not be parsed.");
        }

        /// <summary>
        /// Loads the managements visible to the user. They are only displayed, so a failure must not stop the
        /// workflow initialization; the implementation task views then show their management as not visible.
        /// </summary>
        private async Task LoadVisibleManagements(ApiConnection activeApiConnection)
        {
            try
            {
                Managements = await activeApiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementHierarchy) ?? [];
            }
            catch (Exception exception)
            {
                Managements = [];
                Log.WriteError("Workflow", "Could not load the managements visible to the user.", exception);
            }
        }

        public StateMatrix StateMatrix(string taskType)
        {
            try
            {
                return stateMatrixDict.Matrices[taskType];
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("state_matrix"), "", true);
                return new();
            }
        }

        /// <summary>
        /// Returns whether the ticket-level promotion control is available in the current phase.
        /// The request phase is always promoted from the ticket.
        /// </summary>
        public bool CanPromoteTicketInCurrentPhase()
        {
            return Phase == WorkflowPhases.request
                || MasterStateMatrix.PromotionMode is PromotionMode.Ticket or PromotionMode.Both;
        }

        /// <summary>
        /// Returns whether task-level promotion controls are available in the current phase.
        /// The request phase is always promoted from the ticket.
        /// </summary>
        public bool CanPromoteTaskInCurrentPhase()
        {
            return Phase != WorkflowPhases.request
                && MasterStateMatrix.PromotionMode is PromotionMode.Task or PromotionMode.Both;
        }

        /// <summary>
        /// Determines whether a request task is within the actionable state range of its current phase.
        /// </summary>
        /// <param name="reqTask">The request task to evaluate.</param>
        /// <returns><c>true</c> when the task has reached the phase input state and has not reached the phase end state; otherwise, <c>false</c>.</returns>
        public bool CanActOnReqTaskInCurrentPhase(WfReqTask reqTask)
        {
            StateMatrix taskStateMatrix = StateMatrix(reqTask.TaskType);
            return reqTask.StateId >= taskStateMatrix.LowestInputState
                && reqTask.StateId < taskStateMatrix.LowestEndState;
        }

        /// <summary>
        /// Determines whether a request task may still be deleted in the current phase: it lies within the actionable
        /// state range of the phase and has no implementation tasks, which a deletion would remove together with it.
        /// </summary>
        /// <param name="reqTask">The request task to evaluate.</param>
        /// <returns><c>true</c> when the task can be acted on in the current phase and has no implementation tasks; otherwise, <c>false</c>.</returns>
        public bool CanDeleteReqTaskInCurrentPhase(WfReqTask reqTask)
        {
            return CanActOnReqTaskInCurrentPhase(reqTask) && reqTask.ImplementationTasks.Count == 0;
        }

        /// <summary>
        /// Determines whether an implementation task is within the actionable state range of its current phase. An open
        /// task the provisioning writes itself is read-only in the implementation phase of the UI, see
        /// <see cref="IsReadOnlyAsImplementedAutomatically"/>.
        /// </summary>
        /// <param name="implTask">The implementation task to evaluate.</param>
        /// <returns><c>true</c> when the task has reached the phase input state and has not reached the phase end state; otherwise, <c>false</c>.</returns>
        public bool CanActOnImplTaskInCurrentPhase(WfImplTask implTask)
        {
            StateMatrix taskStateMatrix = StateMatrix(implTask.TaskType);
            return implTask.StateId >= taskStateMatrix.LowestInputState
                && implTask.StateId < taskStateMatrix.LowestEndState
                && !IsReadOnlyAsImplementedAutomatically(implTask);
        }

        public HashSet<int> GetWorkflowExclusiveVisibilityGroupIds()
        {
            HashSet<int> exclusiveVisibilityGroupIds = stateMatrixDict.Matrices.Values
                .SelectMany(matrix => matrix.ExclusiveVisibilityGroupIds)
                .ToHashSet();
            exclusiveVisibilityGroupIds.UnionWith(MasterStateMatrix.ExclusiveVisibilityGroupIds);
            return exclusiveVisibilityGroupIds;
        }

        public void SetContinueEnv(ObjAction action)
        {
            contOption = action;
        }

        public async Task<bool> CheckRuleUid(int? deviceId, string? ruleUid)
        {
            if (dbAcc != null)
            {
                return await dbAcc.FindRuleUid(deviceId, ruleUid);
            }
            return false;
        }

        private static void LogMessage(Exception? exception = null, string title = "", string message = "", bool ErrorFlag = false)
        {
            if (exception == null)
            {
                if (ErrorFlag)
                {
                    Log.WriteWarning(title, message);
                }
                else
                {
                    Log.WriteInfo(title, message);
                }
            }
            else
            {
                Log.WriteError(title, message, exception);
            }
        }

        /// <summary>
        /// Displays a workflow message through the configured UI callback or middleware logger.
        /// </summary>
        public void DisplayMessage(Exception? exception = null, string title = "", string message = "", bool errorFlag = false)
        {
            DisplayMessageInUi(exception, title, message, errorFlag);
        }
    }
}
