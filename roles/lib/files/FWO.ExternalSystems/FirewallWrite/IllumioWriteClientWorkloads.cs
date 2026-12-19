using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The App labels FWO maintains on the workloads of an Illumio PCE (see <see cref="AppLabelAssets"/>): the App label of an
    /// app is assigned to exactly the workloads with an interface address among the app servers of the app, which the client
    /// reads when the step runs. Only the label of the App key changes, the labels of other keys stay. Workload labels have
    /// no draft: a change applies at once and is not reverted if a later step fails.
    /// <list type="bullet">
    /// <item>the App label is created if it does not exist, or renamed in place from a former value the step names, so that
    /// the rule set it scopes keeps it,</item>
    /// <item>a workload holds one label per key: a workload of the app servers that carries the App label of another app
    /// keeps it and is named in the result (the variance analysis does not request it either),</item>
    /// <item>app servers without a workload are named in the result; FWO creates no workloads,</item>
    /// <item>deleting the App label of a deactivated app takes it from all workloads; the label itself stays, as it scopes
    /// the rule set of the app.</item>
    /// </list>
    /// </summary>
    public partial class IllumioWriteClient
    {
        private const string kWorkloadsDescription = "the workloads";
        private const string kInterfacesField = "interfaces";
        private const string kAddressField = "address";
        private const string kLabelsField = "labels";
        private const string kDeletedField = "deleted";
        private const int kMaxNamesInMessage = 10;

        /// <summary>A workload as the client reads it: href, name, interface addresses and the hrefs of its labels.</summary>
        private sealed record Workload(string Href, string Name, List<IpInterval> Addresses, List<string> LabelHrefs);

        /// <summary>The App label of an app on the workloads: the planned changes of a step.</summary>
        /// <param name="ToAdd">Workloads of the app servers that get the label.</param>
        /// <param name="ToRemove">Workloads that carry the label but are no app servers of the app.</param>
        /// <param name="OfOtherApps">Workloads of the app servers that carry another label of the key and keep it.</param>
        private sealed record AppLabelChanges(List<Workload> ToAdd, List<Workload> ToRemove, List<Workload> OfOtherApps);

        /// <summary>Assigns the App label of the step to exactly the workloads of the app servers.</summary>
        private async Task<FirewallStepResult> WriteAppLabel(RenderedFirewallRequest request, List<string> appServerAddresses)
        {
            DynamicIpLabel label = StepLabel(request);
            (string? labelHref, FirewallStepResult? failure, string labelNote) = await AppLabelOfStep(request, label);
            if (labelHref == null)
            {
                return failure!;
            }
            List<IpInterval> appServers = GuardicoreLabelCriteria.ParseEntries(appServerAddresses);
            List<Workload> workloads = await ReadWorkloads(request);
            AppLabelChanges changes = PlanAppLabel(workloads, labelHref, IpAddressSet.Of(appServers), await LabelHrefsOfKey(request, label.Key));
            if (await WriteWorkloadLabels(request, changes, labelHref) is FirewallStepResult writeFailure)
            {
                return writeFailure;
            }
            List<string> notes = [labelNote, ChangesNote(changes), OtherAppsNote(request, changes.OfOtherApps), MissingWorkloadsNote(appServers, workloads)];
            return Succeeded(request, string.Join(" ", notes.Where(note => note.Length > 0)));
        }

        /// <summary>
        /// Takes the App label of the step from all workloads (the App label of a deactivated app). The label itself stays,
        /// as it scopes the rule set of the app; one that does not exist counts as taken.
        /// </summary>
        private async Task<FirewallStepResult> TakeAppLabelFromWorkloads(RenderedFirewallRequest request)
        {
            DynamicIpLabel label = StepLabel(request);
            if (await FindLabelHref(request, label) is not string labelHref)
            {
                return Succeeded(request, $"{kAlreadyPresentNote} The App label '{Shortened(label.Name)}' does not exist.");
            }
            AppLabelChanges changes = PlanAppLabel(await ReadWorkloads(request), labelHref, new IpAddressSet(), []);
            if (await WriteWorkloadLabels(request, changes, labelHref) is FirewallStepResult writeFailure)
            {
                return writeFailure;
            }
            return Succeeded(request, $"{ChangesNote(changes)} The label stays, as it scopes the rule set of the app.");
        }

        /// <summary>The label of a label step, from its key and value.</summary>
        private static DynamicIpLabel StepLabel(RenderedFirewallRequest request) =>
            new(StepText(request, FirewallWritePlaceholders.LabelKey), StepText(request, FirewallWritePlaceholders.LabelValue));

        /// <summary>
        /// The href of the App label: the existing label, else the label of the former value the step names, renamed in place,
        /// else a new label. Returns the href with a note on a rename or creation, or the failed step.
        /// </summary>
        private async Task<(string? Href, FirewallStepResult? Failure, string Note)> AppLabelOfStep(RenderedFirewallRequest request, DynamicIpLabel label)
        {
            if (await FindLabelHref(request, label) is string existing)
            {
                return (existing, null, "");
            }
            if (request.Step.FormerLabelValue is string formerValue
                && await FindLabelHref(request, new DynamicIpLabel(label.Key, formerValue)) is string formerHref)
            {
                return await RenameLabel(request, formerHref, label, formerValue);
            }
            (string? href, FirewallStepResult? failure) = await AppLabelHref(request, label);
            return (href, failure, href == null ? "" : $"Created the App label '{Shortened(label.Name)}'.");
        }

        /// <summary>Renames a label in place (its value), so that rule sets and workloads keep it.</summary>
        private async Task<(string? Href, FirewallStepResult? Failure, string Note)> RenameLabel(RenderedFirewallRequest request, string labelHref,
            DynamicIpLabel label, string formerValue)
        {
            RestRequest renameRequest = new(labelHref, Method.Put);
            renameRequest.AddStringBody(new JsonObject { [kValueField] = label.Value }.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(renameRequest);
            if (!response.IsSuccessful)
            {
                FirewallStepResult result = ToResult(request, response, false);
                return (null, result with { Message = $"Renaming the App label '{Shortened(formerValue)}' to '{Shortened(label.Value)}' failed. {result.Message}".Trim() }, "");
            }
            labelHrefs.Remove(new DynamicIpLabel(label.Key, formerValue));
            labelHrefs[label] = labelHref;
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': renamed the App label '{formerValue}' to '{label.Value}'.");
            return (labelHref, null, $"Renamed the App label from '{Shortened(formerValue)}'.");
        }

        /// <summary>
        /// The changes that give exactly the workloads of the app servers the App label (see <see cref="AppLabelAssets.OfApp"/>):
        /// workloads of the app servers without it get it, unless they carry another label of the key, and the other
        /// workloads carrying it lose it.
        /// </summary>
        private static AppLabelChanges PlanAppLabel(List<Workload> workloads, string labelHref, IpAddressSet appServers, HashSet<string> labelHrefsOfKey)
        {
            HashSet<string> ofApp = [.. AppLabelAssets.OfApp(workloads.Select(workload => new LabelAsset(workload.Href, workload.Name, workload.Addresses)), appServers)
                .Select(asset => asset.Id)];
            List<Workload> without = [.. workloads.Where(workload => ofApp.Contains(workload.Href) && !workload.LabelHrefs.Contains(labelHref))];
            List<Workload> ofOtherApps = [.. without.Where(workload => workload.LabelHrefs.Exists(labelHrefsOfKey.Contains))];
            return new AppLabelChanges(
                [.. without.Except(ofOtherApps)],
                [.. workloads.Where(workload => !ofApp.Contains(workload.Href) && workload.LabelHrefs.Contains(labelHref))],
                ofOtherApps);
        }

        /// <summary>
        /// Writes the labels of the changed workloads, one PUT per workload with all its labels. Returns the failed step, or
        /// null if all were written; the workloads written before a failure keep their change (labels have no draft).
        /// </summary>
        private async Task<FirewallStepResult?> WriteWorkloadLabels(RenderedFirewallRequest request, AppLabelChanges changes, string labelHref)
        {
            List<(Workload Workload, List<string> LabelHrefs)> writes =
            [
                .. changes.ToAdd.Select(workload => (workload, (List<string>)[.. workload.LabelHrefs, labelHref])),
                .. changes.ToRemove.Select(workload => (workload, workload.LabelHrefs.Where(href => href != labelHref).ToList()))
            ];
            for (int index = 0; index < writes.Count; index++)
            {
                (Workload workload, List<string> hrefs) = writes[index];
                RestRequest writeRequest = new(workload.Href, Method.Put);
                JsonArray labels = [.. hrefs.Select(href => (JsonNode)new JsonObject { [kHrefField] = href })];
                writeRequest.AddStringBody(new JsonObject { [kLabelsField] = labels }.ToJsonString(), ContentType.Json);
                RestResponse response = await SendAuthenticated(writeRequest);
                if (!response.IsSuccessful)
                {
                    FirewallStepResult result = ToResult(request, response, false);
                    return result with
                    {
                        Message = $"Writing the labels of the workload '{Shortened(workload.Name)}' failed; the {index} workloads written before keep " +
                            $"their change, as workload labels have no draft. {result.Message}".Trim()
                    };
                }
            }
            return null;
        }

        /// <summary>The workloads of the org that are not deleted, with their interface addresses and labels.</summary>
        private async Task<List<Workload>> ReadWorkloads(RenderedFirewallRequest request)
        {
            List<JsonObject> objects = await ReadCollection(request, orgPath + IllumioWriteDefaults.kWorkloadsPath, [], kWorkloadsDescription);
            return [.. objects.Where(workload => !IsTrue(workload[kDeletedField])).Select(ReadWorkload)];
        }

        /// <summary>A workload of the list, its href checked to lie in the org.</summary>
        private Workload ReadWorkload(JsonObject workload)
        {
            string href = ValidWorkloadHref(Text(workload[kHrefField]));
            string name = Text(workload[kNameField]);
            List<IpInterval> addresses = [];
            foreach (string address in (workload[kInterfacesField] as JsonArray ?? []).OfType<JsonObject>().Select(entry => Text(entry[kAddressField])))
            {
                if (IpAddressSet.TryParseInterval(address, out IpInterval interval))
                {
                    addresses.Add(interval);
                }
            }
            List<string> carriedLabels = [.. (workload[kLabelsField] as JsonArray ?? []).OfType<JsonObject>().Select(label => Text(label[kHrefField])).Where(href => href.Length > 0)];
            return new Workload(href, name.Length > 0 ? name : IdOf(href), addresses, carriedLabels);
        }

        /// <summary>The hrefs of all labels of a key, to find the workloads that carry the App label of another app.</summary>
        private async Task<HashSet<string>> LabelHrefsOfKey(RenderedFirewallRequest request, string key)
        {
            List<JsonObject> labels = await ReadCollection(request, orgPath + IllumioWriteDefaults.kLabelsPath, new() { { kKeyField, key } }, $"the labels of the key '{Shortened(key)}'");
            return [.. labels.Where(label => Text(label[kKeyField]) == key).Select(label => Text(label[kHrefField]))];
        }

        /// <summary>Note on the changed workloads, or that the label already is on exactly the workloads of the app servers.</summary>
        private static string ChangesNote(AppLabelChanges changes) =>
            changes.ToAdd.Count == 0 && changes.ToRemove.Count == 0
                ? $"{kAlreadyPresentNote} No workload changes."
                : $"Assigned the App label to {changes.ToAdd.Count} workloads and took it from {changes.ToRemove.Count} workloads.";

        /// <summary>Note (and warning) on the workloads of the app servers that keep the App label of another app.</summary>
        private string OtherAppsNote(RenderedFirewallRequest request, List<Workload> ofOtherApps)
        {
            if (ofOtherApps.Count == 0)
            {
                return "";
            }
            string note = $"The workloads {NamesNote(ofOtherApps.Select(workload => workload.Name))} carry another label of the key and keep it, as a " +
                "workload holds one label per key: the app shares them with another app.";
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' of '{Management.Name}': {note}");
            return note;
        }

        /// <summary>Note on the app servers without a workload (no workload has an address among them); FWO creates none.</summary>
        private static string MissingWorkloadsNote(List<IpInterval> appServers, List<Workload> workloads)
        {
            IpAddressSet workloadAddresses = IpAddressSet.Of(workloads.SelectMany(workload => workload.Addresses));
            List<string> missing = [.. appServers.Where(appServer => !workloadAddresses.Overlaps(appServer)).Select(IpAddressSet.Format)];
            return missing.Count == 0 ? "" : $"No workload has the addresses of the app servers {NamesNote(missing)}; FWO creates no workloads.";
        }

        /// <summary>Names for a message, shortened and at most <see cref="kMaxNamesInMessage"/> of them.</summary>
        private static string NamesNote(IEnumerable<string> names)
        {
            List<string> all = [.. names];
            string shown = string.Join(", ", all.Take(kMaxNamesInMessage).Select(name => $"'{Shortened(name)}'"));
            return all.Count > kMaxNamesInMessage ? $"{shown} and {all.Count - kMaxNamesInMessage} more" : shown;
        }

        /// <summary>Whether a JSON value is true.</summary>
        private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool flag) && flag;

        /// <summary>The href of a workload, checked to be a workload of the org (the client writes to it).</summary>
        private string ValidWorkloadHref(string href)
        {
            string prefix = orgPath + IllumioWriteDefaults.kWorkloadsPath + "/";
            string id = href.StartsWith(prefix, StringComparison.Ordinal) ? href[prefix.Length..] : "";
            return id.Length > 0 && id.All(IsPlainPathCharacter) ? href : throw InvalidHref(href, "workload");
        }
    }
}
