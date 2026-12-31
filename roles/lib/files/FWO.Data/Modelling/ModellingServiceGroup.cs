using System.Text.Json.Serialization;
using Newtonsoft.Json;
using FWO.Basics;

namespace FWO.Data.Modelling
{
    public class ModellingServiceGroup : ModellingSvcObject
    {
        [JsonProperty("comment"), JsonPropertyName("comment")]
        public string? Comment { get; set; }

        [JsonProperty("creator"), JsonPropertyName("creator")]
        public string? Creator { get; set; }

        [JsonProperty("creation_date"), JsonPropertyName("creation_date")]
        public DateTime? CreationDate { get; set; }

        [JsonProperty("services"), JsonPropertyName("services")]
        public List<ModellingServiceWrapper> Services { get; set; } = [];

        /// <summary>
        /// Name of the group on the firewall, built by the naming convention like the id of an app role: pattern, app part
        /// and free part, e.g. "SG5001234-001"; global groups have no app part. The name is only shown in FWO.
        /// </summary>
        [JsonProperty("id_string"), JsonPropertyName("id_string")]
        public string IdString
        {
            get { return ManagedIdString.Whole; }
            set { ManagedIdString = new(value ?? ""); }
        }

        /// <summary>The id string split into fixed, app and free part along the naming convention.</summary>
        public ModellingManagedIdString ManagedIdString { get; set; } = new();


        public ModellingServiceGroup()
        { }

        public ModellingServiceGroup(ModellingServiceGroup svcGroup) : base(svcGroup)
        {
            Comment = svcGroup.Comment;
            Creator = svcGroup.Creator;
            CreationDate = svcGroup.CreationDate;
            Services = svcGroup.Services;
            IdString = svcGroup.IdString;
            ManagedIdString.NamingConvention = svcGroup.ManagedIdString.NamingConvention;
        }

        /// <summary>The name, followed by the id string if the group has one: "Web (SG5001234-001)".</summary>
        public override string Display()
        {
            return string.IsNullOrWhiteSpace(IdString) ? base.Display() : base.Display() + " (" + IdString + ")";
        }

        /// <summary>The name the group has on the firewall: its id string, else its name.</summary>
        public string FirewallName()
        {
            return string.IsNullOrWhiteSpace(IdString) ? Name : IdString;
        }

        public override string DisplayWithIcon()
        {
            return $"<span class=\"{Icons.ServiceGroup}\"></span> " + DisplayHtml();
        }

        public override string DisplayProblematicWithIcon()
        {
            return $"<span class=\"{Icons.ServiceGroup}\"></span> " + DisplayHtml() + $"<span class=\"ps-1 text-danger {Icons.Warning}\"></span>";
        }

        /// <summary>The group as service group of the firewall model, named by its name or, to compare it with a firewall, by its firewall name.</summary>
        public NetworkService ToNetworkServiceGroup(bool useFirewallName = false)
        {
            Group<NetworkService>[] serviceGroups = ModellingServiceGroupWrapper.ResolveAsNetworkServiceGroup(Services ?? []);
            GroupFlat<NetworkService>[] serviceGroupFlats = ModellingServiceGroupWrapper.ResolveAsNetworkServiceGroupFlat(Services ?? []);
            return new()
            {
                Id = Id,
                Name = useFirewallName ? FirewallName() : Name ?? "",
                Comment = Comment ?? "",
                Type = new NetworkServiceType() { Name = ServiceType.Group },
                ServiceGroups = serviceGroups,
                ServiceGroupFlats = serviceGroupFlats,
                MemberNames = string.Join("|", Array.ConvertAll(serviceGroups, o => o.Object?.Name))
            };
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            Comment = Comment.SanitizeCommentOpt(ref shortened);
            Creator = Creator.SanitizeOpt(ref shortened);
            if (!string.IsNullOrEmpty(IdString))
            {
                ManagedIdString.FreePart = ManagedIdString.FreePart.SanitizeMand(ref shortened);
            }
            return shortened;
        }
    }

    public class ModellingServiceGroupWrapper
    {
        [JsonProperty("service_group"), JsonPropertyName("service_group")]
        public ModellingServiceGroup Content { get; set; } = new();

        public static ModellingServiceGroup[] Resolve(List<ModellingServiceGroupWrapper> wrappedList)
        {
            return Array.ConvertAll(wrappedList.ToArray(), wrapper => wrapper.Content);
        }

        public static Group<NetworkService>[] ResolveAsNetworkServiceGroup(List<ModellingServiceWrapper> wrappedList)
        {
            return Array.ConvertAll(wrappedList.ToArray(), wrapper => new Group<NetworkService> { Id = wrapper.Content.Id, Object = ModellingService.ToNetworkService(wrapper.Content) });
        }

        public static GroupFlat<NetworkService>[] ResolveAsNetworkServiceGroupFlat(List<ModellingServiceWrapper> wrappedList)
        {
            return Array.ConvertAll(wrappedList.ToArray(), wrapper => new GroupFlat<NetworkService> { Id = wrapper.Content.Id, Object = ModellingService.ToNetworkService(wrapper.Content) });
        }
    }
}
