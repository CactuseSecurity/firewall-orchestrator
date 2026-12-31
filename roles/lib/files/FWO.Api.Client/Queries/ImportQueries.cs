using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    public class ImportQueries : Queries
    {

        public static readonly string deleteImport;
        public static readonly string rollbackImport;
        public static readonly string rollbackImportDataFields;
        public static readonly string deleteLatestConfigOfManagement;
        public static readonly string getLastImport;
        public static readonly string getIncompleteImport;
        public static readonly string getImportIdsByManagement;
        public static readonly string getMaxImportId;
        public static readonly string addImportForOwner;
        public static readonly string addImportForRuleOwner;
        public static readonly string addImportForLog;
        public static readonly string completeLogImport;
        public static readonly string updateImportControlForRuleOwnerFull;
        public static readonly string updateImportControlForRuleOwnerInc;
        public static readonly string getPendingRuleOwnerImports;
        public static readonly string getRunningRuleOwnerRebuild;
        public static readonly string getPendingRuleAffectingImports;
        public static readonly string getLatestSuccessfulImports;
        public static readonly string getManagementsForRuleHitImport;
        public static readonly string addRuleHitImportRequests;

        static ImportQueries()
        {
            try
            {
                deleteImport = GetQueryText("import/deleteImport.graphql");
                // one document, so hasura rolls back the data and deletes the import_control rows in a single transaction
                rollbackImportDataFields = GetQueryText("import/fragments/rollbackImportDataFields.graphql");
                rollbackImport = GetQueryText("import/rollbackImport.graphql") + rollbackImportDataFields;
                deleteLatestConfigOfManagement = GetQueryText("import/deleteLatestConfigOfManagement.graphql");
                getLastImport = GetQueryText("import/getLastImport.graphql");
                getIncompleteImport = GetQueryText("import/getIncompleteImport.graphql");
                getImportIdsByManagement = GetQueryText("import/getImportIdsByManagement.graphql");
                getMaxImportId = GetQueryText("import/getMaxImportId.graphql");
                addImportForOwner = GetQueryText("import/addImportForOwner.graphql");
                addImportForRuleOwner = GetQueryText("import/addImportForRuleOwner.graphql");
                addImportForLog = GetQueryText("import/addImportForLog.graphql");
                completeLogImport = GetQueryText("import/completeLogImport.graphql");
                updateImportControlForRuleOwnerFull = GetQueryText("import/updateImportControlForRuleOwnerFull.graphql");
                getPendingRuleOwnerImports = GetQueryText("import/getPendingRuleOwnerImports.graphql");
                getRunningRuleOwnerRebuild = GetQueryText("import/getRunningRuleOwnerRebuild.graphql");
                getPendingRuleAffectingImports = GetQueryText("import/getPendingRuleAffectingImports.graphql");
                getLatestSuccessfulImports = GetQueryText("import/getLatestSuccessfulImports.graphql");
                getManagementsForRuleHitImport = GetQueryText("import/getManagementsForRuleHitImport.graphql");
                addRuleHitImportRequests = GetQueryText("import/addRuleHitImportRequests.graphql");
                updateImportControlForRuleOwnerInc = GetQueryText("import/updateImportControlForRuleOwnerInc.graphql");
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
