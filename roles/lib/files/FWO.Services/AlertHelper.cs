using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FWO.Services
{
    public static class AlertHelper
    {
        public struct AdditionalAlertData
        {
            public int? MgmtId { get; set; }
            public object? JsonData { get; set; }
            public int? DevId { get; set; }
            public long? RefAlertId { get; set; }
            public int UserId { get; set; }
            public bool CompareDesc { get; set; }
            public string[]? RelatedDescriptions { get; set; }
            public bool CompareTitle { get; set; }
        }

        public static async Task LogErrorsWithAlert(ApiConnection apiConnection, GlobalConfig globalConfig, int severity, string title, string source, AlertCode alertCode, Exception exc)
        {
            try
            {
                Log.WriteError(title, "Ran into exception: ", exc);
                string titletext = $"Error encountered while trying {title}";
                await AddLogEntry(apiConnection, severity, title, globalConfig.GetText("ran_into_exception") + exc.Message, source);
                await SetAlert(apiConnection, title, titletext, source, alertCode, new AdditionalAlertData());
            }
            catch (Exception exception)
            {
                Log.WriteError(title, "something went really wrong", exception);
            }
        }

        public static async Task AddLogEntry(ApiConnection apiConnection, int severity, string cause, string description, string source, int? mgmtId = null)
        {
            try
            {
                var Variables = new
                {
                    source,
                    discoverUser = 0,
                    severity,
                    suspectedCause = cause,
                    description,
                    mgmId = mgmtId,
                    devId = (int?)null,
                    importId = (long?)null,
                    objectType = (string?)null,
                    objectName = (string?)null,
                    objectUid = (string?)null,
                    ruleUid = (string?)null,
                    ruleId = (long?)null
                };
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(MonitorQueries.addLogEntry, Variables)).ReturnIds;
                if (returnIds == null)
                {
                    Log.WriteError("Write Log", "Log could not be written to database");
                }
            }
            catch (Exception exc)
            {
                Log.WriteError("Write Log", "Could not write log: ", exc);
            }
        }

        public static async Task<long?> SetAlert(ApiConnection apiConnection, string title, string description, string source, AlertCode alertCode,
            AdditionalAlertData additionalAlertData)
        {
            long? alertId = null;
            additionalAlertData.JsonData = RedactSecrets(additionalAlertData.JsonData);
            try
            {
                List<Alert> openAlerts = await apiConnection.SendQueryAsync<List<Alert>>(MonitorQueries.getOpenAlerts);
                var Variables = new
                {
                    source,
                    userId = additionalAlertData.UserId,
                    title,
                    description,
                    mgmId = additionalAlertData.MgmtId,
                    devId = additionalAlertData.DevId,
                    alertCode = (int)alertCode,
                    jsonData = additionalAlertData.JsonData,
                    refAlert = additionalAlertData.RefAlertId
                };
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(MonitorQueries.addAlert, Variables)).ReturnIds;
                if (returnIds != null)
                {
                    // Acknowledge older alert for same problem
                    alertId = returnIds[0].NewIdLong;
                    IEnumerable<Alert> existingAlerts = openAlerts.Where(x => x.AlertCode == alertCode
                        && (x.ManagementId == additionalAlertData.MgmtId || (x.ManagementId == null && additionalAlertData.MgmtId == null))
                        && (additionalAlertData.UserId == 0 || x.UserId == additionalAlertData.UserId)
                        && (!additionalAlertData.CompareDesc || x.Description == description
                            || additionalAlertData.RelatedDescriptions?.Contains(x.Description ?? "") == true)
                        && (!additionalAlertData.CompareTitle || x.Title == title));
                    // Failure alerts may have several related descriptions; other alerts retain the original one-match behavior.
                    foreach (Alert existingAlert in additionalAlertData.RelatedDescriptions == null ? existingAlerts.Take(1) : existingAlerts)
                    {
                        await AcknowledgeAlert(apiConnection, existingAlert.Id, additionalAlertData.UserId);
                    }
                }
                else
                {
                    Log.WriteError("Write Alert", "Log could not be written to database");
                }
                LogAlert(title, description, source, alertCode, additionalAlertData.MgmtId, additionalAlertData.JsonData, additionalAlertData.DevId);
            }
            catch (Exception exc)
            {
                Log.WriteError("Write Alert", $"Could not write Alert for {source}: ", exc);
                LogAlert(title, description, source, alertCode, additionalAlertData.MgmtId, additionalAlertData.JsonData, additionalAlertData.DevId);
            }
            return alertId;
        }

        public static async Task AcknowledgeAlert(ApiConnection apiConnection, long alertId, int ackUser = 0)
        {
            try
            {
                var Variables = new
                {
                    id = alertId,
                    ackUser,
                    ackTime = DateTime.UtcNow
                };
                await apiConnection.SendQueryAsync<ReturnId>(MonitorQueries.acknowledgeAlert, Variables);
            }
            catch (Exception exception)
            {
                Log.WriteError("Acknowledge Alert", $"Could not acknowledge alert for {alertId}: ", exception);
            }
        }

        public static async Task<int> AcknowledgeAllOpenAlerts(ApiConnection apiConnection, int ackUser = 0)
        {
            try
            {
                var Variables = new
                {
                    ackUser,
                    ackTime = DateTime.UtcNow
                };
                return (await apiConnection.SendQueryAsync<ReturnId>(MonitorQueries.acknowledgeAllOpenAlerts, Variables)).AffectedRows;
            }
            catch (Exception exception)
            {
                Log.WriteError("Acknowledge Alerts", $"Could not acknowledge all open alerts: ", exception);
            }
            return -1;
        }

        /// <summary>
        /// Masks secret-bearing properties in alert data given as JSON text, before it is stored or logged.
        /// </summary>
        /// <remarks>
        /// Callers such as the autodiscovery pass serialized objects as text. Other data is returned unchanged;
        /// <see cref="LogAlert"/> masks it again after serializing.
        /// </remarks>
        /// <param name="jsonData">The additional alert data.</param>
        /// <returns>The alert data with secret values masked.</returns>
        private static object? RedactSecrets(object? jsonData)
        {
            return jsonData is string jsonText ? JsonSecretRedactor.Redact(jsonText) : jsonData;
        }

        private static void LogAlert(string title, string description, string source, AlertCode alertCode, int? mgmtId, object? jsonData, int? devId)
        {
            string? mgmtIdString = mgmtId?.ToString() ?? "";
            string? devIdString = devId?.ToString() ?? "";
            string jsonString = jsonData != null ? JsonSecretRedactor.Redact(JsonSerializer.Serialize(jsonData)) : "";
            Log.WriteAlert($"source: \"{source}\"", $"userId: \"0\", title: \"{title}\", description: \"{description}\", " +
                $"mgmId: \"{mgmtIdString}\", devId: \"{devIdString}\", jsonData: \"{jsonString}\", alertCode: \"{alertCode}\"");
        }
    }
}
