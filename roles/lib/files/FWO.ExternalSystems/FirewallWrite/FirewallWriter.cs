using FWO.Basics.Exceptions;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Logging;
using System.Text.Json;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes implementation tasks to firewalls. The calls are built from the endpoints and body templates of the device
    /// specific settings (or the defaults shipped for the device type), all calls are rendered and checked before the
    /// first one is sent, and they run in one vendor session including publish, optional install, discard on error and logout.
    /// Deletions of objects, services and groups are only sent if the device specific setting <c>fwWriteDeleteObjects</c>
    /// allows them, because these may still be used elsewhere on the firewall; rule deletions are always sent.
    /// </summary>
    public sealed class FirewallWriter
    {
        private const string kLogCategory = "Firewall Write";

        private static readonly HashSet<FirewallWriteOperation> ObjectDeletions =
        [
            FirewallWriteOperation.HostDelete, FirewallWriteOperation.NetworkDelete, FirewallWriteOperation.AddressRangeDelete,
            FirewallWriteOperation.Ipv6HostDelete, FirewallWriteOperation.Ipv6NetworkDelete, FirewallWriteOperation.Ipv6AddressRangeDelete,
            FirewallWriteOperation.ServiceDelete, FirewallWriteOperation.GroupDelete, FirewallWriteOperation.LabelDelete
        ];

        /// <summary>
        /// The calls to send, the object deletions left out because deleting objects is switched off, and the steps left
        /// out because their object type is excluded from provisioning.
        /// </summary>
        private sealed record RenderedTask(List<RenderedFirewallRequest> Requests, List<string> SkippedDeletions, List<string> Excluded,
            List<string> ServiceGroups);

        private readonly IFirewallWriteDataSource dataSource;
        private readonly IFirewallWriteClientFactory clientFactory;
        private readonly IFirewallRulePlacementProvider placementProvider;

        /// <summary>Creates a writer.</summary>
        /// <param name="dataSource">Loads management, gateway and settings of a task.</param>
        /// <param name="clientFactory">Creates the vendor clients; defaults to <see cref="FirewallWriteClientFactory"/>.</param>
        /// <param name="placementProvider">Supplies rule positions; defaults to the end of the rulebase.</param>
        public FirewallWriter(IFirewallWriteDataSource dataSource, IFirewallWriteClientFactory? clientFactory = null,
            IFirewallRulePlacementProvider? placementProvider = null)
        {
            this.dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            this.clientFactory = clientFactory ?? new FirewallWriteClientFactory();
            this.placementProvider = placementProvider ?? new EndOfRulebasePlacementProvider();
        }

        /// <summary>
        /// Writes one implementation task to its management and gateway. Never throws: configuration, template and data
        /// errors are reported before anything is sent, firewall errors with the results of the calls sent so far.
        /// </summary>
        /// <param name="implTask">Implementation task to write.</param>
        /// <param name="installOnGatewayIds">Gateways of the management a new rule is installed on, if it is shared by the
        /// tasks of several gateways; null for the gateway of the task.</param>
        /// <param name="forceInstallOnGateways">Whether the rule must target the gateways of its placement.</param>
        public async Task<ModifyFirewallResult> ModifyFirewall(WfImplTask implTask, IReadOnlyList<int>? installOnGatewayIds = null, bool forceInstallOnGateways = false)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            RenderedTask rendered;
            FirewallWriteContext context;
            FirewallWriteClient client;
            try
            {
                context = (await dataSource.LoadContext(implTask)).WithInstallOnGateways(installOnGatewayIds, forceInstallOnGateways);
                if (context.Vendor == FirewallVendor.Unsupported)
                {
                    string message = $"Device type {context.DeviceTypeId} of management '{context.Management.Name}' is not supported for firewall writes.";
                    return ModifyFirewallResult.Failed(message, new FirewallWriteError(FirewallWriteErrorKind.Unsupported, message));
                }
                rendered = RenderTask(implTask, context);
                if (rendered.Requests.Count == 0)
                {
                    return ModifyFirewallResult.Succeeded("Nothing to write." + SkippedNote(rendered.SkippedDeletions) + ExcludedNote(rendered.Excluded)
                        + ServiceGroupNote(rendered.ServiceGroups), [], rendered.SkippedDeletions);
                }
                client = clientFactory.Create(context);
            }
            catch (Exception exception)
            {
                FirewallWriteError error = FirewallWriteErrors.FromException(exception);
                Log.WriteWarning(kLogCategory, $"Implementation task {implTask.Id} not written ({error.Kind}): {exception.Message}");
                return ModifyFirewallResult.Failed(exception.Message, error);
            }
            return await Execute(client, rendered, context);
        }

        /// <summary>
        /// Plans and renders all calls of a task, including publish and install, without the object deletions that the
        /// settings do not allow. Fails if an operation has no endpoint for the device type, a placeholder stays unresolved
        /// or a body is no valid JSON.
        /// </summary>
        public List<RenderedFirewallRequest> RenderAll(WfImplTask implTask, FirewallWriteContext context) => RenderTask(implTask, context).Requests;

        private RenderedTask RenderTask(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            FirewallRulePlacement? placement = placementProvider.GetPlacement(implTask);
            List<FirewallWriteStep> planned = ImplTaskStepPlanner.Plan(implTask, context, placement);
            List<FirewallWriteStep> excluded = FirewallWriteExclusions.ExcludedSteps(planned, implTask, context);
            List<string> excludedSteps = [.. excluded.Select(step => $"{step.Operation} '{step.TargetName}'")];
            planned = [.. planned.Except(excluded)];
            List<FirewallWriteStep> skipped = context.Settings.FwWriteDeleteObjects
                ? []
                : [.. planned.Where(step => ObjectDeletions.Contains(step.Operation))];
            List<string> skippedDeletions = [.. skipped.Select(step => $"{step.Operation} '{step.TargetName}'")];
            List<FirewallWriteStep> steps = [.. planned.Except(skipped)];
            List<string> serviceGroups = FirewallVendorProfile.For(context.Vendor).WritesLabels && LabelStepPlanner.IsServiceGroupTask(implTask, context)
                ? [$"service group '{ImplTaskStepPlanner.GroupName(implTask)}'"]
                : [];
            if (steps.Count == 0)
            {
                return new RenderedTask([], skippedDeletions, excludedSteps, serviceGroups);
            }

            IReadOnlyDictionary<string, FirewallPlaceholderValue> contextValues = ImplTaskStepPlanner.ContextValues(implTask, context, placement);
            AddSessionStep(steps, FirewallWriteOperation.Publish, context, contextValues);
            if (context.Settings.FwWriteInstallPolicy)
            {
                AddSessionStep(steps, FirewallWriteOperation.InstallPolicy, context, contextValues);
            }
            List<RenderedFirewallRequest> requests = [.. steps.Select(step => Render(step, context))];
            return new RenderedTask(requests, skippedDeletions, excludedSteps, serviceGroups);
        }

        private static string SkippedNote(List<string> skippedDeletions) => skippedDeletions.Count == 0
            ? ""
            : $" Not deleted on the firewall, because deleting objects is switched off: {string.Join(", ", skippedDeletions)}.";

        private static string ExcludedNote(List<string> excluded) => excluded.Count == 0
            ? ""
            : $" Not written, because the device specific settings exclude their object type from provisioning: {string.Join(", ", excluded)}.";

        private static string ServiceGroupNote(List<string> serviceGroups) => serviceGroups.Count == 0
            ? ""
            : $" Not written, because the firewall knows no service groups; their services are written with the rules: {string.Join(", ", serviceGroups)}.";

        private static void AddSessionStep(List<FirewallWriteStep> steps, FirewallWriteOperation operation, FirewallWriteContext context,
            IReadOnlyDictionary<string, FirewallPlaceholderValue> contextValues)
        {
            if (!string.IsNullOrWhiteSpace(context.GetEndpoint(operation)))
            {
                steps.Add(new FirewallWriteStep(operation) { TargetName = context.Gateway?.Name ?? context.Management.Name }.AddMissing(contextValues));
            }
        }

        private static RenderedFirewallRequest Render(FirewallWriteStep step, FirewallWriteContext context)
        {
            string endpoint = context.GetEndpoint(step.Operation);
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"{step.Operation} is not supported for device type {context.DeviceTypeId}: no endpoint configured.");
            }
            RenderedFirewallRequest request = FirewallTemplateRenderer.Render(step, endpoint, context.GetTemplate(step.Operation));
            if (context.ForceInstallOnGateways && context.Vendor == FirewallVendor.CheckPoint && step.Operation == FirewallWriteOperation.RuleCreate)
            {
                ValidateForcedInstallOn(request, step.Values[FirewallWritePlaceholders.InstallOn]);
            }
            return request;
        }

        /// <summary>Checks that the rendered rule has one install-on field with exactly the planned gateway targets.</summary>
        private static void ValidateForcedInstallOn(RenderedFirewallRequest request, FirewallPlaceholderValue installOn)
        {
            if (installOn.MissingReason is string reason)
            {
                throw new FirewallWriteException(installOn.MissingKind, $"Cannot target the gateways for this Check Point rule placement because {reason}.");
            }

            FirewallTemplateRenderer.EnsureResolved(request);
            using JsonDocument body = JsonDocument.Parse(request.Body ?? "{}");
            List<JsonElement> targetFields = body.RootElement.ValueKind == JsonValueKind.Object
                ? [.. body.RootElement.EnumerateObject().Where(field => field.NameEquals("install-on")).Select(field => field.Value)]
                : [];
            if (targetFields is [{ ValueKind: JsonValueKind.Array } targets])
            {
                HashSet<string?> intendedGateways = JsonSerializer.Deserialize<HashSet<string?>>(installOn.Value)!;
                IEnumerable<string?> renderedGateways = targets.EnumerateArray()
                    .Select(target => target.ValueKind == JsonValueKind.String ? target.GetString() : null);
                if (intendedGateways.SetEquals(renderedGateways))
                {
                    return;
                }
            }
            throw new ConfigException("The Check Point rule creation template must render 'install-on' with exactly the gateways for this rule placement. "
                + $"Use {FirewallWritePlaceholders.InstallOn} to insert them.");
        }

        private static async Task<ModifyFirewallResult> Execute(FirewallWriteClient client, RenderedTask rendered, FirewallWriteContext context)
        {
            List<string> skipped = rendered.SkippedDeletions;
            List<FirewallStepResult> results = [];
            bool completed = false;
            try
            {
                await client.Login();
                await client.Prepare(rendered.Requests);
                foreach (RenderedFirewallRequest request in rendered.Requests)
                {
                    FirewallStepResult result = await client.Execute(request);
                    results.Add(result);
                    if (!result.Success)
                    {
                        FirewallWriteError error = result.Error ?? new FirewallWriteError(FirewallWriteErrorKind.Unknown, result.Message, result.StatusCode,
                            Operation: result.Operation);
                        return ModifyFirewallResult.Failed($"{result.Operation} on '{result.Target}' failed with status {result.StatusCode} ({error.Kind}).",
                            error, results, skipped);
                    }
                }
                completed = true;
                return ModifyFirewallResult.Succeeded($"{results.Count} call(s) written to '{context.Management.Name}'.{SkippedNote(skipped)}{ExcludedNote(rendered.Excluded)}",
                    results, skipped);
            }
            catch (Exception exception)
            {
                FirewallWriteError error = FirewallWriteErrors.FromException(exception);
                Log.WriteError(kLogCategory, $"Writing to '{context.Management.Name}' failed ({error.Kind}).", exception);
                return ModifyFirewallResult.Failed(exception.Message, error, results, skipped);
            }
            finally
            {
                await CloseSession(client, completed);
            }
        }

        private static async Task CloseSession(FirewallWriteClient client, bool completed)
        {
            try
            {
                if (!completed)
                {
                    await client.Discard();
                }
                await client.Logout();
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogCategory, $"Closing the firewall session failed: {exception.Message}");
            }
        }
    }
}
