using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    public class FlowMutations : Queries
    {
        public static readonly string insertFlowNwObject;
        public static readonly string resetFlowDB;
        public static readonly string upsertFlowNwObjectMapping;
        public static readonly string upsertFlowNwGroupMapping;
        public static readonly string upsertFlowSvcObjectMapping;
        public static readonly string upsertFlowSvcGroupMapping;
        public static readonly string upsertFlowTimeObjectMapping;
        public static readonly string updateFlowNwGroup;
        public static readonly string updateFlowNwObject;
        public static readonly string updateFlowNwGroups;
        public static readonly string updateFlowNwGroupVisibility;
        public static readonly string restoreFlowNwGroup;
        public static readonly string updateFlowNwObjects;
        public static readonly string updateFlowNwObjectVisibility;
        public static readonly string updateFlowSvcGroup;
        public static readonly string updateFlowSvcObject;
        public static readonly string updateFlowSvcGroups;
        public static readonly string updateFlowSvcGroupVisibility;
        public static readonly string restoreFlowSvcGroup;
        public static readonly string updateFlowSvcObjects;
        public static readonly string updateFlowTimeObject;
        public static readonly string updateFlowTimeObjects;
        public static readonly string requestFlowSync;
        public static readonly string requestFlowSyncNow;
        public static readonly string removeFlowNwObjectMapping;
        public static readonly string removeFlowSvcObjectMapping;
        public static readonly string removeFlowTimeObjectMapping;
        public static readonly string setFlowNwObjectLeading;
        public static readonly string setFlowNwGroupLeading;
        public static readonly string setFlowSvcObjectLeading;
        public static readonly string setFlowSvcGroupLeading;
        public static readonly string setFlowTimeObjectLeading;

        static FlowMutations()
        {
            try
            {
                insertFlowNwObject = GetQueryText("flow/mutations/insertFlowNwObject.graphql");
                resetFlowDB = GetQueryText("flow/mutations/resetFlowDB.graphql");
                requestFlowSync = GetQueryText("flow/mutations/requestFlowSync.graphql");
                requestFlowSyncNow = GetQueryText("flow/mutations/requestFlowSyncNow.graphql");
                removeFlowNwObjectMapping = GetQueryText("flow/mutations/removeFlowNwObjectMapping.graphql");
                removeFlowSvcObjectMapping = GetQueryText("flow/mutations/removeFlowSvcObjectMapping.graphql");
                removeFlowTimeObjectMapping = GetQueryText("flow/mutations/removeFlowTimeObjectMapping.graphql");
                setFlowNwObjectLeading = GetQueryText("flow/mutations/setFlowNwObjectLeading.graphql");
                setFlowNwGroupLeading = GetQueryText("flow/mutations/setFlowNwGroupLeading.graphql");
                setFlowSvcObjectLeading = GetQueryText("flow/mutations/setFlowSvcObjectLeading.graphql");
                setFlowSvcGroupLeading = GetQueryText("flow/mutations/setFlowSvcGroupLeading.graphql");
                setFlowTimeObjectLeading = GetQueryText("flow/mutations/setFlowTimeObjectLeading.graphql");
                upsertFlowNwObjectMapping = GetQueryText("flow/mutations/upsertFlowNwObjectMapping.graphql");
                upsertFlowNwGroupMapping = GetQueryText("flow/mutations/upsertFlowNwGroupMapping.graphql");
                upsertFlowSvcObjectMapping = GetQueryText("flow/mutations/upsertFlowSvcObjectMapping.graphql");
                upsertFlowSvcGroupMapping = GetQueryText("flow/mutations/upsertFlowSvcGroupMapping.graphql");
                upsertFlowTimeObjectMapping = GetQueryText("flow/mutations/upsertFlowTimeObjectMapping.graphql");
                updateFlowNwGroup = GetQueryText("flow/mutations/updateFlowNwGroup.graphql");
                updateFlowNwObject = GetQueryText("flow/mutations/updateFlowNwObject.graphql");
                updateFlowNwGroups = GetQueryText("flow/mutations/updateFlowNwGroups.graphql");
                updateFlowNwGroupVisibility = GetQueryText("flow/mutations/updateFlowNwGroupVisibility.graphql");
                restoreFlowNwGroup = GetQueryText("flow/mutations/restoreFlowNwGroup.graphql");
                updateFlowNwObjects = GetQueryText("flow/mutations/updateFlowNwObjects.graphql");
                updateFlowNwObjectVisibility = GetQueryText("flow/mutations/updateFlowNwObjectVisibility.graphql");
                updateFlowSvcGroup = GetQueryText("flow/mutations/updateFlowSvcGroup.graphql");
                updateFlowSvcObject = GetQueryText("flow/mutations/updateFlowSvcObject.graphql");
                updateFlowSvcGroups = GetQueryText("flow/mutations/updateFlowSvcGroups.graphql");
                updateFlowSvcGroupVisibility = GetQueryText("flow/mutations/updateFlowSvcGroupVisibility.graphql");
                restoreFlowSvcGroup = GetQueryText("flow/mutations/restoreFlowSvcGroup.graphql");
                updateFlowSvcObjects = GetQueryText("flow/mutations/updateFlowSvcObjects.graphql");
                updateFlowTimeObject = GetQueryText("flow/mutations/updateFlowTimeObject.graphql");
                updateFlowTimeObjects = GetQueryText("flow/mutations/updateFlowTimeObjects.graphql");
            }
            catch (Exception exception)
            {
                Log.WriteError("Initialize Api Queries", "Api Flow Mutations could not be loaded.", exception);
#if RELEASE
                Environment.Exit(-1);
#else
                throw;
#endif
            }
        }
    }
}
