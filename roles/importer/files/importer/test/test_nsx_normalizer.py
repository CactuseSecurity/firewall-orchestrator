import json
from pathlib import Path

import pytest
from fw_modules.nsx4ff import nsx_normalizer
from fw_modules.nsx4ff.nsx_models import NsxNativeConfig, NsxRule, NsxSecurityPolicy, NsxServiceEntry
from fw_modules.nsx4ff.nsx_objects import NsxObjectStore, name_from_path
from fw_modules.nsx4ff.nsx_rule import normalize_policy_rules
from fw_modules.nsx4ff.nsx_service import get_entry_components
from fwo_exceptions import FwoImporterError
from models.fwconfig_normalized import FwConfigNormalized
from models.rule import RuleAction, RuleTrack

NATIVE_CONFIG_FILE = Path(__file__).parent / "data" / "nsx_native_config.json"
GROUPS = "/infra/domains/default/groups/"
POLICIES = "/infra/domains/default/security-policies/"


def load_native_config() -> NsxNativeConfig:
    return NsxNativeConfig.model_validate(json.loads(NATIVE_CONFIG_FILE.read_text()))


@pytest.fixture
def normalized() -> FwConfigNormalized:
    devices = [{"name": "dfw", "uid": "dfw-uid"}]
    return nsx_normalizer.normalize_config(load_native_config(), devices, "nsx-mgm")


def test_static_group_members(normalized: FwConfigNormalized) -> None:
    web_servers = normalized.network_objects[GROUPS + "web-servers"]

    assert web_servers.obj_typ == "group"
    assert web_servers.obj_name == "Web Servers"
    assert web_servers.obj_comment == "static web servers"
    assert web_servers.obj_member_names == "10.1.1.10|10.1.2.0/24|10.1.3.1-10.1.3.20|DB Servers"
    assert normalized.network_objects["10.1.2.0/24"].obj_typ == "network"
    assert normalized.network_objects["10.1.3.1-10.1.3.20"].obj_typ == "ip_range"


def test_runtime_groups(normalized: FwConfigNormalized) -> None:
    assert normalized.network_objects[GROUPS + "db-servers"].obj_typ == "dynamic_net_obj"
    mixed = normalized.network_objects[GROUPS + "mixed"]
    assert mixed.obj_typ == "group"
    assert str(mixed.obj_member_refs).split("|") == [
        "192.0.2.1",
        GROUPS + "mixed#dynamic",
        "/infra/segments/seg-1",
    ]
    assert normalized.network_objects[GROUPS + "mixed#dynamic"].obj_typ == "dynamic_net_obj"
    assert normalized.network_objects["/infra/segments/seg-1"].obj_name == "seg-1"
    empty = normalized.network_objects[GROUPS + "empty"]
    assert (empty.obj_typ, empty.obj_member_refs) == ("group", None)


def test_services(normalized: FwConfigNormalized) -> None:
    services = normalized.service_objects

    https = services["/infra/services/HTTPS"]
    assert (https.svc_typ, https.ip_proto, https.svc_port, https.svc_port_end) == ("simple", 6, 443, 443)

    web = services["/infra/services/web"]
    assert web.svc_typ == "group"
    assert web.svc_comment == "web ports"
    assert set(str(web.svc_member_refs).split("|")) == {
        "/infra/services/HTTPS",
        "/infra/services/web/tcp-web/80",
        "/infra/services/web/tcp-web/8000-8100",
        "/infra/services/web/ping",
    }
    assert services["/infra/services/web/ping"].ip_proto == 1
    assert services["/infra/services/web/tcp-web/8000-8100"].svc_port_end == 8100

    assert services["/infra/services/misc/gre"].ip_proto == 47
    assert services["/infra/services/misc/igmp"].ip_proto == 2
    assert (services["/infra/services/misc/ftp"].ip_proto, services["/infra/services/misc/ftp"].svc_port) == (6, 21)
    assert services["/infra/services/misc/arp"].ip_proto is None
    udp_all = services["/infra/services/misc/udp-all"]
    assert (udp_all.ip_proto, udp_all.svc_port, udp_all.svc_port_end) == (17, 0, 65535)


def test_rulebases_follow_category_and_sequence(normalized: FwConfigNormalized) -> None:
    assert [rulebase.uid for rulebase in normalized.rulebases] == [
        POLICIES + "env-policy",
        POLICIES + "app-policy",
        POLICIES + "custom",
    ]
    app_rules = list(normalized.rulebases[1].rules)
    assert app_rules == ["uid-allow-web", "uid-deny-db", POLICIES + "app-policy/rules/inline"]


