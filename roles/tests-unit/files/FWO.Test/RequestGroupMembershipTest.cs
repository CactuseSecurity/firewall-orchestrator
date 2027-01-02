using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class RequestGroupMembershipTest
{
    [Test]
    public void EffectiveMembers_LeaveOutSupersededAndRemovedMembers()
    {
        List<WfReqElement> rows =
        [
            Member(1, "10.0.0.1", RequestAction.unchanged),
            Member(1, "10.0.0.9", RequestAction.modify),
            Member(2, "10.0.0.2", RequestAction.addAfterCreation),
            Member(2, "10.0.0.2", RequestAction.delete)
        ];

        Assert.That(RequestGroupMembership.EffectiveMembers(rows), Is.EqualTo(new List<WfReqElement> { rows[1] }));
    }

    [Test]
    public void EffectiveMembers_WithoutKnownMembers_KeepUnmatchedRowsAndIgnoreUnmatchedRemovals()
    {
        WfReqElement restated = Member(1, "10.0.0.1", RequestAction.unchanged);
        WfReqElement restatedAgain = Member(1, "10.0.0.1", RequestAction.unchanged);
        WfReqElement modified = Member(3, "10.0.0.3", RequestAction.modify);
        WfReqElement removedUnknown = Member(4, "10.0.0.4", RequestAction.delete);
        WfReqElement unknownAction = new() { Field = "source", Name = "odd", IpString = "10.0.0.5", RequestAction = "replace" };
        WfReqElement created = new() { Field = "source", Name = "new", IpString = "10.0.0.6", RequestAction = RequestAction.create.ToString() };

        List<WfReqElement> members = RequestGroupMembership.EffectiveMembers(
            [restated, restatedAgain, modified, removedUnknown, unknownAction, created]);

        Assert.That(members, Is.EqualTo(new List<WfReqElement> { restated, modified, unknownAction, created }));
    }

    [Test]
    public void EffectiveMembers_ReplaceAllMembersAModificationMatches()
    {
        WfReqElement first = Address("10.0.0.1", RequestAction.create);
        WfReqElement second = Address("10.0.0.1", RequestAction.create);
        WfReqElement other = Address("10.0.0.2", RequestAction.create);
        WfReqElement modified = new() { Field = "source", Name = "renamed", IpString = "10.0.0.1", RequestAction = RequestAction.modify.ToString() };

        List<WfReqElement> members = RequestGroupMembership.EffectiveMembers([first, other, second, modified]);

        Assert.That(members, Is.EqualTo(new List<WfReqElement> { modified, other }));
    }

    [Test]
    public void EffectiveMembers_MatchByTheStrongestIdentityOfTheChange()
    {
        WfReqElement flowGroup = new() { Field = "source", FlowNetworkGroupId = 5, RequestAction = RequestAction.create.ToString() };
        WfReqElement networkObject = new() { Field = "source", NetworkId = 6, RequestAction = RequestAction.create.ToString() };
        WfReqElement objectTask = new() { Field = "source", ObjectTaskId = 7, RequestAction = RequestAction.create.ToString() };
        WfReqElement catalogGroup = new() { Field = "source", GroupName = "Catalog", RequestAction = RequestAction.create.ToString() };
        WfReqElement named = new() { Field = "source", Name = "Host", FlowNetworkObjectId = null, RequestAction = RequestAction.create.ToString() };
        List<WfReqElement> removals =
        [
            new() { Field = "source", FlowNetworkGroupId = 5, RequestAction = RequestAction.delete.ToString() },
            new() { Field = "source", NetworkId = 6, RequestAction = RequestAction.delete.ToString() },
            new() { Field = "source", ObjectTaskId = 7, RequestAction = RequestAction.delete.ToString() },
            new() { Field = "source", GroupName = " catalog ", RequestAction = RequestAction.delete.ToString() },
            new() { Field = "source", Name = "HOST", GroupName = "Parent", RequestAction = RequestAction.delete.ToString() }
        ];

        List<WfReqElement> members = RequestGroupMembership.EffectiveMembers(
            [flowGroup, networkObject, objectTask, catalogGroup, named, .. removals]);

        Assert.That(members, Is.Empty);
    }

    [Test]
    public void EffectiveMembers_MatchAModificationWithoutOtherIdentityByName()
    {
        WfReqElement host = new() { Field = "source", Name = "Host", IpString = "10.0.0.1", RequestAction = RequestAction.unchanged.ToString() };
        WfReqElement moved = new() { Field = "source", Name = "host", IpString = "10.0.0.2", RequestAction = RequestAction.modify.ToString() };

        Assert.That(RequestGroupMembership.EffectiveMembers([host, moved]), Is.EqualTo(new List<WfReqElement> { moved }));
    }

    [Test]
    public void ApplyStrictly_AppliesTheChangesToTheKnownMembers()
    {
        WfReqElement known = Member(1, "10.0.0.1", RequestAction.unchanged);
        WfReqElement modified = Member(1, "10.0.0.9", RequestAction.modify);
        WfReqElement added = Member(2, "10.0.0.2", RequestAction.addAfterCreation);
        List<WfReqElement> members = [known];

        GroupMemberChangeFailure failure = RequestGroupMembership.ApplyStrictly(members,
            [Member(1, "10.0.0.1", RequestAction.unchanged), modified, added, Member(2, "10.0.0.2", RequestAction.delete)], SameIp);

        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.EqualTo(GroupMemberChangeFailure.None));
            Assert.That(members, Is.EqualTo(new List<WfReqElement> { modified }));
        });
    }

    [TestCase("replace", GroupMemberChangeFailure.InvalidAction)]
    [TestCase("42", GroupMemberChangeFailure.InvalidAction)]
    [TestCase(nameof(RequestAction.modify), GroupMemberChangeFailure.Ambiguous)]
    [TestCase(nameof(RequestAction.delete), GroupMemberChangeFailure.Ambiguous)]
    public void ApplyStrictly_RejectsAnInvalidOrAmbiguousChange(string action, GroupMemberChangeFailure expected)
    {
        List<WfReqElement> members = [Address("10.0.0.1", RequestAction.unchanged), Address("10.0.0.1", RequestAction.unchanged)];
        WfReqElement change = new() { Field = "source", IpString = "10.0.0.1", RequestAction = action };

        Assert.That(RequestGroupMembership.ApplyStrictly(members, [change], SameIp), Is.EqualTo(expected));
    }

    [TestCase(nameof(RequestAction.modify))]
    [TestCase(nameof(RequestAction.delete))]
    public void ApplyStrictly_RejectsAChangeOfAnUnknownMember(string action)
    {
        List<WfReqElement> members = [Address("10.0.0.1", RequestAction.unchanged)];
        WfReqElement change = new() { Field = "source", IpString = "10.0.0.2", RequestAction = action };

        Assert.Multiple(() =>
        {
            Assert.That(RequestGroupMembership.ApplyStrictly(members, [change], SameIp), Is.EqualTo(GroupMemberChangeFailure.NoMatch));
            Assert.That(members, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void ApplyStrictly_MatchesNoMemberWithoutAddressByAddress()
    {
        List<WfReqElement> members = [new() { Field = "source", Name = "group-only", RequestAction = RequestAction.unchanged.ToString() }];
        WfReqElement change = new() { Field = "source", IpString = "10.0.0.1", RequestAction = RequestAction.delete.ToString() };

        Assert.That(RequestGroupMembership.ApplyStrictly(members, [change], (_, _) => true), Is.EqualTo(GroupMemberChangeFailure.NoMatch));
    }

    [Test]
    public void CanRepresentCatalogGroup_OnlyForAGroupIdOrAGroupNameWithoutOtherIdentity()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { FlowNetworkGroupId = 1 }), Is.True);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { GroupName = "G" }), Is.True);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { GroupName = "G", Name = "g" }), Is.True);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { GroupName = "G", Name = "member" }), Is.False);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { GroupName = "G", NetworkId = 3 }), Is.False);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { GroupName = "G", FlowNetworkObjectId = 3 }), Is.False);
            Assert.That(RequestGroupMembership.CanRepresentCatalogGroup(new WfReqElement { Name = "member" }), Is.False);
        });
    }

    /// <summary>
    /// Added members (create, addAfterCreation) are appended without being compared to the members before them, so that
    /// a large new group costs no quadratic match scan; a modification or removal is still matched.
    /// </summary>
    [Test]
    public void AddedMembers_AreAppendedWithoutMatching()
    {
        List<WfReqElement> rows = [.. Enumerable.Range(1, 1000).Select(index => Address($"10.0.{index / 250}.{index % 250}",
            index % 2 == 0 ? RequestAction.create : RequestAction.addAfterCreation))];
        int effectiveComparisons = 0;
        int strictComparisons = 0;
        List<WfReqElement> strictMembers = [];

        List<WfReqElement> effective = RequestGroupMembership.EffectiveMembers(rows, (left, right) => { effectiveComparisons++; return SameIp(left, right); });
        GroupMemberChangeFailure failure = RequestGroupMembership.ApplyStrictly(strictMembers, rows,
            (left, right) => { strictComparisons++; return SameIp(left, right); });
        int comparisonsBeforeRemoval = effectiveComparisons;
        List<WfReqElement> afterRemoval = RequestGroupMembership.EffectiveMembers([.. rows, Address("10.0.0.1", RequestAction.delete)],
            (left, right) => { effectiveComparisons++; return SameIp(left, right); });

        Assert.Multiple(() =>
        {
            Assert.That(effective, Is.EqualTo(rows));
            Assert.That(comparisonsBeforeRemoval, Is.Zero);
            Assert.That(failure, Is.EqualTo(GroupMemberChangeFailure.None));
            Assert.That(strictMembers, Is.EqualTo(rows));
            Assert.That(strictComparisons, Is.Zero);
            Assert.That(effectiveComparisons - comparisonsBeforeRemoval, Is.EqualTo(rows.Count), "a removal is matched against every member");
            Assert.That(afterRemoval, Has.Count.EqualTo(rows.Count - 1));
        });
    }

    private static bool SameIp(WfReqElement left, WfReqElement right) => left.IpString == right.IpString;

    private static WfReqElement Member(long id, string ip, RequestAction action) => new()
    {
        Field = "source",
        FlowNetworkObjectId = id,
        Name = id.ToString(),
        IpString = ip,
        IpEnd = ip,
        RequestAction = action.ToString()
    };

    private static WfReqElement Address(string ip, RequestAction action) => new()
    {
        Field = "source",
        IpString = ip,
        RequestAction = action.ToString()
    };
}
