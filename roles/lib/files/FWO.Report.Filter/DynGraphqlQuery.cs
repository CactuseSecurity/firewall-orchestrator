using FWO.Report.Filter.Ast;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Report;
using FWO.Data.Workflow;
using System.Text.RegularExpressions;
using System.Text.Json;
using FWO.Logging;
using FWO.Basics;


namespace FWO.Report.Filter
{
    public partial class DynGraphqlQuery(string rawInput)
    {
        public string RawFilter { get; private set; } = rawInput;
        public int parameterCounter { get; set; } = 0;
        public Dictionary<string, object> QueryVariables { get; set; } = [];
        public string FullQuery { get; set; } = "";
        public string StandardRulesStructureQuery { get; set; } = "";
        public string StandardRulesPageQuery { get; set; } = "";
        public string RulebaseLinkWhereStatement { get; set; } = "";
        public string NatRulebaseLinkWhereStatement { get; set; } = "";
        public string RuleWhereStatement { get; set; } = "";
        public string NwObjWhereStatement { get; set; } = "";
        public string SvcObjWhereStatement { get; set; } = "";
        public string UserObjWhereStatement { get; set; } = "";
        public string ConnectionWhereStatement { get; set; } = "";
        public string OwnerWhereStatement { get; set; } = "";
        public string OpenRuleBaseTable { get; set; } = $@" rulebase_links (";
        public string OpenRulesTable { get; set; } = $@" rules (";
        public string OpenChangeLogRulesTable { get; set; } = "changelog_rules(";
        public List<string> QueryParameters { get; set; } =
        [
            " $limit: Int ",
            " $offset: Int ",
            " $active: Boolean ",
        ];

        public string ReportTimeString { get; set; } = "";
        public List<int> RelevantManagementIds { get; set; } = [];
        public bool ManagementRulebaseView { get; set; }
        public List<int> SelectedRulebaseIds { get; set; } = [];
        public List<WfTaskType> WorkflowTaskTypes { get; set; } = [];
        public List<int> WorkflowStateIds { get; set; } = [];
        public string WorkflowPhase { get; set; } = "";
        public WorkflowReferenceDate? WorkflowReferenceDateFilter { get; set; }

        public ReportType ReportType { get; set; } = ReportType.Rules;
        public FwoOwner? SelectedOwner { get; set; }
        public const string fullTimeFormat = "yyyy-MM-dd HH:mm:ss";
        public const string dateFormat = "yyyy-MM-dd";
        public const int layerRecursionLevel = 2;

