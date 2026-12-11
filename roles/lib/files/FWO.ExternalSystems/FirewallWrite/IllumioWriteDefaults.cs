using FWO.Data.DeviceSpecificSettings;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Shipped Illumio Core (PCE) calls of REST API v2. The paths are relative to the org (<c>/orgs/{org id}</c>, the org id
    /// taken from the config path of the management, org 1 if it is empty), which the client puts in front. Groups are
    /// written as IP lists in the draft policy, named "key: value" like the dynamic IP labels of Guardicore (see
    /// <see cref="FWO.Data.Labelling.DynamicIpLabel"/>): an IP list that does not exist yet is created with the template of
    /// <see cref="FirewallWriteOperation.LabelWrite"/>, marked as FWO's by its external data set; the client changes the
    /// entries of an existing IP list (PUT of ip_ranges) and deletes it by its id, which it looks up, but only IP lists FWO
    /// created. <see cref="FirewallWriteOperation.Publish"/> provisions exactly the IP lists the task changed or found with
    /// a pending draft change (the client adds them as change_subset), so that drafts of IP lists FWO did not create stay
    /// unprovisioned.
    /// </summary>
    public static class IllumioWriteDefaults
    {
        /// <summary>Path of the REST API, the base url of the client.</summary>
        public const string kApiBasePath = "/api/v2";

        /// <summary>Path of the IP lists of the draft policy, relative to the org.</summary>
        public const string kIpListsPath = "/sec_policy/draft/ip_lists";

        /// <summary>Path that provisions the draft policy (POST) and lists the policy versions, relative to the org.</summary>
        public const string kProvisionPath = "/sec_policy";

        /// <summary>Path that reverts the draft changes of a change subset (PUT), relative to the org.</summary>
        public const string kRevertPath = "/sec_policy/delete";

        /// <summary>External data set by which FWO marks the IP lists it created; only these are changed and deleted.</summary>
        public const string kExternalDataSet = "FWO";

        /// <summary>Field of an IP list naming the external data set it belongs to.</summary>
        public const string kExternalDataSetField = "external_data_set";

        /// <summary>Field of an IP list with its key in the external data set: FWO writes the name of the list.</summary>
        public const string kExternalDataReferenceField = "external_data_reference";

        private const string kIpListCreateBody =
            """{"name":"@@GROUP_NAME@@","description":"@@COMMENT@@","ip_ranges":@@LABEL_CRITERIA@@,"external_data_set":"FWO","external_data_reference":"@@GROUP_NAME@@"}""";

        private const string kProvisionBody = """{"update_description":"FWO ticket @@TICKET_ID@@, task @@TASK_NUMBER@@"}""";

        /// <summary>Shipped calls per operation.</summary>
        public static IReadOnlyDictionary<FirewallWriteOperation, FirewallWriteDefault> Operations { get; } =
            new Dictionary<FirewallWriteOperation, FirewallWriteDefault>
            {
                { FirewallWriteOperation.LabelWrite, new($"POST {kIpListsPath}", kIpListCreateBody) },
                { FirewallWriteOperation.LabelDelete, new($"DELETE {kIpListsPath}/@@LABEL_ID@@", "") },
                { FirewallWriteOperation.Publish, new($"POST {kProvisionPath}", kProvisionBody) }
            };
    }
}
