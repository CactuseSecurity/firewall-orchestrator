using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Why a member change of a group task cannot be applied, see <see cref="RequestGroupMembership.ApplyStrictly"/>.
    /// </summary>
    public enum GroupMemberChangeFailure
    {
        None,
        /// <summary>The request action of the change is unknown.</summary>
        InvalidAction,
        /// <summary>A modification or removal matches several members.</summary>
        Ambiguous,
        /// <summary>A modification or removal matches no member.</summary>
        NoMatch
    }

    /// <summary>
    /// The effective members of a group ordered in a ticket: the member rows of the group task, applied in their order to
    /// the members before the change. create and addAfterCreation add the row, unchanged keeps the member, modify replaces
    /// the member it matches and delete removes it. A row matches a member by its strongest identity: Flow object, Flow
    /// group, network object, object task of the ticket, address, catalog group name, name.
    /// Rule positioning (see CreationRuleNetworkInputResolver) and the path analysis (see <see cref="RequestElementRanges"/>)
    /// share this, so that a superseded or removed member gives no address in either.
    /// </summary>
    public static class RequestGroupMembership
    {
        /// <summary>
        /// Applies member changes to the members known before the change, e.g. the members of the catalog group a group
        /// modification changes. Stops at the first change that cannot be applied exactly.
        /// </summary>
        /// <param name="members">The members before the change; changed in place.</param>
        /// <param name="changes">The member rows of the group task, in their order.</param>
        /// <param name="sameAddress">Whether two elements have the same address.</param>
        /// <returns><see cref="GroupMemberChangeFailure.None"/>, or why a change cannot be applied.</returns>
        public static GroupMemberChangeFailure ApplyStrictly(List<WfReqElement> members, IEnumerable<WfReqElement> changes,
            Func<WfReqElement, WfReqElement, bool> sameAddress)
        {
            foreach (WfReqElement change in changes)
            {
                GroupMemberChangeFailure failure = ApplyStrictly(members, change, sameAddress);
                if (failure != GroupMemberChangeFailure.None)
                {
                    return failure;
                }
            }
            return GroupMemberChangeFailure.None;
        }

        /// <summary>
        /// Applies one member change, see <see cref="ApplyStrictly(List{WfReqElement}, IEnumerable{WfReqElement}, Func{WfReqElement, WfReqElement, bool})"/>:
        /// an addition is appended without match, a modification or removal must match exactly one member, any other
        /// action changes nothing.
        /// </summary>
        private static GroupMemberChangeFailure ApplyStrictly(List<WfReqElement> members, WfReqElement change,
            Func<WfReqElement, WfReqElement, bool> sameAddress)
        {
            if (!TryParseAction(change, out RequestAction action))
            {
                return GroupMemberChangeFailure.InvalidAction;
            }
            if (IsAddition(action))
            {
                members.Add(change);
                return GroupMemberChangeFailure.None;
            }
            if (action is not (RequestAction.modify or RequestAction.delete))
            {
                return GroupMemberChangeFailure.None;
            }
            List<int> matches = MatchIndexes(members, change, action, sameAddress);
            if (matches.Count != 1)
            {
                return matches.Count > 1 ? GroupMemberChangeFailure.Ambiguous : GroupMemberChangeFailure.NoMatch;
            }
            if (action == RequestAction.modify)
            {
                members[matches[0]] = change;
            }
            else
            {
                members.RemoveAt(matches[0]);
            }
            return GroupMemberChangeFailure.None;
        }

        /// <summary>
        /// Returns the effective members of a group task whose members before the change are not known: a row marked
        /// unchanged stands for such a member, a modification without match adds the row, a removal without match
        /// removes nothing. A row with an unknown request action is kept as a member.
        /// </summary>
        /// <param name="rows">The member rows of the group task, in their order.</param>
        /// <returns>The member rows in effect after the change.</returns>
        public static List<WfReqElement> EffectiveMembers(IEnumerable<WfReqElement> rows)
        {
            return EffectiveMembers(rows, HaveSameRange);
        }

        /// <summary>
        /// Returns the effective members like <see cref="EffectiveMembers(IEnumerable{WfReqElement})"/>, comparing
        /// addresses with <paramref name="sameAddress"/>. An added row (create, addAfterCreation) is appended without
        /// being compared to the members before it.
        /// </summary>
        /// <param name="rows">The member rows of the group task, in their order.</param>
        /// <param name="sameAddress">Whether two elements with an address have the same address.</param>
        internal static List<WfReqElement> EffectiveMembers(IEnumerable<WfReqElement> rows, Func<WfReqElement, WfReqElement, bool> sameAddress)
        {
            List<WfReqElement> members = [];
            foreach (WfReqElement row in rows)
            {
                if (!TryParseAction(row, out RequestAction action) || IsAddition(action))
                {
                    members.Add(row);
                    continue;
                }
                List<int> matches = MatchIndexes(members, row, action, sameAddress);
                switch (action)
                {
                    case RequestAction.unchanged when matches.Count > 0:
                        break;
                    case RequestAction.modify when matches.Count > 0:
                        RemoveAll(members, matches.Skip(1));
                        members[matches[0]] = row;
                        break;
                    case RequestAction.delete:
                        RemoveAll(members, matches);
                        break;
                    default:
                        members.Add(row);
                        break;
                }
            }
            return members;
        }

        /// <summary>Whether the element has an address of its own.</summary>
        public static bool HasAddress(WfReqElement element) =>
            !string.IsNullOrWhiteSpace(element.IpString) || element.Cidr?.Valid == true;

        /// <summary>Whether two names are given and equal, ignoring case and surrounding blanks.</summary>
        public static bool SameName(string? left, string? right) =>
            !string.IsNullOrWhiteSpace(left)
            && !string.IsNullOrWhiteSpace(right)
            && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether the element may stand for a catalog group: it has a Flow group id, or it has a group name, no object
        /// id, and no name of its own other than the group's.
        /// </summary>
        public static bool CanRepresentCatalogGroup(WfReqElement element) =>
            element.FlowNetworkGroupId is > 0
            || element.FlowNetworkObjectId is not > 0
                && element.NetworkId is not > 0
                && !string.IsNullOrWhiteSpace(element.GroupName)
                && (string.IsNullOrWhiteSpace(element.Name) || SameName(element.GroupName, element.Name));

        /// <summary>Whether the action adds a member, so that it needs no match.</summary>
        private static bool IsAddition(RequestAction action) =>
            action is RequestAction.create or RequestAction.addAfterCreation;

        private static bool TryParseAction(WfReqElement change, out RequestAction action)
        {
            return Enum.TryParse(change.RequestAction, false, out action) && Enum.IsDefined(action);
        }

        /// <summary>
        /// The members the change matches by its strongest identity; a modification without any other identity matches
        /// by name.
        /// </summary>
        private static List<int> MatchIndexes(List<WfReqElement> members, WfReqElement change, RequestAction action,
            Func<WfReqElement, WfReqElement, bool> sameAddress)
        {
            List<int> matches = [.. Enumerable.Range(0, members.Count).Where(index => Matches(change, members[index], sameAddress))];
            if (matches.Count == 0 && action == RequestAction.modify && !HasStableIdentity(change) && !string.IsNullOrWhiteSpace(change.Name))
            {
                matches = [.. Enumerable.Range(0, members.Count).Where(index => SameName(change.Name, members[index].Name))];
            }
            return matches;
        }

        /// <summary>Whether a change matches a member; the name of the group a member belongs to is no identity.</summary>
        private static bool Matches(WfReqElement change, WfReqElement member, Func<WfReqElement, WfReqElement, bool> sameAddress)
        {
            if (change.FlowNetworkObjectId is > 0)
            {
                return change.FlowNetworkObjectId == member.FlowNetworkObjectId;
            }
            if (change.FlowNetworkGroupId is > 0)
            {
                return change.FlowNetworkGroupId == member.FlowNetworkGroupId;
            }
            if (change.NetworkId is > 0)
            {
                return change.NetworkId == member.NetworkId;
            }
            if (change.ObjectTaskId is > 0 && !HasAddress(change) && string.IsNullOrWhiteSpace(change.Name))
            {
                return change.ObjectTaskId == member.ObjectTaskId;
            }
            if (HasAddress(change))
            {
                return HasAddress(member) && sameAddress(change, member);
            }
            if (CanRepresentCatalogGroup(change))
            {
                return SameName(change.GroupName, member.GroupName);
            }
            return SameName(change.Name, member.Name);
        }

        private static bool HasStableIdentity(WfReqElement element) =>
            element.FlowNetworkObjectId is > 0 || element.FlowNetworkGroupId is > 0 || element.NetworkId is > 0;

        private static bool HaveSameRange(WfReqElement left, WfReqElement right) =>
            left.GetIpRange() is { } leftRange
            && right.GetIpRange() is { } rightRange
            && leftRange.Begin.Equals(rightRange.Begin)
            && leftRange.End.Equals(rightRange.End);

        private static void RemoveAll(List<WfReqElement> members, IEnumerable<int> indexes)
        {
            foreach (int index in indexes.OrderByDescending(index => index))
            {
                members.RemoveAt(index);
            }
        }
    }
}
