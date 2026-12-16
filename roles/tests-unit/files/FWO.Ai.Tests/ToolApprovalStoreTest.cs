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

    /// <summary>
    /// Verifies that a user at the limit loses only the own oldest approval, also one from another chat, while the
    /// approvals of other users stay valid.
    /// </summary>
    [Test]
    public void Issue_UserAtLimit_ReplacesOnlyTheOldestApprovalOfThatUser()
    {
        ToolApprovalStore store = new();
        ToolApprovalOwner otherChat = new(kOwner.UserId, "other-thread");
        ToolApprovalOwner otherUser = new("other-user", "fixture-thread");
        ToolApprovalRequestContent oldest = Issue(store, kOwner, "oldest");
        ToolApprovalRequestContent ofOtherUser = Issue(store, otherUser, "other-user");
        List<ToolApprovalRequestContent> newer = [.. Enumerable.Range(0, ToolApprovalStore.kMaxPendingApprovalsPerUser)
            .Select(index => Issue(store, otherChat, $"call-{index}"))];

        Assert.Multiple(() =>
        {
            Assert.That(store.TryConsume(kOwner, null, oldest.CreateResponse(true)), Is.False);
            Assert.That(newer.All(request => store.TryConsume(otherChat, null, request.CreateResponse(true))), Is.True);
            Assert.That(store.TryConsume(otherUser, null, ofOtherUser.CreateResponse(true)), Is.True);
        });
    }

    /// <summary>
    /// Verifies that a full store issues an approval whose answer is rejected instead of failing the run, keeps the
    /// recorded approvals, and records new ones again once there is room.
    /// </summary>
    [Test]
    public void Issue_StoreFull_IssuesAnApprovalWhoseAnswerIsRejected()
    {
        ToolApprovalStore store = new();
        List<(ToolApprovalOwner Owner, ToolApprovalRequestContent Request)> recorded = [];
        for (int user = 0; user < ToolApprovalStore.kMaxPendingApprovals / ToolApprovalStore.kMaxPendingApprovalsPerUser; user++)
        {
            ToolApprovalOwner owner = new($"user-{user}", "fixture-thread");
            for (int call = 0; call < ToolApprovalStore.kMaxPendingApprovalsPerUser; call++)
            {
                recorded.Add((owner, Issue(store, owner, $"call-{call}")));
            }
        }
        ToolApprovalOwner lateUser = new("late-user", "fixture-thread");

        ToolApprovalRequestContent unrecorded = Issue(store, lateUser, "late-call");

        Assert.Multiple(() =>
        {
            Assert.That(store.TryConsume(lateUser, null, unrecorded.CreateResponse(true)), Is.False);
            Assert.That(recorded.All(entry => store.TryConsume(entry.Owner, null, entry.Request.CreateResponse(true))), Is.True);
            Assert.That(store.TryConsume(lateUser, null, Issue(store, lateUser, "later-call").CreateResponse(true)), Is.True);
        });
    }

    private static ToolApprovalRequestContent Issue(ToolApprovalStore store, ToolApprovalOwner owner, string callId) =>
        store.Issue(owner, null, new ToolApprovalRequestContent("original", new FunctionCallContent(callId, "write_value")));
}
