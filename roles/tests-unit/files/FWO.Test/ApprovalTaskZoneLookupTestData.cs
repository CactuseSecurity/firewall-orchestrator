using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using NetTools;

namespace FWO.Test;

/// <summary>
/// Builds zone lookups for tests the way the middleware resolves them: every address range of the tasks gets the
/// zones whose ranges overlap it.
/// </summary>
internal static class ApprovalTaskZoneLookupTestData
{
    internal static ApprovalTaskZoneLookup Resolve(IEnumerable<NetworkZone> zones, IEnumerable<WfReqTask> tasks)
    {
        ApprovalTaskZoneLookup lookup = new();
        foreach (IPAddressRange range in lookup.MissingRanges(tasks))
        {
            lookup.Set(range, zones
                .Where(zone => zone.IPRanges.Any(zoneRange => IpOperations.RangeOverlapExists(zoneRange, range)))
                .Select(zone => zone.Name));
        }
        return lookup;
    }
}
