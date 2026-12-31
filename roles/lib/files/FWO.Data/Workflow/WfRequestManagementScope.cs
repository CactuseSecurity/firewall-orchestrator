namespace FWO.Data.Workflow;

/// <summary>
/// The managements the implementation tasks of a request task may be implemented on. A request task without management
/// may be implemented anywhere. A request task with management orders the change on that management only, which
/// includes its own hierarchy: its sub-managements, whose gateways implement the rules of a super-management (Check
/// Point domains of an MDS), and its super-management, which an object task of a sub-management creates its objects
/// on when the object creation setting is Supermanager. Sibling sub-managements and other managements are outside.
/// </summary>
public static class WfRequestManagementScope
{
    /// <summary>
    /// Returns the managements the implementation tasks of a request task may be implemented on.
    /// </summary>
    /// <param name="requestManagementId">Management of the request task; null or not positive for none.</param>
    /// <param name="managements">All managements with their super-management; a management missing here adds no
    /// super- or sub-management.</param>
    /// <returns>The request management with its super- and sub-managements; null for a request task without
    /// management, which is not limited.</returns>
    public static HashSet<int>? ManagementsOf(int? requestManagementId, IReadOnlyCollection<Management> managements)
    {
        if (requestManagementId is not int managementId || managementId <= 0)
        {
            return null;
        }
        HashSet<int> scope = [managementId];
        int? superManagementId = managements.FirstOrDefault(management => management.Id == managementId)?.SuperManagerId;
        if (superManagementId is int superId && superId > 0)
        {
            scope.Add(superId);
        }
        scope.UnionWith(managements.Where(management => management.SuperManagerId == managementId).Select(management => management.Id));
        return scope;
    }

    /// <summary>
    /// Returns whether an implementation task on the given target management stays within the management of its
    /// request task, see <see cref="ManagementsOf"/>. The hierarchy is read from the records of the request management
    /// (its super-management) and of the target management (its super-management), so the managements visible to a
    /// user are enough as long as both are among them.
    /// </summary>
    /// <param name="requestManagementId">Management of the request task; null or not positive for none.</param>
    /// <param name="targetManagementId">Target management of the implementation task.</param>
    /// <param name="managements">The known managements with their super-management, e.g. those visible to the user.</param>
    /// <returns>True if within, false if outside; null if it cannot be decided, as the request or the target management
    /// is not among the known managements.</returns>
    public static bool? IsWithin(int? requestManagementId, int targetManagementId, IReadOnlyCollection<Management> managements)
    {
        if (requestManagementId is not int managementId || managementId <= 0 || targetManagementId == managementId)
        {
            return true;
        }
        Management? requestManagement = managements.FirstOrDefault(management => management.Id == managementId);
        Management? targetManagement = managements.FirstOrDefault(management => management.Id == targetManagementId);
        if (requestManagement?.SuperManagerId == targetManagementId || targetManagement?.SuperManagerId == managementId)
        {
            return true;
        }
        return requestManagement == null || targetManagement == null ? null : false;
    }
}
