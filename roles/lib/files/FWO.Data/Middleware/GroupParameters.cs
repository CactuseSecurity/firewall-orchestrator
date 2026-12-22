namespace FWO.Data.Middleware
{
    public class GroupGetParameters : PagingParameters
    {
        public int LdapId { get; set; }
        public string SearchPattern { get; set; } = "";
    }

    public class GroupGetReturnParameters
    {
        public string GroupDn { get; set; } = "";
        public bool OwnerGroup { get; set; } = false;
        public List<string> Members { get; set; } = [];
    }

    public class GroupAddDeleteParameters
    {
        public string GroupName { get; set; } = "";
        public bool OwnerGroup { get; set; } = false;
    }

    public class GroupEditParameters
    {
        public string OldGroupName { get; set; } = "";
        public string NewGroupName { get; set; } = "";
    }

    public class GroupAddDeleteUserParameters
    {
        public string UserDn { get; set; } = "";
        public string GroupDn { get; set; } = "";
    }

    /// <summary>
    /// Bounds of the dn and name inputs of the group lookup endpoints.
    /// </summary>
    public static class GroupLookupLimits
    {
        /// <summary>Maximum length of a dn or user name.</summary>
        public const int kMaxDnLength = 1024;

        /// <summary>Maximum number of dns of one resolve request.</summary>
        public const int kMaxResolveDns = 1000;
    }

    public class GroupMemberGetParameters : PagingParameters
    {
        /// <summary>Dn of the group, at most <see cref="GroupLookupLimits.kMaxDnLength"/> characters.</summary>
        public string GroupDn { get; set; } = "";
    }

    public class GroupMembershipGetParameters : PagingParameters
    {
        /// <summary>Dn of the user, at most <see cref="GroupLookupLimits.kMaxDnLength"/> characters.</summary>
        public string UserDn { get; set; } = "";

        /// <summary>Name of the user, used when no dn is given, at most <see cref="GroupLookupLimits.kMaxDnLength"/> characters.</summary>
        public string UserName { get; set; } = "";
    }

    public class GroupResolveParameters : PagingParameters
    {
        /// <summary>
        /// User or group dns to resolve, at most <see cref="GroupLookupLimits.kMaxResolveDns"/> entries of at most
        /// <see cref="GroupLookupLimits.kMaxDnLength"/> characters each.
        /// </summary>
        public List<string> Dns { get; set; } = [];
    }
}
