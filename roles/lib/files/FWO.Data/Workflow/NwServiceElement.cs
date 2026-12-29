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
            return new()
            {
                ElemId = reqElem.Id,
                TaskId = reqElem.TaskId,
                Port = reqElem.Port,
                PortEnd = reqElem.PortEnd,
                ProtoId = reqElem.ProtoId ?? 0,
                HasProtocol = reqElem.ProtoId != null,
                ServiceId = reqElem.ServiceId,
                FlowServiceObjectId = reqElem.FlowServiceObjectId,
                FlowServiceGroupId = reqElem.FlowServiceGroupId,
                ObjectTaskId = reqElem.ObjectTaskId,
                Name = reqElem.Name,
                GroupName = reqElem.GroupName,
                RequestAction = reqElem.RequestAction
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