        const string mgmtWhereString = $@"where: {{ hide_in_gui: {{_eq: false }}
                                        mgm_id: {{_in: $mgmId }}
                                        stm_dev_typ: {{dev_typ_is_multi_mgmt: {{_eq: false}} is_pure_routing_device: {{_eq: false}} }}
                                        }} order_by: {{ mgm_name: asc }}";

        const string devWhereStringStart = $@"where: {{ hide_in_gui: {{_eq: false }},
                                        stm_dev_typ: {{is_pure_routing_device:{{_eq:false}} }}";
        const string devWhereStringEnd = $@"}} order_by: {{ dev_name: asc }}";
        const string devWhereStringDefault = devWhereStringStart + devWhereStringEnd;

        const string limitOffsetString = $@"limit: $limit
                                        offset: $offset ";


        public static DynGraphqlQuery GenerateQuery(ReportTemplate filter, AstNode? ast, FWO.Config.Api.UserConfig? userConfig = null)
        {
            DynGraphqlQuery query = new(filter.Filter)
            {
                UserZone = userConfig?.DisplayZone() ?? TimeZoneInfo.Utc,
                InstallationZone = userConfig?.InstallationZone() ?? TimeZoneInfo.Utc
            };
            query.ManagementRulebaseView = filter.ReportParams.IsManagementRulebaseView();
            ConstructWhereStatements(query, filter, ast);
            if (((ReportType)filter.ReportParams.ReportType).IsResolvedReport() || (ReportType)filter.ReportParams.ReportType == ReportType.AppRules)
            {
                filter.Detailed = true;
            }
            ConstructFullQuery(query, filter);
            OverwriteMissingTenantFilters(ref query, filter);
            query.FullQuery = RemoveUnnecessaryWhitespaces(query.FullQuery);
            return query;
        }

        private static string RemoveUnnecessaryWhitespaces(string queryString)
        {
            string pattern = @"\n";
            TimeSpan timeout = TimeSpan.FromSeconds(1);
            string cleanQuery = Regex.Replace(queryString, pattern, "", RegexOptions.None, timeout);
            pattern = @"\s+";
            return Regex.Replace(cleanQuery, pattern, " ", RegexOptions.None, timeout);
        }

        private static void ConstructWhereStatements(DynGraphqlQuery query, ReportTemplate filter, AstNode? ast)
        {
            query.RuleWhereStatement += "_and: [";
            query.ConnectionWhereStatement += "_and: [";
            query.OwnerWhereStatement += "_and: [";

            SetFixedFilters(ref query, filter);

            query.RuleWhereStatement += "{";
            query.ConnectionWhereStatement += "{";
            query.OwnerWhereStatement += "{";

            string ruleBeforeExtract = query.RuleWhereStatement;

            ast?.Extract(ref query, (ReportType)filter.ReportParams.ReportType);

            if (((ReportType)filter.ReportParams.ReportType).IsChangeReport())
            {
                string astRuleFilter = query.RuleWhereStatement.Substring(ruleBeforeExtract.Length).Trim();
                query.RuleWhereStatement = ruleBeforeExtract;

                if (string.IsNullOrWhiteSpace(astRuleFilter))
                {
                    query.RuleWhereStatement += "_or: [{ rule: {} }, { ruleByOldRuleId: {} }]";
                }
                else
                {
                    query.RuleWhereStatement +=
                        "_or: [" +
                        "{ rule: { " + astRuleFilter + " } }, " +
                        "{ ruleByOldRuleId: { " + astRuleFilter + " } }" +
                        "]";
                }
            }

            query.RuleWhereStatement += "}] ";
            query.ConnectionWhereStatement += "}] ";
            query.OwnerWhereStatement += "}] ";
        }

        private static string ConstructStatisticsQuery(DynGraphqlQuery query, string paramString)
        {
            var insertIndex = query.RuleWhereStatement.LastIndexOf(']');
            var unusedRulesWhereStatement = insertIndex >= 0
                ? query.RuleWhereStatement.Insert(insertIndex, ", {rule_metadatum: { rule_last_hit: { _is_null: true }}}")
                : query.RuleWhereStatement;
            return $@"
                query statisticsReport ({paramString})
                {{
                    management({mgmtWhereString})
                    {{
                        name: mgm_name
                        id: mgm_id
                        objects_aggregate(where: {{ {query.NwObjWhereStatement} }}) {{ aggregate {{ count }} }}
                        services_aggregate(where: {{ {query.SvcObjWhereStatement} }}) {{ aggregate {{ count }} }}
                        usrs_aggregate(where: {{ {query.UserObjWhereStatement} }}) {{ aggregate {{ count }} }}
                        rules_aggregate(where: {{ {query.RuleWhereStatement} }}) {{ aggregate {{ count }} }}
                        unusedRules_Count: rules_aggregate(where: {{ {unusedRulesWhereStatement}}}) {{ aggregate {{ count }} }}
                        devices( {devWhereStringDefault} )
                        {{
                            name: dev_name
                            id: dev_id
                            rules_aggregate: rule_enforced_on_gateways_aggregate(where: {{ {query.RulebaseLinkWhereStatement} rule: {{ {query.RuleWhereStatement} }} }}) {{ aggregate {{ count }} }}
                            unusedRules_Count: rule_enforced_on_gateways_aggregate(where: {{ {query.RulebaseLinkWhereStatement} rule: {{ {unusedRulesWhereStatement} }} }}) {{ aggregate {{ count }} }}
                        }}
                    }}
                }}";
            //TODO: show number of rulebase links per gateway ?
        }

        private static string ConstructRecertQuery(DynGraphqlQuery query, string paramString)
        {
            return $@"
                {RecertQueries.ruleOpenRecertFragments}
                query rulesCertReport({paramString})
                {{
                    management({mgmtWhereString})
                    {{
                        id: mgm_id
                        name: mgm_name
                        devices({devWhereStringDefault})
                        {{
                            id: dev_id
                            name: dev_name
                            rulebase_links(where: {{ {query.RulebaseLinkWhereStatement} }})
                            {{
                                linkType: stm_link_type  {{
                                    name
                                    id
                                }}
                                link_type
                                is_initial
                                is_global
                                is_section
                                gw_id
                                from_rule_id
                                from_rulebase_id
                                to_rulebase_id
                                created
                                removed
                            }}
                        }}
                        rulebases {{
                            id
                            uid
                            name
                            {query.OpenRulesTable}
                                where: {{
                                    rule_metadatum: {{ recertifications_aggregate: {{ count: {{ filter: {{ _and: [{{owner: $ownerWhere}}, {{recert_date: {{_is_null: true}}}}, {{next_recert_date: {{_lte: $refdate1}}}}]}}, predicate: {{_gt: 0}}}}}}}}
                                    active:{{ _eq:true }}
                                    {query.RuleWhereStatement}
                                }}
                                {limitOffsetString}
                                order_by: {{ rule_num_numeric: asc }}
                            )
                            {{
                                mgm_id: mgm_id
                                ...ruleOpenCertOverview
                            }}
                        }}
                    }}
                }}";
        }

        private static string ConstructNatRulesQuery(DynGraphqlQuery query, string paramString, ReportTemplate filter)
        {
            return $@"
                {(filter.Detailed ? RuleQueries.natRuleDetailsForReportFragments : RuleQueries.natRuleOverviewFragments)}
                query natRulesReport ({paramString})
                {{
                    management({mgmtWhereString})
                    {{
                        id: mgm_id
                        uid: mgm_uid
                        name: mgm_name
                        devices ({RuleReportQueryBuilder.GetDeviceWhereFilter(filter.ReportParams.DeviceFilter)})
                        {{
                            id: dev_id
                            name: dev_name
                            uid: dev_uid
                            rulebase_links(where: {{ {query.NatRulebaseLinkWhereStatement} }})
                            {{
                                linkType: stm_link_type  {{
                                    name
                                    id
                                }}
                                link_type
                                is_initial
                                is_global
                                is_section
                                gw_id
                                from_rule_id
                                from_rulebase_id
                                to_rulebase_id
                                created
                                removed
                            }}
                        }}
                        rulebases {{
                            name
                            uid
                            id
                            {query.OpenRulesTable}
                                {limitOffsetString}
                                where: {{ nat_rule: {{_eq: true}}, ruleByXlateRule: {{}} {query.RuleWhereStatement} }}
                                order_by: {{ rule_num_numeric: asc }} )
                            {{
                                mgm_id: mgm_id
                                ...{(filter.Detailed ? "natRuleDetails" : "natRuleOverview")}
                            }}
                        }}
                    }}
                }}";
        }

        private static string ConstructConnectionsQuery(DynGraphqlQuery query, string paramString)
        {
            return $@"
                {ModellingQueries.connectionResolvedDetailsFragment}
                query getConnectionsResolved ({paramString})
                {{
                    modelling_connection (where: {{ {query.ConnectionWhereStatement} }} order_by: {{ is_interface: desc, common_service: desc, name: asc }})
                    {{
                        ...connectionResolvedDetails
                    }}
                }}";
        }

        private static string ConstructOwnerQuery(DynGraphqlQuery query, string paramString, ReportType reportType)
        {
            string orderBy = reportType == ReportType.OwnerRecertification ? "next_recert_date: desc, name: asc" : "name: asc";
            string ownerCreationHintProjection = reportType == ReportType.OwnerRecertification
                ? @"
                        changelog_owners(where: {change_action: {_eq: ""I""}}, order_by: {import_control: {stop_time: asc_nulls_last}, log_owner_id: asc}, limit: 1) {
                            change_action
                            import: import_control {
                                time: stop_time
                            }
                        }"
                : "";
            return $@"
                {OwnerQueries.ownerDetailsFragment}
                query getOwners ({paramString})
                {{
                    owner (where: {{ {query.OwnerWhereStatement} }} order_by: {{ {orderBy} }})
                    {{
                        ...ownerDetails
                        {ownerCreationHintProjection}
                    }}
                }}";
        }

        private static void ConstructFullQuery(DynGraphqlQuery query, ReportTemplate filter)
        {
            string paramString = string.Join(" ", query.QueryParameters.ToArray());

            switch ((ReportType)filter.ReportParams.ReportType)
            {
                case ReportType.Statistics:
                    query.FullQuery = Queries.Compact(ConstructStatisticsQuery(query, paramString));
                    break;

                case ReportType.Rules:
                    // The flat firewall_rule query cannot apply the get_rules_for_tenant functions,
                    // so tenant-filtered reports must use the legacy nested query.
                    if (filter.ReportParams.TenantFilter.IsActive)
                    {
                        query.FullQuery = Queries.Compact(RuleReportQueryBuilder.ConstructLegacyRulesQuery(query, paramString, filter));
                    }
                    else
                    {
                        query.StandardRulesStructureQuery = Queries.Compact(RuleReportQueryBuilder.ConstructStandardStructureQuery(query, filter));
                        query.StandardRulesPageQuery = Queries.Compact(RuleReportQueryBuilder.ConstructStandardPageQuery(query, paramString, filter));
                    }
                    break;

                case ReportType.ResolvedRules:
                case ReportType.ResolvedRulesTech:
                case ReportType.UnusedRules:
                case ReportType.AppRules:
                case ReportType.ComplianceReport:
                case ReportType.ComplianceDiffReport:
                case ReportType.RecertEventReport:
                    query.FullQuery = Queries.Compact(RuleReportQueryBuilder.ConstructLegacyRulesQuery(query, paramString, filter));
                    break;

                case ReportType.Recertification:
                    query.FullQuery = Queries.Compact(ConstructRecertQuery(query, paramString));
                    break;

                case ReportType.Changes:
                case ReportType.ResolvedChanges:
                case ReportType.ResolvedChangesTech:
                case ReportType.NatChanges:
                    query.FullQuery = Queries.Compact(ChangesReportQueryBuilder.ConstructChangesQuery(query, paramString, filter));
                    break;

                case ReportType.TicketReport:
                    query.FullQuery = Queries.Compact(ConstructTicketQuery(query, filter));
                    break;
                case ReportType.TicketChangeReport:
                    query.FullQuery = Queries.Compact(ConstructTicketChangesQuery(query, filter));
                    break;

                case ReportType.NatRules:
                    // The nested rulebases query cannot apply the get_rules_for_tenant function,
                    // so tenant-filtered reports must use the legacy nested query.
                    if (filter.ReportParams.TenantFilter.IsActive)
                    {
                        query.FullQuery = Queries.Compact(ConstructNatRulesQuery(query, paramString, filter));
                    }
                    else
                    {
                        query.StandardRulesStructureQuery = Queries.Compact(RuleReportQueryBuilder.ConstructNatStructureQuery(query, filter));
                        query.StandardRulesPageQuery = Queries.Compact(RuleReportQueryBuilder.ConstructNatPageQuery(query, paramString, filter));
                    }
                    break;

                case ReportType.Connections:
                case ReportType.VarianceAnalysis:
                case ReportType.RecertificationEvent:
                    query.FullQuery = Queries.Compact(ConstructConnectionsQuery(query, paramString));
                    break;

                case ReportType.OwnerRecertification:
                case ReportType.Owners:
                    query.FullQuery = Queries.Compact(ConstructOwnerQuery(query, paramString, (ReportType)filter.ReportParams.ReportType));
                    break;
            }
        }

        private static string ConstructTicketQuery(DynGraphqlQuery query, ReportTemplate filter)
        {
            InitializeTicketQuery(query, filter);
            return BuildTicketReportQuery("ticketReport", query.QueryParameters, BuildTicketFilters(query, filter));
        }

        private static string ConstructTicketChangesQuery(DynGraphqlQuery query, ReportTemplate filter)
        {
            InitializeTicketQuery(query, filter, true);
            List<string> ticketFilters = BuildTicketFilters(query, filter);
            ticketFilters.Add(BuildTicketReferenceDateFilter(ResolveWorkflowReferenceDate(query, filter.ReportParams.WorkflowFilter)));
            return BuildTicketReportQuery("ticketChangeReport", query.QueryParameters, ticketFilters);
        }

        private static void InitializeTicketQuery(DynGraphqlQuery query, ReportTemplate filter, bool includeTimeRange = false)
        {
            query.QueryParameters = [];
            query.QueryVariables = [];

            if (includeTimeRange)
            {
                query.QueryParameters.Add("$ticket_time_start: timestamptz ");
                query.QueryParameters.Add("$ticket_time_end: timestamptz ");
                (string ticketTimeStart, string ticketTimeEnd) = query.ResolveUtcRange(filter.ReportParams.TimeFilter);
                query.QueryVariables["ticket_time_start"] = ticketTimeStart;
                query.QueryVariables["ticket_time_end"] = ticketTimeEnd;
            }

            query.QueryParameters.Add("$task_types: [String!] ");
            query.QueryVariables["task_types"] = ResolveWorkflowTaskTypes(query, filter.ReportParams.WorkflowFilter).Select(taskType => taskType.ToString()).ToList();
        }

        private static List<string> BuildTicketFilters(DynGraphqlQuery query, ReportTemplate filter)
        {
            List<string> ticketFilters = ["{ reqtasks: { task_type: { _in: $task_types } } }"];
            List<int> stateIds = ResolveWorkflowStateIds(query, filter.ReportParams.WorkflowFilter);
            if (stateIds.Count > 0)
            {
                query.QueryParameters.Add("$state_ids: [Int!] ");
                query.QueryVariables["state_ids"] = stateIds;
                ticketFilters.Add("{ state_id: { _in: $state_ids } }");
            }

            if (!string.IsNullOrWhiteSpace(ResolveWorkflowPhase(query, filter.ReportParams.WorkflowFilter)))
            {
                query.QueryParameters.Add("$phase_lowest_input_state: Int! ");
                if (string.Equals(ResolveWorkflowPhase(query, filter.ReportParams.WorkflowFilter), GlobalConst.kClosed, StringComparison.OrdinalIgnoreCase))
                {
                    ticketFilters.Add("{ state_id: { _gte: $phase_lowest_input_state } }");
                }
                else
                {
                    query.QueryParameters.Add("$phase_lowest_end_state: Int! ");
                    ticketFilters.Add("{ state_id: { _gte: $phase_lowest_input_state, _lt: $phase_lowest_end_state } }");
                }
            }

            string? addInfoFilter = BuildTicketAddInfoFilter(query, filter.ReportParams.WorkflowFilter.AddInfoFilter);
            if (!string.IsNullOrWhiteSpace(addInfoFilter))
            {
                ticketFilters.Add(addInfoFilter);
            }

            return ticketFilters;
        }

        private static string BuildTicketReportQuery(string operationName, List<string> queryParameters, List<string> ticketFilters)
        {
            string paramString = string.Join(" ", queryParameters.ToArray());
            return $@"
                {RequestQueries.ticketDetailsReqTaskOverviewFragment}
                query {operationName} ({paramString})
                {{
                    request_ticket(
                        where: {{
                            _and: [
                                {string.Join(",", ticketFilters)}
                            ]
                        }},
                        order_by: {{ id: desc }}
                    ) {{
                        ...ticketDetailsReqTaskOverview
                    }}
                }}";
        }

        private static string BuildTicketReferenceDateFilter(WorkflowReferenceDate referenceDate)
        {
            return referenceDate switch
            {
                WorkflowReferenceDate.TicketCreation => "{ _and: [{ date_created: { _gte: $ticket_time_start } }, { date_created: { _lt: $ticket_time_end } }] }",
                WorkflowReferenceDate.TicketClosure => "{ _and: [{ date_completed: { _gte: $ticket_time_start } }, { date_completed: { _lt: $ticket_time_end } }] }",
                WorkflowReferenceDate.ApprovalOpened => "{ reqtasks: { approvals: { _and: [{ date_opened: { _gte: $ticket_time_start } }, { date_opened: { _lt: $ticket_time_end } }] } } }",
                WorkflowReferenceDate.Approved => "{ reqtasks: { approvals: { _and: [{ approval_date: { _gte: $ticket_time_start } }, { approval_date: { _lt: $ticket_time_end } }] } } }",
                WorkflowReferenceDate.TaskStart => "{ reqtasks: { _and: [{ start: { _gte: $ticket_time_start } }, { start: { _lt: $ticket_time_end } }] } }",
                WorkflowReferenceDate.TaskEnd => "{ reqtasks: { _and: [{ stop: { _gte: $ticket_time_start } }, { stop: { _lt: $ticket_time_end } }] } }",
                WorkflowReferenceDate.ImplementationStart => "{ reqtasks: { impltasks: { _and: [{ start: { _gte: $ticket_time_start } }, { start: { _lt: $ticket_time_end } }] } } }",
                WorkflowReferenceDate.ImplementationEnd => "{ reqtasks: { impltasks: { _and: [{ stop: { _gte: $ticket_time_start } }, { stop: { _lt: $ticket_time_end } }] } } }",
                WorkflowReferenceDate.AnyActivity => @"{
                    _or: [
                        { _and: [{ date_created: { _gte: $ticket_time_start } }, { date_created: { _lt: $ticket_time_end } }] },
                        { _and: [{ date_completed: { _gte: $ticket_time_start } }, { date_completed: { _lt: $ticket_time_end } }] },
                        { reqtasks: { _and: [{ start: { _gte: $ticket_time_start } }, { start: { _lt: $ticket_time_end } }] } },
                        { reqtasks: { _and: [{ stop: { _gte: $ticket_time_start } }, { stop: { _lt: $ticket_time_end } }] } },
                        { reqtasks: { impltasks: { _and: [{ start: { _gte: $ticket_time_start } }, { start: { _lt: $ticket_time_end } }] } } },
                        { reqtasks: { impltasks: { _and: [{ stop: { _gte: $ticket_time_start } }, { stop: { _lt: $ticket_time_end } }] } } },
                        { reqtasks: { approvals: { _and: [{ date_opened: { _gte: $ticket_time_start } }, { date_opened: { _lt: $ticket_time_end } }] } } },
                        { reqtasks: { approvals: { _and: [{ approval_date: { _gte: $ticket_time_start } }, { approval_date: { _lt: $ticket_time_end } }] } } }
                    ]
                }",
                _ => "{ _and: [{ date_created: { _gte: $ticket_time_start } }, { date_created: { _lt: $ticket_time_end } }] }"
            };
        }

        private static void SetFixedFilters(ref DynGraphqlQuery query, ReportTemplate reportParams)
        {
            ReportType reportType = (ReportType)reportParams.ReportParams.ReportType;
            if (reportType.IsDeviceRelatedReport())
            {
                query.QueryParameters.Add("$mgmId: [Int!] ");
            }

            // leave out all header texts
            if (reportType == ReportType.Statistics ||
                reportType == ReportType.Recertification ||
                (reportType.IsRuleReport() && !string.IsNullOrWhiteSpace(reportParams.Filter)))
            {
                query.RuleWhereStatement += "{rule_head_text: {_is_null: true}}, ";
            }
            SetTenantFilter(ref query, reportParams);
            if (reportType.IsDeviceRelatedReport())
            {
                if (query.ManagementRulebaseView)
                {
                    List<SelectedRulebase> selectedRulebases = reportParams.ReportParams.SelectedRulebases;
                    query.RelevantManagementIds = [.. selectedRulebases.Select(rulebase => rulebase.ManagementId).Distinct()];
                    query.SelectedRulebaseIds = [.. selectedRulebases.Select(rulebase => rulebase.RulebaseId).Distinct()];
                }
                else
                    SetDeviceFilter(ref query, reportParams.ReportParams.DeviceFilter);
                SetTimeFilter(ref query, reportParams.ReportParams.TimeFilter, reportType, reportParams.ReportParams.RecertFilter);
            }
            if (reportType == ReportType.Recertification)
            {
                SetRecertFilter(ref query, reportParams.ReportParams.RecertFilter);
            }
            if (reportType == ReportType.OwnerRecertification)
            {
                SetOwnerRecertFilter(ref query, reportParams.ReportParams.ModellingFilter, reportParams.ReportParams.RecertFilter);
            }
            if (reportType == ReportType.Owners)
            {
                SetOwnerListFilter(ref query, reportParams.ReportParams.OwnerFilter);
            }
            if (reportType == ReportType.UnusedRules)
            {
                SetUnusedFilter(ref query, reportParams.ReportParams.UnusedFilter);
            }
            if (reportType == ReportType.AppRules)
            {
                SetOwnerFilter(ref query, reportParams.ReportParams.ModellingFilter);
            }
            if (reportType.IsConnectionRelatedReport())
            {
                SetConnectionFilter(ref query, reportParams.ReportParams.ModellingFilter);
            }
            if (reportType == ReportType.RecertEventReport)
            {
                SetRuleRecertFilter(ref query, reportParams.ReportParams.ModellingFilter);
            }
        }

        private static List<WfTaskType> ResolveWorkflowTaskTypes(DynGraphqlQuery query, WorkflowFilter workflowFilter)
        {
            return query.WorkflowTaskTypes.Count > 0 ? query.WorkflowTaskTypes : workflowFilter.TaskTypes;
        }

        private static List<int> ResolveWorkflowStateIds(DynGraphqlQuery query, WorkflowFilter workflowFilter)
        {
            return query.WorkflowStateIds.Count > 0 ? query.WorkflowStateIds : workflowFilter.StateIds;
        }

        private static string ResolveWorkflowPhase(DynGraphqlQuery query, WorkflowFilter workflowFilter)
        {
            return string.IsNullOrWhiteSpace(query.WorkflowPhase) ? workflowFilter.Phase : query.WorkflowPhase;
        }

        private static WorkflowReferenceDate ResolveWorkflowReferenceDate(DynGraphqlQuery query, WorkflowFilter workflowFilter)
        {
            return query.WorkflowReferenceDateFilter ?? workflowFilter.ReferenceDate;
        }

        private static string? BuildTicketAddInfoFilter(DynGraphqlQuery query, AddInfoFilter addInfoFilter)
        {
            if (string.IsNullOrWhiteSpace(addInfoFilter.Name))
            {
                return null;
            }

            return addInfoFilter.Mode switch
            {
                AddInfoFilterMode.not_existing => BuildTicketAddInfoExistsFilter(query, addInfoFilter.Name, negate: true),
                AddInfoFilterMode.existing => BuildTicketAddInfoExistsFilter(query, addInfoFilter.Name, negate: false),
                AddInfoFilterMode.value => BuildTicketAddInfoValueFilter(query, addInfoFilter.Name, addInfoFilter.Value),
                AddInfoFilterMode.display_only => null,
                _ => null
            };
        }

        private static string BuildTicketAddInfoExistsFilter(DynGraphqlQuery query, string addInfoName, bool negate)
        {
            string keyPatternVar = AddQueryVariable(query, "addInfoKeyPattern", "String", $"%\"{EscapeLikePattern(EscapeJsonString(addInfoName))}\":%");
            string filter = $"{{ reqtasks: {{ additional_info: {{ _ilike: ${keyPatternVar} }} }} }}";
            return negate ? $"{{ _not: {filter} }}" : filter;
        }

        private static string BuildTicketAddInfoValueFilter(DynGraphqlQuery query, string addInfoName, string value)
        {
            string valuePatternVar = AddQueryVariable(query, "addInfoValuePattern", "String", $"%\"{EscapeLikePattern(EscapeJsonString(addInfoName))}\":\"{EscapeLikePattern(EscapeJsonString(value))}\"%");
            return $"{{ reqtasks: {{ additional_info: {{ _ilike: ${valuePatternVar} }} }} }}";
        }

        private static string EscapeJsonString(string value)
        {
            return JsonSerializer.Serialize(value)[1..^1];
        }

        private static string EscapeLikePattern(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
        }

        private static string AddQueryVariable(DynGraphqlQuery query, string name, string type, object value)
        {
            string queryVarName = name + query.parameterCounter++;
            query.QueryParameters.Add($"${queryVarName}: {type}! ");
            query.QueryVariables[queryVarName] = value;
            return queryVarName;
        }

        private static void SetRuleRecertFilter(ref DynGraphqlQuery query, ModellingFilter modellingFilter)
        {
            query.RuleWhereStatement += $" {{ rule_metadatum: {{ recertifications: {{ owner_recert_id: {{_eq: {modellingFilter.OwnerRecertId} }}, recertified: {{ _eq: true }} }} }} }}";
        }

        private static void SetDeviceFilter(ref DynGraphqlQuery query, DeviceFilter? deviceFilter)
        {
            if (deviceFilter != null)
            {
                query.RelevantManagementIds = deviceFilter.GetSelectedManagements();
            }
        }

        private static void SetTimeFilter(ref DynGraphqlQuery query, TimeFilter? timeFilter, ReportType? reportType, RecertFilter recertFilter)
        {
            if (timeFilter != null)
            {
                query.RuleWhereStatement += "{";
                switch (reportType)
                {
                    case ReportType.Rules:
                    case ReportType.ResolvedRules:
                    case ReportType.ResolvedRulesTech:
                    case ReportType.Statistics:
                    case ReportType.NatRules:
                    case ReportType.UnusedRules:
                    case ReportType.AppRules:
                    case ReportType.ComplianceReport:
                    case ReportType.ComplianceDiffReport:
                    case ReportType.RecertEventReport:
                        query.QueryParameters.Add("$import_id_start: bigint ");
                        query.QueryParameters.Add("$import_id_end: bigint ");
                        string removedStatement = $"_or: [{{removed: {{_gt: $import_id_start}} }}, {{removed: {{_is_null: true}} }}]";
                        string linkTypeStatement = $"_or: [{{link_type: {{_is_null: true}}}}, {{link_type: {{_neq: {RulebaseLinkTypes.Nat}}}}}]"; // Filter out NAT rulebase links
                        query.RulebaseLinkWhereStatement +=
                            $"created: {{_lte: $import_id_end }}" +
                            $"_and: [{{{removedStatement}}}, {{{linkTypeStatement}}}]";
                        // Include the full structural graph (not just is_initial/nat links) so RuleTreeBuilder can
                        // traverse ordered/domain/section chains down to whichever layer a NAT link originates from
                        // (e.g. FortiManager rules_adom_v4/_v6 rulebases sitting behind a global header package).
                        query.NatRulebaseLinkWhereStatement +=
                            $"created: {{_lte: $import_id_end }}" +
                            $"{removedStatement}";
                        query.RuleWhereStatement +=
                            $"rule_create: {{_lte: $import_id_end}}" +
                            $"_or: [{{removed: {{_gt: $import_id_start}} }}, {{removed: {{_is_null: true}} }}]";
                        query.NwObjWhereStatement +=
                            $"obj_create: {{_lte: $import_id_end }}" +
                            $"_or: [{{removed: {{_gt: $import_id_start}} }}, {{removed: {{_is_null: true}} }}]";
                        query.SvcObjWhereStatement +=
                            $"svc_create: {{_lte: $import_id_end }}" +
                            $"_or: [{{removed: {{_gt: $import_id_start}} }}, {{removed: {{_is_null: true}} }}]";
                        query.UserObjWhereStatement +=
                            $"user_create: {{_lte: $import_id_end }}" +
                            $"_or: [{{removed: {{_gt: $import_id_start}} }}, {{removed: {{_is_null: true}} }}]";
                        query.ReportTimeString = timeFilter.IsShortcut ?
                            FwoTime.Iso(DateTime.UtcNow) : query.FixedInstant(timeFilter.ReportTime);
                        break;
                    case ReportType.Changes:
                    case ReportType.ResolvedChanges:
                    case ReportType.ResolvedChangesTech:
                    case ReportType.NatChanges:
                        query.QueryParameters.Add("$import_id_old: bigint ");
                        query.QueryParameters.Add("$import_id_new: bigint ");
                        query.QueryParameters.Add("$include_objects_in_changes_report: Boolean! ");

                        query.RuleWhereStatement += $@"
                        control_id: {{ _eq: $import_id_new }}
                        change_type_id: {{ _eq: 3 }}
                        security_relevant: {{ _eq: true }}";
                        break;
                    case ReportType.Recertification:
                        query.QueryParameters.Add("$import_id_start: bigint ");
                        query.QueryParameters.Add("$import_id_end: bigint ");
                        query.NwObjWhereStatement += "{}";
                        query.SvcObjWhereStatement += "{}";
                        query.UserObjWhereStatement += "{}";
                        query.ReportTimeString = FwoTime.Iso(DateTime.UtcNow);
                        query.QueryParameters.Add("$refdate1: date! ");
                        query.QueryVariables["refdate1"] = query.InstallationToday().AddDays(recertFilter.RecertificationDisplayPeriod);
                        query.RuleWhereStatement += $@" rule_metadatum: {{ recertifications: {{ next_recert_date: {{ _lte: $refdate1 }} }} }} ";
                        break;
                    case ReportType.Connections:
                    case ReportType.VarianceAnalysis:
                    case ReportType.RecertificationEvent:
                    case ReportType.GenericItems:
                    case ReportType.GenericRecertification:
                    case ReportType.GenericUnusedItems:
                        break;
                    default:
                        Log.WriteError("Filter", $"Unexpected report type found: {reportType}");
                        break;
                }
                query.RuleWhereStatement += "}, ";
            }
        }

        /// <summary>
        /// Resolves the report time filter to a start and stop string relative to UTC.
        /// </summary>
        /// <param name="timeFilter">The time filter holding range type, shortcut, interval or fixed dates.</param>
        /// <returns>Start and stop of the time range, formatted for use as GraphQL query variables.</returns>
        public static (string, string) ResolveTimeRange(TimeFilter timeFilter)
        {
            return ResolveTimeRange(timeFilter, DateTime.UtcNow);
        }

        /// <summary>
        /// Resolves the report time filter to a start and stop string. Shortcuts ("this month", "last week", ...)
        /// and intervals refer to <paramref name="referenceTime"/>.
        /// </summary>
        /// <param name="timeFilter">The time filter holding range type, shortcut, interval or fixed dates.</param>
        /// <param name="referenceTime">The point in time that shortcuts and intervals are resolved against.</param>
        /// <returns>Start and stop of the time range, formatted for use as GraphQL query variables.</returns>
        public static (string, string) ResolveTimeRange(TimeFilter timeFilter, DateTime referenceTime)
        {
            (DateTime start, DateTime stop) = ResolveBounds(timeFilter, referenceTime);
            string format = timeFilter.TimeRangeType == TimeRangeType.Shortcut ? dateFormat : fullTimeFormat;
            return (start.ToString(format, System.Globalization.CultureInfo.InvariantCulture),
                stop.ToString(format, System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Keep full precision until a boundary is converted into the query time zone.</summary>
        private static (DateTime, DateTime) ResolveBounds(TimeFilter timeFilter, DateTime referenceTime)
        {
            return timeFilter.TimeRangeType switch
            {
                TimeRangeType.Shortcut => ResolveShortcutRange(timeFilter.TimeRangeShortcut, referenceTime.Date),
                TimeRangeType.Interval => ResolveIntervalRange(timeFilter, referenceTime),
                TimeRangeType.Fixeddates => ResolveFixedDatesRange(timeFilter),
                _ => throw new NotSupportedException($"Found unexpected TimeRangeType")
            };
        }

        /// <summary>
        /// Resolves a named time range shortcut to whole days relative to the reference time.
        /// </summary>
        /// <param name="shortcut">One of <see cref="TimeRangeShortcuts.Ranges"/>.</param>
        /// <param name="referenceTime">The point in time the shortcut is resolved against.</param>
        /// <returns>Start (inclusive) and stop (exclusive) date.</returns>
        private static (DateTime, DateTime) ResolveShortcutRange(string shortcut, DateTime referenceTime)
        {
            DateTime startOfCurrentYear = new(referenceTime.Year, 1, 1, 0, 0, 0, referenceTime.Kind);
            DateTime startOfCurrentMonth = new(referenceTime.Year, referenceTime.Month, 1, 0, 0, 0, referenceTime.Kind);
            DateTime startOfCurrentWeek = referenceTime.AddDays(-(int)referenceTime.DayOfWeek);
            DateTime tomorrow = referenceTime.AddDays(1);

            return shortcut switch
            {
                "this year" => (startOfCurrentYear, startOfCurrentYear.AddYears(1)),
                "last year" => (startOfCurrentYear.AddYears(-1), startOfCurrentYear),
                "this month" => (startOfCurrentMonth, startOfCurrentMonth.AddMonths(1)),
                "last month" => (startOfCurrentMonth.AddMonths(-1), startOfCurrentMonth),
                "this week" => (startOfCurrentWeek, tomorrow),
                "last week" => (startOfCurrentWeek.AddDays(-GlobalConst.kDaysPerWeek), startOfCurrentWeek),
                "today" => (referenceTime, tomorrow),
                "yesterday" => (referenceTime.AddDays(-1), referenceTime),
                _ => throw new NotSupportedException($"Error: wrong time range format:" + shortcut)
            };
        }

        /// <summary>
        /// Resolves a relative time window that ends at the reference time and starts the configured
        /// number of interval units (days/weeks/months/years) before it.
        /// </summary>
        /// <param name="timeFilter">The time filter holding interval and offset.</param>
        /// <param name="referenceTime">The end of the time window.</param>
        /// <returns>Start and stop timestamp.</returns>
        private static (DateTime, DateTime) ResolveIntervalRange(TimeFilter timeFilter, DateTime referenceTime)
        {
            DateTime start = timeFilter.Interval switch
            {
                SchedulerInterval.Days => referenceTime.AddDays(-timeFilter.Offset),
                SchedulerInterval.Weeks => referenceTime.AddDays(-GlobalConst.kDaysPerWeek * timeFilter.Offset),
                SchedulerInterval.Months => referenceTime.AddMonths(-timeFilter.Offset),
                SchedulerInterval.Years => referenceTime.AddYears(-timeFilter.Offset),
                _ => throw new NotSupportedException($"Error: wrong time interval format:" + timeFilter.Interval.ToString()),
            };
            return (start, referenceTime);
        }

        /// <summary>
        /// Resolves fixed start and end dates; an open start or end is mapped to the minimum or maximum date.
        /// </summary>
        /// <param name="timeFilter">The time filter holding the fixed dates.</param>
        /// <returns>Start and stop timestamp.</returns>
        private static (DateTime, DateTime) ResolveFixedDatesRange(TimeFilter timeFilter)
        {
            DateTime start = timeFilter.OpenStart ? DateTime.MinValue : timeFilter.StartTime;
            DateTime stop = timeFilter.OpenEnd ? DateTime.MaxValue : timeFilter.EndTime;
            return (start, stop);
        }

        private static void SetRecertFilter(ref DynGraphqlQuery query, RecertFilter? recertFilter)
        {
            if (recertFilter != null)
            {
                query.QueryParameters.Add("$ownerWhere: owner_bool_exp");

                if (recertFilter.ShowRulesWithoutOwner)
                {
                    query.RuleWhereStatement += "{ _not: { rule_owners: { removed: { _is_null: true } } } }, ";
                }
                query.QueryVariables["ownerWhere"] = recertFilter.RecertOwnerList.Count > 0
                    ? new { id = new { _in = recertFilter.RecertOwnerList } }
                    : new { };
            }
        }

        private static void SetOwnerRecertFilter(ref DynGraphqlQuery query, ModellingFilter? modellingFilter, RecertFilter? recertFilter)
        {
            if (modellingFilter != null)
            {
                query.QueryParameters.Add("$selectedOwners: [Int!]");
                query.QueryVariables["selectedOwners"] = new List<int>(modellingFilter.SelectedOwners.Select(o => o.Id)).ToArray();
                query.OwnerWhereStatement += $@"{{ id: {{ _in: $selectedOwners }} }}";

                List<string> ownerStateFilters = [];
                string activeOwnersFilter = $@"{{ recert_active: {{ _eq: true }} }}";
                if (!modellingFilter.ShowAllOwners)
                {
                    query.QueryParameters.Add("$refDate: date");
                    query.QueryVariables["refDate"] = query.InstallationToday().AddDays(recertFilter?.RecertificationDisplayPeriod ?? 0);
                    activeOwnersFilter = $@"{{ _and: [{{ recert_active: {{ _eq: true }} }}, {{ next_recert_date: {{ _lte: $refDate }} }}] }}";
                }
                ownerStateFilters.Add(activeOwnersFilter);

                if (modellingFilter.ShowInactiveRecertOwners)
                {
                    ownerStateFilters.Add($@"{{ recert_active: {{ _eq: false }} }}");
                }

                if (ownerStateFilters.Count == 1)
                {
                    query.OwnerWhereStatement += ownerStateFilters[0];
                }
                else if (ownerStateFilters.Count > 1)
                {
                    query.OwnerWhereStatement += $@"{{ _or: [{string.Join(", ", ownerStateFilters)}] }}";
                }
                else
                {
                    query.OwnerWhereStatement += $@"{{ id: {{ _eq: -1 }} }}";
                }
            }
        }

        private static void SetOwnerFilter(ref DynGraphqlQuery query, ModellingFilter? modellingFilter)
        {
            if (modellingFilter != null)
            {
                // currently overruling tenant filter!!
                query.OpenRulesTable = $@" rules: get_rules_for_owner(args: {{ownerid: {modellingFilter.SelectedOwner.Id} }}, ";
                query.SelectedOwner = modellingFilter.SelectedOwner;
            }
        }

        private static void SetOwnerListFilter(ref DynGraphqlQuery query, OwnerFilter? ownerFilter)
        {
            query.OwnerWhereStatement += "{ id: { _gt: 0 } }";
            if (ownerFilter?.SelectedOwnerLifeCycleStateId != null)
            {
                query.QueryParameters.Add("$ownerLifeCycleStateId: Int");
                query.QueryVariables["ownerLifeCycleStateId"] = ownerFilter.SelectedOwnerLifeCycleStateId;
                query.OwnerWhereStatement += "{ owner_lifecycle_state_id: { _eq: $ownerLifeCycleStateId } }";
            }
            if (!string.IsNullOrWhiteSpace(ownerFilter?.SelectedCriticality))
            {
                query.QueryParameters.Add("$ownerCriticality: String");
                query.QueryVariables["ownerCriticality"] = ownerFilter.SelectedCriticality;
                query.OwnerWhereStatement += "{ criticality: { _eq: $ownerCriticality } }";
            }
        }

        private static void SetConnectionFilter(ref DynGraphqlQuery query, ModellingFilter? modellingFilter)
        {
            if (modellingFilter != null)
            {
                query.QueryParameters.Add("$appId: Int!");
                query.QueryVariables["appId"] = modellingFilter.SelectedOwner.Id;
                query.ConnectionWhereStatement += $@"{{ _or: [ {{ app_id: {{ _eq: $appId }} }}, {{ proposed_app_id: {{ _eq: $appId }} }} ], removed: {{ _eq: false }} }}";
            }
        }

        private static void SetUnusedFilter(ref DynGraphqlQuery query, UnusedFilter? unusedFilter)
        {
            if (unusedFilter != null)
            {
                query.QueryParameters.Add("$cut: timestamptz");
                query.QueryParameters.Add("$tolerance: timestamptz");
                query.QueryVariables["cut"] = DateTime.UtcNow.AddDays(-unusedFilter.UnusedForDays);
                query.QueryVariables["tolerance"] = DateTime.UtcNow.AddDays(-unusedFilter.CreationTolerance);
                query.RuleWhereStatement += $@"{{rule_metadatum: {{_or: [
                    {{_and: [{{rule_last_hit: {{_is_null: false}} }}, {{rule_last_hit: {{_lte: $cut}} }} ] }},
                    {{_and: [{{rule_last_hit: {{_is_null: true}} }}, {{created_import: {{ start_time: {{_lte: $tolerance}} }} }} ] }}
                ]}} }}";
            }
        }

        private static void SetTenantFilter(ref DynGraphqlQuery query, ReportTemplate filter)
        {
            if (filter.ReportParams.TenantFilter.IsActive)
            {
                int tenant_id = filter.ReportParams.TenantFilter.TenantId;
                query.OpenRulesTable = $"rules: get_rules_for_tenant(args: {{tenant: {tenant_id}}}, ";
                query.OpenChangeLogRulesTable = $"changelog_rules: get_changelog_rules_for_tenant(args: {{tenant: {tenant_id}}}, ";
            }
        }

        private static void OverwriteMissingTenantFilters(ref DynGraphqlQuery query, ReportTemplate filter)
        {
            // the following additional filters are used for standard and simulated tenant filtering (by admin users)
            if (filter.ReportParams.TenantFilter.IsActive)
            {
                int tenant_id = filter.ReportParams.TenantFilter.TenantId;
                query.FullQuery = RulesArgsRegex().Replace(query.FullQuery, $" rules: get_rules_for_tenant(args: {{tenant: {tenant_id}}}, ");
                query.FullQuery = ChangelogRulesArgsRegex().Replace(query.FullQuery, $" changelog_rules: get_changelog_rules_for_tenant(args: {{tenant: {tenant_id}}}, ");
                query.FullQuery = RuleFromsArgsRegex().Replace(query.FullQuery, $"rule_froms: get_rule_froms_for_tenant(args: {{tenant: {tenant_id}}}");
                query.FullQuery = RuleFromsSelectionRegex().Replace(query.FullQuery, $"rule_froms: get_rule_froms_for_tenant(args: {{tenant: {tenant_id}}}) {{");
                query.FullQuery = RuleTosArgsRegex().Replace(query.FullQuery, $"rule_tos: get_rule_tos_for_tenant(args: {{tenant: {tenant_id}}}");
                query.FullQuery = RuleTosSelectionRegex().Replace(query.FullQuery, $"rule_tos: get_rule_tos_for_tenant(args: {{tenant: {tenant_id}}}) {{");
            }
        }

        [GeneratedRegex(@"\srules\s*\(")]
        private static partial Regex RulesArgsRegex();

        [GeneratedRegex(@"changelog_rules\s*\(")]
        private static partial Regex ChangelogRulesArgsRegex();

        [GeneratedRegex(@"rule_froms\s*\(")]
        private static partial Regex RuleFromsArgsRegex();

        [GeneratedRegex(@"rule_froms\s*{")]
        private static partial Regex RuleFromsSelectionRegex();

        [GeneratedRegex(@"rule_tos\s*\(")]
        private static partial Regex RuleTosArgsRegex();

        [GeneratedRegex(@"rule_tos\s*{")]
        private static partial Regex RuleTosSelectionRegex();
    }
}
