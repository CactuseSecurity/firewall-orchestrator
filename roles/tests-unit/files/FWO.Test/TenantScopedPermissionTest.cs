using System.Text.Json;
using System.Text.Json.Nodes;
using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura permissions that keep tenant-scoped roles within their tenant, owners and own records: rule
    /// views, owner-dependent tables, computed fields with caller-chosen ids, notifications, reports, recertifications,
    /// alerts and data issues.
    /// </summary>
    [TestFixture]
    internal class TenantScopedPermissionTest
    {
        private const string kOwnerOfOwnTenant = """{"owner": {"_or": [{"tenant_id": {"_is_null": true}}, {"tenant_id": {"_eq": "x-hasura-tenant-id"}}]}}""";
        private const string kVisibleManagements = """{"mgm_id": {"_in": "x-hasura-visible-managements"}}""";
        private const string kSessionArgument = "hasura_session";

        private static readonly List<string> TenantScopedReportRoles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter];
        private static readonly List<string> NotificationUserRoles = [Roles.Modeller, Roles.Recertifier, Roles.Reporter, Roles.ReporterViewAll];
        private static readonly List<string> UiUserRoles =
        [
            Roles.Approver, Roles.Implementer, Roles.Modeller, Roles.Planner, Roles.Recertifier,
            Roles.Reporter, Roles.ReporterViewAll, Roles.Requester, Roles.Reviewer
        ];

        private JsonDocument metadata = null!;

        [Test]
        public void RuleApi_IsReachableForTenantScopedRolesOnlyThroughTheOwnerComputedField()
        {
            JsonElement table = FindTable("public", "rule_api");

            Assert.Multiple(() =>
            {
                foreach (string role in TenantScopedReportRoles)
                {
                    JsonElement permission = GetPermission(table, "select", role);
                    Assert.That(permission.GetProperty("query_root_fields").GetArrayLength(), Is.Zero, $"{role} must not query rule_api directly");
                    Assert.That(permission.GetProperty("subscription_root_fields").GetArrayLength(), Is.Zero, $"{role} must not subscribe to rule_api");
                }
                Assert.That(GetComputedFieldSessionArgument("firewall", "rulebase", "get_rules_for_owner"), Is.EqualTo(kSessionArgument));
            });
        }

        [TestCase("public", "view_rule_with_owner")]
        [TestCase("firewall", "rule_nw_object_resolved")]
        [TestCase("firewall", "rule_nw_service_resolved")]
        [TestCase("firewall", "rule_nw_user_resolved")]
        public void TablesWithoutTenantPredicate_AreNotReadableByTenantScopedRoles(string schemaName, string tableName)
        {
            JsonElement table = FindTable(schemaName, tableName);

            Assert.Multiple(() =>
            {
                foreach (string role in TenantScopedReportRoles)
                {
                    Assert.That(HasPermission(table, "select", role), Is.False, $"{role} must not read {tableName}");
                }
            });
        }

        [TestCase("filter_rule_nwobj_resolveds")]
        [TestCase("filter_rule_svc_resolveds")]
        [TestCase("filter_rule_user_resolveds")]
        public void ManagementRuleObjectFields_CheckTheCallersRuleVisibility(string computedField)
        {
            Assert.That(GetComputedFieldSessionArgument("public", "management", computedField), Is.EqualTo(kSessionArgument));
        }

        [Test]
        public void RuleApiMetadata_IsJoinedByManagementAndRuleUid()
        {
            JsonElement relationship = FindTable("public", "rule_api").GetProperty("object_relationships").EnumerateArray()
                .Single(entry => entry.GetProperty("name").GetString() == "rule_metadatum");
            JsonElement mapping = relationship.GetProperty("using").GetProperty("manual_configuration").GetProperty("column_mapping");

            Assert.Multiple(() =>
            {
                Assert.That(mapping.GetProperty("mgm_id").GetString(), Is.EqualTo("mgm_id"));
                Assert.That(mapping.GetProperty("rule_uid").GetString(), Is.EqualTo("rule_uid"));
            });
        }

        [TestCase("recertification")]
        [TestCase("owner_recertification")]
        [TestCase("owner_responsible")]
        [TestCase("rule_owner")]
        public void OwnerDependentTables_AreFilteredByTheOwnersTenant(string tableName)
        {
            JsonElement table = FindTable("public", tableName);

            Assert.Multiple(() =>
            {
                foreach (string role in TenantScopedReportRoles)
                {
                    Assert.That(FilterEquals(GetPermission(table, "select", role), "filter", kOwnerOfOwnTenant), Is.True, $"{role} must read {tableName} of own-tenant owners only");
                }
            });
        }

        [TestCase("rule_metadata")]
        [TestCase("rulebase")]
        public void ManagementDependentTables_AreFilteredByVisibleManagements(string tableName)
        {
            JsonElement table = FindTable("firewall", tableName);

            Assert.Multiple(() =>
            {
                foreach (string role in TenantScopedReportRoles)
                {
                    Assert.That(FilterEquals(GetPermission(table, "select", role), "filter", kVisibleManagements), Is.True, $"{role} must read {tableName} of visible managements only");
                }
            });
        }

        [Test]
        public void Notifications_UserRolesWriteOnlyTheirOwnReportNotifications()
        {
            JsonElement table = FindTable("public", "notification");
            const string ownReportNotification = """{"_and": [{"notification_client": {"_eq": "Report"}}, {"user_id": {"_eq": "X-Hasura-User-Id"}}]}""";

            Assert.Multiple(() =>
            {
                foreach (string role in NotificationUserRoles)
                {
                    Assert.That(FilterEquals(GetPermission(table, "insert", role), "check", ownReportNotification), Is.True, $"{role} insert");
                    Assert.That(FilterEquals(GetPermission(table, "update", role), "filter", ownReportNotification), Is.True, $"{role} update filter");
                    Assert.That(FilterEquals(GetPermission(table, "update", role), "check", ownReportNotification), Is.True, $"{role} update check");
                    Assert.That(FilterEquals(GetPermission(table, "delete", role), "filter", ownReportNotification), Is.True, $"{role} delete");
                }
                foreach (string kind in new List<string> { "insert", "update", "delete" })
                {
                    foreach (string role in NotificationUserRoles.Append(Roles.Auditor))
                    {
                        Assert.That(GetPermission(table, kind, role).GetRawText(), Does.Not.Contain("_is_null"), $"{role} {kind} must not reach notifications without user");
                    }
                }
            });
        }

        [Test]
        public void Reports_CanOnlyBeFiledForEditableOwners()
        {
            JsonElement table = FindTable("public", "report");
            const string ownReportForEditableOwner = """{"_and": [{"report_owner_id": {"_eq": "X-Hasura-User-Id"}}, {"_or": [{"owner_id": {"_is_null": true}}, {"owner_id": {"_in": "x-hasura-editable-owners"}}]}]}""";

            Assert.Multiple(() =>
            {
                foreach (string role in NotificationUserRoles.Append(Roles.Auditor))
                {
                    Assert.That(FilterEquals(GetPermission(table, "insert", role), "check", ownReportForEditableOwner), Is.True, $"{role} insert");
                    Assert.That(GetPermission(table, "update", role).GetProperty("check").GetRawText(), Does.Contain("x-hasura-editable-owners"), $"{role} update");
                }
            });
        }

        [TestCase(Roles.Modeller, "x-hasura-editable-owners")]
        [TestCase(Roles.Recertifier, "x-hasura-recertifiable-owners")]
        public void Recertifications_AreWrittenOnlyForTheCallersOwners(string role, string ownerClaim)
        {
            string ownOwner = $$$"""{"owner_id": {"_in": "{{{ownerClaim}}}"}}""";

            Assert.Multiple(() =>
            {
                foreach (string tableName in new List<string> { "recertification", "owner_recertification" })
                {
                    JsonElement table = FindTable("public", tableName);
                    Assert.That(FilterEquals(GetPermission(table, "insert", role), "check", ownOwner), Is.True, $"{tableName} insert");
                    Assert.That(FilterEquals(GetPermission(table, "update", role), "filter", ownOwner), Is.True, $"{tableName} update filter");
                    Assert.That(FilterEquals(GetPermission(table, "update", role), "check", ownOwner), Is.True, $"{tableName} update check");
                }
                JsonElement ownerUpdate = GetPermission(FindTable("public", "owner"), "update", role);
                Assert.That(ownerUpdate.GetProperty("filter").GetRawText(), Does.Contain(ownerClaim));
                Assert.That(ownerUpdate.GetProperty("check").GetRawText(), Does.Contain(ownerClaim));
            });
        }

        [Test]
        public void Alerts_UserRolesSeeAndWriteOnlyUiAndWorkflowAlerts()
        {
            JsonElement table = FindTable("public", "alert");
            const string uiAlertCodes = """{"alert_code": {"_in": [2, 31]}}""";

            Assert.Multiple(() =>
            {
                foreach (string role in UiUserRoles)
                {
                    Assert.That(FilterEquals(GetPermission(table, "select", role), "filter", uiAlertCodes), Is.True, $"{role} select");
                    Assert.That(FilterEquals(GetPermission(table, "insert", role), "check", uiAlertCodes), Is.True, $"{role} insert");
                    Assert.That(FilterEquals(GetPermission(table, "update", role), "filter", uiAlertCodes), Is.True, $"{role} update");
                    Assert.That(GetPermission(table, "update", role).GetProperty("check").GetRawText(), Does.Contain("X-Hasura-User-Id"), $"{role} acknowledges as itself");
                }
            });
        }

        [Test]
        public void DataIssues_UserRolesSeeAndWriteOnlyVisibleManagements()
        {
            JsonElement table = FindTable("public", "log_data_issue");
            const string visibleOrNone = """{"_or": [{"issue_mgm_id": {"_is_null": true}}, {"issue_mgm_id": {"_in": "x-hasura-visible-managements"}}]}""";

            Assert.Multiple(() =>
            {
                foreach (string role in UiUserRoles)
                {
                    Assert.That(FilterEquals(GetPermission(table, "select", role), "filter", visibleOrNone), Is.True, $"{role} select");
                    Assert.That(FilterEquals(GetPermission(table, "insert", role), "check", visibleOrNone), Is.True, $"{role} insert");
                }
            });
        }

        [OneTimeSetUp]
        public void LoadMetadata()
        {
            string? metadataPath = ResolveMetadataPath();
            if (metadataPath is null)
            {
                Assert.Ignore("Hasura metadata is not available in this environment.");
                return;
            }
            metadata = JsonDocument.Parse(File.ReadAllText(metadataPath));
        }

        [OneTimeTearDown]
        public void DisposeMetadata()
        {
            metadata?.Dispose();
        }

        private JsonElement FindTable(string schemaName, string tableName)
        {
            IEnumerable<JsonElement> tables = metadata.RootElement
                .GetProperty("args")
                .GetProperty("metadata")
                .GetProperty("sources")
                .EnumerateArray()
                .SelectMany(source => source.GetProperty("tables").EnumerateArray());

            foreach (JsonElement table in tables)
            {
                JsonElement identifier = table.GetProperty("table");
                if (identifier.GetProperty("schema").GetString() == schemaName
                    && identifier.GetProperty("name").GetString() == tableName)
                {
                    return table;
                }
            }
            throw new AssertionException($"Table '{schemaName}.{tableName}' is not tracked in the Hasura metadata.");
        }

        private string? GetComputedFieldSessionArgument(string schemaName, string tableName, string computedField)
        {
            JsonElement field = FindTable(schemaName, tableName).GetProperty("computed_fields").EnumerateArray()
                .Single(entry => entry.GetProperty("name").GetString() == computedField);
            return field.GetProperty("definition").TryGetProperty("session_argument", out JsonElement argument) ? argument.GetString() : null;
        }

        private static bool HasPermission(JsonElement table, string kind, string role)
        {
            return table.TryGetProperty($"{kind}_permissions", out JsonElement permissions)
                && permissions.EnumerateArray().Any(entry => entry.GetProperty("role").GetString() == role);
        }

        private static JsonElement GetPermission(JsonElement table, string kind, string role)
        {
            return table.GetProperty($"{kind}_permissions").EnumerateArray()
                .Single(entry => entry.GetProperty("role").GetString() == role)
                .GetProperty("permission");
        }

        private static bool FilterEquals(JsonElement permission, string property, string expected)
        {
            return JsonNode.DeepEquals(JsonNode.Parse(permission.GetProperty(property).GetRawText()), JsonNode.Parse(expected));
        }

        /// <summary>
        /// Finds the Hasura metadata in the repository or the installed test directory.
        /// </summary>
        private static string? ResolveMetadataPath()
        {
            DirectoryInfo? currentDirectory = new(AppContext.BaseDirectory);
            while (currentDirectory is not null)
            {
                string repositoryPath = Path.Combine(currentDirectory.FullName, "roles", "api", "files", "replace_metadata.json");
                if (File.Exists(repositoryPath))
                {
                    return repositoryPath;
                }
                string installedPath = Path.Combine(currentDirectory.FullName, "replace_metadata.json");
                if (File.Exists(installedPath))
                {
                    return installedPath;
                }
                currentDirectory = currentDirectory.Parent;
            }
            return null;
        }
    }
}
