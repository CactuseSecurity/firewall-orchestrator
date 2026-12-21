import json
from pathlib import Path
from typing import Any

import pytest
from fw_modules.paloaltomanagement2023ff import palo_normalizer
from fw_modules.paloaltomanagement2023ff.palo_mapping import get_vsys_name
from fw_modules.paloaltomanagement2023ff.palo_models import (
    PaloAddress,
    PaloNativeConfig,
    PaloScopeConfig,
    PaloSecurityRule,
)
from fw_modules.paloaltomanagement2023ff.palo_network import normalize_address
from fw_modules.paloaltomanagement2023ff.palo_rule import get_rule_comment, get_rule_track, normalize_rules
from fw_modules.paloaltomanagement2023ff.palo_scope import PaloScopeObjects
from fw_modules.paloaltomanagement2023ff.palo_service import create_port_service_objects
from fwo_exceptions import FwoImporterError
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from models.fwconfig_normalized import FwConfigNormalized
from models.management import Management
from models.rule import RuleAction, RuleNormalized, RuleTrack
from netaddr import IPNetwork

DATA_DIR = Path(__file__).parent / "data"


def load_native_config(file_name: str) -> PaloNativeConfig:
    return PaloNativeConfig.model_validate(json.loads((DATA_DIR / file_name).read_text()))


def make_management(
    uid: str,
    devices: list[dict[str, Any]],
    is_super_manager: bool = False,
    sub_managers: list[Management] | None = None,
    domain_name: str | None = None,
    import_disabled: bool = False,
) -> ManagementController:
    return ManagementController(
        mgm_id=hash(uid) % 1000,
        uid=uid,
        devices=devices,
        device_info=DeviceInfo(name=f"name-{uid}", type_name="Palo Alto Panorama", type_version="2023ff"),
        connection_info=ConnectionInfo(hostname="panorama.example.com", port=443),
        importer_hostname="importer",
        credential_info=CredentialInfo(),
        manager_info=ManagerInfo(
            is_super_manager=is_super_manager,
            sub_manager_ids=[sub.mgm_id for sub in sub_managers or []],
            sub_managers=sub_managers or [],
        ),
        domain_info=DomainInfo(domain_name=domain_name),
        import_disabled=import_disabled,
    )


@pytest.fixture
def firewall_config() -> FwConfigNormalized:
    management = make_management("fw-mgm", [{"name": "fw1", "uid": "fw1-uid", "local_rulebase_name": "vsys1"}])
    manager_list = palo_normalizer.normalize_config(
        load_native_config("paloalto_firewall_native_config.json"), management, force_import=False
    )
    assert len(manager_list.ManagerSet) == 1
    assert manager_list.ManagerSet[0].manager_uid == "fw-mgm"
    assert not manager_list.ManagerSet[0].is_super_manager
    return manager_list.ManagerSet[0].configs[0]


def test_firewall_addresses(firewall_config: FwConfigNormalized) -> None:
    objects = firewall_config.network_objects

    assert objects["dns-server"].obj_typ == "host"
    assert objects["dns-server"].obj_comment == "shared DNS"
    assert objects["corp-net6"].obj_typ == "network"
    assert objects["vsys1/web-server"].obj_name == "web-server"
    assert objects["vsys1/web-net"].obj_ip_end == IPNetwork("10.1.1.255/32")
    assert objects["vsys1/client-range"].obj_typ == "ip_range"
    assert objects["vsys1/update-site"].obj_typ == "domain"
    assert objects["vsys1/odd-mask"].obj_typ == "dynamic_net_obj"
    assert objects["vsys1/tagged-web"].obj_typ == "dynamic_net_obj"
    assert "'web'" in str(objects["vsys1/tagged-web"].obj_comment)


def test_firewall_static_groups_resolve_local_and_shared_members(firewall_config: FwConfigNormalized) -> None:
    objects = firewall_config.network_objects

    assert objects["vsys1/web-group"].obj_member_refs == "vsys1/nested-group|vsys1/web-net|vsys1/web-server"
    assert objects["vsys1/web-group"].obj_member_names == "nested-group|web-net|web-server"
    assert objects["vsys1/nested-group"].obj_member_refs == "dns-server"


