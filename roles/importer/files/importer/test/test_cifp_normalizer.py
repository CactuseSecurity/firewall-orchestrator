import json
from pathlib import Path
from typing import Any

import pytest
from fw_modules.ciscofirepowerdomain7ff import cifp_normalizer
from fw_modules.ciscofirepowerdomain7ff.cifp_mapping import FmcDomainRef, find_domain, match_fmc_device
from fw_modules.ciscofirepowerdomain7ff.cifp_models import (
    FmcAccessPolicy,
    FmcAccessRule,
    FmcDevice,
    FmcNativeConfig,
    FmcNetworkLiteral,
    FmcNetworkObject,
    FmcPortLiteral,
    FmcPortObject,
    FmcRef,
)
from fw_modules.ciscofirepowerdomain7ff.cifp_network import normalize_network_object
from fw_modules.ciscofirepowerdomain7ff.cifp_objects import FmcObjectStore
from fw_modules.ciscofirepowerdomain7ff.cifp_rule import normalize_policy_rules
from fw_modules.ciscofirepowerdomain7ff.cifp_service import (
    get_protocol_number,
    normalize_port_object,
    resolve_port_literal,
)
from fwo_exceptions import FwoImporterError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from models.management import Management
from models.rule import RuleAction, RuleTrack
from netaddr import IPNetwork

NATIVE_CONFIG_FILE = Path(__file__).parent / "data" / "fmc_multi_domain_native_config.json"


def load_native_config() -> FmcNativeConfig:
    return FmcNativeConfig.model_validate(json.loads(NATIVE_CONFIG_FILE.read_text()))


def make_management(
    uid: str,
    devices: list[dict[str, Any]],
    is_super_manager: bool = False,
    sub_managers: list[Management] | None = None,
    domain_name: str | None = None,
    domain_uid: str | None = None,
    import_disabled: bool = False,
) -> ManagementController:
    return ManagementController(
        mgm_id=len(uid),
        uid=uid,
        devices=devices,
        device_info=DeviceInfo(name=f"name-{uid}"),
        connection_info=ConnectionInfo(hostname="fmc.example.com", port=443),
        importer_hostname="",
        credential_info=CredentialInfo(),
        manager_info=ManagerInfo(is_super_manager=is_super_manager, sub_managers=sub_managers or []),
        domain_info=DomainInfo(domain_name=domain_name, domain_uid=domain_uid),
        import_disabled=import_disabled,
    )


BRANCH_DEVICES = [{"name": "ftd-branch-1", "uid": "dev-uuid-1"}, {"name": "ftd-branch-2", "uid": "ftd-branch-2"}]


def normalize_multi_domain(sub_import_disabled: bool = False, force: bool = False) -> FwConfigManagerListController:
    branch = make_management("branch-mgm", BRANCH_DEVICES, domain_name="Branch", import_disabled=sub_import_disabled)
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])
    return cifp_normalizer.normalize_config(load_native_config(), fmc, force)


def test_global_domain_becomes_super_manager() -> None:
    super_manager, branch = normalize_multi_domain().ManagerSet

    assert (super_manager.manager_uid, super_manager.is_super_manager) == ("fmc-mgm", True)
    global_config = super_manager.configs[0]
    assert global_config.network_objects["g-net"].obj_ip_end == IPNetwork("10.255.255.255/32")
    assert global_config.service_objects["g-dns"].ip_proto == 17
    assert set(global_config.zone_objects) == {"inside"}
    # the policy owned by the Global domain is a global rulebase of the super manager
    assert [rulebase.uid for rulebase in global_config.rulebases] == ["pol-global"]
    assert global_config.rulebases[0].is_global
    assert global_config.rulebases[0].rules["gr1"].rule_action == RuleAction.ACCEPT
    # 'any' used by a rule of the Global policy lives in the super manager
    assert "any" in global_config.network_objects
    assert (branch.manager_uid, branch.is_super_manager) == ("branch-mgm", False)


