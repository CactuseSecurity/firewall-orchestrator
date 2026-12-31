using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositioningCalculationKeyTest
{
    private const int kManagementId = 3;
    private const int kFirstGatewayId = 21;
    private const int kSecondGatewayId = 22;
    private const int kCheckPointTypeId = 9;

    [Test]
    public void Build_IsEqualForGatewaysSharingTheGraph()
    {
        RulebaseGraphReadValue firstGraph = Graph(kFirstGatewayId);
        RulebaseGraphReadValue secondGraph = Graph(kSecondGatewayId);

        Assert.Multiple(() =>
        {
            Assert.That(secondGraph.StructureKey, Is.EqualTo(firstGraph.StructureKey));
            Assert.That(RulePositioningCalculationKey.Build(Context(kSecondGatewayId), secondGraph),
                Is.EqualTo(RulePositioningCalculationKey.Build(Context(kFirstGatewayId), firstGraph)));
        });
    }

    [Test]
    public void Build_DiffersForOtherImportOrRulebases()
    {
        string key = RulePositioningCalculationKey.Build(Context(kFirstGatewayId), Graph(kFirstGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(RulePositioningCalculationKey.Build(Context(kFirstGatewayId), Graph(kFirstGatewayId, importId: 2)),
                Is.Not.EqualTo(key));
            Assert.That(RulePositioningCalculationKey.Build(Context(kFirstGatewayId), Graph(kFirstGatewayId, withInlineLayer: false)),
                Is.Not.EqualTo(key));
        });
    }

    [Test]
    public void Build_DiffersForPositioningSettingsAndConfiguration()
    {
        RulebaseGraphReadValue graph = Graph(kFirstGatewayId);
        string key = RulePositioningCalculationKey.Build(Context(kFirstGatewayId), graph);

        RulePositioningContext otherAlgorithm = Context(kFirstGatewayId);
        otherAlgorithm.EffectiveSettings.PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection;
        RulePositioningContext otherTemplate = Context(kFirstGatewayId);
        otherTemplate.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate = "{from}-{to}";
        RulePositioningContext otherReplacement = Context(kFirstGatewayId);
        otherReplacement.EffectiveSettings.CheckPointLayerGuardZoneNameReplacements["dmz"] = "perimeter";
        RulePositioningContext otherConfiguration = Context(kFirstGatewayId) with
        {
            Configuration = new RulePositioningConfiguration(5, true, "internet")
        };

        Assert.Multiple(() =>
        {
            Assert.That(RulePositioningCalculationKey.Build(otherAlgorithm, graph), Is.Not.EqualTo(key));
            Assert.That(RulePositioningCalculationKey.Build(otherTemplate, graph), Is.Not.EqualTo(key));
            Assert.That(RulePositioningCalculationKey.Build(otherReplacement, graph), Is.Not.EqualTo(key));
            Assert.That(RulePositioningCalculationKey.Build(otherConfiguration, graph), Is.Not.EqualTo(key));
        });
    }

    [Test]
    public void Build_IgnoresCaseOfReplacementKeysAndSettingsOutsidePositioning()
    {
        RulebaseGraphReadValue graph = Graph(kFirstGatewayId);
        RulePositioningContext upper = Context(kFirstGatewayId);
        upper.EffectiveSettings.CheckPointLayerGuardZoneNameReplacements["DMZ"] = "perimeter";
        upper.EffectiveSettings.RuleZoneFromOverride = "inside";
        RulePositioningContext lower = Context(kSecondGatewayId);
        lower.EffectiveSettings.CheckPointLayerGuardZoneNameReplacements["dmz"] = "perimeter";

        Assert.That(RulePositioningCalculationKey.Build(lower, Graph(kSecondGatewayId)),
            Is.EqualTo(RulePositioningCalculationKey.Build(upper, graph)));
    }

    [Test]
    public void Build_RejectsMissingArguments()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => RulePositioningCalculationKey.Build(null!, Graph(kFirstGatewayId)));
            Assert.Throws<ArgumentNullException>(() => RulePositioningCalculationKey.Build(Context(kFirstGatewayId), null!));
        });
    }

    private static RulePositioningContext Context(int gatewayId)
    {
        DeviceType checkPoint = new() { Id = kCheckPointTypeId, Name = "Check Point", Version = "R8x" };
        Management management = new() { Id = kManagementId, Name = "Management", DeviceType = checkPoint };
        Device gateway = new() { Id = gatewayId, Name = $"Gateway {gatewayId}", DeviceType = checkPoint, Management = management };
        return new RulePositioningContext(
            new WfImplTask { Id = 100 + gatewayId, DeviceId = gatewayId },
            new WfReqTask { Id = 31 },
            gateway,
            management,
            new GatewayDeviceSpecificSettings());
    }

    private static RulebaseGraphReadValue Graph(int gatewayId, long importId = 1, bool withInlineLayer = true)
    {
        Rulebase main = Rulebase(1, "main", new Rule { Id = 10, Uid = "guard", RuleNumNumeric = 1 });
        List<Rulebase> rulebases = [main];
        List<RulebaseLink> links = [Link(gatewayId, null, null, 1, RulebaseLinkTypes.Ordered, true)];
        if (withInlineLayer)
        {
            rulebases.Add(Rulebase(2, "inline"));
            links.Add(Link(gatewayId, 1, 10, 2, RulebaseLinkTypes.Inline));
        }
        return new RulebaseGraphReadValue(new RulebaseGraphSnapshot(kManagementId, gatewayId, rulebases, links), importId);
    }

    private static Rulebase Rulebase(int id, string uid, params Rule[] rules)
    {
        foreach (Rule rule in rules)
        {
            rule.MgmtId = kManagementId;
            rule.RulebaseId = id;
        }
        return new Rulebase { Id = id, Uid = uid, Name = uid, MgmtId = kManagementId, Rules = rules };
    }

    private static RulebaseLink Link(int gatewayId, int? fromRulebase, int? fromRule, int target, int type, bool initial = false) => new()
    {
        GatewayId = gatewayId,
        FromRulebaseId = fromRulebase,
        FromRuleId = fromRule,
        NextRulebaseId = target,
        LinkType = type,
        IsInitial = initial
    };
}
