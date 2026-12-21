using Bunit;
using Bunit.TestDoubles;
using FWO.Ui.Pages.Compliance;
using NUnit.Framework;
using Microsoft.Extensions.DependencyInjection;
using FWO.Config.Api;
using FWO.Services;
using FWO.Data;
using AngleSharp.Dom;

namespace FWO.Test
{
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiZoneMatrixTest : BunitContext
    {
        private UserConfig _userConfig = new();
        private NetworkZoneService _networkZoneService = new();
        private List<(NetworkZone, NetworkZone)> _addCommunication = [];
        private List<(NetworkZone, NetworkZone)> _deleteCommunication = [];

        private const string kUndefinedInternalZoneName = "Auto-calculated Undefined-internal Zone";
        private const string kInternetZoneName = "Auto-calculated Internet Zone";

        Task<IRenderedComponent<ZonesMatrix>> RenderZoneMatrix(bool editMode = true, bool sortById = true,
            bool zonesAtTheEnd = true, bool withInternetZone = true, bool withRegularZones = true)
        {
            // Set up user config.

            SimulatedGlobalConfig globalConfig = new();
            globalConfig.SortMatrixByID = sortById;
            globalConfig.AutoCalculatedZonesAtTheEnd = zonesAtTheEnd;
            _userConfig = UserConfig.ForTextOnly(globalConfig);

            // Set up NetworkZoneService.

            _networkZoneService = new();

            if (withRegularZones)
            {
                _networkZoneService.NetworkZones.AddRange(
                    [
                        new NetworkZone
                        {
                            Id = 1,
                            IdString = "zone_one",
                            Name = "Zone 1"
                        },
                        new NetworkZone
                        {
                            Id = 2,
                            IdString = "zone_two",
                            Name = "Zone 2"
                        },
                        new NetworkZone
                        {
                            Id = 3,
                            IdString = "zone_three",
                            Name = "Zone 3"
                        }
                    ]
                );
            }
            _networkZoneService.NetworkZones.Add(new NetworkZone
            {
                Id = 4,
                IdString = "AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL",
                Name = kUndefinedInternalZoneName,
                IsAutoCalculatedUndefinedInternalZone = true
            });
            if (withInternetZone)
            {
                _networkZoneService.NetworkZones.Add(new NetworkZone
                {
                    Id = 5,
                    IdString = "AUTO_CALCULATED_ZONE_INTERNET",
                    Name = kInternetZoneName,
                    IsAutoCalculatedInternetZone = true
                });
            }

            // Add injected Services to DI container.

            Services.AddScoped(_ => _userConfig);
            Services.AddScoped(_ => _networkZoneService);

            // Reset _addCommunication and _deleteCommunication.

            _addCommunication = [];
            _deleteCommunication = [];

            // Render component with parameters.

            var cut = Render<ZonesMatrix>(parameters => parameters
                .Add(p => p.EditMode, editMode)
                .Add(p => p.AddCommunication, _addCommunication)
                .Add(p => p.DeleteCommunication, _deleteCommunication)
            );

            return Task.FromResult(cut);
        }

        [Test]
        public async Task ClickZoneElement_ZoneToUndefinedInternal_CommunicationInAddCommunication()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-zone_one-to-AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication, Has.Count.EqualTo(1));
            Assert.That(_addCommunication.First().Item1.IdString, Is.EqualTo("zone_one"));
            Assert.That(_addCommunication.First().Item2.IsAutoCalculatedUndefinedInternalZone, Is.True);
            Assert.That(_deleteCommunication, Is.Empty);
        }

        [Test]
        public async Task ClickZoneElement_UndefinedInternalToZone_CommunicationInAddCommunication()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL-to-zone_one");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication, Has.Count.EqualTo(1));
            Assert.That(_addCommunication.First().Item1.IsAutoCalculatedUndefinedInternalZone, Is.True);
            Assert.That(_addCommunication.First().Item2.IdString, Is.EqualTo("zone_one"));
            Assert.That(_deleteCommunication, Is.Empty);
        }

        [Test]
        public async Task ClickZoneElement_UndefinedInternalAllowed_CommunicationInDeleteCommunication()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            NetworkZone undefinedInternalZone = _networkZoneService.NetworkZones.Single(zone => zone.IsAutoCalculatedUndefinedInternalZone);
            undefinedInternalZone.AllowedCommunicationDestinations = [_networkZoneService.NetworkZones.First()];
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL-to-zone_one");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication, Is.Empty);
            Assert.That(_deleteCommunication, Has.Count.EqualTo(1));
            Assert.That(_deleteCommunication.First().Item1.IsAutoCalculatedUndefinedInternalZone, Is.True);
        }

        [Test]
        public async Task Render_AllowedCommunicationOfUndefinedInternalZone_IsShownAllowed()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix(editMode: false);
            NetworkZone undefinedInternalZone = _networkZoneService.NetworkZones.Single(zone => zone.IsAutoCalculatedUndefinedInternalZone);
            undefinedInternalZone.AllowedCommunicationDestinations = [_networkZoneService.NetworkZones.First()];

            // Act

            zoneMatrixComponent.Render();

            // Assert

            IElement allowedCell = zoneMatrixComponent.Find("#matrix-element-AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL-to-zone_one");
            IElement disallowedCell = zoneMatrixComponent.Find("#matrix-element-zone_one-to-AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL");
            Assert.Multiple(() =>
            {
                Assert.That(allowedCell.ClassList, Does.Contain("allowed"));
                Assert.That(allowedCell.ClassList, Does.Not.Contain("disallowed"));
                Assert.That(disallowedCell.ClassList, Does.Contain("disallowed"));
            });
        }

        [Test]
        public async Task SortedZones_BothSpecialZonesAtTheStart_InternetFirstThenUndefinedInternal()
        {
            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix(zonesAtTheEnd: false);

            Assert.That(RowZoneNames(zoneMatrixComponent),
                Is.EqualTo(new List<string> { kInternetZoneName, kUndefinedInternalZoneName, "Zone 1", "Zone 2", "Zone 3" }));
        }

        [Test]
        public async Task SortedZones_BothSpecialZonesAtTheEnd_InternetThenUndefinedInternalLast()
        {
            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix(zonesAtTheEnd: true);

            Assert.That(RowZoneNames(zoneMatrixComponent),
                Is.EqualTo(new List<string> { "Zone 1", "Zone 2", "Zone 3", kInternetZoneName, kUndefinedInternalZoneName }));
        }

        [Test]
        public async Task SortedZones_OnlyUndefinedInternalZoneAtTheStart_IsFirst()
        {
            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix(zonesAtTheEnd: false, withInternetZone: false);

            Assert.That(RowZoneNames(zoneMatrixComponent),
                Is.EqualTo(new List<string> { kUndefinedInternalZoneName, "Zone 1", "Zone 2", "Zone 3" }));
        }

        [Test]
        public async Task SortedZones_OnlyUndefinedInternalZoneAtTheEnd_IsLast()
        {
            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix(zonesAtTheEnd: true, withInternetZone: false);

            Assert.That(RowZoneNames(zoneMatrixComponent),
                Is.EqualTo(new List<string> { "Zone 1", "Zone 2", "Zone 3", kUndefinedInternalZoneName }));
        }

        [Test]
        public async Task SortedZones_UndefinedInternalZoneAlone_RendersWithoutError()
        {
            IRenderedComponent<ZonesMatrix> zoneMatrixComponent =
                await RenderZoneMatrix(zonesAtTheEnd: false, withInternetZone: false, withRegularZones: false);

            Assert.That(RowZoneNames(zoneMatrixComponent), Is.EqualTo(new List<string> { kUndefinedInternalZoneName }));
        }

        private static List<string> RowZoneNames(IRenderedComponent<ZonesMatrix> zoneMatrixComponent)
        {
            return [.. zoneMatrixComponent.FindAll("tbody th.zone-header .zone-name").Select(element => element.TextContent.Trim())];
        }

        [Test]
        public async Task ClickZoneElement_NotAllowed_CommunicationInAddCommunication()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-zone_one-to-zone_two");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication.Count == 1);
            Assert.That(_addCommunication.First().Item1.IdString == "zone_one");
            Assert.That(_addCommunication.First().Item2.IdString == "zone_two");
            Assert.That(_deleteCommunication.Count == 0);
        }

        [Test]
        public async Task ClickZoneElement_Allowed_CommunicationInDeleteCommunication()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            _networkZoneService.NetworkZones.First().AllowedCommunicationDestinations = [_networkZoneService.NetworkZones.ElementAt(1)];
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-zone_one-to-zone_two");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication.Count == 0);
            Assert.That(_deleteCommunication.Count == 1);
            Assert.That(_deleteCommunication.First().Item1.IdString == "zone_one");
            Assert.That(_deleteCommunication.First().Item2.IdString == "zone_two");
        }

        [Test]
        public async Task ClickZoneElement_NotAllowedInEdit_CommunicationUnchanged()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            _networkZoneService.NetworkZones.First().AllowedCommunicationDestinations = [_networkZoneService.NetworkZones.ElementAt(1)];
            _deleteCommunication.Add((_networkZoneService.NetworkZones.First(), _networkZoneService.NetworkZones.ElementAt(1)));
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-zone_one-to-zone_two");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication.Count == 0);
            Assert.That(_deleteCommunication.Count == 0);
        }

        [Test]
        public async Task ClickZoneElement_AllowedInEdit_Unchanged()
        {
            // Arrange

            IRenderedComponent<ZonesMatrix> zoneMatrixComponent = await RenderZoneMatrix();
            _addCommunication.Add((_networkZoneService.NetworkZones.First(), _networkZoneService.NetworkZones.ElementAt(1)));
            IElement matrixElement = zoneMatrixComponent.Find("#matrix-element-zone_one-to-zone_two");

            // Act

            matrixElement.Click();

            // Assert

            Assert.That(_addCommunication.Count == 0);
            Assert.That(_deleteCommunication.Count == 0);
        }




        //$"matrix-element-{sourceZone.IdString.Replace(" ", "")}-to-{destinationZone.IdString.Replace(" ", "")}"
    }

}
