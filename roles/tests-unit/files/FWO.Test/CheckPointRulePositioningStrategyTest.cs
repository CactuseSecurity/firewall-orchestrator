using FWO.Compliance.RulePositioning;
using FWO.Compliance.RulePositioning.CheckPoint;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Services.RulePositioning;
using FWO.Services.RulePositioning.Blocks;
using FWO.Services.RulePositioning.CheckPoint;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Collections.Concurrent;
using System.Net;
using NetTools;
using CheckPointLayerGuardReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Data.RulePositioning.CheckPoint.CheckPointLayerGuardSnapshot,
    FWO.Services.RulePositioning.CheckPoint.CheckPointLayerGuardReadFailureCategory>;
using RulebaseGraphReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Services.RulePositioning.RulebaseGraphReadValue,
    FWO.Services.RulePositioning.RulebaseGraphReadFailureCategory>;
using CreationRuleNetworkResolutionResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Data.RulePositioning.CreationRuleNetworkInput,
    FWO.Compliance.RulePositioning.CreationRuleNetworkResolutionFailureCategory>;
using CreationRuleServiceResolutionResult = FWO.Data.RulePositioning.PositioningResult<
    System.Collections.Generic.IReadOnlyList<FWO.Data.NetworkService>,
    FWO.Compliance.RulePositioning.CreationRuleServiceResolutionFailureCategory>;
using CreationRuleZoneResolutionResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Compliance.RulePositioning.CreationRuleZoneInput,
    FWO.Compliance.RulePositioning.CreationRuleZoneResolutionFailureCategory>;
using DesignatedZoneMatrixReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadValue,
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadFailureCategory>;
using CheckPointRecipeSelectionResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Services.RulePositioning.Blocks.PositioningRecipe<FWO.Data.RulePositioning.CheckPoint.CheckPointPositioningContext,
        FWO.Services.RulePositioning.CheckPoint.CheckPointBlockValue>,
    FWO.Compliance.RulePositioning.CheckPoint.CheckPointRecipeSelectionFailureCategory>;

namespace FWO.Test;

[TestFixture]
internal class CheckPointRulePositioningStrategyTest
{
    private const int kManagementId = 21;
    private const int kGatewayId = 31;
    private const int kCriterionId = 41;
    private const int kCheckPointDeviceTypeId = 9;
    private const ProvisioningPositioningAlgorithm kAlgorithm =
        ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection;
    private const string kSentinel = "strategy-secret-sentinel";
    private static readonly List<PositioningZoneReference> kNoZoneReferences = [];
    private static readonly List<PositioningZoneReference> kSourceZoneReferences =
        [new PositioningZoneReference(1, "source", "Source", false, false, PositioningZoneKind.Persisted)];

