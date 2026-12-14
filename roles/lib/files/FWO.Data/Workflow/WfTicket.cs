using System.Text.Json.Serialization;
using FWO.Basics;
using Newtonsoft.Json;

namespace FWO.Data.Workflow
{
    public class WfTicket : WfTicketBase
    {
        [JsonProperty("reqtasks"), JsonPropertyName("reqtasks")]
        public List<WfReqTask> Tasks { get; set; } = [];

        [JsonProperty("comments"), JsonPropertyName("comments")]
        public List<WfCommentDataHelper> Comments { get; set; } = [];

        public bool Editable { get; set; } = true;

        /// <summary>
        /// Requester to display: the requestor delivered with the ticket creation call ("name (id)", or whichever of
        /// both is given), else the internal requester of the ticket. The delivered requestor is free text, so if the
        /// ticket also stores the authenticated caller as actual requester and the requestor names someone else, that
        /// caller follows in brackets ("name (id) [login]") unless each given one of name and id names that caller: the
        /// delivered requestor cannot pass for the user who created it.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public string RequesterDisplayName
        {
            get
            {
                string requestorName = GetTicketOrTaskAdditionalInfoValue(AdditionalInfoKeys.RequestorName);
                string requestorId = GetTicketOrTaskAdditionalInfoValue(AdditionalInfoKeys.RequestorId);
                string requestor = BuildRequestorDisplayName(requestorName, requestorId);
                if (string.IsNullOrWhiteSpace(requestor))
                {
                    return Requester?.Name ?? "";
                }
                string actualRequester = GetActualRequesterDisplayName();
                if (string.IsNullOrWhiteSpace(actualRequester) || NamesActualRequester(requestorName, requestorId))
                {
                    return requestor;
                }
                return $"{requestor} [{actualRequester}]";
            }
        }

        private static string BuildRequestorDisplayName(string requestorName, string requestorId)
        {
            if (!string.IsNullOrWhiteSpace(requestorName) && !string.IsNullOrWhiteSpace(requestorId))
            {
                return $"{requestorName} ({requestorId})";
            }
            return string.IsNullOrWhiteSpace(requestorName) ? requestorId : requestorName;
        }

        /// <summary>
        /// Returns the authenticated caller who created the ticket through the API: the login name of the ticket's
        /// requester, else the stored actual requester (Dn or login name); empty if the ticket stores none.
        /// </summary>
        private string GetActualRequesterDisplayName()
        {
            string storedActualRequester = GetAdditionalInfoValue(AdditionalInfoKeys.ActualRequester);
            if (string.IsNullOrWhiteSpace(storedActualRequester))
            {
                return "";
            }
            return string.IsNullOrWhiteSpace(Requester?.Name) ? storedActualRequester : Requester.Name;
        }

