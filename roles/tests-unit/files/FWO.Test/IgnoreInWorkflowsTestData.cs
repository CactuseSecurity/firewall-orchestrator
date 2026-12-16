using System.Globalization;
using FWO.Config.Api.Data;
using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;

namespace FWO.Test;

/// <summary>
/// Builds managements, gateways and their device specific setting ignoreInWorkflows on an in-memory settings api.
/// </summary>
internal static class IgnoreInWorkflowsTestData
{
    private const long kFirstNodeId = 1000;

    /// <summary>Adds a management of the given device type to the api.</summary>
    public static Management AddManagement(InMemoryDeviceSpecificSettingsApiConnection api, int id, string name, DeviceType deviceType)
    {
        Management management = new() { Id = id, Name = name, DeviceType = deviceType };
        api.Managements.Add(management);
        return management;
    }

    /// <summary>Adds a gateway of a management to the api, as the device details query returns it.</summary>
    public static Device AddGateway(InMemoryDeviceSpecificSettingsApiConnection api, Management management, int id, string name)
    {
        Device gateway = new() { Id = id, Name = name, Management = management, DeviceType = management.DeviceType };
        api.Gateways.Add(gateway);
        return gateway;
    }

    /// <summary>Stores ignoreInWorkflows on the node of a management.</summary>
    public static void SetIgnored(InMemoryDeviceSpecificSettingsApiConnection api, Management management, bool ignored)
    {
        api.SetValue(EnsureManagementNode(api, management), DeviceSpecificSettingKeys.IgnoreInWorkflows, ignored);
    }

    /// <summary>Stores ignoreInWorkflows on the node of a gateway.</summary>
    public static void SetIgnored(InMemoryDeviceSpecificSettingsApiConnection api, Device gateway, bool ignored)
    {
        long managementNodeId = EnsureManagementNode(api, gateway.Management);
        long gatewayNodeId = EnsureNode(api, DeviceSpecificScopeType.Gateway, Key(gateway.Id), managementNodeId);
        api.SetValue(gatewayNodeId, DeviceSpecificSettingKeys.IgnoreInWorkflows, ignored);
    }

    /// <summary>Stores ignoreInWorkflows on the global node.</summary>
    public static void SetIgnoredGlobally(InMemoryDeviceSpecificSettingsApiConnection api, bool ignored)
    {
        api.SetValue(EnsureGlobalNode(api), DeviceSpecificSettingKeys.IgnoreInWorkflows, ignored);
    }

    private static long EnsureGlobalNode(InMemoryDeviceSpecificSettingsApiConnection api)
    {
        return EnsureNode(api, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, null);
    }

    private static long EnsureManagementNode(InMemoryDeviceSpecificSettingsApiConnection api, Management management)
    {
        long deviceTypeNodeId = EnsureNode(api, DeviceSpecificScopeType.DeviceType, Key(management.DeviceType.Id), EnsureGlobalNode(api));
        return EnsureNode(api, DeviceSpecificScopeType.Management, Key(management.Id), deviceTypeNodeId);
    }

    private static long EnsureNode(InMemoryDeviceSpecificSettingsApiConnection api, DeviceSpecificScopeType scopeType, string objectKey, long? parentId)
    {
        string nodeType = DeviceSpecificSettingsScopeFactory.ToNodeType(scopeType);
        DeviceSpecificConfigNodeData? existing = api.Nodes.FirstOrDefault(node => node.NodeType == nodeType && node.ObjectKey == objectKey);
        if (existing != null)
        {
            return existing.Id;
        }
        return api.AddNode(kFirstNodeId + api.Nodes.Count, scopeType, objectKey, parentId).Id;
    }

    private static string Key(int id) => id.ToString(CultureInfo.InvariantCulture);
}
