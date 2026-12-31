using Bunit;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiImportDetailsTest
    {
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public async Task ImportDetailsHandlesMissingEmptyAndPopulatedHistory(int historyCase)
        {
            await using BunitContext context = CreateContext();
            ImportStatus status = CreateStatus(historyCase);
            IRenderedComponent<ImportDetails> component = context.Render<ImportDetails>(parameters => parameters
                .Add(p => p.ImportStatus, status)
                .Add(p => p.DetailsMode, true)
                .Add(p => p.DetailsModeChanged, EventCallback.Factory.Create<bool>(this, _ => { })));

            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll("form"), Has.Count.EqualTo(1));
                Assert.That(component.Markup, Does.Contain("Management Alpha"));
                Assert.That(component.Markup, Does.Contain("7"));
            });
            if (historyCase >= 2)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(component.Markup, Does.Contain("101"));
                    Assert.That(component.Markup, Does.Contain("first-error"));
                    Assert.That(component.Markup, Does.Contain("303"));
                    Assert.That(component.Markup, Does.Contain("latest-error"));
                });
            }
        }

        [TestCase(false, "<div class=\"col-sm-2\">3</div>")]
        [TestCase(true, "<div class=\"col-sm-2\">3+</div>")]
        public async Task ErrorCountShowsWhenMoreFailuresMayExist(bool capped, string expectedCell)
        {
            await using BunitContext context = CreateContext();
            ImportStatus status = CreateStatus(0);
            status.ErrorCountCapped = capped;
            IRenderedComponent<ImportDetails> component = context.Render<ImportDetails>(parameters => parameters
                .Add(p => p.ImportStatus, status)
                .Add(p => p.DetailsMode, true)
                .Add(p => p.DetailsModeChanged, EventCallback.Factory.Create<bool>(this, _ => { })));

            Assert.That(component.Markup, Does.Contain(expectedCell));
        }

        [Test]
        public async Task ImportTimesAreShownInTheZoneAndFormatOfTheUser()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig
            {
                InstallationTimeZone = "Europe/Berlin",
                UserTimeZone = "America/New_York",
                DateTimeFormat = "mdy"
            });
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            DateTime start = new(2026, 12, 14, 16, 17, 4, DateTimeKind.Utc);
            DateTime stop = new(2026, 12, 14, 16, 18, 30, DateTimeKind.Utc);
            ImportStatus status = CreateStatus(0);
            status.FirstImport = [new ImportControl { ControlId = 101, StartTime = start, StopTime = stop }];
            status.LastSuccessfulImport = [new ImportControl { ControlId = 202, StartTime = start, StopTime = stop }];
            status.LastImport = [new ImportControl { ControlId = 303, StartTime = start, StopTime = stop }];

            IRenderedComponent<ImportDetails> component = context.Render<ImportDetails>(parameters => parameters
                .Add(p => p.ImportStatus, status)
                .Add(p => p.DetailsMode, true));

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("12/14/2026 11:17:04 AM -05:00"));
                Assert.That(component.Markup, Does.Contain("12/14/2026 11:18:30 AM -05:00"));
                Assert.That(component.Markup, Does.Not.Contain("4:17:04 PM"));
            });
        }

        [Test]
        public async Task CloseButtonReportsVisibleModeAndHidesDialog()
        {
            await using BunitContext context = CreateContext();
            List<bool> closingStates = [];
            IRenderedComponent<ImportDetails> component = context.Render<ImportDetails>(parameters => parameters
                .Add(p => p.ImportStatus, CreateStatus(0))
                .Add(p => p.DetailsMode, false)
                .Add(p => p.Closing, EventCallback.Factory.Create<bool>(this, closingStates.Add)));

            Assert.That(component.FindAll(".modal-open"), Is.Empty);
            component.Render(parameters => parameters.Add(p => p.DetailsMode, true));
            component.Find("button.btn-secondary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(closingStates, Is.EqualTo((List<bool>)[true]));
                Assert.That(component.Instance.DetailsMode, Is.False);
                Assert.That(component.FindAll(".modal-open"), Is.Empty);
            });
        }

        [Test]
        public async Task PopupCloseUsesTheSameClosingCallback()
        {
            await using BunitContext context = CreateContext();
            List<bool> closingStates = [];
            IRenderedComponent<ImportDetails> component = context.Render<ImportDetails>(parameters => parameters
                .Add(p => p.ImportStatus, CreateStatus(0))
                .Add(p => p.DetailsMode, true)
                .Add(p => p.Closing, EventCallback.Factory.Create<bool>(this, closingStates.Add)));

            component.Find("button.popup-close").Click();

            Assert.That(closingStates, Is.EqualTo((List<bool>)[true]));
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            return context;
        }

        private static ImportStatus CreateStatus(int historyCase)
        {
            ImportStatus status = new()
            {
                MgmId = 7,
                MgmName = "Management Alpha",
                ImportDisabled = historyCase == 1,
                ErrorCount = 3
            };
            if (historyCase == 1)
            {
                status.FirstImport = [];
                status.LastSuccessfulImport = [];
                status.LastImport = [];
            }
            else if (historyCase >= 2)
            {
                DateTime? start = historyCase == 2 ? new DateTime(2026, 1, 1, 10, 0, 0) : null;
                DateTime? stop = historyCase == 2 ? new DateTime(2026, 1, 1, 10, 1, 30) : null;
                status.FirstImport = [new ImportControl { ControlId = 101, StartTime = start, StopTime = stop, SuccessfulImport = true, ImportErrors = "first-error" }];
                status.LastSuccessfulImport = [new ImportControl { ControlId = 202, StartTime = start, StopTime = stop }];
                status.LastImport = [new ImportControl { ControlId = 303, StartTime = start, StopTime = stop, ImportErrors = "latest-error" }];
            }
            return status;
        }
    }
}
