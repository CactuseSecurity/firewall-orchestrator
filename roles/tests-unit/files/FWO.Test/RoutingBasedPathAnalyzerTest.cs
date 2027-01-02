using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.PathAnalysis;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests how the routing based path analysis combines the source and destination elements of a request task into
/// paths, merges the devices found on them, and handles unusable addresses and failing queries.
/// </summary>
[TestFixture]
[Parallelizable]
internal class RoutingBasedPathAnalyzerTest
{
    private static readonly Device kCore = new() { Id = 1, Name = "fw-core" };
    private static readonly Device kEdge = new() { Id = 2, Name = "fw-edge" };
    private static readonly Device kBranch = new() { Id = 3, Name = "fw-branch" };

    private static readonly List<(string Source, string Destination)> kAllPairs =
    [
        ("10.1.0.1", "10.2.0.1"),
        ("10.1.0.1", "10.2.0.2"),
        ("10.1.0.2", "10.2.0.1"),
        ("10.1.0.2", "10.2.0.2")
    ];
    private static readonly List<(string Source, string Destination)> kSinglePair = [("10.1.0.1", "10.2.0.1")];
    private static readonly List<int> kMergedDeviceIds = [1, 2, 3];
    private static readonly List<string> kFirstNetworkAddress = ["10.1.0.0"];
    private const int kDefaultLimit = GlobalConst.kDefaultPathAnalysisMaxPaths;

    /// <summary>Verifies every source is combined with every destination, one query per pair.</summary>
    [Test]
    public async Task GetAllDevices_TwoSourcesAndTwoDestinations_AnalyzesEveryPair()
    {
        PathApiConn apiConnection = new();
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.1"),
            Element(ElemFieldType.source, "10.1.0.2"),
            Element(ElemFieldType.destination, "10.2.0.1"),
            Element(ElemFieldType.destination, "10.2.0.2")
        ];

