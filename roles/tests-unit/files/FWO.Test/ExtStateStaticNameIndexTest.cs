using FWO.Data;
using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Guards the unique index uidx_ext_state_static_name: it lists the names of enum ExtStates, which the middleware
    /// translates into exactly one internal state each, so a new enum value must be added to the index as well.
    /// </summary>
    [TestFixture]
    internal partial class ExtStateStaticNameIndexTest
    {
        [GeneratedRegex(@"CREATE UNIQUE INDEX IF NOT EXISTS uidx_ext_state_static_name ON request\.ext_state \(name\) WHERE name IN \(([^)]*)\);")]
        private static partial Regex IndexPattern();

        [GeneratedRegex(@"'([^']*)'")]
        private static partial Regex QuotedNamePattern();

        [TestCase("sql", "creation", "fworch-create-indices.sql")]
        [TestCase("upgrade", "9.9.7.sql")]
        public void Index_CoversExactlyTheNamesOfExtStates(params string[] pathInDatabaseFiles)
        {
            string sql = File.ReadAllText(LocateRepositoryFile(["roles", "database", "files", .. pathInDatabaseFiles]));

            Match index = IndexPattern().Match(sql);

            Assert.That(index.Success, Is.True, "index uidx_ext_state_static_name not found");
            List<string> indexedNames = [.. QuotedNamePattern().Matches(index.Groups[1].Value).Select(match => match.Groups[1].Value).Order()];
            Assert.That(indexedNames, Is.EqualTo(Enum.GetNames<ExtStates>().Order().ToList()));
        }

        [Test]
        public void Upgrade_CleansUpTheSameNamesItIndexes()
        {
            string sql = File.ReadAllText(LocateRepositoryFile("roles", "database", "files", "upgrade", "9.9.7.sql"));

            string indexedNames = CollapseWhitespace(IndexPattern().Match(sql).Groups[1].Value);

            Assert.That(CollapseWhitespace(sql), Does.Contain($"WHERE name IN ({indexedNames}) ORDER BY name, state_id IS NULL, id"));
        }

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespacePattern();

        private static string CollapseWhitespace(string text)
        {
            return WhitespacePattern().Replace(text, " ");
        }

        private static string LocateRepositoryFile(params string[] parts)
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null)
            {
                FileInfo candidate = new(Path.Combine(directory.FullName, Path.Combine(parts)));
                if (candidate.Exists)
                {
                    return candidate.FullName;
                }
                directory = directory.Parent;
            }
            Assert.Ignore("The repository sources are not reachable in this environment.");
            return string.Empty;
        }
    }
}
