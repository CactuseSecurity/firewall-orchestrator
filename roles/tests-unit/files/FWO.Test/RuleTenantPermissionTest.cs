using System.Text.Json;
using System.Text.Json.Nodes;
using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura read boundary of the rule tables: every role that is not allowed to see all data reads only
    /// rules of its visible managements that are relevant for its tenant.
    /// </summary>
    [TestFixture]
    internal class RuleTenantPermissionTest
    {
        private const string kVisibleManagements = """{"mgm_id": {"_in": "x-hasura-visible-managements"}}""";
        private const string kRuleOfVisibleManagement = """{"rule": {"mgm_id": {"_in": "x-hasura-visible-managements"}}}""";

        /// <summary>Roles that may read the rules of every tenant.</summary>
        private static readonly List<string> AllDataRoles = [Roles.Admin, Roles.Auditor, Roles.ReporterViewAll, Roles.Importer, Roles.MiddlewareServer];

        private JsonDocument metadata = null!;

        [TestCase("rule", kVisibleManagements, """{"rule_relevant_for_tenant": {"_eq": "true"}}""")]
        [TestCase("rule_from", kRuleOfVisibleManagement, """{"rule_from_relevant_for_tenant": {"_eq": "true"}}""")]
        [TestCase("rule_to", kRuleOfVisibleManagement, """{"rule_to_relevant_for_tenant": {"_eq": "true"}}""")]
        public void RuleTables_AreTenantFilteredForEveryRestrictedRole(string tableName, string managementCondition, string tenantCondition)
        {
            JsonElement table = FindTable("firewall", tableName);
            List<string> restrictedRoles = RestrictedSelectRoles(table);

            Assert.That(restrictedRoles, Does.Contain(Roles.Modeller).And.Contain(Roles.Reporter).And.Contain(Roles.Recertifier));
            Assert.Multiple(() =>
            {
                foreach (string role in restrictedRoles)
                {
                    List<JsonNode?> conditions = GetSelectConditions(table, role);
                    Assert.That(ContainsCondition(conditions, managementCondition), Is.True, $"{role} must only read {tableName} of visible managements");
                    Assert.That(ContainsCondition(conditions, tenantCondition), Is.True, $"{role} must only read {tableName} relevant for its tenant");
                }
            });
        }

        [Test]
        public void RuleTable_RequesterIsTenantFiltered()
        {
            JsonElement table = FindTable("firewall", "rule");

            List<JsonNode?> conditions = GetSelectConditions(table, Roles.Requester);

            Assert.That(ContainsCondition(conditions, """{"rule_relevant_for_tenant": {"_eq": "true"}}"""), Is.True);
        }

        [Test]
        public void RuleApiView_IsLimitedToVisibleManagementsForEveryRestrictedRole()
        {
            JsonElement table = FindTable("public", "rule_api");

            Assert.Multiple(() =>
            {
                foreach (string role in RestrictedSelectRoles(table))
                {
                    Assert.That(ContainsCondition(GetSelectConditions(table, role), kVisibleManagements), Is.True, $"{role} must only read rule_api of visible managements");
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

        private static List<string> RestrictedSelectRoles(JsonElement table)
        {
            return [.. table.GetProperty("select_permissions").EnumerateArray()
                .Select(entry => entry.GetProperty("role").GetString() ?? "")
                .Where(role => !AllDataRoles.Contains(role))];
        }

        private static List<JsonNode?> GetSelectConditions(JsonElement table, string role)
        {
            JsonElement permission = table.GetProperty("select_permissions").EnumerateArray()
                .Single(entry => entry.GetProperty("role").GetString() == role)
                .GetProperty("permission");
            JsonNode? filter = JsonNode.Parse(permission.GetProperty("filter").GetRawText());
            JsonArray andConditions = filter?["_and"]?.AsArray()
                ?? throw new AssertionException($"The {role} select filter is no '_and' list.");
            return [.. andConditions];
        }

        private static bool ContainsCondition(List<JsonNode?> conditions, string expectedCondition)
        {
            JsonNode? expected = JsonNode.Parse(expectedCondition);
            return conditions.Any(condition => JsonNode.DeepEquals(condition, expected));
        }
    }
}
