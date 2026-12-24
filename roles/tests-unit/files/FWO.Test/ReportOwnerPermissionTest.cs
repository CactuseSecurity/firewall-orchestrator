using System.Text.Json;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the owner binding of report objects (GHSA-6g84, role-api-replace-metadata-004): a user role creates
    /// reports, schedules, templates and report notifications only for itself and cannot hand them to another user.
    /// The binding is a permission check, not a column preset: Hasura removes a preset column from the role's
    /// <c>&lt;table&gt;_insert_input</c> type, and the add mutations send the owner column, so a preset would reject them.
    /// Every branch of the check must bind the owner; an insert must not leave it empty. An update may still leave
    /// a notification without owner, because workflow actions update the owner-less <c>WfAction</c> notifications.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ReportOwnerPermissionTest
    {
        private const string kMetadataFile = "replace_metadata.json";
        private const string kMetadataOutOfReach =
            "The Hasura metadata is not reachable in this environment, so the report owner permissions cannot be checked.";
        private const string kSessionUserId = "x-hasura-user-id";
        private const string kApiCallDirectoryName = "fwo-api-calls";
        private const int kMaxCheckDepth = 100;
        private const string kOwnerBoundToSession = """{"report_owner_id":{"_eq":"X-Hasura-User-Id"}}""";
        private const string kOwnerNull = """{"report_owner_id":{"_is_null":true}}""";

        private static readonly List<string> kUserRoles = ["auditor", "modeller", "recertifier", "reporter", "reporter-viewall"];

        private static readonly Dictionary<string, string> kOwnerColumns = new()
        {
            ["report"] = "report_owner_id",
            ["report_schedule"] = "report_schedule_owner",
            ["report_template"] = "report_template_owner",
            ["notification"] = "user_id"
        };

        private static readonly Dictionary<string, string> kAddMutations = new()
        {
            ["report"] = Path.Combine("report", "addGeneratedReport.graphql"),
            ["report_schedule"] = Path.Combine("report", "addReportSchedule.graphql"),
            ["report_template"] = Path.Combine("report", "addReportTemplate.graphql"),
            ["notification"] = Path.Combine("notification", "addNotification.graphql")
        };

        private static readonly Lazy<FileInfo?> kMetadataFileInfo = new(LocateMetadata);
        private static readonly Lazy<DirectoryInfo?> kApiCallDirectory = new(LocateApiCalls);

        [SetUp]
        public void RequireMetadata()
        {
            if (kMetadataFileInfo.Value is null)
            {
                Assert.Ignore(kMetadataOutOfReach);
            }
        }

        [Test]
        public void Insert_OfUserRoles_BindsTheOwnerToTheSession()
        {
            List<string> violations = [];
            foreach ((string table, string ownerColumn) in kOwnerColumns)
            {
                foreach (JsonElement permission in ReadUserRolePermissions(table, "insert_permissions"))
                {
                    if (!OwnerIsCheckedAgainstSession(permission, ownerColumn, allowNullOwner: false))
                    {
                        violations.Add($"{table}: {RoleOf(permission)}");
                    }
                }
            }
            Assert.That(violations, Is.Empty, "inserts that accept a foreign or missing owner: " + string.Join(", ", violations));
        }

        /// <summary>
        /// Regression guard: a preset owner column vanished from report_insert_input and broke archiving reports,
        /// recertifying in modelling, saving templates and schedules, and adding notifications for every user role.
        /// </summary>
        [Test]
        public void Insert_OfUserRoles_KeepsTheOwnerColumnSentByTheAddMutation()
        {
            if (kApiCallDirectory.Value is null)
            {
                Assert.Ignore($"The {kApiCallDirectoryName} directory is not reachable in this environment.");
            }
            List<string> violations = [];
            foreach ((string table, string ownerColumn) in kOwnerColumns)
            {
                Assert.That(ReadAddMutation(table), Does.Contain($"{ownerColumn}:"),
                    $"{kAddMutations[table]} no longer sends {ownerColumn}; revisit whether the column may be preset.");
                foreach (JsonElement permission in ReadUserRolePermissions(table, "insert_permissions"))
                {
                    if (OwnerIsPreset(permission, ownerColumn) || !WritesColumn(permission, ownerColumn))
                    {
                        violations.Add($"{table}: {RoleOf(permission)}");
                    }
                }
            }
            Assert.That(violations, Is.Empty, "inserts whose input type lacks the owner column sent by the add mutation: " + string.Join(", ", violations));
        }

        [Test]
        public void Update_OfUserRoles_KeepsTheOwner()
        {
            List<string> violations = [];
            foreach ((string table, string ownerColumn) in kOwnerColumns)
            {
                foreach (JsonElement permission in ReadUserRolePermissions(table, "update_permissions"))
                {
                    if (WritesColumn(permission, ownerColumn) && !OwnerIsCheckedAgainstSession(permission, ownerColumn, allowNullOwner: true))
                    {
                        violations.Add($"{table}: {RoleOf(permission)}");
                    }
                }
            }
            Assert.That(violations, Is.Empty, "updates that can hand the object to another owner: " + string.Join(", ", violations));
        }

        [TestCase(kOwnerBoundToSession, false, ExpectedResult = true)]
        [TestCase("""{"report_owner_id":{"_eq":"x-hasura-user-id"}}""", false, ExpectedResult = true)]
        [TestCase("""{"_and":[{"active":{"_eq":true}},""" + kOwnerBoundToSession + "]}", false, ExpectedResult = true)]
        [TestCase("""{"active":{"_eq":true},"report_owner_id":{"_eq":"X-Hasura-User-Id"}}""", false, ExpectedResult = true)]
        [TestCase("""{"_or":[""" + kOwnerBoundToSession + "," + kOwnerBoundToSession + "]}", false, ExpectedResult = true)]
        [TestCase("""{"_or":[{"_and":[""" + kOwnerBoundToSession + "]}," + kOwnerBoundToSession + "]}", false, ExpectedResult = true)]
        [TestCase("""{"_or":[""" + kOwnerBoundToSession + """,{"owner_id":{"_in":"x-hasura-editable-owners"}}]}""", false, ExpectedResult = false)]
        [TestCase("""{"_or":[""" + kOwnerBoundToSession + """,{"owner_id":{"_in":"x-hasura-editable-owners"}}]}""", true, ExpectedResult = false)]
        [TestCase("""{"_or":[""" + kOwnerBoundToSession + "," + kOwnerNull + "]}", false, ExpectedResult = false)]
        [TestCase("""{"_or":[""" + kOwnerBoundToSession + "," + kOwnerNull + "]}", true, ExpectedResult = true)]
        [TestCase("""{"_and":[{"active":{"_eq":true}},{"_or":[""" + kOwnerBoundToSession + "," + kOwnerNull + "]}]}", true, ExpectedResult = true)]
        [TestCase(kOwnerNull, true, ExpectedResult = false)]
        [TestCase("""{"_or":[]}""", false, ExpectedResult = false)]
        [TestCase("""{"_and":[]}""", false, ExpectedResult = false)]
        [TestCase("""{"_and":""" + kOwnerBoundToSession + "}", false, ExpectedResult = false)]
        [TestCase("""{"_not":""" + kOwnerBoundToSession + "}", false, ExpectedResult = false)]
        [TestCase("""{"report_owner_id":{"_neq":"X-Hasura-User-Id"}}""", false, ExpectedResult = false)]
        [TestCase("""{"report_owner_id":{"_eq":"42"}}""", false, ExpectedResult = false)]
        [TestCase("""{"report_template_owner":{"_eq":"X-Hasura-User-Id"}}""", false, ExpectedResult = false)]
        [TestCase("{}", false, ExpectedResult = false)]
        [TestCase("[]", false, ExpectedResult = false)]
        public bool BindsOwnerToSession_AcceptsOnlyChecksThatPinTheOwnerInEveryBranch(string check, bool allowNullOwner)
        {
            using JsonDocument expression = JsonDocument.Parse(check);
            return BindsOwnerToSession(expression.RootElement, "report_owner_id", allowNullOwner, 0);
        }

        [Test]
        public void BindsOwnerToSession_RejectsChecksNestedBeyondTheDepthLimit()
        {
            string check = kOwnerBoundToSession;
            for (int level = 0; level <= kMaxCheckDepth; level++)
            {
                check = $"{{\"_and\":[{check}]}}";
            }
            using JsonDocument expression = JsonDocument.Parse(check, new JsonDocumentOptions { MaxDepth = 4 * kMaxCheckDepth });
            Assert.That(BindsOwnerToSession(expression.RootElement, "report_owner_id", false, 0), Is.False);
        }

        private static bool OwnerIsPreset(JsonElement permission, string ownerColumn)
        {
            return permission.GetProperty("permission").TryGetProperty("set", out JsonElement set)
                && set.ValueKind == JsonValueKind.Object
                && set.TryGetProperty(ownerColumn, out _);
        }

        private static string ReadAddMutation(string table)
        {
            DirectoryInfo apiCalls = kApiCallDirectory.Value
                ?? throw new InvalidOperationException($"The {kApiCallDirectoryName} directory is not reachable in this environment.");
            return File.ReadAllText(Path.Combine(apiCalls.FullName, kAddMutations[table]));
        }

        /// <summary>The permission's check accepts only rows whose owner column is the session user (see <see cref="BindsOwnerToSession"/>).</summary>
        private static bool OwnerIsCheckedAgainstSession(JsonElement permission, string ownerColumn, bool allowNullOwner)
        {
            return permission.GetProperty("permission").TryGetProperty("check", out JsonElement check)
                && BindsOwnerToSession(check, ownerColumn, allowNullOwner, 0);
        }

        /// <summary>
        /// True if every row the Hasura boolean expression accepts has its owner column equal to the session user.
        /// The owner condition must stand at the top level or inside an <c>_and</c>, and every branch of an <c>_or</c>
        /// must bind it as well, so a loosening branch such as <c>owner_id _in x-hasura-editable-owners</c> is caught.
        /// With <paramref name="allowNullOwner"/>, an <c>_or</c> branch may instead require the owner to be null.
        /// </summary>
        private static bool BindsOwnerToSession(JsonElement expression, string ownerColumn, bool allowNullOwner, int depth)
        {
            if (expression.ValueKind != JsonValueKind.Object || depth > kMaxCheckDepth)
            {
                return false;
            }
            return expression.EnumerateObject().Any(condition => ConditionBindsOwner(condition, ownerColumn, allowNullOwner, depth));
        }

        private static bool ConditionBindsOwner(JsonProperty condition, string ownerColumn, bool allowNullOwner, int depth)
        {
            if (condition.Name == ownerColumn)
            {
                return ComparesWithSessionUser(condition.Value);
            }
            if (condition.Value.ValueKind != JsonValueKind.Array)
            {
                return false;
            }
            List<JsonElement> branches = condition.Value.EnumerateArray().ToList();
            return condition.Name switch
            {
                "_and" => branches.Any(branch => BindsOwnerToSession(branch, ownerColumn, allowNullOwner, depth + 1)),
                "_or" => branches.Count > 0 && branches.All(branch => BindsOwnerToSession(branch, ownerColumn, allowNullOwner, depth + 1)
                    || (allowNullOwner && RequiresNullOwner(branch, ownerColumn))),
                _ => false
            };
        }

        private static bool ComparesWithSessionUser(JsonElement comparison)
        {
            return comparison.ValueKind == JsonValueKind.Object
                && comparison.TryGetProperty("_eq", out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                && string.Equals(value.GetString(), kSessionUserId, StringComparison.OrdinalIgnoreCase);
        }

        private static bool RequiresNullOwner(JsonElement branch, string ownerColumn)
        {
            return branch.ValueKind == JsonValueKind.Object
                && branch.TryGetProperty(ownerColumn, out JsonElement comparison)
                && comparison.ValueKind == JsonValueKind.Object
                && comparison.TryGetProperty("_is_null", out JsonElement isNull)
                && isNull.ValueKind == JsonValueKind.True;
        }

        private static bool WritesColumn(JsonElement permission, string column)
        {
            return permission.GetProperty("permission").TryGetProperty("columns", out JsonElement columns)
                && columns.EnumerateArray().Any(entry => entry.GetString() == column);
        }

        private static string RoleOf(JsonElement permission) => permission.GetProperty("role").GetString() ?? "";

        private static List<JsonElement> ReadUserRolePermissions(string tableName, string kind)
        {
            FileInfo metadataFile = kMetadataFileInfo.Value ?? throw new InvalidOperationException(kMetadataOutOfReach);
            using JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(metadataFile.FullName));

            foreach (JsonElement table in metadata.RootElement.GetProperty("args").GetProperty("metadata")
                .GetProperty("sources").EnumerateArray().SelectMany(source => source.GetProperty("tables").EnumerateArray()))
            {
                JsonElement declaration = table.GetProperty("table");
                if (declaration.GetProperty("name").GetString() != tableName || declaration.GetProperty("schema").GetString() != "public")
                {
                    continue;
                }
                return table.TryGetProperty(kind, out JsonElement permissions)
                    ? permissions.EnumerateArray().Where(entry => kUserRoles.Contains(RoleOf(entry))).Select(entry => entry.Clone()).ToList()
                    : [];
            }
            throw new InvalidOperationException($"public.{tableName} is not tracked in {kMetadataFile}.");
        }

        private static DirectoryInfo? LocateApiCalls()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                DirectoryInfo repository = new(Path.Combine(directory.FullName, "roles", "common", "files", kApiCallDirectoryName));
                DirectoryInfo installed = new(Path.Combine(directory.FullName, kApiCallDirectoryName));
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
