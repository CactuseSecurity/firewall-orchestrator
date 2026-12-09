using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services;
using FWO.Ui.Pages.Compliance;
using Microsoft.Extensions.DependencyInjection;
using NetTools;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Regression tests for the compliance/checks page (issue #4924):
    /// entering two IPs and clicking check must not crash the component.
    /// </summary>
    [TestFixture]
    internal class UiComplianceChecksTest
    {
        [Test]
        public void ConfiguredMatrixPolicyLoadsItsZones()
        {
            List<NetworkZone> zones = [new() { Id = 3, Name = "Policy zone" }];
            ComplianceChecksApiConnection api = new()
            {
                Policy = new CompliancePolicy
                {
                    Criteria = [new ComplianceCriterionWrapper { Content = new ComplianceCriterion { Id = 11, CriterionType = CriterionType.Matrix.ToString() } }]
                },
                Zones = zones
            };
            SimulatedUserConfig config = new() { ComplianceCheckPolicyId = 5 };
            using BunitContext context = CreateContext([], api, config);

            context.Render<ComplianceChecks>();

            Assert.That(context.Services.GetRequiredService<NetworkZoneService>().NetworkZones, Is.SameAs(zones));
            Assert.That(api.SentQueries, Is.EqualTo(new[] { ComplianceQueries.getPolicyById, NetworkZoneQueries.getNetworkZonesForMatrix }));
        }

        [Test]
        public void PolicyLoadFailureLeavesExistingZonesAvailable()
        {
            List<NetworkZone> zones = [new() { Id = 3, Name = "Existing zone" }];
            ComplianceChecksApiConnection api = new() { ThrowOnPolicy = true };
            SimulatedUserConfig config = new() { ComplianceCheckPolicyId = 5 };
            using BunitContext context = CreateContext(zones, api, config);

            IRenderedComponent<ComplianceChecks> page = context.Render<ComplianceChecks>();

            Assert.That(page.FindAll("input"), Has.Count.EqualTo(2));
            Assert.That(context.Services.GetRequiredService<NetworkZoneService>().NetworkZones, Is.SameAs(zones));
            Assert.That(api.SentQueries, Is.EqualTo(new[] { ComplianceQueries.getPolicyById }));
        }

        [Test]
        public void CheckTwoIps_ForbiddenCommunication_ShowsViolation()
        {
            (NetworkZone internalZone, NetworkZone dmzZone) = CreateZones();
            using BunitContext context = CreateContext([internalZone, dmzZone]);

            IRenderedComponent<ComplianceChecks> page = RenderPageWithIpInput(context);
            page.Find("button").Click();

            Assert.That(page.FindAll("span.bg-danger"), Has.Count.EqualTo(1));
            Assert.That(page.Markup, Does.Contain(internalZone.Name));
            Assert.That(page.Markup, Does.Contain(dmzZone.Name));
        }

        [Test]
        public void CheckTwoIps_AllowedCommunication_ShowsCompliant()
        {
            (NetworkZone internalZone, NetworkZone dmzZone) = CreateZones();
            internalZone.AllowedCommunicationDestinations = [dmzZone];
            using BunitContext context = CreateContext([internalZone, dmzZone]);

            IRenderedComponent<ComplianceChecks> page = RenderPageWithIpInput(context);
            page.Find("button").Click();

            Assert.That(page.FindAll("span.bg-success"), Has.Count.EqualTo(1));
            Assert.That(page.FindAll("span.bg-danger"), Is.Empty);
        }

        /// <summary>
        /// Creates one zone for the source ip and one for the destination ip without allowed communications.
        /// </summary>
        private static (NetworkZone internalZone, NetworkZone dmzZone) CreateZones()
        {
            NetworkZone internalZone = new()
            {
                Id = 1,
                Name = "Internal",
                IPRanges = [IPAddressRange.Parse("10.0.0.0/8")]
            };
            NetworkZone dmzZone = new()
            {
                Id = 2,
                Name = "DMZ",
                IPRanges = [IPAddressRange.Parse("192.168.0.0/16")]
            };
            return (internalZone, dmzZone);
        }

        private static BunitContext CreateContext(List<NetworkZone> networkZones, ApiConnection? api = null, UserConfig? config = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(api ?? new SimulatedApiConnection());
            context.Services.AddSingleton<UserConfig>(config ?? new SimulatedUserConfig());
            context.Services.AddSingleton(new NetworkZoneService() { NetworkZones = networkZones });
            return context;
        }

        /// <summary>
        /// Renders the page and enters a source and a destination ip like a user would.
        /// </summary>
        private static IRenderedComponent<ComplianceChecks> RenderPageWithIpInput(BunitContext context)
        {
            IRenderedComponent<ComplianceChecks> page = context.Render<ComplianceChecks>();
            IReadOnlyList<AngleSharp.Dom.IElement> ipInputs = page.FindAll("input");
            Assert.That(ipInputs, Has.Count.EqualTo(2));
            ipInputs[0].Input("10.0.0.5");
            ipInputs[1].Input("192.168.1.10");
            return page;
        }

        private sealed class ComplianceChecksApiConnection : SimulatedApiConnection
        {
            public CompliancePolicy? Policy { get; set; }
            public List<NetworkZone> Zones { get; set; } = [];
            public bool ThrowOnPolicy { get; set; }
            public List<string> SentQueries { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                SentQueries.Add(query);
                if (query == ComplianceQueries.getPolicyById && typeof(T) == typeof(CompliancePolicy))
                {
                    if (ThrowOnPolicy)
                    {
                        throw new InvalidOperationException("Policy unavailable");
                    }
                    return Task.FromResult((T)(object)Policy!);
                }
                if (query == NetworkZoneQueries.getNetworkZonesForMatrix && typeof(T) == typeof(List<NetworkZone>))
                {
                    return Task.FromResult((T)(object)Zones);
                }
                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
