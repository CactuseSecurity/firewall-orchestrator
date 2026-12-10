using FWO.Compliance.RulePositioning.CheckPoint;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using FWO.Services.RulePositioning.Blocks;
using FWO.Services.RulePositioning.CheckPoint;
using NUnit.Framework;
using RulebaseGraphReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Services.RulePositioning.RulebaseGraphReadValue,
    FWO.Services.RulePositioning.RulebaseGraphReadFailureCategory>;
using CheckPointGraphRecipeSelectionResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Services.RulePositioning.Blocks.PositioningRecipe<FWO.Data.RulePositioning.CheckPoint.CheckPointPositioningContext,
        FWO.Services.RulePositioning.CheckPoint.CheckPointBlockValue>,
    FWO.Compliance.RulePositioning.CheckPoint.CheckPointGraphRecipeSelectionFailureCategory>;

namespace FWO.Test;

[TestFixture]
internal class CheckPointGraphPositioningTest
{
    private const int kManagementId = 101;
    private const int kGatewayId = 201;
    private const string kLayerUid = "initial-layer";
    private const ProvisioningPositioningAlgorithm kAppSection = ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection;
    private const ProvisioningPositioningAlgorithm kDistinguishCommonServices =
        ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices;

    [TestCase(ProvisioningPositioningAlgorithm.Undefined)]
    [TestCase(ProvisioningPositioningAlgorithm.CheckPointInlineLayerPerZonePair)]
    [TestCase(ProvisioningPositioningAlgorithm.FortinetEndOfZone)]
    [TestCase(ProvisioningPositioningAlgorithm.AllowCategoryEndOfAppSectionDistinguishCommonServices)]
    [TestCase(ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)]
    [TestCase(ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices)]
    [TestCase((ProvisioningPositioningAlgorithm)999)]
    public void Catalog_RejectsEveryUnsupportedAlgorithm(ProvisioningPositioningAlgorithm algorithm)
    {
        CheckPointGraphPositioningRecipeCatalog catalog = new();

        CheckPointGraphRecipeSelectionResult result = catalog.SelectRecipe(algorithm, new(null, false));

        Assert.Multiple(() =>
        {
            Assert.That(catalog.SupportsAlgorithm(algorithm), Is.False);
            Assert.That(result.TryGetFailure(out CheckPointGraphRecipeSelectionFailureCategory failure), Is.True);
            Assert.That(failure, Is.EqualTo(CheckPointGraphRecipeSelectionFailureCategory.NoMatchingRecipe));
        });
    }

