using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Logging;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Part of the variance analysis comparing and requesting the time objects of connections. Time objects are only
    /// compared and requested on managements that write them (Check Point), and only while time objects are switched on
    /// (<c>modTimeObjects</c>); requests are only built in the fully integrated mode. A rule implements the time of its
    /// connection if it has exactly the time object of the connection, or, for a connection without time object, no time
    /// object FWO created: a time object set on the rule by hand is only noted, never removed, as that would widen the
    /// access. A connection with a time object is not requested while time objects are not requested (switched off or
    /// not fully integrated), nor on managements that do not write time objects or hand rules to an external ticket system.
    /// </summary>
    public partial class ModellingVarianceAnalysis
    {
        private const string kAnyTime = "Any";
        private const string kAllNames = "%";
        private const int kSecondsPerMinute = 60;

        private HashSet<string> modelledTimeObjectNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, List<TimeObject>> prodTimeObjects = [];

        /// <summary>Whether time objects of connections are compared.</summary>
        private bool UsesTimeObjects => userConfig.ModTimeObjects;

        /// <summary>Whether time objects of connections are requested.</summary>
        private bool RequestsTimeObjects => ModellingTimeObjectHandler.Offered(userConfig);

        /// <summary>Whether time objects are written to the management (Check Point).</summary>
        private static bool WritesTimeObjects(Management mgt) => FirewallVendors.WritesTimeObjects(mgt.DeviceType.Id);

        /// <summary>Loads the names of all modelled time objects, which tell the time objects FWO created from foreign ones.</summary>
        private async Task LoadModelledTimeObjectNames()
        {
            modelledTimeObjectNames = new(StringComparer.OrdinalIgnoreCase);
            prodTimeObjects.Clear();
            if (!UsesTimeObjects)
            {
                return;
            }
            List<ModellingTimeObject> timeObjects = await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsByName,
                new { pattern = kAllNames });
            timeObjects.ForEach(timeObject => modelledTimeObjectNames.Add(timeObject.Name));
        }

        /// <summary>The names of the time objects of a rule, without the "any" time that means no restriction.</summary>
        private static List<string> RuleTimeNames(Rule rule) =>
            [.. rule.RuleTimes.Select(ruleTime => ruleTime.TimeObj?.Name).OfType<string>()
                .Where(name => !name.Equals(kAnyTime, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

        /// <summary>The time object a connection is limited by; null if it is valid at all times.</summary>
        private static ModellingTimeObject? TimeObjectOf(ModellingConnection conn) => conn.TimeObjectId == null ? null : conn.TimeObject;

        /// <summary>
        /// Whether the time of the rule implements the time object of the connection; always true where time objects are
        /// not compared. A foreign time object on a rule of a connection without time object is only noted.
        /// </summary>
        private bool IsTimePartImplementation(Rule rule, ModellingConnection conn, Management mgt)
        {
            if (!UsesTimeObjects || !WritesTimeObjects(mgt))
            {
                return true;
            }
            List<string> ruleTimes = RuleTimeNames(rule);
            ModellingTimeObject? timeObject = TimeObjectOf(conn);
            if (timeObject == null)
            {
                if (ruleTimes.Count > 0 && !ruleTimes.Any(modelledTimeObjectNames.Contains))
                {
                    Log.WriteInfo(kLogCategory, $"Rule {rule.Uid} of connection {conn.Id} has the time objects {string.Join(", ", ruleTimes)}, " +
                        "which the connection does not model; they are kept.");
                }
                return !ruleTimes.Any(modelledTimeObjectNames.Contains);
            }
            return ruleTimes.Count == 1 && ruleTimes[0].Equals(timeObject.Name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether the connection may be requested on the management: a connection with a time object is only requested
        /// where its time is requested as well, i.e. with time objects switched on in the fully integrated mode, and on
        /// managements that write time objects and do not hand rules to an external ticket system. Elsewhere its time
        /// restriction would be lost, so nothing of it is requested there, neither rules nor objects.
        /// </summary>
        private bool IsRequestableWithTimeObject(ModellingConnection conn, Management mgt)
        {
            ModellingTimeObject? timeObject = TimeObjectOf(conn);
            if (conn.IsInterface || timeObject == null
                || (RequestsTimeObjects && WritesTimeObjects(mgt) && !SettingsOf(mgt).UsesExternalTicketSystem(true)))
            {
                return true;
            }
            Log.WriteInfo(kLogCategory, $"Connection {conn.Id} is not requested on management {mgt.Name}: its time object {timeObject.Name} " +
                "cannot be requested or written there.");
            return false;
        }

        /// <summary>
        /// Adds the time element of the connection to the request elements and requests its time object on the management
        /// where it is missing or differs; see <see cref="IsRequestableWithTimeObject"/> for managements that cannot write it.
        /// </summary>
        private async Task AnalyseTimeObjectForRequest(ModellingConnection conn, Management mgt)
        {
            ModellingTimeObject? timeObject = TimeObjectOf(conn);
            if (!RequestsTimeObjects || conn.IsInterface || timeObject == null || !WritesTimeObjects(mgt))
            {
                return;
            }
            TimeZoneInfo zone = FwoTime.Resolve(SettingsOf(mgt).ManagementTimeZone, userConfig.InstallationZone());
            WfReqElement timeElement = new()
            {
                RequestAction = RequestAction.create.ToString(),
                Field = ElemFieldType.time.ToString(),
                Name = timeObject.Name,
                StartTime = timeObject.StartInstant(zone),
                EndTime = timeObject.EndInstant(zone)
            };
            await RequestTimeObject(timeElement, mgt);
            ReqElements.Add(timeElement);
        }

        /// <summary>
        /// Requests the time object on the management: created if it is missing, changed if its period differs. A change
        /// applies to all rules using the time object, so the task names them.
        /// </summary>
        private async Task RequestTimeObject(WfReqElement timeElement, Management mgt)
        {
            string name = timeElement.Name ?? "";
            string createTitle = userConfig.GetText("new_time_object") + name;
            string modifyTitle = userConfig.GetText("change_time_object") + name;
            if (IsRequested(TaskList, createTitle, mgt) || IsRequested(TaskList, modifyTitle, mgt))
            {
                return;
            }
            TimeObject? prodTimeObject = (await ProdTimeObjects(mgt)).FirstOrDefault(prod => prod.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (prodTimeObject == null)
            {
                TaskList.Add(TimeObjectTask(WfTaskType.object_create, createTitle, new WfReqElement(timeElement), mgt, null));
            }
            else if (!SameInstant(prodTimeObject.StartTime, timeElement.StartTime) || !SameInstant(prodTimeObject.EndTime, timeElement.EndTime))
            {
                WfReqElement changedElement = new(timeElement) { RequestAction = RequestAction.modify.ToString(), TimeObjId = prodTimeObject.Id };
                TaskList.Add(TimeObjectTask(WfTaskType.object_modify, modifyTitle, changedElement, mgt, AffectedRulesComment(name, mgt)));
            }
        }

        private static WfReqTask TimeObjectTask(WfTaskType taskType, string title, WfReqElement element, Management mgt, string? comment)
        {
            return new()
            {
                Title = title,
                TaskType = taskType.ToString(),
                RequestAction = taskType == WfTaskType.object_create ? RequestAction.create.ToString() : RequestAction.modify.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = [element],
                Comments = comment == null ? [] : [new() { Comment = new() { CommentText = comment } }]
            };
        }

        /// <summary>A note naming the rules a change of the time object applies to.</summary>
        private string AffectedRulesComment(string timeObjectName, Management mgt)
        {
            List<string> ruleNames = [.. allModelledRules.GetValueOrDefault(mgt.Id, [])
                .Where(rule => RuleTimeNames(rule).Contains(timeObjectName, StringComparer.OrdinalIgnoreCase))
                .Select(rule => string.IsNullOrWhiteSpace(rule.Name) ? rule.Uid ?? "" : rule.Name)];
            return userConfig.GetText("time_object_change_affects") + (ruleNames.Count == 0 ? "-" : string.Join(", ", ruleNames));
        }

        /// <summary>
        /// The time elements a rule change gets in addition to the time element of the connection: the time objects of the
        /// rule the connection does not model are removed. Without time object of the connection only the time objects FWO
        /// created are removed, foreign ones are kept (unchanged), so the rule is never widened by a removed restriction
        /// FWO did not set. Without a time object FWO created on the rule its time is not changed at all.
        /// </summary>
        private List<WfReqElement> RuleTimeElements(Rule rule, ModellingConnection conn, Management mgt)
        {
            if (!RequestsTimeObjects || !WritesTimeObjects(mgt))
            {
                return [];
            }
            string? modelledName = TimeObjectOf(conn)?.Name;
            List<string> ruleTimes = RuleTimeNames(rule);
            if (modelledName == null && !ruleTimes.Any(modelledTimeObjectNames.Contains))
            {
                return [];
            }
            return [.. ruleTimes
                .Where(name => !name.Equals(modelledName, StringComparison.OrdinalIgnoreCase))
                .Select(name => new WfReqElement
                {
                    RequestAction = modelledName == null && !modelledTimeObjectNames.Contains(name) ? RequestAction.unchanged.ToString() : RequestAction.delete.ToString(),
                    Field = ElemFieldType.time.ToString(),
                    Name = name
                })];
        }

        /// <summary>The imported time objects of the management that connections use, loaded once per management.</summary>
        private async Task<List<TimeObject>> ProdTimeObjects(Management mgt)
        {
            if (!prodTimeObjects.TryGetValue(mgt.Id, out List<TimeObject>? timeObjects))
            {
                timeObjects = await apiConnection.SendQueryAsync<List<TimeObject>>(ModellingQueries.getManagementTimeObjects,
                    new { mgmId = mgt.Id, names = modelledTimeObjectNames.ToList() });
                prodTimeObjects[mgt.Id] = timeObjects;
            }
            return timeObjects;
        }

        /// <summary>Whether two instants are equal to the minute, the precision of firewall time objects; two missing ones are equal.</summary>
        private static bool SameInstant(DateTime? first, DateTime? second)
        {
            if (first == null || second == null)
            {
                return first == null && second == null;
            }
            return Math.Abs((FwoTime.Utc(first.Value) - FwoTime.Utc(second.Value)).TotalSeconds) < kSecondsPerMinute;
        }
    }
}
