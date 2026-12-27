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
        private static readonly FwoOwner kPayments = new() { Id = 2, Name = "Payments" };

        /// <summary>The state of the database counts, as the default owners can change after the owner list was loaded.</summary>
        [TestCase(false, false, null)]
        [TestCase(true, false, "E5135")]
        [TestCase(false, true, "E5136")]
        [TestCase(true, true, "E5135")]
        public async Task GetBlockingReason_NamesTheUseAsDefaultOwner(bool isDeviceTypeDefault, bool isRuleDefault, string? expectedTextKey)
        {
            SimulatedUserConfig userConfig = new();
            GuardApiConnection apiConnection = new() { IsDeviceTypeDefault = isDeviceTypeDefault, IsRuleDefault = isRuleDefault };

            string? reason = await new OwnerDeletionGuard(apiConnection, userConfig).GetBlockingReason(kPayments);

            Assert.That(reason, expectedTextKey == null ? Is.Null : Does.StartWith($"{userConfig.GetText(expectedTextKey)} (Payments"));
        }

        private sealed class GuardApiConnection : SimulatedApiConnection
        {
            public bool IsDeviceTypeDefault { get; init; }
            public bool IsRuleDefault { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == DeviceSpecificSettingsQueries.getNodesUsingDefaultOwner)
                {
                    List<DeviceSpecificConfigNodeData> nodes = IsDeviceTypeDefault ? [new() { DisplayName = "Skyhigh Web Gateway 12ff" }] : [];
                    return Task.FromResult((QueryResponseType)(object)nodes);
                }
                if (query == OwnerQueries.getOwnerReferences)
                {
                    List<FwoOwner> owners = [new() { Id = 1, Name = "Other", IsDefault = !IsRuleDefault }, new() { Id = kPayments.Id, Name = kPayments.Name, IsDefault = IsRuleDefault }];
                    return Task.FromResult((QueryResponseType)(object)owners);
                }
                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
