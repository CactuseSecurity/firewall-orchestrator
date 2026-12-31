namespace FWO.Data.Flow
{
    /// <summary>
    /// Kind of a mapping of normalized objects to flow objects, as changed in Settings > Flow.
    /// </summary>
    public enum FlowObjectMappingKind
    {
        /// <summary>Network object mapped to a flow network object (flow_nwobj_id).</summary>
        NetworkObject,
        /// <summary>Network group mapped to a flow network group (flow_nwgrp_id).</summary>
        NetworkGroup,
        /// <summary>Service mapped to a flow service object (flow_svcobj_id).</summary>
        Service,
        /// <summary>Service group mapped to a flow service group (flow_svcgrp_id).</summary>
        ServiceGroup,
        /// <summary>Time object mapped to a flow time object (flow_timeobj_id).</summary>
        TimeObject
    }
}
