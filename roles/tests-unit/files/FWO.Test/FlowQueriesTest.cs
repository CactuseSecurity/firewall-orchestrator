using FWO.Api.Client.Queries;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowQueriesTest
    {
        [Test]
        public void FlowQueries_LoadCustomObjectCandidatesQuery()
        {
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("query getFlowCustomObjectCandidates"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("networkObjects: objects"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("obj_uid"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("flow_nwobj_id"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("flow_nwgrp_id"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("flow_active"));
            Assert.That(FlowQueries.getFlowCustomObjectCandidates, Does.Contain("type: stm_obj_typ"));
        }

        [Test]
        public void FlowQueries_LoadCustomObjectNamingCandidatesQuery()
        {
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Contain("query getFlowCustomObjectNamingCandidates"));
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Contain("networkObjects: objects"));
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Contain("flow_nwgrp_id"));
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Contain("hide_in_gui: { _eq: false }"));
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Contain("is_pure_routing_device: { _eq: false }"));
            Assert.That(FlowQueries.getFlowCustomObjectNamingCandidates, Does.Not.Contain("dev_typ_is_multi_mgmt"));
        }

        [Test]
        public void FlowQueries_LoadCustomServiceNamingCandidatesQuery()
        {
            Assert.That(FlowQueries.getFlowCustomServiceNamingCandidates, Does.Contain("query getFlowCustomServiceNamingCandidates"));
            Assert.That(FlowQueries.getFlowCustomServiceNamingCandidates, Does.Contain("serviceObjects: services("));
            Assert.That(FlowQueries.getFlowCustomServiceNamingCandidates, Does.Contain("flow_svcgrp_id"));
            Assert.That(FlowQueries.getFlowCustomServiceNamingCandidates, Does.Contain("is_pure_routing_device: { _eq: false }"));
            Assert.That(FlowQueries.getFlowCustomServiceNamingCandidates, Does.Not.Contain("dev_typ_is_multi_mgmt"));
        }

        [Test]
        public void FlowQueries_LoadCustomTimeObjectNamingCandidatesQuery()
        {
            Assert.That(FlowQueries.getFlowCustomTimeObjectNamingCandidates, Does.Contain("query getFlowCustomTimeObjectNamingCandidates"));
            Assert.That(FlowQueries.getFlowCustomTimeObjectNamingCandidates, Does.Contain("timeObjects: time_objects("));
            Assert.That(FlowQueries.getFlowCustomTimeObjectNamingCandidates, Does.Contain("flow_timeobj_id"));
            Assert.That(FlowQueries.getFlowCustomTimeObjectNamingCandidates, Does.Contain("is_pure_routing_device: { _eq: false }"));
            Assert.That(FlowQueries.getFlowCustomTimeObjectNamingCandidates, Does.Not.Contain("dev_typ_is_multi_mgmt"));
        }

        [Test]
        public void FlowQueries_LoadFlowCatalogQueries()
        {
            Assert.That(FlowQueries.getFlowAddressObjects, Does.Contain("query getFlowAddressObjects"));
            Assert.That(FlowQueries.getFlowAddressObjects, Does.Contain("fragment flowNwObjectFragment"));
            Assert.That(FlowQueries.getFlowAddressObjects, Does.Not.Contain("objects("));
            Assert.That(FlowQueries.getFlowAddressGroups, Does.Contain("query getFlowAddressGroups"));
            Assert.That(FlowQueries.getFlowAddressGroups, Does.Contain("fragment flowNwGroupWithMembersFragment"));
            Assert.That(FlowQueries.getFlowAddressGroups, Does.Not.Contain("objects("));
            Assert.That(FlowQueries.getFlowServiceObjects, Does.Contain("query getFlowServiceObjects"));
            Assert.That(FlowQueries.getFlowServiceObjects, Does.Contain("fragment flowSvcObjectFragment"));
            Assert.That(FlowQueries.getFlowServiceObjects, Does.Contain("show_in_request_module"));
            Assert.That(FlowQueries.getFlowServiceObjects, Does.Not.Contain("services("));
            Assert.That(FlowQueries.getFlowServiceGroups, Does.Contain("query getFlowServiceGroups"));
            Assert.That(FlowQueries.getFlowServiceGroups, Does.Contain("fragment flowSvcGroupWithMembersFragment"));
            Assert.That(FlowQueries.getFlowServiceGroups, Does.Not.Contain("services("));
            Assert.That(FlowQueries.getFlowTimeObjectId, Does.Contain("query getFlowTimeObjectId"));
            Assert.That(FlowQueries.getFlowTimeObjectId, Does.Contain("timeobjects: flow_timeobject(where: $where, order_by: [{ timeobj_id: asc }], limit: 1)"));
            Assert.That(FlowQueries.getFlowTimeObjectId, Does.Contain("timeobj_id"));
            Assert.That(FlowQueries.getFlowTimeObjectId, Does.Contain("name"));
            Assert.That(FlowQueries.getFlowTimeObjects, Does.Contain("query getFlowTimeObjects"));
            Assert.That(FlowQueries.getFlowTimeObjects, Does.Contain("fragment flowTimeObjectFragment"));
            Assert.That(FlowQueries.getFlowTimeObjects, Does.Not.Contain("time_objects("));
            Assert.That(FlowQueries.getFlowAddressObjectId, Does.Contain("query getFlowAddressObjectId"));
            Assert.That(FlowQueries.getFlowServiceObjectId, Does.Contain("query getFlowServiceObjectId"));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("query getFlowCustomServiceCandidates"));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("serviceObjects: services("));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("svc_uid"));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("svc_port_end"));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("flow_active"));
            Assert.That(FlowQueries.getFlowCustomServiceCandidates, Does.Contain("ip_proto_id: { _is_null: false, _neq: -1 }"));
            Assert.That(FlowQueries.getFlowCustomTimeObjectCandidates, Does.Contain("query getFlowCustomTimeObjectCandidates"));
        }

        [Test]
        public void FlowQueries_LoadNwObjectCatalogQuery()
        {
            Assert.That(FlowQueries.getFlowNwObjectCatalog, Does.Contain("query getFlowNwObjectCatalog"));
            Assert.That(FlowQueries.getFlowNwObjectCatalog, Does.Contain("fragment flowNwObjectFragment"));
        }

        [Test]
        public void FlowQueries_LoadRequestCatalogQueries()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FlowQueries.getFlowRequestNwObjectCatalog, Does.Contain("query getFlowRequestNwObjectCatalog"));
                Assert.That(FlowQueries.getFlowRequestNwObjectCatalog, Does.Not.Contain("fragment flowNwObjectFragment"));
                Assert.That(FlowQueries.getFlowRequestNwObjectCatalog, Does.Not.Contain("objects("));
                Assert.That(FlowQueries.getFlowRequestSvcObjectCatalog, Does.Contain("query getFlowRequestSvcObjectCatalog"));
                Assert.That(FlowQueries.getFlowRequestSvcObjectCatalog, Does.Not.Contain("fragment flowSvcObjectFragment"));
                Assert.That(FlowQueries.getFlowRequestSvcObjectCatalog, Does.Not.Contain("services("));
                Assert.That(FlowQueries.getFlowRequestTimeObjectCatalog, Does.Contain("query getFlowRequestTimeObjectCatalog"));
                Assert.That(FlowQueries.getFlowRequestTimeObjectCatalog, Does.Not.Contain("fragment flowTimeObjectFragment"));
                Assert.That(FlowQueries.getFlowRequestTimeObjectCatalog, Does.Not.Contain("time_objects("));
            });
        }

        [Test]
        public void FlowQueries_LoadSelectableManagementsQuery()
        {
            Assert.That(FlowQueries.getFlowSelectableManagements, Does.Contain("query getFlowSelectableManagements"));
            Assert.That(FlowQueries.getFlowSelectableManagements, Does.Contain("where: { dev_typ_id: { _lte: 1000 } } order_by: { mgm_name: asc }"));
        }

        [Test]
        public void FlowQueries_LoadFlowSyncQueries()
        {
            Assert.That(FlowQueries.getFlowSyncNwObjects, Does.Contain("query getFlowSyncNwObjects"));
            Assert.That(FlowQueries.getFlowSyncNwGroups, Does.Contain("query getFlowSyncNwGroups"));
            Assert.That(FlowQueries.getFlowSyncSvcObjects, Does.Contain("query getFlowSyncSvcObjects"));
            Assert.That(FlowQueries.getFlowSyncSvcGroups, Does.Contain("query getFlowSyncSvcGroups"));
            Assert.That(FlowQueries.getFlowSyncTimeObjects, Does.Contain("query getFlowSyncTimeObjects"));
            Assert.That(FlowQueries.getFlowSyncAccesses, Does.Contain("query getFlowSyncAccesses"));
            Assert.That(FlowQueries.getPendingFlowSyncImports, Does.Contain("query getPendingFlowSyncImports"));
        }

        [Test]
        public void FlowQueries_LoadFlowNamingCandidateQueries()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FlowQueries.getFlowNwObjectNamingCandidates, Does.Contain("query getFlowNwObjectNamingCandidates"));
                Assert.That(FlowQueries.getFlowNwGroupNamingCandidates, Does.Contain("query getFlowNwGroupNamingCandidates"));
                Assert.That(FlowQueries.getFlowSvcObjectNamingCandidates, Does.Contain("query getFlowSvcObjectNamingCandidates"));
                Assert.That(FlowQueries.getFlowSvcGroupNamingCandidates, Does.Contain("query getFlowSvcGroupNamingCandidates"));
                Assert.That(FlowQueries.getFlowTimeObjectNamingCandidates, Does.Contain("query getFlowTimeObjectNamingCandidates"));
                Assert.That(FlowQueries.getFlowNwObjectNamingCandidates, Does.Contain("flow_active"));
                Assert.That(FlowQueries.getFlowNwGroupNamingCandidates, Does.Contain("flow_active"));
                Assert.That(FlowQueries.getFlowSvcObjectNamingCandidates, Does.Contain("flow_active"));
                Assert.That(FlowQueries.getFlowSvcGroupNamingCandidates, Does.Contain("flow_active"));
                Assert.That(FlowQueries.getFlowTimeObjectNamingCandidates, Does.Contain("flow_active"));
            });
        }

        [Test]
        public void FlowQueries_LoadFlowSyncManagementDataQuery()
        {
            Assert.That(FlowQueries.getFlowSyncManagementData, Does.Contain("query getFlowSyncManagementData"));
            Assert.That(FlowQueries.getFlowSyncManagementData, Does.Contain("fragment networkObjectFlowSyncDetails"));
            Assert.That(FlowQueries.getFlowSyncManagementData, Does.Contain("fragment networkServiceFlowSyncDetails"));
            Assert.That(FlowQueries.getFlowSyncManagementData, Does.Contain("fragment timeObjectFlowSyncDetails"));
            Assert.That(FlowQueries.getFlowSyncManagementData, Does.Contain("fragment ruleFlowSyncDetails"));
        }

        [Test]
        public void FlowQueries_FlowSyncManagementDataLoadsMappedGroups()
        {
            // the sync needs the mapped groups to map them again once their members changed (#5989)
            string query = string.Join(' ', FlowQueries.getFlowSyncManagementData.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

            Assert.That(query, Does.Contain("{ flow_nwgrp_id: { _is_null: false } }"));
            Assert.That(query, Does.Contain("{ flow_svcgrp_id: { _is_null: false } }"));
        }

        [Test]
        public void FlowQueries_LoadFlowSyncMutations()
        {
            Assert.That(FlowQueries.insertFlowNwObjects, Does.Contain("mutation insertFlowNwObjects"));
            Assert.That(FlowQueries.insertFlowSvcObjects, Does.Contain("mutation insertFlowSvcObjects"));
            Assert.That(FlowQueries.insertFlowTimeObjects, Does.Contain("mutation insertFlowTimeObjects"));
            Assert.That(FlowQueries.insertFlowNwGroups, Does.Contain("mutation insertFlowNwGroups"));
            Assert.That(FlowQueries.insertFlowNwGroupMembers, Does.Contain("mutation insertFlowNwGroupMembers"));
            Assert.That(FlowQueries.insertFlowSvcGroups, Does.Contain("mutation insertFlowSvcGroups"));
            Assert.That(FlowQueries.insertFlowSvcGroupMembers, Does.Contain("mutation insertFlowSvcGroupMembers"));
            Assert.That(FlowQueries.insertFlowAccesses, Does.Contain("mutation insertFlowAccesses"));
            Assert.That(FlowQueries.updateObjectFlowMappings, Does.Contain("mutation updateObjectFlowMappings"));
            Assert.That(FlowQueries.updateServiceFlowMappings, Does.Contain("mutation updateServiceFlowMappings"));
            Assert.That(FlowQueries.updateTimeObjectFlowMappings, Does.Contain("mutation updateTimeObjectFlowMappings"));
            Assert.That(FlowQueries.updateRuleFlowMappings, Does.Contain("mutation updateRuleFlowMappings"));
            Assert.That(FlowQueries.updateImportControlForFlowSync, Does.Contain("mutation updateImportControlForFlowSync"));
        }
    }
}