def test_firewall_services(firewall_config: FwConfigNormalized) -> None:
    services = firewall_config.service_objects

    assert services["dns-udp"].ip_proto == 17
    web_ports = services["vsys1/web-ports"]
    assert web_ports.svc_typ == "group"
    assert web_ports.svc_comment == "web"
    assert str(web_ports.svc_member_refs).split("|") == [
        "vsys1/web-ports:tcp:443",
        "vsys1/web-ports:tcp:80",
        "vsys1/web-ports:tcp:8000-8080",
    ]
    assert (
        services["vsys1/web-ports:tcp:8000-8080"].svc_port,
        services["vsys1/web-ports:tcp:8000-8080"].svc_port_end,
    ) == (
        8000,
        8080,
    )
    assert (services["vsys1/ssh"].svc_port, services["vsys1/ssh"].ip_proto) == (22, 6)
    assert services["vsys1/ssh"].svc_comment == "source ports (not imported): 1024-65535"
    assert services["vsys1/admin-services"].svc_member_refs == "dns-udp|vsys1/ssh"
    assert services["service-https"].svc_port == 443


def test_firewall_rules(firewall_config: FwConfigNormalized) -> None:
    rulebase = firewall_config.rulebases[0]
    rules = list(rulebase.rules.values())

    assert rulebase.uid == "vsys/vsys1/security"
    assert [rule.rule_name for rule in rules] == ["allow-web", "apps-default", "deny-rest"]

    allow_web = rules[0]
    assert allow_web.rule_src_refs == "any"
    assert allow_web.rule_dst_refs == "192.0.2.7|vsys1/web-group"
    assert allow_web.rule_svc_refs == "service-https|vsys1/web-ports"
    assert allow_web.rule_src_zone == "untrust"
    assert allow_web.rule_dst_zone == "dmz|trust"
    assert allow_web.rule_action == RuleAction.ACCEPT
    assert allow_web.rule_track == RuleTrack.LOG
    assert allow_web.rule_comment == "web access"
    assert allow_web.rule_installon is None

    apps_default = rules[1]
    assert apps_default.rule_svc_refs == "application:ssl|application:web-browsing"
    assert apps_default.rule_src_neg
    assert apps_default.rule_disabled
    assert apps_default.rule_action == RuleAction.REJECT
    assert apps_default.rule_track == RuleTrack.NONE
    assert apps_default.rule_dst_zone is None

    deny_rest = rules[2]
    assert deny_rest.rule_svc_refs == "any"
    assert deny_rest.rule_action == RuleAction.DROP
    assert deny_rest.rule_track == RuleTrack.LOG
    assert firewall_config.network_objects["unknown-edl"].obj_typ == "dynamic_net_obj"


def test_firewall_zones_and_gateway(firewall_config: FwConfigNormalized) -> None:
    assert set(firewall_config.zone_objects) == {"trust", "untrust", "dmz"}
    gateway = firewall_config.gateways[0]
    assert gateway.Uid == "fw1-uid"
    assert gateway.Name == "fw1"
    assert [link.to_rulebase_uid for link in gateway.RulebaseLinks] == ["vsys/vsys1/security"]
    assert gateway.RulebaseLinks[0].is_initial


def test_firewall_all_rule_refs_resolve(firewall_config: FwConfigNormalized) -> None:
    for rule in firewall_config.rulebases[0].rules.values():
        for ref in rule.rule_src_refs.split("|") + rule.rule_dst_refs.split("|"):
            assert ref in firewall_config.network_objects
        for ref in rule.rule_svc_refs.split("|"):
            assert ref in firewall_config.service_objects
    for nw_obj in firewall_config.network_objects.values():
        for ref in (nw_obj.obj_member_refs or "").split("|") if nw_obj.obj_member_refs else []:
            assert ref in firewall_config.network_objects


def test_firewall_device_of_unknown_vsys_fails() -> None:
    management = make_management("fw-mgm", [{"name": "fw1", "uid": "fw1", "local_rulebase_name": "vsys9"}])

    with pytest.raises(FwoImporterError, match="vsys9"):
        palo_normalizer.normalize_config(load_native_config("paloalto_firewall_native_config.json"), management, False)


