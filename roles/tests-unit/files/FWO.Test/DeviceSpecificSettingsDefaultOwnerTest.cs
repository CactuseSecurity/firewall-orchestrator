using System.Text.Json;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Services.DeviceSpecificSettings;
using FWO.Ui.Pages.Settings;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers the default owner of generic device types: where the setting is offered, which owners can be selected, how it
/// is exported and imported, and which device types use an owner as default.
/// </summary>
[TestFixture]
[Parallelizable]
internal class DeviceSpecificSettingsDefaultOwnerTest
{
    private const int kProxyTypeId = 1001;
    private const long kGlobalNodeId = 1;
    private const long kProxyNodeId = 2;
    private const string kProxyName = "Skyhigh Web Gateway";
    private const string kProxyVersion = "12ff";
    private const string kFwoVersion = "10.6.0";
    private static readonly string kKey = DeviceSpecificSettingKeys.DefaultOwner.DatabaseKey;

    private static readonly FwoOwner kOwnerWithAppId = new() { Id = 7, Name = "Proxy Team", ExtAppId = "APP-7" };
    private static readonly FwoOwner kOwnerWithoutAppId = new() { Id = 8, Name = "Web Team" };
    private static readonly FwoOwner kInactiveOwner = new() { Id = 9, Name = "Old Team", Active = false };
    private static readonly FwoOwner kSuperOwner = new() { Id = 0, Name = "super-owner", IsDefault = true };

    [TestCase(1000, false)]
    [TestCase(1001, true)]
    [TestCase(DeviceTypeIds.kGuardicoreManagement, false)]
    public void GenericDeviceTypes_HaveIdsAboveTheFirewallDeviceTypes(int deviceTypeId, bool isGeneric)
    {
        Assert.That(DeviceTypeIds.IsGeneric(deviceTypeId), Is.EqualTo(isGeneric));
    }

    /// <summary>One default per device type is enough: neither all device types nor a single management can have one.</summary>
    [Test]
    public void Field_IsOnlyOfferedForGenericDeviceTypes()
    {
        List<Management> managements = [.. DeviceSpecificSettingsDataTest.SampleManagements(), ProxyManagement()];
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(managements, []);
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.DefaultOwner)!;

        List<string> offeredAt = [.. root.SelfAndDescendants().Where(field.AppliesTo).Select(node => node.Name)];

