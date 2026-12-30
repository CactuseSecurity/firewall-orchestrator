using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    public class FlowQueries : Queries
    {
        public static readonly string flowNwGroupWithMembersFragment;
        public static readonly string flowNwObjectFragment;
        public static readonly string flowSvcGroupWithMembersFragment;
        public static readonly string flowSvcObjectFragment;
        public static readonly string flowTimeObjectFragment;
        public static readonly string getActiveRulesOfFlowAccesses;
        public static readonly string getFlowAccessAddressRanges;
        public static readonly string getFlowAccessesByFilter;
        public static readonly string getFlowAddressGroups;
        public static readonly string getFlowAddressObjectId;
        public static readonly string getFlowAddressObjects;
        public static readonly string getFlowCustomObjectCandidates;
        public static readonly string getFlowCustomObjectNamingCandidates;
        public static readonly string getFlowCustomServiceCandidates;
        public static readonly string getFlowCustomServiceNamingCandidates;
        public static readonly string getFlowCustomTimeObjectCandidates;
        public static readonly string getFlowCustomTimeObjectNamingCandidates;
        public static readonly string getFlowNwObjectCatalog;
        public static readonly string getFlowNwObjectNamingCandidates;
        public static readonly string getFlowNwGroupNamingCandidates;
        public static readonly string getFlowRequestNwObjectCatalog;
        public static readonly string getFlowRequestSvcObjectCatalog;
        public static readonly string getFlowRequestTimeObjectCatalog;
        public static readonly string getLiveFlowNwObjectIds;
        public static readonly string getLiveFlowSvcObjectIds;
        public static readonly string getFlowSelectableManagements;
        public static readonly string getFlowServiceGroups;
        public static readonly string getFlowServiceObjectId;
        public static readonly string getFlowServiceObjects;
        public static readonly string getFlowSvcObjectNamingCandidates;
        public static readonly string getFlowSvcGroupNamingCandidates;
        public static readonly string getFlowTimeObjectId;
        public static readonly string getFlowTimeObjects;
        public static readonly string getFlowTimeObjectNamingCandidates;
        // Flow sync specific queries/mutations
        public static readonly string getFlowSyncNwObjects;
        public static readonly string getFlowSyncNwGroups;
        public static readonly string getFlowSyncSvcObjects;
        public static readonly string getFlowSyncSvcGroups;
        public static readonly string getFlowSyncTimeObjects;
        public static readonly string getFlowSyncAccesses;
        public static readonly string getPendingFlowSyncImports;
        public static readonly string networkObjectFlowSyncDetails;
        public static readonly string networkServiceFlowSyncDetails;
        public static readonly string timeObjectFlowSyncDetails;
        public static readonly string ruleFlowSyncDetails;
        public static readonly string getFlowSyncManagementData;
        public static readonly string insertFlowNwObjects;
        public static readonly string insertFlowSvcObjects;
        public static readonly string insertFlowTimeObjects;
        public static readonly string insertFlowNwGroups;
        public static readonly string insertFlowNwGroupMembers;
        public static readonly string insertFlowSvcGroups;
        public static readonly string insertFlowSvcGroupMembers;
        public static readonly string insertFlowAccesses;
        public static readonly string updateObjectFlowMappings;
        public static readonly string updateServiceFlowMappings;
        public static readonly string updateTimeObjectFlowMappings;
        public static readonly string updateRuleFlowMappings;
        public static readonly string updateImportControlForFlowSync;
        public static readonly string updateFlowMappingsForRemoved;
        public static readonly string updateFlowHashes;
        public static readonly string replaceFlowSyncSkipCauses;
        public static readonly string getFlowSyncRequests;
        public static readonly string deleteFlowSyncRequests;
        public static readonly string getFlowSyncSkipCauses;
        public static readonly string getFlowSyncSkipCauseRules;
        public static readonly string setFlowSyncStarted;
        public static readonly string setFlowSyncFinished;
        public static readonly string getFlowSyncStatus;
        public static readonly string getFlowNwObjectMappingDependents;
        public static readonly string getFlowSvcObjectMappingDependents;
        public static readonly string getFlowTimeObjectMappingDependents;
        public static readonly string getFlowNwGroupMappingsOfManagement;
        public static readonly string getFlowSvcGroupMappingsOfManagement;
        public static readonly string getFlowNwObjectMappingsOfManagement;
        public static readonly string getFlowSvcObjectMappingsOfManagement;
        public static readonly string getFlowTimeObjectMappingsOfManagement;

        static FlowQueries()
        {
            try
            {
                flowNwGroupWithMembersFragment = GetQueryText("flow/fragments/flowNwGroupWithMembersFragment.graphql");
                flowNwObjectFragment = GetQueryText("flow/fragments/flowNwObjectFragment.graphql");
                flowSvcGroupWithMembersFragment = GetQueryText("flow/fragments/flowSvcGroupWithMembersFragment.graphql");
                flowSvcObjectFragment = GetQueryText("flow/fragments/flowSvcObjectFragment.graphql");
                flowTimeObjectFragment = GetQueryText("flow/fragments/flowTimeObjectFragment.graphql");

                getActiveRulesOfFlowAccesses =
                    GetQueryText("flow/getActiveRulesOfFlowAccesses.graphql");
                getFlowAccessAddressRanges =
                    GetQueryText("flow/getFlowAccessAddressRanges.graphql");
                getFlowAccessesByFilter =
                    GetQueryText("flow/getFlowAccessesByFilter.graphql");

                getFlowAddressGroups =
                    flowNwGroupWithMembersFragment +
                    GetQueryText("flow/getFlowAddressGroups.graphql");

                getFlowAddressObjectId =
                    GetQueryText("flow/getFlowAddressObjectId.graphql");

                getFlowAddressObjects =
                    flowNwObjectFragment +
                    GetQueryText("flow/getFlowAddressObjects.graphql");

                getFlowCustomObjectCandidates =
                    GetQueryText("flow/getFlowCustomObjectCandidates.graphql");
                getFlowCustomObjectNamingCandidates =
                    GetQueryText("flow/getFlowCustomObjectNamingCandidates.graphql");
                getFlowCustomServiceCandidates =
                    GetQueryText("flow/getFlowCustomServiceCandidates.graphql");
                getFlowCustomServiceNamingCandidates =
                    GetQueryText("flow/getFlowCustomServiceNamingCandidates.graphql");
                getFlowCustomTimeObjectCandidates =
                    GetQueryText("flow/getFlowCustomTimeObjectCandidates.graphql");
                getFlowCustomTimeObjectNamingCandidates =
                    GetQueryText("flow/getFlowCustomTimeObjectNamingCandidates.graphql");

                getFlowNwObjectCatalog =
                    flowNwObjectFragment +
                    GetQueryText("flow/getFlowNwObjectCatalog.graphql");

                getFlowNwObjectNamingCandidates =
                    GetQueryText("flow/getFlowNwObjectNamingCandidates.graphql");

                getFlowNwGroupNamingCandidates =
                    GetQueryText("flow/getFlowNwGroupNamingCandidates.graphql");

                getFlowRequestNwObjectCatalog =
                    GetQueryText("flow/getFlowRequestNwObjectCatalog.graphql");

                getFlowRequestSvcObjectCatalog =
                    GetQueryText("flow/getFlowRequestSvcObjectCatalog.graphql");

                getFlowRequestTimeObjectCatalog =
                    GetQueryText("flow/getFlowRequestTimeObjectCatalog.graphql");

                getLiveFlowNwObjectIds =
                    GetQueryText("flow/getLiveFlowNwObjectIds.graphql");

                getLiveFlowSvcObjectIds =
                    GetQueryText("flow/getLiveFlowSvcObjectIds.graphql");

                getFlowSelectableManagements =
                    GetQueryText("flow/getFlowSelectableManagements.graphql");

                getFlowServiceGroups =
                    flowSvcGroupWithMembersFragment +
                    GetQueryText("flow/getFlowServiceGroups.graphql");

                getFlowServiceObjectId =
                    GetQueryText("flow/getFlowServiceObjectId.graphql");

                getFlowServiceObjects =
                    flowSvcObjectFragment +
                    GetQueryText("flow/getFlowServiceObjects.graphql");

                getFlowSvcObjectNamingCandidates =
                    GetQueryText("flow/getFlowSvcObjectNamingCandidates.graphql");

                getFlowSvcGroupNamingCandidates =
                    GetQueryText("flow/getFlowSvcGroupNamingCandidates.graphql");

                getFlowTimeObjectId =
                    GetQueryText("flow/getFlowTimeObjectId.graphql");

                getFlowTimeObjects =
                    flowTimeObjectFragment +
                    GetQueryText("flow/getFlowTimeObjects.graphql");

                getFlowTimeObjectNamingCandidates =
                    GetQueryText("flow/getFlowTimeObjectNamingCandidates.graphql");

                // Flow sync specific files
                getFlowSyncNwObjects = GetQueryText("flowSync/getFlowSyncNwObjects.graphql");
                getFlowSyncNwGroups = GetQueryText("flowSync/getFlowSyncNwGroups.graphql");
                getFlowSyncSvcObjects = GetQueryText("flowSync/getFlowSyncSvcObjects.graphql");
                getFlowSyncSvcGroups = GetQueryText("flowSync/getFlowSyncSvcGroups.graphql");
                getFlowSyncTimeObjects = GetQueryText("flowSync/getFlowSyncTimeObjects.graphql");
                getFlowSyncAccesses = GetQueryText("flowSync/getFlowSyncAccesses.graphql");
                getPendingFlowSyncImports = GetQueryText("flowSync/getPendingFlowSyncImports.graphql");

                networkObjectFlowSyncDetails = GetQueryText("flowSync/fragments/networkObjectFlowSyncDetails.graphql");
                networkServiceFlowSyncDetails = GetQueryText("flowSync/fragments/networkServiceFlowSyncDetails.graphql");
                timeObjectFlowSyncDetails = GetQueryText("flowSync/fragments/timeObjectFlowSyncDetails.graphql");
                ruleFlowSyncDetails = GetQueryText("flowSync/fragments/ruleFlowSyncDetails.graphql");

                getFlowSyncManagementData =
                    networkObjectFlowSyncDetails +
                    networkServiceFlowSyncDetails +
                    timeObjectFlowSyncDetails +
                    ruleFlowSyncDetails +
                    GetQueryText("flowSync/getFlowSyncManagementData.graphql");

                insertFlowNwObjects = GetQueryText("flowSync/insertFlowNwObjects.graphql");
                insertFlowSvcObjects = GetQueryText("flowSync/insertFlowSvcObjects.graphql");
                insertFlowTimeObjects = GetQueryText("flowSync/insertFlowTimeObjects.graphql");
                insertFlowNwGroups = GetQueryText("flowSync/insertFlowNwGroups.graphql");
                insertFlowNwGroupMembers = GetQueryText("flowSync/insertFlowNwGroupMembers.graphql");
                insertFlowSvcGroups = GetQueryText("flowSync/insertFlowSvcGroups.graphql");
                insertFlowSvcGroupMembers = GetQueryText("flowSync/insertFlowSvcGroupMembers.graphql");
                insertFlowAccesses = GetQueryText("flowSync/insertFlowAccesses.graphql");

                updateObjectFlowMappings = GetQueryText("flowSync/updateObjectFlowMappings.graphql");
                updateServiceFlowMappings = GetQueryText("flowSync/updateServiceFlowMappings.graphql");
                updateTimeObjectFlowMappings = GetQueryText("flowSync/updateTimeObjectFlowMappings.graphql");
                updateRuleFlowMappings = GetQueryText("flowSync/updateRuleFlowMappings.graphql");
                updateImportControlForFlowSync = GetQueryText("flowSync/updateImportControlForFlowSync.graphql");
                updateFlowMappingsForRemoved = GetQueryText("flowSync/updateFlowMappingsForRemoved.graphql");
                updateFlowHashes = GetQueryText("flowSync/updateFlowHashes.graphql");
                replaceFlowSyncSkipCauses = GetQueryText("flowSync/replaceFlowSyncSkipCauses.graphql");
                getFlowSyncRequests = GetQueryText("flowSync/getFlowSyncRequests.graphql");
                deleteFlowSyncRequests = GetQueryText("flowSync/deleteFlowSyncRequests.graphql");
                getFlowSyncSkipCauses = GetQueryText("flow/getFlowSyncSkipCauses.graphql");
                getFlowSyncSkipCauseRules = GetQueryText("flow/getFlowSyncSkipCauseRules.graphql");
                setFlowSyncStarted = GetQueryText("flowSync/setFlowSyncStarted.graphql");
                setFlowSyncFinished = GetQueryText("flowSync/setFlowSyncFinished.graphql");
                getFlowSyncStatus = GetQueryText("flow/getFlowSyncStatus.graphql");
                getFlowNwObjectMappingDependents = GetQueryText("flow/getFlowNwObjectMappingDependents.graphql");
                getFlowSvcObjectMappingDependents = GetQueryText("flow/getFlowSvcObjectMappingDependents.graphql");
                getFlowTimeObjectMappingDependents = GetQueryText("flow/getFlowTimeObjectMappingDependents.graphql");
                getFlowNwGroupMappingsOfManagement = GetQueryText("flow/getFlowNwGroupMappingsOfManagement.graphql");
                getFlowSvcGroupMappingsOfManagement = GetQueryText("flow/getFlowSvcGroupMappingsOfManagement.graphql");
                getFlowNwObjectMappingsOfManagement = GetQueryText("flow/getFlowNwObjectMappingsOfManagement.graphql");
                getFlowSvcObjectMappingsOfManagement = GetQueryText("flow/getFlowSvcObjectMappingsOfManagement.graphql");
                getFlowTimeObjectMappingsOfManagement = GetQueryText("flow/getFlowTimeObjectMappingsOfManagement.graphql");
            }
            catch (Exception exception)
            {
                Log.WriteError("Initialize Api Queries", "Api Flow Queries could not be loaded.", exception);
#if RELEASE
                Environment.Exit(-1);
#else
                throw;
#endif
            }
        }
    }
}
