using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using FWO.Services.RulePositioning.Blocks;
using FWO.Services.RulePositioning.CheckPoint;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
[NonParallelizable]
internal class RulePositioningWorkflowCallerTest
{
    private const int kManagementId = 11;
    private const int kGatewayManagementId = 12;
    private const int kGatewayId = 21;
    /// <summary>Gateway and management an implementation task is given up for.</summary>
    private static readonly RulePositioningTarget kTarget = new(kGatewayId, kManagementId);
    private const long kRequestTaskId = 31;
    private const long kImplementationTaskId = 41;

    [Test]
    public async Task CalculateAndPersistAsync_LoadsContextCalculatesOnceAndStoresPosition()
    {
        RecordingApiConnection api = new();
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(outcome.FailureCategory, Is.Null);
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
            Assert.That(strategy.Context!.TargetGateway.Id, Is.EqualTo(kGatewayId));
            Assert.That(strategy.Context.TargetManagement.Id, Is.EqualTo(kManagementId));
            Assert.That(strategy.Context.EffectiveSettings.PositioningAlgorithm,
                Is.EqualTo(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase));
            Assert.That(api.TargetReads, Is.EqualTo(1));
            Assert.That(api.SettingsReads, Is.EqualTo(1));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.TicketReads, Is.Zero);
            Assert.That(strategy.Context.TicketRequestTasks, Is.Null);
            Assert.That(api.LastPosition, Is.TypeOf<CheckPointRulePosition>());
        });
    }

    [TestCase(null)]
    [TestCase(kGatewayManagementId)]
    public async Task CalculateAndPersistAsync_UsesCrossManagementGatewayOwner(
        int? implementationManagementId)
    {
        RecordingApiConnection api = new() { TargetManagementId = kGatewayManagementId };
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.ManagementId = implementationManagementId;

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(strategy.Context!.TargetManagement.Id, Is.EqualTo(kGatewayManagementId));
            Assert.That(api.TargetReads, Is.EqualTo(1));
            Assert.That(api.SettingsReads, Is.EqualTo(1));
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
            Assert.That(api.LastPosition, Is.TypeOf<CheckPointRulePosition>());
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_RejectsExplicitManagementThatDiffersFromGatewayOwnerBeforeSettings()
    {
        RecordingApiConnection api = new() { TargetManagementId = kGatewayManagementId };
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.ManagementId = kManagementId;

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(outcome.FailureCategory, Is.EqualTo(RulePositioningFailureCategory.CalculationFailed));
            Assert.That(api.TargetReads, Is.EqualTo(1));
            Assert.That(api.SettingsReads, Is.Zero);
            Assert.That(api.ConfigReads, Is.Zero);
            Assert.That(api.TicketReads, Is.Zero);
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.LastPosition, Is.Null);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_UsesGatewayOwnerWithoutRequestOrImplementationManagement()
    {
        RecordingApiConnection api = new() { TargetManagementId = kGatewayManagementId };
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.ManagementId = null;
        implementationTask.ManagementId = null;

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(strategy.Context!.TargetManagement.Id, Is.EqualTo(kGatewayManagementId));
            Assert.That(api.SettingsReads, Is.EqualTo(1));
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
        });
    }

    [TestCase(null)]
    [TestCase(0)]
    public async Task CustomerAlgorithm_WithoutRequestManagementLoadsTicketAndStoresPosition(
        int? requestManagementId)
    {
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection,
            TargetManagementId = kGatewayManagementId
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.ManagementId = requestManagementId;
        implementationTask.ManagementId = null;
        WfReqTask persistedParent = TicketTask(kRequestTaskId, requestTask.TaskNumber, kManagementId);
        List<WfReqTask> expectedTicketTasks = [persistedParent];
        api.Ticket = new WfTicket
        {
            Id = requestTask.TicketId,
            Tasks = [persistedParent]
        };

        RulePositioningWorkflowOutcome outcome = await Caller(api, strategy).CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(api.TargetReads, Is.EqualTo(1));
            Assert.That(api.SettingsReads, Is.EqualTo(1));
            Assert.That(api.TicketReads, Is.EqualTo(1));
            Assert.That(api.ConfigReads, Is.EqualTo(1));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.LastPosition, Is.TypeOf<CheckPointRulePosition>());
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
            Assert.That(strategy.Context?.ParentRequestTask, Is.SameAs(requestTask));
            Assert.That(strategy.Context?.TargetManagement.Id, Is.EqualTo(kGatewayManagementId));
            Assert.That(strategy.Context?.TicketRequestTasks, Is.EqualTo(expectedTicketTasks));
        });
    }

    [TestCase(InvalidTargetCase.Missing)]
    [TestCase(InvalidTargetCase.Duplicate)]
    [TestCase(InvalidTargetCase.WrongGateway)]
    [TestCase(InvalidTargetCase.MissingManagement)]
    [TestCase(InvalidTargetCase.InvalidManagement)]
    public async Task CalculateAndPersistAsync_RejectsInvalidGatewayResultBeforeSettings(
        InvalidTargetCase invalidTargetCase)
    {
        RecordingApiConnection api = new();
        switch (invalidTargetCase)
        {
            case InvalidTargetCase.Missing:
                api.TargetCount = 0;
                break;
            case InvalidTargetCase.Duplicate:
                api.TargetCount = 2;
                break;
            case InvalidTargetCase.WrongGateway:
                api.TargetGatewayId = kGatewayId + 1;
                break;
            case InvalidTargetCase.MissingManagement:
                api.TargetHasManagement = false;
                break;
            case InvalidTargetCase.InvalidManagement:
                api.TargetManagementId = 0;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(invalidTargetCase));
        }
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(api.TargetReads, Is.EqualTo(1));
            Assert.That(api.SettingsReads, Is.Zero);
            Assert.That(strategy.CalculationCount, Is.Zero);
        });
    }

    [TestCase(null)]
    [TestCase(kGatewayManagementId)]
    public async Task CustomerAlgorithm_LoadsOrderedTicketContainerAndUsesGatewayOwner(
        int? implementationManagementId)
    {
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection,
            TargetManagementId = kGatewayManagementId
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.ManagementId = implementationManagementId;
        WfReqTask persistedParent = TicketTask(kRequestTaskId, 3, kManagementId);
        WfReqTask earlier = TicketTask(51, 1, 999);
        WfReqTask middle = TicketTask(61, 2, kGatewayManagementId);
        WfReqTask otherTicket = TicketTask(71, 1, kManagementId);
        otherTicket.TicketId = requestTask.TicketId + 1;
        List<WfReqTask> expectedTicketTasks = [earlier, middle, persistedParent];
        api.Ticket = new WfTicket
        {
            Id = requestTask.TicketId,
            Tasks =
            [
                persistedParent,
                middle,
                otherTicket,
                earlier
            ]
        };

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(api.TicketReads, Is.EqualTo(1));
            Assert.That(strategy.Context!.ParentRequestTask, Is.SameAs(requestTask));
            Assert.That(strategy.Context.TargetManagement.Id, Is.EqualTo(kGatewayManagementId));
            Assert.That(strategy.Context.TicketRequestTasks, Is.EqualTo(expectedTicketTasks));
            Assert.That(strategy.Context.TicketRequestTasks, Is.Not.SameAs(api.Ticket.Tasks));
            Assert.That(strategy.Context.TicketRequestTasks!.Count(task => task.Id == requestTask.Id), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CustomerAlgorithm_UsesSettingsChangedAfterServiceConstruction()
    {
        SimulatedGlobalConfig startupConfig = new()
        {
            DesignatedZoneMatrixId = 5,
            AutoCalculateInternetZone = true
        };
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection,
            CurrentDesignatedZoneMatrixId = 17,
            CurrentAutoCalculateInternetZone = false
        };
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        api.Ticket = new WfTicket
        {
            Id = requestTask.TicketId,
            Tasks = [TicketTask(kRequestTaskId, 1, kManagementId)]
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        RulePositioningWorkflowCaller caller = Caller(api, strategy, startupConfig);

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(api.ConfigReads, Is.EqualTo(1));
            Assert.That(strategy.Context!.Configuration!.DesignatedZoneMatrixId, Is.EqualTo(17));
            Assert.That(strategy.Context.Configuration.AutoCalculateInternetZone, Is.False);
            Assert.That(startupConfig.DesignatedZoneMatrixId, Is.EqualTo(5));
            Assert.That(startupConfig.AutoCalculateInternetZone, Is.True);
        });
    }

    [Test]
    public async Task CustomerAlgorithm_MalformedTicketClearsStalePositionWithoutCalculation()
    {
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection,
            Ticket = new WfTicket { Id = 999 }
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.TicketReads, Is.EqualTo(1));
            Assert.That(api.LastPosition, Is.Null);
        });
    }

    [Test]
    public async Task CustomerAlgorithm_TicketWithoutRuleTaskClearsWithoutCalculation()
    {
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection,
            Ticket = new WfTicket { Id = 71, Tasks = [TicketTask(51, 1, kManagementId)] }
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.TicketReads, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CustomerAlgorithm_MissingTicketIdentityClearsBeforeTicketQuery()
    {
        RecordingApiConnection api = new()
        {
            PositioningAlgorithm = ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection
        };
        RecordingStrategy strategy = new(Success(
            ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection));
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.TicketId = 0;

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.TicketReads, Is.Zero);
        });
    }

    [TestCase(RulePositioningFailureCategory.InvalidInput)]
    [TestCase(RulePositioningFailureCategory.UnsupportedTask)]
    [TestCase(RulePositioningFailureCategory.ConfigurationInvalid)]
    [TestCase(RulePositioningFailureCategory.PositioningMethodNotImplemented)]
    [TestCase(RulePositioningFailureCategory.StrategyRegistrationAmbiguous)]
    [TestCase(RulePositioningFailureCategory.CalculationFailed)]
    public async Task CalculateAndPersistAsync_ClearsEveryTypedCalculationFailure(
        RulePositioningFailureCategory category)
    {
        RecordingApiConnection api = new();
        RecordingStrategy strategy = new(new RulePositioningFailure(category));
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(outcome.FailureCategory, Is.EqualTo(category));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.LastPosition, Is.Null);
        });
    }

    [TestCase(CheckPointSectionScopeBlock.kKind)]
    [TestCase(CheckPointLayerGuardScopeBlock.kKind)]
    public async Task CalculateAndPersistAsync_LogsBlockKindWithKnownScopeFailure(string blockKind)
    {
        string technicalDiagnostic =
            $"recipe execution / {blockKind} / ScopeNotFound: " +
            "The requested positioning scope was not found.";
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(
            api,
            new RecordingStrategy(new RulePositioningFailure(
                RulePositioningFailureCategory.CalculationFailed,
                technicalDiagnostic)));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        string output = await ConsoleOutput.CaptureAsync(async () =>
            await caller.CalculateAndPersistAsync(requestTask, implementationTask, CancellationToken.None));

        List<string> errorLines = CalculationErrorLines(output);
        Assert.Multiple(() =>
        {
            Assert.That(errorLines, Has.Count.EqualTo(1));
            Assert.That(errorLines[0], Does.Contain("implementation task 41"));
            Assert.That(errorLines[0], Does.Contain("request task 31"));
            Assert.That(errorLines[0], Does.Contain("ticket 71"));
            Assert.That(errorLines[0], Does.Contain("gateway 21"));
            Assert.That(errorLines[0], Does.Contain(nameof(RulePositioningFailureCategory.CalculationFailed)));
            Assert.That(errorLines[0], Does.Contain(nameof(PositioningBlockFailureCategory.ScopeNotFound)));
            Assert.That(errorLines[0], Does.Contain(blockKind));
            Assert.That(errorLines[0], Does.Contain("The requested positioning scope was not found."));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_CategoryOnlyFailureLogsSafeFallback()
    {
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(
            api,
            new RecordingStrategy(new RulePositioningFailure(RulePositioningFailureCategory.InvalidInput)));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        string output = await ConsoleOutput.CaptureAsync(async () =>
            await caller.CalculateAndPersistAsync(requestTask, implementationTask, CancellationToken.None));

        List<string> errorLines = CalculationErrorLines(output);
        Assert.Multiple(() =>
        {
            Assert.That(errorLines, Has.Count.EqualTo(1));
            Assert.That(errorLines[0], Does.Contain(nameof(RulePositioningFailureCategory.InvalidInput)));
            Assert.That(errorLines[0], Does.Contain("The rule-positioning input is invalid."));
        });
    }

    [Test]
    public async Task RecordNotRetriedAsync_WritesFailedUnsupportedTaskWithoutCalculation()
    {
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));

        bool recorded = await caller.RecordNotRetriedAsync(kImplementationTaskId, kTarget);

        Assert.Multiple(() =>
        {
            Assert.That(recorded, Is.True);
            Assert.That(api.StatusWrites, Is.EqualTo(1));
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kFailed));
            Assert.That(api.LastFailure, Is.EqualTo(nameof(RulePositioningFailureCategory.UnsupportedTask)));
            Assert.That(api.AllCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RecordNotRetriedAsync_ReturnsFalseWhenTheStatusCannotBeWritten()
    {
        RecordingApiConnection api = new() { ThrowOnStatusWrite = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));

        Assert.That(await caller.RecordNotRetriedAsync(kImplementationTaskId, kTarget), Is.False);
    }

    [Test]
    [TestCase(99, kManagementId)]
    [TestCase(kGatewayId, 99)]
    public async Task RecordNotRetriedAsync_DoesNotGiveUpATaskWhoseGatewayOrManagementWasChanged(
        int storedGatewayId,
        int storedManagementId)
    {
        RecordingApiConnection api = new() { StoredGatewayId = storedGatewayId, StoredManagementId = storedManagementId };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));

        bool recorded = await caller.RecordNotRetriedAsync(kImplementationTaskId, kTarget);

        Assert.Multiple(() =>
        {
            Assert.That(recorded, Is.False);
            Assert.That(api.StatusWrites, Is.EqualTo(1));
            Assert.That(api.MatchingWrites, Is.Zero);
            Assert.That(api.LastStatus, Is.Null);
        });
    }

    [Test]
    public async Task RecordNotRetriedAsync_GivesUpATaskWithoutGatewayOrManagementOnlyWhileItHasNone()
    {
        RecordingApiConnection api = new() { StoredGatewayId = null, StoredManagementId = null };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));

        bool recorded = await caller.RecordNotRetriedAsync(kImplementationTaskId, new RulePositioningTarget(null, null));

        Assert.Multiple(() =>
        {
            Assert.That(recorded, Is.True);
            Assert.That(api.LastGatewayFilter!.GetType().GetProperty("_is_null")!.GetValue(api.LastGatewayFilter), Is.True);
            Assert.That(api.LastManagementFilter!.GetType().GetProperty("_is_null")!.GetValue(api.LastManagementFilter), Is.True);
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kFailed));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_DiscardsThePositionOfAGatewayChangedDuringTheCalculation()
    {
        // the retry runner released the ticket lock before the calculation, a planner changes the gateway meanwhile
        RecordingApiConnection api = new() { GatewayChangedDuringCalculation = 99 };
        RecordingStrategy strategy = new(Success());
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await Caller(api, strategy).CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TargetChanged));
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
            Assert.That(api.StartWrites, Is.EqualTo(1));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.MatchingWrites, Is.EqualTo(1), "only the start reached the task");
            Assert.That(api.LastPosition, Is.Null, "the position of the previous gateway is not stored");
            Assert.That(api.LastGatewayFilter!.GetType().GetProperty("_eq")!.GetValue(api.LastGatewayFilter), Is.EqualTo(kGatewayId));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_DiscardsThePositionOfAManagementChangedDuringTheCalculation()
    {
        // the database discards the position on a change of the management alone, too; the late result must not restore it
        RecordingApiConnection api = new() { ManagementChangedDuringCalculation = kGatewayManagementId };
        RecordingStrategy strategy = new(Success());
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.ManagementId = kManagementId;

        RulePositioningWorkflowOutcome outcome = await Caller(api, strategy).CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TargetChanged));
            Assert.That(strategy.CalculationCount, Is.EqualTo(1));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.MatchingWrites, Is.EqualTo(1), "only the start reached the task");
            Assert.That(api.LastPosition, Is.Null, "the position calculated for the previous management is not stored");
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kPending), "the task stays in the retry queue");
            Assert.That(api.LastManagementFilter!.GetType().GetProperty("_eq")!.GetValue(api.LastManagementFilter), Is.EqualTo(kManagementId));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_DoesNotCalculateForAManagementChangedBeforeTheStart()
    {
        RecordingApiConnection api = new() { StoredManagementId = kGatewayManagementId };
        RecordingStrategy strategy = new(Success());
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.ManagementId = kManagementId;

        RulePositioningWorkflowOutcome outcome = await Caller(api, strategy).CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TargetChanged));
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.MatchingWrites, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_DoesNotCalculateForAGatewayChangedBeforeTheStart()
    {
        RecordingApiConnection api = new() { StoredGatewayId = 99 };
        RecordingStrategy strategy = new(Success());
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await Caller(api, strategy).CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TargetChanged));
            Assert.That(api.StartWrites, Is.EqualTo(1));
            Assert.That(api.TargetReads, Is.Zero);
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.PositionWrites, Is.Zero);
            Assert.That(api.MatchingWrites, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_DoesNotRecordATimeoutForAGatewayChangedDuringTheCalculation()
    {
        RecordingApiConnection api = new() { DelayTargetRead = true, GatewayChangedDuringCalculation = 99 };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();

        Task<RulePositioningWorkflowOutcome> call = caller.CalculateAndPersistAsync(requestTask, implementationTask, cancellation.Token);
        await api.TargetReadStarted.Task;
        cancellation.Cancel();
        api.FailTargetRead(new InvalidOperationException("late target failure"));
        RulePositioningWorkflowOutcome outcome = await call;

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TargetChanged));
            Assert.That(api.StatusWrites, Is.EqualTo(1));
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kPending), "the status of the start stays");
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_CancelledBeforeStartRecordsTimeoutWithoutAttempt()
    {
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        RulePositioningWorkflowOutcome? outcome = null;

        string output = await ConsoleOutput.CaptureAsync(async () =>
        {
            outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, cancellation.Token);
        });

        Assert.Multiple(() =>
        {
            Assert.That(outcome!.Status, Is.EqualTo(RulePositioningWorkflowStatus.TimedOut));
            Assert.That(CalculationErrorLines(output), Is.Empty);
            Assert.That(api.StartWrites, Is.Zero);
            Assert.That(api.TargetReads, Is.Zero);
            Assert.That(api.PositionWrites, Is.Zero);
            Assert.That(api.StatusWrites, Is.EqualTo(1));
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kTimedOut));
            Assert.That(output, Does.Contain("timed out for implementation task"));
            Assert.That(output, Does.Contain($"step '{RulePositioningStepTracker.kStartStep}'"));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_CancellationWhileReadFaultsRemainsQuietAndDoesNotWrite()
    {
        RecordingApiConnection api = new() { DelayTargetRead = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();

        string output = await ConsoleOutput.CaptureAsync(async () =>
        {
            Task<RulePositioningWorkflowOutcome> call = caller.CalculateAndPersistAsync(
                requestTask,
                implementationTask,
                cancellation.Token);
            await api.TargetReadStarted.Task;
            cancellation.Cancel();
            api.FailTargetRead(new InvalidOperationException("sensitive late target failure"));

            Assert.That((await call).Status, Is.EqualTo(RulePositioningWorkflowStatus.TimedOut));
        });

        Assert.Multiple(() =>
        {
            Assert.That(CalculationErrorLines(output), Is.Empty);
            Assert.That(api.PositionWrites, Is.Zero);
            Assert.That(api.StartWrites, Is.EqualTo(1));
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kTimedOut));
            Assert.That(output, Does.Contain("step 'context read'"));
            Assert.That(output, Does.Not.Contain("sensitive late target failure"));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_LogsCalculationCauseWhenClearingPositionFails()
    {
        const string technicalDiagnostic =
            "recipe execution / NoInsertionPoint: No valid insertion point exists in the requested scope.";
        RecordingApiConnection api = new() { ThrowOnPositionWrite = true };
        RulePositioningWorkflowCaller caller = Caller(
            api,
            new RecordingStrategy(new RulePositioningFailure(
                RulePositioningFailureCategory.CalculationFailed,
                technicalDiagnostic)));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        RulePositioningWorkflowOutcome? outcome = null;

        string output = await ConsoleOutput.CaptureAsync(async () =>
            outcome = await caller.CalculateAndPersistAsync(
                requestTask,
                implementationTask,
                CancellationToken.None));

        List<string> errorLines = CalculationErrorLines(output);
        Assert.Multiple(() =>
        {
            Assert.That(outcome!.Status, Is.EqualTo(RulePositioningWorkflowStatus.PersistenceFailed));
            Assert.That(errorLines, Has.Count.EqualTo(1));
            Assert.That(errorLines[0], Does.Contain(nameof(PositioningBlockFailureCategory.NoInsertionPoint)));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_ClearsAfterUnexpectedContextLoadFailure()
    {
        RecordingApiConnection api = new() { ThrowOnTargetRead = true };
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(outcome.FailureCategory, Is.EqualTo(RulePositioningFailureCategory.CalculationFailed));
            Assert.That(strategy.CalculationCount, Is.Zero);
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.LastPosition, Is.Null);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_ReturnsPersistenceFailedWithoutRetry()
    {
        RecordingApiConnection api = new() { ThrowOnPositionWrite = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.PersistenceFailed));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_SkipsInapplicableTaskWithoutApiWork()
    {
        RecordingApiConnection api = new();
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.DeviceId = null;

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.NotApplicable));
            Assert.That(api.AllCalls, Is.Zero);
            Assert.That(strategy.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_CancellationBeforeWritePreservesExistingPosition()
    {
        RecordingApiConnection api = new();
        RecordingStrategy strategy = new(Success());
        RulePositioningWorkflowCaller caller = Caller(api, strategy);
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            cancellation.Token);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.TimedOut));
            Assert.That(api.PositionWrites, Is.Zero);
            Assert.That(strategy.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_RecordsStartAndStoredStatus()
    {
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(api.StartWrites, Is.EqualTo(1));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kStored));
            Assert.That(api.LastFailure, Is.Null);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_RecordsFailedStatusWithCategory()
    {
        RecordingApiConnection api = new();
        RulePositioningWorkflowCaller caller = Caller(
            api,
            new RecordingStrategy(new RulePositioningFailure(RulePositioningFailureCategory.ConfigurationInvalid)));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.ClearedAfterFailure));
            Assert.That(api.LastPosition, Is.Null);
            Assert.That(api.LastStatus, Is.EqualTo(RulePositioningTaskStatus.kFailed));
            Assert.That(api.LastFailure, Is.EqualTo(nameof(RulePositioningFailureCategory.ConfigurationInvalid)));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_StoresPositionCalculatedAsTheTimeLimitEnds()
    {
        RecordingApiConnection api = new();
        using CancellationTokenSource timeLimit = new();
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()) { OnCalculate = timeLimit.Cancel });
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, timeLimit.Token);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(api.PositionWrites, Is.EqualTo(1));
            Assert.That(api.StatusWrites, Is.Zero);
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_UnrecordedTimeoutIsPersistenceFailed()
    {
        RecordingApiConnection api = new() { ThrowOnStatusWrite = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        RulePositioningWorkflowOutcome outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, cancellation.Token);

        Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.PersistenceFailed));
    }

    [Test]
    public async Task CalculateAndPersistAsync_UnrecordedStartDoesNotStopTheCalculation()
    {
        RecordingApiConnection api = new() { ThrowOnStartWrite = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        RulePositioningWorkflowOutcome? outcome = null;

        string output = await ConsoleOutput.CaptureAsync(async () =>
        {
            outcome = await caller.CalculateAndPersistAsync(requestTask, implementationTask, CancellationToken.None);
        });

        Assert.Multiple(() =>
        {
            Assert.That(outcome!.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
            Assert.That(output, Does.Contain("could not be recorded"));
        });
    }

    [Test]
    public async Task CalculateAndPersistAsync_AwaitsWriteAlreadyInProgressAfterCancellation()
    {
        RecordingApiConnection api = new() { DelayPositionWrite = true };
        RulePositioningWorkflowCaller caller = Caller(api, new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        using CancellationTokenSource cancellation = new();

        Task<RulePositioningWorkflowOutcome> call = caller.CalculateAndPersistAsync(
            requestTask,
            implementationTask,
            cancellation.Token);
        await api.WriteStarted.Task;
        cancellation.Cancel();
        Assert.That(call.IsCompleted, Is.False);
        api.CompletePositionWrite();

        RulePositioningWorkflowOutcome outcome = await call;
        Assert.That(outcome.Status, Is.EqualTo(RulePositioningWorkflowStatus.Stored));
    }

    [Test]
    public void IsApplicable_AcceptsValidPersistedAccessRuleCreation()
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.True);
    }

    [TestCase(0, kImplementationTaskId, kRequestTaskId)]
    [TestCase(kRequestTaskId, 0, kRequestTaskId)]
    [TestCase(kRequestTaskId, kImplementationTaskId, 999)]
    public void IsApplicable_RejectsZeroOrMismatchedIds(long requestTaskId, long implementationTaskId, long parentId)
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.Id = requestTaskId;
        implementationTask.Id = implementationTaskId;
        implementationTask.ReqTaskId = parentId;

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.False);
    }

    [TestCase(null)]
    [TestCase(0)]
    public void IsApplicable_RejectsMissingConcreteGateway(int? gatewayId)
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        implementationTask.DeviceId = gatewayId;

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.False);
    }

    [Test]
    public void IsApplicable_AcceptsGatewayTaskWithoutRequestOrImplementationManagement()
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.ManagementId = null;
        implementationTask.ManagementId = null;

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.True);
    }

    [TestCase(WfTaskType.generic, WfTaskType.access)]
    [TestCase(WfTaskType.access, WfTaskType.generic)]
    [TestCase(WfTaskType.object_create, WfTaskType.object_create)]
    public void IsApplicable_RejectsUnsupportedTaskTypes(WfTaskType requestType, WfTaskType implementationType)
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.TaskType = requestType.ToString();
        implementationTask.TaskType = implementationType.ToString();

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.False);
    }

    [TestCase(RequestAction.modify, RequestAction.create)]
    [TestCase(RequestAction.delete, RequestAction.create)]
    [TestCase(RequestAction.create, RequestAction.modify)]
    [TestCase(RequestAction.create, RequestAction.delete)]
    public void IsApplicable_RejectsNonCreationActions(RequestAction requestAction, RequestAction implementationAction)
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.RequestAction = requestAction.ToString();
        implementationTask.ImplAction = implementationAction.ToString();

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.False);
    }

    [Test]
    public void IsApplicable_RejectsGatewayOutsideFiniteParentSelection()
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.SetDeviceList([999]);

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void IsApplicable_AcceptsEmptyOrAllDeviceParentSelection(bool allDevices)
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.SetDeviceList(allDevices ? [WfReqTaskBase.kAllDevicesId] : []);

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.True);
    }

    [Test]
    public void IsApplicable_IgnoresInconsistentRequestManagement()
    {
        RulePositioningWorkflowCaller caller = Caller(new(), new RecordingStrategy(Success()));
        (WfReqTask requestTask, WfImplTask implementationTask) = Tasks();
        requestTask.OnManagement = new Management { Id = 999 };

        Assert.That(caller.IsApplicable(requestTask, implementationTask), Is.True);
    }

    private static RulePositioningWorkflowCaller Caller(
        RecordingApiConnection api,
        RecordingStrategy strategy,
        GlobalConfig? startupGlobalConfig = null)
    {
        return new RulePositioningWorkflowCaller(
            api,
            new RulePositioningManager([strategy]),
            new DeviceSpecificSettingsManager(api),
            startupGlobalConfig ?? new SimulatedGlobalConfig());
    }

    private static RulePositioningSuccess Success(
        ProvisioningPositioningAlgorithm algorithm = ProvisioningPositioningAlgorithm.DefaultEndOfRulebase)
    {
        return new RulePositioningSuccess(new CheckPointRulePosition(
            "layer",
            CheckPointPositionAnchorKind.Bottom,
            null,
            algorithm));
    }

    private static (WfReqTask RequestTask, WfImplTask ImplementationTask) Tasks()
    {
        WfReqTask requestTask = new()
        {
            Id = kRequestTaskId,
            TicketId = 71,
            TaskNumber = 3,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString(),
            ManagementId = kManagementId
        };
        requestTask.SetDeviceList([kGatewayId]);
        return (requestTask, new WfImplTask
        {
            Id = kImplementationTaskId,
            ReqTaskId = kRequestTaskId,
            DeviceId = kGatewayId,
            TaskType = WfTaskType.access.ToString(),
            ImplAction = RequestAction.create.ToString()
        });
    }

    private static List<string> CalculationErrorLines(string output)
    {
        return output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Contains(" Error - Rule positioning ", StringComparison.Ordinal))
            .ToList();
    }

    private static WfReqTask TicketTask(long id, int taskNumber, int managementId) => new()
    {
        Id = id,
        TicketId = 71,
        TaskNumber = taskNumber,
        TaskType = WfTaskType.access.ToString(),
        RequestAction = RequestAction.create.ToString(),
        ManagementId = managementId
    };

    private sealed class RecordingStrategy(RulePositioningResult result) : IRulePositioningStrategy
    {
        public int CalculationCount { get; private set; }
        public RulePositioningContext? Context { get; private set; }
        public Action? OnCalculate { get; init; }

        public bool CanHandle(DeviceType deviceType, ProvisioningPositioningAlgorithm positioningAlgorithm)
        {
            return deviceType.Id == 9 && positioningAlgorithm != ProvisioningPositioningAlgorithm.Undefined;
        }

        public Task<RulePositioningResult> CalculateAsync(
            RulePositioningContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CalculationCount++;
            Context = context;
            OnCalculate?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class RecordingApiConnection : SimulatedApiConnection
    {
        private readonly TaskCompletionSource<ReturnId> writeCompletion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ThrowOnTargetRead { get; set; }
        public bool DelayTargetRead { get; set; }
        public bool ThrowOnPositionWrite { get; set; }
        public bool DelayPositionWrite { get; set; }
        public int TargetCount { get; set; } = 1;
        public int TargetGatewayId { get; set; } = kGatewayId;
        public int TargetManagementId { get; set; } = kManagementId;
        public bool TargetHasManagement { get; set; } = true;
        public int TargetReads { get; private set; }
        public int SettingsReads { get; private set; }
        public int TicketReads { get; private set; }
        public int ConfigReads { get; private set; }
        public int PositionWrites { get; private set; }
        public int StartWrites { get; private set; }
        public int StatusWrites { get; private set; }
        public bool ThrowOnStatusWrite { get; set; }
        /// <summary>Gateway the implementation task has in the database; the writes are guarded by it.</summary>
        public int? StoredGatewayId { get; set; } = kGatewayId;
        /// <summary>Gateway a planner gives the task while its target is read, i.e. during the calculation.</summary>
        public int? GatewayChangedDuringCalculation { get; set; }
        /// <summary>
        /// Management the implementation task has in the database; unless set, the one of the first positioning write,
        /// i.e. the one the task was loaded with.
        /// </summary>
        public int? StoredManagementId
        {
            get => storedManagementId;
            set
            {
                storedManagementId = value;
                storedManagementKnown = true;
            }
        }
        /// <summary>Management a planner gives the task while its target is read, i.e. during the calculation.</summary>
        public int? ManagementChangedDuringCalculation { get; set; }
        /// <summary>Positioning writes that reached the task, i.e. whose gateway and management conditions matched.</summary>
        public int MatchingWrites { get; private set; }
        public object? LastGatewayFilter { get; private set; }
        public object? LastManagementFilter { get; private set; }
        private int? storedManagementId;
        private bool storedManagementKnown;
        public bool ThrowOnStartWrite { get; set; }
        public string? LastStatus { get; private set; }
        public string? LastFailure { get; private set; }
        public int AllCalls => TargetReads + SettingsReads + TicketReads + ConfigReads + PositionWrites + StartWrites + StatusWrites;
        public RulePosition? LastPosition { get; private set; }
        public ProvisioningPositioningAlgorithm PositioningAlgorithm { get; set; } =
            ProvisioningPositioningAlgorithm.DefaultEndOfRulebase;
        public int CurrentDesignatedZoneMatrixId { get; set; } = 7;
        public bool CurrentAutoCalculateInternetZone { get; set; }
        public WfTicket? Ticket { get; set; }
        public TaskCompletionSource WriteStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource TargetReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource TargetReadRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception? DelayedTargetFailure { get; set; }

        public void CompletePositionWrite()
        {
            writeCompletion.TrySetResult(new ReturnId { AffectedRows = 1 });
        }

        public void FailTargetRead(Exception exception)
        {
            DelayedTargetFailure = exception;
            TargetReadRelease.TrySetResult();
        }

        public override async Task<T> SendQueryAsync<T>(
            string query,
            object? variables = null,
            string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == DeviceQueries.getImplementationTaskGatewayTarget)
            {
                TargetReads++;
                StoredGatewayId = GatewayChangedDuringCalculation ?? StoredGatewayId;
                if (ManagementChangedDuringCalculation.HasValue)
                {
                    StoredManagementId = ManagementChangedDuringCalculation;
                }
                if (DelayTargetRead)
                {
                    TargetReadStarted.TrySetResult();
                    await TargetReadRelease.Task;
                    throw DelayedTargetFailure ??
                        new InvalidOperationException("Delayed target read did not receive a failure.");
                }
                if (ThrowOnTargetRead)
                {
                    throw new InvalidOperationException("sensitive target load failure");
                }
                return (T)(object)Enumerable.Range(0, TargetCount).Select(_ => Target()).ToList();
            }
            if (query == ConfigQueries.getConfigItemsByUser)
            {
                ConfigReads++;
                return (T)(object)new ConfigItem[]
                {
                    new()
                    {
                        Key = "designatedZoneMatrix",
                        Value = CurrentDesignatedZoneMatrixId.ToString(),
                        User = 0
                    },
                    new()
                    {
                        Key = "autoCalculateInternetZone",
                        Value = CurrentAutoCalculateInternetZone.ToString(),
                        User = 0
                    }
                };
            }
            if (query == DeviceSpecificSettingsQueries.getNodesByNaturalKeys)
            {
                SettingsReads++;
                if (PositioningAlgorithm == ProvisioningPositioningAlgorithm.DefaultEndOfRulebase)
                {
                    return (T)(object)new List<DeviceSpecificConfigNodeData>();
                }
                return (T)(object)new List<DeviceSpecificConfigNodeData>
                {
                    new()
                    {
                        Id = 1,
                        NodeType = DeviceSpecificSettingsScopeFactory.GlobalNodeType,
                        ObjectKey = DeviceSpecificScopePath.GlobalObjectKey,
                        DisplayName = DeviceSpecificScopePath.GlobalDisplayName,
                        Values =
                        [
                            new DeviceSpecificConfigValueData
                            {
                                NodeId = 1,
                                ConfigKey = DeviceSpecificSettingKeys.PositioningAlgorithm.DatabaseKey,
                                ConfigValue = DeviceSpecificSettingValueSerializer.Serialize(
                                    DeviceSpecificSettingKeys.PositioningAlgorithm,
                                    PositioningAlgorithm)
                            }
                        ]
                    }
                };
            }
            if (query == RequestQueries.getTicketById)
            {
                TicketReads++;
                return (T)(object)(Ticket ?? throw new InvalidOperationException("Missing ticket fixture."));
            }
            if (query == RequestQueries.startImplementationTaskRulePositioning)
            {
                StartWrites++;
                if (ThrowOnStartWrite)
                {
                    throw new InvalidOperationException("start write failure");
                }
                if (!TargetMatches(variables))
                {
                    return (T)(object)new ReturnId();
                }
                LastStatus = RulePositioningTaskStatus.kPending;
                return (T)(object)new ReturnId { AffectedRows = 1 };
            }
            if (query == RequestQueries.updateImplementationTaskRulePositioningStatus)
            {
                StatusWrites++;
                if (ThrowOnStatusWrite)
                {
                    throw new InvalidOperationException("status write failure");
                }
                if (!TargetMatches(variables))
                {
                    return (T)(object)new ReturnId();
                }
                LastStatus = ReadVariable<string>(variables, "status");
                LastFailure = ReadVariable<string?>(variables, "failure");
                return (T)(object)new ReturnId { AffectedRows = 1 };
            }
            if (query == RequestQueries.updateImplementationTaskRulePosition)
            {
                PositionWrites++;
                if (ThrowOnPositionWrite)
                {
                    throw new InvalidOperationException("sensitive persistence failure");
                }
                if (!TargetMatches(variables))
                {
                    return (T)(object)new ReturnId();
                }
                LastPosition = ReadVariable<RulePosition?>(variables, "rulePosition");
                LastStatus = ReadVariable<string>(variables, "status");
                LastFailure = ReadVariable<string?>(variables, "failure");
                if (DelayPositionWrite)
                {
                    WriteStarted.TrySetResult();
                    return (T)(object)await writeCompletion.Task;
                }
                return (T)(object)new ReturnId { AffectedRows = 1 };
            }
            throw new InvalidOperationException("Unexpected query in rule-positioning caller test.");
        }

        private Device Target()
        {
            Management management = new()
            {
                Id = TargetManagementId,
                Name = "Management",
                DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x" }
            };
            return new Device
            {
                Id = TargetGatewayId,
                Name = "Gateway",
                DeviceType = new DeviceType { Id = 9, Name = "Check Point", Version = "R8x" },
                Management = TargetHasManagement ? management : null!
            };
        }

        /// <summary>
        /// Applies the gateway and management conditions of a positioning write to the stored task, as the database does.
        /// </summary>
        private bool TargetMatches(object? variables)
        {
            LastGatewayFilter = ReadVariable<object>(variables, "gateway");
            LastManagementFilter = ReadVariable<object>(variables, "management");
            if (!storedManagementKnown)
            {
                StoredManagementId = ConditionValue(LastManagementFilter);
            }
            bool matches = ConditionMatches(LastGatewayFilter, StoredGatewayId) && ConditionMatches(LastManagementFilter, StoredManagementId);
            if (matches)
            {
                MatchingWrites++;
            }
            return matches;
        }

        /// <summary>Evaluates a condition { _eq: id } or { _is_null: true } on a stored id.</summary>
        private static bool ConditionMatches(object condition, int? storedId)
        {
            return condition.GetType().GetProperty("_eq") != null
                ? Equals(ConditionValue(condition), storedId)
                : storedId == null && condition.GetType().GetProperty("_is_null") != null;
        }

        /// <summary>Gets the id a condition compares with; null for { _is_null: true }.</summary>
        private static int? ConditionValue(object condition)
        {
            return (int?)condition.GetType().GetProperty("_eq")?.GetValue(condition);
        }

        private static TValue ReadVariable<TValue>(object? variables, string name)
        {
            PropertyInfo property = variables!.GetType().GetProperty(name)
                ?? throw new InvalidOperationException($"Missing variable {name}.");
            return (TValue)property.GetValue(variables)!;
        }
    }
    public enum InvalidTargetCase
    {
        Missing,
        Duplicate,
        WrongGateway,
        MissingManagement,
        InvalidManagement
    }
}
