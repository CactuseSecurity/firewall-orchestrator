using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the SQL of the generic (non-firewall) config items: the cleanup script keeps their imports, the due date
    /// of a decision is not stored, and the views the API relies on are installed on fresh installs and upgrades.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class GenericSchemaTest
    {
        private static readonly string kSqlDirectory = Path.Combine("roles", "database", "files", "sql");
        private static readonly string kUpgradeFile = Path.Combine("roles", "database", "files", "upgrade", "10.6.0.sql");
        private static readonly string kCleanupFile = Path.Combine(kSqlDirectory, "maintenance", "fworch-cleanup.sql");
        private static readonly string kTablesFile = Path.Combine(kSqlDirectory, "creation", "fworch-create-tables-generic.sql");
        private static readonly string kIndicesFile = Path.Combine(kSqlDirectory, "creation", "fworch-create-indices.sql");
        private const string kViewsFileName = "fworch-views-generic.sql";
        private static readonly string kViewsFile = Path.Combine(kSqlDirectory, "idempotent", kViewsFileName);
        private static readonly string kIdempotentFileList = Path.Combine("inventory", "group_vars", "databaseserver.yml");
        private static readonly List<string> kKeptConfigItemImports = ["SELECT created AS id\n        FROM generic.config_item", "SELECT removed AS id\n        FROM generic.config_item"];
        private static readonly List<string> kViews = ["generic.latest_recertification", "generic.recert_responsible_dev_type", "generic.config_item_recert_responsible"];

        /// <summary>
        /// Generic imports write no changelog rows, so only the config items reference their import controls: deleting
        /// these would delete the items and their recertification decisions (on delete cascade).
        /// </summary>
        [Test]
        public void Cleanup_KeepsTheImportControlsOfGenericConfigItems()
        {
            string cleanup = ReadFile(kCleanupFile);
            string referencedImports = cleanup[..cleanup.IndexOf("DELETE FROM import_control ic", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                foreach (string reference in kKeptConfigItemImports)
                {
                    Assert.That(referencedImports, Does.Contain(reference), reference);
                }
            });
        }

        /// <summary>
        /// The next due date is computed from the recertification date when reading, so a client cannot store one.
        /// </summary>
        [Test]
        public void Decisions_StoreNoDueDate()
        {
            // read all files first: Assert.Ignore of a missing file may not run inside Assert.Multiple
            string creation = GenericTables(ReadFile(kTablesFile));
            string upgrade = GenericTables(ReadFile(kUpgradeFile));
            string indices = ReadFile(kIndicesFile);

            Assert.Multiple(() =>
            {
                Assert.That(creation, Does.Not.Contain("next_recert_date"));
                Assert.That(upgrade, Does.Not.Contain("next_recert_date"));
                Assert.That(indices, Does.Not.Contain("generic.recertification (next_recert_date)"));
            });
        }

        /// <summary>
        /// The mark of the default owner is part of new tables and is added to tables of an earlier development version.
        /// </summary>
        [Test]
        public void ConfigItems_StoreWhetherTheOwnerIsTheDefaultOwner()
        {
            const string kColumn = "owner_by_default BOOLEAN NOT NULL DEFAULT false";
            string creation = ReadFile(kTablesFile);
            string upgrade = ReadFile(kUpgradeFile);

            Assert.Multiple(() =>
            {
                Assert.That(creation, Does.Contain($"removed BIGINT,\n\t{kColumn}\n);"));
                Assert.That(upgrade, Does.Contain($"removed BIGINT,\n\t{kColumn}\n);"));
                Assert.That(upgrade, Does.Contain($"ALTER TABLE generic.config_item ADD COLUMN IF NOT EXISTS {kColumn};"));
            });
        }

        [Test]
        public void Views_AreDefinedAndInstalled()
        {
            string views = ReadFile(kViewsFile);
            string idempotentFiles = ReadFile(kIdempotentFileList);

            Assert.Multiple(() =>
            {
                foreach (string view in kViews)
                {
                    Assert.That(views, Does.Contain($"CREATE OR REPLACE VIEW {view} AS"), view);
                }
                Assert.That(idempotentFiles, Does.Contain($"  - {kViewsFileName}"));
            });
        }

        /// <summary>
        /// Only active responsible types that allow recertification grant generic recertification.
        /// </summary>
        [Test]
        public void ResponsibleScope_NeedsAnActiveRecertifyingType()
        {
            Assert.That(ReadFile(kViewsFile), Does.Contain("WHERE responsible_type.active AND responsible_type.allow_recertification;"));
        }

        private static string GenericTables(string sql)
        {
            int start = sql.IndexOf("generic.recertification", StringComparison.Ordinal);
            int end = sql.IndexOf("generic.responsible_type_dev_type", start, StringComparison.Ordinal);
            return sql[start..end];
        }

        private static string ReadFile(string repositoryPath)
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                FileInfo file = new(Path.Combine(directory.FullName, repositoryPath));
                if (file.Exists)
                {
                    return File.ReadAllText(file.FullName);
                }
            }
            Assert.Ignore($"{repositoryPath} is not reachable in this environment, so the generic schema cannot be checked.");
            return "";
        }
    }
}
