using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Pins the Flow eligibility permissions in the Hasura metadata (SEC-09).
    /// The predicate lives in three places that have to agree: FlowObjectEligibility in C#, the select
    /// filters on the Flow catalog tables, and the insert/update checks on request.reqelement. Nothing
    /// in the build applies replace_metadata.json, so a change that silently drops one of the conditions
    /// would otherwise first show up as a hole in a running installation.
    /// This test reads the file the installer posts, so it also fails when the file stops being valid
    /// json. It does not replace applying the metadata to a running Hasura, which is what proves an
    /// expression is one Hasura accepts at all; that belongs in the installation test.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class HasuraFlowPermissionsTest
    {
        private static readonly List<string> kWorkflowRoles = ["approver", "implementer", "planner", "requester", "reviewer"];
        private static readonly List<string> kReqElementInsertRoles = ["approver", "modeller", "requester"];
        private static readonly List<string> kReqElementUpdateRoles = ["approver", "requester"];
        private static readonly List<string> kFlowCatalogTables = ["nwobject", "nwgroup", "nwgroup_member", "svcobject", "svcgroup", "svcgroup_member", "timeobject"];
        private static readonly Dictionary<string, List<string>> kFlowGroupMemberRelationships = new()
        {
            ["nwgroup_member"] = ["nwgroup", "nwobject"],
            ["svcgroup_member"] = ["svcgroup", "svcobject"]
        };
        private static readonly List<string> kFlowNamedTables = ["nwobject", "nwgroup", "svcobject", "svcgroup", "timeobject"];
        private static readonly List<string> kAuditorReadableFlowTables = ["nwobject", "nwgroup", "nwgroup_member", "svcobject", "svcgroup", "svcgroup_member", "timeobject"];
        private static readonly List<string> kWritePermissionKinds = ["insert_permissions", "update_permissions", "delete_permissions"];
        private static readonly List<string> kUnrestrictedReadRoles = ["middleware-server", "auditor"];
        private const string kAuditorRole = "auditor";
        private static readonly List<string> kFlowRelationships = ["flow_nwobject", "flow_nwgroup", "flow_svcobject", "flow_svcgroup"];
        private const string kShownCondition = "\"show_in_request_module\":{\"_eq\":true}";
        private const string kNotRetiredCondition = "\"removed_date\":{\"_is_null\":true}";
        private const string kLiveStateCondition = "\"state\":{\"_in\":[\"requested\",\"implemented\"]}";
        private const string kNonNegativeProtocolCondition = "\"ip_proto_id\":{\"_gte\":0}";

        private JsonNode metadata = null!;

        [OneTimeSetUp]
        public void LoadMetadata()
        {
            string metadataPath = ResolveMetadataPath();
            if (!File.Exists(metadataPath))
            {
                Assert.Ignore($"The Hasura metadata was not found at '{metadataPath}'.");
            }

            metadata = JsonNode.Parse(File.ReadAllText(metadataPath))
                ?? throw new AssertionException("The Hasura metadata is empty.");
        }

        /// <summary>
        /// A workflow role may only see catalog entries that are offered, not retired and live. The
        /// protocol of an entry is deliberately not part of this: the canonical ANY service is a live
        /// entry the platform attaches itself, and hiding its row would stop a stored ticket that
        /// carries it from being confirmed as live.
        /// </summary>
        [Test]
        public void FlowCatalogSelectFilters_LetAWorkflowRoleSeeLiveEntriesOnly()
        {
            foreach (string tableName in kFlowCatalogTables)
            {
                JsonNode table = FindTable("flow", tableName);
                foreach (string role in RolesWith(table, "select_permissions", kWorkflowRoles))
                {
                    string filter = Serialize(FindPermission(table, "select_permissions", role)?["filter"]);
                    Assert.Multiple(() =>
                    {
                        Assert.That(filter, Does.Contain(kShownCondition), $"flow.{tableName} / {role}");
                        Assert.That(filter, Does.Contain(kNotRetiredCondition), $"flow.{tableName} / {role}");
                        Assert.That(filter, Does.Contain(kLiveStateCondition), $"flow.{tableName} / {role}");
                        Assert.That(filter, Does.Not.Contain(kNonNegativeProtocolCondition), $"flow.{tableName} / {role}");
                    });
                }
            }
        }

        /// <summary>
        /// A workflow role sees a group member only when both its group and its member object are visible
        /// to it, so the group lookup of the approval editor never reveals a hidden or retired object.
        /// </summary>
        [Test]
        public void FlowGroupMemberSelectFilters_HoldGroupAndMemberToBeingLive()
        {
            foreach ((string tableName, List<string> relationships) in kFlowGroupMemberRelationships)
            {
                JsonNode table = FindTable("flow", tableName);
                foreach (string role in RolesWith(table, "select_permissions", kWorkflowRoles))
                {
                    string filter = Serialize(FindPermission(table, "select_permissions", role)?["filter"]);
                    Assert.Multiple(() =>
                    {
                        foreach (string relationship in relationships)
                        {
                            Assert.That(filter, Does.Contain($"\"{relationship}\":{{\"_and\":[{{{kShownCondition}}},{{{kNotRetiredCondition}}},{{{kLiveStateCondition}}}]}}"),
                                $"flow.{tableName} / {role} / {relationship}");
                        }
                    });
                }
            }
        }

        /// <summary>
        /// The middleware runs the flow sync and the flow creation, so it has to see the whole catalog.
        /// </summary>
        [Test]
        public void FlowCatalogSelectFilters_LeaveTheMiddlewareUnfiltered()
        {
            foreach (string tableName in kFlowCatalogTables)
            {
                JsonNode table = FindTable("flow", tableName);
                Assert.That(Serialize(FindPermission(table, "select_permissions", "middleware-server")?["filter"]), Is.EqualTo("{}"),
                    $"flow.{tableName}");
            }
        }

        /// <summary>
        /// The flow sync names new flow objects in a final step (FlowNaming), so the middleware has to be allowed to write
        /// the name. Without it the naming step fails on every run.
        /// </summary>
        [Test]
        public void FlowObjectTables_LetTheMiddlewareWriteTheName()
        {
            Assert.Multiple(() =>
            {
                foreach (string tableName in kFlowNamedTables)
                {
                    JsonNode table = FindTable("flow", tableName);
                    List<string> columns = [.. (FindPermission(table, "update_permissions", "middleware-server")?["columns"]?.AsArray() ?? [])
                        .Select(column => column?.GetValue<string>() ?? "")];
                    Assert.That(columns, Does.Contain("name"), $"flow.{tableName}");
                }
            });
        }

        /// <summary>
        /// The auditor views the Flow settings, so it reads the whole catalog including retired and hidden
        /// entries, but it must never write to any Flow table.
        /// </summary>
        [Test]
        public void FlowTables_LetTheAuditorReadEverythingButWriteNothing()
        {
            Assert.Multiple(() =>
            {
                foreach (string tableName in kAuditorReadableFlowTables)
                {
                    JsonNode table = FindTable("flow", tableName);
                    Assert.That(Serialize(FindPermission(table, "select_permissions", kAuditorRole)?["filter"]), Is.EqualTo("{}"),
                        $"flow.{tableName}");
                }
                foreach (JsonNode table in FindTables(metadata).Where(candidate => candidate["table"]?["schema"]?.GetValue<string>() == "flow"))
                {
                    foreach (string permissionKind in kWritePermissionKinds)
                    {
                        Assert.That(FindPermission(table, permissionKind, kAuditorRole), Is.Null,
                            $"flow.{table["table"]?["name"]?.GetValue<string>()} / {permissionKind}");
                    }
                }
            });
        }

        /// <summary>
        /// An inserted request element is authored by the user in full, so it is held to what the request
        /// module offers: a live entry that is not one of the internal representations.
        /// </summary>
        [Test]
        public void ReqElementInsertChecks_HoldEveryAttachedEntryToWhatTheRequestModuleOffers()
        {
            JsonNode table = FindTable("request", "reqelement");
            foreach (string role in RolesWith(table, "insert_permissions", kReqElementInsertRoles))
            {
                string check = Serialize(FindPermission(table, "insert_permissions", role)?["check"]);
                AssertLifecycleConditionsArePresent(check, $"insert / {role}");
                Assert.Multiple(() =>
                {
                    // the element carries its own protocol, and the service entry it names carries one too
                    Assert.That(check, Does.Contain($"{{\"_or\":[{{\"ip_proto_id\":{{\"_is_null\":true}}}},{{{kNonNegativeProtocolCondition}}}]}}"),
                        $"insert / {role}");
                    Assert.That(check, Does.Contain($"{{{kLiveStateCondition}}},{{{kNonNegativeProtocolCondition}}}"), $"insert / {role}");
                });
            }
        }

        /// <summary>
        /// An update rewrites the whole row, including the values the platform itself wrote, and Hasura
        /// evaluates the check against the resulting row whether or not those columns were touched. The
        /// lifecycle conditions therefore stay, while the request-module-only protocol conditions must
        /// not, or every later save of a ticket carrying the canonical ANY service or the ANY IP
        /// protocol would fail.
        /// </summary>
        [Test]
        public void ReqElementUpdateChecks_HoldEveryAttachedEntryToBeingLive()
        {
            JsonNode table = FindTable("request", "reqelement");
            foreach (string role in RolesWith(table, "update_permissions", kReqElementUpdateRoles))
            {
                string check = Serialize(FindPermission(table, "update_permissions", role)?["check"]);
                AssertLifecycleConditionsArePresent(check, $"update / {role}");
                Assert.That(check, Does.Not.Contain(kNonNegativeProtocolCondition), $"update / {role}");
            }
        }

        /// <summary>
        /// Asserts that the check names every Flow relationship and holds each of them to being live.
        /// </summary>
        /// <param name="check">The serialized check expression.</param>
        /// <param name="context">Names the permission in an assertion message.</param>
        private static void AssertLifecycleConditionsArePresent(string check, string context)
        {
            Assert.Multiple(() =>
            {
                foreach (string relationship in kFlowRelationships)
                {
                    Assert.That(check, Does.Contain($"\"{relationship}\""), $"{context} / {relationship}");
                }
                Assert.That(check, Does.Contain(kShownCondition), context);
                Assert.That(check, Does.Contain(kNotRetiredCondition), context);
                Assert.That(check, Does.Contain(kLiveStateCondition), context);
            });
        }

        /// <summary>
        /// Asserts that exactly the expected user roles hold the given permission, then hands them back.
        /// The set is stated here rather than read out of the metadata: a list derived from the file under
        /// test would still pass when a role's permission is deleted outright, and would not notice a new
        /// role added without one - the two regressions most worth catching.
        /// The middleware and the auditor are left out, their read access is unrestricted by design and pinned separately.
        /// </summary>
        /// <param name="table">The table node to read.</param>
        /// <param name="permissionKind">Name of the permission list.</param>
        /// <param name="expectedRoles">The user roles that must hold such a permission, and no others.</param>
        /// <returns>The expected roles, so the caller can check each permission in turn.</returns>
        private static List<string> RolesWith(JsonNode table, string permissionKind, List<string> expectedRoles)
        {
            List<string> roles = [.. (table[permissionKind]?.AsArray() ?? [])
                .Select(permission => permission?["role"]?.GetValue<string>() ?? "")
                .Where(role => role.Length > 0 && !IsPinnedSeparately(role, permissionKind))];
            Assert.That(roles, Is.EquivalentTo(expectedRoles),
                $"the roles holding a {permissionKind} on this table changed - every one of them needs the eligibility predicate");
            return expectedRoles;
        }

        /// <summary>
        /// The middleware is unrestricted for every permission, the auditor only for reading.
        /// </summary>
        private static bool IsPinnedSeparately(string role, string permissionKind)
        {
            bool unrestrictedReader = permissionKind == "select_permissions" && kUnrestrictedReadRoles.Contains(role);
            return unrestrictedReader || role == "middleware-server";
        }

        private JsonNode FindTable(string schema, string name)
        {
            JsonNode? table = FindTables(metadata)
                .FirstOrDefault(candidate => candidate["table"]?["schema"]?.GetValue<string>() == schema
                    && candidate["table"]?["name"]?.GetValue<string>() == name);
            return table ?? throw new AssertionException($"The table {schema}.{name} is missing from the metadata.");
        }

        private static JsonNode? FindPermission(JsonNode table, string permissionKind, string role)
        {
            return (table[permissionKind]?.AsArray() ?? [])
                .FirstOrDefault(permission => permission?["role"]?.GetValue<string>() == role)?["permission"];
        }

        /// <summary>
        /// Walks the metadata for every table list, wherever the source structure keeps it.
        /// </summary>
        /// <param name="node">The node to descend into.</param>
        /// <returns>Every table entry found below it.</returns>
        private static IEnumerable<JsonNode> FindTables(JsonNode? node)
        {
            if (node is JsonObject jsonObject)
            {
                foreach (KeyValuePair<string, JsonNode?> property in jsonObject)
                {
                    if (property.Key == "tables" && property.Value is JsonArray tables)
                    {
                        foreach (JsonNode? table in tables.Where(table => table?["table"] != null))
                        {
                            yield return table!;
                        }
                    }
                    foreach (JsonNode table in FindTables(property.Value))
                    {
                        yield return table;
                    }
                }
            }
            else if (node is JsonArray jsonArray)
            {
                foreach (JsonNode table in jsonArray.SelectMany(FindTables))
                {
                    yield return table;
                }
            }
        }

        /// <summary>
        /// Serializes an expression without whitespace, so a condition can be matched as written here
        /// regardless of how the file is indented.
        /// </summary>
        /// <param name="node">The expression node, null when the permission is missing.</param>
        /// <returns>The compact json of the expression, or an empty object when there is none.</returns>
        private static string Serialize(JsonNode? node)
        {
            return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) ?? "{}";
        }

        /// <summary>
        /// Locates replace_metadata.json relative to the api call directory the tests already resolve.
        /// </summary>
        /// <returns>The absolute path of the metadata the installer posts.</returns>
        private static string ResolveMetadataPath()
        {
            string? commonFilesPath = Environment.GetEnvironmentVariable("FWO_BASE_DIR");
            return string.IsNullOrEmpty(commonFilesPath)
                ? ""
                : Path.GetFullPath(Path.Combine(commonFilesPath, "..", "..", "api", "files", "replace_metadata.json"));
        }
    }
}
