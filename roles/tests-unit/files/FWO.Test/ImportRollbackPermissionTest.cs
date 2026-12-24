using System.Text.Json;
using System.Text.RegularExpressions;
using FWO.Api.Client.Queries;
using FWO.Basics;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura permissions behind the rollback of a failed import. The importer sends the shared
    /// fragment rollbackImportDataFields with the importer role. Hasura rejects the whole mutation if a single
    /// statement lacks a permission, and the rollback of a failed import then fails on every installation.
    /// Nothing in the build sends the mutation to Hasura, which is why the permissions are checked statically.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class ImportRollbackPermissionTest
    {
        private const string kMetadataFile = "replace_metadata.json";
        private const string kMetadataOutOfReach =
            "The Hasura metadata is not reachable in this environment, so the rollback permissions cannot be checked.";
        private const string kPublicSchema = "public";
        private const string kDeletePrefix = "delete_";
        private const string kUpdatePrefix = "update_";
        private const string kRemovedColumn = "removed";

        private static readonly Regex kMutationFieldPattern = MyRegex();
        private static readonly List<string> kChangelogTables = ["changelog_rule", "changelog_object", "changelog_service", "changelog_user"];
        private static readonly Lazy<FileInfo?> kMetadataFileInfo = new(LocateMetadata);

        [SetUp]
        public void RequireMetadata()
        {
            if (kMetadataFileInfo.Value is null)
            {
                Assert.Ignore(kMetadataOutOfReach);
            }
        }

        /// <summary>
        /// Every delete in the fragment is allowed for the importer, and every update may reset the removed column.
        /// </summary>
        [Test]
        public void RollbackFragment_IsFullyPermittedForTheImporter()
        {
            Dictionary<string, (string Kind, JsonElement Table)> tablesByRootField = ReadTablesByRootField();
            List<string> fields = ReadFragmentFields();
            List<string> problems = [];

            foreach (string field in fields)
            {
                if (!tablesByRootField.TryGetValue(field, out (string Kind, JsonElement Table) target))
                {
                    problems.Add($"{field}: no table in the metadata");
                    continue;
                }
                JsonElement? permission = FindImporterPermission(target.Table, target.Kind);
                if (permission is null)
                {
                    problems.Add($"{field}: no {target.Kind} permission for the importer");
                }
                else if (target.Kind == "update_permissions" && !AllowsColumn(permission.Value, kRemovedColumn))
                {
                    problems.Add($"{field}: the importer may not update {kRemovedColumn}");
                }
            }

            Assert.Multiple(() =>
            {
                Assert.That(fields, Is.Not.Empty);
                Assert.That(problems, Is.Empty);
            });
        }

        /// <summary>
        /// The changelog of a failed import is removed with its data, since its import_control row is kept.
        /// The importer may only delete changelog rows that belong to an import.
        /// </summary>
        [Test]
        public void ImporterDeletesChangelogOnlyOfImports()
        {
            Dictionary<string, (string Kind, JsonElement Table)> tablesByRootField = ReadTablesByRootField();
            List<string> fields = ReadFragmentFields();

            Assert.Multiple(() =>
            {
                foreach (string table in kChangelogTables)
                {
                    string field = kDeletePrefix + table;
                    Assert.That(fields, Does.Contain(field));
                    JsonElement? permission = FindImporterPermission(tablesByRootField[field].Table, "delete_permissions");
                    Assert.That(permission, Is.Not.Null, table);
                    Assert.That(permission is null ? null : JsonSerializer.Serialize(permission.Value.GetProperty("filter")), Is.EqualTo("{\"control_id\":{\"_is_null\":false}}"), table);
                }
            });
        }

        private static List<string> ReadFragmentFields()
        {
            return kMutationFieldPattern.Matches(ImportQueries.rollbackImportDataFields)
                .Select(match => match.Groups[1].Value)
                .ToList();
        }

        private static Dictionary<string, (string Kind, JsonElement Table)> ReadTablesByRootField()
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(kMetadataFileInfo.Value!.FullName));
            JsonElement tables = document.RootElement.GetProperty("args").GetProperty("metadata")
                .GetProperty("sources")[0].GetProperty("tables");
            Dictionary<string, (string Kind, JsonElement Table)> tablesByRootField = [];
            foreach (JsonElement table in tables.EnumerateArray())
            {
                JsonElement tableClone = table.Clone();
                string baseName = RootFieldBaseName(tableClone);
                tablesByRootField[kDeletePrefix + baseName] = ("delete_permissions", tableClone);
                tablesByRootField[kUpdatePrefix + baseName] = ("update_permissions", tableClone);
            }
            return tablesByRootField;
        }

        private static string RootFieldBaseName(JsonElement table)
        {
            if (table.TryGetProperty("configuration", out JsonElement configuration)
                && configuration.TryGetProperty("custom_name", out JsonElement customName))
            {
                return customName.GetString() ?? "";
            }
            JsonElement tableName = table.GetProperty("table");
            string schema = tableName.GetProperty("schema").GetString() ?? "";
            string name = tableName.GetProperty("name").GetString() ?? "";
            return schema == kPublicSchema ? name : $"{schema}_{name}";
        }

        private static JsonElement? FindImporterPermission(JsonElement table, string kind)
        {
            if (!table.TryGetProperty(kind, out JsonElement permissions))
            {
                return null;
            }
            foreach (JsonElement permission in permissions.EnumerateArray())
            {
                if (permission.GetProperty("role").GetString() == Roles.Importer)
                {
                    return permission.GetProperty("permission");
                }
            }
            return null;
        }

        private static bool AllowsColumn(JsonElement permission, string column)
        {
            if (!permission.TryGetProperty("columns", out JsonElement columns))
            {
                return false;
            }
            return columns.ValueKind == JsonValueKind.String
                ? columns.GetString() == "*"
                : columns.EnumerateArray().Any(entry => entry.GetString() == column);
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

        [GeneratedRegex(@"\b((?:delete|update)_\w+)\s*\(", RegexOptions.Compiled)]
        private static partial Regex MyRegex();
    }
}
