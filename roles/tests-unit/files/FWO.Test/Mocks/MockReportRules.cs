using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Services.RuleTreeBuilder;
using Microsoft.Extensions.DependencyInjection;
using ServiceProvider = FWO.Services.ServiceProvider;

namespace FWO.Test.Mocks
{
    public class MockReportRules : ReportRules
    {
        public static int RulebaseId { get; set; } = 0;
        public static int RuleId { get; set; } = 0;

        public MockReportRules(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, Func<List<ManagementReport>>? setupFunc = null) : base(query, userConfig, reportType)
        {

            if (ServiceProvider.Services == null || ServiceProvider.Services.GetService<IRuleTreeBuilder>() == null)
            {
                var services = new ServiceCollection();
                services.AddTransient<IRuleTreeBuilder, RuleTreeBuilder>();
                ServiceProvider.Services = services.BuildServiceProvider();
            }

            if (setupFunc == null)
            {
                setupFunc = SetupSingleManagementReportEmpty;
            }

            List<ManagementReport> managementReports = setupFunc();

            foreach (var managementReport in managementReports)
            {
                ReportData.ManagementData.Add(managementReport);
            }

        }

        public List<ManagementReport> SetupSingleManagementReportEmpty()
        {
            List<ManagementReport> reports =
            [
                new ManagementReport
                {
                    Rulebases = [],
                    Devices =
                    [
                        CreateDeviceReport()
                    ]
                }
            ];

            return reports;
        }

        public static RulebaseReport CreateRulebaseReport(string rulebaseName = "", int numberOfRules = 0)
        {
            RulebaseId++;

            if (rulebaseName == "")
            {
                rulebaseName = $"Mock Rulebase {RulebaseId}";
            }

            List<Rule> rules = [];

            if (numberOfRules > 0)
            {
                for (int i = 1; i <= numberOfRules; i++)
                {
                    RuleId++;
                    rules.Add(new Rule
                    {
                        Id = RuleId,
                        Uid = $"rule-{RulebaseId}.{RuleId}",
                        RulebaseId = RulebaseId,
                        Name = $"Mock Rule {RuleId}"
                    });
                }
            }

            return new RulebaseReport
            {
                Id = RulebaseId,
                Name = rulebaseName,
                Rules = rules.ToArray()
            };
        }

        public static DeviceReport CreateDeviceReport(int deviceId = 0, string deviceName = "", List<RulebaseLink>? rulebaseLinks = null)
        {
            if (deviceId == 0)
            {
                deviceId = 1;
            }

            if (deviceName == "")
            {
                deviceName = $"Mock Device {deviceId}";
            }

            return new DeviceReport
            {
                Id = deviceId,
                Uid = $"device-{deviceId}",
                Name = deviceName,
                RulebaseLinks = rulebaseLinks?.ToArray() ?? []
            };
        }

        public static RuleTreeItem CreateRuleTreeItem(int ruleId, int rulebaseId, List<int> position, List<ITreeItem<Rule>>? children = null)
        {
            RuleTreeItem item = new RuleTreeItem
            {
                Identifier = $"Rule (ID/UID): {ruleId}/rule-{rulebaseId}.{ruleId}",
                Data = new Rule { Id = ruleId, Uid = $"rule-{rulebaseId}.{ruleId}", RulebaseId = rulebaseId },
                Position = position
            };

            if (children != null)
            {


                item.Children = children
                    .Cast<RuleTreeItem>()
                    .ToList(); ;
            }

            return item;
        }

        public void TryBuildMockRuleTree()
        {
            TryBuildRuleTree();
        }

        /// <summary>
        /// Management with one device: layer "Layer A" (rule 1), section "Section S" (rule 2, carrying inline layer
        /// "Inline I" with rule 3), empty section "Empty Section", next ordered layer "Layer B" (rule 4).
        /// </summary>
        public static ManagementReport CreateStructuredManagementReport()
        {
            RulebaseReport layerA = CreateRulebaseReport("Layer A", 1);
            RulebaseReport sectionS = CreateRulebaseReport("Section S", 1);
            RulebaseReport inlineI = CreateRulebaseReport("Inline I", 1);
            RulebaseReport emptySection = CreateRulebaseReport("Empty Section", 0);
            RulebaseReport layerB = CreateRulebaseReport("Layer B", 1);

            DeviceReport device = CreateDeviceReport(1, "Device1",
            [
                new RulebaseLink { GatewayId = 1, IsInitial = true, NextRulebaseId = layerA.Id, LinkType = RulebaseLinkTypes.Ordered },
                new RulebaseLink { GatewayId = 1, FromRulebaseId = layerA.Id, NextRulebaseId = sectionS.Id, IsSection = true, LinkType = RulebaseLinkTypes.Concatenated },
                new RulebaseLink { GatewayId = 1, FromRulebaseId = sectionS.Id, NextRulebaseId = emptySection.Id, IsSection = true, LinkType = RulebaseLinkTypes.Concatenated },
                new RulebaseLink { GatewayId = 1, FromRuleId = sectionS.Rules[0].Id, FromRulebaseId = sectionS.Id, NextRulebaseId = inlineI.Id, LinkType = RulebaseLinkTypes.Inline },
                new RulebaseLink { GatewayId = 1, FromRulebaseId = layerA.Id, NextRulebaseId = layerB.Id, LinkType = RulebaseLinkTypes.Ordered }
            ]);

            return new ManagementReport
            {
                Id = 1,
                Name = "Mgmt",
                Devices = [device],
                Rulebases = [layerA, sectionS, inlineI, emptySection, layerB]
            };
        }

    }
}
