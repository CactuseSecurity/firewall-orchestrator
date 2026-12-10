using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning.Blocks;
using FWO.Services.RulePositioning.CheckPoint;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class CheckPointStructuralBlocksTest
{
    private const int kManagementId = 10;
    private const int kGatewayId = 20;
    private const ProvisioningPositioningAlgorithm kAlgorithm =
        ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection;
    private static readonly string[] kExpectedScopeRole = ["check-point.scope"];

    [TestCase(CheckPointLayerSelectionMode.InitialLayer, null, "layer-initial")]
    [TestCase(CheckPointLayerSelectionMode.ExactName, "Inline", "layer-inline")]
    [TestCase(CheckPointLayerSelectionMode.Uid, "layer-inline", "layer-inline")]
    public async Task LayerScope_SelectsByConfiguredMode(
        CheckPointLayerSelectionMode mode,
        string? value,
        string expectedUid)
    {
        CheckPointLayerSelector selector = mode switch
        {
            CheckPointLayerSelectionMode.InitialLayer => CheckPointLayerSelector.InitialLayer(),
            CheckPointLayerSelectionMode.ExactName => CheckPointLayerSelector.ByExactName(value!),
            _ => CheckPointLayerSelector.ByUid(value!)
        };

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(
            new CheckPointLayerScopeBlock(selector),
            StandardContext());

        Assert.That(SuccessScope(result).Layer.Uid, Is.EqualTo(expectedUid));
    }

    [Test]
    public async Task LayerName_MatchesExactlyWithOrdinalComparison()
    {
        CheckPointPositioningContext context = StandardContext();

        PositioningBlockResult<CheckPointBlockValue> wrongCase = await Execute(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByExactName("network")),
            context);
        PositioningBlockResult<CheckPointBlockValue> exact = await Execute(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByExactName("Network")),
            context);

        AssertFailure(wrongCase, PositioningBlockFailureCategory.ScopeNotFound, CheckPointLayerScopeBlock.kKind);
        Assert.That(SuccessScope(exact).Layer.Uid, Is.EqualTo("layer-initial"));
    }

    [Test]
    public async Task LayerScope_ReturnsMissingAndAmbiguousFailures()
    {
        Rulebase first = StructuralRulebase(1, "layer-1", "Duplicate");
        Rulebase second = StructuralRulebase(2, "layer-2", "Duplicate");
        CheckPointPositioningContext context = Context(Snapshot(
            [first, second],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                Link(1, null, 2, RulebaseLinkTypes.Ordered)
            ]));

        PositioningBlockResult<CheckPointBlockValue> missing = await Execute(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByUid("missing")),
            context);
        PositioningBlockResult<CheckPointBlockValue> ambiguous = await Execute(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByExactName("Duplicate")),
            context);

        AssertFailure(missing, PositioningBlockFailureCategory.ScopeNotFound, CheckPointLayerScopeBlock.kKind);
        AssertFailure(ambiguous, PositioningBlockFailureCategory.ScopeAmbiguous, CheckPointLayerScopeBlock.kKind);
    }

    [TestCase(CheckPointSectionSelectionMode.ExactName, "Applications", "section-app")]
    [TestCase(CheckPointSectionSelectionMode.Uid, "section-app", "section-app")]
    public async Task SectionScope_SelectsWithinParentLayer(
        CheckPointSectionSelectionMode mode,
        string value,
        string expectedUid)
    {
        CheckPointSectionSelector selector = mode == CheckPointSectionSelectionMode.ExactName
            ? CheckPointSectionSelector.ByExactName(value)
            : CheckPointSectionSelector.ByUid(value);
        CheckPointSectionScopeBlock block = new(InitialLayer(), selector);

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(block, StandardContext());

        Assert.That(SuccessScope(result).Section!.Uid, Is.EqualTo(expectedUid));
    }

    [TestCase("Applications", "layer-initial", "section-app")]
    [TestCase("Inline section", "layer-inline", "inline-section")]
    public async Task CrossLayerSectionScope_SelectsInitialOrInlineSection(
        string name,
        string layerUid,
        string sectionUid)
    {
        CheckPointRulePosition position = await ExecutePosition(
            new BeginningOfBlock(CrossLayerSection(name)),
            StandardContext());

        AssertPosition(position, layerUid, CheckPointPositionAnchorKind.Top, null, sectionUid, name);
    }

    [TestCase(RulebaseLinkTypes.Ordered)]
    [TestCase(RulebaseLinkTypes.Domain)]
    public async Task CrossLayerSectionScope_SelectsSectionInFollowingLayer(int linkType)
    {
        CheckPointRulePosition position = await ExecutePosition(
            new BeginningOfBlock(CrossLayerSection("Applications")),
            TwoLayerSectionContext(linkType, "Unrelated", "Applications"));

        AssertPosition(position, "layer-second", CheckPointPositionAnchorKind.Top, null, "section-second", "Applications");
    }

    [Test]
    public async Task CrossLayerSectionScope_IgnoresOuterWhitespaceAndCase()
    {
        CheckPointRulePosition position = await ExecutePosition(
            new BeginningOfBlock(CrossLayerSection("  aPpLiCaTiOnS  ")),
            TwoLayerSectionContext(RulebaseLinkTypes.Ordered, "Unrelated", "\tApplications "));

        AssertPosition(position, "layer-second", CheckPointPositionAnchorKind.Top, null, "section-second", "\tApplications ");
    }

    [TestCase("Inline  section")]
    [TestCase("Missing")]
    public async Task CrossLayerSectionScope_ReturnsNotFoundForUnmatchedName(string name)
    {
        PositioningBlockResult<CheckPointBlockValue> result = await Execute(CrossLayerSection(name), StandardContext());

        AssertFailure(result, PositioningBlockFailureCategory.ScopeNotFound, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [Test]
    public async Task CrossLayerSectionScope_RejectsMultipleMatchesInOneLocalLayer()
    {
        CheckPointPositioningContext context = Context(Snapshot(
            [
                StructuralRulebase(1, "layer", "Access"),
                StructuralRulebase(2, "section-first", "Applications"),
                StructuralRulebase(3, "section-second", " applications ")
            ],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2),
                SectionLink(2, 3)
            ]));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(CrossLayerSection("Applications"), context);

        AssertFailure(result, PositioningBlockFailureCategory.ScopeAmbiguous, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [Test]
    public async Task CrossLayerSectionScope_RejectsMatchesAcrossLocalLayers()
    {
        CheckPointPositioningContext context =
            TwoLayerSectionContext(RulebaseLinkTypes.Domain, "Applications", "Applications");

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(CrossLayerSection("Applications"), context);

        AssertFailure(result, PositioningBlockFailureCategory.ScopeAmbiguous, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [TestCase(true, false, "layer-second", "section-second")]
    [TestCase(false, true, "layer-first", "section-first")]
    public async Task CrossLayerSectionScope_IgnoresGlobalMatchesWhenOneLocalSectionMatches(
        bool firstGlobal,
        bool secondGlobal,
        string expectedLayerUid,
        string expectedSectionUid)
    {
        CheckPointPositioningContext context = TwoLayerSectionContext(
            RulebaseLinkTypes.Ordered, "Applications", "Applications", firstGlobal, secondGlobal);

        CheckPointRulePosition position = await ExecutePosition(
            new BeginningOfBlock(CrossLayerSection("Applications")),
            context);

        AssertPosition(position, expectedLayerUid, CheckPointPositionAnchorKind.Top, null, expectedSectionUid, "Applications");
    }

    [Test]
    public async Task CrossLayerSectionScope_ReturnsNotFoundWhenOnlyGlobalSectionsMatch()
    {
        CheckPointPositioningContext context = TwoLayerSectionContext(
            RulebaseLinkTypes.Ordered, "Applications", "Unrelated", firstGlobal: true);

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(CrossLayerSection("Applications"), context);

        AssertFailure(result, PositioningBlockFailureCategory.ScopeNotFound, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [Test]
    public async Task CrossLayerSectionScope_RejectsUnexpectedChildValues()
    {
        CheckPointPositioningContext context = StandardContext();
        CheckPointScopeValue layer = SuccessScope(await Execute(InitialLayer(), context));

        PositioningBlockResult<CheckPointBlockValue> result =
            await CrossLayerSection("Applications").EvaluateAsync(context, [layer], CancellationToken.None);

        AssertFailure(result, PositioningBlockFailureCategory.InvalidRecipe, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [Test]
    public async Task CrossLayerSectionScope_RejectsSnapshotForAnotherGateway()
    {
        CheckPointPositioningContext context = Context(StandardSnapshot(), gatewayId: kGatewayId + 1);

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(CrossLayerSection("Applications"), context);

        AssertFailure(result, PositioningBlockFailureCategory.InvalidSnapshot, CheckPointCrossLayerSectionScopeBlock.kKind);
    }

    [Test]
    public void CrossLayerSectionScope_PropagatesCancellationBeforeEvaluation()
    {
        CheckPointCrossLayerSectionScopeBlock block = CrossLayerSection("Applications");
        CheckPointPositioningContext context = StandardContext();

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await block.EvaluateAsync(context, [], new CancellationToken(canceled: true)));
    }

    [Test]
    public void CrossLayerSectionScope_ObservesCancellationAfterChildValidation()
    {
        CheckPointCrossLayerSectionScopeBlock block = CrossLayerSection("Applications");
        CheckPointPositioningContext context = StandardContext();
        using CancellationTokenSource cancellation = new();
        IReadOnlyList<CheckPointBlockValue> childValues = new CancelOnChildCount(cancellation);

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await block.EvaluateAsync(context, childValues, cancellation.Token));
    }

    [Test]
    public void CrossLayerSectionScope_RejectsMissingSelector()
    {
        Assert.Throws<ArgumentNullException>(() => new CheckPointCrossLayerSectionScopeBlock(null!));
    }

    [TestCase(CheckPointSectionSelectionMode.ExactName)]
    [TestCase(CheckPointSectionSelectionMode.Uid)]
    public void CrossLayerSectionScope_RejectsNonNormalizedSelector(CheckPointSectionSelectionMode mode)
    {
        CheckPointSectionSelector selector = mode == CheckPointSectionSelectionMode.ExactName
            ? CheckPointSectionSelector.ByExactName("Applications")
            : CheckPointSectionSelector.ByUid("section-app");

        Assert.Throws<ArgumentException>(() => new CheckPointCrossLayerSectionScopeBlock(selector));
    }

    [Test]
    public async Task SectionScope_DoesNotFallBackToAnotherLayer()
    {
        CheckPointSectionScopeBlock block = new(
            InitialLayer(),
            CheckPointSectionSelector.ByUid("inline-section"));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(block, StandardContext());

        AssertFailure(result, PositioningBlockFailureCategory.ScopeNotFound, CheckPointSectionScopeBlock.kKind);
    }

    [Test]
    public async Task SectionName_ReturnsAmbiguousFailureAndUsesOrdinalMatching()
    {
        Rulebase layer = StructuralRulebase(1, "layer-1", "Network");
        Rulebase first = StructuralRulebase(2, "section-1", "Duplicate");
        Rulebase second = StructuralRulebase(3, "section-2", "Duplicate");
        CheckPointPositioningContext context = Context(Snapshot(
            [layer, first, second],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2),
                SectionLink(2, 3)
            ]));

        PositioningBlockResult<CheckPointBlockValue> ambiguous = await Execute(
            new CheckPointSectionScopeBlock(
                InitialLayer(),
                CheckPointSectionSelector.ByExactName("Duplicate")),
            context);
        PositioningBlockResult<CheckPointBlockValue> wrongCase = await Execute(
            new CheckPointSectionScopeBlock(
                InitialLayer(),
                CheckPointSectionSelector.ByExactName("duplicate")),
            context);

        AssertFailure(ambiguous, PositioningBlockFailureCategory.ScopeAmbiguous, CheckPointSectionScopeBlock.kKind);
        AssertFailure(wrongCase, PositioningBlockFailureCategory.ScopeNotFound, CheckPointSectionScopeBlock.kKind);
    }

    [Test]
    public async Task ParentFailure_PropagatesWithoutEvaluatingSection()
    {
        CheckPointSectionScopeBlock block = new(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByUid("missing")),
            CheckPointSectionSelector.ByUid("section-app"));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(block, StandardContext());

        AssertFailure(result, PositioningBlockFailureCategory.ScopeNotFound, CheckPointLayerScopeBlock.kKind);
    }

    [TestCase(true, CheckPointPositionAnchorKind.Above, "direct-first")]
    [TestCase(false, CheckPointPositionAnchorKind.Below, "direct-last")]
    public async Task LayerBoundary_UsesFirstAndLastRuleAcrossDirectRulesAndSections(
        bool beginning,
        CheckPointPositionAnchorKind expectedKind,
        string expectedRuleUid)
    {
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> root = beginning
            ? new BeginningOfBlock(InitialLayer())
            : new EndOfBlock(InitialLayer());

        CheckPointRulePosition position = await ExecutePosition(root, StandardContext());

        AssertPosition(position, "layer-initial", expectedKind, expectedRuleUid);
    }

    [TestCase("", CheckPointPositionAnchorKind.Bottom, null)]
    [TestCase("accept", CheckPointPositionAnchorKind.Below, "rule-1")]
    [TestCase("accept,drop,accept", CheckPointPositionAnchorKind.Below, "rule-3")]
    [TestCase("accept,drop", CheckPointPositionAnchorKind.Above, "rule-2")]
    [TestCase("accept,drop,deny,reject", CheckPointPositionAnchorKind.Above, "rule-2")]
    [TestCase("drop,deny,reject", CheckPointPositionAnchorKind.Above, "rule-1")]
    public async Task EndAvoidingTrailingDrops_UsesFirstRuleOfBlockingSuffix(
        string actions,
        CheckPointPositionAnchorKind expectedKind,
        string? expectedRuleUid)
    {
        Rulebase layer = StructuralRulebase(1, "layer", "Layer", RulesWithActions(actions));
        CheckPointPositioningContext context = Context(Snapshot(
            [layer],
            [Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true)]));

        CheckPointRulePosition position = await ExecutePosition(
            new EndOfBlockAvoidingTrailingDropRules(InitialLayer()),
            context);

        AssertPosition(position, "layer", expectedKind, expectedRuleUid);
    }

    [TestCase("", CheckPointPositionAnchorKind.Bottom, null, true)]
    [TestCase("accept,drop,accept", CheckPointPositionAnchorKind.Bottom, null, true)]
    [TestCase("accept,drop,deny", CheckPointPositionAnchorKind.Above, "rule-2", false)]
    public async Task EndAvoidingTrailingDrops_HandlesSectionBoundaries(
        string actions,
        CheckPointPositionAnchorKind expectedKind,
        string? expectedRuleUid,
        bool expectsSectionIdentity)
    {
        Rulebase layer = StructuralRulebase(1, "layer", "Layer");
        Rulebase sectionRulebase = StructuralRulebase(
            2,
            "section",
            "Section",
            RulesWithActions(actions));
        CheckPointPositioningContext context = Context(Snapshot(
            [layer, sectionRulebase],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2)
            ]));
        CheckPointSectionScopeBlock section = new(
            InitialLayer(),
            CheckPointSectionSelector.ByUid("section"));

        CheckPointRulePosition position = await ExecutePosition(
            new EndOfBlockAvoidingTrailingDropRules(section),
            context);

        AssertPosition(
            position,
            "layer",
            expectedKind,
            expectedRuleUid,
            expectsSectionIdentity ? "section" : null,
            expectsSectionIdentity ? "Section" : null);
    }

    [Test]
    public void EndAvoidingTrailingDrops_ExposesBoundaryBlockContract()
    {
        CheckPointLayerScopeBlock scope = InitialLayer();
        EndOfBlockAvoidingTrailingDropRules block = new(scope);

        Assert.Multiple(() =>
        {
            Assert.That(block.Kind, Is.EqualTo(EndOfBlockAvoidingTrailingDropRules.kKind));
            Assert.That(block.OutputRole.Name, Is.EqualTo("check-point.position"));
            Assert.That(block.Children, Is.EqualTo(new[] { scope }));
            Assert.That(block.RequiredChildRoles.Select(role => role.Name),
                Is.EqualTo(kExpectedScopeRole));
        });
    }

    [Test]
    public async Task EndAvoidingTrailingDrops_RejectsForeignScope()
    {
        Rulebase foreignLayer = StructuralRulebase(100, "foreign", "Foreign");
        RulebaseGraphSnapshot foreignSnapshot = Snapshot(
            [foreignLayer],
            [Link(null, null, 100, RulebaseLinkTypes.Ordered, isInitial: true)]);
        StaticScopeBlock malformedScope = new(new CheckPointScopeValue(foreignSnapshot.Rulebases[0]));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(
            new EndOfBlockAvoidingTrailingDropRules(malformedScope),
            StandardContext());

        AssertFailure(
            result,
            PositioningBlockFailureCategory.NoInsertionPoint,
            EndOfBlockAvoidingTrailingDropRules.kKind);
    }

    [Test]
    public void EndAvoidingTrailingDrops_PropagatesCancellation()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(() => Execute(
            new EndOfBlockAvoidingTrailingDropRules(InitialLayer()),
            StandardContext(),
            cancellation.Token));
    }

    [TestCase(true, CheckPointPositionAnchorKind.Top)]
    [TestCase(false, CheckPointPositionAnchorKind.Bottom)]
    public async Task PopulatedSectionBoundary_UsesSectionIdentity(
        bool beginning,
        CheckPointPositionAnchorKind expectedKind)
    {
        CheckPointSectionScopeBlock section = new(
            InitialLayer(),
            CheckPointSectionSelector.ByExactName("Applications"));
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> root = beginning
            ? new BeginningOfBlock(section)
            : new EndOfBlock(section);

        CheckPointRulePosition position = await ExecutePosition(root, StandardContext());

        AssertPosition(position, "layer-initial", expectedKind, null, "section-app", "Applications");
    }

    [TestCase(true, CheckPointPositionAnchorKind.Top)]
    [TestCase(false, CheckPointPositionAnchorKind.Bottom)]
    public async Task EmptyLayer_UsesNativeTopOrBottomAnchor(
        bool beginning,
        CheckPointPositionAnchorKind expectedKind)
    {
        Rulebase emptyLayer = StructuralRulebase(1, "empty", "Empty");
        CheckPointPositioningContext context = Context(Snapshot(
            [emptyLayer],
            [Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true)]));
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> scope = InitialLayer();
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> root = beginning
            ? new BeginningOfBlock(scope)
            : new EndOfBlock(scope);

        CheckPointRulePosition position = await ExecutePosition(root, context);

        AssertPosition(position, "empty", expectedKind, null);
    }

    [TestCase(EmptySectionLocation.First)]
    [TestCase(EmptySectionLocation.Middle)]
    [TestCase(EmptySectionLocation.Last)]
    public async Task EmptySection_UsesSectionIdentity(EmptySectionLocation location)
    {
        CheckPointPositioningContext context = Context(EmptySectionSnapshot(location));
        CheckPointSectionScopeBlock section = new(
            InitialLayer(),
            CheckPointSectionSelector.ByUid("empty-section"));

        CheckPointRulePosition beginning = await ExecutePosition(new BeginningOfBlock(section), context);
        CheckPointRulePosition end = await ExecutePosition(new EndOfBlock(section), context);

        AssertPosition(
            beginning,
            "layer-empty-section",
            CheckPointPositionAnchorKind.Top,
            null,
            "empty-section",
            "Empty");
        AssertPosition(
            end,
            "layer-empty-section",
            CheckPointPositionAnchorKind.Bottom,
            null,
            "empty-section",
            "Empty");
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task UidSelectedSection_PreservesBlankImportedName(string sectionName)
    {
        Rulebase layer = StructuralRulebase(1, "layer-1", "Network");
        Rulebase sectionRulebase = StructuralRulebase(2, "section-blank", sectionName);
        List<Rulebase> rulebases = [layer, sectionRulebase];
        List<RulebaseLink> links =
        [
            Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
            SectionLink(1, 2)
        ];
        CheckPointPositioningContext context = Context(Snapshot(rulebases, links));
        EndOfBlock root = new(new CheckPointSectionScopeBlock(
            InitialLayer(),
            CheckPointSectionSelector.ByUid("section-blank")));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(root, context);

        Assert.That(result, Is.TypeOf<PositioningBlockSuccess<CheckPointBlockValue>>());
        CheckPointRulePosition position = ((CheckPointPositionValue)
            ((PositioningBlockSuccess<CheckPointBlockValue>)result).Value).Position;
        AssertPosition(
            position,
            "layer-1",
            CheckPointPositionAnchorKind.Bottom,
            null,
            "section-blank",
            sectionName);
    }

    [Test]
    public async Task OnlyEmptySection_UsesTopForItsSingleBoundaryGap()
    {
        Rulebase layer = StructuralRulebase(1, "layer-1", "Network");
        Rulebase empty = StructuralRulebase(2, "empty", "Empty");
        CheckPointPositioningContext context = Context(Snapshot(
            [layer, empty],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2)
            ]));
        CheckPointSectionScopeBlock section = new(
            InitialLayer(),
            CheckPointSectionSelector.ByUid("empty"));

        CheckPointRulePosition position = await ExecutePosition(new EndOfBlock(section), context);

        AssertPosition(
            position,
            "layer-1",
            CheckPointPositionAnchorKind.Bottom,
            null,
            "empty",
            "Empty");
    }

    [TestCase(9, kGatewayId)]
    [TestCase(kManagementId, 19)]
    public async Task ContextIdentityMismatch_ReturnsInvalidSnapshot(int managementId, int gatewayId)
    {
        CheckPointPositioningContext context = Context(StandardSnapshot(), managementId, gatewayId);

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(InitialLayer(), context);

        AssertFailure(result, PositioningBlockFailureCategory.InvalidSnapshot, CheckPointLayerScopeBlock.kKind);
    }

    [Test]
    public async Task BoundaryRejectsScopeThatDoesNotBelongToSnapshot()
    {
        Rulebase foreignLayer = StructuralRulebase(100, "foreign", "Foreign");
        RulebaseGraphSnapshot foreignSnapshot = Snapshot(
            [foreignLayer],
            [Link(null, null, 100, RulebaseLinkTypes.Ordered, isInitial: true)]);
        StaticScopeBlock malformedScope = new(new CheckPointScopeValue(foreignSnapshot.Rulebases[0]));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(
            new BeginningOfBlock(malformedScope),
            StandardContext());

        AssertFailure(result, PositioningBlockFailureCategory.NoInsertionPoint, BeginningOfBlock.kKind);
    }

    [Test]
    public void Selectors_RejectMissingSelectionValues()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => CheckPointLayerSelector.ByExactName(""));
            Assert.Throws<ArgumentException>(() => CheckPointLayerSelector.ByUid(" "));
            Assert.Throws<ArgumentException>(() => CheckPointSectionSelector.ByExactName(""));
            Assert.Throws<ArgumentException>(() => CheckPointSectionSelector.ByUid(" "));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Interpreter_DirectInitialLayerUsesInitialLinkProvenance(bool isGlobal)
    {
        RulebaseGraphSnapshot snapshot = Snapshot(
            [StructuralRulebase(1, "access", "Access")],
            [Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true, isGlobal: isGlobal)]);

        AssertLayerProvenance(snapshot, "access", isGlobal);
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void Interpreter_PolicyInitialLayerUsesOrderedLinkProvenance(bool policyGlobal, bool layerGlobal)
    {
        RulebaseGraphSnapshot snapshot = Snapshot(
            [StructuralRulebase(1, "policy", "Policy"), StructuralRulebase(2, "access", "Access")],
            [
                Link(null, null, 1, RulebaseLinkTypes.Policy, isInitial: true, isGlobal: policyGlobal),
                Link(1, null, 2, RulebaseLinkTypes.Ordered, isGlobal: layerGlobal)
            ]);

        AssertLayerProvenance(snapshot, "access", layerGlobal);
    }

    [TestCase(RulebaseLinkTypes.Ordered, false, true)]
    [TestCase(RulebaseLinkTypes.Ordered, true, false)]
    [TestCase(RulebaseLinkTypes.Domain, false, true)]
    [TestCase(RulebaseLinkTypes.Domain, true, false)]
    [TestCase(RulebaseLinkTypes.Inline, false, true)]
    [TestCase(RulebaseLinkTypes.Inline, true, false)]
    public void Interpreter_FollowingLayerUsesIncomingLinkProvenance(int linkType, bool parentGlobal, bool layerGlobal)
    {
        Rulebase first = StructuralRulebase(1, "first", "Access", StructuralRule(10, "entry", 1));
        Rulebase second = StructuralRulebase(2, "second", "Access");
        int? fromRuleId = linkType == RulebaseLinkTypes.Inline ? 10 : null;
        RulebaseGraphSnapshot snapshot = Snapshot([first, second],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true, isGlobal: parentGlobal),
                Link(1, fromRuleId, 2, linkType, isGlobal: layerGlobal)
            ]);

        AssertLayerProvenance(snapshot, "second", layerGlobal);
    }

    private static void AssertLayerProvenance(RulebaseGraphSnapshot snapshot, string layerUid, bool expectedGlobal)
    {
        Assert.That(CheckPointGraphStructure.TryCreate(snapshot, out CheckPointGraphStructure? structure), Is.True);
        CheckPointLayerStructure layer = structure!.Layers.Single(candidate => candidate.Node.Uid == layerUid);
        Assert.That(layer.IsGlobal, Is.EqualTo(expectedGlobal));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Interpreter_FollowsDomainFromGlobalSectionOrStandalonePlaceholder(bool placeholderIsSection)
    {
        RulebaseGraphSnapshot snapshot = Snapshot(
            [StructuralRulebase(1, "global", "Global"), StructuralRulebase(2, "placeholder", "Placeholder"),
                StructuralRulebase(3, "local", "Local"), StructuralRulebase(4, "tail", "Global tail"),
                StructuralRulebase(5, "next-global", "Next global")],
            [Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true, isGlobal: true),
                Link(1, null, 2, RulebaseLinkTypes.Concatenated, isSection: placeholderIsSection, isGlobal: true),
                Link(2, null, 4, RulebaseLinkTypes.Concatenated, isSection: true, isGlobal: true),
                Link(2, null, 3, RulebaseLinkTypes.Domain), Link(1, null, 5, RulebaseLinkTypes.Ordered, isGlobal: true)]);

        Assert.That(CheckPointGraphStructure.TryCreate(snapshot, out CheckPointGraphStructure? graph), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(graph!.Layers.Single(layer => !layer.IsGlobal).Node.Uid, Is.EqualTo("local"));
            Assert.That(graph.Layers.Single(layer => layer.Node.Uid == "next-global").IsGlobal, Is.True);
            Assert.That(graph.InitialLayer.Sections.Any(section => section.Node.Uid == "placeholder"), Is.EqualTo(placeholderIsSection));
            Assert.That(graph.InitialLayer.Sections.Last().Node.Uid, Is.EqualTo("tail"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Interpreter_RejectsAmbiguousPlaceholderTransitions(bool competingContent)
    {
        List<RulebaseLink> links =
        [
            Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true, isGlobal: true),
            Link(1, null, 2, RulebaseLinkTypes.Concatenated, isGlobal: true),
            Link(2, null, 3, RulebaseLinkTypes.Domain)
        ];
        links.Add(competingContent
            ? Link(1, null, 4, RulebaseLinkTypes.Concatenated, isSection: true, isGlobal: true)
            : Link(2, null, 4, RulebaseLinkTypes.Domain));
        RulebaseGraphSnapshot snapshot = Snapshot(
            [StructuralRulebase(1, "global", "Global"), StructuralRulebase(2, "placeholder", "Placeholder"),
                StructuralRulebase(3, "local", "Local"), StructuralRulebase(4, "other", "Other")], links);

        Assert.That(CheckPointGraphStructure.TryCreate(snapshot, out _), Is.False);
    }

    [Test]
    public async Task PolicyInitialLink_UsesItsUniqueOrderedSuccessorAsInitialLayer()
    {
        Rulebase policy = StructuralRulebase(1, "policy", "Policy");
        Rulebase accessLayer = StructuralRulebase(2, "access", "Access", StructuralRule(20, "rule", 1));
        CheckPointPositioningContext context = Context(Snapshot(
            [policy, accessLayer],
            [
                Link(null, null, 1, RulebaseLinkTypes.Policy, isInitial: true),
                Link(1, null, 2, RulebaseLinkTypes.Ordered)
            ]));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(InitialLayer(), context);

        Assert.That(SuccessScope(result).Layer.Uid, Is.EqualTo("access"));
    }

    [Test]
    public async Task DomainSuccessor_IsSelectableAsFollowingLayer()
    {
        Rulebase first = StructuralRulebase(1, "first", "First");
        Rulebase second = StructuralRulebase(2, "second", "Second");
        CheckPointPositioningContext context = Context(Snapshot(
            [first, second],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                Link(1, null, 2, RulebaseLinkTypes.Domain)
            ]));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.ByUid("second")),
            context);

        Assert.That(SuccessScope(result).Layer.Name, Is.EqualTo("Second"));
    }

    [TestCase(InvalidGraphKind.MissingInitial)]
    [TestCase(InvalidGraphKind.MultipleInitial)]
    [TestCase(InvalidGraphKind.AmbiguousOrderedSuccessor)]
    [TestCase(InvalidGraphKind.AmbiguousSectionSuccessor)]
    [TestCase(InvalidGraphKind.MultipleInlineLinks)]
    [TestCase(InvalidGraphKind.PolicyWithoutAccessLayer)]
    public async Task InvalidCheckPointTopology_ReturnsInvalidSnapshot(InvalidGraphKind graphKind)
    {
        CheckPointPositioningContext context = Context(InvalidGraphSnapshot(graphKind));

        PositioningBlockResult<CheckPointBlockValue> result = await Execute(InitialLayer(), context);

        AssertFailure(result, PositioningBlockFailureCategory.InvalidSnapshot, CheckPointLayerScopeBlock.kKind);
    }

    [Test]
    public async Task SuppliedEntityMutation_DoesNotChangeEvaluation()
    {
        Rule anchor = StructuralRule(10, "stable-anchor", 1);
        Rulebase layer = StructuralRulebase(1, "stable-layer", "Stable", anchor);
        RulebaseLink initial = Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true);
        List<Rulebase> rulebases = [layer];
        List<RulebaseLink> links = [initial];
        RulebaseGraphSnapshot snapshot = Snapshot(rulebases, links);

        anchor.Uid = "mutated-anchor";
        layer.Uid = "mutated-layer";
        layer.Rules = [];
        initial.NextRulebaseId = 999;
        rulebases.Clear();
        links.Clear();

        CheckPointRulePosition position = await ExecutePosition(new EndOfBlock(InitialLayer()), Context(snapshot));

        AssertPosition(position, "stable-layer", CheckPointPositionAnchorKind.Below, "stable-anchor");
    }

    [Test]
    public async Task Acceptance_EndOfInitialLayer_ReturnsSemanticPosition()
    {
        EndOfBlock recipeRoot = new(InitialLayer());

        CheckPointRulePosition position = await ExecutePosition(recipeRoot, StandardContext());

        AssertPosition(position, "layer-initial", CheckPointPositionAnchorKind.Below, "direct-last");
    }

    [Test]
    public async Task Acceptance_BeginningOfNamedSection_ReturnsSemanticPosition()
    {
        BeginningOfBlock recipeRoot = new(new CheckPointSectionScopeBlock(
            InitialLayer(),
            CheckPointSectionSelector.ByExactName("Applications")));

        CheckPointRulePosition position = await ExecutePosition(recipeRoot, StandardContext());

        AssertPosition(
            position,
            "layer-initial",
            CheckPointPositionAnchorKind.Top,
            null,
            "section-app",
            "Applications");
    }

    /// <summary>
    /// Executes a Check Point block as a complete immutable recipe.
    /// </summary>
    private static Task<PositioningBlockResult<CheckPointBlockValue>> Execute(
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> root,
        CheckPointPositioningContext context,
        CancellationToken cancellationToken = default)
    {
        return new PositioningRecipeExecutor<CheckPointPositioningContext, CheckPointBlockValue>()
            .ExecuteAsync(
                new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(root),
                context,
                cancellationToken);
    }

    /// <summary>
    /// Executes a recipe and extracts its final semantic position.
    /// </summary>
    private static async Task<CheckPointRulePosition> ExecutePosition(
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> root,
        CheckPointPositioningContext context)
    {
        PositioningBlockResult<CheckPointBlockValue> result = await Execute(root, context);
        Assert.That(result, Is.TypeOf<PositioningBlockSuccess<CheckPointBlockValue>>());
        CheckPointBlockValue value = ((PositioningBlockSuccess<CheckPointBlockValue>)result).Value;
        Assert.That(value, Is.TypeOf<CheckPointPositionValue>());
        return ((CheckPointPositionValue)value).Position;
    }

    private static CheckPointScopeValue SuccessScope(PositioningBlockResult<CheckPointBlockValue> result)
    {
        return (CheckPointScopeValue)((PositioningBlockSuccess<CheckPointBlockValue>)result).Value;
    }

    private static void AssertFailure(
        PositioningBlockResult<CheckPointBlockValue> result,
        PositioningBlockFailureCategory category,
        string blockKind)
    {
        Assert.That(result, Is.TypeOf<PositioningBlockFailure<CheckPointBlockValue>>());
        PositioningBlockFailure<CheckPointBlockValue> failure =
            (PositioningBlockFailure<CheckPointBlockValue>)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(category));
            Assert.That(failure.OriginatingBlockKind, Is.EqualTo(blockKind));
            Assert.That(failure.Diagnostic, Is.Not.Empty);
        });
    }

    private static void AssertPosition(
        CheckPointRulePosition position,
        string layerUid,
        CheckPointPositionAnchorKind anchorKind,
        string? ruleUid,
        string? sectionUid = null,
        string? sectionName = null)
    {
        Assert.Multiple(() =>
        {
            Assert.That(position.LayerUid, Is.EqualTo(layerUid));
            Assert.That(position.AnchorKind, Is.EqualTo(anchorKind));
            Assert.That(position.AnchorRuleUid, Is.EqualTo(ruleUid));
            Assert.That(position.SectionUid, Is.EqualTo(sectionUid));
            Assert.That(position.SectionName, Is.EqualTo(sectionName));
            Assert.That(position.PositioningAlgorithm, Is.EqualTo(kAlgorithm));
        });
    }

    private static CheckPointLayerScopeBlock InitialLayer() =>
        new(CheckPointLayerSelector.InitialLayer());

    private static CheckPointCrossLayerSectionScopeBlock CrossLayerSection(string name) =>
        new(CheckPointSectionSelector.ByNormalizedName(name));

    private static CheckPointPositioningContext StandardContext() => Context(StandardSnapshot());

    private static CheckPointPositioningContext TwoLayerSectionContext(
        int followingLinkType,
        string firstSectionName,
        string secondSectionName,
        bool firstGlobal = false,
        bool secondGlobal = false) =>
        Context(Snapshot(
            [
                StructuralRulebase(1, "layer-first", "First"),
                StructuralRulebase(2, "layer-second", "Second"),
                StructuralRulebase(3, "section-first", firstSectionName),
                StructuralRulebase(4, "section-second", secondSectionName)
            ],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true, isGlobal: firstGlobal),
                Link(1, null, 2, followingLinkType, isGlobal: secondGlobal),
                SectionLink(1, 3),
                SectionLink(2, 4)
            ]));

    private static CheckPointPositioningContext Context(
        RulebaseGraphSnapshot snapshot,
        int managementId = kManagementId,
        int gatewayId = kGatewayId)
    {
        RulePositioningContext calculationContext = new(
            new WfImplTask(),
            new WfReqTask(),
            new Device { Id = gatewayId },
            new Management { Id = managementId },
            new GatewayDeviceSpecificSettings { PositioningAlgorithm = kAlgorithm });
        return new CheckPointPositioningContext(calculationContext, snapshot);
    }

    private static RulebaseGraphSnapshot StandardSnapshot()
    {
        Rulebase initial = StructuralRulebase(
            1,
            "layer-initial",
            "Network",
            StructuralRule(100, "direct-first", 1),
            StructuralRule(101, "direct-last", 4));
        Rulebase applications = StructuralRulebase(
            2,
            "section-app",
            "Applications",
            StructuralRule(200, "app-first", 2),
            StructuralRule(201, "app-last", 3));
        Rulebase inline = StructuralRulebase(3, "layer-inline", "Inline");
        Rulebase inlineSection = StructuralRulebase(4, "inline-section", "Inline section");
        return Snapshot(
            [initial, applications, inline, inlineSection],
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2),
                Link(1, 100, 3, RulebaseLinkTypes.Inline),
                SectionLink(3, 4)
            ]);
    }

    private static RulebaseGraphSnapshot EmptySectionSnapshot(EmptySectionLocation location)
    {
        Rulebase layer = StructuralRulebase(1, "layer-empty-section", "Network");
        Rulebase empty = StructuralRulebase(2, "empty-section", "Empty");
        Rulebase previous = StructuralRulebase(3, "previous-section", "Previous", StructuralRule(30, "previous", 1));
        Rulebase next = StructuralRulebase(4, "next-section", "Next", StructuralRule(40, "next", 1));
        List<Rulebase> rulebases = [layer, empty];
        List<RulebaseLink> links = [Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true)];
        switch (location)
        {
            case EmptySectionLocation.First:
                rulebases.Add(next);
                links.Add(SectionLink(1, 2));
                links.Add(SectionLink(2, 4));
                break;
            case EmptySectionLocation.Middle:
                rulebases.Add(previous);
                rulebases.Add(next);
                links.Add(SectionLink(1, 3));
                links.Add(SectionLink(3, 2));
                links.Add(SectionLink(2, 4));
                break;
            case EmptySectionLocation.Last:
                rulebases.Add(previous);
                links.Add(SectionLink(1, 3));
                links.Add(SectionLink(3, 2));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(location));
        }
        return Snapshot(rulebases, links);
    }

    private static RulebaseGraphSnapshot InvalidGraphSnapshot(InvalidGraphKind graphKind)
    {
        Rulebase first = StructuralRulebase(1, "first", "First", StructuralRule(10, "rule", 1));
        Rulebase second = StructuralRulebase(2, "second", "Second");
        Rulebase third = StructuralRulebase(3, "third", "Third");
        List<RulebaseLink> links = graphKind switch
        {
            InvalidGraphKind.MissingInitial => [],
            InvalidGraphKind.MultipleInitial =>
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                Link(null, null, 2, RulebaseLinkTypes.Ordered, isInitial: true)
            ],
            InvalidGraphKind.AmbiguousOrderedSuccessor =>
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                Link(1, null, 2, RulebaseLinkTypes.Ordered),
                Link(1, null, 3, RulebaseLinkTypes.Domain)
            ],
            InvalidGraphKind.AmbiguousSectionSuccessor =>
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                SectionLink(1, 2),
                SectionLink(1, 3)
            ],
            InvalidGraphKind.MultipleInlineLinks =>
            [
                Link(null, null, 1, RulebaseLinkTypes.Ordered, isInitial: true),
                Link(1, 10, 2, RulebaseLinkTypes.Inline),
                Link(1, 10, 3, RulebaseLinkTypes.Inline)
            ],
            InvalidGraphKind.PolicyWithoutAccessLayer =>
            [Link(null, null, 1, RulebaseLinkTypes.Policy, isInitial: true)],
            _ => throw new ArgumentOutOfRangeException(nameof(graphKind))
        };
        return Snapshot([first, second, third], links);
    }

    private static RulebaseGraphSnapshot Snapshot(
        IEnumerable<Rulebase> rulebases,
        IEnumerable<RulebaseLink> links) =>
        new(kManagementId, kGatewayId, rulebases, links);

    private static Rulebase StructuralRulebase(int id, string uid, string name, params Rule[] rules)
    {
        foreach (Rule rule in rules)
        {
            rule.MgmtId = kManagementId;
            rule.RulebaseId = id;
        }
        return new Rulebase
        {
            Id = id,
            Uid = uid,
            Name = name,
            MgmtId = kManagementId,
            Rules = rules
        };
    }

    private static Rule StructuralRule(int id, string uid, double order, string action = "") =>
        new() { Id = id, Uid = uid, RuleNumNumeric = order, Action = action };

    private static Rule[] RulesWithActions(string actions)
    {
        return actions.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select((action, index) => StructuralRule(index + 1, $"rule-{index + 1}", index + 1, action))
            .ToArray();
    }

    private static RulebaseLink SectionLink(int sourceRulebaseId, int targetRulebaseId) =>
        Link(sourceRulebaseId, null, targetRulebaseId, RulebaseLinkTypes.Concatenated, isSection: true);

    private static RulebaseLink Link(
        int? sourceRulebaseId,
        int? sourceRuleId,
        int targetRulebaseId,
        int linkType,
        bool isInitial = false,
        bool isSection = false,
        bool isGlobal = false) =>
        new()
        {
            GatewayId = kGatewayId,
            FromRulebaseId = sourceRulebaseId,
            FromRuleId = sourceRuleId,
            NextRulebaseId = targetRulebaseId,
            LinkType = linkType,
            IsInitial = isInitial,
            IsSection = isSection,
            IsGlobal = isGlobal
        };

    public enum EmptySectionLocation
    {
        First,
        Middle,
        Last
    }

    public enum InvalidGraphKind
    {
        MissingInitial,
        MultipleInitial,
        AmbiguousOrderedSuccessor,
        AmbiguousSectionSuccessor,
        MultipleInlineLinks,
        PolicyWithoutAccessLayer
    }

    private sealed class CancelOnChildCount(CancellationTokenSource cancellation) : IReadOnlyList<CheckPointBlockValue>
    {
        public int Count
        {
            get
            {
                cancellation.Cancel();
                return 0;
            }
        }

        public CheckPointBlockValue this[int index] => throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<CheckPointBlockValue> GetEnumerator() =>
            Enumerable.Empty<CheckPointBlockValue>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class StaticScopeBlock : IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>
    {
        private static readonly PositioningBlockRole kScopeRole = new("check-point.scope");
        private readonly CheckPointScopeValue scope;

        public string Kind => "test.static-scope";
        public PositioningBlockRole OutputRole => kScopeRole;
        public IReadOnlyList<IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>> Children =>
            Array.Empty<IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>>();
        public IReadOnlyList<PositioningBlockRole> RequiredChildRoles => Array.Empty<PositioningBlockRole>();

        public StaticScopeBlock(CheckPointScopeValue scope)
        {
            this.scope = scope;
        }

        public Task<PositioningBlockResult<CheckPointBlockValue>> EvaluateAsync(
            CheckPointPositioningContext context,
            IReadOnlyList<CheckPointBlockValue> childValues,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<PositioningBlockResult<CheckPointBlockValue>>(
                new PositioningBlockSuccess<CheckPointBlockValue>(scope));
        }
    }
}
