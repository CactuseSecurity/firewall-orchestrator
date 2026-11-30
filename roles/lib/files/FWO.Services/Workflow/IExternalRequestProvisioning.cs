using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Starts the provisioning of a ticket through external requests. Implemented by the middleware server, which
    /// processes the external requests; the state action "Create external requests" only runs there.
    /// </summary>
    public interface IExternalRequestProvisioning
    {
        /// <summary>
        /// Creates the external request for the next entry of the provisioning work list of a ticket, unless a request
        /// of the ticket is still being processed or waits for a person, or nothing is left to provision. Started by a
        /// button or by a state, it is the same: implementation tasks on Manual targets are left to a person, unless the
        /// button is set to write them as well.
        /// </summary>
        /// <param name="apiConnection">Api connection of the executing state action.</param>
        /// <param name="userConfig">Configuration of the executing state action.</param>
        /// <param name="ticketId">Ticket to provision.</param>
        /// <param name="scopeReqTaskId">Request task in the request task scope; null in the ticket scope.</param>
        /// <param name="writeManualTargets">True if a person pressed a button set to write manual targets as well
        /// (<see cref="CreateExtRequestsActionParams.WriteManualTargets"/>): implementation tasks on Manual targets in the
        /// scope are written and a wait for a person ends, see <see cref="ProvisioningRelease"/>.</param>
        /// <returns>false if the provisioning failed.</returns>
        Task<bool> StartProvisioning(ApiConnection apiConnection, UserConfig userConfig, long ticketId, long? scopeReqTaskId, bool writeManualTargets = false);

        /// <summary>
        /// Creates the external request writing a single implementation task to the firewall, unless a request of the
        /// ticket is still being processed, the task is finished or not written by FWO. Nothing follows the request, unless
        /// it was pressed as a button while the provisioning of the ticket waited for a person: the wait ends, and the
        /// provisioning continues after the write.
        /// </summary>
        /// <param name="apiConnection">Api connection of the executing state action.</param>
        /// <param name="userConfig">Configuration of the executing state action.</param>
        /// <param name="ticketId">Ticket of the implementation task.</param>
        /// <param name="implTaskId">Implementation task to write.</param>
        /// <param name="byButton">True if a person pressed the button of the task: it is written on a Manual target as
        /// well and ends a wait of the provisioning for a person.</param>
        /// <returns>false if the provisioning failed.</returns>
        Task<bool> ProvisionImplTask(ApiConnection apiConnection, UserConfig userConfig, long ticketId, long implTaskId, bool byButton = false);
    }
}
