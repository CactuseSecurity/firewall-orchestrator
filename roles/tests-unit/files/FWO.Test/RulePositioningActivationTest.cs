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
    private static readonly int[] kBundleGatewayIds = [kFirstGatewayId, kSecondGatewayId];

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
    public async Task Recalculate_PositionsATaskWhosePositionWasDiscardedLikeACreation()
    {
        RecordingRulePositioningWorkflowCaller caller = RecordingRulePositioningWorkflowCaller.WithProductionApplicability();
        RulePositioningActivation activation = new(Handler(considerBundling: true), caller);
        WfImplTask implementationTask = DiscardedImplementationTask(kSecondGatewayId);

        await activation.Recalculate(implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.EqualTo(1));
            Assert.That(caller.LastImplementationTask, Is.SameAs(implementationTask));
            Assert.That(caller.LastRequestTask!.GetDeviceList(), Is.EquivalentTo(kBundleGatewayIds));
        });
    }

    [Test]
    public async Task Recalculate_KeepsAPositionStoredForTheNewGatewayInTheMeantime()
    {
        RecordingRulePositioningWorkflowCaller caller = new();
        RulePositioningActivation activation = new(Handler(), caller);

        await activation.Recalculate(PositionedImplementationTask(kFirstGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(caller.ApplicabilityCount, Is.Zero);
            Assert.That(caller.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task Recalculate_DoesNotCalculateWhenTheTaskNeedsNoPositionAnyMore()
    {
        RecordingRulePositioningWorkflowCaller caller = new() { Applicability = (_, _) => false };
        RulePositioningActivation activation = new(Handler(), caller);

        await activation.Recalculate(DiscardedImplementationTask(kFirstGatewayId));

        Assert.Multiple(() =>
        {
            Assert.That(caller.ApplicabilityCount, Is.EqualTo(1));
            Assert.That(caller.CalculationCount, Is.Zero);
        });
    }

    [Test]
    public async Task Recalculate_LogsWithoutCaller()
    {
        RulePositioningActivation activation = new(Handler(), null);

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await activation.Recalculate(DiscardedImplementationTask(kFirstGatewayId)));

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

    /// <summary>Implementation task as the database leaves it after a change of its gateway: pending, without position.</summary>
    private static WfImplTask DiscardedImplementationTask(int gatewayId)
    {
        WfImplTask implementationTask = ImplementationTask(gatewayId);
        implementationTask.RulePositioningStatus = RulePositioningTaskStatus.kPending;
        return implementationTask;
    }

    /// <summary>Implementation task holding a stored position.</summary>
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
