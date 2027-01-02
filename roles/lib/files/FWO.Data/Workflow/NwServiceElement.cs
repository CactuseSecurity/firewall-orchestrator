namespace FWO.Data.Workflow
{
    public class NwServiceElement
    {
        public long ElemId { get; set; }
        public long TaskId { get; set; }
        public int? Port { get; set; }
        public int? PortEnd { get; set; }
        public int ProtoId { get; set; }
        public bool HasProtocol { get; set; } = true;
        public long? ServiceId { get; set; }
        public long? FlowServiceObjectId { get; set; }
        public long? FlowServiceGroupId { get; set; }
        public long? ObjectTaskId { get; set; }
        public string? Name { get; set; }
        public string? GroupName { get; set; }
        public string RequestAction { get; set; } = Workflow.RequestAction.create.ToString();

        /// <summary>
        /// Builds the service element for a stored request element; the reverse of <see cref="ToReqElement"/>.
        /// </summary>
        public static NwServiceElement FromReqElement(WfReqElement reqElem)
        {
            NwServiceElement element = FromElement(reqElem, reqElem.Id, reqElem.TaskId);
            element.RequestAction = reqElem.RequestAction;
            return element;
        }

        /// <summary>
        /// Builds the service element for a stored implementation element; the reverse of <see cref="ToImplElement"/>.
        /// </summary>
        public static NwServiceElement FromImplElement(WfImplElement implElem)
        {
            return FromElement(implElem, implElem.Id, implElem.ImplTaskId);
        }

        /// <summary>Builds the service element with the fields request and implementation elements have in common.</summary>
        /// <param name="element">Stored request or implementation element.</param>
        /// <param name="elemId">Id of the element.</param>
        /// <param name="taskId">Id of the request or implementation task of the element.</param>
        private static NwServiceElement FromElement(WfElementBase element, long elemId, long taskId)
        {
            return new()
            {
                ElemId = elemId,
                TaskId = taskId,
                Port = element.Port,
                PortEnd = element.PortEnd,
                ProtoId = element.ProtoId ?? 0,
                HasProtocol = element.ProtoId != null,
                ServiceId = element.ServiceId,
                FlowServiceObjectId = element.FlowServiceObjectId,
                FlowServiceGroupId = element.FlowServiceGroupId,
                ObjectTaskId = element.ObjectTaskId,
                Name = element.Name,
                GroupName = element.GroupName
            };
        }

        public WfReqElement ToReqElement()
        {
            WfReqElement element = new()
            {
                Id = ElemId,
                TaskId = TaskId,
                Field = ElemFieldType.service.ToString(),
                Port = Port,
                PortEnd = PortEnd,
                ProtoId = HasProtocol ? ProtoId : null,
                ServiceId = ServiceId,
                FlowServiceObjectId = FlowServiceObjectId,
                FlowServiceGroupId = FlowServiceGroupId,
                ObjectTaskId = ObjectTaskId,
                Name = Name,
                GroupName = GroupName,
                RequestAction = RequestAction
            };
            return element;
        }

        public WfImplElement ToImplElement()
        {
            WfImplElement element = new()
            {
                Id = ElemId,
                ImplTaskId = TaskId,
                Field = ElemFieldType.service.ToString(),
                Port = Port,
                PortEnd = PortEnd,
                ProtoId = HasProtocol ? ProtoId : null,
                ServiceId = ServiceId,
                ObjectTaskId = ObjectTaskId,
                Name = Name,
                GroupName = GroupName
            };
            return element;
        }
    }
}
