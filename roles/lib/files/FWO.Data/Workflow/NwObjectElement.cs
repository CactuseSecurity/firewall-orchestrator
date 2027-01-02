using System.Text.Json.Serialization;
using Newtonsoft.Json;
using NetTools;

namespace FWO.Data.Workflow
{
    public class NwObjectElement
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public long ElemId { get; set; }

        [JsonProperty("ip"), JsonPropertyName("ip")]
        public string IpString
        {
            get { return Cidr.CidrString; }
            set { SetCidrRange(value); }
        }
        public Cidr Cidr { get; set; } = new();

        [JsonProperty("ip_end"), JsonPropertyName("ip_end")]
        public string IpEndString
        {
            get { return CidrEnd.CidrString; }
            set { CidrEnd = new Cidr(value ?? Cidr.CidrString); }   // if End value is not set, asume host and set start ip as end ip
        }
        public Cidr CidrEnd { get; set; } = new();

        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("comment"), JsonPropertyName("comment")]
        public string? Comment { get; set; }

        public long TaskId { get; set; }
        public long? NetworkId { get; set; }
        public long? FlowNetworkObjectId { get; set; }
        public long? FlowNetworkGroupId { get; set; }
        public long? ObjectTaskId { get; set; }
        public string GroupName { get; set; } = "";
        public string RequestAction { get; set; } = Workflow.RequestAction.create.ToString();

        public NwObjectElement()
        { }

        public NwObjectElement(string cidrString, long taskId)
        {
            SetCidrRange(cidrString);
            TaskId = taskId;
        }

        public NwObjectElement(IPAddressRange ipAddressRange, long taskId)
        {
            Cidr = new Cidr(ipAddressRange.Begin.ToString());
            if (ipAddressRange.End != null && ipAddressRange.End != ipAddressRange.Begin)
            {
                CidrEnd = new Cidr(ipAddressRange.End.ToString());
            }
            TaskId = taskId;
        }

        /// <summary>
        /// Builds the network element for a stored request element; the reverse of <see cref="ToReqElement"/>.
        /// </summary>
        public static NwObjectElement FromReqElement(WfReqElement reqElem)
        {
            NwObjectElement element = FromElement(reqElem, reqElem.Id, reqElem.TaskId, reqElem.Cidr, reqElem.CidrEnd);
            element.RequestAction = reqElem.RequestAction;
            return element;
        }

        /// <summary>
        /// Builds the network element for a stored implementation element; the reverse of <see cref="ToImplElement"/>.
        /// </summary>
        public static NwObjectElement FromImplElement(WfImplElement implElem)
        {
            return FromElement(implElem, implElem.Id, implElem.ImplTaskId, implElem.Cidr, implElem.CidrEnd);
        }

        /// <summary>Builds the network element with the fields request and implementation elements have in common.</summary>
        /// <param name="element">Stored request or implementation element.</param>
        /// <param name="elemId">Id of the element.</param>
        /// <param name="taskId">Id of the request or implementation task of the element.</param>
        /// <param name="cidr">Parsed start address of the element, preferred to its address text.</param>
        /// <param name="cidrEnd">Parsed end address of the element.</param>
        private static NwObjectElement FromElement(WfElementBase element, long elemId, long taskId, Cidr? cidr, Cidr? cidrEnd)
        {
            NwObjectElement networkElement = new()
            {
                ElemId = elemId,
                TaskId = taskId,
                NetworkId = element.NetworkId,
                FlowNetworkObjectId = element.FlowNetworkObjectId,
                FlowNetworkGroupId = element.FlowNetworkGroupId,
                ObjectTaskId = element.ObjectTaskId,
                Name = element.Name,
                GroupName = element.GroupName ?? ""
            };
            networkElement.SetAddress(cidr, cidrEnd, element.IpString, element.IpEnd);
            return networkElement;
        }

        /// <summary>
        /// Sets the address from the parsed addresses of a stored element if valid, otherwise from its address texts.
        /// </summary>
        private void SetAddress(Cidr? cidr, Cidr? cidrEnd, string? ipString, string? ipEnd)
        {
            if (cidr != null && cidr.Valid)
            {
                Cidr = new Cidr(cidr.CidrString);
                CidrEnd = cidrEnd != null && cidrEnd.Valid ? new Cidr(cidrEnd.CidrString) : new Cidr();
                return;
            }
            if (!string.IsNullOrWhiteSpace(ipString))
            {
                IpString = ipString;
            }
            if (!string.IsNullOrWhiteSpace(ipEnd))
            {
                IpEndString = ipEnd;
            }
        }

        public WfReqElement ToReqElement(ElemFieldType field)
        {
            WfReqElement element = new()
            {
                Id = ElemId,
                TaskId = TaskId,
                Field = field.ToString(),
                Cidr = new Cidr(Cidr.CidrString),
                CidrEnd = new Cidr(CidrEnd.CidrString),
                NetworkId = NetworkId,
                FlowNetworkObjectId = FlowNetworkObjectId,
                FlowNetworkGroupId = FlowNetworkGroupId,
                ObjectTaskId = ObjectTaskId,
                GroupName = GroupName,
                RequestAction = RequestAction,
                Name = Name
            };
            return element;
        }

        public WfImplElement ToImplElement(ElemFieldType field)
        {
            WfImplElement element = new()
            {
                Id = ElemId,
                ImplTaskId = TaskId,
                Field = field.ToString(),
                Cidr = new Cidr(Cidr.CidrString),
                CidrEnd = new Cidr(CidrEnd.CidrString),
                NetworkId = NetworkId,
                ObjectTaskId = ObjectTaskId,
                GroupName = GroupName,
                Name = Name
            };
            return element;
        }

        private void SetCidrRange(string cidrString)
        {
            if (string.IsNullOrWhiteSpace(cidrString))
            {
                Cidr = new Cidr();
                CidrEnd = new Cidr();
                return;
            }
            string[] rangeParts = cidrString.Split('-', 2, StringSplitOptions.TrimEntries);
            Cidr = new Cidr(rangeParts[0]);
            CidrEnd = rangeParts.Length > 1 ? new Cidr(rangeParts[1]) : new Cidr();
        }
    }
}
