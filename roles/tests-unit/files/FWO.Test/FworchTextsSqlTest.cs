using NUnit.Framework;
using System.Text;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Guards the syntax of fworch-texts.sql, which the installer runs as one script on every installation and upgrade: a
    /// single apostrophe in a text that is not doubled, or a key inserted twice for one language, makes the whole script
    /// and with it the installation fail.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class FworchTextsSqlTest
    {
        private const char kQuote = '\'';
        private const char kStatementEnd = ';';
        private const string kCommentStart = "--";
        private const string kTextInsertStart = "INSERT INTO txt";
        private static readonly List<int> kStatementLines = [2, 4];

        private string sql = "";

        private sealed record SqlStatement(int Line, string Text);

        [GeneratedRegex(@"^INSERT INTO txt VALUES\s*\(\s*'(?<key>(?:[^']|'')*)'\s*,\s*'(?<language>(?:[^']|'')*)'\s*,\s*'(?:[^']|'')*'\s*\)$",
            RegexOptions.Singleline | RegexOptions.IgnoreCase)]
        private static partial Regex TextInsert();

        [OneTimeSetUp]
        public void LoadTextsFile()
        {
            sql = File.ReadAllText(LocateTextsFile());
        }

        [Test]
        public void TextsScript_ClosesEveryString()
        {
            (_, int? openStringLine) = Split(sql);

            Assert.That(openStringLine, Is.Null,
                $"A string is still open at the end of the script (last opened in line {openStringLine}): an apostrophe inside a text "
                + "before it must be doubled (''), see the malformed inserts.");
        }

        [Test]
        public void EveryTextInsert_HasKeyLanguageAndText()
        {
            List<string> malformed = [.. TextInserts().Where(statement => !TextInsert().IsMatch(statement.Text))
                .Select(statement => $"line {statement.Line}: {Shortened(statement.Text)}")];

            Assert.That(malformed, Is.Empty, "Malformed text inserts, e.g. an apostrophe in a text that is not doubled ('').");
        }

        [Test]
        public void NoTextKey_IsInsertedTwiceForOneLanguage()
        {
            List<string> duplicates = [.. TextInserts().Select(statement => TextInsert().Match(statement.Text))
                .Where(match => match.Success)
                .GroupBy(match => (Key: match.Groups["key"].Value, Language: match.Groups["language"].Value))
                .Where(group => group.Count() > 1)
                .Select(group => $"{group.Key.Key} ({group.Key.Language})")];

            Assert.That(duplicates, Is.Empty, "Text keys inserted more than once for one language.");
        }

        [TestCase("INSERT INTO txt VALUES ('k', 'English', 'the rule''s time');", null)]
        [TestCase("-- the management's zone\nINSERT INTO txt VALUES ('k', 'English', 'text');", null)]
        [TestCase("INSERT INTO txt VALUES ('k', 'English', 'text; more');", null)]
        [TestCase("INSERT INTO txt VALUES ('k', 'English', 'the management's time zone');\nINSERT INTO txt VALUES ('l', 'German', 'x');", 2)]
        public void Split_FindsAStringThatIsNeverClosed(string script, int? expectedOpenLine)
        {
            (List<SqlStatement> statements, int? openStringLine) = Split(script);

            Assert.That(openStringLine, Is.EqualTo(expectedOpenLine));
            if (expectedOpenLine == null)
            {
                Assert.That(statements.All(statement => TextInsert().IsMatch(statement.Text)), Is.True);
            }
        }

        [Test]
        public void Split_NamesTheLineAStatementStartsIn()
        {
            (List<SqlStatement> statements, _) = Split("-- comment\nINSERT INTO txt VALUES ('k', 'English', 'a');\n\nINSERT INTO txt VALUES ('l', 'English', 'b');");

            Assert.That(statements.Select(statement => statement.Line), Is.EqualTo(kStatementLines));
        }

        [Test]
        public void TextInsert_RejectsAnApostropheThatIsNotDoubled()
        {
            (List<SqlStatement> statements, _) = Split("INSERT INTO txt VALUES ('k', 'English', 'it's the rule's time');");

            Assert.That(TextInsert().IsMatch(statements[0].Text), Is.False);
        }

        private IEnumerable<SqlStatement> TextInserts() =>
            Split(sql).Statements.Where(statement => statement.Text.StartsWith(kTextInsertStart, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Splits a script into its statements at semicolons outside of strings, without line comments; also returns the
        /// line of a string that is still open at the end of the script.
        /// </summary>
        private static (List<SqlStatement> Statements, int? OpenStringLine) Split(string script)
        {
            List<SqlStatement> statements = [];
            StringBuilder current = new();
            int line = 1;
            int statementLine = 1;
            int? openStringLine = null;
            int index = 0;
            while (index < script.Length)
            {
                char character = script[index];
                if (openStringLine == null && script.AsSpan(index).StartsWith(kCommentStart))
                {
                    index = SkipToLineEnd(script, index);
                    continue;
                }
                if (openStringLine != null && IsDoubledQuote(script, index))
                {
                    current.Append(kQuote).Append(kQuote);
                    index += 2;
                    continue;
                }
                if (openStringLine == null && character == kStatementEnd)
                {
                    statements.Add(new(statementLine, current.ToString().Trim()));
                    current.Clear();
                }
                else if (current.Length > 0 || !char.IsWhiteSpace(character))
                {
                    if (current.Length == 0)
                    {
                        statementLine = line;
                    }
                    if (character == kQuote)
                    {
                        openStringLine = openStringLine == null ? line : null;
                    }
                    current.Append(character);
                }
                if (character == '\n')
                {
                    line++;
                }
                index++;
            }
            return (statements, openStringLine);
        }

        private static bool IsDoubledQuote(string script, int index) =>
            script[index] == kQuote && index + 1 < script.Length && script[index + 1] == kQuote;

        private static int SkipToLineEnd(string script, int index)
        {
            int lineEnd = script.IndexOf('\n', index);
            return lineEnd < 0 ? script.Length : lineEnd;
        }

        private static string Shortened(string statement)
        {
            const int kMaxLength = 160;
            return statement.Length <= kMaxLength ? statement : statement[..kMaxLength] + "...";
        }

        private static string LocateTextsFile()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null)
            {
                FileInfo candidate = new(Path.Combine(directory.FullName, "roles", "database", "files", "sql", "idempotent", "fworch-texts.sql"));
                if (candidate.Exists)
                {
                    return candidate.FullName;
                }
                directory = directory.Parent;
            }
            Assert.Ignore("The database sources are not reachable in this environment.");
            return string.Empty;
        }
    }
}
