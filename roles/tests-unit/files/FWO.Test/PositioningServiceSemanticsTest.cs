using FWO.Basics;
using FWO.Data;
using FWO.Services.RulePositioning;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class PositioningServiceSemanticsTest
{
    [TestCase(GlobalConst.kAnyIpProtocolId, null, null, true)]
    [TestCase(GlobalConst.kAnyIpProtocolId, 443, 443, false)]
    [TestCase(6, 443, null, true)]
    [TestCase(6, null, null, false)]
    [TestCase(6, 0, 443, false)]
    [TestCase(6, 444, 443, false)]
    [TestCase(17, 53, 65536, false)]
    [TestCase(1, null, null, true)]
    [TestCase(1, 8, 9, true)]
    [TestCase(-2, null, null, false)]
    public void IsValid_EnforcesCanonicalProtocolAndPortShapes(
        int protocol,
        int? port,
        int? portEnd,
        bool expected)
    {
        NetworkService service = Service(protocol, port, portEnd);

        bool result = PositioningServiceSemantics.IsValid(service);

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void AreEquivalent_IgnoresIdentityNameAndMissingSinglePortEnd()
    {
        NetworkService left = Service(6, 443, null, 1, "uid-one", "HTTPS");
        NetworkService right = Service(6, 443, 443, 2, "uid-two", "web");

        bool result = PositioningServiceSemantics.AreEquivalent(left, right);

        Assert.That(result, Is.True);
    }

    [TestCase(6, 443, 443, 17, 443, 443)]
    [TestCase(6, 443, 443, 6, 80, 80)]
    [TestCase(6, 443, 443, 6, 443, 444)]
    [TestCase(6, 1, 65535, 6, 443, 443)]
    public void AreEquivalent_RejectsDifferentProtocolOrDestinationRange(
        int leftProtocol,
        int? leftPort,
        int? leftEnd,
        int rightProtocol,
        int? rightPort,
        int? rightEnd)
    {
        bool result = PositioningServiceSemantics.AreEquivalent(
            Service(leftProtocol, leftPort, leftEnd),
            Service(rightProtocol, rightPort, rightEnd));

        Assert.That(result, Is.False);
    }

    [Test]
    public void AreEquivalent_PortlessProtocolsIgnoreDestinationPortsWithoutMutatingInputs()
    {
        NetworkService left = Service(1, null, null);
        NetworkService right = Service(1, 8, 9);

        bool result = PositioningServiceSemantics.AreEquivalent(left, right);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(left.ProtoId, Is.EqualTo(1));
            Assert.That(left.DestinationPort, Is.Null);
            Assert.That(right.ProtoId, Is.EqualTo(1));
            Assert.That(right.DestinationPort, Is.EqualTo(8));
        });
    }

    [Test]
    public void GuardCovers_CanonicalAnyCoversEveryValidRequestedService()
    {
        List<NetworkService> requested = [Service(6, 443, null), Service(17, 53, 53)];

        bool result = PositioningServiceSemantics.GuardCovers(
            requested,
            [Service(GlobalConst.kAnyIpProtocolId, null, null)]);

        Assert.That(result, Is.True);
    }

    [Test]
    public void GuardCovers_RequiresEveryRequestedSemanticService()
    {
        List<NetworkService> requested =
        [
            Service(6, 443, null, 1, "requested-one", "HTTPS"),
            Service(17, 53, 53, 2, "requested-two", "DNS"),
            Service(6, 443, 443, 3, "duplicate", "web")
        ];
        List<NetworkService> guard =
        [
            Service(17, 53, null, 10, "guard-dns", "domain"),
            Service(6, 443, 443, 11, "guard-web", "web")
        ];

        Assert.That(PositioningServiceSemantics.GuardCovers(requested, guard), Is.True);
        Assert.That(PositioningServiceSemantics.GuardCovers(
            requested,
            [Service(6, 443, 443)]), Is.False);
    }

    [Test]
    public void GuardCovers_UsesUnionOfContainingPortRanges()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PositioningServiceSemantics.GuardCovers(
                [Service(6, 8080, 8080)],
                [Service(6, 8000, 8100)]), Is.True);
            Assert.That(PositioningServiceSemantics.GuardCovers(
                [Service(6, 100, 300)],
                [Service(6, 80, 200), Service(6, 201, 443)]), Is.True);
            Assert.That(PositioningServiceSemantics.GuardCovers(
                [Service(6, 7999, 8080)],
                [Service(6, 8000, 8100)]), Is.False);
        });
    }

    [Test]
    public void EvaluateGuardCoverage_PartialPortRangeOverlapIsIndeterminate()
    {
        PositioningServiceContainmentResult result = PositioningServiceSemantics.EvaluateGuardCoverage(
            [Service(6, 7999, 8080)],
            [Service(6, 8000, 8100)]);

        Assert.That(result, Is.EqualTo(PositioningServiceContainmentResult.Indeterminate));
    }

    [Test]
    public void EvaluateGuardCoverage_MixedContainedAndDisjointServicesIsIndeterminate()
    {
        PositioningServiceContainmentResult result = PositioningServiceSemantics.EvaluateGuardCoverage(
            [Service(6, 80, 80), Service(6, 443, 443)],
            [Service(6, 443, 443)]);

        Assert.That(result, Is.EqualTo(PositioningServiceContainmentResult.Indeterminate));
    }

    [Test]
    public void EvaluateGuardCoverage_RequestedAnyAgainstRestrictedGuardIsIndeterminate()
    {
        PositioningServiceContainmentResult result = PositioningServiceSemantics.EvaluateGuardCoverage(
            [Service(GlobalConst.kAnyIpProtocolId, null, null)],
            [Service(6, 443, 443)]);

        Assert.That(result, Is.EqualTo(PositioningServiceContainmentResult.Indeterminate));
    }

    [TestCase(6, 80, 80, 6, 443, 443)]
    [TestCase(6, 80, 80, 17, 53, 53)]
    public void EvaluateGuardCoverage_DisjointServicesAreNotContained(
        int requestedProtocol,
        int requestedPort,
        int requestedPortEnd,
        int guardProtocol,
        int guardPort,
        int guardPortEnd)
    {
        PositioningServiceContainmentResult result = PositioningServiceSemantics.EvaluateGuardCoverage(
            [Service(requestedProtocol, requestedPort, requestedPortEnd)],
            [Service(guardProtocol, guardPort, guardPortEnd)]);

        Assert.That(result, Is.EqualTo(PositioningServiceContainmentResult.NotContained));
    }

    [Test]
    public void GuardCovers_RequestedAnyRequiresGuardAny()
    {
        List<NetworkService> requested = [Service(GlobalConst.kAnyIpProtocolId, null, null)];

        Assert.That(PositioningServiceSemantics.GuardCovers(
            requested,
            [Service(6, 1, 65535)]), Is.False);
    }

    [Test]
    public void GuardCovers_RejectsEmptyOrInvalidCollections()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PositioningServiceSemantics.GuardCovers([], [Service(6, 443, 443)]), Is.False);
            Assert.That(PositioningServiceSemantics.GuardCovers(
                [Service(6, null, null)],
                [Service(GlobalConst.kAnyIpProtocolId, null, null)]), Is.False);
            Assert.That(PositioningServiceSemantics.GuardCovers(
                [Service(6, 443, 443)],
                [Service(6, null, null)]), Is.False);
        });
    }

    private static NetworkService Service(
        int protocol,
        int? port,
        int? portEnd,
        long id = 0,
        string uid = "",
        string name = "") => new()
        {
            Id = id,
            Uid = uid,
            Name = name,
            ProtoId = protocol,
            DestinationPort = port,
            DestinationPortEnd = portEnd
        };
}