def test_sub_domain_keeps_only_its_own_objects() -> None:
    branch_config = normalize_multi_domain().ManagerSet[1].configs[0]

    assert "g-host" not in branch_config.network_objects
    assert branch_config.network_objects["b-range"].obj_typ == "ip_range"
    assert branch_config.network_objects["b-fqdn"].obj_typ == "domain"
    assert branch_config.network_objects["b-grp"].obj_member_refs == "10.20.1.1|b-range|g-host"
    assert branch_config.service_objects["b-pgrp"].svc_member_refs == "g-dns|b-https"
    assert branch_config.service_objects["b-ping"].ip_proto == 1


def test_sub_domain_rules() -> None:
    branch_config = normalize_multi_domain().ManagerSet[1].configs[0]
    rulebase = branch_config.rulebases[0]

    assert (rulebase.uid, rulebase.name, rulebase.is_global) == ("pol-branch", "Branch Policy", False)
    assert list(rulebase.rules) == ["r1", "r2"]

    allow_web = rulebase.rules["r1"]
    assert allow_web.rule_src_refs == "192.0.2.0/24|b-grp"
    assert allow_web.rule_dst_refs == "geo-de"
    assert branch_config.network_objects["geo-de"].obj_typ == "dynamic_net_obj"
    assert set(allow_web.rule_svc_refs.split("|")) == {"b-pgrp", "tcp/8443", "icmp/0", "application:HTTPS"}
    assert branch_config.service_objects["tcp/8443"].svc_port == 8443
    assert branch_config.service_objects["icmp/0"].ip_proto == 1
    assert allow_web.rule_src_zone == "inside"
    assert allow_web.rule_dst_zone == "dmz|outside"
    assert "inside" not in branch_config.zone_objects
    assert allow_web.rule_track == RuleTrack.LOG
    assert allow_web.rule_action == RuleAction.ACCEPT

    block_rest = rulebase.rules["r2"]
    assert block_rest.rule_action == RuleAction.REJECT
    assert block_rest.rule_disabled
    assert block_rest.rule_track == RuleTrack.NONE
    assert (block_rest.rule_src_refs, block_rest.rule_svc_refs) == ("any", "any")


def test_gateways_link_their_access_policy() -> None:
    branch_config = normalize_multi_domain().ManagerSet[1].configs[0]

    links = {
        gateway.Uid: [(link.to_rulebase_uid, link.is_global) for link in gateway.RulebaseLinks]
        for gateway in branch_config.gateways
    }
    assert links == {"dev-uuid-1": [("pol-branch", False)], "ftd-branch-2": [("pol-global", True)]}


def test_disabled_sub_managers_are_skipped_unless_forced() -> None:
    assert len(normalize_multi_domain(sub_import_disabled=True).ManagerSet) == 1
    assert len(normalize_multi_domain(sub_import_disabled=True, force=True).ManagerSet) == 2


def test_single_domain_management_keeps_inherited_objects() -> None:
    native_config = load_native_config()
    native_config.is_multi_domain = False
    management = make_management("branch", [BRANCH_DEVICES[0]], domain_uid="branch-uuid")

    manager_list = cifp_normalizer.normalize_config(native_config, management, False)

    config = manager_list.ManagerSet[0].configs[0]
    assert "g-host" in config.network_objects
    assert [rulebase.uid for rulebase in config.rulebases] == ["pol-branch"]
    assert not config.rulebases[0].is_global


def test_native_config_must_match_management_kind() -> None:
    with pytest.raises(FwoImporterError, match="super manager"):
        cifp_normalizer.normalize_config(load_native_config(), make_management("x", []), False)


def test_device_without_policy_gets_no_link() -> None:
    native_config = load_native_config()
    native_config.domains[1].devices[0].access_policy = None
    branch = make_management("branch-mgm", [BRANCH_DEVICES[0]], domain_name="Branch")
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])

    gateway = cifp_normalizer.normalize_config(native_config, fmc, False).ManagerSet[1].configs[0].gateways[0]

    assert gateway.RulebaseLinks == []


