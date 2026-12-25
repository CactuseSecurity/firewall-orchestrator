using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Pins the labelling schema (issue #4949) across the places that have to agree: the creation scripts of a new
    /// installation, the upgrade script of existing installations and the Hasura metadata. Nothing in the build runs
    /// the sql, so a table missing in the upgrade or the metadata or a permission granted too widely would first show
    /// up in a running installation.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class LabellingSchemaTest
    {
        private const string kSchema = "labelling";
        private const string kCreationTablesFile = "fworch-create-tables-labelling.sql";
        private const string kFirewallTablesFile = "fworch-create-tables-firewall.sql";
        private const string kForeignKeysFile = "fworch-create-foreign-keys.sql";
        private const string kIndicesFile = "fworch-create-indices.sql";
        private const string kFillConfigFile = "fworch-fill-config.sql";
        private const string kFillStmFile = "fworch-fill-stm.sql";
        private const string kLabellingSchemaUpgrade = "create schema if not exists labelling;";
        private const string kLabelLogicSetting = "'labelLogic'";
        private const string kAppKeySetting = "('appLabelKey', 'App', 0)";
        private const string kAppKeyRelationship = "app_label_key_configs";
        private const string kNotAppKeyCheck = "{\"label_key\":{\"_not\":{\"app_label_key_configs\":{\"config_key\":{\"_eq\":\"appLabelKey\"},\"config_user\":{\"_eq\":0}}}}}";
        private const string kMetadataFile = "replace_metadata.json";
        private const string kMiddlewareRole = "middleware-server";
        private const string kImporterRole = "importer";
        private const string kAuditorRole = "auditor";
        private const string kRemovedEventColumn = "removed_event_id";
        private const string kChangeEventTable = "label_change_event";
        private const string kRuleZoneColumn = "rule_src_zone";
        private const int kMaxIdentifierLength = 63;

        private static readonly string kCreationDirectory = Path.Combine("roles", "database", "files", "sql", "creation");
        private static readonly string kMetadataDirectory = Path.Combine("roles", "api", "files");
        private static readonly string kUpgradeDirectory = Path.Combine("roles", "database", "files", "upgrade");
        private static readonly string kMaintenanceDirectory = Path.Combine("roles", "database", "files", "sql", "maintenance");
        private const string kCleanupFile = "fworch-cleanup.sql";
        private const string kOwnUiEventCheck = "{\"_and\":[{\"actor_id\":{\"_eq\":\"x-hasura-user-id\"}},{\"origin_is_ui\":{\"_eq\":true}}]}";
        private const string kNoGroupKeysCheck = "{\"label_key\":{\"key_name\":{\"_nin\":[\"AppRole\",\"AppZone\"]}}}";
        private const string kLabelBasedModellingCheck = "\"config_key\":{\"_eq\":\"labelBasedModelling\"}";
        private static readonly List<string> kCleanupKeptReferences = ["FROM rule_owner", "FROM labelling.label_change_event"];
        private static readonly List<string> kGuardicoreDeviceTypes = ["'Guardicore Management','REST'", "'Guardicore Gateway','REST'"];
        private static readonly List<string> kRuleLabelColumns = ["rule_src_labels", "rule_dst_labels"];
        private static readonly List<string> kWriterRoles = [kImporterRole, kMiddlewareRole];
        private static readonly List<string> kWriterRolesWithModeller = [kImporterRole, kMiddlewareRole, "modeller"];
        private static readonly List<string> kModellerWrittenTables = ["connection_source_label", "connection_destination_label", kChangeEventTable];
        private static readonly List<string> kConnectionSideTables = ["connection_source_label", "connection_destination_label"];
        private static readonly List<string> kLinkTablesWithHistory =
        [
            "rule_source_label", "rule_destination_label", "rule_label",
            "connection_source_label", "connection_destination_label", "connection_label",
            "owner_network_label"
        ];
        private static readonly List<string> kImporterLinkTables = ["rule_source_label", "rule_destination_label", "rule_label"];
        private static readonly List<string> kSideLinkTables =
        [
            "rule_source_label", "rule_destination_label", "connection_source_label", "connection_destination_label"
        ];
        private static readonly List<string> kReadAndInsertKinds = ["select_permissions", "insert_permissions"];
        private const string kAndGroupColumn = "and_group";
        private const string kRuleLabelTable = "rule_label";
        private const string kLabelSourceColumn = "label_source";
        private const string kImporterLabelSource = "{\"label_source\":\"import\"}";
        private const string kImporterLabelSourceFilter = "{\"label_source\":{\"_eq\":\"import\"}}";
        private static readonly List<string> kReportRoles = ["modeller", "recertifier", "reporter", "reporter-viewall"];
        private static readonly List<string> kTenantRestrictedReportRoles = ["recertifier", "reporter"];
        private static readonly List<string> kRuleLabelReadTables = ["rule_label", "label_value", "label_key", "label_change_event"];
        private static readonly List<string> kHiddenChangeEventColumns = ["actor", "actor_id", "request_id", "connection_id"];
        private static readonly List<string> kWriteKinds = ["insert_permissions", "update_permissions"];
        private static readonly List<JsonNode> kNoNodes = [];
        private static readonly List<string> kRemovedEventColumns = [kRemovedEventColumn];
        private static readonly List<string> kReadOnlyGrants =
        [
            "GRANT USAGE ON SCHEMA labelling TO fwo_ro;",
            "GRANT SELECT ON ALL TABLES IN SCHEMA labelling TO fwo_ro;",
            "GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA labelling TO fwo_ro;",
            "ALTER DEFAULT PRIVILEGES IN SCHEMA labelling GRANT SELECT ON TABLES TO fwo_ro;",
            "ALTER DEFAULT PRIVILEGES IN SCHEMA labelling GRANT USAGE, SELECT ON SEQUENCES TO fwo_ro;"
        ];

        private string creationTables = "";
        private string firewallTables = "";
        private string foreignKeys = "";
        private string indices = "";
        private string fillConfig = "";
        private string fillStm = "";
        private string upgrade = "";
        private List<JsonNode> metadataTables = [];

        [OneTimeSetUp]
        public void LoadSources()
        {
            creationTables = ReadFile(kCreationDirectory, kCreationTablesFile);
            firewallTables = ReadFile(kCreationDirectory, kFirewallTablesFile);
            foreignKeys = ReadFile(kCreationDirectory, kForeignKeysFile);
            indices = ReadFile(kCreationDirectory, kIndicesFile);
            fillConfig = ReadFile(kCreationDirectory, kFillConfigFile);
            fillStm = ReadFile(kCreationDirectory, kFillStmFile);
            upgrade = ReadLabellingUpgrade();
            JsonNode metadata = JsonNode.Parse(ReadFile(kMetadataDirectory, kMetadataFile))
                ?? throw new AssertionException("The Hasura metadata is empty.");
            metadataTables = [.. Nodes(metadata["args"]?["metadata"]?["sources"])
                .SelectMany(source => Nodes(source["tables"]))];
        }

        /// <summary>
        /// The labelling tables, their foreign keys and indices are created, all named within the identifier
        /// length of Postgres, which would otherwise cut the names short.
        /// </summary>
        [Test]
        public void Creation_CreatesLabellingObjectsWithFittingNames()
        {
            List<string> tables = TableNames(creationTables);
            List<string> keys = Matches(ForeignKeyRegex(), foreignKeys);
            List<string> indexNames = Matches(IndexRegex(), indices);
            Assert.Multiple(() =>
            {
                Assert.That(tables, Is.Not.Empty);
                Assert.That(keys, Is.Not.Empty);
                Assert.That(indexNames, Is.Not.Empty);
                Assert.That(keys.Concat(indexNames).Where(name => name.Length > kMaxIdentifierLength), Is.Empty);
            });
        }

        /// <summary>
        /// The label columns of a rule are part of the rule table.
        /// </summary>
        [Test]
        public void Creation_AddsLabelColumnsToTheRuleTable()
        {
            Assert.Multiple(() =>
            {
                foreach (string column in kRuleLabelColumns)
                {
                    Assert.That(firewallTables, Does.Contain($"\"{column}\" jsonb"), column);
                }
            });
        }

        /// <summary>
        /// The rule labels hold ORed AND-groups themselves, so there is no global setting combining them.
        /// </summary>
        [Test]
        public void CreationAndUpgrade_SeedNoLabelLogicSetting()
        {
            Assert.Multiple(() =>
            {
                Assert.That(fillConfig, Does.Not.Contain(kLabelLogicSetting));
                Assert.That(upgrade, Does.Not.Contain(kLabelLogicSetting));
            });
        }

        /// <summary>
        /// Existing installations get every labelling table, guarded so that a repeated upgrade does not fail.
        /// </summary>
        [Test]
        public void Upgrade_CreatesEveryLabellingTable()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TableNames(upgrade), Is.EquivalentTo(TableNames(creationTables)));
                Assert.That(UnguardedTableRegex().Matches(upgrade), Is.Empty);
            });
        }

        /// <summary>
        /// Existing installations get every labelling foreign key, each dropped first so that it can be added again,
        /// and every labelling index.
        /// </summary>
        [Test]
        public void Upgrade_AddsEveryForeignKeyAndIndex()
        {
            List<string> upgradeKeys = Matches(ForeignKeyRegex(), upgrade);
            Assert.Multiple(() =>
            {
                Assert.That(upgradeKeys, Is.EquivalentTo(Matches(ForeignKeyRegex(), foreignKeys)));
                Assert.That(Matches(IndexRegex(), upgrade), Is.EquivalentTo(Matches(IndexRegex(), indices)));
                foreach (string key in upgradeKeys)
                {
                    Assert.That(upgrade, Does.Contain($"DROP CONSTRAINT IF EXISTS {key};"), key);
                }
            });
        }

        /// <summary>
        /// Existing installations get the label columns of the rule table and the device types of the Guardicore
        /// importer that writes the labels.
        /// </summary>
        [Test]
        public void Upgrade_AddsRuleLabelColumnsAndDeviceTypes()
        {
            Assert.Multiple(() =>
            {
                foreach (string column in kRuleLabelColumns)
                {
                    Assert.That(upgrade, Does.Contain($"ALTER TABLE firewall.rule ADD COLUMN IF NOT EXISTS {column} jsonb;"), column);
                }
                foreach (string deviceType in kGuardicoreDeviceTypes)
                {
                    Assert.That(fillStm, Does.Contain(deviceType), deviceType);
                    Assert.That(upgrade, Does.Contain(deviceType), deviceType);
                }
            });
        }

        /// <summary>
        /// A new installation grants the read-only user every schema in db_schemata, but that task does not run on
        /// upgrades, so the upgrade has to grant the labelling schema itself.
        /// </summary>
        [Test]
        public void Upgrade_GrantsTheReadOnlyUserTheLabellingSchema()
        {
            Assert.Multiple(() =>
            {
                foreach (string grant in kReadOnlyGrants)
                {
                    Assert.That(upgrade, Does.Contain(grant), grant);
                }
            });
        }

        /// <summary>
        /// The source and destination sides of rules and connections keep their ORed AND-groups: the group number is
        /// part of the key and of the active unique index in creation and upgrade, and readable and writable via Hasura.
        /// </summary>
        [Test]
        public void SideLabels_KeepTheirAndGroup()
        {
            List<string> tableScripts = [creationTables, upgrade];
            List<string> indexScripts = [indices, upgrade];
            Assert.Multiple(() =>
            {
                foreach (string name in kSideLinkTables)
                {
                    foreach (string sql in tableScripts)
                    {
                        Assert.That(sql, Does.Match($@"labelling\.{name}\s*\([^;]*{kAndGroupColumn} Integer NOT NULL Default 0[^;]*primary key \([^)]*{kAndGroupColumn}\)"), name);
                    }
                    foreach (string sql in indexScripts)
                    {
                        Assert.That(sql, Does.Match($@"{name}_active_unique ON labelling\.{name} \([^)]*, {kAndGroupColumn}\) WHERE removed_event_id IS NULL"), name);
                    }
                    foreach (string kind in kReadAndInsertKinds)
                    {
                        foreach (JsonNode permission in Permissions(FindTable(name), kind))
                        {
                            Assert.That(Columns(permission), Does.Contain(kAndGroupColumn), $"{name} / {kind}");
                        }
                    }
                }
            });
        }

        /// <summary>
        /// Report roles read the labels of the rules they see: tenant restricted roles only through the rule filter they
        /// have on firewall.rule, and the change events only as far as the time filter of the reports needs them.
        /// </summary>
        [Test]
        public void Metadata_LetsReportRolesReadRuleLabelsOfTheirRules()
        {
            JsonNode rule = FindTable("rule", "firewall");
            Assert.Multiple(() =>
            {
                foreach (string name in kRuleLabelReadTables)
                {
                    Assert.That(Roles(FindTable(name), "select_permissions"), Is.SupersetOf(kReportRoles), name);
                }
                foreach (string role in kTenantRestrictedReportRoles)
                {
                    JsonNode? ruleFilter = Permission(rule, "select_permissions", role)?["permission"]?["filter"];
                    JsonNode? labelFilter = Permission(FindTable(kRuleLabelTable), "select_permissions", role)?["permission"]?["filter"];
                    Assert.That(ruleFilter?.ToJsonString(), Is.Not.EqualTo("{}"), role);
                    Assert.That(labelFilter?["rule"]?.ToJsonString(), Is.EqualTo(ruleFilter?.ToJsonString()), role);
                }
                foreach (string role in kReportRoles)
                {
                    List<string> eventColumns = Columns(Permission(FindTable(kChangeEventTable), "select_permissions", role));
                    Assert.That(eventColumns.Intersect(kHiddenChangeEventColumns), Is.Empty, role);
                }
            });
        }

        /// <summary>
        /// Modellers write the labels of connections of their own apps only, App labels (values FWO wrote for an owner, see
        /// owner_id) only of their own apps, and change events only from the UI for such connections. Only the middleware
        /// assigns a label value to an owner.
        /// </summary>
        [Test]
        public void Metadata_LetsModellersLabelOwnConnectionsOnly()
        {
            JsonNode labelValue = FindTable("label_value");
            JsonNode? ownerRelationship = Nodes(labelValue["object_relationships"])
                .FirstOrDefault(relationship => relationship["name"]?.GetValue<string>() == "owner");
            JsonNode? appKeyRelationship = Nodes(FindTable("label_key")["array_relationships"])
                .FirstOrDefault(relationship => relationship["name"]?.GetValue<string>() == kAppKeyRelationship);
            Assert.Multiple(() =>
            {
                Assert.That(ownerRelationship?["using"]?["foreign_key_constraint_on"]?.GetValue<string>(), Is.EqualTo("owner_id"));
                Assert.That(Nodes(labelValue["array_relationships"]).Select(relationship => relationship?["name"]?.GetValue<string>()), Does.Not.Contain("owners_by_app_id"));
                Assert.That(Columns(Permission(labelValue, "insert_permissions", "middleware-server")), Does.Contain("owner_id"));
                Assert.That(Columns(Permission(labelValue, "update_permissions", "middleware-server")), Does.Contain("owner_id"));
                Assert.That(Columns(Permission(labelValue, "insert_permissions", "importer")), Does.Not.Contain("owner_id"));
                Assert.That(Columns(Permission(labelValue, "update_permissions", "importer")), Does.Not.Contain("owner_id"));
                Assert.That(Permission(labelValue, "insert_permissions", "modeller"), Is.Null);
                Assert.That(appKeyRelationship?["using"]?["manual_configuration"]?["column_mapping"]?["key_name"]?.GetValue<string>(), Is.EqualTo("config_value"));
                Assert.That(appKeyRelationship?["using"]?["manual_configuration"]?["remote_table"]?["name"]?.GetValue<string>(), Is.EqualTo("config"));
                foreach (string name in kConnectionSideTables)
                {
                    string insertCheck = Permission(FindTable(name), "insert_permissions", "modeller")?["permission"]?["check"]?.ToJsonString() ?? "";
                    string updateFilter = Permission(FindTable(name), "update_permissions", "modeller")?["permission"]?["filter"]?.ToJsonString() ?? "";
                    Assert.That(insertCheck, Does.Contain("\"connection\":{\"_or\":[{\"app_id\":{\"_in\":\"x-hasura-editable-owners\"}}"), name);
                    Assert.That(insertCheck, Does.Contain("\"owner_id\":{\"_in\":\"x-hasura-editable-owners\"}"), name);
                    // only labels of the configured App key are restricted to own apps, whatever their value
                    Assert.That(insertCheck, Does.Contain(kNotAppKeyCheck), name);
                    Assert.That(insertCheck, Does.Not.Contain("\"_not\":{\"owner_id\""), name);
                    Assert.That(updateFilter, Does.Contain("x-hasura-editable-owners"), name);
                }
                string eventCheck = Permission(FindTable(kChangeEventTable), "insert_permissions", "modeller")?["permission"]?["check"]?.ToJsonString() ?? "";
                Assert.That(eventCheck, Does.Contain("\"origin_is_ui\":{\"_eq\":true}"));
                Assert.That(eventCheck, Does.Contain("x-hasura-editable-owners"));
            });
        }

        /// <summary>
        /// Modellers attribute label changes to themselves: the API presets the user of a change event, and label
        /// assignments are added and closed only with an event of the same user from the UI. Labels of app roles and app
        /// zones stay out of connections, and labels are only added while label-based modelling is switched on.
        /// Closing stays possible without it, e.g. when a connection takes a side over from an interface.
        /// </summary>
        [Test]
        public void Metadata_TiesModellerLabelChangesToTheirOwnEvents()
        {
            JsonNode? eventInsert = Permission(FindTable(kChangeEventTable), "insert_permissions", "modeller")?["permission"];
            Assert.Multiple(() =>
            {
                Assert.That(eventInsert?["set"]?["actor_id"]?.GetValue<string>(), Is.EqualTo("x-hasura-user-id"));
                Assert.That(Columns(Permission(FindTable(kChangeEventTable), "insert_permissions", "modeller")), Does.Not.Contain("actor_id"));
                Assert.That(foreignKeys, Does.Contain("FOREIGN KEY (actor_id) REFERENCES uiuser(uiuser_id)"));
                Assert.That(upgrade, Does.Contain("FOREIGN KEY (actor_id) REFERENCES uiuser(uiuser_id)"));
                foreach (string name in kConnectionSideTables)
                {
                    JsonNode? insert = Permission(FindTable(name), "insert_permissions", "modeller")?["permission"];
                    JsonNode? update = Permission(FindTable(name), "update_permissions", "modeller")?["permission"];
                    string insertCheck = insert?["check"]?.ToJsonString() ?? "";
                    string updateFilter = update?["filter"]?.ToJsonString() ?? "";
                    Assert.That(insertCheck, Does.Contain("\"created_event\":" + kOwnUiEventCheck), name);
                    Assert.That(insertCheck, Does.Contain(kNoGroupKeysCheck), name);
                    Assert.That(insertCheck, Does.Contain(kLabelBasedModellingCheck), name);
                    Assert.That(update?["check"]?.ToJsonString(), Is.EqualTo("{\"removed_event\":" + kOwnUiEventCheck + "}"), name);
                    Assert.That(updateFilter, Does.Contain("{\"removed_event_id\":{\"_is_null\":true}}"), name);
                    Assert.That(updateFilter, Does.Not.Contain(kLabelBasedModellingCheck), name);
                }
            });
        }

        /// <summary>
        /// The cleanup script keeps the import controls of owner imports and owner mapping runs, which only rule owner
        /// mappings and label change events reference: deleting them would cascade into these rows.
        /// </summary>
        [Test]
        public void Cleanup_KeepsImportControlsOfOwnerMappingsAndLabelEvents()
        {
            string cleanup = ReadFile(kMaintenanceDirectory, kCleanupFile);
            string referencedImports = cleanup[..cleanup.IndexOf("DELETE FROM import_control ic", StringComparison.Ordinal)];
            Assert.Multiple(() =>
            {
                foreach (string reference in kCleanupKeptReferences)
                {
                    Assert.That(referencedImports, Does.Contain(reference), reference);
                }
            });
        }

        /// <summary>
        /// The App key is stored with its default on install and upgrade, as the Hasura check of App labels reads it
        /// from the config table and would otherwise restrict nothing.
        /// </summary>
        [Test]
        public void Config_StoresTheDefaultAppKey()
        {
            Assert.Multiple(() =>
            {
                Assert.That(fillConfig, Does.Contain(kAppKeySetting));
                Assert.That(upgrade, Does.Contain(kAppKeySetting + " ON CONFLICT DO NOTHING;"));
            });
        }

        /// <summary>
        /// The importer may delete only change events that belong to an import, so that the rollback of a failed
        /// import removes its label changes. Change events of UI or middleware changes stay undeletable.
        /// </summary>
        [Test]
        public void Metadata_LetsTheImporterDeleteOnlyImportChangeEvents()
        {
            JsonNode changeEvents = LabellingTables().First(table => table["table"]?["name"]?.GetValue<string>() == kChangeEventTable);
            Assert.Multiple(() =>
            {
                Assert.That(Roles(changeEvents, "delete_permissions"), Is.EqualTo(new List<string> { kImporterRole }));
                JsonNode? filter = Permission(changeEvents, "delete_permissions", kImporterRole)?["permission"]?["filter"];
                Assert.That(filter?.ToJsonString(), Is.EqualTo("{\"import_control_id\":{\"_is_null\":false}}"));
            });
        }

        private static JsonNode? Permission(JsonNode table, string kind, string role)
        {
            return Permissions(table, kind).FirstOrDefault(permission => permission["role"]?.GetValue<string>() == role);
        }

        /// <summary>
        /// Every labelling table is tracked by Hasura, and nothing else is tracked in the schema.
        /// </summary>
        [Test]
        public void Metadata_TracksEveryLabellingTable()
        {
            List<string> tracked = [.. LabellingTables().Select(table => table["table"]?["name"]?.GetValue<string>() ?? "")];
            Assert.That(tracked, Is.EquivalentTo(TableNames(creationTables)));
        }

        /// <summary>
        /// Label assignments and change events are history, so no role may delete them. The only exception is the
        /// rollback of a failed import, which removes the change events of that import. The auditor only reads,
        /// and only the importer and the middleware write.
        /// </summary>
        [Test]
        public void Metadata_LetsOnlyTheWritersChangeLabellingData()
        {
            Assert.Multiple(() =>
            {
                foreach (JsonNode table in LabellingTables())
                {
                    string name = table["table"]?["name"]?.GetValue<string>() ?? "";
                    if (name != kChangeEventTable)
                    {
                        Assert.That(table["delete_permissions"], Is.Null, name);
                    }
                    Assert.That(Roles(table, "select_permissions"), Does.Contain(kAuditorRole), name);
                    foreach (string kind in kWriteKinds)
                    {
                        List<string> writers = kModellerWrittenTables.Contains(name) ? kWriterRolesWithModeller : kWriterRoles;
                        Assert.That(Roles(table, kind), Is.SubsetOf(writers), $"{name} / {kind}");
                    }
                }
            });
        }

        /// <summary>
        /// An assignment is never rewritten, only closed by its removal event, and a change event is never changed.
        /// </summary>
        [Test]
        public void Metadata_KeepsTheLabelHistoryAppendOnly()
        {
            Assert.Multiple(() =>
            {
                foreach (string name in kLinkTablesWithHistory)
                {
                    foreach (JsonNode permission in Permissions(FindTable(name), "update_permissions"))
                    {
                        List<string> columns = Columns(permission);
                        Assert.That(columns, Is.EqualTo(kRemovedEventColumns), name);
                    }
                }
                Assert.That(FindTable(kChangeEventTable)["update_permissions"], Is.Null, kChangeEventTable);
            });
        }

        /// <summary>
        /// The importer writes the label assignments of the rules it imports, and of nothing else.
        /// </summary>
        [Test]
        public void Metadata_LetsTheImporterAssignRuleLabelsOnly()
        {
            Assert.Multiple(() =>
            {
                foreach (string name in kLinkTablesWithHistory)
                {
                    bool expected = kImporterLinkTables.Contains(name);
                    Assert.That(Roles(FindTable(name), "insert_permissions").Contains(kImporterRole), Is.EqualTo(expected), name);
                }
            });
        }

        /// <summary>
        /// Every label of a rule as a whole names its writer, in creation and upgrade, and the same label may be active once
        /// per writer, so that one writer closing its assignment keeps that of another.
        /// </summary>
        [Test]
        public void RuleLabels_NameTheirWriterAndAreUniquePerWriter()
        {
            List<string> tableScripts = [creationTables, upgrade];
            List<string> indexScripts = [indices, upgrade];
            Assert.Multiple(() =>
            {
                foreach (string sql in tableScripts)
                {
                    Assert.That(sql, Does.Match($@"labelling\.{kRuleLabelTable}\s*\([^;]*{kLabelSourceColumn} Varchar NOT NULL,"));
                }
                foreach (string sql in indexScripts)
                {
                    Assert.That(sql, Does.Contain(
                        $"{kRuleLabelTable}_active_unique ON labelling.{kRuleLabelTable} (rule_id, label_id, {kLabelSourceColumn}) WHERE removed_event_id IS NULL"));
                }
                foreach (JsonNode permission in Permissions(FindTable(kRuleLabelTable), "select_permissions"))
                {
                    Assert.That(Columns(permission), Does.Contain(kLabelSourceColumn), permission["role"]?.GetValue<string>());
                }
                Assert.That(Columns(Permission(FindTable(kRuleLabelTable), "insert_permissions", kMiddlewareRole)), Does.Contain(kLabelSourceColumn));
            });
        }

        /// <summary>
        /// The importer can neither write rule labels as another writer nor close the rule labels of another writer, e.g.
        /// the App labels of the rule owner mapping: its source is preset and its updates are limited to its own rows.
        /// </summary>
        [Test]
        public void Metadata_LetsTheImporterWriteAndCloseOnlyItsOwnRuleLabels()
        {
            JsonNode? insert = Permission(FindTable(kRuleLabelTable), "insert_permissions", kImporterRole);
            JsonNode? update = Permission(FindTable(kRuleLabelTable), "update_permissions", kImporterRole);
            Assert.Multiple(() =>
            {
                Assert.That(insert?["permission"]?["set"]?.ToJsonString(), Is.EqualTo(kImporterLabelSource));
                Assert.That(Columns(insert), Does.Not.Contain(kLabelSourceColumn));
                Assert.That(update?["permission"]?["filter"]?.ToJsonString(), Is.EqualTo(kImporterLabelSourceFilter));
            });
        }

        /// <summary>
        /// Whoever sees the full rule, including its zones, sees its labels as well, and the importer can write them.
        /// </summary>
        [Test]
        public void Metadata_ExposesRuleLabelColumnsAlongsideTheRuleZones()
        {
            JsonNode rule = FindTable("rule", "firewall");
            List<JsonNode> permissions = [.. Permissions(rule, "select_permissions"), .. Permissions(rule, "insert_permissions")];
            List<JsonNode> withZones = [.. permissions.Where(permission => Columns(permission).Contains(kRuleZoneColumn))];
            Assert.That(withZones, Is.Not.Empty);
            Assert.Multiple(() =>
            {
                foreach (JsonNode permission in withZones)
                {
                    Assert.That(Columns(permission), Is.SupersetOf(kRuleLabelColumns), permission["role"]?.GetValue<string>());
                }
            });
        }

        private static List<string> TableNames(string sql)
        {
            return Matches(TableRegex(), sql);
        }

        private static List<string> Matches(Regex regex, string text)
        {
            return [.. regex.Matches(text).Select(match => match.Groups[1].Value)];
        }

        private IEnumerable<JsonNode> LabellingTables()
        {
            return metadataTables.Where(table => table["table"]?["schema"]?.GetValue<string>() == kSchema);
        }

        private JsonNode FindTable(string name, string schema = kSchema)
        {
            return metadataTables.FirstOrDefault(table => table["table"]?["schema"]?.GetValue<string>() == schema
                    && table["table"]?["name"]?.GetValue<string>() == name)
                ?? throw new AssertionException($"The table {schema}.{name} is missing from the metadata.");
        }

        private static List<JsonNode> Permissions(JsonNode table, string kind)
        {
            return Nodes(table[kind]);
        }

        private static List<string> Roles(JsonNode table, string kind)
        {
            return [.. Permissions(table, kind).Select(permission => permission["role"]?.GetValue<string>() ?? "")];
        }

        private static List<string> Columns(JsonNode? permission)
        {
            return [.. Nodes(permission?["permission"]?["columns"]).Select(column => column.GetValue<string>())];
        }

        private static List<JsonNode> Nodes(JsonNode? array)
        {
            return [.. array?.AsArray().OfType<JsonNode>() ?? kNoNodes];
        }

        /// <summary>
        /// Reads a file from the repository, walking up from the directory of the test assembly. The sql sources
        /// are not deployed next to the installed tests, so the checks are skipped there instead of passing on
        /// no input at all.
        /// </summary>
        /// <param name="repositoryDirectory">Directory of the file relative to the repository root.</param>
        /// <param name="fileName">Name of the file.</param>
        /// <returns>The content of the file.</returns>
        private static string ReadFile(string repositoryDirectory, string fileName)
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                FileInfo file = new(Path.Combine(directory.FullName, repositoryDirectory, fileName));
                if (file.Exists)
                {
                    return File.ReadAllText(file.FullName);
                }
            }
            Assert.Ignore($"{fileName} is not reachable in this environment, so the labelling schema cannot be checked.");
            return "";
        }

        /// <summary>
        /// Reads the upgrade script that adds the labelling schema, whichever version it is named after.
        /// </summary>
        /// <returns>The content of the upgrade script.</returns>
        private static string ReadLabellingUpgrade()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                DirectoryInfo upgradeDirectory = new(Path.Combine(directory.FullName, kUpgradeDirectory));
                if (upgradeDirectory.Exists)
                {
                    return upgradeDirectory.GetFiles("*.sql").Select(file => File.ReadAllText(file.FullName))
                        .FirstOrDefault(content => content.Contains(kLabellingSchemaUpgrade, StringComparison.OrdinalIgnoreCase))
                        ?? throw new AssertionException("No upgrade script adds the labelling schema.");
                }
            }
            Assert.Ignore("The upgrade scripts are not reachable in this environment, so the labelling upgrade cannot be checked.");
            return "";
        }

        [GeneratedRegex(@"create table (?:if not exists )?labelling\.(\w+)", RegexOptions.IgnoreCase)]
        private static partial Regex TableRegex();

        [GeneratedRegex(@"create table labelling\.", RegexOptions.IgnoreCase)]
        private static partial Regex UnguardedTableRegex();

        [GeneratedRegex(@"ADD CONSTRAINT (labelling_\w+_fkey)")]
        private static partial Regex ForeignKeyRegex();

        [GeneratedRegex(@"INDEX IF NOT EXISTS (idx_labelling_\w+) ON labelling\.")]
        private static partial Regex IndexRegex();
    }
}