def test_rules(normalized: FwConfigNormalized) -> None:
    rules = normalized.rulebases[1].rules

    allow_web = rules["uid-allow-web"]
    assert allow_web.rule_name == "allow web"
    assert allow_web.rule_src_refs == "10.9.9.0/24|" + GROUPS + "mixed"
    assert allow_web.rule_src_neg
    assert allow_web.rule_dst == "Web Servers"
    assert allow_web.rule_svc_refs == "/infra/services/HTTPS|/infra/services/web"
    assert allow_web.rule_action == RuleAction.ACCEPT
    assert allow_web.rule_track == RuleTrack.NONE
    assert allow_web.rule_comment == "web access"

    deny_db = rules["uid-deny-db"]
    assert (deny_db.rule_src_refs, deny_db.rule_svc_refs) == ("ANY", "ANY")
    assert deny_db.rule_action == RuleAction.DROP
    assert deny_db.rule_track == RuleTrack.LOG

    inline = rules[POLICIES + "app-policy/rules/inline"]
    inline_uid = POLICIES + "app-policy/rules/inline/service-entries"
    assert inline.rule_svc_refs == inline_uid
    assert normalized.service_objects[inline_uid].svc_port == 9000
    assert inline.rule_action == RuleAction.REJECT
    assert inline.rule_disabled

    jump = normalized.rulebases[0].rules["uid-jump"]
    assert jump.rule_action == RuleAction.INNERLAYER
    assert normalized.service_objects["/infra/services/unknown"].svc_name == "unknown"


def test_gateway_links_all_policies_in_order(normalized: FwConfigNormalized) -> None:
    gateway = normalized.gateways[0]

    assert (gateway.Uid, gateway.Name) == ("dfw-uid", "dfw")
    assert [link.to_rulebase_uid for link in gateway.RulebaseLinks] == [
        rulebase.uid for rulebase in normalized.rulebases
    ]
    assert gateway.RulebaseLinks[0].is_initial
    assert gateway.RulebaseLinks[1].from_rulebase_uid == POLICIES + "env-policy"


def test_all_refs_resolve(normalized: FwConfigNormalized) -> None:
    for rulebase in normalized.rulebases:
        for rule in rulebase.rules.values():
            for ref in rule.rule_src_refs.split("|") + rule.rule_dst_refs.split("|"):
                assert ref in normalized.network_objects
            for ref in rule.rule_svc_refs.split("|"):
                assert ref in normalized.service_objects
    for svc in normalized.service_objects.values():
        for ref in str(svc.svc_member_refs).split("|") if svc.svc_member_refs else []:
            assert ref in normalized.service_objects


def test_without_devices_there_are_no_gateways() -> None:
    assert nsx_normalizer.normalize_config(load_native_config(), [], "nsx-mgm").gateways == []


def test_device_without_uid_or_name_fails() -> None:
    with pytest.raises(FwoImporterError):
        nsx_normalizer.normalize_config(load_native_config(), [{"id": 7}], "nsx-mgm")


def test_duplicate_rule_uid_fails() -> None:
    rule = NsxRule.model_validate(
        {"id": "r", "path": "/p/r", "display_name": "r", "unique_id": "same", "action": "ALLOW"}
    )
    policy = NsxSecurityPolicy(id="p", path="/p", display_name="p", rules=[rule, rule])

    with pytest.raises(FwoImporterError, match="duplicate"):
        normalize_policy_rules(policy, NsxObjectStore())


def test_name_from_path() -> None:
    assert name_from_path("/infra/segments/seg-1/") == "seg-1"
    assert name_from_path("plain") == "plain"


def test_group_member_refs_resolve(normalized: FwConfigNormalized) -> None:
    for nw_obj in normalized.network_objects.values():
        for ref in str(nw_obj.obj_member_refs).split("|") if nw_obj.obj_member_refs else []:
            assert ref in normalized.network_objects


def test_source_ports_are_noted_in_the_service_comment(normalized: FwConfigNormalized) -> None:
    tcp_80 = normalized.service_objects["/infra/services/web/tcp-web/80"]

    assert tcp_80.svc_comment == "source ports (not imported): 1024-65535"
    assert normalized.service_objects["/infra/services/web/ping"].svc_comment is None


