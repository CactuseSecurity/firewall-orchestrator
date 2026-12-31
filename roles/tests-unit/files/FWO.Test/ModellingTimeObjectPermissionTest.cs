using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura permissions of the modelled time objects (#5744): a time object is never deleted, only marked
    /// removed, and only while no active connection uses it; otherwise a removed time object could take the time limit
    /// away from a connection. Only active connections of other apps keep an app from changing it, and the removal is not
    /// set on insert.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingTimeObjectPermissionTest
    {
        private const string kMetadataFile = "replace_metadata.json";
        private const string kMetadataOutOfReach =
            "The Hasura metadata is not reachable in this environment, so the time object permissions cannot be checked.";
        private const string kModellingSchema = "modelling";
        private const string kTimeObjectTable = "time_object";
        private const string kModeller = "modeller";
        private const string kRemoved = "removed";
        private const string kRemovalDate = "removal_date";

        // after an update, a removed time object must not be used by any active connection
        private const string kRemovalCheck =
            """{"_or":[{"removed":{"_eq":false}},{"_not":{"connections":{"removed":{"_eq":false}}}}]}""";

        // only active connections of apps the user may not change keep the time object from being changed
        private const string kOtherAppsBlock =
            """{"_not":{"connections":{"_and":[{"removed":{"_eq":false}},{"app_id":{"_nin":"x-hasura-editable-owners"}}]}}}""";

        private static readonly List<string> kReaders = ["auditor", "middleware-server", "modeller", "recertifier"];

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
        public void TimeObject_CannotBeDeletedByAnyRole()
        {
            JsonElement table = ReadTimeObjectTable();

            bool hasDeletePermissions = table.TryGetProperty("delete_permissions", out JsonElement permissions) && permissions.GetArrayLength() > 0;

            Assert.That(hasDeletePermissions, Is.False, "deleting only marks a time object removed, so removed connections keep their reference");
        }

        [Test]
        public void TimeObject_IsOnlyMarkedRemovedWhileNoActiveConnectionUsesIt()
        {
            JsonElement update = ModellerPermission(ReadTimeObjectTable(), "update_permissions");

            Assert.Multiple(() =>
            {
                Assert.That(Columns(update), Does.Contain(kRemoved).And.Contain(kRemovalDate));
                Assert.That(JsonNode.DeepEquals(JsonNode.Parse(update.GetProperty("check").GetRawText()), JsonNode.Parse(kRemovalCheck)), Is.True,
                    "the check after an update keeps a time object of an active connection from being removed");
            });
        }

        [Test]
        public void TimeObject_OnlyActiveConnectionsOfOtherAppsBlockChanges()
        {
            JsonElement filter = ModellerPermission(ReadTimeObjectTable(), "update_permissions").GetProperty("filter");

            JsonElement otherAppsBlock = filter.GetProperty("_and").EnumerateArray().First();

            Assert.That(JsonNode.DeepEquals(JsonNode.Parse(otherAppsBlock.GetRawText()), JsonNode.Parse(kOtherAppsBlock)), Is.True);
        }

        [Test]
        public void TimeObject_RemovalIsNotSetOnInsertButReadable()
        {
            JsonElement table = ReadTimeObjectTable();
            List<string> insertColumns = Columns(ModellerPermission(table, "insert_permissions"));
            List<string> readersOfRemoval = [.. table.GetProperty("select_permissions").EnumerateArray()
                .Where(permission => Columns(permission.GetProperty("permission")).Contains(kRemoved))
                .Select(permission => permission.GetProperty("role").GetString() ?? "")];

            Assert.Multiple(() =>
            {
                Assert.That(insertColumns, Does.Not.Contain(kRemoved).And.Not.Contain(kRemovalDate));
                Assert.That(readersOfRemoval, Is.SupersetOf(kReaders));
            });
        }

        private static List<string> Columns(JsonElement permission) =>
            [.. permission.GetProperty("columns").EnumerateArray().Select(column => column.GetString() ?? "")];

        private static JsonElement ModellerPermission(JsonElement table, string kind) =>
            table.GetProperty(kind).EnumerateArray().Single(permission => permission.GetProperty("role").GetString() == kModeller).GetProperty("permission");

        private static JsonElement ReadTimeObjectTable()
        {
            FileInfo metadataFile = kMetadataFileInfo.Value ?? throw new InvalidOperationException(kMetadataOutOfReach);
            using JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(metadataFile.FullName));
            IEnumerable<JsonElement> tables = metadata.RootElement.GetProperty("args").GetProperty("metadata").GetProperty("sources")
                .EnumerateArray().SelectMany(source => source.GetProperty("tables").EnumerateArray());
            foreach (JsonElement table in tables)
            {
                JsonElement declaration = table.GetProperty("table");
                if (declaration.GetProperty("name").GetString() == kTimeObjectTable && declaration.GetProperty("schema").GetString() == kModellingSchema)
                {
                    return table.Clone();
                }
            }
            throw new InvalidOperationException($"{kModellingSchema}.{kTimeObjectTable} is not tracked in {kMetadataFile}.");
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
