using FWO.Data.Workflow;

namespace FWO.Services.Workflow;

public partial class WfHandler
{
    /// <summary>
    /// Refreshes every stale ticket-local request snapshot of a ticket.
    /// </summary>
    /// <param name="ticket">Complete ticket whose request snapshots are refreshed.</param>
    public async Task RefreshRequestSnapshots(WfTicket ticket)
    {
        SetTicketEnv(ticket);
        if (dbAcc != null)
        {
            await dbAcc.RefreshTicketRequestSnapshots(ActTicket);
        }
    }
}
