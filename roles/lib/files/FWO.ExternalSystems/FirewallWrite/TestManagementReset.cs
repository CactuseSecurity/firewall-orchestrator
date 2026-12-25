using System.Collections.ObjectModel;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// A firewall write client that can remove the objects FWO wrote to a test management
    /// (see <see cref="FirewallVendorProfile.ResetsTestManagements"/>).
    /// </summary>
    public interface ITestManagementResetClient
    {
        /// <summary>
        /// Reads the objects FWO wrote to the management, which a removal would delete. Nothing is changed.
        /// </summary>
        /// <param name="connectionMarker">Prefix of the connection markers FWO writes into its rules, e.g. "FWOC".</param>
        /// <param name="removeAppLabels">Whether the labels FWO created are also taken off the workloads.</param>
        /// <returns>The objects, in no particular order.</returns>
        Task<List<TestResetObject>> ResetCandidates(string connectionMarker, bool removeAppLabels);

        /// <summary>
        /// Deletes the named objects that still are objects FWO wrote; objects created since the preview stay.
        /// </summary>
        /// <param name="connectionMarker">Prefix of the connection markers FWO writes into its rules, e.g. "FWOC".</param>
        /// <param name="objectIds">Ids of the previewed objects to delete.</param>
        /// <param name="description">Description of the change on the management, e.g. naming the user.</param>
        /// <returns>The deleted, failed and skipped objects.</returns>
        Task<TestManagementResetResult> Reset(string connectionMarker, IReadOnlyCollection<string> objectIds, string description);
    }

    /// <summary>
    /// The removal of the objects FWO wrote from a test management (danger zone of the management settings). Only a
    /// management of a vendor that supports it (<see cref="FirewallVendorProfile.ResetsTestManagements"/>) whose device
    /// specific setting <see cref="DeviceSpecificSettingKeys.TestManagementResetAllowed"/> is set at the management may be
    /// reset. The caller checks that the user is an admin.
    /// </summary>
    /// <param name="apiConnection">Connection to the API. Checking a management works with the permissions of an admin;
    /// preview and removal need the credentials of the management (middleware).</param>
    /// <param name="clientFactory">Creates the vendor clients, by default <see cref="FirewallWriteClientFactory"/>.</param>
    public sealed class TestManagementReset(ApiConnection apiConnection, IFirewallWriteClientFactory? clientFactory = null)
    {
        private const string kLogCategory = "Test Management Reset";

        /// <summary>The order of the kinds in a preview: rules, rule sets, IP lists, workload labels.</summary>
        private static readonly ReadOnlyDictionary<string, int> kKindRanks = new Dictionary<string, int>
        {
            { TestResetObjectKinds.kRule, 0 },
            { TestResetObjectKinds.kRuleSet, 1 },
            { TestResetObjectKinds.kIpList, 2 },
            { TestResetObjectKinds.kWorkloadLabel, 3 }
        }.AsReadOnly();

        private readonly IFirewallWriteClientFactory factory = clientFactory ?? new FirewallWriteClientFactory();

        /// <summary>Whether the vendor of the management supports the removal.</summary>
        public static bool Supports(Management management) =>
            management?.DeviceType != null && FirewallVendors.ResetsTestManagements(management.DeviceType.Id);

        /// <summary>
        /// Whether the objects FWO wrote may be removed from the management: its vendor supports it and the setting
        /// <see cref="DeviceSpecificSettingKeys.TestManagementResetAllowed"/> is set at the management.
        /// </summary>
        public async Task<bool> IsAllowed(Management management)
        {
            if (!Supports(management))
            {
                return false;
            }
            return (await Settings(management)).TestManagementResetAllowed;
        }

        /// <summary>The management with its credentials, if it exists and may be reset; else null.</summary>
        public async Task<Management?> AllowedManagement(int managementId)
        {
            Management? management = (await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementById, new { id = managementId })).FirstOrDefault();
            return management != null && await IsAllowed(management) ? management : null;
        }

        /// <summary>
        /// The objects FWO wrote to the management, ordered by kind (rules, rule sets, IP lists, workload labels), then by
        /// container, name and id. Nothing is changed.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the management cannot be read.</exception>
        public async Task<List<TestResetObject>> Preview(Management management, string connectionMarker, bool removeAppLabels)
        {
            List<TestResetObject> objects = await WithClient(management, client => client.ResetCandidates(connectionMarker, removeAppLabels));
            return [.. objects.OrderBy(item => kKindRanks.GetValueOrDefault(item.Kind, kKindRanks.Count))
                .ThenBy(item => item.Container, StringComparer.Ordinal)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Id, StringComparer.Ordinal)];
        }

        /// <summary>Deletes the named objects that still are objects FWO wrote to the management.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the management cannot be read.</exception>
        public Task<TestManagementResetResult> Execute(Management management, string connectionMarker, IReadOnlyCollection<string> objectIds, string description) =>
            WithClient(management, client => client.Reset(connectionMarker, objectIds, description));

        private async Task<GlobalDeviceSpecificSettings> Settings(Management management) =>
            (await new DeviceSpecificSettingsManager(apiConnection).LoadEffectiveSettingsAsync([DeviceSpecificScopePath.ForManagement(management)]))[0];

        /// <summary>Runs an action with a logged-in client of the management, and logs out afterwards.</summary>
        private async Task<T> WithClient<T>(Management management, Func<ITestManagementResetClient, Task<T>> action)
        {
            FirewallWriteClient client = factory.Create(new FirewallWriteContext { Management = management, Settings = await Settings(management) });
            if (client is not ITestManagementResetClient resetClient)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"The objects of FWO cannot be removed from '{management.Name}'.");
            }
            await client.Login();
            try
            {
                return await action(resetClient);
            }
            finally
            {
                await client.LogoutQuietly(kLogCategory);
            }
        }
    }
}
