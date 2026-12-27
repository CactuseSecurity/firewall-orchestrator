using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura permissions of the generic (non-firewall) config items and their recertification:
    /// recertification decisions are append-only, bound to the recertifier's own DN and to owners the recertifier
    /// may recertify; config items are only written by the importer; reporters only see visible managements.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class GenericRecertPermissionTest
    {
        private const string kMetadataFile = "replace_metadata.json";
        private const string kSchema = "generic";
        private const string kMetadataOutOfReach =
            "The Hasura metadata is not reachable in this environment, so the generic recertification permissions cannot be checked.";
        private const string kRecertifier = "recertifier";
        private const string kImporter = "importer";

        private static readonly List<string> kDecisionTables = ["recertification", "owner_recertification"];
        private const string kResponsiblesClaim = "x-hasura-generic-recert-responsibles";

        private static readonly List<string> kGenericTables =
        [
            "device_type_key_config", "config_item", "recertification", "owner_recertification", "responsible_type_dev_type",
            "latest_recertification", "recert_responsible_dev_type", "config_item_recert_responsible"
        ];
        private static readonly List<string> kScopeViews = ["recert_responsible_dev_type", "config_item_recert_responsible"];

        private static readonly Lazy<FileInfo?> kMetadataFileInfo = new(LocateMetadata);

        [SetUp]
        public void RequireMetadata()
        {
            if (kMetadataFileInfo.Value is null)
            {
                Assert.Ignore(kMetadataOutOfReach);
            }
        }

        [Test]
        public void AllGenericTablesAreTracked()
        {
            foreach (string table in kGenericTables)
            {
                Assert.That(ReadTable(table), Is.Not.Null, $"{kSchema}.{table} is not tracked");
            }
        }

        /// <summary>
        /// Whoever sees the owner of an item also sees whether it is only the default owner; only the importer sets the mark.
        /// </summary>
        [Test]
        public void DefaultOwnerMark_IsReadWithTheOwnerAndWrittenByTheImporterOnly()
        {
            JsonElement configItems = ReadTable("config_item")!.Value;
            List<string> markReaders = RolesWithColumn(configItems, "select_permissions", "owner_by_default");

            Assert.Multiple(() =>
            {
                Assert.That(markReaders, Is.EquivalentTo(RolesWithColumn(configItems, "select_permissions", "owner_id")).And.Not.Empty);
                Assert.That(RolesWithColumn(configItems, "insert_permissions", "owner_by_default"), Is.EqualTo(new List<string> { kImporter }));
                Assert.That(RolesWithColumn(configItems, "update_permissions", "owner_by_default"), Is.Empty);
            });
        }

        [Test]
        public void Decisions_AreAppendOnlyForUserRoles()
        {
            foreach (string table in kDecisionTables)
            {
                JsonElement tableEntry = ReadTable(table)!.Value;
                Assert.That(Roles(tableEntry, "update_permissions"), Is.Empty, $"{table} can be updated");
                Assert.That(Roles(tableEntry, "delete_permissions"), Is.Empty, $"{table} can be deleted");
                Assert.That(Roles(tableEntry, "insert_permissions"), Is.EqualTo([kRecertifier]), $"{table} insert roles");
            }
        }

        [Test]
        public void Decisions_AreBoundToOwnDnAndRecertifiableOwners()
        {
            foreach (string table in kDecisionTables)
            {
                JsonElement permission = Permission(ReadTable(table)!.Value, "insert_permissions", kRecertifier);
                string check = JsonSerializer.Serialize(permission.GetProperty("check"));
                Assert.Multiple(() =>
                {
                    Assert.That(check, Does.Contain("{\"user_dn\":{\"_eq\":\"x-hasura-uuid\"}}"), table);
                    Assert.That(check, Does.Contain("{\"owner_id\":{\"_in\":\"x-hasura-recertifiable-owners\"}}"), table);
                    Assert.That(Columns(permission), Does.Not.Contain("recert_date"), $"{table}: recert date must be set by the database");
                    Assert.That(Columns(permission), Does.Not.Contain("next_recert_date"), $"{table}: the due date is computed when reading");
                    Assert.That(Columns(permission), Does.Not.Contain("id"), table);
                });
            }
            string itemCheck = JsonSerializer.Serialize(Permission(ReadTable("recertification")!.Value, "insert_permissions", kRecertifier).GetProperty("check"));
            // the decision names the owner of its item and of its owner recertification, and that owner is recertifiable
            Assert.That(itemCheck, Does.Contain("{\"config_item\":{\"owner_id\":{\"_ceq\":[\"$\",\"owner_id\"]}}}"));
            Assert.That(itemCheck, Does.Contain("{\"owner_recertification\":{\"owner_id\":{\"_ceq\":[\"$\",\"owner_id\"]}}}"));
            Assert.That(itemCheck, Does.Contain("{\"config_item\":{\"recert_responsibles\":{\"owner_responsible_id\":{\"_in\":\"" + kResponsiblesClaim + "\"}}}}"));
        }

        /// <summary>
        /// An owner recertification needs one of the user's responsibles of this owner that may recertify generic items,
        /// so a recertifier without generic device types for the owner cannot record one.
        /// </summary>
        [Test]
        public void OwnerDecisions_NeedAGenericResponsibleOfTheOwner()
        {
            JsonElement table = ReadTable("owner_recertification")!.Value;
            string check = JsonSerializer.Serialize(Permission(table, "insert_permissions", kRecertifier).GetProperty("check"));

            Assert.That(check, Does.Contain("{\"recert_responsible_dev_types\":{\"owner_responsible_id\":{\"_in\":\"" + kResponsiblesClaim + "\"}}}"));
            Assert.That(RemoteTable(table, "recert_responsible_dev_types"), Is.EqualTo("recert_responsible_dev_type"));
        }

        /// <summary>
        /// The scope views are read-only and a recertifier only reads the rows of its own responsibles.
        /// </summary>
        [Test]
        public void ScopeViews_AreReadOnlyAndFilteredByTheClaim()
        {
            foreach (string view in kScopeViews)
            {
                JsonElement table = ReadTable(view)!.Value;
                Assert.Multiple(() =>
                {
                    Assert.That(Roles(table, "insert_permissions"), Is.Empty, view);
                    Assert.That(Roles(table, "update_permissions"), Is.Empty, view);
                    Assert.That(Roles(table, "delete_permissions"), Is.Empty, view);
                    Assert.That(JsonSerializer.Serialize(Permission(table, "select_permissions", kRecertifier).GetProperty("filter")),
                        Is.EqualTo("{\"owner_responsible_id\":{\"_in\":\"" + kResponsiblesClaim + "\"}}"), view);
                });
            }
            Assert.That(RemoteTable(ReadTable("config_item")!.Value, "recert_responsibles"), Is.EqualTo("config_item_recert_responsible"));
        }

        /// <summary>
        /// The latest decision per item is read with the same row filters as the decisions themselves.
        /// </summary>
        [Test]
        public void LatestDecisions_AreReadLikeTheDecisions()
        {
            JsonElement decisions = ReadTable("recertification")!.Value;
            JsonElement latest = ReadTable("latest_recertification")!.Value;
            Assert.Multiple(() =>
            {
                Assert.That(Roles(latest, "select_permissions"), Is.EquivalentTo(Roles(decisions, "select_permissions")));
                foreach (string role in Roles(decisions, "select_permissions"))
                {
                    string decisionFilter = JsonSerializer.Serialize(Permission(decisions, "select_permissions", role).GetProperty("filter"));
                    string latestFilter = JsonSerializer.Serialize(Permission(latest, "select_permissions", role).GetProperty("filter"));
                    Assert.That(SessionVariables(latestFilter), Is.EquivalentTo(SessionVariables(decisionFilter)), role);
                    Assert.That(latestFilter, Does.Not.Contain("config_item"), role);
                }
            });
        }

        [Test]
        public void RecertDevTypes_AreOnlyReadByAuditorAndMiddleware()
        {
            JsonElement table = ReadTable("responsible_type_dev_type")!.Value;
            Assert.Multiple(() =>
            {
                Assert.That(Roles(table, "insert_permissions"), Is.Empty);
                Assert.That(Roles(table, "update_permissions"), Is.Empty);
                Assert.That(Roles(table, "delete_permissions"), Is.Empty);
                Assert.That(Roles(table, "select_permissions"), Is.EquivalentTo(["auditor", "middleware-server"]));
            });
        }

        [Test]
        public void ConfigItems_AreOnlyWrittenByTheImporter()
        {
            JsonElement configItem = ReadTable("config_item")!.Value;
            Assert.Multiple(() =>
            {
                Assert.That(Roles(configItem, "insert_permissions"), Is.EqualTo([kImporter]));
                Assert.That(Roles(configItem, "update_permissions"), Is.EqualTo([kImporter]));
                Assert.That(Roles(configItem, "delete_permissions"), Is.EqualTo([kImporter]));
                Assert.That(Columns(Permission(configItem, "update_permissions", kImporter)), Is.EquivalentTo(["item_order", "last_used", "removed"]));
                Assert.That(Roles(ReadTable("device_type_key_config")!.Value, "insert_permissions"), Is.Empty);
            });
        }

        [TestCase("config_item", "reporter", "x-hasura-visible-managements")]
        [TestCase("config_item", kRecertifier, "x-hasura-recertifiable-owners")]
        [TestCase("config_item", "modeller", "x-hasura-editable-owners")]
        [TestCase("recertification", "reporter", "x-hasura-visible-managements")]
        [TestCase("owner_recertification", "reporter", "x-hasura-tenant-id")]
        public void Select_OfScopedRolesIsFiltered(string table, string role, string sessionVariable)
        {
            JsonElement permission = Permission(ReadTable(table)!.Value, "select_permissions", role);

            Assert.That(JsonSerializer.Serialize(permission.GetProperty("filter")), Does.Contain(sessionVariable));
        }

        private static JsonElement Permission(JsonElement table, string kind, string role)
        {
            return table.GetProperty(kind).EnumerateArray().Single(entry => entry.GetProperty("role").GetString() == role).GetProperty("permission");
        }

        private static List<string> Roles(JsonElement table, string kind)
        {
            return table.TryGetProperty(kind, out JsonElement permissions)
                ? [.. permissions.EnumerateArray().Select(entry => entry.GetProperty("role").GetString() ?? "")]
                : [];
        }

        private static List<string> SessionVariables(string filter)
        {
            return [.. SessionVariablePattern().Matches(filter).Select(match => match.Value).Distinct()];
        }

        [GeneratedRegex("x-hasura-[a-z-]+")]
        private static partial Regex SessionVariablePattern();

        private static string? RemoteTable(JsonElement table, string relationship)
        {
            return table.GetProperty("array_relationships").EnumerateArray()
                .Single(entry => entry.GetProperty("name").GetString() == relationship)
                .GetProperty("using").GetProperty("manual_configuration").GetProperty("remote_table").GetProperty("name").GetString();
        }

        private static List<string> Columns(JsonElement permission)
        {
            return [.. permission.GetProperty("columns").EnumerateArray().Select(column => column.GetString() ?? "")];
        }

        private static List<string> RolesWithColumn(JsonElement tableEntry, string permissionKind, string column)
        {
            if (!tableEntry.TryGetProperty(permissionKind, out JsonElement permissions))
            {
                return [];
            }
            return [.. permissions.EnumerateArray()
                .Where(permission => permission.GetProperty("permission").GetProperty("columns").EnumerateArray().Any(entry => entry.GetString() == column))
                .Select(permission => permission.GetProperty("role").GetString() ?? "")];
        }

        private static JsonElement? ReadTable(string tableName)
        {
            FileInfo metadataFile = kMetadataFileInfo.Value ?? throw new InvalidOperationException(kMetadataOutOfReach);
            using JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(metadataFile.FullName));
            foreach (JsonElement table in metadata.RootElement.GetProperty("args").GetProperty("metadata")
                .GetProperty("sources").EnumerateArray().SelectMany(source => source.GetProperty("tables").EnumerateArray()))
            {
                JsonElement declaration = table.GetProperty("table");
                if (declaration.GetProperty("name").GetString() == tableName && declaration.GetProperty("schema").GetString() == kSchema)
                {
                    return table.Clone();
                }
            }
            return null;
        }

        private static FileInfo? LocateMetadata()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                FileInfo repository = new(Path.Combine(directory.FullName, "roles", "api", "files", kMetadataFile));
                FileInfo installed = new(Path.Combine(directory.FullName, kMetadataFile));
                if (repository.Exists)
                {
                    return repository;
                }
                if (installed.Exists)
                {
                    return installed;
                }
                directory = directory.Parent;
            }
            return null;
        }
    }
}
