using FWO.Ai.Harness.Agent;
using Microsoft.Extensions.AI;
using NUnit.Framework;

namespace FWO.Ai.Tests;

[TestFixture]
internal class ToolApprovalStoreTest
{
    private static readonly ToolApprovalOwner kOwner = new("fixture-user", "fixture-thread");
    private static readonly string[] kOriginalOrder = ["first", "second"];
    private static readonly string[] kReverseOrder = ["second", "first"];

    /// <summary>Verifies that a pending approval fails at the expiry boundary.</summary>
    [Test]
    public void TryConsume_ExpiredApproval_RejectsTheAnswer()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UnixEpoch);
        ToolApprovalStore store = new(clock);
        FunctionCallContent call = new("call", "write_value");
        ToolApprovalRequestContent request = store.Issue(kOwner, null, new ToolApprovalRequestContent("original", call));
        clock.Now += TimeSpan.FromMinutes(5);

        Assert.That(store.TryConsume(kOwner, null, request.CreateResponse(true)), Is.False);
    }

    /// <summary>Verifies that JSON property order is immaterial and array order remains part of the approval.</summary>
    [Test]
    public void TryConsume_ArgumentsRespectArrayOrderAndIgnorePropertyOrder()
    {
        ToolApprovalStore store = new();
        FunctionCallContent call = new("call", "write_value",
            new Dictionary<string, object?> { ["a"] = 1, ["b"] = kOriginalOrder });
        ToolApprovalRequestContent request = store.Issue(kOwner, null, new ToolApprovalRequestContent("original", call));
        FunctionCallContent reorderedArray = new(call.CallId, call.Name,
            new Dictionary<string, object?> { ["b"] = kReverseOrder, ["a"] = 1 });
        FunctionCallContent reorderedObject = new(call.CallId, call.Name,
            new Dictionary<string, object?> { ["b"] = kOriginalOrder, ["a"] = 1 });

        Assert.That(store.TryConsume(kOwner, null, new ToolApprovalResponseContent(request.RequestId, true, reorderedArray)), Is.False);
        Assert.That(store.TryConsume(kOwner, null, new ToolApprovalResponseContent(request.RequestId, true, reorderedObject)), Is.True);
    }
}
