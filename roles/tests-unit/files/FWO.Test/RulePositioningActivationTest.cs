using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositioningActivationTest
{
    private const long kTicketId = 7;
    private const long kFirstRequestTaskId = 31;
    private const long kSecondRequestTaskId = 32;
    private const long kImplementationTaskId = 41;
    private const int kFirstGatewayId = 21;
    private const int kSecondGatewayId = 22;
    private const string kBundleId = "bundle-31-32";

    [Test]
    public async Task Activate_UsesTheKnownRequestTask()
    {
        RecordingRulePositioningWorkflowCaller caller = new();
        WfReqTask knownRequestTask = RequestTask(kFirstRequestTaskId, kFirstGatewayId);
        RulePositioningActivation activation = new(Handler(), caller);

        await activation.Activate(ImplementationTask(kFirstGatewayId), knownRequestTask);

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.EqualTo(1));
            Assert.That(caller.LastRequestTask, Is.SameAs(knownRequestTask));
            Assert.That(caller.Resets, Is.Empty);
        });
    }

    [Test]
    public async Task Activate_ResolvesTheMergedBundleFromTheLoadedTicket()
    {
        RecordingRulePositioningWorkflowCaller caller = RecordingRulePositioningWorkflowCaller.WithProductionApplicability();
        RulePositioningActivation activation = new(Handler(considerBundling: true), caller);

        // the implementation task targets the gateway of the second bundled request task
        await activation.Activate(ImplementationTask(kSecondGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.EqualTo(1));
            Assert.That(caller.LastRequestTask!.Id, Is.EqualTo(kFirstRequestTaskId));
            Assert.That(caller.LastRequestTask.GetDeviceList(), Is.EquivalentTo(new[] { kFirstGatewayId, kSecondGatewayId }));
        });
    }

    [Test]
    public async Task Activate_DoesNotCalculateWhenTheTaskNeedsNoPosition()
    {
        RecordingRulePositioningWorkflowCaller caller = new() { Applicability = (_, _) => false };
        RulePositioningActivation activation = new(Handler(), caller);

        await activation.Activate(ImplementationTask(kFirstGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(caller.ApplicabilityCount, Is.EqualTo(1));
            Assert.That(caller.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task Activate_LogsWhenTheRequestTaskIsUnknown()
    {
        RecordingRulePositioningWorkflowCaller caller = new();
        RulePositioningActivation activation = new(new WfHandler(), caller);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await activation.Activate(ImplementationTask(kFirstGatewayId)));

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.Zero);
            Assert.That(output, Does.Contain($"Activation failed for implementation task {kImplementationTaskId}"));
        });
    }

    [Test]
    public async Task Activate_LogsInsteadOfThrowingWhenTheCalculationFails()
    {
        RecordingRulePositioningWorkflowCaller caller = new() { ExceptionToThrow = new InvalidOperationException("failure") };
        RulePositioningActivation activation = new(Handler(), caller);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await activation.Activate(ImplementationTask(kFirstGatewayId)));

        Assert.That(output, Does.Contain($"Activation failed for implementation task {kImplementationTaskId}"));
    }

    [Test]
    public async Task Activate_LogsWithoutCaller()
    {
        RulePositioningActivation activation = new(Handler(), null);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await activation.Activate(ImplementationTask(kFirstGatewayId)));

        Assert.That(output, Does.Contain($"Activation failed for implementation task {kImplementationTaskId}"));
    }

    [Test]
    public async Task Recalculate_RemovesThePreviousPositionBeforeCalculatingLikeACreation()
    {
        RecordingRulePositioningWorkflowCaller caller = RecordingRulePositioningWorkflowCaller.WithProductionApplicability();
        RulePositioningActivation activation = new(Handler(considerBundling: true), caller);
        WfImplTask implementationTask = PositionedImplementationTask(kSecondGatewayId);

        await activation.Recalculate(implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(caller.Events, Is.EqualTo(new[] { $"reset {kImplementationTaskId}", $"calculate {kImplementationTaskId}" }));
            Assert.That(caller.LastRequestTask!.GetDeviceList(), Is.EquivalentTo(new[] { kFirstGatewayId, kSecondGatewayId }));
            Assert.That(implementationTask.RulePosition, Is.Null);
            Assert.That(implementationTask.RulePositioningStatus, Is.Null);
            Assert.That(implementationTask.RulePositioningFailure, Is.Null);
            Assert.That(implementationTask.RulePositioningAttempts, Is.Zero);
            Assert.That(implementationTask.RulePositioningTime, Is.Null);
        });
    }

    [Test]
    public async Task Recalculate_KeepsNoPositionWhenTheTaskNeedsNoneAnyMore()
    {
        RecordingRulePositioningWorkflowCaller caller = new() { Applicability = (_, _) => false };
        RulePositioningActivation activation = new(Handler(), caller);

        await activation.Recalculate(PositionedImplementationTask(kFirstGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(caller.Resets, Is.EqualTo(new[] { kImplementationTaskId }));
            Assert.That(caller.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task Recalculate_StillCalculatesWhenThePreviousPositionCannotBeRemoved()
    {
        RecordingRulePositioningWorkflowCaller caller = new() { ResetRecorded = false };
        RulePositioningActivation activation = new(Handler(), caller);
        WfImplTask implementationTask = PositionedImplementationTask(kFirstGatewayId);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () => await activation.Recalculate(implementationTask));

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.EqualTo(1));
            Assert.That(implementationTask.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kStored));
            Assert.That(output, Does.Contain($"previous rule position of implementation task {kImplementationTaskId} could not be removed"));
        });
    }

    [Test]
    public async Task Recalculate_LogsWithoutCaller()
    {
        RulePositioningActivation activation = new(Handler(), null);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await activation.Recalculate(PositionedImplementationTask(kFirstGatewayId)));

        Assert.That(output, Does.Contain($"Activation failed for implementation task {kImplementationTaskId}"));
    }

    [Test]
    public void TimeLimit_UsesTheConfigurationUnlessOverridden()
    {
        WfHandler wfHandler = new();
        wfHandler.userConfig.RulePositioningTimeout = 240;
        RulePositioningActivation activation = new(wfHandler, null);
        TimeSpan configured = activation.TimeLimit;

        activation.TimeLimitOverride = TimeSpan.FromSeconds(5);

        Assert.Multiple(() =>
        {
            Assert.That(configured, Is.EqualTo(TimeSpan.FromSeconds(240)));
            Assert.That(activation.TimeLimit, Is.EqualTo(TimeSpan.FromSeconds(5)));
        });
    }

    /// <summary>Workflow handler holding a ticket with two request tasks of one bundle.</summary>
    private static WfHandler Handler(bool considerBundling = false)
    {
        WfReqTask firstTask = RequestTask(kFirstRequestTaskId, kFirstGatewayId);
        WfReqTask secondTask = RequestTask(kSecondRequestTaskId, kSecondGatewayId);
        firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
        secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
        return new WfHandler
        {
            userConfig = new SimulatedUserConfig { ReqConsiderBundling = considerBundling },
            TicketList = [new WfTicket { Id = kTicketId, Tasks = { firstTask, secondTask } }]
        };
    }

    private static WfReqTask RequestTask(long id, int gatewayId)
    {
        WfReqTask requestTask = new()
        {
            Id = id,
            TicketId = kTicketId,
            ManagementId = 11,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString()
        };
        requestTask.SetDeviceList([gatewayId]);
        return requestTask;
    }

    private static WfImplTask ImplementationTask(int gatewayId)
    {
        return new WfImplTask
        {
            Id = kImplementationTaskId,
            TicketId = kTicketId,
            ReqTaskId = kFirstRequestTaskId,
            DeviceId = gatewayId,
            TaskType = WfTaskType.access.ToString(),
            ImplAction = RequestAction.create.ToString()
        };
    }

    /// <summary>Implementation task still holding the position calculated for its previous gateway.</summary>
    private static WfImplTask PositionedImplementationTask(int gatewayId)
    {
        WfImplTask implementationTask = ImplementationTask(gatewayId);
        implementationTask.RulePosition = new CheckPointRulePosition("previous layer", CheckPointPositionAnchorKind.Bottom, null,
            ProvisioningPositioningAlgorithm.DefaultEndOfRulebase);
        implementationTask.RulePositioningStatus = RulePositioningTaskStatus.kStored;
        implementationTask.RulePositioningFailure = "failure";
        implementationTask.RulePositioningAttempts = 2;
        implementationTask.RulePositioningTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        return implementationTask;
    }
}
