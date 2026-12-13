using System.Collections.Generic;
using System.Linq;

namespace FWO.Basics
{
    public static class OwnerResponsibleRoleHelper
    {
        public static bool IsModellingRole(string role)
        {
            return role == Roles.Modeller;
        }

        public static bool IsRecertificationRole(string role)
        {
            return role == Roles.Recertifier;
        }

        public static bool IsWriteSensitiveRole(string role)
        {
            return IsModellingRole(role) || IsRecertificationRole(role);
        }

        /// <summary>
        /// Tells whether the app data import may grant a role to the responsibles of an owner. Roles that reach the
        /// data of all owners or tenants (admin, auditor, reporter-viewall) and technical roles are never granted by
        /// an import, whatever the configuration says.
        /// </summary>
        public static bool IsImportAssignableRole(string role)
        {
            return !RoleGroups.IsTechnicalOrAnonymous(role)
                && role != Roles.Admin && role != Roles.Auditor && role != Roles.ReporterViewAll;
        }

        public static List<string> FilterRoles(IEnumerable<string> roles, bool allowModelling, bool allowRecertification)
        {
            List<string> roleList = roles.ToList();
            if (allowModelling && allowRecertification)
            {
                return roleList;
            }

            return roleList
                .Where(role =>
                    (!IsModellingRole(role) || allowModelling)
                    && (!IsRecertificationRole(role) || allowRecertification))
                .ToList();
        }
    }
}