def test_missing_domain_config_fails() -> None:
    native_config = load_native_config()
    native_config.domains = native_config.domains[:1]
    branch = make_management("branch-mgm", [], domain_name="Global/Branch")
    native_config.domains[0].domain_name = "Global"
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])

    with pytest.raises(FwoImporterError, match="Branch"):
        cifp_normalizer.normalize_config(native_config, fmc, False)


DOMAINS = [
    FmcDomainRef("g", "Global"),
    FmcDomainRef("b", "Global/Branch"),
    FmcDomainRef("e1", "Global/EU/Shop"),
    FmcDomainRef("e2", "Global/US/Shop"),
]


@pytest.mark.parametrize(
    ("domain_name", "domain_uid", "expected"),
    [
        (None, None, "g"),
        ("Global/Branch", None, "b"),
        ("Branch", None, "b"),
        (None, "e2", "e2"),
        ("EU/Shop", None, "e1"),
    ],
)
def test_find_domain(domain_name: str | None, domain_uid: str | None, expected: str) -> None:
    management = make_management("m", [], domain_name=domain_name, domain_uid=domain_uid)

    assert find_domain(DOMAINS, management).uid == expected


@pytest.mark.parametrize(
    ("domain_name", "domain_uid", "message"),
    [("Shop", None, "ambiguous"), ("Nowhere", None, "not found"), (None, "x", "not found")],
)
def test_find_domain_failures(domain_name: str | None, domain_uid: str | None, message: str) -> None:
    with pytest.raises(FwoImporterError, match=message):
        find_domain(DOMAINS, make_management("m", [], domain_name=domain_name, domain_uid=domain_uid))


def test_match_fmc_device() -> None:
    fmc_devices = [FmcDevice(id="id-1", name="ftd-1"), FmcDevice(id="id-2", name="ftd-2")]

    assert match_fmc_device({"uid": "id-2", "name": "other"}, fmc_devices).id == "id-2"
    assert match_fmc_device({"uid": "", "name": "ftd-1"}, fmc_devices).id == "id-1"
    with pytest.raises(FwoImporterError, match="not found"):
        match_fmc_device({"name": "ftd-9"}, fmc_devices)


def test_duplicate_rule_ids_fail() -> None:
    rule = FmcAccessRule(id="r", name="r", action="ALLOW")

    with pytest.raises(FwoImporterError, match="duplicate"):
        normalize_policy_rules(FmcAccessPolicy(id="p", name="p", rules=[rule, rule]), FmcObjectStore())


@pytest.mark.parametrize(("protocol", "expected"), [("TCP", 6), ("udp", 17), ("47", 47), ("", None), ("FOO", None)])
def test_get_protocol_number(protocol: str, expected: int | None) -> None:
    assert get_protocol_number(protocol) == expected


def test_port_objects_without_port_or_known_protocol() -> None:
    all_tcp = normalize_port_object(FmcPortObject(id="t", name="tcp-all", type="ProtocolPortObject", protocol="TCP"))
    gre = normalize_port_object(FmcPortObject(id="g", name="gre", type="ProtocolPortObject", protocol="GRE"))
    icmp6 = normalize_port_object(FmcPortObject(id="i", name="icmp6", type="ICMPV6Object"))

    assert (all_tcp.svc_port, all_tcp.svc_port_end) == (0, 65535)
    assert gre.ip_proto is None
    assert (icmp6.ip_proto, icmp6.svc_port) == (58, None)


def test_unknown_port_reference_and_invalid_literal() -> None:
    store = FmcObjectStore()

    uid, name = store.resolve_service_ref(FmcRef(id="p9", name="custom", type="ProtocolPortObject"))
    nw_uid, _ = store.resolve_network_literal(FmcNetworkLiteral(type="Host", value="not-an-ip"))

    assert (uid, name) == ("p9", "custom")
    assert store.service_objects["p9"].ip_proto is None
    assert store.network_objects[nw_uid].obj_typ == "dynamic_net_obj"


