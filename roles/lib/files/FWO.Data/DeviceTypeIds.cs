namespace FWO.Data;

/// <summary>Stable identifiers of device types shared across product layers.</summary>
public static class DeviceTypeIds
{
    /// <summary>Highest ID of a firewall device type; generic device types (proxy, load balancer, ...) have higher IDs.</summary>
    public const int kMaxFirewallDeviceType = 1000;

    /// <summary>Check Point R8x gateway or management.</summary>
    public const int kCheckPointR8x = 9;

    /// <summary>Cisco Firepower Management Center (super management of Firepower domains).</summary>
    public const int kFirepowerManagementCenter = 14;

    /// <summary>Domain of a Cisco Firepower Management Center.</summary>
    public const int kFirepowerDomain = 15;

    /// <summary>Gateway (FTD) of a Cisco Firepower Management Center.</summary>
    public const int kFirepowerGateway = 16;

    /// <summary>Palo Alto Panorama (super management of device groups).</summary>
    public const int kPaloAltoPanorama = 22;

    /// <summary>Palo Alto management: a device group of a Panorama, or a stand-alone firewall management.</summary>
    public const int kPaloAltoManagement = 23;

    /// <summary>Akamai Guardicore Segmentation management (REST).</summary>
    public const int kGuardicoreManagement = 33;

    /// <summary>Gateway of an Akamai Guardicore Segmentation management.</summary>
    public const int kGuardicoreGateway = 34;

    /// <summary>Whether the device type is a generic (non-firewall) one, whose rule-like items are generic config items.</summary>
    /// <param name="deviceTypeId">ID of the device type.</param>
    public static bool IsGeneric(int deviceTypeId) => deviceTypeId > kMaxFirewallDeviceType;
}
