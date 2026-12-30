using FWO.Basics;
using FWO.Data.Workflow;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Icon (css classes) displayed next to the name of a workflow state.
    /// </summary>
    public sealed record WorkflowStateIcon(string IconClass, string ColorClass)
    {
        /// <summary>
        /// All css classes of the icon element.
        /// </summary>
        public string CssClass => $"{IconClass} {ColorClass}";
    }

    /// <summary>
    /// Icons of the icon types of workflow states. Which type a state has is found by <see cref="FWO.Services.Workflow.WfStateIconResolver"/>.
    /// </summary>
    public static class WorkflowStateIcons
    {
        private const string kWaitingIcon = "bi bi-hourglass-split";
        private const string kInProgressIcon = "bi bi-play-circle-fill";
        private const string kPhaseDoneIcon = "bi bi-check-circle";
        private const string kReworkIcon = Icons.Undo;
        private const string kTroubleIcon = Icons.Warning;
        private const string kRejectedIcon = "bi bi-x-circle-fill";
        private const string kDiscardedIcon = Icons.Delete;
        private const string kTextSecondary = "text-secondary";
        private const string kTextPrimary = "text-primary";
        private const string kTextSuccess = "text-success";
        private const string kTextWarning = "text-warning";
        private const string kTextDanger = "text-danger";

        private static readonly WorkflowStateIcon kDraft = new(Icons.Edit, kTextSecondary);
        private static readonly WorkflowStateIcon kWaiting = new(kWaitingIcon, kTextSecondary);
        private static readonly WorkflowStateIcon kInProgress = new(kInProgressIcon, kTextPrimary);
        private static readonly WorkflowStateIcon kPhaseDone = new(kPhaseDoneIcon, kTextSuccess);
        private static readonly WorkflowStateIcon kRework = new(kReworkIcon, kTextWarning);
        private static readonly WorkflowStateIcon kTrouble = new(kTroubleIcon, kTextWarning);
        private static readonly WorkflowStateIcon kRejected = new(kRejectedIcon, kTextDanger);
        private static readonly WorkflowStateIcon kDone = new(Icons.Check, kTextSuccess);
        private static readonly WorkflowStateIcon kDiscarded = new(kDiscardedIcon, kTextSecondary);

        /// <summary>
        /// Returns the icon of an icon type, or null for <see cref="WfStateIconType.Automatic"/>, i.e. if no icon could be derived.
        /// </summary>
        public static WorkflowStateIcon? Get(WfStateIconType iconType)
        {
            return iconType switch
            {
                WfStateIconType.Draft => kDraft,
                WfStateIconType.Waiting => kWaiting,
                WfStateIconType.InProgress => kInProgress,
                WfStateIconType.PhaseDone => kPhaseDone,
                WfStateIconType.Rework => kRework,
                WfStateIconType.Trouble => kTrouble,
                WfStateIconType.Done => kDone,
                WfStateIconType.Rejected => kRejected,
                WfStateIconType.Discarded => kDiscarded,
                _ => null
            };
        }
    }
}
