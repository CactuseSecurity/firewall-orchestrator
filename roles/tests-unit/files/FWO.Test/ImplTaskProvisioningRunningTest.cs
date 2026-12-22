using System.Text.Json;
using FWO.Data;
using FWO.Data.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the computed field provisioning_running of request.impltask (#6040): the mark of a task as written by the
    /// provisioning counts only while a request of its ticket carries the provisioning on or writes the task. Every role reading
    /// implementation tasks loads the field with the shared fragment, so a role without the grant would fail to load any
    /// ticket; the users implementing tasks get the field instead of access to the external requests. Checked statically,
    /// like the other Hasura permissions, as the unit tests run without Hasura.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ImplTaskProvisioningRunningTest
    {
        private const string kField = "provisioning_running";
        private const string kFunction = "impltask_provisioning_running";
        private const string kRequestSchema = "request";
        private const string kImplTaskTable = "impltask";
        private const string kOutOfReach = "The Hasura metadata is not reachable in this environment.";

        private static readonly Lazy<FileInfo?> kMetadataFile = new(() => LocateFile(Path.Combine("roles", "api", "files"), "replace_metadata.json"));
        private static readonly Lazy<FileInfo?> kApiFunctionsFile =
            new(() => LocateFile(Path.Combine("roles", "database", "files", "sql", "idempotent"), "fworch-api-funcs.sql"));
        private static readonly Lazy<FileInfo?> kImplTaskFragmentFile =
            new(() => LocateFile(Path.Combine("roles", "common", "files", "fwo-api-calls", "request", "fragments"), "implTaskDetails.graphql"));
        private static readonly Lazy<FileInfo?> kAdditionalInfoQueryFile =
            new(() => LocateFile(Path.Combine("roles", "common", "files", "fwo-api-calls", "request"), "getImplTaskAdditionalInfo.graphql"));

        [Test]
        public void Metadata_DeclaresTheFieldOnTheFunction()
        {
            JsonElement table = ReadImplTaskTable();
            JsonElement? field = table.TryGetProperty("computed_fields", out JsonElement fields)
                ? fields.EnumerateArray().Where(entry => entry.GetProperty("name").GetString() == kField).Select(entry => (JsonElement?)entry).FirstOrDefault()
                : null;

            Assert.That(field, Is.Not.Null, $"{kField} is not declared");
            JsonElement function = field!.Value.GetProperty("definition").GetProperty("function");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(function.GetProperty("name").GetString(), Is.EqualTo(kFunction));
                Assert.That(function.GetProperty("schema").GetString(), Is.EqualTo("public"));
            }
        }

        /// <summary>Every role that may read implementation tasks may read the field, as the shared fragment selects it.</summary>
        [Test]
        public void Metadata_GrantsTheFieldToEveryRoleReadingImplTasks()
        {
            List<JsonElement> permissions = [.. ReadImplTaskTable().GetProperty("select_permissions").EnumerateArray()];
            List<string> missing = [.. permissions
                .Where(permission => !permission.GetProperty("permission").TryGetProperty("computed_fields", out JsonElement granted)
                    || !granted.EnumerateArray().Any(name => name.GetString() == kField))
                .Select(permission => permission.GetProperty("role").GetString() ?? "")];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(permissions, Is.Not.Empty);
                Assert.That(missing, Is.Empty, $"roles without {kField}: {string.Join(", ", missing)}");
            }
        }

        /// <summary>
        /// The function is defined in the idempotent SQL run on every installation and upgrade, recognizes the requests
        /// carrying the provisioning on by the same keys the middleware writes, and counts the write of a single task for
        /// that task.
        /// </summary>
        [Test]
        public void ApiFunctions_DefineTheFunctionWithTheKeysOfTheMiddleware()
        {
            string functions = ReadText(kApiFunctionsFile);
            int start = functions.IndexOf($"FUNCTION public.{kFunction}(impltask_row request.impltask)", StringComparison.Ordinal);

            Assert.That(start, Is.GreaterThanOrEqualTo(0), $"{kFunction} is not defined");
            string definition = functions[start..];
            definition = definition[..(definition.IndexOf("$function$;", StringComparison.Ordinal) + 1)];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(definition, Does.Contain("finish_date IS NULL"));
                Assert.That(definition, Does.Contain($"'\"{ExternalVarKeys.SingleImplTask}\"'"));
                Assert.That(definition, Does.Contain($"'\"{ExternalVarKeys.ResumeProvisioning}\"'"));
                Assert.That(definition, Does.Contain("ext_req.impltask_id = impltask_row.id"));
                Assert.That(definition, Does.Contain("STABLE"));
            }
        }

        [Test]
        public void Queries_SelectTheFieldWithTheMark()
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(ReadText(kImplTaskFragmentFile), Does.Contain($"\n  {kField}\n"));
                Assert.That(ReadText(kAdditionalInfoQueryFile), Does.Contain($"\n    {kField}\n"));
            }
        }

        [Test]
        public void ImplTask_ReadsAndCopiesTheField()
        {
            const string kJson = "{\"id\":7,\"provisioning_running\":true}";

            WfImplTask? systemTextJson = JsonSerializer.Deserialize<WfImplTask>(kJson);
            WfImplTask? newtonsoft = Newtonsoft.Json.JsonConvert.DeserializeObject<WfImplTask>(kJson);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(systemTextJson?.ProvisioningRunning, Is.True);
                Assert.That(newtonsoft?.ProvisioningRunning, Is.True);
                Assert.That(new WfImplTask(newtonsoft!).ProvisioningRunning, Is.True);
                Assert.That(new WfImplTask().ProvisioningRunning, Is.False, "a task not read from the database has no running provisioning");
            }
        }

        private static JsonElement ReadImplTaskTable()
        {
            using JsonDocument metadata = JsonDocument.Parse(ReadText(kMetadataFile));
            foreach (JsonElement source in metadata.RootElement.GetProperty("args").GetProperty("metadata").GetProperty("sources").EnumerateArray())
            {
                foreach (JsonElement table in source.GetProperty("tables").EnumerateArray())
                {
                    JsonElement declaration = table.GetProperty("table");
                    if (declaration.GetProperty("name").GetString() == kImplTaskTable && declaration.GetProperty("schema").GetString() == kRequestSchema)
                    {
                        return table.Clone();
                    }
                }
            }
            throw new InvalidOperationException($"{kRequestSchema}.{kImplTaskTable} is not tracked.");
        }

        private static string ReadText(Lazy<FileInfo?> file)
        {
            return File.ReadAllText((file.Value ?? throw new InvalidOperationException(kOutOfReach)).FullName).Replace("\r\n", "\n");
        }

        /// <summary>
        /// Skips the checks where the files are not deployed, because passing on no input at all would report the field as
        /// sound without having read it.
        /// </summary>
        [SetUp]
        public void SkipWithoutFiles()
        {
            if (kMetadataFile.Value is null || kApiFunctionsFile.Value is null || kImplTaskFragmentFile.Value is null || kAdditionalInfoQueryFile.Value is null)
            {
                Assert.Ignore(kOutOfReach);
            }
        }

        /// <summary>
        /// Locates a file in the repository or in the directory the installer copies it to next to the tests, walking up
        /// from the directory of the test assembly.
        /// </summary>
        /// <returns>The file, or null when it is out of reach.</returns>
        private static FileInfo? LocateFile(string repositoryDirectory, string fileName)
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                FileInfo repository = new(Path.Combine(directory.FullName, repositoryDirectory, fileName));
                FileInfo installed = new(Path.Combine(directory.FullName, fileName));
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
