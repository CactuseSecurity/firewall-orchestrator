using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers the field schema of the device specific settings UI and building its tree from the real managements.
/// </summary>
[TestFixture]
[Parallelizable]
internal class DeviceSpecificSettingsDataTest
{
    private static readonly List<string> kBoolOptionValues = [bool.TrueString, bool.FalseString];
    private static readonly List<string> kLayerGuardTextKeys =
    [
        "dss_cp_layer_guard_section_name_template",
        "dss_cp_layer_guard_zone_name_replacements",
        "dss_zone_name_substring",
        "dss_zone_name_replacement",
        "E5302",
        "E5306",
        "H5199y",
        "H5199ya"
    ];
    private static readonly string[] ExpectedDeviceTypeNames = ["Check Point R8x", "FortiADOM 5ff"];
    private static readonly string[] ExpectedDeviceTypeKeys = ["9", "11"];
    private static readonly string[] ExpectedManagementNames = ["cp-mgr"];
    private static readonly string[] ExpectedGatewayKeys = ["200", "201"];
    private static readonly string[] ExpectedScopeChain = ["Gateway:210", "Management:101", "DeviceType:11", "Global:global"];
    private static readonly string[] ExpectedParsedList = ["a", "b"];
    private static readonly List<DeviceSpecificSettingsScope> kNoPersistedScopes = [];
    private static readonly string[] ExpectedParsedListWithEmpty = ["a", ""];

    internal static List<Management> SampleManagements() =>
    [
        new()
        {
            Id = 100,
            Name = "cp-mgr",
            DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x", Manufacturer = "Check Point" },
            Devices = [new Device { Id = 201, Name = "cp-gw-b" }, new Device { Id = 200, Name = "cp-gw-a" }]
        },
        new()
        {
            Id = 101,
            Name = "forti-adom",
            DeviceType = new DeviceType { Id = 11, Name = "FortiADOM", Version = "5ff", Manufacturer = "Fortinet" },
            Devices = [new Device { Id = 210, Name = "fgt-1" }]
        },
        new()
        {
            Id = 102,
            Name = "hidden-mgr",
            HideInUi = true,
            DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x", Manufacturer = "Check Point" },
            Devices = [new Device { Id = 220, Name = "hidden-gw" }]
        },
        new()
        {
            Id = 103,
            Name = "router-mgr",
            DeviceType = new DeviceType { Id = 17, Name = "DummyRouter Management", Version = "1", IsPureRoutingDevice = true },
            Devices = [new Device { Id = 230, Name = "router" }]
        }
    ];

    private static DeviceSpecificFieldDefinition Field(DeviceSpecificSettingKey key) =>
        DeviceSpecificSettingsData.FindField(key) ?? throw new AssertionException($"unknown field {key}");

    private static readonly List<string> kAllRuleModes =
        [nameof(ProvisioningRuleImplementationMode.Automatic), nameof(ProvisioningRuleImplementationMode.Manual), nameof(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem)];
    private static readonly List<string> kGatewayRuleModes =
        [nameof(ProvisioningRuleImplementationMode.Automatic), nameof(ProvisioningRuleImplementationMode.Manual)];

    [Test]
    public void RequestSettings_AreNumbersOfferedUpToTheManagementOnly()
    {
        DeviceSpecificFieldDefinition timeout = Field(DeviceSpecificSettingKeys.RequestResponseTimeout);
        DeviceSpecificFieldDefinition cycles = Field(DeviceSpecificSettingKeys.RequestCyclesBetweenAttempts);
        Assert.Multiple(() =>
        {
            Assert.That(timeout.Kind, Is.EqualTo(DeviceSpecificFieldKind.Number));
            Assert.That(timeout.Section, Is.EqualTo(DeviceSpecificFieldSection.ExternalRequests));
            Assert.That(timeout.AppliesToLevel(DeviceSpecificScopeType.Management), Is.True);
            Assert.That(timeout.AppliesToLevel(DeviceSpecificScopeType.Gateway), Is.False);
            Assert.That(timeout.MinimumNumber, Is.EqualTo(1));
            Assert.That(Field(DeviceSpecificSettingKeys.RequestMaxAttempts).MinimumNumber, Is.EqualTo(1));
            Assert.That(cycles.MinimumNumber, Is.Zero);
            Assert.That(timeout.Read(new GlobalDeviceSpecificSettings()), Is.EqualTo("300"));
        });
    }

