using FWO.Data;
using FWO.Logging;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Checking of the requests the provisioning of a ticket waits with for a person, see
    /// <see cref="ExternalRequest.WaitForPersonType"/>.
    /// </summary>
    public partial class ExternalRequestSender
    {
        private const string kWaitForPersonLogTitle = "Wait For Person";

        /// <summary>
        /// Checks in every cycle whether the provisioning still waits, see
        /// <see cref="ExternalRequestHandler.CheckWaitForPersonRequest"/>. While it waits the request is in progress and
        /// only stored when its description changes. When the wait is over the request is finished and taken over into
        /// the ticket: the provisioning continues, or a rejection rejects the tasks behind it; a request whose awaited task
        /// no longer exists is discarded and the provisioning continues.
        /// </summary>
        private async Task HandleWaitForPersonRequest(ExternalRequest request)
        {
            using ExternalRequestHandler extReqHandler = HandlerFactory?.Invoke() ?? new(userConfig, apiConnection);
            WaitForPersonCheck check = await extReqHandler.CheckWaitForPersonRequest(request);
            if (check.State == ExtStates.ExtReqInProgress)
            {
                if (request.ExtRequestState != ExtStates.ExtReqInProgress.ToString() || request.LastProcessingResponse != check.Message)
                {
                    request.ExtRequestState = ExtStates.ExtReqInProgress.ToString();
                    request.LastMessage = check.Message;
                    await UpdateRequestProcess(request);
                }
                return;
            }
            Log.WriteInfo(kWaitForPersonLogTitle, $"{RequestInfo(request)}: {check.Message}");
            request.ExtRequestState = check.State.ToString();
            request.LastMessage = check.Message;
            await UpdateRequestProcess(request);
            if (check.State == ExtStates.ExtReqDiscarded)
            {
                await extReqHandler.PatchState(request);
                await extReqHandler.StartProvisioning(request.TicketId, null, request);
                return;
            }
            await FollowUp(request, extReqHandler);
        }
    }
}
