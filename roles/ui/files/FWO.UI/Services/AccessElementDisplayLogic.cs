using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Display;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Names, origin and group nature of the sources, destinations and services of a request task, as the access element
    /// display and its details show them. Elements referring to an object task of the ticket are shown with the values
    /// that task requests.
    /// </summary>
    /// <param name="userConfig">Configuration of the user, for the texts.</param>
    /// <param name="ticketTasks">All tasks of the ticket.</param>
    /// <param name="taskId">The task whose elements are shown.</param>
    /// <param name="ipProtos">The known ip protocols.</param>
    /// <param name="catalogObjects">The network objects of the Flow catalog, for their names.</param>
    /// <param name="catalogServices">The services of the Flow catalog, for their names.</param>
    public sealed class AccessElementDisplayLogic(UserConfig userConfig, List<WfReqTask> ticketTasks, long taskId,
        List<IpProtocol> ipProtos, List<NetworkObject> catalogObjects, List<NetworkService> catalogServices)
    {
        /// <summary>All tasks of the ticket.</summary>
        public List<WfReqTask> TicketTasks => ticketTasks;

        /// <summary>The name of an element referring to an object: its group name, catalog name, own name or id.</summary>
        public string DisplayNetworkObject(NwObjectElement element)
        {
            element = ResolveNetworkElement(element);
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName;
            }
            string? catalogName = catalogObjects.FirstOrDefault(nwObject => IsMatchingNetworkObject(nwObject, element))?.Name;
            if (!string.IsNullOrWhiteSpace(catalogName))
            {
                return catalogName;
            }
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name;
            }
            return element.FlowNetworkObjectId?.ToString()
                ?? element.FlowNetworkGroupId?.ToString()
                ?? element.NetworkId?.ToString()
                ?? "";
        }

        /// <summary>The name of an element in the catalog edit list.</summary>
        public string DisplayNetworkElementForCatalog(NwObjectElement element)
        {
            return HasNetworkObjectReference(element)
                ? DisplayNetworkObject(element)
                : DisplayNetworkElement(element);
        }

        /// <summary>The name of a service element referring to an object: its group name, catalog name, own name or id.</summary>
        public string DisplayNetworkService(NwServiceElement element)
        {
            element = ResolveServiceElement(element);
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName;
            }
            string? catalogName = catalogServices.FirstOrDefault(service => IsMatchingNetworkService(service, element))?.Name;
            if (!string.IsNullOrWhiteSpace(catalogName))
            {
                return catalogName;
            }
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name;
            }
            return element.FlowServiceObjectId?.ToString()
                ?? element.FlowServiceGroupId?.ToString()
                ?? element.ServiceId?.ToString()
                ?? "";
        }

        /// <summary>The name of a service element: its group name, own name or port and protocol.</summary>
        public string DisplayServiceElement(NwServiceElement element)
        {
            element = ResolveServiceElement(element);
            if (!string.IsNullOrEmpty(element.GroupName))
            {
                return element.GroupName;
            }
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name;
            }
            return DisplayBase.DisplayService(element, ipProtos);
        }

        /// <summary>The name of a service element in the catalog edit list.</summary>
        public string DisplayServiceElementForCatalog(NwServiceElement element)
        {
            return HasServiceObjectReference(element)
                ? DisplayNetworkService(element)
                : DisplayServiceElement(element);
        }

        /// <summary>The name of a network element: its group name, own name or ip address.</summary>
        public string DisplayNetworkElement(NwObjectElement element)
        {
            element = ResolveNetworkElement(element);
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName;
            }
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name;
            }
            return NwObjDisplay.DisplayIp(element.IpString, element.IpEndString);
        }

        /// <summary>Where a network element comes from: the Flow DB, the ticket or manual entry.</summary>
        public string ElementOrigin(NwObjectElement element)
        {
            if (HasNetworkFlowReference(element))
            {
                return userConfig.GetText("FromFlowDb");
            }
            return IsFromAnotherTicketTask(element.TaskId) || IsNetworkElementFromTicket(element)
                || RequestElementRanges.IsTicketGroupReference(element.ToReqElement(ElemFieldType.source), ticketTasks)
                ? userConfig.GetText("from_ticket")
                : userConfig.GetText("Manually");
        }

        /// <summary>Where a service element comes from: the Flow DB, the ticket or manual entry.</summary>
        public string ElementOrigin(NwServiceElement element)
        {
            if (HasServiceFlowReference(element))
            {
                return userConfig.GetText("FromFlowDb");
            }
            return IsFromAnotherTicketTask(element.TaskId) || IsServiceElementFromTicket(element)
                || RequestElementServices.IsTicketGroupReference(element.ToReqElement(), ticketTasks)
                ? userConfig.GetText("from_ticket")
                : userConfig.GetText("Manually");
        }

        /// <summary>Whether a network element stands for a group: of the Flow catalog, by group name or ordered in the ticket.</summary>
        public bool IsNetworkGroupElement(NwObjectElement element, ElemFieldType field)
        {
            return HasId(element.FlowNetworkGroupId)
                || !string.IsNullOrWhiteSpace(element.GroupName)
                || RequestElementRanges.IsTicketGroupReference(element.ToReqElement(field), ticketTasks);
        }

        /// <summary>Whether a service element stands for a group: of the Flow catalog, by group name or ordered in the ticket.</summary>
        public bool IsServiceGroupElement(NwServiceElement element)
        {
            return HasId(element.FlowServiceGroupId)
                || !string.IsNullOrWhiteSpace(element.GroupName)
                || RequestElementServices.IsTicketGroupReference(element.ToReqElement(), ticketTasks);
        }

        /// <summary>Whether a task element refers to the same object or group as the element.</summary>
        public static bool MatchesNetworkElement(NwObjectElement taskElement, NwObjectElement element)
        {
            return HasId(element.FlowNetworkObjectId) && taskElement.FlowNetworkObjectId == element.FlowNetworkObjectId
                || HasId(element.FlowNetworkGroupId) && taskElement.FlowNetworkGroupId == element.FlowNetworkGroupId
                || HasId(element.NetworkId) && taskElement.NetworkId == element.NetworkId
                || !string.IsNullOrWhiteSpace(element.GroupName)
                    && string.Equals(taskElement.GroupName?.Trim(), element.GroupName?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether a task element refers to the same service or service group as the element.</summary>
        public static bool MatchesServiceElement(NwServiceElement taskElement, NwServiceElement element)
        {
            return HasId(element.FlowServiceObjectId) && taskElement.FlowServiceObjectId == element.FlowServiceObjectId
                || HasId(element.FlowServiceGroupId) && taskElement.FlowServiceGroupId == element.FlowServiceGroupId
                || HasId(element.ServiceId) && taskElement.ServiceId == element.ServiceId
                || !string.IsNullOrWhiteSpace(element.GroupName)
                    && string.Equals(taskElement.GroupName?.Trim(), element.GroupName?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether the element refers to a network object or a Flow object or group.</summary>
        public static bool HasNetworkObjectReference(NwObjectElement element)
        {
            return HasId(element.NetworkId) || HasNetworkFlowReference(element);
        }

        /// <summary>Whether the element refers to a service or a Flow service or service group.</summary>
        public static bool HasServiceObjectReference(NwServiceElement element)
        {
            return HasId(element.ServiceId) || HasServiceFlowReference(element);
        }

        /// <summary>Whether the element refers to a Flow object or group.</summary>
        public static bool HasNetworkFlowReference(NwObjectElement element)
        {
            return HasId(element.FlowNetworkObjectId) || HasId(element.FlowNetworkGroupId);
        }

        /// <summary>Whether the element refers to a Flow service or service group.</summary>
        public static bool HasServiceFlowReference(NwServiceElement element)
        {
            return HasId(element.FlowServiceObjectId) || HasId(element.FlowServiceGroupId);
        }

        /// <summary>Whether the id is set.</summary>
        public static bool HasId(long? id)
        {
            return id.HasValue && id.Value != 0;
        }

        private NwObjectElement ResolveNetworkElement(NwObjectElement element)
        {
            WfReqElement resolved = WfObjectTaskHelper.ResolveReferencedElement(
                element.ToReqElement(ElemFieldType.source), ticketTasks);
            return new NwObjectElement
            {
                ElemId = element.ElemId,
                TaskId = element.TaskId,
                NetworkId = resolved.NetworkId,
                FlowNetworkObjectId = resolved.FlowNetworkObjectId,
                FlowNetworkGroupId = resolved.FlowNetworkGroupId,
                ObjectTaskId = element.ObjectTaskId,
                GroupName = element.GroupName,
                RequestAction = element.RequestAction,
                Name = resolved.Name,
                IpString = resolved.IpString ?? resolved.Cidr?.CidrString ?? "",
                IpEndString = resolved.IpEnd ?? resolved.CidrEnd?.CidrString ?? ""
            };
        }

        private NwServiceElement ResolveServiceElement(NwServiceElement element)
        {
            WfReqElement resolved = WfObjectTaskHelper.ResolveReferencedElement(element.ToReqElement(), ticketTasks);
            return new NwServiceElement
            {
                ElemId = element.ElemId,
                TaskId = element.TaskId,
                Port = resolved.Port,
                PortEnd = resolved.PortEnd,
                ProtoId = resolved.ProtoId ?? 0,
                HasProtocol = resolved.ProtoId.HasValue,
                ServiceId = resolved.ServiceId,
                FlowServiceObjectId = resolved.FlowServiceObjectId,
                FlowServiceGroupId = resolved.FlowServiceGroupId,
                ObjectTaskId = element.ObjectTaskId,
                GroupName = element.GroupName,
                RequestAction = element.RequestAction,
                Name = resolved.Name
            };
        }

        private bool IsFromAnotherTicketTask(long elementTaskId)
        {
            return elementTaskId != 0
                && ticketTasks.Any(task => task.Id == elementTaskId && task.Id != taskId);
        }

        private bool IsNetworkElementFromTicket(NwObjectElement element)
        {
            return ticketTasks
                .Where(task => task.Id != taskId)
                .SelectMany(task => task.GetNwObjectElements(ElemFieldType.source)
                    .Concat(task.GetNwObjectElements(ElemFieldType.destination)))
                .Any(taskElement => MatchesNetworkElement(taskElement, element)
                    || string.Equals(taskElement.Name?.Trim(), element.Name?.Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(taskElement.IpString, element.IpString, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(taskElement.IpEndString, element.IpEndString, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsServiceElementFromTicket(NwServiceElement element)
        {
            return ticketTasks
                .Where(task => task.Id != taskId)
                .SelectMany(task => task.GetServiceElements())
                .Any(taskElement => MatchesServiceElement(taskElement, element)
                    || string.Equals(taskElement.Name?.Trim(), element.Name?.Trim(), StringComparison.OrdinalIgnoreCase)
                        && taskElement.Port == element.Port
                        && taskElement.PortEnd == element.PortEnd
                        && taskElement.ProtoId == element.ProtoId);
        }

        private static bool IsMatchingNetworkObject(NetworkObject networkObject, NwObjectElement element)
        {
            return HasId(element.FlowNetworkObjectId) && networkObject.FlowNetworkObjectId == element.FlowNetworkObjectId
                || HasId(element.NetworkId) && networkObject.Id == element.NetworkId;
        }

        private static bool IsMatchingNetworkService(NetworkService networkService, NwServiceElement element)
        {
            return HasId(element.FlowServiceObjectId) && networkService.FlowServiceObjectId == element.FlowServiceObjectId
                || HasId(element.ServiceId) && networkService.Id == element.ServiceId;
        }
    }
}
