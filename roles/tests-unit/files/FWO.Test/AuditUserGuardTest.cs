using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Guards that audit log entries written by the UI and by the middleware endpoints name the acting user with login
    /// name and DN.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class AuditUserGuardTest
    {
        [GeneratedRegex(@"globalConfig\.WriteToDatabase\((?<args>[^;]*?)\);", RegexOptions.Singleline)]
        private static partial Regex GlobalConfigWriteRegex();

        [GeneratedRegex(@"Log\.WriteAudit\((?<args>.*?)\);", RegexOptions.Singleline)]
        private static partial Regex WriteAuditRegex();

        [GeneratedRegex(@"FlowCustomObjectMappings\.(?:AssignAsync|MakeLeadingAsync|RemoveAsync)\((?<args>[^;]*?)\);", RegexOptions.Singleline)]
        private static partial Regex FlowMappingChangeRegex();

        [GeneratedRegex(@"new (?:Management|Gateway|Matrix)ChangeLogRequest\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline)]
        private static partial Regex ChangeLogRequestRegex();

        [Test]
        public void GlobalConfigWrites_PassTheActingUser()
        {
            List<string> violations = FindViolations(GlobalConfigWriteRegex(), UiSourceFiles(), args => args.Contains("actingUser: userConfig.User"));

            Assert.That(violations, Is.Empty);
        }

        [Test]
        public void FlowMappingChanges_PassTheActingUser()
        {
            List<string> violations = FindViolations(FlowMappingChangeRegex(), UiSourceFiles(), args => args.Contains("userConfig.User"));

            Assert.That(violations, Is.Empty);
        }

        [Test]
        public void ChangeLogRequests_NameTheActingUser()
        {
            List<string> violations = [];
            foreach (string file in UiSourceFiles())
            {
                foreach (Match match in ChangeLogRequestRegex().Matches(File.ReadAllText(file)))
                {
                    string body = match.Groups["body"].Value;
                    if (!body.Contains("UserName = userConfig.User.Name") || !body.Contains("UserDn = userConfig.User.Dn"))
                    {
                        violations.Add($"{Path.GetFileName(file)}: {Compact(match.Value)}");
                    }
                }
            }

            Assert.That(violations, Is.Empty);
        }

        /// <summary>
        /// Login, logout and session restore name the user who logs in or out in the text of the entry.
        /// </summary>
        private static readonly List<string> kUiFilesNamingTheSubject = ["Login.razor", "Logout.razor", "AuthStateProvider.cs"];

        /// <summary>
        /// Admin changes are made on the settings, compliance and monitoring pages, in shared components such as the
        /// import rollback, and by the UI services, such as the app server upload.
        /// </summary>
        [Test]
        public void UiAuditEntries_NameTheActingUser()
        {
            List<string> uiFiles = [.. UiSourceFiles().Where(file => !kUiFilesNamingTheSubject.Contains(Path.GetFileName(file)))];
            List<string> violations = FindViolations(WriteAuditRegex(), uiFiles,
                args => args.Contains("User.Name") && args.Contains("User.Dn") || args.Contains("actingUser?.Name") && args.Contains("actingUser?.Dn"));

            Assert.Multiple(() =>
            {
                Assert.That(uiFiles, Is.Not.Empty);
                Assert.That(violations, Is.Empty);
            });
        }

        /// <summary>
        /// The token endpoints name the user whose token they issue, refresh or revoke in the text of the entry.
        /// </summary>
        private static readonly List<string> kControllersNamingTheSubject = ["AuthenticationTokenController.cs"];

        [Test]
        public void MiddlewareEndpointAuditEntries_NameTheCaller()
        {
            string controllerDirectory = LocateRepositoryDirectory("roles", "middleware", "files", "FWO.Middleware.Server", "Controllers");
            List<string> controllerFiles = [.. Directory.EnumerateFiles(controllerDirectory, "*.cs")
                .Where(file => !kControllersNamingTheSubject.Contains(Path.GetFileName(file)))];
            List<string> violations = FindViolations(WriteAuditRegex(), controllerFiles,
                args => args.Contains("Caller.Name") && args.Contains("Caller.Dn") || args.Contains("CallerName()") && args.Contains("CallerDn()"));

            Assert.Multiple(() =>
            {
                Assert.That(controllerFiles, Is.Not.Empty);
                Assert.That(violations, Is.Empty);
            });
        }

        private static List<string> FindViolations(Regex callRegex, IEnumerable<string> files, Func<string, bool> namesUser)
        {
            List<string> violations = [];
            foreach (string file in files)
            {
                foreach (Match match in callRegex.Matches(File.ReadAllText(file)))
                {
                    if (!namesUser(match.Groups["args"].Value))
                    {
                        violations.Add($"{Path.GetFileName(file)}: {Compact(match.Value)}");
                    }
                }
            }
            return violations;
        }

        private static string Compact(string code) => string.Join(' ', code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        private static List<string> UiSourceFiles()
        {
            string uiDirectory = LocateRepositoryDirectory("roles", "ui", "files", "FWO.UI");
            return [.. Directory.EnumerateFiles(uiDirectory, "*.*", SearchOption.AllDirectories)
                .Where(file => file.EndsWith(".razor") || file.EndsWith(".cs"))
                .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))];
        }

        private static string LocateRepositoryDirectory(params string[] parts)
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null)
            {
                DirectoryInfo candidate = new(Path.Combine(directory.FullName, Path.Combine(parts)));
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
