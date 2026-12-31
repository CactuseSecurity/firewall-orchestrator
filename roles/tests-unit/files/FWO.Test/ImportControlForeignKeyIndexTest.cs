using System.Text.RegularExpressions;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Pins the indices of the foreign keys to import_control (issue #4447). Deleting an import record checks every
    /// referencing table once per deleted record, and without an index on the referencing column each check scans the
    /// whole table. Nothing in the build runs the sql, so a foreign key added without an index would only show up as
    /// a slow rollback in a running installation.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class ImportControlForeignKeyIndexTest
    {
        private const string kForeignKeysFile = "fworch-create-foreign-keys.sql";
        private const string kIndicesFile = "fworch-create-indices.sql";
        private const string kUpgradeFile = "10.3.4.sql";
        private const string kImportControlTable = "import_control";

        private static readonly string kCreationDirectory = Path.Combine("roles", "database", "files", "sql", "creation");
        private static readonly string kUpgradeDirectory = Path.Combine("roles", "database", "files", "upgrade");
        // schemas on the search path of the database, in which tables are also named without their schema
        private static readonly List<string> kSearchPathSchemas = ["public.", "firewall."];
        // foreign keys whose column already leads the primary key of their table, which serves as their index
        private static readonly List<string> kKeysCoveredByPrimaryKey = ["import_full_config.import_id"];

        private string foreignKeys = "";
        private string indices = "";
        private string upgrade = "";

        [OneTimeSetUp]
        public void LoadSources()
        {
            foreignKeys = ReadFile(kCreationDirectory, kForeignKeysFile);
            indices = ReadFile(kCreationDirectory, kIndicesFile);
            upgrade = ReadFile(kUpgradeDirectory, kUpgradeFile);
        }

        /// <summary>
        /// Every foreign key to import_control has an index that leads with its column in a new installation.
        /// </summary>
        [Test]
        public void Creation_IndexesEveryForeignKeyToImportControl()
        {
            List<string> importControlKeys = ImportControlForeignKeys(foreignKeys);
            HashSet<string> indexedColumns = LeadingIndexColumns(indices);

            List<string> unindexedKeys = [.. importControlKeys
                .Where(key => !indexedColumns.Contains(key) && !kKeysCoveredByPrimaryKey.Contains(key))];

            Assert.That(importControlKeys, Has.Count.GreaterThan(40), "The foreign keys to import_control were not found.");
            Assert.That(unindexedKeys, Is.Empty, "Foreign keys to import_control without an index on their column.");
        }

        /// <summary>
        /// The upgrade creates the same indices as a new installation, and only guarded, so that it can run again.
        /// </summary>
        [Test]
        public void Upgrade_CreatesTheSameIndicesIdempotently()
        {
            List<string> upgradeIndices = IndexStatements(upgrade);
            List<string> creationIndices = IndexStatements(indices);

            Assert.That(upgradeIndices, Has.Count.EqualTo(23), "The upgrade should add the 23 missing indices.");
            Assert.That(upgradeIndices, Is.SubsetOf(creationIndices), "Indices of the upgrade missing in a new installation.");
            Assert.That(upgradeIndices, Has.All.Contains("CREATE INDEX IF NOT EXISTS"), "Unguarded index in the upgrade.");
        }

        /// <summary>
        /// Every plain index of the upgrade belongs to a foreign key to import_control, so that it adds no unrelated
        /// index. Unique indices of other upgrade steps in the same file enforce constraints and are left out.
        /// </summary>
        [Test]
        public void Upgrade_IndexesTheKeysThatHadNoIndex()
        {
            string upgradeIndexStatements = string.Join('\n', IndexStatements(upgrade));
            HashSet<string> upgradeColumns = LeadingIndexColumns(upgradeIndexStatements);
            List<string> importControlKeys = ImportControlForeignKeys(foreignKeys);

            Assert.That(upgradeColumns, Is.SubsetOf(importControlKeys), "The upgrade indexes columns without a foreign key to import_control.");
        }

        private static List<string> ImportControlForeignKeys(string sql)
        {
            return [.. sql.Split(';')
                .Select(statement => ForeignKeyRegex().Match(statement))
                .Where(match => match.Success
                    && NormalizedTable(match.Groups["referenced"].Value) == kImportControlTable)
                .Select(match => $"{NormalizedTable(match.Groups["table"].Value)}.{match.Groups["column"].Value}")];
        }

        private static HashSet<string> LeadingIndexColumns(string sql)
        {
            return [.. IndexRegex().Matches(sql)
                .Select(match => $"{NormalizedTable(match.Groups["table"].Value)}.{match.Groups["column"].Value}")];
        }

        private static List<string> IndexStatements(string sql)
        {
            return [.. sql.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("CREATE INDEX", StringComparison.OrdinalIgnoreCase))];
        }

        private static string NormalizedTable(string table)
        {
            string unquoted = table.Replace("\"", "").ToLowerInvariant();
            string? schema = kSearchPathSchemas.FirstOrDefault(prefix => unquoted.StartsWith(prefix, StringComparison.Ordinal));
            return schema is null ? unquoted : unquoted[schema.Length..];
        }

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
            // the tests also run on installed systems, where only the test project is synced, not the sql sources
            Assert.Ignore($"{fileName} is not reachable in this environment, so the import_control indices cannot be checked.");
            return "";
        }

        [GeneratedRegex(@"alter\s+table\s+(?<table>(?:\w+\.)?(?:""\w+""|\w+)).*?foreign\s+key\s*\(\s*""?(?<column>\w+)""?\s*\)\s*references\s+(?<referenced>(?:\w+\.)?(?:""\w+""|\w+))",
            RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex ForeignKeyRegex();

        [GeneratedRegex(@"create\s+(?:unique\s+)?index\s+(?:if\s+not\s+exists\s+)?[\w""]+\s+on\s+(?<table>(?:\w+\.)?(?:""\w+""|\w+))\s*(?:using\s+\w+\s*)?\(\s*""?(?<column>\w+)""?",
            RegexOptions.IgnoreCase)]
        private static partial Regex IndexRegex();
    }
}
