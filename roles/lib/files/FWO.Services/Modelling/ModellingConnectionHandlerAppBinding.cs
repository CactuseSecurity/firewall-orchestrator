using FWO.Data.Labelling;
using FWO.Data.Modelling;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Labels as source and destination of a connection or interface have to fit the label modelling mode (see
    /// <see cref="ConnectionLabelRules"/>), so that an app owner cannot open flows between the hosts of all apps, e.g.
    /// "OS: Windows" to "OS: Windows".
    /// </summary>
    public partial class ModellingConnectionHandler
    {
        /// <summary>
        /// The App label of the app the connection is modelled in, which each label group needs in the standard mode.
        /// </summary>
        public AppLabelOfApp CurrentAppLabel => new(userConfig.AppLabelKey, userConfig.AppLabelValueFormat, Application.ExtAppId);

        /// <summary>
        /// True if the labels of the connection as edited fit the label modelling mode: in the standard mode each label group
        /// of the own sides contains the App label of the app (e.g. App: APP-1001 AND Role: Web), in the app-bound side mode one
        /// side is restricted to an app. Common services (permitted per app by the administrator) and connections while
        /// label-based modelling is off are not checked.
        /// </summary>
        public bool IsAppBoundIfLabelled()
        {
            if (!userConfig.LabelBasedModelling || ActConn.IsCommonService)
            {
                return true;
            }
            return ConnectionLabelRules.Fits(EditedSide(true), EditedSide(false), userConfig.LabelModellingMode, CurrentAppLabel);
        }

        /// <summary>
        /// True if the label groups of a saved connection fit the label modelling mode, as <see cref="IsAppBoundIfLabelled"/>
        /// checks it on saving; false flags a connection that has to be adapted, e.g. after the mode was changed.
        /// </summary>
        /// <param name="conn">The saved connection, with the sides of a used interface taken over.</param>
        /// <param name="appLabel">The App label of the app of the connection.</param>
        /// <param name="mode">The configured label modelling mode.</param>
        /// <param name="dummyAppRoleId">Id of the placeholder app role, which is no app object.</param>
        public static bool FitsLabelModellingMode(ModellingConnection conn, AppLabelOfApp appLabel, LabelModellingMode mode, long dummyAppRoleId)
        {
            ArgumentNullException.ThrowIfNull(conn);
            if (conn.IsCommonService)
            {
                return true;
            }
            LabelledSide source = new(conn.SourceAppServers.Count > 0 || conn.SourceAppRoles.Exists(appRole => appRole.Content.Id != dummyAppRoleId),
                conn.SourceAreas.Count > 0 || conn.SourceOtherGroups.Count > 0, conn.SrcFromInterface, LabelGroupNames(ConnectionLabelFormatter.GroupLabels(conn.SourceLabels)));
            LabelledSide destination = new(conn.DestinationAppServers.Count > 0 || conn.DestinationAppRoles.Exists(appRole => appRole.Content.Id != dummyAppRoleId),
                conn.DestinationAreas.Count > 0 || conn.DestinationOtherGroups.Count > 0, conn.DstFromInterface, LabelGroupNames(ConnectionLabelFormatter.GroupLabels(conn.DestinationLabels)));
            return ConnectionLabelRules.Fits(source, destination, mode, appLabel);
        }

        private LabelledSide EditedSide(bool isSource)
        {
            bool hasAppObjects = isSource ? SrcHasAppObjects() : DstHasAppObjects();
            bool hasOtherObjects = isSource ? SrcHasAreasOrOtherGroups() : DstHasAreasOrOtherGroups();
            bool fromInterface = isSource ? ActConn.SrcFromInterface : ActConn.DstFromInterface;
            return new LabelledSide(hasAppObjects, hasOtherObjects, fromInterface, LabelGroupNames(LabelGroups(isSource)));
        }

        private static List<List<string>> LabelGroupNames(List<List<ConnectionLabel>> groups) =>
            [.. groups.Select(group => group.Select(label => label.Display()).ToList())];

        private bool SrcHasAppObjects()
        {
            int appRoles = ActConn.SourceAppRoles.Count(appRole => appRole.Content.Id != DummyAppRole.Id) - SrcAppRolesToDelete.Count + SrcAppRolesToAdd.Count;
            int appServers = ActConn.SourceAppServers.Count - SrcAppServerToDelete.Count + SrcAppServerToAdd.Count;
            return appRoles > 0 || appServers > 0;
        }

        private bool DstHasAppObjects()
        {
            int appRoles = ActConn.DestinationAppRoles.Count(appRole => appRole.Content.Id != DummyAppRole.Id) - DstAppRolesToDelete.Count + DstAppRolesToAdd.Count;
            int appServers = ActConn.DestinationAppServers.Count - DstAppServerToDelete.Count + DstAppServerToAdd.Count;
            return appRoles > 0 || appServers > 0;
        }

        private bool SrcHasAreasOrOtherGroups()
        {
            int areas = ActConn.SourceAreas.Count - SrcAreasToDelete.Count + SrcAreasToAdd.Count;
            int otherGroups = ActConn.SourceOtherGroups.Count - SrcNwGroupsToDelete.Count + SrcNwGroupsToAdd.Count;
            return areas > 0 || otherGroups > 0;
        }

        private bool DstHasAreasOrOtherGroups()
        {
            int areas = ActConn.DestinationAreas.Count - DstAreasToDelete.Count + DstAreasToAdd.Count;
            int otherGroups = ActConn.DestinationOtherGroups.Count - DstNwGroupsToDelete.Count + DstNwGroupsToAdd.Count;
            return areas > 0 || otherGroups > 0;
        }
    }
}