def test_firewall_skips_disabled_devices() -> None:
    management = make_management(
        "fw-mgm", [{"name": "fw1", "uid": "fw1", "local_rulebase_name": "vsys9", "importDisabled": True}]
    )

    manager_list = palo_normalizer.normalize_config(
        load_native_config("paloalto_firewall_native_config.json"), management, False
    )

    assert manager_list.ManagerSet[0].configs[0].gateways == []


def make_panorama(sub_import_disabled: bool = False) -> ManagementController:
    sub_manager = make_management(
        "dg-mgm",
        [{"name": "branch-fw", "uid": "007951000123456"}],
        domain_name="DG-Branch",
        import_disabled=sub_import_disabled,
    )
    return make_management("panorama-mgm", [], is_super_manager=True, sub_managers=[sub_manager])


def test_panorama_super_manager_holds_shared_objects_and_rules() -> None:
    manager_list = palo_normalizer.normalize_config(
        load_native_config("paloalto_panorama_native_config.json"), make_panorama(), False
    )

    super_manager, sub_manager = manager_list.ManagerSet
    assert super_manager.manager_uid == "panorama-mgm"
    assert super_manager.is_super_manager
    global_config = super_manager.configs[0]
    assert [rulebase.uid for rulebase in global_config.rulebases] == ["shared/pre", "shared/post"]
    assert all(rulebase.is_global for rulebase in global_config.rulebases)
    assert global_config.gateways == []
    # 'any' used by device group rules is created in the shared objects
    assert {"dns-server", "any"} <= set(global_config.network_objects)
    assert {"any", "application:dns"} <= set(global_config.service_objects)
    assert "application-default" not in global_config.service_objects

    assert sub_manager.manager_uid == "dg-mgm"
    sub_config = sub_manager.configs[0]
    assert "any" not in sub_config.network_objects
    assert [rulebase.uid for rulebase in sub_config.rulebases] == [
        "device-group/DG-Branch/pre",
        "device-group/DG-Branch/post",
    ]
    rule = sub_config.rulebases[0].rules["bbbbbbbb-0000-0000-0000-000000000001"]
    assert rule.rule_dst_refs == "dns-server"
    assert rule.rule_src_refs == "DG-Branch/branch-net"
    assert rule.rule_svc_refs == "DG-Branch/tcp-8443"
    assert set(sub_config.zone_objects) == {"inside", "outside"}


def test_panorama_gateway_links_follow_processing_order() -> None:
    manager_list = palo_normalizer.normalize_config(
        load_native_config("paloalto_panorama_native_config.json"), make_panorama(), False
    )

    gateway = manager_list.ManagerSet[1].configs[0].gateways[0]
    assert gateway.Uid == "007951000123456"
    assert [(link.to_rulebase_uid, link.is_global) for link in gateway.RulebaseLinks] == [
        ("shared/pre", True),
        ("device-group/DG-Branch/pre", False),
        ("device-group/DG-Branch/post", False),
        ("shared/post", True),
    ]


def test_panorama_skips_disabled_sub_managers_unless_forced() -> None:
    native_config = load_native_config("paloalto_panorama_native_config.json")

    assert len(palo_normalizer.normalize_config(native_config, make_panorama(True), False).ManagerSet) == 1
    assert len(palo_normalizer.normalize_config(native_config, make_panorama(True), True).ManagerSet) == 2


def test_panorama_missing_device_group_fails() -> None:
    native_config = load_native_config("paloalto_panorama_native_config.json")
    native_config.scopes = []

    with pytest.raises(FwoImporterError, match="DG-Branch"):
        palo_normalizer.normalize_config(native_config, make_panorama(), False)


@pytest.mark.parametrize("is_panorama", [True, False])
def test_native_config_must_match_management_kind(is_panorama: bool) -> None:
    management = make_panorama() if not is_panorama else make_management("fw", [])

    with pytest.raises(FwoImporterError, match="super manager"):
        palo_normalizer.normalize_config(PaloNativeConfig(is_panorama=is_panorama), management, False)