def test_netbios_alg_entries_keep_protocol_and_port() -> None:

    entry = NsxServiceEntry.model_validate(
        {"id": "nbns", "resource_type": "ALGTypeServiceEntry", "alg": "NBNS_BROADCAST", "destination_ports": ["137"]}
    )

    [component] = get_entry_components(entry)
    assert (component.ip_proto, component.ports) == (17, (137, 137))


def test_any_is_case_insensitive_and_literals_are_stripped() -> None:
    store = NsxObjectStore()

    assert store.resolve_network("any") == ("ANY", "ANY")
    assert store.resolve_service("Any") == ("ANY", "ANY")
    assert store.resolve_network(" 10.7.7.7 ") == ("10.7.7.7", "10.7.7.7")
    rule = NsxRule.model_validate(
        {"id": "r", "path": "/p/r", "display_name": "r", "source_groups": ["any"], "action": "ALLOW"}
    )
    policy = NsxSecurityPolicy(id="p", path="/p", display_name="p", rules=[rule])
    [normalized_rule] = normalize_policy_rules(policy, store).values()
    assert normalized_rule.rule_src_refs == "ANY"


def test_rule_comment_prefers_description() -> None:
    rule = NsxRule.model_validate(
        {
            "id": "r",
            "path": "/p/r",
            "display_name": "r",
            "action": "ALLOW",
            "description": "purpose",
            "notes": "changed by bob",
        }
    )
    policy = NsxSecurityPolicy(id="p", path="/p", display_name="p", rules=[rule])

    [normalized_rule] = normalize_policy_rules(policy, NsxObjectStore()).values()

    assert normalized_rule.rule_comment == "purpose"


def make_rule(**fields: object) -> NsxRule:
    return NsxRule.model_validate({"id": "r", "path": "/p/r", "display_name": "r", "action": "ALLOW", **fields})


def test_explicit_null_service_entries_mean_none() -> None:
    rule = make_rule(service_entries=None, services=["ANY"])

    assert rule.service_entries == []


def test_malformed_service_entries_are_still_rejected() -> None:
    with pytest.raises(ValueError, match="service_entries"):
        make_rule(service_entries=[{"display_name": "no id or type"}])


def test_port_components_of_entries_with_similar_ids_do_not_collide() -> None:
    store = NsxObjectStore()
    web = NsxServiceEntry(
        id="web", resource_type="L4PortSetServiceEntry", l4_protocol="TCP", destination_ports=["80", "443"]
    )
    web_80 = NsxServiceEntry(
        id="web_80", resource_type="L4PortSetServiceEntry", l4_protocol="UDP", destination_ports=["53"]
    )
    rule = make_rule(service_entries=[web.model_dump(), web_80.model_dump()])

    normalize_policy_rules(NsxSecurityPolicy(id="p", path="/p", display_name="p", rules=[rule]), store)

    members = {
        uid: (svc.ip_proto, svc.svc_port) for uid, svc in store.service_objects.items() if uid != "/p/r/service-entries"
    }
    assert members == {
        "/p/r/service-entries/web/80": (6, 80),
        "/p/r/service-entries/web/443": (6, 443),
        "/p/r/service-entries/web_80": (17, 53),
    }


@pytest.mark.parametrize(
    ("criteria", "note"),
    [
        ({}, None),
        ({"profiles": ["ANY"], "ip_protocol": "IPV4_IPV6"}, None),
        (
            {"profiles": ["/infra/context-profiles/SSL"]},
            "criteria not imported: context profiles /infra/context-profiles/SSL",
        ),
        ({"ip_protocol": "IPV4"}, "criteria not imported: IP family IPV4 only"),
        ({"ip_protocol": "IPV6"}, "criteria not imported: IP family IPV6 only"),
    ],
)
def test_profiles_and_ip_family_are_named_in_the_rule_comment(criteria: dict[str, object], note: str | None) -> None:
    rules = normalize_policy_rules(
        NsxSecurityPolicy(id="p", path="/p", display_name="p", rules=[make_rule(**criteria)]), NsxObjectStore()
    )

    assert rules["/p/r"].rule_comment == note


def test_the_criteria_note_follows_the_description() -> None:
    rules = normalize_policy_rules(
        NsxSecurityPolicy(
            id="p", path="/p", display_name="p", rules=[make_rule(description="web", ip_protocol="IPV6")]
        ),
        NsxObjectStore(),
    )

    assert rules["/p/r"].rule_comment == "web; criteria not imported: IP family IPV6 only"
