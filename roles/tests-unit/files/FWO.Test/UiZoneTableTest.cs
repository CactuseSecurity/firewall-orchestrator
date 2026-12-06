using System.Reflection;
using Bunit;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services;
using FWO.Ui.Pages.Compliance;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NetTools;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class UiZoneTableTest
{
    [Test]
    public void EditableTableShowsTopLevelZoneAndInvokesActions()
    {
        NetworkZone zone = new()
        {
            Id = 7,
            Name = "Internal",
            Description = "Trusted network",
            IPRanges = [IPAddressRange.Parse("192.0.2.0/24")]
        };
        NetworkZone child = new() { Id = 8, Name = "Child", Superzone = zone };
        NetworkZoneService service = new();
        NetworkZone? edited = null;
        NetworkZone? deleted = null;
        service.OnEditZone += value => edited = value;
        service.OnDeleteZone += value => deleted = value;
        using BunitContext context = CreateContext(service);

        IRenderedComponent<ZoneTable> page = context.Render<ZoneTable>(parameters => parameters
            .Add(p => p.NetworkZones, [zone, child]));

        Assert.That(page.Markup, Does.Contain("Internal"));
        Assert.That(page.Markup, Does.Not.Contain("Child"));
        page.Find("button.btn-warning").Click();
        page.Find("button.btn-danger").Click();
        Assert.Multiple(() =>
        {
            Assert.That(edited, Is.SameAs(zone));
            Assert.That(deleted, Is.SameAs(zone));
        });
    }

    [Test]
    public void ReadonlyNestedTableExcludesActionsAndAllowsSubzones()
    {
        NetworkZone parent = new() { Id = 7, Name = "Parent" };
        NetworkZone child = new() { Id = 8, Name = "Child", Superzone = parent };
        parent.Subzones = [child];
        SimulatedUserConfig config = new() { MatrixAllowNestedZones = true };
        using BunitContext context = CreateContext(new NetworkZoneService(), config);

        IRenderedComponent<ZoneTable> page = context.Render<ZoneTable>(parameters => parameters
            .Add(p => p.NetworkZones, [parent, child])
            .Add(p => p.ReadonlyMode, true));
        page.Find("tbody tr td:first-child a").Click();

        MethodInfo subzonesPossible = typeof(ZoneTable).GetMethod("SubzonesPossible", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Multiple(() =>
        {
            Assert.That(subzonesPossible.Invoke(page.Instance, null), Is.True);
            Assert.That(page.FindAll("button.btn-warning, button.btn-danger"), Is.Empty);
            Assert.That(page.Markup, Does.Contain("Parent"));
            Assert.That(page.Markup, Does.Contain("Child"));
        });
    }

    [Test]
    public void EmptyNestedZoneShowsNoSubzonesWhenExpanded()
    {
        NetworkZone parent = new() { Id = 7, Name = "Parent" };
        SimulatedUserConfig config = new() { MatrixAllowNestedZones = true };
        using BunitContext context = CreateContext(new NetworkZoneService(), config);
        IRenderedComponent<ZoneTable> page = context.Render<ZoneTable>(parameters => parameters
            .Add(p => p.NetworkZones, [parent]));

        page.Find("tbody tr td:first-child a").Click();

        Assert.That(page.Markup, Does.Contain("subzones"));
        Assert.That(page.Markup, Does.Contain("None"));
    }

    private static BunitContext CreateContext(NetworkZoneService service, UserConfig? config = null)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLocalization();
        context.Services.AddSingleton<UserConfig>(config ?? new SimulatedUserConfig());
        context.Services.AddSingleton(service);
        context.Services.AddScoped<DomEventService>();
        return context;
    }
}