        await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.AnalyzedPairs, Is.EquivalentTo(kAllPairs));
            Assert.That(apiConnection.Queries.All(query => query == PathAnalysisQueries.pathAnalysis), Is.True);
        });
    }

    /// <summary>Verifies a device on several paths is returned once, in the order it was first found.</summary>
    [Test]
    public async Task GetAllDevices_DeviceOnSeveralPaths_IsReturnedOnce()
    {
        PathApiConn apiConnection = new();
        apiConnection.DevicesBySource["10.1.0.1"] = [kCore, kEdge];
        apiConnection.DevicesBySource["10.1.0.2"] = [kEdge, kBranch];
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.1"),
            Element(ElemFieldType.source, "10.1.0.2"),
            Element(ElemFieldType.destination, "10.2.0.1")
        ];

        List<Device> devices = (await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit)).Devices;

        Assert.That(devices.Select(device => device.Id), Is.EqualTo(kMergedDeviceIds));
    }

    /// <summary>Verifies only the first address of a network is analyzed.</summary>
    [Test]
    public async Task GetAllDevices_SourceNetwork_AnalyzesItsFirstAddress()
    {
        PathApiConn apiConnection = new();
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.0/24"),
            Element(ElemFieldType.destination, "10.2.0.1")
        ];

        await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit);

        Assert.That(apiConnection.AnalyzedPairs.Select(pair => pair.Source), Is.EqualTo(kFirstNetworkAddress));
    }

    /// <summary>Verifies service elements and elements without an address are ignored.</summary>
    [Test]
    public async Task GetAllDevices_ServiceAndAddresslessElements_AreIgnored()
    {
        PathApiConn apiConnection = new();
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = null },
            new WfReqElement { Field = ElemFieldType.service.ToString(), Cidr = new Cidr("10.9.0.1") },
            Element(ElemFieldType.destination, "10.2.0.1")
        ];

        await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit);

        Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(kSinglePair));
    }

    /// <summary>
    /// Verifies an element with an unparseable address sends no query for its paths while the other paths are
    /// still analyzed, and no exception reaches the caller.
    /// </summary>
    [Test]
    public async Task GetAllDevices_InvalidAddress_SkipsItsPathsAndAnalyzesTheOthers()
    {
        PathApiConn apiConnection = new();
        apiConnection.DevicesBySource["10.1.0.1"] = [kCore];
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = new Cidr() },
            Element(ElemFieldType.destination, "10.2.0.1")
        ];

        List<Device> devices = (await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit)).Devices;

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(kSinglePair));
            Assert.That(devices.Single().Id, Is.EqualTo(kCore.Id));
        });
    }

    /// <summary>
    /// Verifies a failing query is logged and the devices of the other paths are still returned, but the result is not
    /// complete: it says how many paths failed, so that the devices are not taken as the gateway list.
    /// </summary>
    [Test]
    public async Task GetAllDevices_FailingQuery_ReturnsDevicesOfTheOtherPathsAsIncomplete()
    {
        PathApiConn apiConnection = new() { FailingSource = "10.1.0.2" };
        apiConnection.DevicesBySource["10.1.0.1"] = [kCore];
        List<WfReqElement> elements =
        [
            Element(ElemFieldType.source, "10.1.0.1"),
            Element(ElemFieldType.source, "10.1.0.2"),
            Element(ElemFieldType.destination, "10.2.0.1")
        ];

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Devices.Single().Id, Is.EqualTo(kCore.Id));
            Assert.That(result.Outcome, Is.EqualTo(RoutingPathAnalysisOutcome.PathsFailed));
            Assert.That(result.IsComplete, Is.False);
            Assert.That(result.PathCount, Is.EqualTo(2));
            Assert.That(result.FailedPathCount, Is.EqualTo(1));
            Assert.That(result.IncompleteMessage(new SimulatedUserConfig()), Is.EqualTo("Failed paths: 1 of 2"));
        });
    }

    /// <summary>Verifies a result whose queries all succeeded is complete, also without any device on the path.</summary>
    [Test]
    public async Task GetAllDevices_SucceedingQueriesWithoutDevice_AreComplete()
    {
        PathApiConn apiConnection = new();

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(
            [Element(ElemFieldType.source, "10.1.0.1"), Element(ElemFieldType.destination, "10.2.0.1")], apiConnection, kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Devices, Is.Empty);
            Assert.That(result.IsComplete, Is.True);
            Assert.That(result.FailedPathCount, Is.Zero);
        });
    }

    /// <summary>Verifies no query is sent when there is no destination to pair a source with.</summary>
    [Test]
    public async Task GetAllDevices_NoDestination_SendsNoQuery()
    {
        PathApiConn apiConnection = new();
        List<WfReqElement> elements = [Element(ElemFieldType.source, "10.1.0.1")];

        List<Device> devices = (await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, kDefaultLimit)).Devices;

        Assert.Multiple(() =>
        {
            Assert.That(devices, Is.Empty);
            Assert.That(apiConnection.Queries, Is.Empty);
        });
    }

    /// <summary>Verifies the device names of one path are joined in the order returned.</summary>
    [Test]
    public async Task GetDeviceNamesForSinglePath_JoinsDeviceNames()
    {
        PathApiConn apiConnection = new();
        apiConnection.DevicesBySource["10.1.0.1"] = [kCore, new Device { Id = 4, Name = null }, kEdge];

        string deviceNames = await RoutingBasedPathAnalyzer.GetDeviceNamesForSinglePath("10.1.0.1", "10.2.0.1", apiConnection);

        Assert.That(deviceNames, Is.EqualTo("fw-core, , fw-edge"));
    }

    /// <summary>Verifies an unparseable address yields an empty result without a query.</summary>
    [Test]
    public async Task GetDeviceNamesForSinglePath_InvalidAddress_ReturnsEmpty()
    {
        PathApiConn apiConnection = new();

        string deviceNames = await RoutingBasedPathAnalyzer.GetDeviceNamesForSinglePath("banana", "10.2.0.1", apiConnection);

        Assert.Multiple(() =>
        {
            Assert.That(deviceNames, Is.Empty);
            Assert.That(apiConnection.Queries, Is.Empty);
        });
    }

    /// <summary>
    /// Verifies a group ordered in the ticket and referenced by name is analyzed with the addresses of its members,
    /// leaving out members to be removed.
    /// </summary>
    [Test]
    public async Task GetAllDevices_TicketGroupByName_AnalyzesItsMembers()
    {
        PathApiConn apiConnection = new();
        WfReqTask groupTask = GroupTask(7, "grp-a", ("10.1.0.1", RequestAction.create), ("10.1.0.2", RequestAction.create),
            ("10.1.0.9", RequestAction.delete));
        WfReqTask accessTask = AccessTask(
            new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "grp-a", Name = "grp-a" },
            Element(ElemFieldType.destination, "10.2.0.1"));

        await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [groupTask, accessTask], apiConnection, null, kDefaultLimit);

        Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(new List<(string, string)> { ("10.1.0.1", "10.2.0.1"), ("10.1.0.2", "10.2.0.1") }));
    }

    /// <summary>Verifies a group task referenced by id is analyzed with the addresses of its members.</summary>
    [Test]
    public async Task GetAllDevices_ReferencedTicketGroup_AnalyzesItsMembers()
    {
        PathApiConn apiConnection = new();
        WfReqTask groupTask = GroupTask(7, "grp-a", ("10.2.0.1", RequestAction.create));
        WfReqTask accessTask = AccessTask(
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.destination.ToString(), ObjectTaskId = groupTask.Id, Cidr = null });

        await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [groupTask], apiConnection, null, kDefaultLimit);

        Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(kSinglePair));
    }

    /// <summary>
    /// Verifies a Flow catalog group is resolved by its id and analyzed with the addresses of its members, a member
    /// shared with another element once.
    /// </summary>
    [Test]
    public async Task GetAllDevices_CatalogGroup_AnalyzesItsResolvedMembersOnce()
    {
        PathApiConn apiConnection = new();
        List<FlowGroupResolutionParameters> requests = [];
        WfReqTask accessTask = AccessTask(
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = 42, GroupName = "app-role", Cidr = null },
            Element(ElemFieldType.destination, "10.2.0.1"));

        await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [], apiConnection, parameters =>
        {
            requests.Add(parameters);
            return Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult
            {
                NetworkGroups =
                [
                    new FlowNetworkGroupResolution
                    {
                        Id = 42,
                        Name = "app-role",
                        Members =
                        [
                            new FlowNetworkMemberResolution { IpStart = "10.1.0.1", IpEnd = "10.1.0.1" },
                            new FlowNetworkMemberResolution { IpStart = "10.1.0.2", IpEnd = "10.1.0.2" }
                        ]
                    }
                ]
            });
        }, kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(requests.Single().NetworkGroupIds, Is.EqualTo(new List<long> { 42 }));
            Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(new List<(string, string)> { ("10.1.0.1", "10.2.0.1"), ("10.1.0.2", "10.2.0.1") }));
        });
    }

    /// <summary>
    /// Verifies a catalog group whose members cannot be read (no resolver, a failing one, or one that does not return
    /// the group) stops the analysis: no path is analyzed, also not those of the other sources, and the result is
    /// incomplete instead of a gateway list that lacks the paths of the group members.
    /// </summary>
    [Test]
    public async Task GetAllDevices_UnresolvableCatalogGroup_AnalyzesNoPathAndIsIncomplete()
    {
        WfReqTask accessTask = AccessTask(
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "unknown-role", Cidr = null },
            Element(ElemFieldType.destination, "10.2.0.1"));
        List<Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>?> resolvers =
        [
            null,
            _ => throw new InvalidOperationException("simulated resolver failure"),
            _ => Task.FromResult<FlowGroupResolutionResult?>(null),
            _ => Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult())
        ];

        foreach (Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolver in resolvers)
        {
            PathApiConn apiConnection = new();
            RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [], apiConnection, resolver, kDefaultLimit);

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.Empty);
                Assert.That(result.Outcome, Is.EqualTo(RoutingPathAnalysisOutcome.GroupsUnresolved));
                Assert.That(result.Devices, Is.Empty);
                Assert.That(result.IncompleteMessage(new SimulatedUserConfig()), Is.EqualTo("Groups unresolved"));
            });
        }
    }

    /// <summary>
    /// Verifies a catalog group read without members gives no path but leaves the result complete, with the paths of
    /// the other sources analyzed.
    /// </summary>
    [Test]
    public async Task GetAllDevices_CatalogGroupWithoutMembers_AnalyzesTheOtherPathsAndIsComplete()
    {
        PathApiConn apiConnection = new();
        WfReqTask accessTask = AccessTask(
            Element(ElemFieldType.source, "10.1.0.1"),
            new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "empty-role", Cidr = null },
            Element(ElemFieldType.destination, "10.2.0.1"));

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [], apiConnection,
            _ => Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult
            {
                NetworkGroups = [new FlowNetworkGroupResolution { Id = 5, Name = "empty-role", Members = [] }]
            }), kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.AnalyzedPairs, Is.EqualTo(kSinglePair));
            Assert.That(result.IsComplete, Is.True);
        });
    }

    /// <summary>
    /// Verifies two catalog groups of 100 addresses each, 10,000 paths, are not analyzed: no query is sent, and the
    /// result is marked incomplete instead of being an empty gateway list.
    /// </summary>
    [Test]
    public async Task GetAllDevices_TwoLargeCatalogGroups_AnalyzesNoPathAndIsIncomplete()
    {
        PathApiConn apiConnection = new();
        WfReqTask accessTask = AccessTask(
            new WfReqElement { Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = 41, GroupName = "sources", Cidr = null },
            new WfReqElement { Field = ElemFieldType.destination.ToString(), FlowNetworkGroupId = 42, GroupName = "destinations", Cidr = null });

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(accessTask, [], apiConnection, parameters =>
            Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult
            {
                NetworkGroups = [.. parameters.NetworkGroupIds.Select(id => CatalogGroup(id, id == 41 ? "10.1.0" : "10.2.0", 100))]
            }), kDefaultLimit);

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.Queries, Is.Empty);
            Assert.That(result.IsComplete, Is.False);
            Assert.That(result.Outcome, Is.EqualTo(RoutingPathAnalysisOutcome.TooManyPaths));
            Assert.That(result.PathCount, Is.EqualTo(10_000));
            Assert.That(result.Devices, Is.Empty);
        });
    }

    /// <summary>Verifies the limit counts distinct pairs: as many paths as configured are all analyzed, each once.</summary>
    [Test]
    public async Task GetAllDevices_AsManyDistinctPathsAsConfigured_AnalyzesEachOnce()
    {
        PathApiConn apiConnection = new();
        apiConnection.DevicesBySource["10.1.0.1"] = [kCore];
        List<WfReqElement> elements =
        [
            .. Addresses(ElemFieldType.source, "10.1.0", 3),
            .. Addresses(ElemFieldType.source, "10.1.0", 3),
            .. Addresses(ElemFieldType.destination, "10.2.0", 2)
        ];

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, 6);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsComplete, Is.True);
            Assert.That(result.PathCount, Is.EqualTo(6));
            Assert.That(result.MaxPathCount, Is.EqualTo(6));
            Assert.That(apiConnection.Queries, Has.Count.EqualTo(6));
            Assert.That(result.Devices, Is.EqualTo(new List<Device> { kCore }));
        });
    }

    /// <summary>Verifies one distinct path more than configured is not analyzed at all.</summary>
    [Test]
    public async Task GetAllDevices_OnePathMoreThanConfigured_AnalyzesNone()
    {
        PathApiConn apiConnection = new();
        List<WfReqElement> elements = [.. Addresses(ElemFieldType.source, "10.1.0", 7), Element(ElemFieldType.destination, "10.2.0.1")];

        RoutingPathAnalysisResult result = await RoutingBasedPathAnalyzer.GetAllDevices(elements, apiConnection, 6);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsComplete, Is.False);
            Assert.That(result.PathCount, Is.EqualTo(7));
            Assert.That(result.MaxPathCount, Is.EqualTo(6));
            Assert.That(apiConnection.Queries, Is.Empty);
        });
    }

    /// <summary>Verifies a configured limit below 1 is taken as 1: a single path is still analyzed.</summary>
    [TestCase(0)]
    [TestCase(-5)]
    public async Task GetAllDevices_LimitBelowOne_AnalyzesASinglePath(int limit)
    {
        PathApiConn single = new();
        PathApiConn two = new();

        RoutingPathAnalysisResult singleResult = await RoutingBasedPathAnalyzer.GetAllDevices(
            [Element(ElemFieldType.source, "10.1.0.1"), Element(ElemFieldType.destination, "10.2.0.1")], single, limit);
        RoutingPathAnalysisResult twoResult = await RoutingBasedPathAnalyzer.GetAllDevices(
            [.. Addresses(ElemFieldType.source, "10.1.0", 2), Element(ElemFieldType.destination, "10.2.0.1")], two, limit);

        Assert.Multiple(() =>
        {
            Assert.That(singleResult.IsComplete, Is.True);
            Assert.That(single.AnalyzedPairs, Is.EqualTo(kSinglePair));
            Assert.That(twoResult.IsComplete, Is.False);
            Assert.That(twoResult.MaxPathCount, Is.EqualTo(1));
            Assert.That(two.Queries, Is.Empty);
        });
    }

    /// <summary>Verifies an incomplete result tells why, in the user's language, and a complete one has no message.</summary>
    [Test]
    public void IncompleteMessage_NamesThePathCountAndTheLimit()
    {
        SimulatedUserConfig userConfig = new();

        Assert.Multiple(() =>
        {
            Assert.That(RoutingPathAnalysisResult.TooManyPaths(10_000, 250).IncompleteMessage(userConfig),
                Is.EqualTo($"Too many paths: {10_000}, at most {250}"));
            Assert.That(RoutingPathAnalysisResult.PathsFailed([kCore], 4, 3, 250).IncompleteMessage(userConfig),
                Is.EqualTo("Failed paths: 3 of 4"));
            Assert.That(RoutingPathAnalysisResult.Complete([kCore], 1, 250).IncompleteMessage(userConfig), Is.Empty);
        });
    }

    private static IEnumerable<WfReqElement> Addresses(ElemFieldType field, string prefix, int count)
    {
        return Enumerable.Range(0, count).Select(index => Element(field, Address(prefix, index)));
    }

    private static string Address(string prefix, int index)
    {
        return $"{prefix[..prefix.LastIndexOf('.')]}.{int.Parse(prefix[(prefix.LastIndexOf('.') + 1)..]) + index / 254}.{index % 254 + 1}";
    }

    private static FlowNetworkGroupResolution CatalogGroup(long id, string prefix, int memberCount)
    {
        return new FlowNetworkGroupResolution
        {
            Id = id,
            Name = $"group-{id}",
            Members = [.. Enumerable.Range(0, memberCount).Select(index => new FlowNetworkMemberResolution
            {
                IpStart = Address(prefix, index),
                IpEnd = Address(prefix, index)
            })]
        };
    }

    private static WfReqElement Element(ElemFieldType field, string address)
    {
        return new WfReqElement { Field = field.ToString(), Cidr = new Cidr(address) };
    }

    private static WfReqTask AccessTask(params WfReqElement[] elements)
    {
        return new WfReqTask { Id = 1, TaskType = WfTaskType.access.ToString(), Elements = [.. elements] };
    }

    private static WfReqTask GroupTask(long id, string groupName, params (string Address, RequestAction Action)[] members)
    {
        WfReqTask task = new()
        {
            Id = id,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [.. members.Select(member => new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                Cidr = new Cidr(member.Address),
                GroupName = groupName,
                RequestAction = member.Action.ToString()
            })]
        };
        task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
        return task;
    }

    /// <summary>
    /// Records every analyzed path and answers with the devices configured for its source address.
    /// </summary>
    private sealed class PathApiConn : SimulatedApiConnection
    {
        public List<string> Queries { get; } = [];

        public List<(string Source, string Destination)> AnalyzedPairs { get; } = [];

        public Dictionary<string, List<Device>> DevicesBySource { get; } = [];

        public string? FailingSource { get; init; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            string source = variables?.GetType().GetProperty("src")?.GetValue(variables)?.ToString() ?? string.Empty;
            string destination = variables?.GetType().GetProperty("dst")?.GetValue(variables)?.ToString() ?? string.Empty;
            AnalyzedPairs.Add((source, destination));
            if (source == FailingSource)
            {
                throw new InvalidOperationException("simulated query failure");
            }

            List<Device> devices = DevicesBySource.GetValueOrDefault(source) ?? [];
            return Task.FromResult((QueryResponseType)(object)devices);
        }
    }
}
