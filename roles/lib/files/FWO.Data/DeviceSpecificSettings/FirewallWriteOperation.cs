namespace FWO.Data.DeviceSpecificSettings;

/// <summary>
/// One kind of REST call that writes a change from an implementation task to a firewall. Each operation has its own
/// endpoint and body template setting per device type. IPv6 network objects have operations of their own, because some
/// vendors keep them in separate tables and their calls differ. Vendors that segment by labels (Guardicore) write groups
/// as labels with IP criteria instead. Services of other protocols than TCP and UDP (e.g. ICMP, ESP) match a whole IP
/// protocol and have operations of their own, as do service groups, time objects and the time of an existing rule.
/// The operations are stored by name, so new ones may be inserted anywhere.
/// </summary>
public enum FirewallWriteOperation
{
    HostCreate,
    HostModify,
    HostDelete,
    NetworkCreate,
    NetworkModify,
    NetworkDelete,
    AddressRangeCreate,
    AddressRangeModify,
    AddressRangeDelete,
    Ipv6HostCreate,
    Ipv6HostModify,
    Ipv6HostDelete,
    Ipv6NetworkCreate,
    Ipv6NetworkModify,
    Ipv6NetworkDelete,
    Ipv6AddressRangeCreate,
    Ipv6AddressRangeModify,
    Ipv6AddressRangeDelete,
    ServiceCreate,
    ServiceModify,
    ServiceDelete,
    ProtocolServiceCreate,
    ProtocolServiceModify,
    ProtocolServiceDelete,
    GroupCreate,
    GroupAddMembers,
    GroupRemoveMembers,
    GroupDelete,
    ServiceGroupCreate,
    ServiceGroupAddMembers,
    ServiceGroupRemoveMembers,
    TimeCreate,
    TimeModify,
    TimeDelete,
    LabelWrite,
    LabelDelete,
    RuleCreate,
    RuleModify,
    RuleTimeModify,
    RuleDelete,
    Publish,
    InstallPolicy
}
