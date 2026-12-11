-- Illumio integration (issue #5927): device types of the Illumio Core PCE importer; the gateway type is the dummy
-- gateway the importer registers to group the policies enforced on the workloads
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (35,'Illumio Management','REST','Illumio','',false,true,false) ON CONFLICT DO NOTHING;
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (36,'Illumio Gateway','REST','Illumio','',false,false,false) ON CONFLICT DO NOTHING;