def test_rule_without_uuid_uses_rulebase_and_name() -> None:
    rule = PaloSecurityRule.model_validate({"@name": "legacy", "action": "allow"})

    rules = normalize_rules([rule], "vsys/vsys1/security", PaloScopeObjects(None))

    assert list(rules) == ["vsys/vsys1/security/legacy"]


def test_duplicate_rule_uids_fail() -> None:
    rule = PaloSecurityRule.model_validate({"@name": "dup", "@uuid": "u1", "action": "allow"})

    with pytest.raises(FwoImporterError, match="duplicate"):
        normalize_rules([rule, rule], "rb", PaloScopeObjects(None))


@pytest.mark.parametrize(
    ("log_start", "log_end", "expected"),
    [
        (None, None, RuleTrack.LOG),
        ("no", "no", RuleTrack.NONE),
        ("yes", "no", RuleTrack.LOG),
        (None, "yes", RuleTrack.LOG),
    ],
)
def test_rule_track(log_start: str | None, log_end: str | None, expected: RuleTrack) -> None:
    rule = PaloSecurityRule.model_validate(
        {"@name": "r", "action": "allow", "log-start": log_start, "log-end": log_end}
    )

    assert get_rule_track(rule) == expected


def test_rule_with_applications_and_specific_services_lists_both() -> None:
    scope = PaloScopeConfig.model_validate(
        {
            "location": "vsys",
            "name": "vsys1",
            "services": [{"@name": "tcp-8080", "protocol": {"tcp": {"port": "8080"}}}],
        }
    )
    shared = PaloScopeObjects(None)
    scope_objects = PaloScopeObjects("vsys1", parent=shared)
    palo_normalizer.normalize_scope_objects(scope, scope_objects)
    rule = PaloSecurityRule.model_validate(
        {
            "@name": "r",
            "@uuid": "u",
            "action": "allow",
            "application": {"member": "web-browsing"},
            "service": {"member": ["tcp-8080"]},
            "source-user": {"member": ["alice"]},
        }
    )

    rules = normalize_rules([rule], "rb", scope_objects)

    assert rules["u"].rule_svc_refs == "vsys1/tcp-8080|application:web-browsing"
    assert rules["u"].rule_svc == "tcp-8080|web-browsing"


def test_unknown_service_and_protocol_less_service() -> None:
    scope = PaloScopeConfig.model_validate(
        {"location": "vsys", "name": "vsys1", "services": [{"@name": "odd"}], "service_groups": [{"@name": "g"}]}
    )
    scope_objects = PaloScopeObjects("vsys1", parent=PaloScopeObjects(None))
    palo_normalizer.normalize_scope_objects(scope, scope_objects)

    assert scope_objects.resolve_service("not-there") == ("not-there", "not-there")
    assert scope_objects.service_objects["not-there"].ip_proto is None
    assert scope_objects.service_objects["vsys1/odd"].ip_proto is None
    assert scope_objects.service_objects["vsys1/g"].svc_member_refs is None


def test_service_http_predefined_is_a_group() -> None:
    shared = PaloScopeObjects(None)
    PaloScopeObjects("vsys1", parent=shared).resolve_service("service-http")

    assert shared.service_objects["service-http"].svc_typ == "group"
    assert shared.service_objects["service-http:tcp:8080"].svc_port == 8080


def test_create_port_service_objects_single_port() -> None:
    services = create_port_service_objects("uid", "name", "sctp", "2905", None)

    assert len(services) == 1
    assert (services[0].svc_uid, services[0].ip_proto, services[0].svc_port) == ("uid", 132, 2905)


def test_invalid_address_value_becomes_dynamic() -> None:
    scope = PaloScopeConfig.model_validate(
        {
            "location": "vsys",
            "name": "v",
            "addresses": [{"@name": "bad", "ip-netmask": "not-an-ip"}, {"@name": "empty"}],
        }
    )
    scope_objects = PaloScopeObjects("v", parent=PaloScopeObjects(None))
    palo_normalizer.normalize_scope_objects(scope, scope_objects)

    assert scope_objects.network_objects["v/bad"].obj_typ == "dynamic_net_obj"
    assert scope_objects.network_objects["v/empty"].obj_typ == "dynamic_net_obj"


def test_vsys_defaults_to_vsys1() -> None:
    assert get_vsys_name({"local_rulebase_name": None}) == "vsys1"