        Assert.That(offeredAt, Is.EqualTo(new List<string> { $"{kProxyName} {kProxyVersion}" }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Form_ShowsTheFieldOnlyWhileTheModuleIsAvailable(bool isModuleAvailable)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, kOwnerWithAppId);
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)kOwnerWithAppId.Id);
        List<Module> requestedModules = [];
        DeviceSpecificSettingsService service = new(new DeviceSpecificSettingsManager(api), module =>
        {
            requestedModules.Add(module);
            return isModuleAvailable;
        });
        DeviceSpecificNode root = await service.LoadHierarchyAsync(api.Managements);

        DeviceSpecificLevelForm form = await service.LoadFormAsync(root.Children.Single());

        Assert.Multiple(() =>
        {
            Assert.That(form.Fields.Any(state => state.Field.Key == DeviceSpecificSettingKeys.DefaultOwner), Is.EqualTo(isModuleAvailable));
            Assert.That(form.Fields.Any(state => state.Field.Key == DeviceSpecificSettingKeys.Templates), Is.True, "other settings belong to no module");
            Assert.That(requestedModules.Distinct(), Is.EqualTo(new List<Module> { Module.GenericRecertification }));
        });
    }

    [Test]
    public void Editor_StoresThePositiveIdAndTreatsEmptyAsUndefined()
    {
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.DefaultOwner)!;
        DeviceSpecificSettingsScope scope = new() { ScopeType = DeviceSpecificScopeType.DeviceType, ObjectKey = "1001", NodeId = kProxyNodeId, ParentNodeId = kGlobalNodeId };
        DeviceSpecificSettingsChangeSet selected = new(scope);
        DeviceSpecificSettingsChangeSet cleared = new(scope);

        field.SetOverride(selected, "7");
        field.SetOverride(cleared, "");

        Assert.Multiple(() =>
        {
            Assert.That(selected.Upserts.Single().Key, Is.EqualTo(DeviceSpecificSettingKeys.DefaultOwner));
            Assert.That(selected.Removals, Is.Empty);
            Assert.That(cleared.Upserts, Is.Empty);
            Assert.That(cleared.Removals, Does.Contain(DeviceSpecificSettingKeys.DefaultOwner));
            Assert.That(field.Read(new GlobalDeviceSpecificSettings()), Is.Empty);
            Assert.That(field.Read(new GlobalDeviceSpecificSettings { DefaultOwner = 7 }), Is.EqualTo("7"));
        });
    }

    /// <summary>The importer uses no inactive owner, so only a stored one stays visible.</summary>
    [TestCase("", new[] { 7, 8 })]
    [TestCase("7", new[] { 7, 8 })]
    [TestCase("9", new[] { 7, 8, 9 })]
    [TestCase("99", new[] { 7, 8, 99 })]
    public void Options_AreTheActiveOwnersAndTheStoredOne(string storedValue, int[] expectedIds)
    {
        List<FwoOwner> options = DeviceSpecificSettingsData.OwnerOptions([kSuperOwner, kOwnerWithAppId, kOwnerWithoutAppId, kInactiveOwner], storedValue);

        Assert.That(options.Select(owner => owner.Id), Is.EqualTo(expectedIds));
    }

    [Test]
    public async Task DeviceTypesUsingAnOwner_AreFoundByTheirStoredValue()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, kOwnerWithAppId);
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)kOwnerWithAppId.Id);
        DeviceSpecificSettingsManager manager = new(api);

        List<DeviceSpecificConfigNodeData> nodesOfDefaultOwner = await manager.GetNodesUsingDefaultOwnerAsync(kOwnerWithAppId.Id);
        List<DeviceSpecificConfigNodeData> nodesOfOtherOwner = await manager.GetNodesUsingDefaultOwnerAsync(kOwnerWithoutAppId.Id);

        Assert.Multiple(() =>
        {
            Assert.That(nodesOfDefaultOwner.Select(node => (node.Id, node.ObjectKey)),
                Is.EqualTo(new List<(long, string)> { (kProxyNodeId, kProxyTypeId.ToString()) }));
            Assert.That(nodesOfOtherOwner, Is.Empty);
        });
    }

    [Test]
    public async Task ClearDefaultOwner_KeepsTheOtherSettingsOfTheDeviceType()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, kOwnerWithAppId);
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)kOwnerWithAppId.Id);
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.Templates, "template");

        await new DeviceSpecificSettingsManager(api).ClearDefaultOwnerAsync(kProxyNodeId);

        Assert.Multiple(() =>
        {
            Assert.That(api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner), Is.Null);
            Assert.That(api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.Templates)?.Value<string>(), Is.EqualTo("template"));
        });
    }

    /// <summary>Owner IDs differ between installations, so packages hold the external app ID, or the name without one.</summary>
    [TestCase(7, "APP-7")]
    [TestCase(8, "Web Team")]
    public async Task ExportedOwner_IsMappedToTheOwnerOfTheTargetInstallation(int ownerId, string expectedReference)
    {
        InMemoryDeviceSpecificSettingsApiConnection source = CreateInstallation(kProxyTypeId, kOwnerWithAppId, kOwnerWithoutAppId);
        source.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)ownerId);
        InMemoryDeviceSpecificSettingsApiConnection target = CreateInstallation(kProxyTypeId + 1,
            new FwoOwner { Id = 70, Name = "Renamed Team", ExtAppId = "APP-7" }, new FwoOwner { Id = 80, Name = "Web Team" });

        DeviceSpecificSettingsPackage package = (await CreateService(source).ExportAsync()).Package;
        DeviceSpecificSettingsImportPlan plan = await CreateService(target).ImportAsync(package, DeviceSpecificSettingsImportMode.Merge, dryRun: false);

        Assert.Multiple(() =>
        {
            Assert.That(package.Nodes.Single().Values[kKey].GetString(), Is.EqualTo(expectedReference));
            Assert.That(plan.HasErrors, Is.False);
            Assert.That(plan.Nodes.Single().Changes.Single().NewValue, Is.EqualTo($"\"{expectedReference}\""), "the preview shows no ID");
            Assert.That(target.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner)?.Value<int>(), Is.EqualTo(ownerId * 10));
        });
    }

    [Test]
    public async Task Export_LeavesOutADeletedOwner()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, kOwnerWithAppId);
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)99);

        DeviceSpecificSettingsExportResult result = await CreateService(api).ExportAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Package.Nodes, Is.Empty);
            Assert.That(result.Warnings.Single(), Does.Contain(kKey).And.Contain("owner 99 no longer exists"));
        });
    }

    /// <summary>A package that does not name exactly one owner is refused as a whole, as guessing would assign items to the wrong owner.</summary>
    [TestCase("\"nobody\"", "does not exist")]
    [TestCase("\"APP-7\"", "is ambiguous")]
    [TestCase("\"super-owner\"", "a positive JSON integer is required")]
    [TestCase("7", "as a JSON string")]
    public async Task Import_RefusesAnOwnerThatIsNotUnique(string json, string expectedMessage)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, kSuperOwner, kOwnerWithAppId, new FwoOwner { Id = 10, Name = "APP-7" });

        DeviceSpecificSettingsImportPlan plan = await CreateService(api).ImportAsync(ProxyPackage(json), DeviceSpecificSettingsImportMode.Merge, dryRun: false);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Errors.Single().Path, Is.EqualTo($"nodes[0].values.{kKey}"));
            Assert.That(plan.Errors.Single().Message, Does.Contain(expectedMessage));
            Assert.That(api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner), Is.Null);
        });
    }

    /// <summary>An owner whose name is its own app ID fits twice but is still one owner.</summary>
    [Test]
    public async Task Import_AcceptsAnOwnerNamedLikeItsAppId()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateInstallation(kProxyTypeId, new FwoOwner { Id = 11, Name = "APP-11", ExtAppId = "APP-11" });

        await CreateService(api).ImportAsync(ProxyPackage("\"APP-11\""), DeviceSpecificSettingsImportMode.Merge, dryRun: false);

        Assert.That(api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner)?.Value<int>(), Is.EqualTo(11));
    }

    private static Management ProxyManagement(int deviceTypeId = kProxyTypeId) => new()
    {
        Id = 300,
        Name = "proxy",
        DeviceType = new DeviceType { Id = deviceTypeId, Name = kProxyName, Version = kProxyVersion, Manufacturer = "Skyhigh" }
    };

    /// <summary>Installation with one proxy management, its stored device type level and the given owners.</summary>
    private static InMemoryDeviceSpecificSettingsApiConnection CreateInstallation(int deviceTypeId, params FwoOwner[] owners)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = new();
        Management management = ProxyManagement(deviceTypeId);
        api.DeviceTypes.Add(management.DeviceType);
        api.Managements.Add(management);
        api.Owners.AddRange(owners);
        api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, "global", displayName: "Global");
        api.AddNode(kProxyNodeId, DeviceSpecificScopeType.DeviceType, deviceTypeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            kGlobalNodeId, $"{kProxyName} {kProxyVersion}");
        return api;
    }

    private static DeviceSpecificSettingsTransferService CreateService(InMemoryDeviceSpecificSettingsApiConnection api) =>
        new(api, new DeviceSpecificSettingsManager(api), kFwoVersion);

    private static DeviceSpecificSettingsPackage ProxyPackage(string ownerJson) => new()
    {
        Nodes =
        [
            new DeviceSpecificSettingsPackageNode
            {
                Level = "device_type",
                DeviceTypeName = kProxyName,
                DeviceTypeVersion = kProxyVersion,
                Values = new() { [kKey] = JsonDocument.Parse(ownerJson).RootElement.Clone() }
            }
        ]
    };
}
