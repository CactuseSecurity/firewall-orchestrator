using System.Security.Claims;
using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Services;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers the role-dependent editability of the device specific settings page: admins can edit the fields,
/// auditors see the same values with every editor disabled.
/// </summary>
[TestFixture]
internal sealed class UiSettingsDeviceSpecificTest
{
    private const long kGlobalNodeId = 1;

    private const long kProxyNodeId = 6;
    private const string kProxyTypeName = "Skyhigh Web Gateway 12ff";

    private const string kFieldSearchSelector = "#dssFieldSearch";
    private static readonly string kDefaultOwnerId = DeviceSpecificSettingKeys.DefaultOwner.DatabaseKey;
    private static readonly string kDefaultOwnerSelector = $"#dss-field-{kDefaultOwnerId}";

    private static readonly string kLoggingSwitchSelector = $"#dss-override-{DeviceSpecificSettingKeys.RuleLoggingOverride.DatabaseKey}";
    private static readonly string kLoggingSelectSelector = $"#dss-field-{DeviceSpecificSettingKeys.RuleLoggingOverride.DatabaseKey} select";

    /// <summary>Admin can pick Tufin SecureChange as external ticket system, which is stored by its storage name.</summary>
    [Test]
    public async Task Admin_CanSelectExternalTicketSystem()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        string key = DeviceSpecificSettingKeys.RerouteToExternalTicketSystem.DatabaseKey;
        page.Find($"#dss-override-{key}").Change(true);
        Assert.That(page.FindAll($"#dss-field-{key} select option").Select(option => option.GetAttribute("value")),
            Does.Contain(nameof(ExternalTicketSystemKind.TufinSecureChange)));
        page.Find($"#dss-field-{key} select").Change(nameof(ExternalTicketSystemKind.TufinSecureChange));
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem)?.ToObject<string>(), Is.EqualTo("tufinSecureChange"));
    }

    /// <summary>Boolean settings are edited as yes/no and stored as JSON booleans.</summary>
    [Test]
    public async Task Admin_SavesBooleanSettingsAsJsonBooleans()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        string key = DeviceSpecificSettingKeys.AutoPlanImplementation.DatabaseKey;
        page.Find($"#dss-override-{key}").Change(true);
        page.Find($"#dss-field-{key} select").Change(bool.FalseString);
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementation)?.Type, Is.EqualTo(Newtonsoft.Json.Linq.JTokenType.Boolean));
        Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementation)?.ToObject<bool>(), Is.False);
    }

    [Test]
    public async Task Admin_CanSaveLayerGuardSectionTemplateAndSeeItAtGateway()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        string key = DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate.DatabaseKey;
        string fieldSelector = $"#dss-field-{key} input[type=text]";

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await page.Find(fieldSelector).ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "fixed @@SOURCE_ZONE@@ fixed" });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.That(api.ReadValue(kGlobalNodeId,
            DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate)?.ToObject<string>(),
            Is.EqualTo("fixed @@SOURCE_ZONE@@ fixed"));

        await TreeButton(page, "Check Point R8x").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => TreeButton(page, "cp-mgr"));
        await TreeButton(page, "cp-mgr").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => TreeButton(page, "cp-gw-a"));
        await TreeButton(page, "cp-gw-a").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => page.Find(fieldSelector));
    }

    [TestCase("")]
    [TestCase("@@SOURCE@@")]
    [TestCase("@@SOURCE_ZONE")]
    public async Task Admin_RejectsInvalidLayerGuardSectionTemplate(string invalidTemplate)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        List<(Exception? Exception, string Message, bool IsError)> displayedMessages = [];
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context,
            (exception, _, message, isError) => displayedMessages.Add((exception, message, isError)));
        string key = DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate.DatabaseKey;

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await page.Find($"#dss-field-{key} input[type=text]").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = invalidTemplate });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.That(displayedMessages, Has.Count.EqualTo(1));
        (Exception? exception, string message, bool isError) = displayedMessages.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.ReadValue(kGlobalNodeId,
                DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate), Is.Null);
            Assert.That(exception, Is.Null);
            Assert.That(message, Is.EqualTo("E5302"));
            Assert.That(isError, Is.True);
        }
    }

    [TestCase("Mars/Base", null, "E5308")]
    [TestCase(" Europe/Berlin ", "Europe/Berlin", null)]
    public async Task Admin_SavesOnlyAnIanaManagementTimeZone(string enteredZone, string? expectedStored, string? expectedMessage)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        List<(Exception? Exception, string Message, bool IsError)> displayedMessages = [];
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context,
            (exception, _, message, isError) => displayedMessages.Add((exception, message, isError)));
        string key = DeviceSpecificSettingKeys.ManagementTimeZone.DatabaseKey;

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await page.Find($"#dss-field-{key} input[type=text]").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = enteredZone });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.ManagementTimeZone),
                expectedStored == null ? Is.Null : Is.EqualTo(new Newtonsoft.Json.Linq.JValue(expectedStored)));
            Assert.That(displayedMessages.Select(message => message.Message),
                expectedMessage == null ? Is.Empty : Is.EqualTo(new[] { expectedMessage }));
        }
    }

    [Test]
    public async Task Admin_CanSaveLayerGuardZoneNameReplacementsAndSeeThemAtGateway()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        string key = DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements.DatabaseKey;
        List<(string Search, string Replacement)> mappings =
        [
            ("DC-INTERN", "DCI"),
            ("DC-EXTERN", "DCE"),
            ("DC-CLOUD", "DCC"),
            ("SERVICES", "SVE")
        ];

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        for (int index = 0; index < mappings.Count; index++)
        {
            await page.Find($"#dss-field-{key} .dss-string-map-add")
                .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.Find($"#dss-field-{key} .dss-string-map-key").GetAttribute("aria-label"),
                Is.EqualTo("dss_zone_name_substring"));
            Assert.That(page.Find($"#dss-field-{key} .dss-string-map-value").GetAttribute("aria-label"),
                Is.EqualTo("dss_zone_name_replacement"));
        }
        for (int index = 0; index < mappings.Count; index++)
        {
            await page.FindAll($"#dss-field-{key} .dss-string-map-key")[index]
                .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = mappings[index].Search });
            await page.FindAll($"#dss-field-{key} .dss-string-map-value")[index]
                .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = mappings[index].Replacement });
        }
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Dictionary<string, string>? stored = api.ReadValue(kGlobalNodeId,
            DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements)?.ToObject<Dictionary<string, string>>();
        Assert.That(stored, Is.EquivalentTo(mappings.ToDictionary(mapping => mapping.Search, mapping => mapping.Replacement)));

        await TreeButton(page, "Check Point R8x").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => TreeButton(page, "cp-mgr"));
        await TreeButton(page, "cp-mgr").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => TreeButton(page, "cp-gw-a"));
        await TreeButton(page, "cp-gw-a").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() =>
        {
            List<IElement> keys = [.. page.FindAll($"#dss-field-{key} .dss-string-map-key")];
            List<IElement> values = [.. page.FindAll($"#dss-field-{key} .dss-string-map-value")];
            Dictionary<string, string?> inheritedMappings = keys
                .Select((input, index) => (Search: input.GetAttribute("value"), Replacement: values[index].GetAttribute("value")))
                .ToDictionary(mapping => mapping.Search!, mapping => mapping.Replacement);
            Assert.That(inheritedMappings,
                Is.EquivalentTo(mappings.ToDictionary(mapping => mapping.Search, mapping => (string?)mapping.Replacement)));
        });
    }

    [TestCase("", "OTHER")]
    [TestCase("DC-INTERN", "dc-intern")]
    public async Task Admin_RejectsInvalidLayerGuardZoneNameReplacementRows(
        string firstSearch,
        string secondSearch)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        List<(Exception? Exception, string Message, bool IsError)> displayedMessages = [];
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context,
            (exception, _, message, isError) => displayedMessages.Add((exception, message, isError)));
        string key = DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements.DatabaseKey;

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await page.Find($"#dss-field-{key} .dss-string-map-add")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await page.Find($"#dss-field-{key} .dss-string-map-add")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await page.FindAll($"#dss-field-{key} .dss-string-map-key")[0]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = firstSearch });
        await page.FindAll($"#dss-field-{key} .dss-string-map-value")[0]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "DCI" });
        await page.FindAll($"#dss-field-{key} .dss-string-map-key")[1]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = secondSearch });
        await page.FindAll($"#dss-field-{key} .dss-string-map-value")[1]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "replacement" });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.ReadValue(kGlobalNodeId,
                DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements), Is.Null);
            Assert.That(displayedMessages.Select(message => message.Message), Is.EqualTo(["E5306"]));
            Assert.That(displayedMessages.Single().IsError, Is.True);
        }
    }

    [Test]
    public async Task Admin_CanDeleteLayerGuardZoneNameReplacementBeforeSaving()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        string key = DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements.DatabaseKey;

        await page.Find($"#dss-override-{key}").ChangeAsync(
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await page.Find($"#dss-field-{key} .dss-string-map-add")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await page.Find($"#dss-field-{key} .dss-string-map-add")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await page.FindAll($"#dss-field-{key} .dss-string-map-key")[0]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "REMOVE" });
        await page.FindAll($"#dss-field-{key} .dss-string-map-value")[0]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "R" });
        await page.FindAll($"#dss-field-{key} .dss-string-map-key")[1]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "KEEP" });
        await page.FindAll($"#dss-field-{key} .dss-string-map-value")[1]
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "K" });
        await page.FindAll($"#dss-field-{key} .dss-string-map-delete")[0]
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Dictionary<string, string>? stored = api.ReadValue(kGlobalNodeId,
            DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements)?.ToObject<Dictionary<string, string>>();
        Assert.That(stored, Is.EquivalentTo(new Dictionary<string, string> { ["KEEP"] = "K" }));
    }

    /// <summary>Install-on targets are restricted to the two contract values.</summary>
    [Test]
    public async Task InstallOn_UsesABoundedSelector()
    {
        await using BunitContext context = CreateContext(Roles.Admin);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        Assert.That(page.FindAll("#dss-field-installOn select option"), Has.Count.EqualTo(2));
        Assert.That(page.FindAll("#dss-field-installOn input[type=text]"), Is.Empty);
    }

    [Test]
    public async Task Auditor_SeesTheStoredValuesWithAllEditorsDisabled()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);

        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        List<IElement> editors = [.. page.FindAll("form input, form select, form textarea, form button")];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.Find(kLoggingSwitchSelector).HasAttribute("checked"), Is.True);
            Assert.That(page.Find(kLoggingSelectSelector).GetAttribute("value"), Is.EqualTo(nameof(ProvisioningLoggingMode.LogTrack)));
            Assert.That(editors, Is.Not.Empty);
            Assert.That(editors.Where(editor => !editor.HasAttribute("disabled")).Select(editor => editor.Id ?? editor.TagName),
                Is.Empty);
        }
    }

    [Test]
    public async Task Admin_CanEditOverridesAndSwitchFields()
    {
        await using BunitContext context = CreateContext(Roles.Admin);

        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.Find(kLoggingSwitchSelector).HasAttribute("disabled"), Is.False);
            Assert.That(page.Find(kLoggingSelectSelector).HasAttribute("disabled"), Is.False);
        }
    }

    /// <summary>The default owner is selected by name and external app ID at a generic device type and stored as its ID.</summary>
    [Test]
    public async Task Admin_SelectsAndClearsTheDefaultOwnerOfAGenericDeviceType()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApiWithProxy();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        await OpenProxyDeviceType(page);

        await page.Find($"#dss-override-{kDefaultOwnerId}").ChangeAsync(new ChangeEventArgs { Value = true });
        await SelectDefaultOwner(page, "Proxy Team (APP-7)");
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        int? storedOwner = api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner)?.ToObject<int>();
        string? shownOwner = page.Find($"{kDefaultOwnerSelector} input[type=text]").GetAttribute("value");

        await SelectDefaultOwner(page, "Proxy Team (APP-7)"); // selecting the selected owner again clears it
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(storedOwner, Is.EqualTo(7));
            Assert.That(shownOwner, Is.EqualTo("Proxy Team (APP-7)"));
            Assert.That(api.ReadValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner), Is.Null);
        }
    }

    /// <summary>A read-only page shows the owner as disabled text; an inactive one is marked, as the importer does not use it.</summary>
    [TestCase(7, "Proxy Team (APP-7)", false)]
    [TestCase(9, "Old Team", true)]
    [TestCase(null, null, false)]
    public async Task Auditor_SeesTheDefaultOwnerAsText(int? storedOwner, string? expectedName, bool isInactive)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApiWithProxy();
        if (storedOwner is not null)
        {
            api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, storedOwner);
        }
        await using BunitContext context = CreateContext(Roles.Auditor, api);
        UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await OpenProxyDeviceType(page);

        IElement ownerText = page.Find($"{kDefaultOwnerSelector} input[type=text]");
        string expectedText = (expectedName ?? userConfig.GetText("undefined")) + (isInactive ? $" ({userConfig.GetText("inactive")})" : "");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ownerText.GetAttribute("value"), Is.EqualTo(expectedText));
            Assert.That(ownerText.HasAttribute("disabled"), Is.True);
        }
    }

    /// <summary>Without the right to read the owners the page still works and shows the stored ID.</summary>
    [Test]
    public async Task DefaultOwner_IsShownByIdIfTheOwnersAreNotReadable()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApiWithProxy();
        api.SetValue(kProxyNodeId, DeviceSpecificSettingKeys.DefaultOwner, (int?)7);
        api.FailingQuery = OwnerQueries.getOwnerReferences;
        await using BunitContext context = CreateContext(Roles.Auditor, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await OpenProxyDeviceType(page);

        Assert.That(page.Find($"{kDefaultOwnerSelector} input[type=text]").GetAttribute("value"), Is.EqualTo("7"));
    }

    /// <summary>Owners are only read if there is a generic device type whose default owner can be set.</summary>
    [TestCase(true, 1)]
    [TestCase(false, 0)]
    public async Task Owners_AreOnlyLoadedWhileTheModuleIsAvailable(bool isModuleAvailable, int expectedQueries)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApiWithProxy();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        context.Services.GetRequiredService<UserConfig>().AvailableModules =
            System.Text.Json.JsonSerializer.Serialize(new List<Module> { isModuleAvailable ? Module.GenericRecertification : Module.Report });
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await TreeButton(page, kProxyTypeName).ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.Calls.Count(call => call.Query == OwnerQueries.getOwnerReferences), Is.EqualTo(expectedQueries));
            Assert.That(page.FindAll(kDefaultOwnerSelector), Has.Count.EqualTo(expectedQueries));
        }
    }

    [Test]
    public async Task Admin_CanClearDormantOverrideAfterVendorMove()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        api.AddNode(2, DeviceSpecificScopeType.DeviceType, "9", kGlobalNodeId, "Check Point R8x");
        api.AddNode(5, DeviceSpecificScopeType.DeviceType, "11", kGlobalNodeId, "FortiADOM 5ff");
        api.AddNode(3, DeviceSpecificScopeType.Management, "100", 5, "cp-mgr");
        api.SetValue(3, DeviceSpecificSettingKeys.RuleZoneFromOverride, "internal");
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await TreeButton(page, "Check Point R8x").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => TreeButton(page, "cp-mgr"));
        await TreeButton(page, "cp-mgr").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => page.Find(".dss-clear-dormant"));

        IElement dormantValue = page.Find($"#dss-field-{DeviceSpecificSettingKeys.RuleZoneFromOverride.DatabaseKey} input[type=text]");
        IElement clearButton = page.Find(".dss-clear-dormant");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(dormantValue.GetAttribute("value"), Is.EqualTo("internal"));
            Assert.That(dormantValue.HasAttribute("disabled"), Is.True);
            Assert.That(clearButton.HasAttribute("disabled"), Is.False);
        }

        await clearButton.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.ReadValue(3, DeviceSpecificSettingKeys.RuleZoneFromOverride), Is.Null);
            Assert.That(page.FindAll(".dss-clear-dormant"), Is.Empty);
        }
    }

    [Test]
    public async Task Saving_DisablesTheEditorAndTreeAndIgnoresQueuedEdits()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        await page.Find(kLoggingSelectSelector).ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs
        {
            Value = nameof(ProvisioningLoggingMode.None)
        });

        TaskCompletionSource<bool> saveQueryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> continueSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int queryCount = 0;
        api.BeforeQueryAsync = async _ =>
        {
            if (Interlocked.Increment(ref queryCount) == 1)
            {
                saveQueryStarted.TrySetResult(true);
                await continueSave.Task;
            }
        };

        Task saveTask = Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        try
        {
            await saveQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            page.WaitForAssertion(() =>
            {
                Assert.That(page.FindAll("form input, form select, form textarea, form button")
                    .All(control => control.HasAttribute("disabled")), Is.True);
                Assert.That(page.FindAll(".col-sm-3 button").All(button => button.HasAttribute("disabled")), Is.True);
                Assert.That(Button(page, "Save").HasAttribute("disabled"), Is.True);
                Assert.That(Button(page, "Cancel").HasAttribute("disabled"), Is.True);
            });

            await page.Find(kLoggingSelectSelector).ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs
            {
                Value = nameof(ProvisioningLoggingMode.Log)
            });
            await page.Find(kLoggingSwitchSelector).ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });
            await page.Find(".col-sm-3 button.btn-primary")
                .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        }
        finally
        {
            continueSave.TrySetResult(true);
        }
        await saveTask;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.RuleLoggingOverride)?.ToString(),
                Is.EqualTo("none"));
            Assert.That(page.Find(kLoggingSwitchSelector).HasAttribute("checked"), Is.True);
            Assert.That(page.Find(kLoggingSelectSelector).GetAttribute("value"),
                Is.EqualTo(nameof(ProvisioningLoggingMode.None)));
        }
    }

    [Test]
    public async Task Auditor_TogglingASwitchLeavesTheFormUnchanged()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await page.Find(kLoggingSwitchSelector).ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.Find(kLoggingSwitchSelector).HasAttribute("checked"), Is.True);
            Assert.That(page.FindAll(".alert-warning"), Is.Empty);
        }
    }

    /// <summary>
    /// An empty firewall write value stands for the shipped default: it is shown as placeholder, "Edit default" takes it over
    /// for editing, "Reset to default" empties the value again, and the empty value is what gets stored.
    /// </summary>
    [Test]
    public async Task Admin_KeepsFirewallWriteDefaultsEmptyUntilCopied()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        api.AddNode(2, DeviceSpecificScopeType.DeviceType, "9", kGlobalNodeId, "Check Point R8x");
        api.SetValue(2, FirewallWriteSettingKeys.Endpoints[FirewallWriteOperation.HostCreate], "POST custom-host");
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        await TreeButton(page, "Check Point R8x").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        string field = $"#dss-field-{FirewallWriteSettingKeys.Endpoints[FirewallWriteOperation.HostCreate].DatabaseKey}";
        page.WaitForAssertion(() => page.Find($"{field} .dss-endpoint-path"));
        IElement Path() => page.Find($"{field} .dss-endpoint-path");
        IElement Method() => page.Find($"{field} .dss-endpoint-method");
        IElement ResetButton() => page.Find($"{field} .dss-reset-default");
        IElement EditButton() => page.Find($"{field} .dss-edit-default");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Method().GetAttribute("value"), Is.EqualTo("POST"));
            Assert.That(Path().GetAttribute("value"), Is.EqualTo("custom-host"));
            Assert.That(Path().GetAttribute("placeholder"), Is.EqualTo("add-host"));
            Assert.That(EditButton().HasAttribute("disabled"), Is.True);
        }

        await ResetButton().ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Method().GetAttribute("value"), Is.Empty);
            Assert.That(Method().QuerySelector("option[value='']")?.TextContent, Is.EqualTo("POST"));
            Assert.That(Path().GetAttribute("value"), Is.Empty);
            Assert.That(ResetButton().HasAttribute("disabled"), Is.True);
            Assert.That(EditButton().HasAttribute("disabled"), Is.False);
        }

        await EditButton().ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Method().GetAttribute("value"), Is.EqualTo("POST"));
            Assert.That(Path().GetAttribute("value"), Is.EqualTo("add-host"));
        }

        await Method().ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "PUT" });
        Assert.That(Path().GetAttribute("value"), Is.EqualTo("add-host"));

        await ResetButton().ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.That(api.ReadValue(2, FirewallWriteSettingKeys.Endpoints[FirewallWriteOperation.HostCreate])?.ToObject<string>(), Is.Empty);
    }

    /// <summary>
    /// SecureChange templates are offered at Global with the shipped template as placeholder; an override is stored as text,
    /// and a part without shipped template has no placeholder.
    /// </summary>
    [Test]
    public async Task Admin_EditsSecureChangeTemplatesAtGlobal()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        DeviceSpecificSettingKey<string> ticketKey = SecureChangeTemplateSettingKeys.Keys[(FWO.Data.SCTaskType.AccessRequest, SecureChangeTemplatePart.Ticket)];
        DeviceSpecificSettingKey<string> ipKey = SecureChangeTemplateSettingKeys.Keys[(FWO.Data.SCTaskType.AccessRequest, SecureChangeTemplatePart.Ip)];
        IElement Ticket() => page.Find($"#dss-field-{ticketKey.DatabaseKey} textarea");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Ticket().GetAttribute("placeholder"),
                Is.EqualTo(FWO.ExternalSystems.Tufin.SecureChange.SCTemplateDefaults.Get(FWO.Data.SCTaskType.AccessRequest, SecureChangeTemplatePart.Ticket)));
            Assert.That(Ticket().HasAttribute("disabled"), Is.True);
            Assert.That(page.Find($"#dss-field-{ipKey.DatabaseKey} textarea").HasAttribute("placeholder"), Is.False);
        }

        await page.Find($"#dss-override-{ticketKey.DatabaseKey}").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        await Ticket().ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "{\"ticket\":@@TASKS@@}" });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.That(api.ReadValue(kGlobalNodeId, ticketKey)?.ToObject<string>(), Is.EqualTo("{\"ticket\":@@TASKS@@}"));
    }

    /// <summary>Typing a field label shows only the matching field, with its section opened; the tree stays unfiltered.</summary>
    [Test]
    public async Task FieldSearch_ShowsTheMatchingFieldAndOpensItsSection()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        List<string> treeButtons = TreeButtonTexts(page);
        string scUrlField = $"dss-field-{DeviceSpecificSettingKeys.ScUrl.DatabaseKey}";
        Assert.That(page.Find($"#{scUrlField}").Closest("details")?.HasAttribute("open"), Is.False, "the section starts closed");

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "DSS_SC_URL" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(FieldIds(page), Is.EqualTo(new[] { scUrlField }));
            Assert.That(page.Find($"#{scUrlField}").Closest("details")?.HasAttribute("open"), Is.True);
            Assert.That(FieldSearchStatus(page), Is.Empty);
            Assert.That(TreeButtonTexts(page), Is.EqualTo(treeButtons), "the search does not filter the tree");
        }
    }

    /// <summary>A matching section title keeps all fields of the section.</summary>
    [Test]
    public async Task FieldSearch_MatchingSectionTitleKeepsAllItsFields()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        List<string> sectionFields = [.. page.FindAll("details")
            .Single(details => details.QuerySelector("summary")?.TextContent.Trim() == "dss_sc_template_section")
            .QuerySelectorAll(".device-specific-field").Select(field => field.Id ?? "")];

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "dss_sc_template_section" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sectionFields, Is.Not.Empty);
            Assert.That(FieldIds(page), Is.EqualTo(sectionFields));
        }
    }

    /// <summary>A term without match shows the no-results hint instead of fields; clearing the term restores the page.</summary>
    [Test]
    public async Task FieldSearch_WithoutMatch_ShowsHintAndClearingRestoresTheFields()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        List<string> unfiltered = FieldIds(page);
        int openSections = page.FindAll("details[open]").Count;
        string noResults = context.Services.GetRequiredService<UserConfig>().GetText("no_search_results");

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "no-such-setting" });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(FieldIds(page), Is.Empty);
            Assert.That(page.FindAll("details"), Is.Empty);
            Assert.That(FieldSearchStatus(page), Is.EqualTo(noResults));
        }

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = " " });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(FieldIds(page), Is.EqualTo(unfiltered));
            Assert.That(page.FindAll("details[open]"), Has.Count.EqualTo(openSections));
            Assert.That(FieldSearchStatus(page), Is.Empty);
        }
    }

    /// <summary>Filtering only changes what is shown: unsaved edits of hidden fields stay and can be saved.</summary>
    [Test]
    public async Task FieldSearch_KeepsUnsavedChangesOfHiddenFields()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        await page.Find(kLoggingSelectSelector).ChangeAsync(new ChangeEventArgs
        {
            Value = nameof(ProvisioningLoggingMode.None)
        });

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "dss_sc_url" });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.FindAll(kLoggingSelectSelector), Is.Empty);
            Assert.That(Button(page, "Save").HasAttribute("disabled"), Is.False);
        }

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "" });
        Assert.That(page.Find(kLoggingSelectSelector).GetAttribute("value"), Is.EqualTo(nameof(ProvisioningLoggingMode.None)));

        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "dss_sc_url" });
        await Button(page, "Save").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.That(api.ReadValue(kGlobalNodeId, DeviceSpecificSettingKeys.RuleLoggingOverride)?.ToObject<string>(), Is.EqualTo("none"));
    }

    /// <summary>The search term stays when another level is selected and filters that level's fields.</summary>
    [Test]
    public async Task FieldSearch_KeepsTheTermWhenAnotherLevelIsSelected()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        await page.Find(kFieldSearchSelector).InputAsync(new ChangeEventArgs { Value = "dss_logging" });

        await TreeButton(page, "Check Point R8x").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => Assert.That(page.FindAll(".col-sm-3 button.btn-primary").Single().TextContent.Trim(),
            Is.EqualTo("Check Point R8x")));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.Find(kFieldSearchSelector).GetAttribute("value"), Is.EqualTo("dss_logging"));
            Assert.That(FieldIds(page), Does.Contain($"dss-field-{DeviceSpecificSettingKeys.RuleLoggingOverride.DatabaseKey}"));
            Assert.That(FieldIds(page).All(id => id.StartsWith("dss-field-", StringComparison.Ordinal)), Is.True);
            Assert.That(FieldIds(page), Has.Count.LessThan(DeviceSpecificSettingsData.Fields.Count));
        }
    }

    /// <summary>The sticky field search is placed below the navigation bar, whose height is reported at runtime.</summary>
    [Test]
    public async Task FieldSearch_StaysBelowTheNavigationBar()
    {
        await using BunitContext context = CreateContext(Roles.Auditor);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);
        const int kNavbarHeight = 72;

        await page.InvokeAsync(() => context.Services.GetRequiredService<DomEventService>().InvokeNavbarHeightChanged(kNavbarHeight));

        page.WaitForAssertion(() => Assert.That(page.Find(".dss-field-search").GetAttribute("style"), Does.Contain($"top: {kNavbarHeight}px")));
    }

    /// <summary>Save and cancel sit in the sticky bar next to the search field, so they stay reachable while scrolling.</summary>
    [Test]
    public async Task SaveAndCancel_AreInTheStickySearchBar()
    {
        await using BunitContext context = CreateContext(Roles.Admin);
        IRenderedComponent<CascadingAuthenticationState> page = RenderPage(context);

        await page.Find(kLoggingSelectSelector).ChangeAsync(new ChangeEventArgs { Value = nameof(ProvisioningLoggingMode.None) });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Button(page, "Save").Closest(".dss-field-search"), Is.Not.Null);
            Assert.That(Button(page, "Cancel").Closest(".dss-field-search"), Is.Not.Null);
            Assert.That(page.FindAll(".dss-field-search button.btn-primary"), Has.Count.EqualTo(1), "only one save button");
            Assert.That(Button(page, "Save").HasAttribute("disabled"), Is.False);
        }

        await Button(page, "Cancel").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.That(Button(page, "Save").HasAttribute("disabled"), Is.True);
    }

    private static List<string> FieldIds(IRenderedComponent<CascadingAuthenticationState> page) =>
        [.. page.FindAll(".device-specific-field").Select(field => field.Id ?? "")];

    private static string FieldSearchStatus(IRenderedComponent<CascadingAuthenticationState> page) =>
        page.Find(".dss-field-search [role=status]").TextContent.Trim();

    private static List<string> TreeButtonTexts(IRenderedComponent<CascadingAuthenticationState> page) =>
        [.. page.FindAll(".col-sm-3 button").Select(button => button.TextContent.Trim())];

    private static IRenderedComponent<CascadingAuthenticationState> RenderPage(
        BunitContext context,
        Action<Exception?, string, string, bool>? displayMessageInUi = null)
    {
        IRenderedComponent<CascadingAuthenticationState> page = context.Render<CascadingAuthenticationState>(parameters => parameters
            .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                .Add(component => component.Value, displayMessageInUi ?? DefaultInit.DoNothing)
                .AddChildContent<SettingsDeviceSpecific>(_ => { })));
        page.WaitForAssertion(() => page.Find(kLoggingSwitchSelector));
        return page;
    }

    private static IElement Button(IRenderedComponent<CascadingAuthenticationState> page, string text) =>
        page.FindAll("button").Single(button => button.TextContent.Trim() == text ||
            button.QuerySelectorAll("[title]").Any(element => element.GetAttribute("title") == text));

    private static IElement TreeButton(IRenderedComponent<CascadingAuthenticationState> page, string text) =>
        page.FindAll(".col-sm-3 button").Single(button => button.TextContent.Trim() == text);

    private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = new();
        api.Managements.AddRange(DeviceSpecificSettingsDataTest.SampleManagements());
        api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, "global", displayName: "Global");
        api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.RuleLoggingOverride, ProvisioningLoggingMode.LogTrack);
        return api;
    }

    /// <summary>The sample installation with an additional proxy, whose device type level is stored, and three owners.</summary>
    private static InMemoryDeviceSpecificSettingsApiConnection CreateApiWithProxy()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
        api.Managements.Add(new Management
        {
            Id = 300,
            Name = "proxy",
            DeviceType = new DeviceType { Id = 1001, Name = "Skyhigh Web Gateway", Version = "12ff", Manufacturer = "Skyhigh" }
        });
        api.AddNode(kProxyNodeId, DeviceSpecificScopeType.DeviceType, "1001", kGlobalNodeId, kProxyTypeName);
        api.Owners.Add(new FwoOwner { Id = 7, Name = "Proxy Team", ExtAppId = "APP-7" });
        api.Owners.Add(new FwoOwner { Id = 8, Name = "Web Team" });
        api.Owners.Add(new FwoOwner { Id = 9, Name = "Old Team", Active = false });
        return api;
    }

    private static async Task OpenProxyDeviceType(IRenderedComponent<CascadingAuthenticationState> page)
    {
        await TreeButton(page, kProxyTypeName).ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        page.WaitForAssertion(() => page.Find(kDefaultOwnerSelector));
    }

    /// <summary>Opens the owner dropdown and clicks the entry with the given text.</summary>
    private static async Task SelectDefaultOwner(IRenderedComponent<CascadingAuthenticationState> page, string ownerText)
    {
        await page.Find($"{kDefaultOwnerSelector} input[type=text]").FocusAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs());
        IElement entry = page.FindAll($"{kDefaultOwnerSelector} .dropdown-item").Single(button => button.TextContent.Trim() == ownerText);
        await entry.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
    }

    private static BunitContext CreateContext(string role, InMemoryDeviceSpecificSettingsApiConnection? api = null)
    {
        api ??= CreateApi();

        SimulatedUserConfig userConfig = new();
        userConfig.User.Roles = [role];

        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddAuthorizationCore();
        context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
        context.Services.AddSingleton<AuthenticationStateProvider>(new RoleAuthStateProvider(role));
        context.Services.AddSingleton<FWO.Api.Client.ApiConnection>(api);
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
        context.Services.AddScoped(_ => new DomEventService());
        return context;
    }

    private sealed class RoleAuthStateProvider(string role) : AuthenticationStateProvider
    {
        private readonly List<Claim> claims = [new Claim(ClaimTypes.Role, role)];

        private AuthenticationState authenticationState => new(new ClaimsPrincipal(new ClaimsIdentity(
            claims, authenticationType: "Test", nameType: ClaimTypes.Name, roleType: ClaimTypes.Role)));

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(authenticationState);
    }
}
