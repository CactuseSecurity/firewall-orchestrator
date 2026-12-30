using System.Text.Json;
using System.Text.Json.Nodes;
using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura write boundary of the approver role on request tasks: an approver may only create or delete
    /// pending object tasks of a locked ticket while the task is within the state range of the active approval phase,
    /// and may not delete a task that already has implementation tasks.
    /// </summary>
    [TestFixture]
    internal class ApproverReqTaskPermissionTest
    {
        private const string kPhaseRelationship = "workflow_configuration_phases";

        private const string kApprovalPhaseWindow = """
            {"workflow_configuration_phases": {"_and": [
                {"phase": {"_eq": "approval"}},
                {"workflow_configuration": {"is_active": {"_eq": true}}},
                {"state_matrix_phase": {"_and": [
                    {"lowest_input_state": {"_clte": ["$", "state_id"]}},
                    {"lowest_end_state": {"_cgt": ["$", "state_id"]}}]}}]}}
            """;

        private const string kNoImplementationTasks = """{"_not": {"impltasks": {}}}""";
        private const string kLockedTask = """{"locked": {"_eq": true}}""";
        private const string kLockedTicket = """{"ticket": {"locked": {"_eq": true}}}""";
        private const string kPendingObjectTask = """{"task_type": {"_eq": "object_create"}}""";

        [Test]
        public void ReqTask_PhaseRelationshipMapsTaskTypeToWorkflowConfigurationPhase()
        {
            JsonElement reqTaskTable = FindTable("request", "reqtask");

            JsonElement relationship = reqTaskTable.GetProperty("array_relationships").EnumerateArray()
                .Single(entry => entry.GetProperty("name").GetString() == kPhaseRelationship);
            JsonElement manualConfiguration = relationship.GetProperty("using").GetProperty("manual_configuration");
            JsonElement remoteTable = manualConfiguration.GetProperty("remote_table");

            Assert.Multiple(() =>
            {
                Assert.That(manualConfiguration.GetProperty("column_mapping").GetProperty("task_type").GetString(), Is.EqualTo("task_type"));
                Assert.That(remoteTable.GetProperty("schema").GetString(), Is.EqualTo("request"));
                Assert.That(remoteTable.GetProperty("name").GetString(), Is.EqualTo("workflow_configuration_phase"));
            });
        }

        [Test]
        public void ReqTask_ApproverInsertIsLimitedToApprovalPhaseWindow()
        {
            JsonElement reqTaskTable = FindTable("request", "reqtask");

            List<JsonNode?> conditions = GetApproverConditions(reqTaskTable, "insert_permissions", "check");

            Assert.Multiple(() =>
            {
                Assert.That(ContainsCondition(conditions, kApprovalPhaseWindow), Is.True, "approver insert must require the approval phase window");
                Assert.That(ContainsCondition(conditions, kPendingObjectTask), Is.True, "approver insert must stay limited to object tasks");
                Assert.That(ContainsCondition(conditions, kLockedTask), Is.True, "approver insert must stay limited to locked tasks");
                Assert.That(ContainsCondition(conditions, kLockedTicket), Is.True, "approver insert must stay limited to locked tickets");
            });
        }

        [Test]
        public void ReqTask_ApproverDeleteIsLimitedToApprovalPhaseWindowWithoutImplementationTasks()
        {
            JsonElement reqTaskTable = FindTable("request", "reqtask");

            List<JsonNode?> conditions = GetApproverConditions(reqTaskTable, "delete_permissions", "filter");

            Assert.Multiple(() =>
            {
                Assert.That(ContainsCondition(conditions, kApprovalPhaseWindow), Is.True, "approver delete must require the approval phase window");
                Assert.That(ContainsCondition(conditions, kNoImplementationTasks), Is.True, "approver delete must exclude tasks with implementation tasks");
                Assert.That(ContainsCondition(conditions, kPendingObjectTask), Is.True, "approver delete must stay limited to object tasks");
                Assert.That(ContainsCondition(conditions, kLockedTask), Is.True, "approver delete must stay limited to locked tasks");
                Assert.That(ContainsCondition(conditions, kLockedTicket), Is.True, "approver delete must stay limited to locked tickets");
            });
        }

        [Test]
        public void WorkflowConfigurationPhase_HasRelationshipsUsedByApproverWindow()
        {
            JsonElement phaseTable = FindTable("request", "workflow_configuration_phase");

            List<string?> objectRelationships = phaseTable.GetProperty("object_relationships").EnumerateArray()
                .Select(entry => entry.GetProperty("name").GetString())
                .ToList();

            Assert.That(objectRelationships, Does.Contain("workflow_configuration").And.Contain("state_matrix_phase"));
        }

        private JsonDocument metadata = null!;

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

        private static List<JsonNode?> GetApproverConditions(JsonElement table, string permissionProperty, string expressionProperty)
        {
            JsonElement permission = table.GetProperty(permissionProperty).EnumerateArray()
                .Single(entry => entry.GetProperty("role").GetString() == Roles.Approver)
                .GetProperty("permission");
            JsonNode? expression = JsonNode.Parse(permission.GetProperty(expressionProperty).GetRawText());
            JsonArray andConditions = expression?["_and"]?.AsArray()
                ?? throw new AssertionException($"The approver {permissionProperty} expression is no '_and' list.");
            return [.. andConditions];
        }

        private static bool ContainsCondition(List<JsonNode?> conditions, string expectedCondition)
        {
            JsonNode? expected = JsonNode.Parse(expectedCondition);
            return conditions.Any(condition => JsonNode.DeepEquals(condition, expected));
        }
    }
}
