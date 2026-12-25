namespace FWO.Data;

/// <summary>Stable identifiers of device types shared across product layers.</summary>
public static class DeviceTypeIds
{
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

    /// <summary>Org of an Illumio Core PCE management (REST).</summary>
    public const int kIllumioManagement = 35;

    /// <summary>Dummy gateway grouping the policies of an Illumio Core PCE org, which are enforced on the workloads.</summary>
    public const int kIllumioGateway = 36;
}
