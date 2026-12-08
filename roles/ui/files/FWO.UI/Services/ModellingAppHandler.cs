using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Services.Modelling;
using FWO.Services.Workflow;


namespace FWO.Ui.Services
{
    public class ModellingAppHandler : ModellingHandlerBase
    {
        public ModellingConnectionHandler? ConnHandler { get; set; }
        public ModellingConnectionHandler? OverviewConnHandler { get; set; }
        public List<ModellingConnection> Connections { get; set; } = [];
        public ModellingConnection ConnToDelete { get; set; } = new();
        public bool AddConnMode { get; set; } = false;
        public bool EditConnMode { get; set; } = false;
        public bool DeleteConnMode { get; set; } = false;
        public bool DecommissionInterfaceMode { get; set; } = false;
        public bool ShowUsingConnectionsMode { get; set; } = false;
        public string InterfaceName { get; set; } = "";

        public Shared.TabSet Tabset { get; set; } = new();
        private Shared.Tab? ActTab;
        public int ActWidth { get; set; } = 0;
        public bool StartCollapsed { get; set; } = true;
        private long dummyAppRoleId = 0;


        public ModellingAppHandler(ApiConnection apiConnection, UserConfig userConfig, FwoOwner application,
            Action<Exception?, string, string, bool> displayMessageInUi, bool isOwner)
            : base(apiConnection, userConfig, application, false, displayMessageInUi, false, isOwner)
        { }

