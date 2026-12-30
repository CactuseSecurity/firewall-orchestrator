using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class OwnerDeletionGuardTest
    {
        private const long kLoadBalancerNodeId = 22;
        private static readonly FwoOwner kPayments = new() { Id = 2, Name = "Payments" };

        /// <summary>The state of the database counts, as the default owners can change after the owner list was loaded.</summary>
        [TestCase(false, false, null)]
        [TestCase(true, false, "E5135")]
        [TestCase(false, true, "E5136")]
        [TestCase(true, true, "E5135")]
        public async Task PrepareDeletion_NamesTheUseAsDefaultOwner(bool isDeviceTypeDefault, bool isRuleDefault, string? expectedTextKey)
        {
            SimulatedUserConfig userConfig = new();
            GuardApiConnection apiConnection = new() { DeviceTypes = isDeviceTypeDefault ? [ProxyNode()] : [], IsRuleDefault = isRuleDefault };

            string? reason = await new OwnerDeletionGuard(apiConnection, userConfig).PrepareDeletion(kPayments);

            Assert.Multiple(() =>
            {
                Assert.That(reason, expectedTextKey == null ? Is.Null : Does.StartWith($"{userConfig.GetText(expectedTextKey)} (Payments"));
                Assert.That(apiConnection.ClearedNodeIds, Is.Empty);
            });
        }

        /// <summary>The settings page hides device types without managements, so nobody could select another owner there.</summary>
        [Test]
        public async Task PrepareDeletion_ClearsTheDefaultOwnerOfAnUnusedDeviceType()
        {
            GuardApiConnection apiConnection = new() { DeviceTypes = [LoadBalancerNode()] };

            string? reason = await new OwnerDeletionGuard(apiConnection, new SimulatedUserConfig()).PrepareDeletion(kPayments);

            Assert.Multiple(() =>
            {
                Assert.That(reason, Is.Null);
                Assert.That(apiConnection.ClearedNodeIds, Is.EqualTo(new List<long> { kLoadBalancerNodeId }));
            });
        }

        [Test]
        public async Task PrepareDeletion_NamesOnlyTheUsedDeviceTypesAndChangesNothing()
        {
            SimulatedUserConfig userConfig = new();
            GuardApiConnection apiConnection = new() { DeviceTypes = [ProxyNode(), LoadBalancerNode()] };

            string? reason = await new OwnerDeletionGuard(apiConnection, userConfig).PrepareDeletion(kPayments);

            Assert.Multiple(() =>
            {
                Assert.That(reason, Is.EqualTo($"{userConfig.GetText("E5135")} (Payments: Skyhigh Web Gateway 12ff)"));
                Assert.That(apiConnection.ClearedNodeIds, Is.Empty);
            });
        }

        /// <summary>The owner stays, so its settings have to stay as well.</summary>
        [Test]
        public async Task PrepareDeletion_KeepsTheSettingsOfAnOwnerThatRulesNeed()
        {
            SimulatedUserConfig userConfig = new();
            GuardApiConnection apiConnection = new() { DeviceTypes = [LoadBalancerNode()], IsRuleDefault = true };

            string? reason = await new OwnerDeletionGuard(apiConnection, userConfig).PrepareDeletion(kPayments);

            Assert.Multiple(() =>
            {
                Assert.That(reason, Is.EqualTo($"{userConfig.GetText("E5136")} (Payments)"));
                Assert.That(apiConnection.ClearedNodeIds, Is.Empty);
            });
        }

        private static DeviceSpecificConfigNodeData ProxyNode() =>
            new() { Id = 21, ObjectKey = "1001", DisplayName = "Skyhigh Web Gateway 12ff" };

        private static DeviceSpecificConfigNodeData LoadBalancerNode() =>
            new() { Id = kLoadBalancerNodeId, ObjectKey = "1002", DisplayName = "F5 BIG-IP 15ff" };

        /// <summary>An installation whose only management is a Skyhigh Web Gateway (device type 1001).</summary>
        private sealed class GuardApiConnection : SimulatedApiConnection
        {
            public List<DeviceSpecificConfigNodeData> DeviceTypes { get; init; } = [];
            public bool IsRuleDefault { get; init; }
            public List<long> ClearedNodeIds { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                object answer = query switch
                {
                    _ when query == DeviceSpecificSettingsQueries.getNodesUsingDefaultOwner => DeviceTypes,
                    _ when query == DeviceQueries.getAllManagementNames =>
                        new List<Management> { new() { Id = 1, Name = "proxy", DeviceType = new DeviceType { Id = 1001 } } },
                    _ when query == OwnerQueries.getOwnerReferences => new List<FwoOwner>
                    {
                        new() { Id = 1, Name = "Other", IsDefault = !IsRuleDefault },
                        new() { Id = kPayments.Id, Name = kPayments.Name, IsDefault = IsRuleDefault }
                    },
                    _ when query == DeviceSpecificSettingsQueries.deleteOverrides => ClearDefaultOwner(variables!),
                    _ => throw new InvalidOperationException($"Unexpected query: {query}")
                };
                return Task.FromResult((QueryResponseType)answer);
            }

            private ReturnId ClearDefaultOwner(object variables)
            {
                Assert.That(variables.GetType().GetProperty("configKeys")!.GetValue(variables), Is.EqualTo(new List<string> { "defaultOwner" }));
                ClearedNodeIds.Add((long)variables.GetType().GetProperty("nodeId")!.GetValue(variables)!);
                return new ReturnId { AffectedRows = 1 };
            }
        }
    }
}
