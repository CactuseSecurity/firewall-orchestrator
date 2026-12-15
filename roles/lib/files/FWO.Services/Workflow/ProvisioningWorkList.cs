using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Logging;
using System.Collections.Frozen;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Way an entry of the provisioning work list is implemented.
    /// </summary>
    public enum ProvisioningWay
    {
        /// <summary>The whole request task is handed to the external ticket system of its management, e.g. Tufin SecureChange.</summary>
        ExternalTicketSystem,

        /// <summary>The implementation task is written directly to the firewall.</summary>
        FirewallWrite,

        /// <summary>
        /// A person implements the task, e.g. on a target set to manual or for a rule FWO cannot write; the entries
        /// behind it wait until the task is finished. Without implementation task the whole request task is concerned.
        /// </summary>
        WaitForPerson
    }

    /// <summary>
    /// One entry of the provisioning work list: a request task handed to an external ticket system, or an
    /// implementation task written to the firewall.
    /// </summary>
    /// <param name="Way">How the entry is implemented.</param>
    /// <param name="ReqTask">Request task of the entry.</param>
    /// <param name="ImplTask">Implementation task written to the firewall or implemented by a person; null for an external
    /// ticket system and for a request task without implementation tasks implemented by a person.</param>
    /// <param name="ExternalTicketSystem">External ticket system the request task is handed to; null for a firewall write.</param>
    /// <param name="IsFinished">Whether the task has reached the end state of the implementation phase, e.g. implemented,
    /// set to done by hand or rejected; a finished entry is not provisioned again.</param>
    /// <param name="WaitsForPlanning">Whether the request task of a firewall write is still being planned. Such an entry is
    /// not written yet and holds back the entries behind it, until the request task reaches the end of the planning phase.</param>
    /// <param name="ReleasedByButton">Whether a firewall write on a Manual target is only written because a person released
    /// it by a button: the button of this implementation task, or one of its ticket or request task that writes manual
    /// targets.</param>
    /// <param name="Rule">For a new rule shared by several implementation tasks: whether this task writes it for all of
    /// them or is covered by the task writing it; null for an individual rule without a gateway restriction.</param>
    public sealed record ProvisioningWorkItem(ProvisioningWay Way, WfReqTask ReqTask, WfImplTask? ImplTask, ExternalTicketSystemKind? ExternalTicketSystem, bool IsFinished,
        bool WaitsForPlanning = false, bool ReleasedByButton = false, SharedRule? Rule = null);

    /// <summary>
    /// A new rule several implementation tasks of one request task would write to the same rulebase (Check Point: the
    /// same layer), e.g. for gateways sharing a policy: only the task with the lowest number writes it, installed on the
    /// gateways of all of them; the others are covered and take over its result.
    /// </summary>
    /// <param name="WriterTaskNumber">Number of the implementation task writing the rule.</param>
    /// <param name="InstallOnGatewayIds">Gateways of all tasks sharing the rule.</param>
    /// <param name="CoveredTaskNumbers">Numbers of the implementation tasks covered by the rule.</param>
    /// <param name="RestrictToGateways">Whether different pilot settings in the same rulebase require explicit targets,
    /// even for a writer covering only its own gateway.</param>
    public sealed record SharedRule(int WriterTaskNumber, IReadOnlyList<int> InstallOnGatewayIds, IReadOnlyList<int> CoveredTaskNumbers,
        bool RestrictToGateways = false);

    /// <summary>
    /// Release of a scope by a person pressing a button of the action "Create external requests" whose setting writes
    /// manual targets as well: the implementation tasks on targets set to Manual in the scope are written like those on
    /// Automatic targets, as the person decides instead of the settings. The release is remembered with the external
    /// requests it creates, so the provisioning keeps it when it continues after a finished request or a wait.
    /// </summary>
    /// <param name="ScopeTaskNumber">Number of the request task the button was pressed on, which includes its bundle;
    /// null for the whole ticket.</param>
    public sealed record ProvisioningRelease(int? ScopeTaskNumber);

    /// <summary>
    /// A request or implementation task nobody implements, as its implementation mode hands it to an external ticket
    /// system that does not take it over; reported with an alert.
    /// </summary>
    /// <param name="ReqTask">Request task concerned.</param>
    /// <param name="ImplTask">Implementation task concerned; null if the whole request task is concerned.</param>
    /// <param name="ManagementId">Management whose settings cause the gap.</param>
    /// <param name="Reason">Why the task is not provisioned.</param>
    public sealed record ProvisioningGap(WfReqTask ReqTask, WfImplTask? ImplTask, int ManagementId, string Reason);

    /// <summary>
    /// Effective device specific settings and states the provisioning work list is built from.
    /// </summary>
    public interface IProvisioningModeSource
    {
        /// <summary>Whether a management receives no new workflow requests.</summary>
        bool IsManagementIgnoredInWorkflows(int managementId);

        /// <summary>Implementation mode of a management for rules or for objects.</summary>
        ProvisioningImplementationMode GetImplementationMode(int managementId, bool isRuleTask);

        /// <summary>Implementation mode for rules of a gateway, for a new rule (access task) the mode for new rules.</summary>
        ProvisioningImplementationMode GetRuleImplementationMode(int gatewayId, bool isNewRule);

        /// <summary>Whether rules are written to the management of a gateway, see FirewallVendorProfile.WritesRules.</summary>
        bool WritesRules(int gatewayId);

        /// <summary>Whether a new rule for a gateway is only written with a calculated position, see FirewallVendorProfile.NewRulesNeedPosition.</summary>
        bool NewRulesNeedPosition(int gatewayId);

        /// <summary>Whether new rules of a gateway are provisioned disabled, see GlobalDeviceSpecificSettings.ProvisionNewRulesDisabled.</summary>
        bool ProvisionsNewRulesDisabled(int gatewayId);

        /// <summary>
        /// Gateways the existing rules of a rule_modify or rule_delete task take effect on according to the import; empty
        /// for other tasks or rules not found.
        /// </summary>
        IReadOnlyList<int> GetRuleEnforcingGateways(WfImplTask implTask);

        /// <summary>
        /// Why the rule of a new or modified rule task cannot be written automatically although its vendor writes rules,
        /// e.g. a modelling placeholder area whose objects cannot be assigned unambiguously; null if nothing prevents it.
        /// </summary>
        string? GetRuleNotWritableReason(WfImplTask implTask);

        /// <summary>
        /// Target management of an implementation task, see WfImplTaskTargetManagementResolver: the management of its
        /// gateway, without gateway the one of the task, else of the request task; null if it cannot be resolved
        /// consistently, e.g. for an unknown gateway or a stored management that differs from the one of the gateway.
        /// </summary>
        int? GetTargetManagement(WfReqTask reqTask, WfImplTask implTask);
        /// <summary>
        /// Whether a target management lies within the management of the request task and its hierarchy, see
        /// WfRequestManagementScope; always true for a request task without management, false if it cannot be decided.
        /// </summary>
        bool IsWithinRequestManagement(WfReqTask reqTask, int targetManagementId);

        /// <summary>External ticket system selected for a management; undefined if none is selected.</summary>
        ExternalTicketSystemKind GetExternalTicketSystem(int managementId);

        /// <summary>Lowest end state of the implementation phase for a task type.</summary>
        int GetImplementationEndState(string taskType);

        /// <summary>
        /// Whether a finished implementation task wrote a new rule shared with other tasks, see <see cref="SharedRule"/>:
        /// a done firewall write of it covered other tasks. False for a task finished by hand.
        /// </summary>
        bool WroteSharedRule(WfImplTask implTask);

        /// <summary>Lowest end state of the planning phase for a task type; null if the planning phase is not active.</summary>
        int? GetPlanningEndState(string taskType);
    }

    /// <summary>
    /// Ordered list of what a ticket provisions, built anew from the current tasks and settings each time, so it is
    /// never stored: a request task whose management hands it to an external ticket system as a whole, otherwise each
    /// implementation task whose target management is Automatic. Whatever a person implements instead (a manual target, a
    /// task FWO cannot write, a task without target, a request task without implementation tasks) is an entry the
    /// provisioning waits for, so nothing behind it overtakes it; only the implementation tasks of the same request task
    /// do not wait for it, as they come first. Tasks without firewall change (generic, new interface) are left out. The
    /// entries are ordered by request task number, then implementation task number; they
    /// are provisioned one after another, the next one is the first entry not finished. With an active planning phase an
    /// implementation task is only written once its request task is planned; a request task handed to an external ticket
    /// system is handed over in any state, as the external ticket system approves and plans it itself.
    /// The implementation mode of a rule task is the one of its gateway, for a rule to modify or delete the strictest one of
    /// all gateways the rule takes effect on; a rule is only written to a vendor that writes
    /// rules, a new rule only with its calculated position, and a rule with modelling placeholders only if they can be
    /// substituted, otherwise the task is reported.
    /// </summary>
    public sealed class ProvisioningWorkList
    {
        private const string kLogTitle = "Provisioning";

        /// <summary>Entries in the order of provisioning, finished ones included.</summary>
        public List<ProvisioningWorkItem> Items { get; } = [];

        /// <summary>
        /// Tasks to be reported with an alert: tasks nobody implements, and rules left to a person because they also take
        /// effect on a gateway set to manual.
        /// </summary>
        public List<ProvisioningGap> Gaps { get; } = [];

        /// <summary>The entry to provision next; null if every entry is finished.</summary>
        public ProvisioningWorkItem? Next => Items.FirstOrDefault(item => !item.IsFinished);

        /// <summary>
        /// Builds the work list of the given request tasks with their implementation tasks.
        /// </summary>
        /// <param name="reqTasks">Request tasks in the scope of the provisioning.</param>
        /// <param name="modes">Effective settings and states.</param>
        /// <param name="releasedImplTaskIds">Implementation tasks a person pressed the button of, which are written on a
        /// Manual target as well; null or empty without button.</param>
        public static ProvisioningWorkList Build(IEnumerable<WfReqTask> reqTasks, IProvisioningModeSource modes, IReadOnlySet<long>? releasedImplTaskIds = null)
        {
            ProvisioningWorkList workList = new() { releasedImplTaskIds = releasedImplTaskIds ?? kNoReleasedImplTasks };
            foreach (WfReqTask reqTask in reqTasks.OrderBy(task => task.TaskNumber))
            {
                workList.AddRequestTask(reqTask, modes);
            }
            workList.ShareNewRulesOfTheSameRulebase(modes);
            return workList;
        }

        /// <summary>
        /// Lets the new rules of the implementation tasks of a request task that are written to the same rulebase of the
        /// same management be written once, see <see cref="SharedRule"/>. Only tasks the work list writes take part; a
        /// task left to a person keeps its own rule. A finished task only takes part if it wrote the shared rule, so the
        /// others take over its result; one finished by hand drops out, and the open tasks share a rule of their own
        /// instead of each writing one. Only gateways whose new rules are provisioned disabled alike share a rule, as the
        /// rule is written with the settings of the writer's gateway.
        /// </summary>
        private void ShareNewRulesOfTheSameRulebase(IProvisioningModeSource modes)
        {
            var rulebases = Enumerable.Range(0, Items.Count)
                .Where(index => RulebaseKeyOf(Items[index]) != null)
                .GroupBy(index => (Items[index].ReqTask.Id, ManagementOf(Items[index], modes), RulebaseKeyOf(Items[index])));
            foreach (var rulebase in rulebases)
            {
                // Manual and finished tasks still limit the other rule's targets when provisioning resumes.
                List<IGrouping<bool, int>> groups = [.. rulebase.GroupBy(index =>
                    modes.ProvisionsNewRulesDisabled(Items[index].ImplTask!.DeviceId.GetValueOrDefault()))];
                foreach (IGrouping<bool, int> group in groups)
                {
                    AssignRule(group, modes, groups.Count > 1);
                }
            }
        }

        /// <summary>Assigns a writer and its target gateways to tasks with the same pilot setting.</summary>
        private void AssignRule(IEnumerable<int> group, IProvisioningModeSource modes, bool restrictToGateways)
        {
            List<int> indexes = [.. group
                .Where(index => Items[index].Way == ProvisioningWay.FirewallWrite)
                .Where(index => !Items[index].IsFinished || modes.WroteSharedRule(Items[index].ImplTask!))
                .OrderBy(index => Items[index].ImplTask!.TaskNumber)];
            if (indexes.Count == 0 || (indexes.Count == 1 && !restrictToGateways))
            {
                return;
            }
            int writerTaskNumber = Items[indexes[0]].ImplTask!.TaskNumber;
            List<int> gatewayIds = [.. indexes.Select(index => Items[index].ImplTask!.DeviceId).OfType<int>().Distinct()];
            List<int> coveredTaskNumbers = [.. indexes.Skip(1).Select(index => Items[index].ImplTask!.TaskNumber)];
            SharedRule sharedRule = new(writerTaskNumber, gatewayIds, coveredTaskNumbers, restrictToGateways);
            foreach (int index in indexes)
            {
                Items[index] = Items[index] with { Rule = sharedRule };
            }
        }

        /// <summary>The rulebase of a positioned new rule, including one left to a person.</summary>
        private static string? RulebaseKeyOf(ProvisioningWorkItem item)
        {
            if (item.ImplTask is not WfImplTask implTask
                || implTask.TaskType != nameof(WfTaskType.access) || implTask.DeviceId is not > 0)
            {
                return null;
            }
            string? rulebaseKey = implTask.RulePosition?.GetRulebaseKey();
            return string.IsNullOrWhiteSpace(rulebaseKey) ? null : rulebaseKey;
        }

        /// <summary>The target management of an entry: of its implementation task along the shared resolver, of its request task for an entry without implementation task; 0 if unknown.</summary>
        private static int ManagementOf(ProvisioningWorkItem item, IProvisioningModeSource modes) =>
            item.ImplTask == null ? item.ReqTask.ManagementId ?? 0 : modes.GetTargetManagement(item.ReqTask, item.ImplTask) ?? 0;

        private static readonly FrozenSet<long> kNoReleasedImplTasks = FrozenSet<long>.Empty;

        private IReadOnlySet<long> releasedImplTaskIds = kNoReleasedImplTasks;

        /// <summary>
        /// Adds the entries of a request task: as a whole for an external ticket system, else one per implementation task,
        /// those a person implements after the ones FWO writes. A request task without implementation tasks is waited for
        /// as a whole, as a person implements it.
        /// </summary>
        private void AddRequestTask(WfReqTask reqTask, IProvisioningModeSource modes)
        {
            bool isRuleTask = WfHandler.IsRuleTaskType(reqTask.TaskType);
            if (!isRuleTask && !WfObjectTaskHelper.IsManagementObjectTask(reqTask.TaskType))
            {
                Log.WriteDebug(kLogTitle, $"Request task {reqTask.Id} ({reqTask.TaskType}) has no target to provision.");
                return;
            }
            if (TryAddExternalTicketSystemEntry(reqTask, isRuleTask, modes))
            {
                return;
            }
            if (reqTask.ImplementationTasks.Count == 0)
            {
                if (reqTask.ManagementId is int managementId && modes.IsManagementIgnoredInWorkflows(managementId))
                {
                    Log.WriteDebug(kLogTitle, $"Request task {reqTask.Id} has no implementation tasks and its management is ignored in workflows.");
                    return;
                }
                Log.WriteDebug(kLogTitle, $"Request task {reqTask.Id} has no implementation tasks; it is implemented by a person.");
                AddWaitForPerson(reqTask, null, modes);
                return;
            }
            int firstIndex = Items.Count;
            foreach (WfImplTask implTask in reqTask.ImplementationTasks.OrderBy(task => task.TaskNumber))
            {
                AddImplTask(reqTask, implTask, isRuleTask, modes);
            }
            MoveWaitingEntriesBehindTheWrittenOnes(firstIndex);
        }

        /// <summary>
        /// Lets the implementation tasks of a request task a person implements follow those FWO writes, so these do not
        /// wait for the person; otherwise the order by number is kept.
        /// </summary>
        /// <param name="firstIndex">Index of the first entry of the request task.</param>
        private void MoveWaitingEntriesBehindTheWrittenOnes(int firstIndex)
        {
            List<ProvisioningWorkItem> entries = Items.GetRange(firstIndex, Items.Count - firstIndex);
            Items.RemoveRange(firstIndex, entries.Count);
            Items.AddRange(entries.Where(item => item.Way != ProvisioningWay.WaitForPerson));
            Items.AddRange(entries.Where(item => item.Way == ProvisioningWay.WaitForPerson));
        }

        /// <summary>
        /// Adds an entry a person implements: an implementation task, or the whole request task without one. It is
        /// finished once the task reaches the end state of the implementation phase, e.g. done or rejected.
        /// </summary>
        private void AddWaitForPerson(WfReqTask reqTask, WfImplTask? implTask, IProvisioningModeSource modes)
        {
            WfTaskBase task = implTask == null ? reqTask : implTask;
            bool isFinished = task.StateId >= modes.GetImplementationEndState(task.TaskType);
            Items.Add(new(ProvisioningWay.WaitForPerson, reqTask, implTask, null, isFinished));
        }

        /// <summary>
        /// Adds the request task as a whole if the implementation mode of its management is external ticket system.
        /// Without a selected system the task is reported and waited for, as nobody hands it over. Returns whether the
        /// request task is handled this way.
        /// </summary>
        private bool TryAddExternalTicketSystemEntry(WfReqTask reqTask, bool isRuleTask, IProvisioningModeSource modes)
        {
            if (reqTask.ManagementId is not int managementId || managementId <= 0
                || modes.IsManagementIgnoredInWorkflows(managementId)
                || modes.GetImplementationMode(managementId, isRuleTask) != ProvisioningImplementationMode.RerouteToExternalTicketSystem)
            {
                return false;
            }
            bool isFinished = reqTask.StateId >= modes.GetImplementationEndState(reqTask.TaskType);
            ExternalTicketSystemKind system = modes.GetExternalTicketSystem(managementId);
            if (system == ExternalTicketSystemKind.Undefined)
            {
                if (!isFinished)
                {
                    Gaps.Add(new(reqTask, null, managementId, NoExternalTicketSystemSelectedReason(managementId)));
                }
                AddWaitForPerson(reqTask, null, modes);
                return true;
            }
            Items.Add(new(ProvisioningWay.ExternalTicketSystem, reqTask, null, system, isFinished));
            return true;
        }

        /// <summary>
        /// Adds an implementation task along the implementation mode of its target; a task FWO does not write is waited
        /// for, a target set to external ticket system is reported as gap as well.
        /// </summary>
        private void AddImplTask(WfReqTask reqTask, WfImplTask implTask, bool isRuleTask, IProvisioningModeSource modes)
        {
            if (isRuleTask)
            {
                AddRuleImplTask(reqTask, implTask, modes);
                return;
            }
            // an object implementation task names its target itself; the management of its request task is no fallback
            if (implTask.ManagementId is not > 0 && implTask.DeviceId is not > 0)
            {
                Log.WriteDebug(kLogTitle, $"Implementation task {implTask.Id} of request task {reqTask.Id} has no target management; it is implemented by a person.");
                AddWaitForPerson(reqTask, implTask, modes);
                return;
            }
            if (!TryGetTargetManagement(reqTask, implTask, modes, out int managementId))
            {
                AddWaitForPerson(reqTask, implTask, modes);
                return;
            }
            bool isFinished = implTask.StateId >= modes.GetImplementationEndState(implTask.TaskType);
            switch (modes.GetImplementationMode(managementId, false))
            {
                case ProvisioningImplementationMode.Automatic:
                    Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, isFinished, IsBeingPlanned(reqTask, modes)));
                    break;
                case ProvisioningImplementationMode.Manual when releasedImplTaskIds.Contains(implTask.Id):
                    Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, isFinished, IsBeingPlanned(reqTask, modes), true));
                    break;
                case ProvisioningImplementationMode.RerouteToExternalTicketSystem:
                    if (!isFinished)
                    {
                        Gaps.Add(new(reqTask, implTask, managementId, ExternalTicketSystemReason(reqTask, false, $"target management {managementId}", modes)));
                    }
                    AddWaitForPerson(reqTask, implTask, modes);
                    break;
                default:
                    Log.WriteDebug(kLogTitle, $"Implementation task {implTask.Id} of request task {reqTask.Id} is implemented manually.");
                    AddWaitForPerson(reqTask, implTask, modes);
                    break;
            }
        }

        /// <summary>
        /// Adds a rule implementation task along the implementation mode for rules of its gateway. A task FWO does not
        /// write is waited for: on a manual or external gateway, when the rule cannot be written, and without gateway, as
        /// nothing tells where to write the rule.
        /// </summary>
        private void AddRuleImplTask(WfReqTask reqTask, WfImplTask implTask, IProvisioningModeSource modes)
        {
            if (implTask.DeviceId is not int gatewayId || gatewayId <= 0)
            {
                Log.WriteDebug(kLogTitle, $"Implementation task {implTask.Id} of request task {reqTask.Id} has no gateway to write the rule to; it is implemented by a person.");
                AddWaitForPerson(reqTask, implTask, modes);
                return;
            }
            if (!TryGetTargetManagement(reqTask, implTask, modes, out int managementId))
            {
                AddWaitForPerson(reqTask, implTask, modes);
                return;
            }
            bool isFinished = implTask.StateId >= modes.GetImplementationEndState(implTask.TaskType);
            RuleModeDecision decision = DecideByRuleMode(reqTask, implTask, gatewayId, modes);
            string? gapReason = decision.GapReason;
            if (decision.IsWritten && !isFinished)
            {
                gapReason = RuleNotWrittenReason(implTask, gatewayId, modes);
            }
            if (!isFinished && gapReason != null)
            {
                Gaps.Add(new(reqTask, implTask, managementId, gapReason));
            }
            if (!decision.IsWritten || gapReason != null)
            {
                AddWaitForPerson(reqTask, implTask, modes);
                return;
            }
            Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, isFinished, IsBeingPlanned(reqTask, modes), decision.Released));
        }

        /// <summary>What the implementation mode for rules lets FWO do with the rule of a task.</summary>
        /// <param name="IsWritten">Whether FWO writes the rule as far as the mode is concerned.</param>
        /// <param name="Released">Whether it is written on a manual gateway as a person released it by a button.</param>
        /// <param name="GapReason">Why the rule is not written, if this is to be reported; null for a rule written, or
        /// simply implemented manually on its own manual gateway.</param>
        private readonly record struct RuleModeDecision(bool IsWritten, bool Released, string? GapReason);

        /// <summary>
        /// Decides along the strictest implementation mode for rules of the gateways of a task: external ticket system
        /// and manual (unless a person pressed the button of the task) let a person implement it; a reason is reported for external ticket
        /// system and for a manual gateway other than the one of the task.
        /// </summary>
        private RuleModeDecision DecideByRuleMode(WfReqTask reqTask, WfImplTask implTask, int gatewayId, IProvisioningModeSource modes)
        {
            (ProvisioningImplementationMode mode, int decidingGatewayId) = StrictestRuleMode(gatewayId, implTask, modes);
            if (mode == ProvisioningImplementationMode.RerouteToExternalTicketSystem)
            {
                return new(false, false, ExternalTicketSystemReason(reqTask, true, $"gateway {decidingGatewayId}", modes));
            }
            bool released = mode == ProvisioningImplementationMode.Manual && releasedImplTaskIds.Contains(implTask.Id);
            if (mode == ProvisioningImplementationMode.Automatic || released)
            {
                return new(true, released, null);
            }
            if (decidingGatewayId != gatewayId)
            {
                return new(false, false, $"the rule also takes effect on gateway {decidingGatewayId}, which is set to manual, " +
                    "so it is not written automatically; write it by the button of the implementation task or implement it manually.");
            }
            Log.WriteDebug(kLogTitle, $"Implementation task {implTask.Id} of request task {reqTask.Id} is implemented manually.");
            return new(false, false, null);
        }

        /// <summary>
        /// The implementation mode for rules that applies to a task, with the gateway it comes from: the mode of its
        /// gateway, and for an existing rule the strictest mode of all gateways the rule takes effect on, as changing the
        /// rule changes it on all of them. External ticket system is the strictest, then manual, then automatic; on equal
        /// modes the gateway of the task decides.
        /// </summary>
        private static (ProvisioningImplementationMode Mode, int GatewayId) StrictestRuleMode(int gatewayId, WfImplTask implTask,
            IProvisioningModeSource modes)
        {
            List<int> gatewayIds = [gatewayId, .. modes.GetRuleEnforcingGateways(implTask).Where(id => id != gatewayId).Distinct()];
            bool isNewRule = WfHandler.IsNewRuleTaskType(implTask.TaskType);
            return gatewayIds
                .Select(id => (Mode: modes.GetRuleImplementationMode(id, isNewRule), GatewayId: id))
                .MaxBy(entry => Strictness(entry.Mode));
        }

        /// <summary>Order of the implementation modes for rules from automatic (least strict) to external ticket system (strictest).</summary>
        private static int Strictness(ProvisioningImplementationMode mode) => mode switch
        {
            ProvisioningImplementationMode.Automatic => 0,
            ProvisioningImplementationMode.RerouteToExternalTicketSystem => 2,
            _ => 1
        };

        /// <summary>
        /// Why a rule cannot be written: the vendor writes no rules, a new rule has no calculated position, or the rule
        /// cannot be written automatically, e.g. for modelling placeholders; null if it can.
        /// </summary>
        private static string? RuleNotWrittenReason(WfImplTask implTask, int gatewayId, IProvisioningModeSource modes)
        {
            if (!modes.WritesRules(gatewayId))
            {
                return $"rules are not written to the vendor of gateway {gatewayId} yet.";
            }
            if (implTask.TaskType == nameof(WfTaskType.access) && implTask.RulePosition == null && modes.NewRulesNeedPosition(gatewayId))
            {
                return $"no rule position was calculated for gateway {gatewayId}, so the new rule is not written.";
            }
            return modes.GetRuleNotWritableReason(implTask);
        }

        /// <summary>
        /// Resolves the target management of an implementation task. A task with a gateway whose management cannot be
        /// resolved consistently is reported unless it is finished, as writing it would guess the target; a task without
        /// any management is left out. A task whose target lies outside the management of its request task is reported
        /// unless it is finished and never written, as the request task orders the change on another management.
        /// </summary>
        private bool TryGetTargetManagement(WfReqTask reqTask, WfImplTask implTask, IProvisioningModeSource modes, out int managementId)
        {
            if (modes.GetTargetManagement(reqTask, implTask) is int resolvedManagementId)
            {
                managementId = resolvedManagementId;
                if (modes.IsWithinRequestManagement(reqTask, resolvedManagementId))
                {
                    return true;
                }
                if (implTask.StateId < modes.GetImplementationEndState(implTask.TaskType))
                {
                    Gaps.Add(new(reqTask, implTask, resolvedManagementId,
                        WfHandler.OutsideRequestManagementReason(reqTask, implTask, resolvedManagementId) + " Correct the implementation task."));
                }
                return false;
            }
            managementId = implTask.ManagementId ?? reqTask.ManagementId ?? 0;
            if (implTask.DeviceId is not > 0)
            {
                Log.WriteDebug(kLogTitle, $"Implementation task {implTask.Id} of request task {reqTask.Id} has no target management to provision.");
            }
            else if (implTask.StateId < modes.GetImplementationEndState(implTask.TaskType))
            {
                Gaps.Add(new(reqTask, implTask, managementId, InconsistentTargetReason(implTask)));
            }
            return false;
        }

        /// <summary>The reason of a gap for an implementation task whose management cannot be resolved consistently with its gateway.</summary>
        private static string InconsistentTargetReason(WfImplTask implTask)
        {
            return implTask.ManagementId == null
                ? $"its gateway {implTask.DeviceId} is not known or has no management."
                : $"its management {implTask.ManagementId} does not match the management of its gateway {implTask.DeviceId}, " +
                    "or the gateway is not known; correct the implementation task.";
        }

        /// <summary>Whether the request task is still in an active planning phase, so its implementation tasks are not written yet.</summary>
        private static bool IsBeingPlanned(WfReqTask reqTask, IProvisioningModeSource modes)
        {
            int? planningEndState = modes.GetPlanningEndState(reqTask.TaskType);
            return planningEndState != null && reqTask.StateId < planningEndState;
        }

        /// <summary>
        /// The reason of a gap for an implementation task on a target set to external ticket system. If the management of
        /// the request task is set to external ticket system but ignored in workflows, the request task is not handed over
        /// as a whole, so that is named as the reason.
        /// </summary>
        /// <param name="reqTask">Request task of the implementation task.</param>
        /// <param name="isRuleTask">Whether the request task is a rule task.</param>
        /// <param name="target">The target set to external ticket system, e.g. "gateway 3".</param>
        /// <param name="modes">Settings the work list is built from.</param>
        private static string ExternalTicketSystemReason(WfReqTask reqTask, bool isRuleTask, string target, IProvisioningModeSource modes)
        {
            if (reqTask.ManagementId is int managementId && modes.IsManagementIgnoredInWorkflows(managementId)
                && modes.GetImplementationMode(managementId, isRuleTask) == ProvisioningImplementationMode.RerouteToExternalTicketSystem)
            {
                return $"management {managementId} of the request task is ignored in workflows, so the request task is not handed over " +
                    "to its external ticket system and the implementation task is implemented by a person.";
            }
            return $"{target} is set to external ticket system, but the implementation task can only be written to the firewall or implemented manually.";
        }

        /// <summary>The reason of a gap for a management set to external ticket system without a selected system.</summary>
        private static string NoExternalTicketSystemSelectedReason(int managementId)
        {
            return $"management {managementId} is set to external ticket system, but no external ticket system is selected for it.";
        }
    }
}