def test_global_policies_stay_in_the_super_manager_while_their_sub_manager_is_paused() -> None:
    native_config = load_native_config()
    global_policy = native_config.domains[1].access_policies[1]
    native_config.domains[0].access_policies = [global_policy]

    super_manager = normalize_multi_domain(sub_import_disabled=True).ManagerSet[0]
    assert super_manager.configs[0].rulebases == []

    branch = make_management("branch-mgm", BRANCH_DEVICES, domain_name="Branch", import_disabled=True)
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])
    [super_manager] = cifp_normalizer.normalize_config(native_config, fmc, False).ManagerSet

    [rulebase] = super_manager.configs[0].rulebases
    assert (rulebase.uid, rulebase.is_global) == ("pol-global", True)


@pytest.mark.parametrize(
    ("sub_manager_domains", "message"),
    [([None], "maps to the Global domain"), (["Branch", "Global/Branch"], "both map to FMC domain")],
)
def test_sub_managers_need_their_own_domain(sub_manager_domains: list[str | None], message: str) -> None:
    sub_managers: list[Management] = [
        make_management(f"sub-{index}", [], domain_name=domain_name)
        for index, domain_name in enumerate(sub_manager_domains)
    ]
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=sub_managers)

    with pytest.raises(FwoImporterError, match=message):
        cifp_normalizer.normalize_config(load_native_config(), fmc, False)


def test_rule_criteria_beyond_networks_and_ports() -> None:
    rule = FmcAccessRule.model_validate(
        {
            "id": "r",
            "name": "r",
            "action": "ALLOW",
            "description": "web",
            "destinationDynamicObjects": {
                "objects": [{"id": "dyn-1", "name": "cloud-servers", "type": "DynamicObject"}]
            },
            "applications": {
                "applicationFilters": [{"id": "f1", "name": "risky", "type": "ApplicationFilter"}],
                "inlineApplicationFilters": [{"risks": [{"id": "VERY_HIGH"}]}],
            },
            "users": {"objects": [{"name": "alice", "type": "RealmUser"}]},
            "urls": {"urlCategoriesWithReputation": [{"category": {"name": "Gambling"}}]},
            "sourcePorts": {"literals": [{"type": "PortLiteral", "protocol": "6", "port": "1024"}]},
        }
    )
    store = FmcObjectStore()

    [normalized_rule] = normalize_policy_rules(FmcAccessPolicy(id="p", name="p", rules=[rule]), store).values()

    assert normalized_rule.rule_dst_refs == "dyn-1"
    assert store.network_objects["dyn-1"].obj_typ == "dynamic_net_obj"
    assert normalized_rule.rule_svc_refs == "application-filter:risky"
    assert normalized_rule.rule_comment == (
        "web; criteria not imported: source ports, users, URLs, inline application filters"
    )


def test_port_literal_without_protocol_gets_a_readable_name() -> None:
    store = FmcObjectStore()

    uid, name = resolve_port_literal(FmcPortLiteral(type="PortLiteral", port="8080"), store)

    assert (uid, name) == ("any/8080", "any/8080")


def test_application_and_filter_of_the_same_name_stay_apart() -> None:
    rule = FmcAccessRule.model_validate(
        {
            "id": "r",
            "name": "r",
            "action": "ALLOW",
            "applications": {
                "applications": [{"id": "1", "name": "SSH", "type": "Application"}],
                "applicationFilters": [{"id": "2", "name": "SSH", "type": "ApplicationFilter"}],
            },
        }
    )

    [normalized_rule] = normalize_policy_rules(
        FmcAccessPolicy(id="p", name="p", rules=[rule]), FmcObjectStore()
    ).values()

    assert normalized_rule.rule_svc_refs == "application-filter:SSH|application:SSH"


