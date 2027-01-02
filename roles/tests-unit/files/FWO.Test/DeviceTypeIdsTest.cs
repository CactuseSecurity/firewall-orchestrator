using System.Text.Json.Nodes;
using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Pins the device type ids of <see cref="DeviceTypeIds"/> to the device types seeded by fworch-fill-stm.sql and
    /// added by the upgrade scripts, and the dummy gateways the importer may register to the host-based vendors.
    /// Nothing in the build runs the sql, so a mismatch would first show up in a running installation.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class DeviceTypeIdsTest
    {
        private static readonly string kCreationDirectory = Path.Combine("roles", "database", "files", "sql", "creation");
        private static readonly string kUpgradeDirectory = Path.Combine("roles", "database", "files", "upgrade");
        private static readonly string kMetadataDirectory = Path.Combine("roles", "api", "files");
        private const string kFillStmFile = "fworch-fill-stm.sql";
        private const string kMetadataFile = "replace_metadata.json";
        private const string kImporterRole = "importer";

        private static readonly List<(int Id, string Name, string Manufacturer, bool IsManagement)> kHostBasedDeviceTypes =
        [
            (DeviceTypeIds.kGuardicoreManagement, "Guardicore Management", "Akamai", true),
            (DeviceTypeIds.kGuardicoreGateway, "Guardicore Gateway", "Akamai", false),
            (DeviceTypeIds.kIllumioManagement, "Illumio Management", "Illumio", true),
            (DeviceTypeIds.kIllumioGateway, "Illumio Gateway", "Illumio", false)
        ];

        private static readonly List<(string Gateway, string Management)> kPolicyGatewayTypes =
        [
            ("Guardicore Gateway", "Guardicore Management"),
            ("Illumio Gateway", "Illumio Management")
        ];
        internal static readonly string[] expected = new[] { "dev_name", "dev_uid", "dev_typ_id", "mgm_id" };

        [Test]
        public void HostBasedDeviceTypes_AreSeededAndUpgradedWithTheirIds()
        {
            string fillStm = ReadFile(kCreationDirectory, kFillStmFile);
            List<string> upgrades = ReadUpgrades();

            Assert.Multiple(() =>
            {
                foreach ((int id, string name, string manufacturer, bool isManagement) in kHostBasedDeviceTypes)
                {
                    string values = $"VALUES ({id},'{name}','REST','{manufacturer}','',false,{(isManagement ? "true" : "false")},false) ON CONFLICT DO NOTHING;";
                    Assert.That(fillStm, Does.Contain(values), name);
                    Assert.That(upgrades.Exists(upgrade => upgrade.Contains(values)), Is.True, $"upgrade of {name}");
                }
            });
        }

        [Test]
        public void ImporterMayRegisterOnlyHostBasedPolicyGateways()
        {
            JsonNode permission = ImporterDeviceInsertPermission();
            List<JsonNode> alternatives = [.. (permission["check"]?["_or"]?.AsArray() ?? []).OfType<JsonNode>()];

            Assert.Multiple(() =>
            {
                Assert.That(alternatives, Has.Count.EqualTo(kPolicyGatewayTypes.Count));
                foreach ((string gateway, string management) in kPolicyGatewayTypes)
                {
                    Assert.That(alternatives.Exists(alternative => AllowsPair(alternative, gateway, management)), Is.True, gateway);
                }
                Assert.That(alternatives.Exists(alternative => AllowsPair(alternative, "Illumio Gateway", "Guardicore Management")), Is.False);
                Assert.That(permission["columns"]?.AsArray().Select(column => column?.GetValue<string>()),
                    Is.EquivalentTo(expected));
                Assert.That(permission["set"]?["dev_comment"]?.GetValue<string>(), Is.EqualTo("Dummy gateway grouping host-based policies."));
            });
        }

        private static bool AllowsPair(JsonNode alternative, string gateway, string management)
        {
            string? gatewayName = alternative["stm_dev_typ"]?["dev_typ_name"]?["_eq"]?.GetValue<string>();
            string? gatewayVersion = alternative["stm_dev_typ"]?["dev_typ_version"]?["_eq"]?.GetValue<string>();
            string? managementName = alternative["management"]?["stm_dev_typ"]?["dev_typ_name"]?["_eq"]?.GetValue<string>();
            string? managementVersion = alternative["management"]?["stm_dev_typ"]?["dev_typ_version"]?["_eq"]?.GetValue<string>();
            return gatewayName == gateway && managementName == management && gatewayVersion == "REST" && managementVersion == "REST";
        }

        private static JsonNode ImporterDeviceInsertPermission()
        {
            JsonNode metadata = JsonNode.Parse(ReadFile(kMetadataDirectory, kMetadataFile))
                ?? throw new AssertionException("The Hasura metadata is empty.");
            JsonNode device = (metadata["args"]?["metadata"]?["sources"]?[0]?["tables"]?.AsArray() ?? [])
                .OfType<JsonNode>()
                .First(table => table["table"]?["name"]?.GetValue<string>() == "device" && table["table"]?["schema"]?.GetValue<string>() == "public");
            return (device["insert_permissions"]?.AsArray() ?? [])
                .OfType<JsonNode>()
                .First(entry => entry["role"]?.GetValue<string>() == kImporterRole)["permission"]
                ?? throw new AssertionException("The importer has no insert permission on device.");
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
            Assert.Ignore($"{fileName} is not reachable in this environment, so the device types cannot be checked.");
            return "";
        }

        private static List<string> ReadUpgrades()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                DirectoryInfo upgradeDirectory = new(Path.Combine(directory.FullName, kUpgradeDirectory));
                if (upgradeDirectory.Exists)
                {
                    return [.. upgradeDirectory.GetFiles("*.sql").Select(file => File.ReadAllText(file.FullName))];
                }
            }
            Assert.Ignore("The upgrade scripts are not reachable in this environment, so the device types cannot be checked.");
            return [];
        }
    }
}
