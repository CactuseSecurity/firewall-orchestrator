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
        /// <param name="Writes">The workloads to write, each with all its labels after the change.</param>
        /// <param name="Added">Number of workloads of the app servers that get the label.</param>
        /// <param name="Removed">Number of other workloads that lose the label (or the former label of the app).</param>
        /// <param name="OfOtherApps">Workloads of the app servers that carry another label of the key and keep it.</param>
        private sealed record AppLabelChanges(List<(Workload Workload, List<string> LabelHrefs)> Writes, int Added, int Removed, List<Workload> OfOtherApps);

        /// <summary>The App label of a step on the PCE.</summary>
        /// <param name="Href">The href of the label, null if the step failed.</param>
        /// <param name="FormerHref">The href of the label of the former value the step names, if it exists besides the label.</param>
        /// <param name="Failure">The failed step, if the label could not be found, renamed or created.</param>
        /// <param name="Note">Note on a rename or creation of the label.</param>
        private sealed record StepAppLabel(string? Href, string? FormerHref, FirewallStepResult? Failure, string Note);

        /// <summary>Assigns the App label of the step to exactly the workloads of the app servers.</summary>
        private async Task<FirewallStepResult> WriteAppLabel(RenderedFirewallRequest request, List<string> appServerAddresses)
        {
            DynamicIpLabel label = StepLabel(request);
            StepAppLabel appLabel = await AppLabelOfStep(request, label);
            if (appLabel.Href == null)
            {
                return appLabel.Failure!;
            }
            List<IpInterval> appServers = GuardicoreLabelCriteria.ParseEntries(appServerAddresses);
            List<Workload> workloads = await ReadWorkloads(request);
            HashSet<string> otherLabelsOfKey = await LabelHrefsOfKey(request, label.Key);
            otherLabelsOfKey.Remove(appLabel.Href);
            if (appLabel.FormerHref != null)
            {
                otherLabelsOfKey.Remove(appLabel.FormerHref);
            }
            AppLabelChanges changes = PlanAppLabel(workloads, (appLabel.Href, appLabel.FormerHref), IpAddressSet.Of(appServers), otherLabelsOfKey);
            if (await WriteWorkloadLabels(request, changes) is FirewallStepResult writeFailure)
            {
                return writeFailure;
            }
            List<string> notes = [appLabel.Note, ChangesNote(changes), OtherAppsNote(request, changes.OfOtherApps), MissingWorkloadsNote(appServers, workloads)];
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
            AppLabelChanges changes = PlanAppLabel(await ReadWorkloads(request), (labelHref, null), new IpAddressSet(), []);
            if (await WriteWorkloadLabels(request, changes) is FirewallStepResult writeFailure)
            {
                return writeFailure;
            }
            return Succeeded(request, $"{ChangesNote(changes)} The label stays, as it scopes the rule set of the app.");
        }

        /// <summary>The label of a label step, from its key and value.</summary>
        private static DynamicIpLabel StepLabel(RenderedFirewallRequest request) =>
            new(StepText(request, FirewallWritePlaceholders.LabelKey), StepText(request, FirewallWritePlaceholders.LabelValue));

        /// <summary>
        /// The App label of the step: the existing label, else the label of the former value the step names, renamed in place,
        /// else a new label. If both the label and the label of the former value exist (e.g. a rename that failed before the
        /// label was created for the rule set), the former one is named, so that the workloads move from it to the label.
        /// </summary>
        private async Task<StepAppLabel> AppLabelOfStep(RenderedFirewallRequest request, DynamicIpLabel label)
        {
            string? formerValue = request.Step.FormerLabelValue;
            string? formerHref = formerValue == null ? null : await FindLabelHref(request, new DynamicIpLabel(label.Key, formerValue));
            if (await FindLabelHref(request, label) is string existing)
            {
                return new StepAppLabel(existing, formerHref != existing ? formerHref : null, null, "");
            }
            if (formerValue != null && formerHref != null)
            {
                return await RenameLabel(request, formerHref, label, formerValue);
            }
            (string? href, FirewallStepResult? failure) = await AppLabelHref(request, label);
            return new StepAppLabel(href, null, failure, href == null ? "" : $"Created the App label '{Shortened(label.Name)}'.");
        }

        /// <summary>Renames a label in place (its value), so that rule sets and workloads keep it.</summary>
        private async Task<StepAppLabel> RenameLabel(RenderedFirewallRequest request, string labelHref, DynamicIpLabel label, string formerValue)
        {
            RestRequest renameRequest = new(labelHref, Method.Put);
            renameRequest.AddStringBody(new JsonObject { [kValueField] = label.Value }.ToJsonString(), ContentType.Json);
            RestResponse response = await SendAuthenticated(renameRequest);
            if (!response.IsSuccessful)
            {
                FirewallStepResult result = ToResult(request, response, false);
                return new StepAppLabel(null, null, result with { Message = $"Renaming the App label '{Shortened(formerValue)}' to '{Shortened(label.Value)}' failed. {result.Message}".Trim() }, "");
            }
            labelHrefs.Remove(new DynamicIpLabel(label.Key, formerValue));
            labelHrefs[label] = labelHref;
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': renamed the App label '{formerValue}' to '{label.Value}'.");
            return new StepAppLabel(labelHref, null, null, $"Renamed the App label from '{Shortened(formerValue)}'.");
        }

        /// <summary>
        /// The changes that give exactly the workloads of the app servers the App label (see <see cref="AppLabelAssets.OfApp"/>):
        /// workloads of the app servers without it get it, unless they carry another label of the key, and the other
        /// workloads carrying it lose it. The label of the former value, if it exists besides, is taken from all workloads.
        /// </summary>
        /// <param name="workloads">All workloads of the org.</param>
        /// <param name="appLabel">The href of the App label and of the label of its former value (null if there is none).</param>
        /// <param name="appServers">The addresses of the app servers of the app.</param>
        /// <param name="otherLabelsOfKey">The hrefs of the other labels of the App key, which a workload keeps.</param>
        private static AppLabelChanges PlanAppLabel(List<Workload> workloads, (string Href, string? FormerHref) appLabel, IpAddressSet appServers,
            HashSet<string> otherLabelsOfKey)
        {
            HashSet<string> ofApp = [.. AppLabelAssets.OfApp(workloads.Select(workload => new LabelAsset(workload.Href, workload.Name, workload.Addresses)), appServers)
                .Select(asset => asset.Id)];
            List<(Workload, List<string>)> writes = [];
            List<Workload> ofOtherApps = [];
            int added = 0;
            foreach (Workload workload in workloads)
            {
                List<string> target = [.. workload.LabelHrefs.Where(href => href != appLabel.FormerHref)];
                bool carries = target.Contains(appLabel.Href);
                if (ofApp.Contains(workload.Href) && !carries && target.Exists(otherLabelsOfKey.Contains))
                {
                    ofOtherApps.Add(workload);
                }
                else if (ofApp.Contains(workload.Href) && !carries)
                {
                    target.Add(appLabel.Href);
                    added++;
                }
                else if (!ofApp.Contains(workload.Href))
                {
                    target.Remove(appLabel.Href);
                }
                if (!target.SequenceEqual(workload.LabelHrefs))
                {
                    writes.Add((workload, target));
                }
            }
            return new AppLabelChanges(writes, added, writes.Count - added, ofOtherApps);
        }

        /// <summary>
        /// Writes the labels of the changed workloads, one PUT per workload with all its labels. Returns the failed step, or
        /// null if all were written; the workloads written before a failure keep their change (labels have no draft).
        /// </summary>
        private async Task<FirewallStepResult?> WriteWorkloadLabels(RenderedFirewallRequest request, AppLabelChanges changes)
        {
            List<(Workload Workload, List<string> LabelHrefs)> writes = changes.Writes;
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
            changes.Writes.Count == 0
                ? $"{kAlreadyPresentNote} No workload changes."
                : $"Assigned the App label to {changes.Added} workloads and took it from {changes.Removed} workloads.";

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