def test_panorama_with_gateways_of_its_own_fails() -> None:
    panorama = make_panorama()
    panorama.devices = [{"name": "fw", "uid": "fw"}]

    with pytest.raises(FwoImporterError, match="Palo Alto Management"):
        palo_normalizer.normalize_config(load_native_config("paloalto_panorama_native_config.json"), panorama, False)


def test_generated_member_uids_cannot_collide_with_service_names() -> None:

    members_and_group = create_port_service_objects("web", "web", "tcp", "80,443", None)
    same_named_service = create_port_service_objects("web_tcp_80", "web_tcp_80", "udp", "53", None)

    generated_uids = {svc.svc_uid for svc in members_and_group}
    assert generated_uids == {"web:tcp:80", "web:tcp:443", "web"}
    assert same_named_service[0].svc_uid not in generated_uids


def test_firewall_gateways_with_one_uid_fail() -> None:
    # e.g. a cloned device that kept the uid of its original
    management = make_management(
        "pa-mgm",
        [
            {"name": "fw-vsys1", "uid": "serial-1"},
            {"name": "fw-vsys2", "uid": "serial-1", "local_rulebase_name": "vsys2"},
        ],
    )

    with pytest.raises(FwoImporterError, match="share the uid 'serial-1'"):
        palo_normalizer.normalize_config(load_native_config("paloalto_firewall_native_config.json"), management, False)


def test_panorama_sub_manager_gateways_with_one_uid_fail() -> None:
    panorama = make_panorama()
    panorama.sub_managers[0].devices.append(
        {"name": "disabled-clone", "uid": "007951000123456", "importDisabled": True}
    )

    with pytest.raises(FwoImporterError, match="'branch-fw' and 'disabled-clone' of management 'name-dg-mgm'"):
        palo_normalizer.normalize_config(load_native_config("paloalto_panorama_native_config.json"), panorama, False)


def test_a_changed_fqdn_target_changes_the_object() -> None:
    first = normalize_address(PaloAddress.model_validate({"@name": "updates", "fqdn": "a.example.com"}), "u")
    second = normalize_address(PaloAddress.model_validate({"@name": "updates", "fqdn": "b.example.com"}), "u")

    assert first.obj_typ == "domain"
    assert first.obj_comment == "fqdn: a.example.com"
    assert first != second


@pytest.mark.parametrize(
    ("fields", "expected"),
    [
        ({}, "allow web"),
        ({"source-user": {"member": ["any"]}, "service": {"member": ["any"]}}, "allow web"),
        (
            {"service": {"member": ["application-default"]}},
            "allow web; criteria not imported: service application-default (only the default ports of the applications)",
        ),
        (
            {"source-user": {"member": ["alice", "bob"]}},
            "allow web; criteria not imported: source users alice, bob",
        ),
    ],
)
def test_rule_comment_names_unimported_criteria(fields: dict[str, object], expected: str) -> None:
    rule = PaloSecurityRule.model_validate(
        {"@name": "r", "action": "allow", "description": "allow web", "application": {"member": ["web-browsing"]}}
        | fields
    )

    assert get_rule_comment(rule) == expected


def test_application_default_and_any_service_differ() -> None:
    shared = PaloScopeObjects(None)

    def normalize_with_service(service: str) -> RuleNormalized:
        rule = PaloSecurityRule.model_validate(
            {
                "@name": "r",
                "@uuid": "u",
                "action": "allow",
                "application": {"member": ["web-browsing"]},
                "service": {"member": [service]},
            }
        )
        return normalize_rules([rule], "rb", shared)["u"]

    application_default_rule = normalize_with_service("application-default")
    any_service_rule = normalize_with_service("any")

    assert any_service_rule.rule_comment is None
    assert application_default_rule.rule_comment == (
        "criteria not imported: service application-default (only the default ports of the applications)"
    )
    assert application_default_rule != any_service_rule


def test_application_default_without_applications_needs_no_note() -> None:
    rule = PaloSecurityRule.model_validate(
        {"@name": "r", "action": "allow", "service": {"member": ["application-default"]}}
    )

    assert get_rule_comment(rule) is None
