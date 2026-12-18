using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    public class DeviceQueries : Queries
    {
        public static readonly string getDevicesByManagement;
        public static readonly string getAllDevicesByManagement;
        public static readonly string getManagementsForRulebaseReporting;
        public static readonly string getDevicesByManagementOrSuperMgm;
        public static readonly string getManagementNames;
        public static readonly string getAllManagementNames;
        public static readonly string getManagementsDetails;
        public static readonly string getManagementDetailsWithoutSecrets;
        public static readonly string getManagementHierarchy;
        public static readonly string getManagementsWithRulebases;
        public static readonly string getDeviceTypeDetails;
        public static readonly string newManagement;
        public static readonly string updateManagement;
        public static readonly string updateManagementUid;
        public static readonly string updateManagementUids;
        public static readonly string changeManagementState;
        public static readonly string deleteManagement;
        public static readonly string getDeviceDetails;
        public static readonly string getImplementationTaskGatewayTarget;
        public static readonly string getDevicesWithRulebaseLinks;
        public static readonly string newDevice;
        public static readonly string getGatewayId;
        public static readonly string updateDevice;
        public static readonly string updateGatewayUid;
        public static readonly string changeDeviceState;
        public static readonly string deleteDevice;
        public static readonly string getCredentials;
        public static readonly string getCredentialsWithoutSecrets;
        public static readonly string getCredentialById;
        public static readonly string newCredential;
        public static readonly string updateCredential;
        public static readonly string deleteCredential;
        public static readonly string getManagementsUsingCredential;
        public static readonly string getUsedMgmDeviceTypes;
        public static readonly string getManagementById;
        public static readonly string getGatewayRulebaseLinks;
        public static readonly string getMgmIdsBySuperMgmId;


        static DeviceQueries()
        {
            try
            {
                getDevicesByManagement = GetQueryText("device/getDevicesByManagement.graphql");
                getAllDevicesByManagement = GetQueryText("device/getAllDevicesByManagement.graphql");
                getManagementsForRulebaseReporting = GetQueryText("device/getManagementsForRulebaseReporting.graphql");
                getDevicesByManagementOrSuperMgm = GetQueryText("device/getDevicesByManagementOrSuperMgm.graphql");
                getManagementNames = GetQueryText("device/getManagementNames.graphql");
                getAllManagementNames = GetQueryText("device/getAllManagementNames.graphql");
                getManagementsDetails = GetQueryText("device/getManagementsDetails.graphql")
                                        + GetQueryText("device/fragments/subManagements.graphql")
                                        + GetQueryText("device/fragments/managementDetails.graphql")
                                        + GetQueryText("device/fragments/deviceTypeDetails.graphql")
                                        + GetQueryText("device/fragments/importCredentials.graphql");
                getManagementDetailsWithoutSecrets = GetQueryText("device/getManagementDetailsWithoutSecrets.graphql")
                                        + GetQueryText("device/fragments/managementDetailsWithoutSecrets.graphql")
                                        + GetQueryText("device/fragments/deviceTypeDetails.graphql")
                                        + GetQueryText("device/fragments/importCredentialsWithoutSecrets.graphql");
                getManagementHierarchy = GetQueryText("device/getManagementHierarchy.graphql")
                                        + GetQueryText("device/fragments/deviceTypeDetails.graphql");
                getManagementsWithRulebases = GetQueryText("device/getManagementsWithRulebases.graphql");
                getDeviceTypeDetails = GetQueryText("device/getDeviceTypeDetails.graphql")
                                        + GetQueryText("device/fragments/deviceTypeDetails.graphql");
                newManagement = GetQueryText("device/newManagement.graphql");
                updateManagement = GetQueryText("device/updateManagement.graphql");
                updateManagementUid = GetQueryText("device/updateManagementUid.graphql");
                updateManagementUids = GetQueryText("device/updateManagementUids.graphql");
                changeManagementState = GetQueryText("device/changeManagementState.graphql");
                deleteManagement = GetQueryText("device/deleteManagement.graphql");
                getDeviceDetails = GetQueryText("device/getDeviceDetails.graphql")
                                    + GetQueryText("device/fragments/deviceDetails.graphql")
                                    + GetQueryText("device/fragments/deviceTypeDetails.graphql");
                getImplementationTaskGatewayTarget = GetQueryText("device/getImplementationTaskGatewayTarget.graphql");
                getDevicesWithRulebaseLinks = GetQueryText("device/getDevicesWithRulebaseLinks.graphql");
                newDevice = GetQueryText("device/newDevice.graphql");
                updateDevice = GetQueryText("device/updateDevice.graphql");
                updateGatewayUid = GetQueryText("device/updateGatewayUid.graphql");
                getGatewayId = GetQueryText("device/getGatewayId.graphql");
                changeDeviceState = GetQueryText("device/changeDeviceState.graphql");
                deleteDevice = GetQueryText("device/deleteDevice.graphql");

                getCredentials = GetQueryText("device/getCredentials.graphql")
                                    + GetQueryText("device/fragments/importCredentials.graphql");
                getCredentialsWithoutSecrets = GetQueryText("device/getCredentialsWithoutSecrets.graphql")
                                    + GetQueryText("device/fragments/importCredentialsWithoutSecrets.graphql");
                getCredentialById = GetQueryText("device/getCredentialById.graphql")
                                    + GetQueryText("device/fragments/importCredentials.graphql");
                newCredential = GetQueryText("device/newCredential.graphql");
                updateCredential = GetQueryText("device/updateCredential.graphql");
                deleteCredential = GetQueryText("device/deleteCredential.graphql");
                getManagementsUsingCredential = GetQueryText("device/getManagementsUsingCredential.graphql");
                getUsedMgmDeviceTypes = GetQueryText("device/getUsedMgmDeviceTypes.graphql");
                getGatewayRulebaseLinks = GetQueryText("device/getGatewayRulebaseLinks.graphql");
                getManagementById = GetQueryText("device/getManagementById.graphql")
                    + GetQueryText("device/fragments/subManagements.graphql")
                    + GetQueryText("device/fragments/managementDetails.graphql")
                    + GetQueryText("device/fragments/deviceTypeDetails.graphql")
                    + GetQueryText("device/fragments/importCredentials.graphql");
                getMgmIdsBySuperMgmId = GetQueryText("device/getMgmIdsBySuperMgmId.graphql");
            }
            catch (Exception exception)
            {
                Log.WriteError("Initialize DeviceQueries", "Api DeviceQueries could not be loaded.", exception);
#if RELEASE
                Environment.Exit(-1);
#else
                throw;
#endif
            }
        }
    }
}
