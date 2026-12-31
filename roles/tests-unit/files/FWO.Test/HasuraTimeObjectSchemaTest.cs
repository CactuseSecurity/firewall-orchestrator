using System.Text.Json;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the Hasura metadata of time_object after its move to the firewall schema (#5493). Hasura prefixes the
    /// GraphQL names of every schema but public, so without the custom name all API calls, the importer and the C#
    /// clients that use time_object would fail at runtime. The modelling schema has a table of the same name of its own,
    /// the modelled validity of connections (#5744): it keeps the prefixed GraphQL name modelling_time_object and lies
    /// outside the database search path, so it is left out here.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class HasuraTimeObjectSchemaTest
    {
        private const string kMetadataFile = "replace_metadata.json";
        private const string kMetadataOutOfReach =
            "The Hasura metadata is not reachable in this environment, so the time_object metadata cannot be checked.";
        private const string kTable = "time_object";
        private const string kSchema = "firewall";
        private const string kModellingSchema = "modelling";

        private static readonly Lazy<FileInfo?> kMetadataFileInfo = new(LocateMetadata);

        /// <summary>
        /// The relationships the API calls and clients use to reach time objects, by the table that declares them.
        /// </summary>
        private static readonly List<string> kExpectedRelationships =
        [
            "firewall.rule_time.time_object",
            "flow.sync_skip_cause.time_object",
            "flow.timeobject.time_objects",
            "public.import_control.time_objects",
            "public.import_control.timeObjectsByRemoved",
            "public.management.time_objects"
        ];

        /// <summary>
        /// Skips the tests where the metadata file is not reachable, e.g. in a test run outside the repository.
        /// </summary>
        [SetUp]
        public void RequireMetadata()
        {
            if (kMetadataFileInfo.Value is null)
            {
                Assert.Ignore(kMetadataOutOfReach);
            }
        }

        /// <summary>
        /// The table is tracked once, in the firewall schema.
        /// </summary>
        [Test]
        public void TimeObject_IsTrackedInTheFirewallSchemaOnly()
        {
            using JsonDocument metadata = ReadMetadata();
            List<string> schemas = [.. Tables(metadata)
                .Select(table => table.GetProperty("table"))
                .Where(identifier => identifier.GetProperty("name").GetString() == kTable)
                .Select(identifier => identifier.GetProperty("schema").GetString() ?? "")
                .Where(schema => schema != kModellingSchema)];

            Assert.That(schemas, Is.EqualTo(new List<string> { kSchema }));
        }

        /// <summary>
        /// The custom name keeps the root fields and types named time_object instead of firewall_time_object.
        /// </summary>
        [Test]
        public void TimeObject_KeepsItsGraphQlNames()
        {
            using JsonDocument metadata = ReadMetadata();
            JsonElement configuration = FindTimeObject(metadata).GetProperty("configuration");

            Assert.Multiple(() =>
            {
                Assert.That(configuration.GetProperty("custom_name").GetString(), Is.EqualTo(kTable));
                Assert.That(configuration.GetProperty("custom_root_fields").EnumerateObject(), Is.Empty);
                Assert.That(configuration.GetProperty("custom_column_names").EnumerateObject(), Is.Empty);
            });
        }

        /// <summary>
        /// No relationship points to the table in its former schema, which Hasura would report as inconsistent, and
        /// the relationships used by the API calls keep their names.
        /// </summary>
        [Test]
        public void TimeObject_RelationshipsPointToTheFirewallSchema()
        {
            using JsonDocument metadata = ReadMetadata();
            List<string> relationships = [];
            List<string> wrongSchemas = [];
            foreach (JsonElement table in Tables(metadata).Where(table => !IsModellingTable(table)))
            {
                JsonElement identifier = table.GetProperty("table");
                string tableName = $"{identifier.GetProperty("schema").GetString()}.{identifier.GetProperty("name").GetString()}";
                foreach (JsonElement relationship in Relationships(table))
                {
                    string relationshipName = $"{tableName}.{relationship.GetProperty("name").GetString()}";
                    JsonElement? target = RemoteTable(relationship);
                    if (target?.GetProperty("name").GetString() == kTable)
                    {
                        relationships.Add(relationshipName);
                        if (target.Value.GetProperty("schema").GetString() != kSchema)
                        {
                            wrongSchemas.Add(relationshipName);
                        }
                    }
                    else if (relationship.GetProperty("name").GetString() == kTable)
                    {
                        relationships.Add(relationshipName);
                    }
                }
            }

            Assert.Multiple(() =>
            {
                Assert.That(wrongSchemas, Is.Empty);
                Assert.That(relationships, Is.EquivalentTo(kExpectedRelationships));
            });
        }

        /// <summary>
        /// Whether a tracked table lies in the modelling schema, whose relationships named time_object reach the modelled
        /// time objects, not the firewall table.
        /// </summary>
        private static bool IsModellingTable(JsonElement table)
        {
            return table.GetProperty("table").GetProperty("schema").GetString() == kModellingSchema;
        }

        /// <summary>
        /// The modelled time objects are tracked in the modelling schema without custom name, so their GraphQL names
        /// (modelling_time_object) never collide with the firewall table, and only modelling tables relate to them.
        /// </summary>
        [Test]
        public void ModellingTimeObject_KeepsItsPrefixedNameAndStaysInTheModellingSchema()
        {
            using JsonDocument metadata = ReadMetadata();
            JsonElement modellingTimeObject = Tables(metadata).Single(table =>
                table.GetProperty("table").GetProperty("name").GetString() == kTable && IsModellingTable(table));
            List<string> foreignTargets = [.. Tables(metadata).Where(table => !IsModellingTable(table))
                .SelectMany(Relationships)
                .Select(RemoteTable)
                .Where(target => target?.GetProperty("name").GetString() == kTable && target.Value.GetProperty("schema").GetString() == kModellingSchema)
                .Select(target => target!.Value.ToString())];

            Assert.Multiple(() =>
            {
                Assert.That(modellingTimeObject.TryGetProperty("configuration", out JsonElement configuration)
                    && configuration.TryGetProperty("custom_name", out _), Is.False);
                Assert.That(foreignTargets, Is.Empty);
            });
        }

        /// <summary>
        /// Returns the remote table a relationship names, or null if it uses a column of its own table, as object
        /// relationships do.
        /// </summary>
        private static JsonElement? RemoteTable(JsonElement relationship)
        {
            JsonElement usage = relationship.GetProperty("using");
            if (usage.TryGetProperty("foreign_key_constraint_on", out JsonElement constraint)
                && constraint.ValueKind == JsonValueKind.Object
                && constraint.TryGetProperty("table", out JsonElement table))
            {
                return table;
            }
            if (usage.TryGetProperty("manual_configuration", out JsonElement manual)
                && manual.TryGetProperty("remote_table", out JsonElement remoteTable))
            {
                return remoteTable;
            }
            return null;
        }

        /// <summary>
        /// Returns the object and array relationships of a tracked table.
        /// </summary>
        private static IEnumerable<JsonElement> Relationships(JsonElement table)
        {
            return Enumerate(table, "object_relationships").Concat(Enumerate(table, "array_relationships"));
        }

        /// <summary>
        /// Returns the entries of an array property of a tracked table, or none if the table has no such property.
        /// </summary>
        private static List<JsonElement> Enumerate(JsonElement table, string property)
        {
            return table.TryGetProperty(property, out JsonElement entries) ? [.. entries.EnumerateArray()] : [];
        }

        /// <summary>
        /// Returns the metadata entry of time_object in the firewall schema; fails if there is not exactly one.
        /// </summary>
        private static JsonElement FindTimeObject(JsonDocument metadata)
        {
            return Tables(metadata).Single(table =>
                table.GetProperty("table").GetProperty("name").GetString() == kTable
                && table.GetProperty("table").GetProperty("schema").GetString() == kSchema);
        }

        /// <summary>
        /// Returns the tracked tables of all sources of the metadata.
        /// </summary>
        private static IEnumerable<JsonElement> Tables(JsonDocument metadata)
        {
            return metadata.RootElement.GetProperty("args").GetProperty("metadata").GetProperty("sources")
                .EnumerateArray().SelectMany(source => source.GetProperty("tables").EnumerateArray());
        }

        /// <summary>
        /// Parses the metadata file; the caller disposes the document.
        /// </summary>
        private static JsonDocument ReadMetadata()
        {
            FileInfo metadataFile = kMetadataFileInfo.Value ?? throw new InvalidOperationException(kMetadataOutOfReach);
            return JsonDocument.Parse(File.ReadAllText(metadataFile.FullName));
        }

        /// <summary>
        /// Searches the metadata file from the test binaries upwards, in the repository layout and next to the
        /// installed tests, or returns null if neither is found.
        /// </summary>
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
