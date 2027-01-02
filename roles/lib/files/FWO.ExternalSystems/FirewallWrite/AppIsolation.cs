using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Middleware;
using FWO.Logging;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The isolation of an app by its modellers (owner-controlled isolation): on every management whose vendor isolates
    /// workloads (<see cref="FirewallVendorProfile.IsolatesWorkloads"/>) and whose device specific setting
    /// <see cref="DeviceSpecificSettingKeys.OwnerIsolation"/> allows it, and that is not left out of the workflows, the
    /// workloads carrying the App label of the app are set to enforce the whole policy, or back to visibility only. The
    /// caller checks that the user may act for the app and names the managements the user may see.
    /// </summary>
    /// <param name="apiConnection">Connection to the API. Reading the managements that allow isolation works with the
    /// permissions of a modeller; writing needs the credentials of the managements (middleware).</param>
    /// <param name="clientFactory">Creates the vendor clients, by default <see cref="FirewallWriteClientFactory"/>.</param>
    public sealed class AppIsolation(ApiConnection apiConnection, IFirewallWriteClientFactory? clientFactory = null)
    {
        /// <summary>The most managements an app is isolated on at once; more is refused as misconfiguration.</summary>
        public const int kMaxManagements = 100;

        private const string kLogCategory = "App Isolation";
        private readonly IFirewallWriteClientFactory factory = clientFactory ?? new FirewallWriteClientFactory();

        /// <summary>
        /// The managements an app may be isolated on, ordered by name and id: those of a vendor that isolates workloads, with
        /// the setting <see cref="DeviceSpecificSettingKeys.OwnerIsolation"/> on and not left out of the workflows.
        /// </summary>
        /// <param name="visibleManagementIds">The managements the user may see, others are left out; null for all the
        /// connection returns.</param>
        public async Task<List<Management>> IsolatingManagements(IReadOnlySet<int>? visibleManagementIds = null)
        {
            List<Management> candidates = [.. (await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementNames) ?? [])
                .Where(management => management.DeviceType != null && FirewallVendors.IsolatesWorkloads(management.DeviceType.Id))
                .Where(management => visibleManagementIds == null || visibleManagementIds.Contains(management.Id))];
            if (candidates.Count == 0)
            {
                return [];
            }
            List<DeviceSpecificScopePath> paths = [.. candidates.Select(DeviceSpecificScopePath.ForManagement)];
            List<GlobalDeviceSpecificSettings> settings = await new DeviceSpecificSettingsManager(apiConnection).LoadEffectiveSettingsAsync(paths);
            return [.. candidates.Where((management, index) => settings[index].OwnerIsolation && !settings[index].IgnoreInWorkflows)
                .OrderBy(management => management.Name, StringComparer.Ordinal).ThenBy(management => management.Id)];
        }

        /// <summary>
        /// Isolates the workloads carrying the App label on every management that allows it and that the user may see, or
        /// reverts them to visibility only. A failure on one management does not stop the others.
        /// </summary>
        /// <param name="appLabel">The App label of the app.</param>
        /// <param name="isolate">True to isolate, false to revert to visibility only.</param>
        /// <param name="visibleManagementIds">The managements the user may see, others are neither contacted nor named; null
        /// for a user who sees all (admin). Has to be named, as the connection reads with the rights of the middleware.</param>
        /// <returns>One result per management, ordered by management name; empty if no such management allows isolation.</returns>
        /// <exception cref="FirewallWriteException">Thrown if more than <see cref="kMaxManagements"/> managements allow isolation.</exception>
        public async Task<List<AppIsolationResult>> SetIsolation(DynamicIpLabel appLabel, bool isolate, IReadOnlySet<int>? visibleManagementIds)
        {
            ArgumentNullException.ThrowIfNull(appLabel);
            List<Management> managements = await IsolatingManagements(visibleManagementIds);
            if (managements.Count > kMaxManagements)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Configuration,
                    $"{managements.Count} managements allow isolation, more than {kMaxManagements}; isolate on fewer managements.");
            }
            List<AppIsolationResult> results = [];
            foreach (Management management in managements)
            {
                results.Add(await SetIsolation(management, appLabel, isolate));
            }
            return results;
        }

        /// <summary>Isolates the workloads on one management; a failure is returned as result.</summary>
        private async Task<AppIsolationResult> SetIsolation(Management listed, DynamicIpLabel appLabel, bool isolate)
        {
            try
            {
                Management management = (await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementById, new { id = listed.Id }))
                    .FirstOrDefault() ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Management {listed.Id} not found.");
                GlobalDeviceSpecificSettings settings = (await new DeviceSpecificSettingsManager(apiConnection)
                    .LoadEffectiveSettingsAsync([DeviceSpecificScopePath.ForManagement(management)]))[0];
                FirewallWriteClient client = factory.Create(new FirewallWriteContext { Management = management, Settings = settings });
                if (client is not IWorkloadIsolationClient isolationClient)
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"The client of management '{management.Name}' cannot isolate workloads.");
                }
                await client.Login();
                try
                {
                    WorkloadIsolationResult result = await isolationClient.SetIsolation(appLabel, isolate);
                    return new AppIsolationResult(listed.Id, listed.Name, result.Success, result.Changed, result.Unchanged, result.Failed, result.Message);
                }
                finally
                {
                    await client.LogoutQuietly(kLogCategory);
                }
            }
            catch (FirewallWriteException exception)
            {
                Log.WriteWarning(kLogCategory, $"Isolation of '{appLabel.Name}' on '{listed.Name}' failed: {exception.Message}");
                return new AppIsolationResult(listed.Id, listed.Name, false, 0, 0, 0, exception.Message);
            }
            catch (Exception exception)
            {
                // e.g. a transport failure: the details stay in the log, the caller learns that it failed
                Log.WriteError(kLogCategory, $"Isolation of '{appLabel.Name}' on '{listed.Name}' failed.", exception);
                return new AppIsolationResult(listed.Id, listed.Name, false, 0, 0, 0, $"The isolation on '{listed.Name}' failed unexpectedly; see the middleware log.");
            }
        }
    }
}