    [Test]
    public void CanHandle_UsesExactDeviceTypeAndCatalogCapability()
    {
        StrategyFixture fixture = new();

        bool result = fixture.Strategy.CanHandle(new DeviceType { Id = kCheckPointDeviceTypeId }, kAlgorithm);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(fixture.Catalog.SupportCallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.SupportedAlgorithms, Is.EqualTo([kAlgorithm]));
        });
    }

    [TestCase(null, ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)]
    [TestCase(13, ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)]
    [TestCase(10, ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)]
    [TestCase(9, ProvisioningPositioningAlgorithm.Undefined)]
    [TestCase(9, (ProvisioningPositioningAlgorithm)999)]
    public void CanHandle_RejectsNonCapabilityWithoutConsultingCatalog(
        int? deviceTypeId,
        ProvisioningPositioningAlgorithm algorithm)
    {
        StrategyFixture fixture = new();
        DeviceType? deviceType = deviceTypeId.HasValue ? new DeviceType { Id = deviceTypeId.Value } : null;

        bool result = fixture.Strategy.CanHandle(deviceType!, algorithm);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.False);
            Assert.That(fixture.Catalog.SupportCallCount, Is.Zero);
        });
    }

    [Test]
    public void CanHandle_ReturnsFalseForCatalogUnsupportedAlgorithm()
    {
        StrategyFixture fixture = new();
        fixture.Catalog.Supports = false;

        Assert.That(fixture.Strategy.CanHandle(new DeviceType { Id = 9 }, kAlgorithm), Is.False);
        Assert.That(fixture.Catalog.SupportCallCount, Is.EqualTo(1));
    }

    [Test]
    public void ProductionCatalog_MapsOnlyLayerGuardZonePairAlgorithmToMatchingRecipe()
    {
        CheckPointPositioningRecipeCatalog catalog = new();
        CheckPointLayerGuardZonePairPositioningInput input = new(
            NetworkInput(),
            RequestedServices(),
            new CheckPointLayerGuardSnapshot(kManagementId, kGatewayId, 1, []));

        CheckPointRecipeSelectionResult selected = catalog.SelectRecipe(kAlgorithm, input, "SECTION");
        CheckPointRecipeSelectionResult unsupported = catalog.SelectRecipe(
            ProvisioningPositioningAlgorithm.DefaultEndOfRulebase,
            input,
            "SECTION");

        Assert.Multiple(() =>
        {
            Assert.That(catalog.SupportsAlgorithm(kAlgorithm), Is.True);
            Assert.That(catalog.SupportsAlgorithm(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase), Is.False);
            Assert.That(selected.TryGetValue(out PositioningRecipe<CheckPointPositioningContext,
                CheckPointBlockValue>? recipe), Is.True);
            Assert.That(recipe!.Root, Is.TypeOf<EndOfBlock>());
            Assert.That(unsupported.TryGetFailure(out CheckPointRecipeSelectionFailureCategory failure), Is.True);
            Assert.That(failure, Is.EqualTo(CheckPointRecipeSelectionFailureCategory.NoMatchingRecipe));
        });
    }

    [Test]
    public async Task CapabilityException_EscapesDirectCallAndManagerMapsItSafely()
    {
        StrategyFixture fixture = new();
        fixture.Catalog.SupportException = new InvalidOperationException(kSentinel);

        Assert.Throws<InvalidOperationException>(() => fixture.Strategy.CanHandle(
            new DeviceType { Id = kCheckPointDeviceTypeId }, kAlgorithm));

        RulePositioningResult result = await new RulePositioningManager([fixture.Strategy])
            .CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.CalculationFailed);
        Assert.Multiple(() =>
        {
            Assert.That(((RulePositioningFailure)result).Diagnostic, Does.Not.Contain(kSentinel));
            Assert.That(fixture.Graph.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAsync_ExecutesCompleteRecipeOnceInExactOrderWithOriginalInputs()
    {
        List<string> order = [];
        RulePositioningContext context = ValidContext();
        RulebaseGraphSnapshot snapshot = Snapshot(kManagementId, kGatewayId, "layer-uid");
        CreationRuleZoneInput zoneInput = ZoneInput();
        List<NetworkZone> zones = [new() { Id = 1, CriterionId = kCriterionId, Name = "Zone" }];
        using CancellationTokenSource cancellation = new();
        StrategyFixture fixture = new(order)
        {
            Snapshot = snapshot,
            Zones = zones,
            ZoneInput = zoneInput
        };
        fixture.Catalog.Recipe = SuccessfulRecipe(order);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, cancellation.Token);

        RulePositioningSuccess success = (RulePositioningSuccess)result;
        CheckPointRulePosition position = (CheckPointRulePosition)success.Position;
        Assert.Multiple(() =>
        {
            Assert.That(order, Is.EqualTo(
                ["graph", "network", "service", "guard", "matrix", "resolve", "select", "execute"]));
            Assert.That(fixture.Graph.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Matrix.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Resolver.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.SelectCallCount, Is.EqualTo(1));
            Assert.That(fixture.RootExecutionCount, Is.EqualTo(1));
            Assert.That(fixture.Graph.ManagementId, Is.EqualTo(kManagementId));
            Assert.That(fixture.Graph.GatewayId, Is.EqualTo(kGatewayId));
            Assert.That(fixture.Network.RequestTask, Is.SameAs(context.ParentRequestTask));
            Assert.That(fixture.Network.TicketTasks, Is.SameAs(context.TicketRequestTasks));
            Assert.That(fixture.Services.RequestTask, Is.SameAs(context.ParentRequestTask));
            Assert.That(fixture.Services.TicketTasks, Is.SameAs(context.TicketRequestTasks));
            Assert.That(fixture.Guards.ImportId, Is.EqualTo(1));
            Assert.That(fixture.Resolver.NetworkInput, Is.SameAs(fixture.Network.Input));
            Assert.That(fixture.Matrix.Result.TryGetValue(out DesignatedZoneMatrixReadValue? matrixValue), Is.True);
            Assert.That(fixture.Resolver.Zones, Is.SameAs(matrixValue!.NetworkZones));
            Assert.That(fixture.Catalog.NormalizedSectionName, Is.EqualTo("[ZONE] -> [ZONE]"));
            Assert.That(fixture.Catalog.PositioningInput!.NetworkInput, Is.SameAs(fixture.Network.Input));
            Assert.That(fixture.Catalog.PositioningInput.RequestedServices.Single().ProtoId, Is.EqualTo(6));
            Assert.That(fixture.Catalog.PositioningInput.GuardSnapshot, Is.SameAs(fixture.Guards.Snapshot));
            Assert.That(fixture.Catalog.SelectedAlgorithm, Is.EqualTo(kAlgorithm));
            Assert.That(fixture.ExecutionContext!.CalculationContext, Is.SameAs(context));
            Assert.That(fixture.ExecutionContext.Snapshot, Is.SameAs(snapshot));
            Assert.That(fixture.Graph.Token, Is.EqualTo(cancellation.Token));
            Assert.That(fixture.Matrix.Token, Is.EqualTo(cancellation.Token));
            Assert.That(fixture.Resolver.Token, Is.EqualTo(cancellation.Token));
            Assert.That(fixture.ExecutionToken, Is.EqualTo(cancellation.Token));
            Assert.That(position, Is.SameAs(fixture.ReturnedPosition));
            Assert.That(position.PositioningAlgorithm, Is.EqualTo(kAlgorithm));
        });

        PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue> SuccessfulRecipe(List<string> events)
        {
            IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> structural =
                new EndOfBlock(new CheckPointLayerScopeBlock(CheckPointLayerSelector.InitialLayer()));
            StrategyFixture thisFixture = fixture;
            RecordingPassThroughBlock root = new(structural, events, invocation =>
            {
                thisFixture.ExecutionContext = invocation.Context;
                thisFixture.ExecutionToken = invocation.Token;
                thisFixture.RootExecutionCount++;
                thisFixture.ReturnedPosition = ((CheckPointPositionValue)invocation.ChildValues[0]).Position;
            });
            return new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(root);
        }
    }

    [Test]
    public async Task CalculateAsync_FixedTemplateSkipsZoneDependenciesButKeepsGuardSelection()
    {
        StrategyFixture fixture = new();
        fixture.Matrix.Result = DesignatedZoneMatrixReadResult.Failure(
            DesignatedZoneMatrixReadFailureCategory.QueryFailed);
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate = "Birthday section";

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Graph.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Network.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Guards.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Matrix.CallCount, Is.Zero);
            Assert.That(fixture.Resolver.CallCount, Is.Zero);
            Assert.That(fixture.Catalog.SelectCallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.NormalizedSectionName, Is.EqualTo("BIRTHDAY SECTION"));
        });
    }

    [Test]
    public async Task CalculateAsync_SourceOnlyTemplateLoadsZonesAndIgnoresDestinationRequirements()
    {
        StrategyFixture fixture = new();
        fixture.ZoneInput = new CreationRuleZoneInput(
            kCriterionId,
            kSourceZoneReferences,
            kNoZoneReferences,
            ZoneCoverage.Complete,
            ZoneCoverage.None);
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate = "source=@@SOURCE_ZONE@@";

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Matrix.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Resolver.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.NormalizedSectionName, Is.EqualTo("SOURCE=SOURCE"));
        });
    }

    [Test]
    public async Task CalculateAsync_AppliesEffectiveZoneNameReplacementsBeforeRecipeSelection()
    {
        StrategyFixture fixture = new();
        fixture.ZoneInput = new CreationRuleZoneInput(
            kCriterionId,
            [new PositioningZoneReference(1, "source-zone", "CUSTOMER-DC-INTERN", false, false, PositioningZoneKind.Persisted)],
            [new PositioningZoneReference(2, "destination-zone", "services-DC-CLOUD", false, false, PositioningZoneKind.Persisted)],
            ZoneCoverage.Complete,
            ZoneCoverage.Complete);
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.CheckPointLayerGuardZoneNameReplacements = new Dictionary<string, string>
        {
            ["DC-INTERN"] = "DCI",
            ["DC-CLOUD"] = "DCC",
            ["SERVICES"] = "SVE"
        };

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        Assert.That(fixture.Catalog.NormalizedSectionName, Is.EqualTo("[CUSTOMER-DCI] -> [SVE-DCC]"));
    }

    [Test]
    public async Task CalculateAsync_MapsReferencedZoneValueFailureToSafeConfigurationFailure()
    {
        StrategyFixture fixture = new();
        fixture.ZoneInput = new CreationRuleZoneInput(
            kCriterionId,
            kNoZoneReferences,
            kNoZoneReferences,
            ZoneCoverage.Complete,
            ZoneCoverage.Complete);
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate = "value=@@SOURCE_ZONE@@";

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.ConfigurationInvalid);
        AssertKnownDiagnostic(
            result,
            "section-name resolution",
            CheckPointLayerGuardSectionNameFailureCategory.ZoneCardinalityInvalid,
            "The Check Point layer-guard section name could not be resolved.");
        Assert.Multiple(() =>
        {
            Assert.That(((RulePositioningFailure)result).Diagnostic, Does.Not.Contain("value="));
            Assert.That(fixture.Matrix.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Resolver.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.SelectCallCount, Is.Zero);
        });
    }

    [TestCase("@@UNKNOWN@@")]
    [TestCase("@@SOURCE_ZONE")]
    public async Task CalculateAsync_RejectsInvalidTemplateBeforeLoadingData(string template)
    {
        StrategyFixture fixture = new();
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate = template;

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.ConfigurationInvalid);
        AssertKnownDiagnostic(
            result,
            "section-name template",
            CheckPointSectionNameTemplateFailureCategory.InvalidTemplate,
            "The Check Point layer-guard section-name template is invalid.");
        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Diagnostic, Does.Not.Contain(template));
            Assert.That(fixture.Graph.CallCount, Is.Zero);
            Assert.That(fixture.Network.CallCount, Is.Zero);
            Assert.That(fixture.Guards.CallCount, Is.Zero);
            Assert.That(fixture.Matrix.CallCount, Is.Zero);
            Assert.That(fixture.Resolver.CallCount, Is.Zero);
            Assert.That(fixture.Catalog.SelectCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAsync_RejectsWrongSuccessfulValueAndAlgorithmMismatch()
    {
        StrategyFixture wrongValue = new();
        wrongValue.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(
            new CheckPointLayerScopeBlock(CheckPointLayerSelector.InitialLayer()));

        RulePositioningResult wrongValueResult = await wrongValue.Strategy.CalculateAsync(
            ValidContext(), CancellationToken.None);

        RulePositioningContext changedContext = ValidContext();
        StrategyFixture mismatch = new();
        mismatch.Catalog.SelectionAction = () => changedContext.EffectiveSettings.PositioningAlgorithm =
            ProvisioningPositioningAlgorithm.DefaultEndOfRulebase;
        mismatch.Catalog.Recipe = StructuralRecipe();
        RulePositioningResult mismatchResult = await mismatch.Strategy.CalculateAsync(
            changedContext, CancellationToken.None);

        AssertFailure(wrongValueResult, RulePositioningFailureCategory.CalculationFailed);
        AssertFailure(mismatchResult, RulePositioningFailureCategory.CalculationFailed);
    }

    [TestCase(DirectInvalidContext.NullContext)]
    [TestCase(DirectInvalidContext.MissingGateway)]
    [TestCase(DirectInvalidContext.MissingDeviceType)]
    [TestCase(DirectInvalidContext.MissingManagement)]
    [TestCase(DirectInvalidContext.MissingRequestTask)]
    [TestCase(DirectInvalidContext.MissingTicketTasks)]
    [TestCase(DirectInvalidContext.MissingSettings)]
    [TestCase(DirectInvalidContext.InvalidGatewayId)]
    [TestCase(DirectInvalidContext.InvalidManagementId)]
    public async Task CalculateAsync_RejectsInvalidDirectContextBeforeDependencies(DirectInvalidContext invalid)
    {
        StrategyFixture fixture = new();
        RulePositioningContext? context = InvalidContext(invalid);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context!, CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.InvalidInput);
        Assert.That(fixture.Graph.CallCount, Is.Zero);
    }

    [Test]
    public async Task CalculateAsync_TicketAwareDirectInvocationDoesNotRequireImplementationTask()
    {
        StrategyFixture fixture = new();
        RulePositioningContext context = ValidContext() with { ImplementationTask = null! };

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        Assert.That(result, Is.TypeOf<RulePositioningSuccess>());
        Assert.That(fixture.Graph.CallCount, Is.EqualTo(1));
    }

    [TestCase(ProvisioningPositioningAlgorithm.Undefined)]
    [TestCase((ProvisioningPositioningAlgorithm)999)]
    public async Task CalculateAsync_RejectsInvalidAlgorithmAsConfiguration(
        ProvisioningPositioningAlgorithm algorithm)
    {
        StrategyFixture fixture = new();
        RulePositioningContext context = ValidContext();
        context.EffectiveSettings.PositioningAlgorithm = algorithm;

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.ConfigurationInvalid);
        Assert.That(fixture.Catalog.SupportCallCount, Is.Zero);
        Assert.That(fixture.Graph.CallCount, Is.Zero);
    }

    [TestCase(13)]
    [TestCase(10)]
    public async Task CalculateAsync_RejectsWrongDeviceBeforeLoadingData(int deviceTypeId)
    {
        StrategyFixture fixture = new();
        RulePositioningContext context = ValidContext();
        context.TargetGateway.DeviceType.Id = deviceTypeId;

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(context, CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.PositioningMethodNotImplemented);
        Assert.That(fixture.Graph.CallCount, Is.Zero);
    }

    [Test]
    public async Task CalculateAsync_RejectsCatalogUnsupportedAlgorithmBeforeLoadingData()
    {
        StrategyFixture fixture = new();
        fixture.Catalog.Supports = false;

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.PositioningMethodNotImplemented);
        Assert.That(fixture.Graph.CallCount, Is.Zero);
    }

    [TestCase(RulebaseGraphReadFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(RulebaseGraphReadFailureCategory.ScopeMismatch, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(RulebaseGraphReadFailureCategory.NoSuccessfulImport, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(RulebaseGraphReadFailureCategory.InvalidGraphData, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(RulebaseGraphReadFailureCategory.QueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase((RulebaseGraphReadFailureCategory)999, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsGraphFailuresAndStops(
        RulebaseGraphReadFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Graph.Result = RulebaseGraphReadResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "rulebase graph", childCategory, childCategory.GetDiagnostic());
        AssertDownstream(fixture, graph: 1, matrix: 0, resolver: 0, selection: 0, execution: 0);
    }

    [TestCase(CreationRuleNetworkResolutionFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CreationRuleNetworkResolutionFailureCategory.UnsupportedTask, RulePositioningFailureCategory.UnsupportedTask)]
    [TestCase(CreationRuleNetworkResolutionFailureCategory.GroupQueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(CreationRuleNetworkResolutionFailureCategory.UnexpectedFailure, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsNetworkFailuresAndStops(
        CreationRuleNetworkResolutionFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Network.Result = CreationRuleNetworkResolutionResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "creation-rule networks", childCategory, childCategory.GetDiagnostic());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Network.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Guards.CallCount, Is.Zero);
            Assert.That(fixture.Matrix.CallCount, Is.Zero);
        });
    }

    [TestCase(CreationRuleServiceResolutionFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CreationRuleServiceResolutionFailureCategory.UnsupportedTask, RulePositioningFailureCategory.UnsupportedTask)]
    [TestCase(CreationRuleServiceResolutionFailureCategory.GroupQueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(CreationRuleServiceResolutionFailureCategory.UnexpectedFailure, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsServiceFailuresAndStops(
        CreationRuleServiceResolutionFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Services.Result = CreationRuleServiceResolutionResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(
            ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "creation-rule services", childCategory, childCategory.GetDiagnostic());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Services.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Guards.CallCount, Is.Zero);
            Assert.That(fixture.Matrix.CallCount, Is.Zero);
        });
    }

    [TestCase(CheckPointLayerGuardReadFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CheckPointLayerGuardReadFailureCategory.ScopeMismatch, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CheckPointLayerGuardReadFailureCategory.InvalidGuardData, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(CheckPointLayerGuardReadFailureCategory.QueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsGuardFailuresAndStops(
        CheckPointLayerGuardReadFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Guards.Result = CheckPointLayerGuardReadResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "layer guards", childCategory, childCategory.GetDiagnostic());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Guards.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Matrix.CallCount, Is.Zero);
        });
    }

    [TestCase(DesignatedZoneMatrixReadFailureCategory.ConfigurationInvalid, RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase(DesignatedZoneMatrixReadFailureCategory.MatrixUnavailable, RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase(DesignatedZoneMatrixReadFailureCategory.QueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase((DesignatedZoneMatrixReadFailureCategory)999, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsMatrixFailuresAndStops(
        DesignatedZoneMatrixReadFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Matrix.Result = DesignatedZoneMatrixReadResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "designated zone matrix", childCategory, childCategory.GetDiagnostic());
        AssertDownstream(fixture, graph: 1, matrix: 1, resolver: 0, selection: 0, execution: 0);
    }

    [TestCase(CreationRuleZoneResolutionFailureCategory.InvalidInput, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.UnsupportedObject, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.InvalidAddress, RulePositioningFailureCategory.InvalidInput)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.UnsupportedTask, RulePositioningFailureCategory.UnsupportedTask)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.InvalidZoneData, RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.GroupUnresolved, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.GroupQueryFailed, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(CreationRuleZoneResolutionFailureCategory.UnexpectedFailure, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase((CreationRuleZoneResolutionFailureCategory)999, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsZoneFailuresAndStops(
        CreationRuleZoneResolutionFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Resolver.Result = CreationRuleZoneResolutionResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "creation-rule zones", childCategory, childCategory.GetDiagnostic());
        AssertDownstream(fixture, graph: 1, matrix: 1, resolver: 1, selection: 0, execution: 0);
    }

    [TestCase(CheckPointRecipeSelectionFailureCategory.NoMatchingRecipe, RulePositioningFailureCategory.PositioningMethodNotImplemented)]
    [TestCase(CheckPointRecipeSelectionFailureCategory.CatalogInvalid, RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase((CheckPointRecipeSelectionFailureCategory)999, RulePositioningFailureCategory.ConfigurationInvalid)]
    public async Task CalculateAsync_MapsSelectionFailuresAndStops(
        CheckPointRecipeSelectionFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        fixture.Catalog.SelectionResult = CheckPointRecipeSelectionResult.Failure(childCategory);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        AssertKnownDiagnostic(result, "recipe selection", childCategory, childCategory.GetDiagnostic());
        AssertDownstream(fixture, graph: 1, matrix: 1, resolver: 1, selection: 1, execution: 0);
    }

    [Test]
    public async Task CalculateAsync_AppendsBlockDetailToTechnicalDiagnosticOnly()
    {
        const string detail = "Searched for section \"[DMZ] < [LAN]\" (NormalizedName) in layer \"DMZ\" with 3 sections.";
        StrategyFixture fixture = new();
        RecordingResultBlock block = new((_, _, _) => Task.FromResult<PositioningBlockResult<CheckPointBlockValue>>(
            new PositioningBlockFailure<CheckPointBlockValue>(
                PositioningBlockFailureCategory.ScopeNotFound, CheckPointSectionScopeBlock.kKind, detail)));
        fixture.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(block);

        RulePositioningFailure failure = (RulePositioningFailure)await fixture.Strategy.CalculateAsync(
            ValidContext(), CancellationToken.None);

        PositioningBlockFailure<CheckPointBlockValue> expectedFailure =
            new(PositioningBlockFailureCategory.ScopeNotFound, CheckPointSectionScopeBlock.kKind);
        Assert.Multiple(() =>
        {
            Assert.That(failure.TechnicalDiagnostic, Is.EqualTo(
                $"recipe execution / {CheckPointSectionScopeBlock.kKind} / ScopeNotFound: " +
                $"{expectedFailure.Diagnostic} {detail}"));
            Assert.That(failure.Diagnostic, Does.Not.Contain("DMZ"));
        });
    }

    [TestCase(' ')]
    [TestCase('\n')]
    [TestCase('\u00A0')]
    [TestCase('"')]
    [TestCase('\\')]
    public async Task CalculateAsync_KeepsLayerAndSectionCountForHeavilyEscapedNames(char escapedCharacter)
    {
        string longName = "A" + new string(escapedCharacter, 110) + "B";
        StrategyFixture fixture = new()
        {
            Snapshot = Snapshot(kManagementId, kGatewayId, "layer-default", longName)
        };
        fixture.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(
            new CheckPointSectionScopeBlock(
                new CheckPointLayerScopeBlock(CheckPointLayerSelector.InitialLayer()),
                CheckPointSectionSelector.ByNormalizedName(longName)));

        RulePositioningFailure failure = (RulePositioningFailure)await fixture.Strategy.CalculateAsync(
            ValidContext(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(failure.TechnicalDiagnostic, Has.Length.LessThanOrEqualTo(512));
            Assert.That(failure.TechnicalDiagnostic, Does.Match(
                "Searched for section \"A.+\\.\\.\\.\" \\(NormalizedName\\) in layer \"A.+\\.\\.\\.\" with 0 sections\\.$"));
        });
    }

    [TestCase(PositioningBlockFailureCategory.InvalidRecipe, RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase(PositioningBlockFailureCategory.InvalidSnapshot, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(PositioningBlockFailureCategory.ScopeNotFound, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(PositioningBlockFailureCategory.ScopeAmbiguous, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(PositioningBlockFailureCategory.NoInsertionPoint, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase(PositioningBlockFailureCategory.UnexpectedExecutionFailure, RulePositioningFailureCategory.CalculationFailed)]
    [TestCase((PositioningBlockFailureCategory)999, RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAsync_MapsBlockFailuresAfterOneExecution(
        PositioningBlockFailureCategory childCategory,
        RulePositioningFailureCategory expected)
    {
        StrategyFixture fixture = new();
        RecordingResultBlock block = new((_, _, _) => Task.FromResult<PositioningBlockResult<CheckPointBlockValue>>(
            new PositioningBlockFailure<CheckPointBlockValue>(childCategory, "test-only")));
        fixture.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(block);

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, expected);
        PositioningBlockFailure<CheckPointBlockValue> expectedFailure = new(childCategory, "test-only");
        AssertKnownDiagnostic(
            result,
            "recipe execution",
            childCategory,
            expectedFailure.Diagnostic,
            "test-only");
        Assert.Multiple(() =>
        {
            Assert.That(block.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Catalog.SelectCallCount, Is.EqualTo(1));
        });
    }

    [TestCase("graph")]
    [TestCase("network")]
    [TestCase("guard")]
    [TestCase("matrix")]
    [TestCase("resolver")]
    [TestCase("selection")]
    [TestCase("execution")]
    public async Task CalculateAsync_MapsUnexpectedExceptionsWithoutSensitiveContent(string stage)
    {
        StrategyFixture fixture = new();
        if (stage == "graph") fixture.Graph.Exception = new InvalidOperationException(kSentinel);
        if (stage == "network") fixture.Network.Exception = new InvalidOperationException(kSentinel);
        if (stage == "guard") fixture.Guards.Exception = new InvalidOperationException(kSentinel);
        if (stage == "matrix") fixture.Matrix.Exception = new InvalidOperationException(kSentinel);
        if (stage == "resolver") fixture.Resolver.Exception = new InvalidOperationException(kSentinel);
        if (stage == "selection") fixture.Catalog.SelectionException = new InvalidOperationException(kSentinel);
        if (stage == "execution")
        {
            fixture.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(
                new RecordingResultBlock((_, _, _) => throw new InvalidOperationException(kSentinel)));
        }

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.CalculationFailed);
        Assert.That(((RulePositioningFailure)result).Diagnostic, Does.Not.Contain(kSentinel));
    }

    [Test]
    public async Task CalculateAsync_PropagatesPreCancellationBeforeDependencyWork()
    {
        StrategyFixture fixture = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await fixture.Strategy.CalculateAsync(ValidContext(), cancellation.Token));
        Assert.That(fixture.Catalog.SupportCallCount, Is.Zero);
        Assert.That(fixture.Graph.CallCount, Is.Zero);
    }

    [TestCase("graph")]
    [TestCase("network")]
    [TestCase("guard")]
    [TestCase("matrix")]
    [TestCase("resolver")]
    [TestCase("execution")]
    public async Task CalculateAsync_PropagatesInFlightCallerCancellation(string stage)
    {
        StrategyFixture fixture = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (stage == "graph") fixture.Graph.Pending = started;
        if (stage == "network") fixture.Network.Pending = started;
        if (stage == "guard") fixture.Guards.Pending = started;
        if (stage == "matrix") fixture.Matrix.Pending = started;
        if (stage == "resolver") fixture.Resolver.Pending = started;
        if (stage == "execution")
        {
            RecordingResultBlock block = new(async (_, _, token) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            });
            fixture.Catalog.Recipe = new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(block);
        }
        using CancellationTokenSource cancellation = new();
        Task<RulePositioningResult> calculation = fixture.Strategy.CalculateAsync(ValidContext(), cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        cancellation.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(async () => await calculation);
    }

    [Test]
    public async Task CalculateAsync_ObservesCancellationTriggeredDuringSynchronousSelection()
    {
        StrategyFixture fixture = new();
        using CancellationTokenSource cancellation = new();
        fixture.Catalog.SelectionAction = cancellation.Cancel;

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await fixture.Strategy.CalculateAsync(ValidContext(), cancellation.Token));
        Assert.That(fixture.RootExecutionCount, Is.Zero);
    }

    [Test]
    public async Task CalculateAsync_MapsUnrelatedCancellationToCalculationFailure()
    {
        StrategyFixture fixture = new();
        fixture.Graph.Exception = new OperationCanceledException(new CancellationToken(true));

        RulePositioningResult result = await fixture.Strategy.CalculateAsync(ValidContext(), CancellationToken.None);

        AssertFailure(result, RulePositioningFailureCategory.CalculationFailed);
    }

    [Test]
    public async Task CalculateAsync_PropagatesExceptionCarryingSameCancellableToken()
    {
        StrategyFixture fixture = new();
        using CancellationTokenSource cancellation = new();
        fixture.Graph.Exception = new OperationCanceledException(cancellation.Token);

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await fixture.Strategy.CalculateAsync(ValidContext(), cancellation.Token));
        Assert.That(cancellation.IsCancellationRequested, Is.False);
    }

    [Test]
    public async Task CalculateAsync_IsSafeForConcurrentCalculationsOnOneInstance()
    {
        ConcurrentBag<(int ManagementId, int GatewayId)> reads = [];
        DynamicGraphReader graph = new(reads);
        RecordingMatrixReader matrix = new(DesignatedZoneMatrixReadResult.Success(new DesignatedZoneMatrixReadValue([])));
        DynamicZoneResolver resolver = new();
        RecordingCatalog catalog = new() { Recipe = StructuralRecipe() };
        RecordingNetworkResolver network = new(NetworkInput(), []);
        RecordingServiceResolver services = new(RequestedServices(), []);
        RecordingGuardReader guards = new([]);
        CheckPointRulePositioningStrategy strategy = new(
            graph, network, services, guards, matrix, resolver, catalog);
        RulePositioningContext first = ValidContext(101, 201);
        RulePositioningContext second = ValidContext(102, 202);

        RulePositioningResult[] results = await Task.WhenAll(
            strategy.CalculateAsync(first, CancellationToken.None),
            strategy.CalculateAsync(second, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(results.Cast<RulePositioningSuccess>().Select(result =>
                ((CheckPointRulePosition)result.Position).LayerUid),
                Is.EquivalentTo(["layer-201", "layer-202"]));
            Assert.That(reads, Is.EquivalentTo(new[] { (101, 201), (102, 202) }));
            Assert.That(matrix.CallCount, Is.EqualTo(2));
            Assert.That(network.CallCount, Is.EqualTo(2));
            Assert.That(services.CallCount, Is.EqualTo(2));
            Assert.That(guards.CallCount, Is.EqualTo(2));
        });
    }

    [Test]
    public void AddRulePositioning_RegistersBothNonOverlappingPositioningStrategies()
    {
        ServiceCollection services = new();

        services.AddRulePositioning();

        ServiceDescriptor[] strategies = services
            .Where(service => service.ServiceType == typeof(IRulePositioningStrategy))
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(strategies, Has.Length.EqualTo(2));
            Assert.That(strategies, Has.All.Property(nameof(ServiceDescriptor.Lifetime)).EqualTo(ServiceLifetime.Singleton));
            Assert.That(services, Has.Some.Matches<ServiceDescriptor>(service =>
                service is not null && service.ServiceType == typeof(IRulebaseGraphSnapshotReader)
                && service.ImplementationType == typeof(RulebaseGraphSnapshotReader)));
            Assert.That(services, Has.Some.Matches<ServiceDescriptor>(service =>
                service is not null && service.ServiceType == typeof(ICheckPointPositioningRecipeCatalog)
                && service.ImplementationType == typeof(CheckPointPositioningRecipeCatalog)));
            Assert.That(services, Has.Some.Matches<ServiceDescriptor>(service =>
                service is not null && service.ServiceType == typeof(ICreationRuleServiceResolver)
                && service.ImplementationType == typeof(CreationRuleServiceResolver)));
            Assert.That(services, Has.Some.Matches<ServiceDescriptor>(service =>
                service is not null && service.ServiceType == typeof(IRulePositioningWorkflowCaller)
                && service.ImplementationType == typeof(RulePositioningWorkflowCaller)));
        });
    }

    [Test]
    public void Contracts_RejectNullSuccessValuesAndUseConservativeUnknownDiagnostics()
    {
        Assert.Throws<ArgumentNullException>(() => CheckPointRecipeSelectionResult.Success(null!));
        Assert.That(((CheckPointRecipeSelectionFailureCategory)999).GetDiagnostic(),
            Is.EqualTo("The Check Point positioning recipe catalog is invalid."));
    }

    [Test]
    public void Constructor_RejectsNullDependencies()
    {
        StrategyFixture fixture = new();
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                null!, fixture.Network, fixture.Services, fixture.Guards, fixture.Matrix, fixture.Resolver, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, null!, fixture.Services, fixture.Guards, fixture.Matrix, fixture.Resolver, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, fixture.Network, null!, fixture.Guards, fixture.Matrix, fixture.Resolver, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, fixture.Network, fixture.Services, null!, fixture.Matrix, fixture.Resolver, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, fixture.Network, fixture.Services, fixture.Guards, null!, fixture.Resolver, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, fixture.Network, fixture.Services, fixture.Guards, fixture.Matrix, null!, fixture.Catalog));
            Assert.Throws<ArgumentNullException>(() => new CheckPointRulePositioningStrategy(
                fixture.Graph, fixture.Network, fixture.Services, fixture.Guards, fixture.Matrix, fixture.Resolver, null!));
        });
    }

    private static PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue> StructuralRecipe() =>
        new(new EndOfBlock(new CheckPointLayerScopeBlock(CheckPointLayerSelector.InitialLayer())));

    [Test]
    public async Task CalculateAsync_GatewaysSharingTheGraphGetOneCalculationPerOperation()
    {
        List<string> order = [];
        StrategyFixture fixture = new(order)
        {
            Snapshot = Snapshot(kManagementId, kGatewayId, "layer-uid"),
            Zones = [new() { Id = 1, CriterionId = kCriterionId, Name = "Zone" }],
            ZoneInput = ZoneInput()
        };
        (RulePositioningContext first, RulePositioningContext second) = ContextsOfTwoGateways();

        RulePositioningResult firstResult;
        RulePositioningResult secondResult;
        using (RulePositioningOperationScope.Begin())
        {
            firstResult = await fixture.Strategy.CalculateAsync(first, CancellationToken.None);
            secondResult = await fixture.Strategy.CalculateAsync(second, CancellationToken.None);
        }

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Graph.CallCount, Is.EqualTo(2));
            Assert.That(fixture.Network.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Services.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Guards.CallCount, Is.EqualTo(1));
            Assert.That(fixture.RootExecutionCount, Is.EqualTo(1));
            Assert.That(secondResult, Is.SameAs(firstResult));
            Assert.That(firstResult, Is.TypeOf<RulePositioningSuccess>());
        });
    }

    [Test]
    public async Task CalculateAsync_WithoutOperationScopeCalculatesEveryGateway()
    {
        List<string> order = [];
        StrategyFixture fixture = new(order)
        {
            Snapshot = Snapshot(kManagementId, kGatewayId, "layer-uid"),
            Zones = [new() { Id = 1, CriterionId = kCriterionId, Name = "Zone" }],
            ZoneInput = ZoneInput()
        };
        (RulePositioningContext first, RulePositioningContext second) = ContextsOfTwoGateways();

        await fixture.Strategy.CalculateAsync(first, CancellationToken.None);
        await fixture.Strategy.CalculateAsync(second, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Network.CallCount, Is.EqualTo(2));
            Assert.That(fixture.Services.CallCount, Is.EqualTo(2));
            Assert.That(fixture.Guards.CallCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task CalculateAsync_OtherRequestTaskOnTheSameGraphIsCalculatedAgain()
    {
        List<string> order = [];
        StrategyFixture fixture = new(order)
        {
            Snapshot = Snapshot(kManagementId, kGatewayId, "layer-uid"),
            Zones = [new() { Id = 1, CriterionId = kCriterionId, Name = "Zone" }],
            ZoneInput = ZoneInput()
        };
        RulePositioningContext first = ValidContext();
        WfReqTask otherRequestTask = new()
        {
            Id = first.ParentRequestTask.Id + 1,
            TicketId = first.ParentRequestTask.TicketId,
            TaskNumber = 2,
            TaskType = first.ParentRequestTask.TaskType,
            RequestAction = first.ParentRequestTask.RequestAction,
            ManagementId = first.ParentRequestTask.ManagementId,
            OnManagement = first.ParentRequestTask.OnManagement
        };
        otherRequestTask.SetDeviceList([kGatewayId]);
        WfImplTask otherImplementationTask = new(first.ImplementationTask) { Id = first.ImplementationTask.Id + 1, ReqTaskId = otherRequestTask.Id };
        RulePositioningContext second = first with
        {
            ParentRequestTask = otherRequestTask,
            ImplementationTask = otherImplementationTask,
            TicketRequestTasks = [first.ParentRequestTask, otherRequestTask]
        };

        using (RulePositioningOperationScope.Begin())
        {
            await fixture.Strategy.CalculateAsync(first, CancellationToken.None);
            await fixture.Strategy.CalculateAsync(second, CancellationToken.None);
        }

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Graph.CallCount, Is.EqualTo(2));
            Assert.That(fixture.Network.CallCount, Is.EqualTo(2));
            Assert.That(fixture.RootExecutionCount, Is.EqualTo(2));
        });
    }

    /// <summary>Contexts of one request task on two gateways whose graph readers return the same graph.</summary>
    private static (RulePositioningContext First, RulePositioningContext Second) ContextsOfTwoGateways()
    {
        const int secondGatewayId = kGatewayId + 1;
        RulePositioningContext first = ValidContext();
        first.ParentRequestTask.SetDeviceList([kGatewayId, secondGatewayId]);
        WfImplTask secondImplementationTask = new(first.ImplementationTask)
        {
            Id = first.ImplementationTask.Id + 1,
            DeviceId = secondGatewayId
        };
        Device secondGateway = new()
        {
            Id = secondGatewayId,
            DeviceType = first.TargetGateway.DeviceType,
            Management = first.TargetManagement
        };
        RulePositioningContext second = first with { ImplementationTask = secondImplementationTask, TargetGateway = secondGateway };
        return (first, second);
    }

    private static RulePositioningContext ValidContext(
        int managementId = kManagementId,
        int gatewayId = kGatewayId)
    {
        Management management = new() { Id = managementId };
        WfReqTask requestTask = new()
        {
            Id = gatewayId + 100,
            TicketId = gatewayId + 200,
            TaskNumber = 1,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString(),
            ManagementId = managementId,
            OnManagement = management
        };
        requestTask.SetDeviceList([gatewayId]);
        return new RulePositioningContext(
            new WfImplTask
            {
                Id = gatewayId + 300,
                ReqTaskId = requestTask.Id,
                TicketId = requestTask.TicketId,
                TaskType = WfTaskType.access.ToString(),
                ImplAction = RequestAction.create.ToString(),
                DeviceId = gatewayId,
                ManagementId = managementId
            },
            requestTask,
            new Device
            {
                Id = gatewayId,
                DeviceType = new DeviceType { Id = kCheckPointDeviceTypeId },
                Management = management
            },
            management,
            new GatewayDeviceSpecificSettings { PositioningAlgorithm = kAlgorithm },
            [requestTask],
            new RulePositioningConfiguration(kCriterionId, false, "Internet"));
    }

    private static RulebaseGraphSnapshot Snapshot(
        int managementId, int gatewayId, string layerUid, string layerName = "Layer")
    {
        Rulebase layer = new()
        {
            Id = gatewayId + 1000,
            MgmtId = managementId,
            Uid = layerUid,
            Name = layerName,
            Rules = []
        };
        RulebaseLink initial = new()
        {
            GatewayId = gatewayId,
            NextRulebaseId = (int)layer.Id,
            LinkType = RulebaseLinkTypes.Ordered,
            IsInitial = true
        };
        return new RulebaseGraphSnapshot(managementId, gatewayId, [layer], [initial]);
    }

    private static CreationRuleZoneInput ZoneInput() => new(
        kCriterionId,
        [new PositioningZoneReference(1, "zone-1", "Zone", false, false, PositioningZoneKind.Persisted)],
        [new PositioningZoneReference(1, "zone-1", "Zone", false, false, PositioningZoneKind.Persisted)],
        ZoneCoverage.Complete,
        ZoneCoverage.Complete);

    private static CreationRuleNetworkInput NetworkInput() => new(
        [new IPAddressRange(IPAddress.Parse("10.0.0.1"))],
        [new IPAddressRange(IPAddress.Parse("10.0.1.1"))]);

    private static IReadOnlyList<NetworkService> RequestedServices() =>
        [new NetworkService { ProtoId = 6, DestinationPort = 443, DestinationPortEnd = 443 }];

    private static RulePositioningContext? InvalidContext(DirectInvalidContext invalid)
    {
        RulePositioningContext context = ValidContext();
        switch (invalid)
        {
            case DirectInvalidContext.NullContext:
                return null;
            case DirectInvalidContext.MissingGateway:
                return context with { TargetGateway = null! };
            case DirectInvalidContext.MissingDeviceType:
                context.TargetGateway.DeviceType = null!;
                break;
            case DirectInvalidContext.MissingManagement:
                return context with { TargetManagement = null! };
            case DirectInvalidContext.MissingRequestTask:
                return context with { ParentRequestTask = null! };
            case DirectInvalidContext.MissingTicketTasks:
                return context with { TicketRequestTasks = null };
            case DirectInvalidContext.MissingSettings:
                return context with { EffectiveSettings = null! };
            case DirectInvalidContext.InvalidGatewayId:
                context.TargetGateway.Id = 0;
                break;
            case DirectInvalidContext.InvalidManagementId:
                context.TargetManagement.Id = 0;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(invalid));
        }
        return context;
    }

    private static void AssertFailure(RulePositioningResult result, RulePositioningFailureCategory expected)
    {
        RulePositioningFailure failure = (RulePositioningFailure)result;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Category, Is.EqualTo(expected));
            Assert.That(failure.Diagnostic, Is.EqualTo(new RulePositioningFailure(expected).Diagnostic));
        });
    }

    private static void AssertKnownDiagnostic(
        RulePositioningResult result,
        string expectedStage,
        Enum expectedSpecificCategory,
        string expectedDiagnostic,
        string? expectedBlockKind = null)
    {
        string block = expectedBlockKind == null ? "" : $" / {expectedBlockKind}";
        string expected = $"{expectedStage}{block} / {expectedSpecificCategory}: {expectedDiagnostic}";
        string? technicalDiagnostic = ((RulePositioningFailure)result).TechnicalDiagnostic;
        Assert.Multiple(() =>
        {
            Assert.That(technicalDiagnostic, Is.EqualTo(expected));
            Assert.That(technicalDiagnostic, Does.Not.Contain(kSentinel));
        });
    }

    private static void AssertDownstream(
        StrategyFixture fixture,
        int graph,
        int matrix,
        int resolver,
        int selection,
        int execution)
    {
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Graph.CallCount, Is.EqualTo(graph));
            Assert.That(fixture.Matrix.CallCount, Is.EqualTo(matrix));
            Assert.That(fixture.Resolver.CallCount, Is.EqualTo(resolver));
            Assert.That(fixture.Catalog.SelectCallCount, Is.EqualTo(selection));
            Assert.That(fixture.RootExecutionCount, Is.EqualTo(execution));
        });
    }

    private sealed class StrategyFixture
    {
        public RecordingGraphReader Graph { get; }
        public RecordingNetworkResolver Network { get; }
        public RecordingServiceResolver Services { get; }
        public RecordingGuardReader Guards { get; }
        public RecordingMatrixReader Matrix { get; }
        public RecordingZoneResolver Resolver { get; }
        public RecordingCatalog Catalog { get; }
        public CheckPointRulePositioningStrategy Strategy { get; }
        public CheckPointPositioningContext? ExecutionContext { get; set; }
        public CancellationToken ExecutionToken { get; set; }
        public int RootExecutionCount { get; set; }
        public CheckPointRulePosition? ReturnedPosition { get; set; }

        public RulebaseGraphSnapshot Snapshot
        {
            set => Graph.Result = RulebaseGraphReadResult.Success(new RulebaseGraphReadValue(value, 1));
        }

        public List<NetworkZone> Zones
        {
            set => Matrix.Result = DesignatedZoneMatrixReadResult.Success(new DesignatedZoneMatrixReadValue(value));
        }

        public CreationRuleZoneInput ZoneInput
        {
            set => Resolver.Result = CreationRuleZoneResolutionResult.Success(value);
        }

        public StrategyFixture(List<string>? order = null)
        {
            List<string> operationOrder = order ?? [];
            Graph = new RecordingGraphReader(
                RulebaseGraphReadResult.Success(new RulebaseGraphReadValue(
                    Snapshot(kManagementId, kGatewayId, "layer-default"), 1)), operationOrder);
            Network = new RecordingNetworkResolver(NetworkInput(), operationOrder);
            Services = new RecordingServiceResolver(RequestedServices(), operationOrder);
            Guards = new RecordingGuardReader(operationOrder);
            Matrix = new RecordingMatrixReader(
                DesignatedZoneMatrixReadResult.Success(new DesignatedZoneMatrixReadValue([])), operationOrder);
            Resolver = new RecordingZoneResolver(CreationRuleZoneResolutionResult.Success(ZoneInput()), operationOrder);
            Catalog = new RecordingCatalog(operationOrder) { Recipe = CreateDefaultRecipe() };
            Strategy = new CheckPointRulePositioningStrategy(
                Graph, Network, Services, Guards, Matrix, Resolver, Catalog);

            PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue> CreateDefaultRecipe()
            {
                IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> structural =
                    new EndOfBlock(new CheckPointLayerScopeBlock(CheckPointLayerSelector.InitialLayer()));
                return new PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>(
                    new RecordingPassThroughBlock(structural, operationOrder, invocation =>
                    {
                        ExecutionContext = invocation.Context;
                        ExecutionToken = invocation.Token;
                        RootExecutionCount++;
                        ReturnedPosition = ((CheckPointPositionValue)invocation.ChildValues[0]).Position;
                    }));
            }
        }
    }

    private sealed class RecordingNetworkResolver(
        CreationRuleNetworkInput input,
        List<string> order) : ICreationRuleNetworkInputResolver
    {
        public CreationRuleNetworkResolutionResult Result { get; set; } =
            CreationRuleNetworkResolutionResult.Success(input);
        public CreationRuleNetworkInput Input { get; } = input;
        public Exception? Exception { get; set; }
        public TaskCompletionSource? Pending { get; set; }
        public int CallCount { get; private set; }
        public WfReqTask? RequestTask { get; private set; }
        public IReadOnlyCollection<WfReqTask>? TicketTasks { get; private set; }

        public async Task<CreationRuleNetworkResolutionResult> ResolveAsync(
            WfReqTask accessTask,
            IReadOnlyCollection<WfReqTask> ticketTasks,
            CancellationToken cancellationToken)
        {
            CallCount++;
            RequestTask = accessTask;
            TicketTasks = ticketTasks;
            order.Add("network");
            if (Exception != null) throw Exception;
            if (Pending != null)
            {
                Pending.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return Result;
        }
    }

    private sealed class RecordingServiceResolver(
        IReadOnlyList<NetworkService> services,
        List<string> order) : ICreationRuleServiceResolver
    {
        public CreationRuleServiceResolutionResult Result { get; set; } =
            CreationRuleServiceResolutionResult.Success(services);
        public Exception? Exception { get; set; }
        public int CallCount { get; private set; }
        public WfReqTask? RequestTask { get; private set; }
        public IReadOnlyCollection<WfReqTask>? TicketTasks { get; private set; }

        public Task<CreationRuleServiceResolutionResult> ResolveAsync(
            WfReqTask accessTask,
            IReadOnlyCollection<WfReqTask> ticketTasks,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            RequestTask = accessTask;
            TicketTasks = ticketTasks;
            order.Add("service");
            if (Exception != null)
            {
                throw Exception;
            }
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingGuardReader(List<string> order) : ICheckPointLayerGuardSnapshotReader
    {
        public CheckPointLayerGuardReadResult? Result { get; set; }
        public Exception? Exception { get; set; }
        public TaskCompletionSource? Pending { get; set; }
        public int CallCount { get; private set; }
        public long ImportId { get; private set; }
        public CheckPointLayerGuardSnapshot Snapshot { get; private set; } =
            new(kManagementId, kGatewayId, 1, []);

        public async Task<CheckPointLayerGuardReadResult> ReadAsync(
            RulebaseGraphSnapshot graph,
            long importId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            ImportId = importId;
            Snapshot = new CheckPointLayerGuardSnapshot(
                graph.ManagementId, graph.GatewayId, importId, []);
            order.Add("guard");
            if (Exception != null) throw Exception;
            if (Pending != null)
            {
                Pending.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return Result ?? CheckPointLayerGuardReadResult.Success(Snapshot);
        }
    }

    public enum DirectInvalidContext
    {
        NullContext,
        MissingGateway,
        MissingDeviceType,
        MissingManagement,
        MissingRequestTask,
        MissingTicketTasks,
        MissingSettings,
        InvalidGatewayId,
        InvalidManagementId
    }

    private sealed class RecordingGraphReader(
        RulebaseGraphReadResult result,
        List<string> order) : IRulebaseGraphSnapshotReader
    {
        public RulebaseGraphReadResult Result { get; set; } = result;
        public Exception? Exception { get; set; }
        public TaskCompletionSource? Pending { get; set; }
        public int CallCount { get; private set; }
        public int ManagementId { get; private set; }
        public int GatewayId { get; private set; }
        public CancellationToken Token { get; private set; }

        public async Task<RulebaseGraphReadResult> ReadAsync(int managementId, int gatewayId, CancellationToken cancellationToken)
        {
            CallCount++;
            ManagementId = managementId;
            GatewayId = gatewayId;
            Token = cancellationToken;
            order.Add("graph");
            if (Exception != null) throw Exception;
            if (Pending != null)
            {
                Pending.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return Result;
        }
    }

    private sealed class RecordingMatrixReader(
        DesignatedZoneMatrixReadResult result,
        List<string>? order = null) : IDesignatedZoneMatrixReader
    {
        public DesignatedZoneMatrixReadResult Result { get; set; } = result;
        public Exception? Exception { get; set; }
        public TaskCompletionSource? Pending { get; set; }
        public int CallCount { get; private set; }
        public CancellationToken Token { get; private set; }

        public async Task<DesignatedZoneMatrixReadResult> ReadAsync(
            int criterionId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            Token = cancellationToken;
            order?.Add("matrix");
            if (Exception != null) throw Exception;
            if (Pending != null)
            {
                Pending.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return Result;
        }
    }

    private sealed class RecordingZoneResolver(
        CreationRuleZoneResolutionResult result,
        List<string> order) : ICreationRuleZoneResolver
    {
        public CreationRuleZoneResolutionResult Result { get; set; } = result;
        public Exception? Exception { get; set; }
        public TaskCompletionSource? Pending { get; set; }
        public int CallCount { get; private set; }
        public CreationRuleNetworkInput? NetworkInput { get; private set; }
        public IReadOnlyCollection<NetworkZone>? Zones { get; private set; }
        public CancellationToken Token { get; private set; }

        public async Task<CreationRuleZoneResolutionResult> ResolveAsync(
            CreationRuleNetworkInput networkInput,
            IReadOnlyCollection<NetworkZone> networkZones,
            RulePositioningConfiguration configuration,
            CancellationToken cancellationToken)
        {
            CallCount++;
            NetworkInput = networkInput;
            Zones = networkZones;
            Token = cancellationToken;
            order.Add("resolve");
            if (Exception != null) throw Exception;
            if (Pending != null)
            {
                Pending.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return Result;
        }
    }

    private sealed class RecordingCatalog(List<string>? order = null) : ICheckPointPositioningRecipeCatalog
    {
        public bool Supports { get; set; } = true;
        public Exception? SupportException { get; set; }
        public Exception? SelectionException { get; set; }
        public Action? SelectionAction { get; set; }
        public CheckPointRecipeSelectionResult? SelectionResult { get; set; }
        public PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>? Recipe { get; set; }
        public int SupportCallCount { get; private set; }
        public int SelectCallCount { get; private set; }
        public List<ProvisioningPositioningAlgorithm> SupportedAlgorithms { get; } = [];
        public ProvisioningPositioningAlgorithm SelectedAlgorithm { get; private set; }
        public CheckPointLayerGuardZonePairPositioningInput? PositioningInput { get; private set; }
        public string? NormalizedSectionName { get; private set; }

        public bool SupportsAlgorithm(ProvisioningPositioningAlgorithm positioningAlgorithm)
        {
            SupportCallCount++;
            SupportedAlgorithms.Add(positioningAlgorithm);
            if (SupportException != null) throw SupportException;
            return Supports;
        }

        public CheckPointRecipeSelectionResult SelectRecipe(
            ProvisioningPositioningAlgorithm positioningAlgorithm,
            CheckPointLayerGuardZonePairPositioningInput positioningInput,
            string normalizedSectionName)
        {
            SelectCallCount++;
            SelectedAlgorithm = positioningAlgorithm;
            PositioningInput = positioningInput;
            NormalizedSectionName = normalizedSectionName;
            order?.Add("select");
            if (SelectionException != null) throw SelectionException;
            SelectionAction?.Invoke();
            return SelectionResult ?? CheckPointRecipeSelectionResult.Success(Recipe!);
        }
    }

    private sealed class RecordingPassThroughBlock : IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>
    {
        private static readonly PositioningBlockRole kPositionRole = new("check-point.position");
        private readonly Action<BlockInvocation> onExecute;
        private readonly List<string> order;

        public RecordingPassThroughBlock(
            IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> child,
            List<string> order,
            Action<BlockInvocation> onExecute)
        {
            Children = [child];
            RequiredChildRoles = [kPositionRole];
            this.order = order;
            this.onExecute = onExecute;
        }

        public string Kind => "test.recording-root";
        public PositioningBlockRole OutputRole => kPositionRole;
        public IReadOnlyList<IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>> Children { get; }
        public IReadOnlyList<PositioningBlockRole> RequiredChildRoles { get; }

        public Task<PositioningBlockResult<CheckPointBlockValue>> EvaluateAsync(
            CheckPointPositioningContext context,
            IReadOnlyList<CheckPointBlockValue> childValues,
            CancellationToken cancellationToken)
        {
            order.Add("execute");
            onExecute(new BlockInvocation(context, childValues, cancellationToken));
            return Task.FromResult<PositioningBlockResult<CheckPointBlockValue>>(
                new PositioningBlockSuccess<CheckPointBlockValue>(childValues[0]));
        }
    }

    private sealed record BlockInvocation(
        CheckPointPositioningContext Context,
        IReadOnlyList<CheckPointBlockValue> ChildValues,
        CancellationToken Token);

    private sealed class RecordingResultBlock(
        Func<CheckPointPositioningContext, IReadOnlyList<CheckPointBlockValue>, CancellationToken,
            Task<PositioningBlockResult<CheckPointBlockValue>>> handler)
        : IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>
    {
        private static readonly PositioningBlockRole kRole = new("test.result");
        public int CallCount { get; private set; }
        public string Kind => "test.result";
        public PositioningBlockRole OutputRole => kRole;
        public IReadOnlyList<IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>> Children => [];
        public IReadOnlyList<PositioningBlockRole> RequiredChildRoles => [];

        public Task<PositioningBlockResult<CheckPointBlockValue>> EvaluateAsync(
            CheckPointPositioningContext context,
            IReadOnlyList<CheckPointBlockValue> childValues,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return handler(context, childValues, cancellationToken);
        }
    }

    private sealed class DynamicGraphReader(ConcurrentBag<(int ManagementId, int GatewayId)> reads)
        : IRulebaseGraphSnapshotReader
    {
        public Task<RulebaseGraphReadResult> ReadAsync(int managementId, int gatewayId, CancellationToken cancellationToken)
        {
            reads.Add((managementId, gatewayId));
            return Task.FromResult(RulebaseGraphReadResult.Success(new RulebaseGraphReadValue(
                Snapshot(managementId, gatewayId, $"layer-{gatewayId}"), 1)));
        }
    }

    private sealed class DynamicZoneResolver : ICreationRuleZoneResolver
    {
        public Task<CreationRuleZoneResolutionResult> ResolveAsync(
            CreationRuleNetworkInput networkInput,
            IReadOnlyCollection<NetworkZone> networkZones,
            RulePositioningConfiguration configuration,
            CancellationToken cancellationToken) => Task.FromResult(
                CreationRuleZoneResolutionResult.Success(ZoneInput()));
    }
}
