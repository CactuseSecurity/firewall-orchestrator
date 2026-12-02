using FWO.Data.Labelling;
using FWO.Data.Modelling;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// A connection or interface with labels needs one side restricted to the hosts of an app (see <see cref="AppBoundLabels"/>),
    /// so that an app owner cannot open flows between the hosts of all apps, e.g. "OS: Windows" to "OS: Windows".
    /// </summary>
    public partial class ModellingConnectionHandler
    {
        /// <summary>
        /// True if the connection as edited has no labels or a side restricted to an app: the side has content, holds no
        /// network areas and other groups, and each of its label groups contains an App label (e.g. App: APP-1001 AND Role: Web).
        /// App servers and app roles are restricted to their app. Common services (permitted per app by the administrator)
        /// and connections while label-based modelling is off are not checked.
        /// </summary>
        public bool IsAppBoundIfLabelled()
        {
            bool hasLabels = SrcLabelGroups.Count > 0 || DstLabelGroups.Count > 0;
            if (!userConfig.LabelBasedModelling || ActConn.IsCommonService || !hasLabels)
            {
                return true;
            }
            return IsSideAppBound(true) || IsSideAppBound(false);
        }

        private bool IsSideAppBound(bool isSource)
        {
            List<List<ConnectionLabel>> labelGroups = LabelGroups(isSource);
            bool hasAppObjects = isSource ? SrcHasAppObjects() : DstHasAppObjects();
            bool hasOtherObjects = isSource ? SrcHasAreasOrOtherGroups() : DstHasAreasOrOtherGroups();
            bool labelsAppBound = labelGroups.TrueForAll(group => AppBoundLabels.IsAppBoundGroup(group.Select(label => label.Label.Key.Name), userConfig.AppLabelKey));
            return (hasAppObjects || labelGroups.Count > 0) && !hasOtherObjects && labelsAppBound;
        }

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