    [TestCase(kAppSection, false, "APP  42")]
    [TestCase(kAppSection, true, "APP  42")]
    [TestCase(kDistinguishCommonServices, false, "APP  42")]
    [TestCase(kDistinguishCommonServices, true, "COMSVC APP  42")]
    public void Catalog_ReturnsFreshAppSectionRecipe(
        ProvisioningPositioningAlgorithm algorithm,
        bool commonService,
        string expectedTarget)
    {
        CheckPointGraphPositioningRecipeCatalog catalog = new();
        CheckPointGraphPositioningRecipeInput input = new("  App  42  ", commonService);

        Assert.That(catalog.SupportsAlgorithm(algorithm), Is.True);
        Assert.That(catalog.SelectRecipe(algorithm, input)
            .TryGetValue(out PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>? first), Is.True);
        Assert.That(catalog.SelectRecipe(algorithm, input)
            .TryGetValue(out PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>? second), Is.True);

        EndOfBlockAvoidingTrailingDropRules root = (EndOfBlockAvoidingTrailingDropRules)first!.Root;
        CheckPointCrossLayerSectionScopeBlock scope = (CheckPointCrossLayerSectionScopeBlock)root.Children.Single();
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(scope.Selector.Mode, Is.EqualTo(CheckPointSectionSelectionMode.NormalizedName));
            Assert.That(scope.Selector.Value, Is.EqualTo(expectedTarget));
        });
    }

    [Test]
    public void Catalog_RejectsBlankAppId(
        [Values(kAppSection, kDistinguishCommonServices)] ProvisioningPositioningAlgorithm algorithm,
        [Values(null, "", " \t ")] string? appId)
    {
        CheckPointGraphPositioningRecipeCatalog catalog = new();

        CheckPointGraphRecipeSelectionResult result = catalog.SelectRecipe(algorithm, new(appId, true));

        Assert.Multiple(() =>
        {
            Assert.That(result.FailureCategory, Is.EqualTo(CheckPointGraphRecipeSelectionFailureCategory.InvalidInput));
            Assert.That(result.Value, Is.Null);
        });
    }

    [Test]
    public void Catalog_ReturnsFreshExactEndOfInitialLayerRecipe()
    {
        CheckPointGraphPositioningRecipeCatalog catalog = new();
        CheckPointGraphPositioningRecipeInput input = new(null, false);

        Assert.That(catalog.SelectRecipe(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, input)
            .TryGetValue(out PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>? first), Is.True);
        Assert.That(catalog.SelectRecipe(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, input)
            .TryGetValue(out PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>? second), Is.True);

        EndOfBlock root = (EndOfBlock)first!.Root;
        CheckPointLayerScopeBlock layer = (CheckPointLayerScopeBlock)root.Children.Single();
        Assert.Multiple(() =>
        {
            Assert.That(catalog.SupportsAlgorithm(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase), Is.True);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(layer.Selector.Mode, Is.EqualTo(CheckPointLayerSelectionMode.InitialLayer));
            Assert.That(layer.Selector.Value, Is.Null);
        });
    }

    [TestCase(false, CheckPointPositionAnchorKind.Bottom, null)]
    [TestCase(true, CheckPointPositionAnchorKind.Below, "last-rule")]
    public async Task Strategy_CalculatesEndOfInitialLayer(
        bool populated,
        CheckPointPositionAnchorKind expectedAnchor,
        string? expectedRuleUid)
    {
        RecordingGraphReader reader = new(Snapshot(populated));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningContext context = Context();
        context.ParentRequestTask.AdditionalInfo = "malformed legacy metadata";

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        CheckPointRulePosition position = (CheckPointRulePosition)((RulePositioningSuccess)result).Position;
        Assert.Multiple(() =>
        {
            Assert.That(reader.CallCount, Is.EqualTo(1));
            Assert.That(reader.ManagementId, Is.EqualTo(kManagementId));
            Assert.That(reader.GatewayId, Is.EqualTo(kGatewayId));
            Assert.That(position.LayerUid, Is.EqualTo(kLayerUid));
            Assert.That(position.AnchorKind, Is.EqualTo(expectedAnchor));
            Assert.That(position.AnchorRuleUid, Is.EqualTo(expectedRuleUid));
            Assert.That(position.PositioningAlgorithm,
                Is.EqualTo(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase));
        });
    }

    [TestCase(kAppSection, "", kLayerUid, CheckPointPositionAnchorKind.Bottom, "plain", null)]
    [TestCase(kAppSection, "accept", kLayerUid, CheckPointPositionAnchorKind.Bottom, "plain", null)]
    [TestCase(kAppSection, "accept,drop", kLayerUid, CheckPointPositionAnchorKind.Above, null, "plain-rule-2")]
    [TestCase(kAppSection, "allow,deny,reject", kLayerUid, CheckPointPositionAnchorKind.Above, null, "plain-rule-2")]
    [TestCase(kAppSection, "deny,reject", kLayerUid, CheckPointPositionAnchorKind.Above, null, "plain-rule-1")]
    [TestCase(kAppSection, "drop,accept", kLayerUid, CheckPointPositionAnchorKind.Bottom, "plain", null)]
    [TestCase(kDistinguishCommonServices, "", "second-layer", CheckPointPositionAnchorKind.Bottom, "common", null)]
    [TestCase(kDistinguishCommonServices, "accept", "second-layer", CheckPointPositionAnchorKind.Bottom, "common", null)]
    [TestCase(kDistinguishCommonServices, "accept,drop", "second-layer", CheckPointPositionAnchorKind.Above, null, "common-rule-2")]
    [TestCase(kDistinguishCommonServices, "allow,deny,reject", "second-layer", CheckPointPositionAnchorKind.Above, null, "common-rule-2")]
    [TestCase(kDistinguishCommonServices, "deny,reject", "second-layer", CheckPointPositionAnchorKind.Above, null, "common-rule-1")]
    [TestCase(kDistinguishCommonServices, "drop,accept", "second-layer", CheckPointPositionAnchorKind.Bottom, "common", null)]
    public async Task Strategy_PlacesAtEndOfSelectedAppSection(
        ProvisioningPositioningAlgorithm algorithm,
        string actions,
        string expectedLayerUid,
        CheckPointPositionAnchorKind expectedAnchor,
        string? expectedSectionUid,
        string? expectedRuleUid)
    {
        RecordingGraphReader reader = new(AppSectionSnapshot(actions));
        CheckPointGraphRulePositioningStrategy strategy = new(reader, new CheckPointGraphPositioningRecipeCatalog());
        RulePositioningContext context = Context(algorithm, "  App-42  ");
        context.ParentRequestTask.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, bool.TrueString);

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        CheckPointRulePosition position = (CheckPointRulePosition)((RulePositioningSuccess)result).Position;
        Assert.Multiple(() =>
        {
            Assert.That(position.LayerUid, Is.EqualTo(expectedLayerUid));
            Assert.That(position.SectionUid, Is.EqualTo(expectedSectionUid));
            Assert.That(position.AnchorKind, Is.EqualTo(expectedAnchor));
            Assert.That(position.AnchorRuleUid, Is.EqualTo(expectedRuleUid));
            Assert.That(position.PositioningAlgorithm, Is.EqualTo(algorithm));
            Assert.That(reader.CallCount, Is.EqualTo(1));
        });
    }

    [TestCase(null)]
    [TestCase("""{"IsCommonServiceRule":"False"}""")]
    [TestCase("""{"IsCommonServiceRule":"not a boolean"}""")]
    [TestCase("""{"IsCommonServiceRule":42}""")]
    [TestCase("malformed legacy metadata")]
    public async Task Strategy_SelectsPlainSectionForFalseMissingOrMalformedMarker(string? metadata)
    {
        RecordingGraphReader reader = new(AppSectionSnapshot());
        CheckPointGraphRulePositioningStrategy strategy = new(reader, new CheckPointGraphPositioningRecipeCatalog());
        RulePositioningContext context = Context(kDistinguishCommonServices, "  App-42  ");
        context.ParentRequestTask.AdditionalInfo = metadata;

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        CheckPointRulePosition position = (CheckPointRulePosition)((RulePositioningSuccess)result).Position;
        Assert.That(position.SectionUid, Is.EqualTo("plain"));
    }

    private static IEnumerable<string?[]> InvalidOwnerAppIds =>
        [[], ["App-42", "App-42"], [null], [""], [" \t "]];

    [Test]
    public async Task Strategy_RequiresExactlyOneExternalAppIdBeforeReadingGraph(
        [Values(kAppSection, kDistinguishCommonServices)] ProvisioningPositioningAlgorithm algorithm,
        [ValueSource(nameof(InvalidOwnerAppIds))] string?[] appIds)
    {
        RecordingGraphReader reader = new(AppSectionSnapshot());
        CheckPointGraphRulePositioningStrategy strategy = new(reader, new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningResult result = await strategy.CalculateAsync(Context(algorithm, appIds), CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningFailure>());
        Assert.Multiple(() =>
        {
            Assert.That(((RulePositioningFailure)result).Category, Is.EqualTo(RulePositioningFailureCategory.InvalidInput));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    [TestCase(kAppSection, "other", "ComSvc App-42", PositioningBlockFailureCategory.ScopeNotFound,
        "The requested positioning scope was not found.")]
    [TestCase(kAppSection, "app-42", " APP-42 ", PositioningBlockFailureCategory.ScopeAmbiguous,
        "The requested positioning scope is ambiguous.")]
    [TestCase(kDistinguishCommonServices, "App-42", "other", PositioningBlockFailureCategory.ScopeNotFound,
        "The requested positioning scope was not found.")]
    [TestCase(kDistinguishCommonServices, "ComSvc App-42", " COMSVC app-42 ", PositioningBlockFailureCategory.ScopeAmbiguous,
        "The requested positioning scope is ambiguous.")]
    public async Task Strategy_RejectsMissingOrAmbiguousAppSection(
        ProvisioningPositioningAlgorithm algorithm,
        string firstName,
        string secondName,
        PositioningBlockFailureCategory cause,
        string diagnostic)
    {
        RecordingGraphReader reader = new(AppSectionSnapshot(firstName: firstName, secondName: secondName));
        CheckPointGraphRulePositioningStrategy strategy = new(reader, new CheckPointGraphPositioningRecipeCatalog());
        RulePositioningContext context = Context(algorithm, "App-42");
        context.ParentRequestTask.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, bool.TrueString);

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningFailure>());
        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(RulePositioningFailureCategory.CalculationFailed));
            Assert.That(failure.TechnicalDiagnostic, Is.EqualTo(
                $"graph recipe execution / {CheckPointCrossLayerSectionScopeBlock.kKind} / {cause}: {diagnostic}"));
        });
    }

    [Test]
    public async Task Strategy_RejectsUnsupportedTargetWithoutReadingGraph()
    {
        RecordingGraphReader reader = new(Snapshot(false));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());
        RulePositioningContext context = Context();
        context.TargetGateway.DeviceType.Id = 13;

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(((RulePositioningFailure)result).Category,
                Is.EqualTo(RulePositioningFailureCategory.PositioningMethodNotImplemented));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task Strategy_MapsMissingInitialLayerToCalculationFailure()
    {
        Rulebase layer = Layer([]);
        RecordingGraphReader reader = new(new RulebaseGraphSnapshot(kManagementId, kGatewayId, [layer], []));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningResult result = await strategy.CalculateAsync(Context(), CancellationToken.None);

        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(RulePositioningFailureCategory.CalculationFailed));
            Assert.That(failure.TechnicalDiagnostic, Does.Contain(
                $"{CheckPointLayerScopeBlock.kKind} / {nameof(PositioningBlockFailureCategory.InvalidSnapshot)}"));
        });
    }

    [Test]
    public async Task Strategy_RejectsInvalidContextBeforeReadingGraph()
    {
        RecordingGraphReader reader = new(Snapshot(false));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningResult result = await strategy.CalculateAsync(null!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(((RulePositioningFailure)result).Category,
                Is.EqualTo(RulePositioningFailureCategory.InvalidInput));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task Strategy_RequiresImplementationTaskForDirectInvocation()
    {
        RecordingGraphReader reader = new(Snapshot(false));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());
        RulePositioningContext context = Context() with { ImplementationTask = null! };

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(((RulePositioningFailure)result).Category,
            Is.EqualTo(RulePositioningFailureCategory.InvalidInput));
        Assert.That(reader.CallCount, Is.Zero);
    }

    [TestCase(RulebaseGraphReadFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(RulebaseGraphReadFailureCategory.ScopeMismatch, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(RulebaseGraphReadFailureCategory.InvalidGraphData, RulePositioningFailureCategory.CalculationFailed)]
    public async Task Strategy_MapsGraphFailures(
        RulebaseGraphReadFailureCategory graphCategory,
        RulePositioningFailureCategory expectedCategory)
    {
        RecordingGraphReader reader = new(RulebaseGraphReadResult.Failure(graphCategory));
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningResult result = await strategy.CalculateAsync(Context(), CancellationToken.None);

        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(expectedCategory));
            Assert.That(failure.TechnicalDiagnostic,
                Is.EqualTo($"rulebase graph / {graphCategory}: {graphCategory.GetDiagnostic()}"));
        });
    }

    [TestCase(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, CheckPointGraphRecipeSelectionFailureCategory.NoMatchingRecipe,
        RulePositioningFailureCategory.PositioningMethodNotImplemented, "No graph-only Check Point positioning recipe matches the selected algorithm.", null, false)]
    [TestCase(kAppSection, CheckPointGraphRecipeSelectionFailureCategory.InvalidRecipe,
        RulePositioningFailureCategory.ConfigurationInvalid, "The graph-only Check Point positioning recipe is invalid.", "App-42", true)]
    [TestCase(kDistinguishCommonServices, CheckPointGraphRecipeSelectionFailureCategory.InvalidInput,
        RulePositioningFailureCategory.InvalidInput, "The graph-only Check Point positioning recipe input is invalid.", "App-42", true)]
    public async Task Strategy_MapsCatalogFailures(
        ProvisioningPositioningAlgorithm algorithm,
        CheckPointGraphRecipeSelectionFailureCategory catalogCategory,
        RulePositioningFailureCategory expectedCategory,
        string diagnostic,
        string? expectedAppId,
        bool expectedMarker)
    {
        RecordingGraphReader reader = new(Snapshot(false));
        FailingCatalog catalog = new(catalogCategory);
        CheckPointGraphRulePositioningStrategy strategy = new(reader, catalog);
        RulePositioningContext context = Context(algorithm, "  App-42  ");
        context.ParentRequestTask.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, bool.TrueString);

        RulePositioningResult result = await strategy.CalculateAsync(context, CancellationToken.None);

        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(expectedCategory));
            Assert.That(failure.TechnicalDiagnostic, Is.EqualTo($"graph recipe selection / {catalogCategory}: {diagnostic}"));
            Assert.That(catalog.Input?.AppId, Is.EqualTo(expectedAppId));
            Assert.That(catalog.Input?.IsCommonServiceRule, Is.EqualTo(expectedMarker));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    [Test]
    public void Strategy_PropagatesCallerCancellation()
    {
        CheckPointGraphRulePositioningStrategy strategy = new(
            new RecordingGraphReader(Snapshot(false)),
            new CheckPointGraphPositioningRecipeCatalog());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(() =>
            strategy.CalculateAsync(Context(), cancellation.Token));
    }

    [Test]
    public async Task Strategy_MapsUnexpectedGraphExceptionToCalculationFailure()
    {
        RecordingGraphReader reader = new(Snapshot(false))
        {
            Exception = new InvalidOperationException("sensitive graph failure")
        };
        CheckPointGraphRulePositioningStrategy strategy = new(
            reader,
            new CheckPointGraphPositioningRecipeCatalog());

        RulePositioningResult result = await strategy.CalculateAsync(Context(), CancellationToken.None);

        Assert.That(((RulePositioningFailure)result).Category,
            Is.EqualTo(RulePositioningFailureCategory.CalculationFailed));
    }

    private static RulePositioningContext Context(
        ProvisioningPositioningAlgorithm algorithm = ProvisioningPositioningAlgorithm.DefaultEndOfRulebase,
        params string?[] appIds)
    {
        Management management = new()
        {
            Id = kManagementId,
            DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x" }
        };
        Device gateway = new()
        {
            Id = kGatewayId,
            DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x" },
            Management = management
        };
        WfReqTask requestTask = new()
        {
            Id = 301,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString(),
            ManagementId = kManagementId,
            OnManagement = management,
            Owners = [.. appIds.Select((appId, index) => new FwoOwnerDataHelper
            {
                Owner = new FwoOwner { Id = 501 + index, ExtAppId = appId }
            })]
        };
        requestTask.SetDeviceList([kGatewayId]);
        return new RulePositioningContext(
            new WfImplTask
            {
                Id = 401,
                ReqTaskId = requestTask.Id,
                DeviceId = kGatewayId,
                TaskType = WfTaskType.access.ToString(),
                ImplAction = RequestAction.create.ToString()
            },
            requestTask,
            gateway,
            management,
            new GatewayDeviceSpecificSettings
            {
                PositioningAlgorithm = algorithm
            });
    }

    private static RulebaseGraphSnapshot Snapshot(bool populated)
    {
        List<Rule> rules = populated
            ? [new Rule { Id = 1001, MgmtId = kManagementId, RulebaseId = 901, Uid = "last-rule", RuleNumNumeric = 1 }]
            : [];
        Rulebase layer = Layer(rules);
        RulebaseLink initial = new()
        {
            GatewayId = kGatewayId,
            NextRulebaseId = (int)layer.Id,
            LinkType = RulebaseLinkTypes.Ordered,
            IsInitial = true
        };
        return new RulebaseGraphSnapshot(kManagementId, kGatewayId, [layer], [initial]);
    }

    private static Rulebase Layer(List<Rule> rules)
    {
        return new Rulebase
        {
            Id = 901,
            MgmtId = kManagementId,
            Uid = kLayerUid,
            Name = "Initial layer",
            Rules = [.. rules]
        };
    }

    private static RulebaseGraphSnapshot AppSectionSnapshot(
        string actions = "",
        string firstName = " aPp-42 ",
        string secondName = " ComSvc APP-42 ")
    {
        return new RulebaseGraphSnapshot(
            kManagementId,
            kGatewayId,
            [
                Layer([]),
                NodeWithActions(902, "plain", firstName, actions),
                NodeWithActions(903, "second-layer", "Second layer", ""),
                NodeWithActions(904, "common", secondName, actions)
            ],
            [
                new() { GatewayId = kGatewayId, NextRulebaseId = 901, LinkType = RulebaseLinkTypes.Ordered, IsInitial = true },
                new() { GatewayId = kGatewayId, FromRulebaseId = 901, NextRulebaseId = 902, LinkType = RulebaseLinkTypes.Concatenated, IsSection = true },
                new() { GatewayId = kGatewayId, FromRulebaseId = 901, NextRulebaseId = 903, LinkType = RulebaseLinkTypes.Ordered },
                new() { GatewayId = kGatewayId, FromRulebaseId = 903, NextRulebaseId = 904, LinkType = RulebaseLinkTypes.Concatenated, IsSection = true }
            ]);
    }

    private static Rulebase NodeWithActions(int id, string uid, string name, string actions) =>
        new()
        {
            Id = id,
            MgmtId = kManagementId,
            Uid = uid,
            Name = name,
            Rules = [.. actions.Split(',', StringSplitOptions.RemoveEmptyEntries).Select((action, index) => new Rule
            {
                Id = id * 10 + index,
                MgmtId = kManagementId,
                RulebaseId = id,
                Uid = $"{uid}-rule-{index + 1}",
                RuleNumNumeric = index + 1,
                Action = action
            })]
        };

    private sealed class RecordingGraphReader : IRulebaseGraphSnapshotReader
    {
        private readonly RulebaseGraphReadResult result;

        public int CallCount { get; private set; }
        public int ManagementId { get; private set; }
        public int GatewayId { get; private set; }
        public Exception? Exception { get; set; }

        public RecordingGraphReader(RulebaseGraphSnapshot snapshot)
            : this(RulebaseGraphReadResult.Success(new RulebaseGraphReadValue(snapshot, 1)))
        { }

        public RecordingGraphReader(RulebaseGraphReadResult result)
        {
            this.result = result;
        }

        public Task<RulebaseGraphReadResult> ReadAsync(
            int managementId,
            int gatewayId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            ManagementId = managementId;
            GatewayId = gatewayId;
            if (Exception != null)
            {
                throw Exception;
            }
            return Task.FromResult(result);
        }
    }

    private sealed class FailingCatalog(CheckPointGraphRecipeSelectionFailureCategory category)
        : ICheckPointGraphPositioningRecipeCatalog
    {
        public CheckPointGraphPositioningRecipeInput? Input { get; private set; }

        public bool SupportsAlgorithm(ProvisioningPositioningAlgorithm positioningAlgorithm) => true;

        public CheckPointGraphRecipeSelectionResult SelectRecipe(
            ProvisioningPositioningAlgorithm positioningAlgorithm,
            CheckPointGraphPositioningRecipeInput input)
        {
            Input = input;
            return CheckPointGraphRecipeSelectionResult.Failure(category);
        }
    }
}