        /// <summary>
        /// Checks whether the delivered requestor unambiguously is the actual requester itself: each of the delivered
        /// name and id that is given must be its login name or Dn. A single matching value is not enough, as the other
        /// one would still be displayed as if it belonged to the actual requester.
        /// </summary>
        private bool NamesActualRequester(string requestorName, string requestorId)
        {
            List<string> actualRequesterNames = [GetAdditionalInfoValue(AdditionalInfoKeys.ActualRequester), Requester?.Name ?? ""];
            actualRequesterNames.RemoveAll(string.IsNullOrWhiteSpace);
            List<string> deliveredIdentities = [requestorName.Trim(), requestorId.Trim()];
            deliveredIdentities.RemoveAll(string.IsNullOrEmpty);
            return deliveredIdentities.Count > 0 && deliveredIdentities.All(identity =>
                actualRequesterNames.Any(actualName => actualName.Equals(identity, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Gets an additional-information value of the ticket, or else the first non-empty value of its request tasks.
        /// </summary>
        /// <param name="key">The additional-information key to read.</param>
        /// <returns>The value found, or an empty string.</returns>
        public string GetTicketOrTaskAdditionalInfoValue(string key)
        {
            string value = GetAdditionalInfoValue(key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            return Tasks
                .Select(task => task.GetAddInfoValue(key))
                .FirstOrDefault(taskValue => !string.IsNullOrWhiteSpace(taskValue)) ?? "";
        }


        public WfTicket()
        { }

        public WfTicket(WfTicket ticket) : base(ticket)
        {
            Tasks = ticket.Tasks;
            Comments = ticket.Comments;
        }

        public int HighestTaskNumber()
        {
            int highestNumber = 0;
            foreach (var tasknumber in Tasks.Select(r => r.TaskNumber).Where(t => t > highestNumber))
            {
                highestNumber = tasknumber;
            }
            return highestNumber;
        }

        public int NumberImplTasks()
        {
            int numberImplTasks = 0;
            foreach (var reqtask in Tasks)
            {
                numberImplTasks += reqtask.ImplementationTasks.Count;
            }
            return numberImplTasks;
        }

        public void UpdateIpStringsFromCidrInTaskElements()
        {
            foreach (WfReqTask reqtask in Tasks)
            {
                foreach (WfReqElement elem in reqtask.Elements)
                {
                    elem.IpString = elem.Cidr != null && elem.Cidr.Valid ? elem.Cidr.CidrString.StripOffUnnecessaryNetmask() : null;
                    elem.IpEnd = elem.CidrEnd != null && elem.CidrEnd.Valid ? elem.CidrEnd.CidrString.StripOffUnnecessaryNetmask() : null;
                }
            }
        }

        public void UpdateCidrsInTaskElements()
        {
            foreach (WfReqTask reqtask in Tasks)
            {
                foreach (WfReqElement elem in reqtask.Elements)
                {
                    if (elem.IpString != null)
                    {
                        elem.Cidr = new Cidr(elem.IpString);
                    }
                    if (elem.IpEnd != null)
                    {
                        elem.CidrEnd = new Cidr(elem.IpEnd);
                    }
                }
                UpdateCidrsInImplTaskElements(reqtask.ImplementationTasks);
            }
        }

        public void ResetStateChangeTracking()
        {
            ResetStateChanged();
            foreach (WfReqTask reqTask in Tasks)
            {
                reqTask.ResetStateChanged();
                foreach (WfApproval approval in reqTask.Approvals)
                {
                    approval.ResetStateChanged();
                }
                foreach (WfImplTask implTask in reqTask.ImplementationTasks)
                {
                    implTask.ResetStateChanged();
                }
            }
        }

        public static void UpdateCidrsInImplTaskElements(List<WfImplTask> implementationTasks)
        {
            foreach (WfImplTask implTask in implementationTasks)
            {
                foreach (WfImplElement elem in implTask.ImplElements)
                {
                    if (elem.IpString != null)
                    {
                        elem.Cidr = new Cidr(elem.IpString);
                    }
                    if (elem.IpEnd != null)
                    {
                        elem.CidrEnd = new Cidr(elem.IpEnd);
                    }
                }
            }
        }

        /// <summary>
        /// Checks whether the owners may change the ticket: as requester, as app the ticket was registered for or as owner of a
        /// request task (the requested app of an interface request). The requesting app of an interface request may only change
        /// it where requested, i.e. in the request phase.
        /// </summary>
        /// <param name="ticketIds">Ids of the tickets registered for the owners.</param>
        /// <param name="ownerIds">Ids of the owners.</param>
        /// <param name="requesterId">Id of the user, matched against the requester of the ticket.</param>
        /// <param name="includeRequestingOwner">True if the requesting app of an interface request may change it.</param>
        public bool IsEditableForOwner(List<long> ticketIds, List<int> ownerIds, int requesterId, bool includeRequestingOwner = false)
        {
            return ticketIds.Contains(Id) || Tasks.Any(ta => ta.Owners.Any(ow => ownerIds.Contains(ow.Owner.Id))) || Requester?.DbId == requesterId
                || (includeRequestingOwner && IsRequestedByOwner(ownerIds));
        }

        /// <summary>
        /// Checks whether the owners may see the ticket: if they may change it or requested it as requesting app of an interface request.
        /// </summary>
        public bool IsVisibleForOwner(List<long> ticketIds, List<int> ownerIds, int requesterId)
        {
            return IsEditableForOwner(ticketIds, ownerIds, requesterId, true);
        }

        private bool IsRequestedByOwner(List<int> ownerIds)
        {
            return Tasks.Any(ta => ownerIds.Contains(ta.GetAddInfoIntValueOrZero(AdditionalInfoKeys.ReqOwner)));
        }
    }
}
