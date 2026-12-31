using System.Globalization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Middleware.Server;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>Exercises direct value-table reads against Hasura with real workflow-role JWTs.</summary>
[TestFixture]
[NonParallelizable]
[RequiresIntegrationEnvironment]
internal class DeviceSpecificSettingsValuePermissionIntegrationTest
{
    private const int kSmokeIdMin = 1_000_000_000;
    private const int kSmokeIdCount = 5;

    [TestCase(Roles.Requester)]
    [TestCase(Roles.Approver)]
    [TestCase(Roles.Planner)]
    [TestCase(Roles.Implementer)]
    [TestCase(Roles.Reviewer)]
    [Category("Integration")]
    public async Task DirectValueRead_AllowsVisibleNodesAndDeniesForeignNodesAndOtherKeys(string role)
    {
        int firstId = Random.Shared.Next(kSmokeIdMin, int.MaxValue - kSmokeIdCount);
        string typeKey = firstId.ToString(CultureInfo.InvariantCulture);
        JwtWriter writer = new(ConfigFile.JwtPrivateKey);
        using GraphQlApiConnection admin = new(ConfigFile.ApiServerUri, writer.CreateJWTMiddlewareServer(TimeSpan.FromMinutes(10)));
        DeviceSpecificSettingsManager manager = new(admin);
        DeviceSpecificSettingsLevel<GlobalDeviceSpecificSettings> global =
            await manager.LoadLevelAsync<GlobalDeviceSpecificSettings>(DeviceSpecificScopePath.Global());

        try
        {
            DeviceSpecificSettingsScope type = await CreateScope(manager, DeviceSpecificScopeType.DeviceType, firstId, global.Scope.NodeId);
            DeviceSpecificSettingsScope visibleManagement = await CreateScope(manager, DeviceSpecificScopeType.Management, firstId + 1, type.NodeId);
            DeviceSpecificSettingsScope foreignManagement = await CreateScope(manager, DeviceSpecificScopeType.Management, firstId + 2, type.NodeId);
            DeviceSpecificSettingsScope visibleGateway = await CreateScope(manager, DeviceSpecificScopeType.Gateway, firstId + 3, visibleManagement.NodeId);
            DeviceSpecificSettingsScope foreignGateway = await CreateScope(manager, DeviceSpecificScopeType.Gateway, firstId + 4, foreignManagement.NodeId);
            await manager.SetOverrideAsync(type, DeviceSpecificSettingKeys.ImporterHostName, "permission-smoke-host");
            List<long> nodeIds = [type.NodeId, visibleManagement.NodeId, foreignManagement.NodeId, visibleGateway.NodeId, foreignGateway.NodeId];
            UiUser caller = new()
            {
                Name = "workflow-settings-permission-smoke",
                Roles = [role],
                Tenant = new Tenant { VisibleManagementIds = [firstId + 1], VisibleGatewayIds = [firstId + 3] }
            };
            using GraphQlApiConnection scoped = new(ConfigFile.ApiServerUri, writer.CreateJWT(caller, TimeSpan.FromMinutes(10)));

            List<DeviceSpecificConfigValueData> values = await scoped.SendQueryAsync<List<DeviceSpecificConfigValueData>>(
                DeviceSpecificSettingsQueries.getOverridesByNodeIds, new { nodeIds });

            Assert.Multiple(() =>
            {
                Assert.That(values.Select(value => value.NodeId), Is.EquivalentTo([type.NodeId, visibleManagement.NodeId, visibleGateway.NodeId]));
                Assert.That(values.All(value => value.ConfigKey == DeviceSpecificSettingKeys.IgnoreInWorkflows.DatabaseKey), Is.True);
            });
        }
        finally
        {
            await admin.SendQueryAsync<ReturnId>(DeviceSpecificSettingsManagerIntegrationTest.DeleteSmokeNode,
                new { nodeType = "device_type", objectKey = typeKey });
        }
    }

    /// <summary>Creates one isolated node and an override without touching real managements or gateways.</summary>
    private static Task<DeviceSpecificSettingsScope> CreateScope(DeviceSpecificSettingsManager manager,
        DeviceSpecificScopeType scopeType, int objectId, long parentId)
    {
        DeviceSpecificSettingsScope scope = new()
        {
            ScopeType = scopeType,
            ObjectKey = objectId.ToString(CultureInfo.InvariantCulture),
            ParentNodeId = parentId,
            DisplayName = "Workflow permission integration smoke"
        };
        return manager.SetOverrideAsync(scope, DeviceSpecificSettingKeys.IgnoreInWorkflows, true);
    }
}