    [TestCase("0", 0, 0)]
    [TestCase(" 12 ", 1, 12)]
    public void ParseNumber_AcceptsWholeNumbersFromTheMinimum(string value, int minimum, int expected)
    {
        Assert.That(DeviceSpecificSettingsData.ParseNumber(DeviceSpecificSettingKeys.RequestMaxAttempts, value, minimum), Is.EqualTo(expected));
    }

    [TestCase("0", 1)]
    [TestCase("-1", 0)]
    [TestCase("2.5", 0)]
    [TestCase("", 0)]
    [TestCase("ten", 0)]
    public void ParseNumber_RejectsOtherValues(string value, int minimum)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DeviceSpecificSettingsData.ParseNumber(DeviceSpecificSettingKeys.RequestMaxAttempts, value, minimum));
    }

    [Test]
    public void ExternalTicketSystemSettings_AreOfferedUpToTheManagementOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Field(DeviceSpecificSettingKeys.ImplementationMode).AppliesToLevel(DeviceSpecificScopeType.Management), Is.True);
            Assert.That(Field(DeviceSpecificSettingKeys.ImplementationMode).AppliesToLevel(DeviceSpecificScopeType.Gateway), Is.False);
            Assert.That(Field(DeviceSpecificSettingKeys.RerouteToExternalTicketSystem).AppliesToLevel(DeviceSpecificScopeType.Gateway), Is.False);
            Assert.That(Field(DeviceSpecificSettingKeys.ImplementationModeForRules).AppliesToLevel(DeviceSpecificScopeType.Gateway), Is.True);
        });
    }

    [Test]
    public void RuleImplementationMode_OffersExternalTicketSystemUpToTheManagementOnly()
    {
        DeviceSpecificFieldDefinition field = Field(DeviceSpecificSettingKeys.ImplementationModeForRules);
        string automatic = nameof(ProvisioningRuleImplementationMode.Automatic);
        string external = nameof(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);

        Assert.Multiple(() =>
        {
            Assert.That(field.OptionsForLevel(DeviceSpecificScopeType.Management, automatic).Select(option => option.Value), Is.EqualTo(kAllRuleModes));
            Assert.That(field.OptionsForLevel(DeviceSpecificScopeType.Gateway, automatic).Select(option => option.Value), Is.EqualTo(kGatewayRuleModes));
            Assert.That(field.OptionsForLevel(DeviceSpecificScopeType.Gateway, external).Select(option => option.Value), Is.EqualTo(kAllRuleModes),
                "a value stored before the restriction stays visible");
        });
    }

    private static DeviceSpecificNode Node(DeviceSpecificNode root, DeviceSpecificScopeType scopeType, string objectKey) =>
        DeviceSpecificSettingsData.FindNode(root, new DeviceSpecificSettingsScope { ScopeType = scopeType, ObjectKey = objectKey })
            ?? throw new AssertionException($"unknown node {scopeType}:{objectKey}");

    [Test]
    public void BuildHierarchy_MirrorsVisibleManagementsGroupedByDeviceType()
    {
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), []);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.Level, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(root.Scope.ObjectKey, Is.EqualTo(DeviceSpecificSettingsData.GlobalObjectKey));
            Assert.That(root.Children.Select(n => n.Name), Is.EqualTo(ExpectedDeviceTypeNames));
            Assert.That(root.Children.Select(n => n.Scope.ObjectKey), Is.EqualTo(ExpectedDeviceTypeKeys));
            Assert.That(root.Children[0].Children.Select(n => n.Name), Is.EqualTo(ExpectedManagementNames));
            Assert.That(root.Children[0].Children[0].Children.Select(n => n.Scope.ObjectKey), Is.EqualTo(ExpectedGatewayKeys));
            Assert.That(root.SelfAndDescendants().Any(n => n.Name is "hidden-mgr" or "router-mgr"), Is.False);
            Assert.That(root.SelfAndDescendants().All(n => !n.IsPersisted), Is.True);
        }
    }

    [Test]
    public void BuildHierarchy_MarksEverythingBelowAFortinetDeviceType()
    {
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), []);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Node(root, DeviceSpecificScopeType.Gateway, "210").IsFortinet, Is.True);
            Assert.That(Node(root, DeviceSpecificScopeType.Management, "101").IsFortinet, Is.True);
            Assert.That(Node(root, DeviceSpecificScopeType.Gateway, "200").IsFortinet, Is.False);
            Assert.That(root.IsFortinet, Is.False);
        }
    }

    [Test]
    public void BuildHierarchy_LinksPersistedScopesByTypeAndObjectKey()
    {
        DeviceSpecificSettingsScope persistedManagement = new()
        {
            ScopeType = DeviceSpecificScopeType.Management,
            ObjectKey = "100",
            DisplayName = "old name",
            NodeId = 3,
            ParentNodeId = 2
        };
        DeviceSpecificSettingsScope sameKeyOtherType = new()
        {
            ScopeType = DeviceSpecificScopeType.Gateway,
            ObjectKey = "101",
            NodeId = 9,
            ParentNodeId = 3
        };

        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), [persistedManagement, sameKeyOtherType]);
        DeviceSpecificNode management = Node(root, DeviceSpecificScopeType.Management, "100");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(management.Scope.NodeId, Is.EqualTo(3));
            Assert.That(management.Name, Is.EqualTo("cp-mgr"));
            Assert.That(Node(root, DeviceSpecificScopeType.Management, "101").IsPersisted, Is.False);
        }
    }

    [Test]
    public void BuildHierarchy_GivesEveryNodeThePathOfItsPlaceInTheTree()
    {
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), kNoPersistedScopes);

        foreach (DeviceSpecificNode node in root.SelfAndDescendants())
        {
            List<DeviceSpecificSettingsScope> path = node.Path.ToScopes();
            List<DeviceSpecificNode> treePath = [.. node.SelfAndAncestors().Reverse()];
            Assert.That(path.Select(scope => (scope.ScopeType, scope.ObjectKey)),
                Is.EqualTo(treePath.Select(treeNode => (treeNode.Level, treeNode.Scope.ObjectKey))), node.Id);
        }
    }

    [Test]
    public void SelfAndAncestors_RunsFromTheNodeUpToGlobal()
    {
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), []);

        IEnumerable<string> chain = Node(root, DeviceSpecificScopeType.Gateway, "210").SelfAndAncestors().Select(n => n.Id);

        Assert.That(chain, Is.EqualTo(ExpectedScopeChain));
    }

    [Test]
    public void FieldsFor_HonoursLevelRangeAndFortinetRestriction()
    {
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(SampleManagements(), []);

        List<DeviceSpecificSettingKey> global = [.. DeviceSpecificSettingsData.FieldsFor(root).Select(f => f.Key)];
        List<DeviceSpecificSettingKey> checkPointGateway = [.. DeviceSpecificSettingsData.FieldsFor(Node(root, DeviceSpecificScopeType.Gateway, "200")).Select(f => f.Key)];
        List<DeviceSpecificSettingKey> fortiGateway = [.. DeviceSpecificSettingsData.FieldsFor(Node(root, DeviceSpecificScopeType.Gateway, "210")).Select(f => f.Key)];
        List<DeviceSpecificSettingKey> fortiManagement = [.. DeviceSpecificSettingsData.FieldsFor(Node(root, DeviceSpecificScopeType.Management, "101")).Select(f => f.Key)];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(global, Does.Contain(DeviceSpecificSettingKeys.ServiceObjectCreation));
            Assert.That(global, Does.Contain(DeviceSpecificSettingKeys.PositioningAlgorithm));
            Assert.That(checkPointGateway, Does.Not.Contain(DeviceSpecificSettingKeys.ServiceObjectCreation));
            Assert.That(checkPointGateway, Does.Contain(DeviceSpecificSettingKeys.PositioningAlgorithm));
            Assert.That(checkPointGateway, Does.Not.Contain(DeviceSpecificSettingKeys.RuleZoneFromOverride));
            Assert.That(fortiManagement, Does.Contain(DeviceSpecificSettingKeys.RuleZoneFromOverride));
            Assert.That(fortiManagement, Does.Contain(DeviceSpecificSettingKeys.SecurityProfiles));
            Assert.That(fortiGateway, Does.Not.Contain(DeviceSpecificSettingKeys.RuleZoneFromOverride));
            Assert.That(fortiGateway, Does.Not.Contain(DeviceSpecificSettingKeys.SecurityProfiles));
            Assert.That(fortiGateway, Does.Contain(DeviceSpecificSettingKeys.AutoPlanImplementation));
        }
    }

    [Test]
    public void Fields_AreOnlyOfferedWhereTheirKeyMayBeStored()
    {
        foreach (DeviceSpecificFieldDefinition field in DeviceSpecificSettingsData.Fields)
        {
            foreach (DeviceSpecificScopeType level in Enum.GetValues<DeviceSpecificScopeType>().Where(field.AppliesToLevel))
            {
                Assert.That(field.Key.IsAllowedAt(level), Is.True, $"{field.Id}@{level}");
            }
        }
    }

    [Test]
    public void Read_FormatsTheCompiledDefaults()
    {
        GlobalDeviceSpecificSettings defaults = DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.Gateway);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Field(DeviceSpecificSettingKeys.RuleLoggingOverride).Read(defaults), Is.EqualTo(nameof(ProvisioningLoggingMode.Log)));
            Assert.That(Field(DeviceSpecificSettingKeys.RuleZoneFromOverride).Read(defaults), Is.EqualTo("ANY"));
            Assert.That(Field(DeviceSpecificSettingKeys.SecurityProfiles).Read(defaults), Is.Empty);
        }
    }

    [Test]
    public void Read_OfAZoneFieldOnGlobalSettingsUsesTheDefault()
    {
        Assert.That(Field(DeviceSpecificSettingKeys.RuleZoneToOverride).Read(new GlobalDeviceSpecificSettings()), Is.EqualTo("ANY"));
    }

    [Test]
    public void SetOverride_ConvertsTheEditorValueToTheTypedSetting()
    {
        DeviceSpecificSettingsChangeSet changes = new(new DeviceSpecificSettingsScope { ScopeType = DeviceSpecificScopeType.Gateway, ObjectKey = "200" });

        Field(DeviceSpecificSettingKeys.RuleLoggingOverride).SetOverride(changes, nameof(ProvisioningLoggingMode.LogTrack));
        Field(DeviceSpecificSettingKeys.RuleZoneFromOverride).SetOverride(changes, "dmz");
        Field(DeviceSpecificSettingKeys.SecurityProfiles).SetOverride(changes, "a,,b,");

        Dictionary<string, object> values = changes.Upserts.ToDictionary(u => u.Key.DatabaseKey, u => u.Value);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(values[DeviceSpecificSettingKeys.RuleLoggingOverride.DatabaseKey], Is.EqualTo(ProvisioningLoggingMode.LogTrack));
            Assert.That(values[DeviceSpecificSettingKeys.RuleZoneFromOverride.DatabaseKey], Is.EqualTo("dmz"));
            Assert.That(values[DeviceSpecificSettingKeys.SecurityProfiles.DatabaseKey], Is.EqualTo(new List<string> { "a", "b" }));
        }
    }

    [Test]
    public void SelectOptions_UseTheDataLayerEnumMemberNames()
    {
        DeviceSpecificSettingsScope scope = new() { ScopeType = DeviceSpecificScopeType.Gateway, ObjectKey = "200" };
        foreach (DeviceSpecificFieldDefinition field in DeviceSpecificSettingsData.Fields.Where(f => f.Kind == DeviceSpecificFieldKind.SingleSelect))
        {
            Assert.That(field.Options, Is.Not.Empty, field.Id);
            foreach (DeviceSpecificFieldOption option in field.Options)
            {
                DeviceSpecificSettingsScope fieldScope = field.Key.IsAllowedAt(scope.ScopeType)
                    ? scope
                    : new()
                    {
                        ScopeType = field.MinLevel,
                        ObjectKey = field.MinLevel == DeviceSpecificScopeType.Global ? DeviceSpecificSettingsData.GlobalObjectKey : "1"
                    };
                DeviceSpecificSettingsChangeSet changes = new(fieldScope);
                field.SetOverride(changes, option.Value);
                if (option.Value.Length == 0)
                {
                    // the empty option stands for undefined, which is not stored, so the level inherits
                    Assert.That(changes.Removals, Does.Contain(field.Key), field.Id);
                    continue;
                }
                Assert.That(changes.Upserts.Single().Value.ToString(), Is.EqualTo(option.Value), $"{field.Id}/{option.Value}");
            }
        }
    }

    [Test]
    public void PositioningAlgorithm_OffersCustomerOptionAtEveryScope()
    {
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.Fields.Single(item =>
            item.Key == DeviceSpecificSettingKeys.PositioningAlgorithm);

        Assert.Multiple(() =>
        {
            Assert.That(field.MinLevel, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(field.MaxLevel, Is.EqualTo(DeviceSpecificScopeType.Gateway));
            Assert.That(field.Options.Single(option => option.Value ==
                    nameof(ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)).TextKey,
                Is.EqualTo("dss_opt_cp_layer_guard_end_of_zone_pair_section"));
        });
    }

    [Test]
    public void LayerGuardSectionNameTemplate_IsTextAtEveryScopeWithCompiledDefault()
    {
        DeviceSpecificFieldDefinition field = Field(DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.Kind, Is.EqualTo(DeviceSpecificFieldKind.Text));
            Assert.That(field.MinLevel, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(field.MaxLevel, Is.EqualTo(DeviceSpecificScopeType.Gateway));
            Assert.That(field.Read(new GlobalDeviceSpecificSettings()),
                Is.EqualTo("[@@SOURCE_ZONE@@] -> [@@DESTINATION_ZONE@@]"));
            Assert.That(field.HelpTextKey, Is.EqualTo("H5199y"));
        }
    }

    [Test]
    public void LayerGuardZoneNameReplacements_UsesZoneSpecificEditorAtEveryScopeWithEmptyDefault()
    {
        DeviceSpecificFieldDefinition field = Field(
            DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.Kind, Is.EqualTo(DeviceSpecificFieldKind.CheckPointLayerGuardZoneNameReplacements));
            Assert.That(field.MinLevel, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(field.MaxLevel, Is.EqualTo(DeviceSpecificScopeType.Gateway));
            Assert.That(CheckPointLayerGuardZoneNameReplacementsEditorValue.ParseRows(
                field.Read(new GlobalDeviceSpecificSettings())), Is.Empty);
            Assert.That(field.HelpTextKey, Is.EqualTo("H5199ya"));
        }
    }

    [Test]
    public void LayerGuardZoneNameReplacementsEditorValue_RoundTripsRowsAndTrimsOnSave()
    {
        Dictionary<string, string> replacements = new()
        {
            ["DC-INTERN"] = "DCI",
            ["SERVICES"] = "SVE"
        };

        string editorValue = CheckPointLayerGuardZoneNameReplacementsEditorValue.Serialize(replacements);
        List<CheckPointLayerGuardZoneNameReplacementRow> rows =
            CheckPointLayerGuardZoneNameReplacementsEditorValue.ParseRows(editorValue);
        Dictionary<string, string> stored = CheckPointLayerGuardZoneNameReplacementsEditorValue.ToDictionary(
            "[{\"Key\":\" DC-INTERN \",\"Value\":\" DCI \"},{\"Key\":\" SERVICES \",\"Value\":\" SVE \"}]");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rows, Is.EqualTo(new List<CheckPointLayerGuardZoneNameReplacementRow>
            {
                new("DC-INTERN", "DCI"),
                new("SERVICES", "SVE")
            }));
            Assert.That(stored, Is.EquivalentTo(replacements));
            Assert.That(stored.ContainsKey("dc-intern"), Is.True);
        }
    }

    [Test]
    public void LayerGuardZoneNameReplacementsEditorValue_PreservesIncompleteRowsForEditing()
    {
        List<CheckPointLayerGuardZoneNameReplacementRow> rows =
            CheckPointLayerGuardZoneNameReplacementsEditorValue.ParseRows(
            "[{\"Key\":\"\",\"Value\":\"DCI\"},{\"Key\":\"SERVICES\",\"Value\":\"\"}]");

        Assert.That(rows, Is.EqualTo(new List<CheckPointLayerGuardZoneNameReplacementRow>
        {
            new("", "DCI"),
            new("SERVICES", "")
        }));
    }

    [TestCase("[{\"Key\":\"\",\"Value\":\"DCI\"}]")]
    [TestCase("[{\"Key\":\"DC-INTERN\",\"Value\":\"\"}]")]
    [TestCase("[{\"Key\":\"DC-INTERN\",\"Value\":\"DCI\"},{\"Key\":\"dc-intern\",\"Value\":\"duplicate\"}]")]
    public void LayerGuardZoneNameReplacementsEditorValue_RejectsInvalidRowsOnSave(string editorValue)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() =>
            CheckPointLayerGuardZoneNameReplacementsEditorValue.ToDictionary(editorValue))!;

        Assert.That(exception.ParamName,
            Is.EqualTo(DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements.DatabaseKey));
    }

    [Test]
    public void LayerGuardSectionNameTemplate_LabelAndHelpAreLocalizedAndListedOnHelpPage()
    {
        string texts = File.ReadAllText(LocateRepositoryFile(
            "roles", "database", "files", "sql", "idempotent", "fworch-texts.sql"));
        string help = File.ReadAllText(LocateRepositoryFile(
            "roles", "ui", "files", "FWO.UI", "Pages", "Help", "HelpSettingsDeviceSpecific.cshtml"));

        foreach (string key in kLayerGuardTextKeys)
        {
            Assert.That(texts, Does.Match($@"\('{key}',\s*'German'"), key);
            Assert.That(texts, Does.Match($@"\('{key}',\s*'English'"), key);
        }
        Assert.That(help, Does.Contain("GetText(\"H5199y\")"));
        Assert.That(help, Does.Contain("GetText(\"H5199ya\")"));
    }

    private static readonly List<string> kNewRuleModeOptions =
        ["", nameof(ProvisioningNewRuleImplementationMode.Automatic), nameof(ProvisioningNewRuleImplementationMode.Manual)];
    private static readonly List<string> kNewRuleModeTextKeys = ["dss_implementation_mode_for_new_rules", "dss_opt_as_for_rules", "H5200c"];

    [Test]
    public void NewRuleImplementationMode_OffersAsForRulesAutomaticAndManualAtEveryLevel()
    {
        DeviceSpecificFieldDefinition field = Field(DeviceSpecificSettingKeys.ImplementationModeForNewRules);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.Options.Select(option => option.Value), Is.EqualTo(kNewRuleModeOptions));
            Assert.That(field.MinLevel, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(field.MaxLevel, Is.EqualTo(DeviceSpecificScopeType.Gateway));
            Assert.That(field.HelpTextKey, Is.EqualTo("H5200c"));
        }
    }

    [TestCase(ProvisioningNewRuleImplementationMode.Undefined, "")]
    [TestCase(ProvisioningNewRuleImplementationMode.Automatic, nameof(ProvisioningNewRuleImplementationMode.Automatic))]
    [TestCase(ProvisioningNewRuleImplementationMode.Manual, nameof(ProvisioningNewRuleImplementationMode.Manual))]
    public void NewRuleImplementationMode_ReadShowsUndefinedAsTheEmptyOption(ProvisioningNewRuleImplementationMode stored, string expected)
    {
        GlobalDeviceSpecificSettings settings = new() { ImplementationModeForNewRules = stored };

        Assert.That(Field(DeviceSpecificSettingKeys.ImplementationModeForNewRules).Read(settings), Is.EqualTo(expected));
    }

    [Test]
    public void NewRuleImplementationMode_SetOverrideStoresManualRemovesEmptyAndRejectsOtherValues()
    {
        DeviceSpecificFieldDefinition field = Field(DeviceSpecificSettingKeys.ImplementationModeForNewRules);
        DeviceSpecificSettingsScope scope = new() { ScopeType = DeviceSpecificScopeType.DeviceType, ObjectKey = "9" };
        DeviceSpecificSettingsChangeSet stored = new(scope);
        DeviceSpecificSettingsChangeSet removed = new(scope);

        field.SetOverride(stored, nameof(ProvisioningNewRuleImplementationMode.Manual));
        field.SetOverride(removed, "");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stored.Upserts.Single().Value, Is.EqualTo(ProvisioningNewRuleImplementationMode.Manual));
            Assert.That(removed.Removals, Does.Contain(DeviceSpecificSettingKeys.ImplementationModeForNewRules));
            Assert.That(() => field.SetOverride(new DeviceSpecificSettingsChangeSet(scope), nameof(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem)),
                Throws.TypeOf<ArgumentException>());
        }
    }

    [Test]
    public void NewRuleImplementationMode_LabelOptionAndHelpAreLocalizedAndListedOnHelpPage()
    {
        string texts = File.ReadAllText(LocateRepositoryFile(
            "roles", "database", "files", "sql", "idempotent", "fworch-texts.sql"));
        string help = File.ReadAllText(LocateRepositoryFile(
            "roles", "ui", "files", "FWO.UI", "Pages", "Help", "HelpSettingsDeviceSpecific.cshtml"));

        foreach (string key in kNewRuleModeTextKeys)
        {
            Assert.That(texts, Does.Match($@"\('{key}',\s*'German'"), key);
            Assert.That(texts, Does.Match($@"\('{key}',\s*'English'"), key);
        }
        Assert.That(help, Does.Contain("GetText(\"H5200c\")"));
    }

    private static readonly List<string> kAutoCompletePlanningTextKeys = ["dss_auto_complete_planning", "H5200d", "U8006"];

    [Test]
    public void AutoCompletePlanning_IsAYesNoFieldAtEveryLevelWithDefaultNo()
    {
        DeviceSpecificFieldDefinition field = Field(DeviceSpecificSettingKeys.AutoCompletePlanning);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(field.Kind, Is.EqualTo(DeviceSpecificFieldKind.SingleSelect));
            Assert.That(field.MinLevel, Is.EqualTo(DeviceSpecificScopeType.Global));
            Assert.That(field.MaxLevel, Is.EqualTo(DeviceSpecificScopeType.Gateway));
            Assert.That(field.HelpTextKey, Is.EqualTo("H5200d"));
            Assert.That(field.Read(new GlobalDeviceSpecificSettings()), Is.EqualTo(bool.FalseString));
        }
    }

    [Test]
    public void AutoCompletePlanning_LabelHelpAndCommentAreLocalizedAndListedOnHelpPage()
    {
        string texts = File.ReadAllText(LocateRepositoryFile(
            "roles", "database", "files", "sql", "idempotent", "fworch-texts.sql"));
        string help = File.ReadAllText(LocateRepositoryFile(
            "roles", "ui", "files", "FWO.UI", "Pages", "Help", "HelpSettingsDeviceSpecific.cshtml"));

        foreach (string key in kAutoCompletePlanningTextKeys)
        {
            Assert.That(texts, Does.Match($@"\('{key}',\s*'German'"), key);
            Assert.That(texts, Does.Match($@"\('{key}',\s*'English'"), key);
        }
        Assert.That(help, Does.Contain("GetText(\"H5200d\")"));
    }

    [Test]
    public void ParseStringList_KeepsEmptyEntriesButNotForAnEmptyValue()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(DeviceSpecificSettingsData.ParseStringList(""), Is.Empty);
            Assert.That(DeviceSpecificSettingsData.ParseStringList("a, b"), Is.EqualTo(ExpectedParsedList));
            Assert.That(DeviceSpecificSettingsData.ParseStringList("a,"), Is.EqualTo(ExpectedParsedListWithEmpty));
        }
    }

    [Test]
    public void CreateDefaults_ReturnsTheDtoOfTheScopeType()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.Global), Is.TypeOf<GlobalDeviceSpecificSettings>());
            Assert.That(DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.DeviceType), Is.TypeOf<DeviceTypeDeviceSpecificSettings>());
            Assert.That(DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.Management), Is.TypeOf<ManagementDeviceSpecificSettings>());
            Assert.That(DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.Gateway), Is.TypeOf<GatewayDeviceSpecificSettings>());
            Assert.Throws<ArgumentOutOfRangeException>(() => DeviceSpecificSettingsData.CreateDefaults(DeviceSpecificScopeType.Undefined));
        }
    }

    /// <summary>
    /// A select field offers every value the serializer can store and nothing else, so any stored override has a
    /// matching option and every option can be saved. The Undefined placeholder is neither stored nor offered.
    /// </summary>
    [Test]
    public void SelectFields_OfferExactlyTheStorableEnumValues()
    {
        List<DeviceSpecificFieldDefinition> selectFields =
            [.. DeviceSpecificSettingsData.Fields.Where(f => f.Kind == DeviceSpecificFieldKind.SingleSelect)];

        Assert.That(selectFields, Is.Not.Empty);
        using (Assert.EnterMultipleScope())
        {
            foreach (DeviceSpecificFieldDefinition field in selectFields)
            {
                List<string> storable = field.Key.ValueType == typeof(bool) ? [.. kBoolOptionValues]
                    : [.. Enum.GetNames(field.Key.ValueType).Where(name => name != DeviceSpecificSettingValueSerializer.kUndefinedEnumName)];
                if (field.Key == DeviceSpecificSettingKeys.ServiceObjectCreation || field.Key == DeviceSpecificSettingKeys.AddressObjectCreation)
                {
                    storable.Remove(nameof(ProvisioningObjectCreationMode.Ignore));
                }
                Assert.That(field.Options.Select(o => o.Value).Where(value => value.Length > 0), Is.EquivalentTo(storable), field.Id);
            }
        }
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