        public async Task Init(List<ModellingConnection>? connections = null)
        {
            try
            {
                if (connections == null)
                {
                    var queryParam = new
                    {
                        appId = Application.Id
                    };
                    Connections = await apiConnection.SendQueryAsync<List<ModellingConnection>>(ModellingQueries.getConnectionsResolved, queryParam);
                }
                else
                {
                    Connections = connections;
                }

                List<ModellingAppRole> dummyAppRoles = await apiConnection.SendQueryAsync<List<ModellingAppRole>>(ModellingQueries.getDummyAppRole);
                if (dummyAppRoles.Count > 0)
                {
                    dummyAppRoleId = dummyAppRoles[0].Id;
                }

                await PrepareConnections(Connections);

                OverviewConnHandler = new ModellingConnectionHandler(apiConnection, userConfig, Application, Connections, new(), true,
                    false, DisplayMessageInUi, ReInit, IsOwner)
                {
                    LastWidth = ActWidth,
                    LastCollapsed = StartCollapsed || ActWidth == 0
                };

                await OverviewConnHandler.Init();
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        private async Task PrepareConnections(List<ModellingConnection> connections)
        {
            foreach (var conn in connections)
            {
                await ExtractUsedInterface(conn);
                conn.SyncState(dummyAppRoleId, userConfig.ModRolloutRemovedAppServers);
            }

            if (userConfig.VarianceAnalysisSync && userConfig.ModIntegrationMode != ModIntegrationMode.WorkflowNotifications)
            {
                await AnalyseStatus(connections);
            }
        }

        /// <summary>
        /// Cancels a wait for the rule_owner mapping run, set by the page so navigating away stops it.
        /// </summary>
        public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

        /// <summary>
        /// Determines the modelling state of the given connections. Waiting for a pending rule_owner
        /// mapping run is allowed here because the user is looking at the page while it runs.
        /// </summary>
        /// <param name="connections">Connections to analyse.</param>
        public async Task AnalyseStatus(List<ModellingConnection> connections)
        {
            ExtStateHandler extStateHandler = new(apiConnection);
            ModellingVarianceAnalysis varianceAnalysis = new(apiConnection, extStateHandler, userConfig, Application, DisplayMessageInUi)
            {
                CancellationToken = CancellationToken
            };
            // The page token only cancels the wait for the mapping run (see CancellationToken above).
            // The analysis itself is not cancelled, so a page closing mid-run does not surface an error.
            await varianceAnalysis.AnalyseConnsForStatus(connections, dummyAppRoleId, allowWait: true, cancellationToken: CancellationToken.None);
        }

        public static async Task<WfTicket?> GetLatestFWRequestTicket(FwoOwner application, ApiConnection apiConnection)
        {
            List<TicketId> ticketIds = await apiConnection.SendQueryAsync<List<TicketId>>(ExtRequestQueries.getLatestTicketId, new { ownerId = application.Id });
            if (ticketIds.Count > 0)
            {
                return await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { ticketIds[0].Id });
            }
            return null;
        }

        public async Task ReInit()
        {
            await Init();
        }

        public void InitActiveTab(ModellingConnection? conn = null)
        {
            int tab = 0;
            if (conn != null)
            {
                tab = GetTabFromConn(conn);
            }
            else if (GetRegularConnections().Count == 0)
            {
                if (GetInterfaces().Count > 0)
                {
                    tab = 1;
                }
                else if (Application.CommSvcPossible && GetCommonServices().Count > 0)
                {
                    tab = 2;
                }
            }
            Tabset.SetActiveTab(tab);
        }

        public void RestoreTab(ModellingConnection? conn = null)
        {
            if (conn != null)
            {
                Tabset.SetActiveTab(GetTabFromConn(conn));
            }
            else if (Tabset.Tabs.Count > 0 && ActTab != null)
            {
                Shared.Tab? tab = Tabset.Tabs.FirstOrDefault(x => x.Position == ActTab.Position);
                if (tab != null)
                {
                    Tabset.SetActiveTab(tab);
                }
            }
        }

        private static int GetTabFromConn(ModellingConnection conn)
        {
            if (conn.IsInterface)
            {
                return 1;
            }
            if (conn.IsCommonService)
            {
                return 2;
            }
            return 0;
        }

        public List<ModellingConnection> GetInterfaces(bool showRejected = false)
        {
            List<ModellingConnection> tmpList = [.. Connections.Where(x => x.IsInterface &&
                (showRejected || !(x.GetBoolProperty(ConState.Rejected.ToString()) || x.GetBoolProperty(ConState.Decommissioned.ToString()))))];
            tmpList.Sort((a, b) => a.CompareTo(b));
            return tmpList;
        }

        public List<ModellingConnection> GetCommonServices()
        {
            return Connections.Where(x => !x.IsInterface && x.IsCommonService).ToList();
        }

        public List<ModellingConnection> GetRegularConnections()
        {
            return Connections.Where(x => !x.IsInterface && !x.IsCommonService).ToList();
        }

        public List<ModellingConnection> GetConnectionsToRequest()
        {
            if (userConfig.ModIntegrationMode == ModIntegrationMode.WorkflowNotifications)
            {
                return ModellingRequestConnectionSelector.ForWorkflowNotifications(Connections, userConfig, dummyAppRoleId);
            }

            return ModellingRequestConnectionSelector.ForRegularRequests(Connections, userConfig, dummyAppRoleId);
        }

        /// <summary>
        /// Checks the connection for modelling issues blocking a recertification. Deleted app servers always
        /// count here, even with the setting "rollout removed app servers": the connections have to be
        /// adjusted before recertification.
        /// </summary>
        public bool HasModellingIssues(ModellingConnection conn)
        {
            return !conn.IsRelevantForVarianceAnalysis(dummyAppRoleId, rolloutRemoved: false);
        }

        public async Task AddConnection()
        {
            if (!HasWriteAccess(userConfig.GetText("add_connection")))
            {
                return;
            }
            ReadOnly = false;
            AddConnMode = true;
            await HandleConn(new ModellingConnection() { AppId = Application.Id });
        }

        public async Task AddInterface()
        {
            if (!HasWriteAccess(userConfig.GetText("add_interface")))
            {
                return;
            }
            ReadOnly = false;
            AddConnMode = true;
            await HandleConn(new ModellingConnection() { AppId = Application.Id, IsInterface = true });
        }

        public async Task AddCommonService()
        {
            if (!HasWriteAccess(userConfig.GetText("add_common_service")))
            {
                return;
            }
            ReadOnly = false;
            AddConnMode = true;
            await HandleConn(new ModellingConnection() { AppId = Application.Id, IsCommonService = true });
        }

        public async Task ShowDetails(ModellingConnection conn)
        {
            ReadOnly = true;
            AddConnMode = false;
            await HandleConn(conn);
        }

        public async Task EditConn(ModellingConnection conn)
        {
            if (!IsOwner)
            {
                await ShowDetails(conn);
                return;
            }
            ReadOnly = false;
            AddConnMode = false;
            await HandleConn(conn);
        }

        public async Task HandleConn(ModellingConnection conn)
        {
            ActTab = Tabset.ActiveTab;
            ConnHandler = new ModellingConnectionHandler(apiConnection, userConfig, Application, Connections, conn, AddConnMode,
                ReadOnly, DisplayMessageInUi, ReInit, IsOwner);
            await ConnHandler.Init();
            EditConnMode = true;
        }

        public async Task ShowUsingConnections(ModellingConnection conn)
        {
            if (conn.IsInterface)
            {
                InterfaceName = conn.Name ?? "";
                await InitUsingConnections(conn.Id);
            }
            ShowUsingConnectionsMode = true;
        }

        public async Task RequestDeleteConnection(ModellingConnection conn)
        {
            if (!HasWriteAccess(userConfig.GetText("delete_connection")))
            {
                return;
            }
            ActTab = Tabset.ActiveTab;
            ConnToDelete = conn;
            if (ConnToDelete.IsInterface)
            {
                if (await InitUsingConnections(ConnToDelete.Id))
                {
                    Message = userConfig.GetText("E9013") + ConnToDelete.Name;
                    ConnHandler = new ModellingConnectionHandler(apiConnection, userConfig, Application, Connections, conn, AddConnMode,
                        ReadOnly, DisplayMessageInUi, ReInit, IsOwner);
                    await ConnHandler.Init();
                    ConnHandler.UsingConnections = UsingConnections;
                    DecommissionInterfaceMode = true;
                    return;
                }
                Message = userConfig.GetText("U9014") + ConnToDelete.Name + "?";
            }
            else
            {
                Message = userConfig.GetText("U9001") + ConnToDelete.Name + "?";
            }
            DeleteAllowed = true;
            DeleteConnMode = true;
        }

        public async Task DeleteConnection()
        {
            if (!HasWriteAccess(userConfig.GetText("delete_connection")))
            {
                return;
            }
            try
            {
                if (await DeleteConnection(ConnToDelete))
                {
                    await LogChange(ModellingTypes.ChangeType.Delete, ModellingTypes.ModObjectType.Connection, ConnToDelete.Id,
                        $"Deleted {(ConnToDelete.IsInterface ? "Interface" : "Connection")}: {ConnToDelete.Name}", Application.Id);
                    Connections.Remove(ConnToDelete);
                    DeleteConnMode = false;
                    RestoreTab();
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("delete_connection"), "", true);
            }
        }

        private bool HasWriteAccess(string action)
        {
            if (IsOwner)
            {
                return true;
            }

            DisplayMessageInUi(null, action, userConfig.GetText("E9104"), true);
            return false;
        }
    }
}