def test_empty_criteria_are_not_named_in_the_comment() -> None:
    rule = FmcAccessRule.model_validate(
        {
            "id": "r",
            "name": "r",
            "action": "ALLOW",
            "users": {"objects": []},
            "urls": {"objects": [], "literals": [], "urlCategoriesWithReputation": []},
            "vlanTags": {},
            "applications": {"inlineApplicationFilters": [{}]},
        }
    )

    [normalized_rule] = normalize_policy_rules(
        FmcAccessPolicy(id="p", name="p", rules=[rule]), FmcObjectStore()
    ).values()

    assert normalized_rule.rule_comment is None


def test_sub_domain_device_links_a_global_policy_read_for_the_super_manager() -> None:
    native_config = load_native_config()
    global_policy = native_config.domains[1].access_policies.pop(1)
    native_config.domains[0].access_policies = [global_policy]
    branch = make_management("branch-mgm", BRANCH_DEVICES, domain_name="Branch")
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])

    super_manager, sub_manager = cifp_normalizer.normalize_config(native_config, fmc, False).ManagerSet

    assert [rulebase.uid for rulebase in super_manager.configs[0].rulebases] == ["pol-global"]
    links = {gateway.Uid: gateway.RulebaseLinks[0].to_rulebase_uid for gateway in sub_manager.configs[0].gateways}
    assert links == {"dev-uuid-1": "pol-branch", "ftd-branch-2": "pol-global"}
    assert sub_manager.configs[0].gateways[1].RulebaseLinks[0].is_global


def test_fmc_super_manager_with_gateways_of_its_own_fails() -> None:
    fmc = make_management("fmc-mgm", [{"name": "ftd", "uid": "ftd"}], is_super_manager=True)

    with pytest.raises(FwoImporterError, match="Cisco Firepower Domain"):
        cifp_normalizer.normalize_config(load_native_config(), fmc, False)


def test_null_values_of_the_fmc_keep_the_defaults() -> None:
    rule = FmcAccessRule.model_validate(
        {
            "id": "r",
            "name": "r",
            "action": "ALLOW",
            "timeRangeObjects": None,
            "sourceNetworks": {"objects": [None, {"id": "h1", "name": "web", "type": "Host"}], "literals": None},
            "destinationNetworks": None,
            "users": None,
        }
    )

    assert rule.time_range_objects == []
    assert rule.source_networks is not None
    assert [ref.id for ref in rule.source_networks.objects] == ["h1"]
    assert rule.source_networks.literals == []
    assert rule.destination_networks is None
    assert rule.users is None


@pytest.mark.parametrize(("users", "is_set"), [(["u1"], True), ([], False), ("group", True)])
def test_criteria_in_other_shapes_are_kept(users: object, is_set: bool) -> None:
    rule = FmcAccessRule.model_validate({"id": "r", "name": "r", "action": "ALLOW", "users": users})

    assert rule.users is not None
    assert rule.users.has_entries() is is_set


def test_multi_domain_normalization_requires_unique_manager_uids() -> None:
    branch = make_management("fmc-mgm", BRANCH_DEVICES, domain_name="Global/Branch")
    fmc = make_management("fmc-mgm", [], is_super_manager=True, sub_managers=[branch])

    with pytest.raises(FwoImporterError, match="share the uid 'fmc-mgm'"):
        cifp_normalizer.normalize_config(load_native_config(), fmc, False)


def test_a_changed_fqdn_target_changes_the_object() -> None:
    def fqdn_object(value: str) -> FmcNetworkObject:
        return FmcNetworkObject.model_validate(
            {"id": "f", "name": "updates", "type": "FQDN", "value": value, "description": "patches"}
        )

    first = normalize_network_object(fqdn_object("a.example.com"))

    assert first.obj_comment == "patches; fqdn: a.example.com"
    assert first != normalize_network_object(fqdn_object("b.example.com"))
