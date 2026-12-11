namespace FWO.Data;

/// <summary>Stable identifiers of device types shared across product layers.</summary>
public static class DeviceTypeIds
{
    /// <summary>Check Point R8x gateway or management.</summary>
    public const int kCheckPointR8x = 9;

    /// <summary>Akamai Guardicore Segmentation management (REST).</summary>
    public const int kGuardicoreManagement = 33;

    /// <summary>Gateway of an Akamai Guardicore Segmentation management.</summary>
    public const int kGuardicoreGateway = 34;

    /// <summary>Org of an Illumio Core PCE management (REST).</summary>
    public const int kIllumioManagement = 35;

    /// <summary>Dummy gateway grouping the policies of an Illumio Core PCE org, which are enforced on the workloads.</summary>
    public const int kIllumioGateway = 36;
}
