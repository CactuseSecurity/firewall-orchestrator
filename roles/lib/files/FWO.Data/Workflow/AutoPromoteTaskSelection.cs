namespace FWO.Data.Workflow
{
    /// <summary>
    /// Tasks an auto-forward on a ticket or request task moves into its target state.
    /// </summary>
    public enum AutoPromoteTaskSelection
    {
        /// <summary>
        /// All request tasks of the scope follow the target state, as far as the acting user can see them.
        /// </summary>
        All = 0,

        /// <summary>
        /// Only the tasks a person implements: implementation tasks FWO neither writes to a firewall nor hands to an
        /// external ticket system (e.g. on a target set to manual), and request tasks without implementation tasks. The
        /// tasks provisioned automatically are left to the provisioning; request tasks and ticket follow their tasks.
        /// </summary>
        Manual = 1
    }
}
