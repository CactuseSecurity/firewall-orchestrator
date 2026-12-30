from __future__ import annotations

from typing import TYPE_CHECKING, Any

import pytest
from fw_modules.f5bigip15ff import f5_normalizer
from fw_modules.f5bigip15ff.f5_getter import by_path
from fw_modules.f5bigip15ff.f5_models import F5NativeConfig, F5TypedObject
from fw_modules.f5bigip15ff.f5_normalizer import build_config_items, find_owner
from fw_modules.f5bigip15ff.f5_sections import entry_path, find_named_objects, path_list, split_code

if TYPE_CHECKING:
    from models.generic_config import GenericConfigItem
    from pytest_mock import MockerFixture

HTTP_LINK = "https://localhost/mgmt/tm/ltm/profile/http/~Common~http?ver=15.1.10"


def _object(name: str, folder: str = "/Common", **settings: Any) -> dict[str, Any]:
    return {"name": name, "fullPath": f"{folder}/{name}", **settings}


def _virtual(name: str = "vs", **settings: Any) -> dict[str, Any]:
    defaults: dict[str, Any] = {
        "enabled": True,
        "destination": "/Common/10.1.2.3:443",
        "mask": "255.255.255.255",
        "ipProtocol": "tcp",
        "source": "0.0.0.0/0",
        "vlansDisabled": True,
    }
    return _object(name, **{**defaults, **settings})


def _member(name: str, address: str, **settings: Any) -> dict[str, Any]:
    return _object(name, **{"address": address, "session": "user-enabled", **settings})


def _pool(name: str, *members: dict[str, Any], **settings: Any) -> dict[str, Any]:
    return _object(name, membersReference={"items": list(members)}, **settings)


def _build_one(native: F5NativeConfig) -> GenericConfigItem:
    items = build_config_items(native)
    assert len(items) == 1
    return items[0]


class TestOwner:
    @pytest.mark.parametrize(
        ("metadata", "description", "expected"),
        [
            ([{"name": "owner", "value": "123", "persist": "true"}], None, "123"),
            ([{"name": "Owner", "value": " 123 "}], None, "123"),
            (None, "Web shop\nowner: 234", "234"),
            ([{"name": "owner", "value": "123"}], "owner: 234", "123"),
            ([{"name": "owner"}], "owner: 234", "234"),
            ([{"name": "team", "value": "1"}], "no tag", None),
            (None, None, None),
        ],
    )
    def test_metadata_wins_over_the_description(
        self, metadata: list[dict[str, Any]] | None, description: str | None, expected: str | None
    ) -> None:
        native = {"metadata": metadata, "description": description}

        assert find_owner({key: value for key, value in native.items() if value is not None}) == expected

    def test_owner_reaches_the_item(self) -> None:
        item = _build_one(F5NativeConfig(virtuals=[_virtual(metadata=[{"name": "owner", "value": "123"}])]))

        assert item.owner == "123"
        assert item.attributes["metadata"] == {"owner": "123"}


class TestVirtualMatch:
    @pytest.mark.parametrize(
        ("settings", "expected"),
        [
            ({}, "10.1.2.3:443 tcp"),
            ({"destination": "/Common/10.1.2.3%2:443"}, "10.1.2.3%2:443 tcp"),
            ({"destination": "/Common/10.1.0.0:0", "mask": "255.255.0.0", "ipProtocol": "any"}, "10.1.0.0/16:any any"),
            ({"destination": "/Common/2001:db8::.80", "mask": "ffff:ffff::"}, "[2001:db8::/32]:80 tcp"),
            ({"source": "10.0.0.0/8"}, "10.1.2.3:443 tcp from 10.0.0.0/8"),
            ({"vlans": ["/Common/a", "/Common/b"], "vlansEnabled": True}, "10.1.2.3:443 tcp on /Common/a, /Common/b"),
            ({"vlansEnabled": True}, "10.1.2.3:443 tcp on no vlan"),
            ({"vlans": ["/Common/a"]}, "10.1.2.3:443 tcp except on /Common/a"),
            ({"destination": None, "ipProtocol": None}, ":any any"),
        ],
    )
    def test_destination_and_restrictions(self, settings: dict[str, Any], expected: str) -> None:
        assert _build_one(F5NativeConfig(virtuals=[_virtual(**settings)])).match == expected

    @pytest.mark.parametrize(
        ("criteria", "expected"),
        [
            (
                {"destinationAddressList": "/Common/a", "destinationPortList": "/Common/p"},
                "address list /Common/a port list /Common/p tcp",
            ),
            (
                {
                    "destinationAddressList": "/Common/a",
                    "destinationPortInline": "443",
                    "sourceAddressList": "/Common/s",
                },
                "address list /Common/a port 443 tcp from /Common/s",
            ),
            (
                {"destinationAddressInline": "192.0.2.0/24", "destinationPortList": "/Common/p"},
                "192.0.2.0/24 port list /Common/p tcp",
            ),
            (
                {
                    "destinationAddressInline": "192.0.2.1/255.255.255.255",
                    "destinationPortInline": "80",
                    "sourceAddressInline": "10.0.0.0/8",
                },
                "192.0.2.1:80 tcp from 10.0.0.0/8",
            ),
            ({}, "any:any tcp"),
        ],
    )
    def test_traffic_matching_criteria_replace_the_destination(self, criteria: dict[str, Any], expected: str) -> None:
        native = F5NativeConfig(
            virtuals=[_virtual(trafficMatchingCriteria="/Common/tmc")],
            traffic_matching_criteria={"/Common/tmc": _object("tmc", **criteria)},
            address_lists=by_path([_object("a"), _object("s")]),
            port_lists=by_path([_object("p")]),
        )

        assert _build_one(native).match == expected

    def test_nested_lists_are_part_of_the_item(self) -> None:
        nested = {"name": "inner", "partition": "Common"}
        native = F5NativeConfig(
            virtuals=[_virtual(trafficMatchingCriteria="/Common/tmc")],
            traffic_matching_criteria={"/Common/tmc": _object("tmc", destinationAddressList="/Common/outer")},
            address_lists=by_path([_object("outer", addressLists=[nested]), _object("inner", addressLists=[nested])]),
        )

        raw = _build_one(native).raw

        assert [entry["name"] for entry in raw["address_lists"]] == ["outer", "inner"]
        assert raw["traffic_matching_criteria"]["destinationAddressList"] == "/Common/outer"


class TestVirtualState:
    @pytest.mark.parametrize(
        ("settings", "address_enabled", "expected"),
        [
            ({}, "yes", True),
            ({"enabled": None, "disabled": True}, "yes", False),
            ({}, "no", False),
        ],
    )
    def test_enabled_needs_the_virtual_server_and_its_address(
        self, settings: dict[str, Any], address_enabled: str, expected: bool
    ) -> None:
        virtual = {key: value for key, value in _virtual(**settings).items() if value is not None}
        address = _object("10.1.2.3", address="10.1.2.3", enabled=address_enabled)

        item = _build_one(F5NativeConfig(virtuals=[virtual], virtual_addresses=by_path([address])))

        assert item.enabled is expected
        assert item.raw["virtual_address"]["enabled"] == address_enabled

    def test_identity(self) -> None:
        virtual = {**_virtual(description="Text"), "fullPath": "/T/app.app/vs", "partition": "T"}

        item = _build_one(F5NativeConfig(virtuals=[virtual]))

        assert (item.uid, item.name, item.scope, item.description) == (
            "virtual:/T/app.app/vs",
            "vs",
            "T/app.app",
            "Text",
        )


class TestVirtualAction:
    @pytest.mark.parametrize(
        ("settings", "expected"),
        [
            ({"pool": "/Common/p", "rules": ["/Common/r"]}, "pool /Common/p"),
            ({"rules": ["/Common/r", "/Common/s"]}, "iRules /Common/r, /Common/s"),
            (
                {"rules": ["/Common/r"], "policiesReference": {"items": [_object("l")]}},
                "iRules /Common/r; policies /Common/l",
            ),
            ({"ipForward": True}, "forward (ip)"),
            ({"l2Forward": True}, "forward (layer 2)"),
            ({"reject": True}, "reject"),
            ({}, "none"),
        ],
    )
    def test_action(self, settings: dict[str, Any], expected: str) -> None:
        assert _build_one(F5NativeConfig(virtuals=[_virtual(**settings)])).action == expected

    @pytest.mark.parametrize(
        ("translation", "expected"),
        [
            ({"type": "automap"}, "automap"),
            ({"type": "snat", "pool": "/Common/sp"}, "/Common/sp"),
            ({"type": "none"}, "none"),
            (None, "none"),
        ],
    )
    def test_snat(self, translation: dict[str, Any] | None, expected: str) -> None:
        native = F5NativeConfig(
            virtuals=[_virtual(sourceAddressTranslation=translation)],
            snatpools=by_path([_object("sp", members=["/Common/192.0.2.1"])]),
        )

        item = _build_one(native)

        assert item.attributes["snat"] == expected
        assert ("snatpool" in item.raw) is (expected == "/Common/sp")


class TestPools:
    def test_members_with_state_node_and_monitors(self) -> None:
        pool = _pool(
            "p",
            _member("web2:80", "10.0.0.2", session="monitor-enabled", state="down", monitor="/Common/tcp"),
            _member("web1:80", "10.0.0.1", state="user-down"),
            _member("web3:80", "10.0.0.3", session="user-disabled"),
            _member("api.example:443", "any6", fqdn={"autopopulate": "enabled", "tmName": "api.example"}),
            _member("_auto_1:443", "192.0.2.9", ephemeral="true"),
            monitor="min 1 of { /Common/http }",
        )
        node = _object("web2", address="10.0.0.2", state="up", session="monitor-enabled", monitor="/Common/icmp")
        monitors = {
            path: F5TypedObject(object_type="x", settings={"name": path})
            for path in ("/Common/http", "/Common/tcp", "/Common/icmp")
        }

        item = _build_one(
            F5NativeConfig(
                virtuals=[_virtual(pool="/Common/p")],
                pools=by_path([pool]),
                nodes=by_path([node]),
                monitors=monitors,
            )
        )

        assert item.attributes["members"] == [
            "api.example:443",
            "10.0.0.1:80 (forced offline)",
            "10.0.0.2:80",
            "10.0.0.3:80 (disabled)",
        ]
        by_name = {member["name"]: member for member in item.raw["pool"]["members"]}
        assert "state" not in by_name["web2:80"]
        assert by_name["web2:80"]["session"] == "user-enabled"
        assert by_name["web2:80"]["node"] == {
            "address": "10.0.0.2",
            "session": "user-enabled",
            "monitor": "/Common/icmp",
        }
        assert by_name["web1:80"]["state"] == "user-down"
        assert [entry["name"] for entry in item.raw["pool"]["monitors"]] == [
            "/Common/http",
            "/Common/icmp",
            "/Common/tcp",
        ]

    def test_further_pools_of_policies_irules_and_clones(self) -> None:
        actions = {"items": [{"name": "0", "forward": True, "pool": "/Common/by_policy"}]}
        policy = _object(
            "l", status="published", rulesReference={"items": [{"name": "r", "actionsReference": actions}]}
        )
        pools = ("default", "by_policy", "by_irule", "clone", "last_hop", "unused")

        item = _build_one(
            F5NativeConfig(
                virtuals=[
                    _virtual(
                        pool="/Common/default",
                        rules=["/Common/r"],
                        policiesReference={"items": [_object("l")]},
                        clonePools=[{"name": "clone", "partition": "Common"}],
                        lastHopPool="/Common/last_hop",
                    )
                ],
                pools=by_path([_pool(name) for name in pools]),
                policies=by_path([policy]),
                irules=by_path([_object("r", apiAnonymous="pool by_irule\npool default")]),
            )
        )

        assert item.raw["pool"]["name"] == "default"
        assert [pool["name"] for pool in item.raw["further_pools"]] == ["by_irule", "by_policy", "clone", "last_hop"]


class TestPoliciesAndRules:
    def test_published_policy_with_rules_in_order(self) -> None:
        conditions = {"items": [{"name": "0", "httpHost": True, "datagroup": "/Common/hosts"}]}
        rules = [{"name": "second", "ordinal": 1}, {"name": "first", "ordinal": 0, "conditionsReference": conditions}]
        published = _object("l", status="published", strategy="/Common/first-match", rulesReference={"items": rules})
        native = F5NativeConfig(
            virtuals=[_virtual(policiesReference={"items": [_object("l")]})],
            policies=by_path([published]),
            data_groups=by_path([_object("hosts", records=[{"name": "a"}])]),
        )

        raw = _build_one(native).raw

        assert raw["policies"] == [
            {
                "name": "/Common/l",
                "strategy": "/Common/first-match",
                "rules": [
                    {
                        "name": "first",
                        "ordinal": 0,
                        "conditions": [{"name": "0", "httpHost": True, "datagroup": "/Common/hosts"}],
                    },
                    {"name": "second", "ordinal": 1},
                ],
            }
        ]
        assert raw["datagroups"][0]["records"] == [{"name": "a"}]

    @pytest.mark.parametrize("draft", [{"status": "draft"}, {"status": "published", "subPath": "Drafts"}])
    def test_drafts_are_not_used(self, draft: dict[str, Any]) -> None:
        native = F5NativeConfig(
            virtuals=[_virtual(policiesReference={"items": [_object("l")]})], policies=by_path([_object("l", **draft)])
        )

        assert "policies" not in _build_one(native).raw

    def test_code_is_split_into_lines(self) -> None:
        assert split_code('when X {\r\n  log "a\x0bb"\n\r}') == ["when X {", '  log "a\x0bb"', "", "}"]

    @pytest.mark.parametrize(
        ("code", "expected"),
        [
            ("class match $x equals hosts", ["/T/app/hosts"]),
            ("class match $x equals /Common/hosts", ["/Common/hosts"]),
            ("class match $x equals shared", ["/Common/shared"]),
            ("class match $x equals in_partition", ["/T/in_partition"]),
            ("class match $x equals my_hosts hosts2", []),
            ("matchclass $x equals $::shared", ["/Common/shared"]),
        ],
    )
    def test_objects_named_in_code(self, code: str, expected: list[str]) -> None:
        paths = ("/T/app/hosts", "/Common/hosts", "/Common/shared", "/T/in_partition")

        assert find_named_objects(code, "/T/app", dict.fromkeys(paths)) == expected


class TestProfiles:
    def test_profiles_and_persistence(self) -> None:
        root = F5TypedObject(object_type="http", settings={"name": "http", "a": 1})
        custom = F5TypedObject(
            object_type="http", settings={"name": "h", "a": 2, "defaultsFrom": "/Common/http", "description": "d"}
        )
        cookie = F5TypedObject(object_type="cookie", settings={"name": "cookie"})
        native = F5NativeConfig(
            virtuals=[
                _virtual(
                    profilesReference={
                        "items": [
                            _object("unknown", context="all"),
                            _object("h", context="clientside", nameReference={"link": HTTP_LINK}),
                        ]
                    },
                    persist=[{"name": "cookie", "partition": "Common"}],
                    fallbackPersistence="none",
                )
            ],
            profiles={"/Common/http": root, "/Common/h": custom},
            persistence={"/Common/cookie": cookie},
        )

        raw = _build_one(native).raw

        assert raw["profiles"] == [
            {
                "name": "/Common/h",
                "type": "http",
                "defaultsFrom": "/Common/http",
                "description": "d",
                "settings": {"a": 2},
                "context": "clientside",
            },
            {"name": "/Common/unknown", "context": "all"},
        ]
        assert raw["persistence"] == [{"name": "/Common/cookie", "type": "cookie", "settings": {}}]
        assert "profiles" not in raw["virtual"]


class TestOtherKinds:
    @pytest.mark.parametrize(
        ("allow_service", "expected"),
        [
            (None, "allow none"),
            ("all", "allow all"),
            ("none", "allow none"),
            (["default"], "allow default"),
            (["tcp:80", "udp:53"], "allow tcp:80, udp:53"),
        ],
    )
    def test_self_ip(self, allow_service: Any, expected: str) -> None:
        self_ip = _object("s", address="10.0.0.1%1/24", vlan="/Common/v")
        if allow_service is not None:
            self_ip["allowService"] = allow_service

        item = _build_one(F5NativeConfig(self_ips=[self_ip]))

        assert (item.uid, item.match, item.action) == ("self-ip:/Common/s", "10.0.0.1%1/24 on /Common/v", expected)
        assert item.attributes == {"kind": "self-ip"}
        assert item.raw["self-ip"]["address"] == "10.0.0.1%1/24"

    @pytest.mark.parametrize(
        ("settings", "expected"),
        [
            ({"gw": "192.0.2.1"}, "gateway 192.0.2.1"),
            ({"pool": "/Common/p"}, "pool /Common/p"),
            ({"tmInterface": "/Common/v"}, "interface /Common/v"),
            ({"blackhole": True}, "blackhole"),
            ({}, "none"),
        ],
    )
    def test_route(self, settings: dict[str, Any], expected: str) -> None:
        native = F5NativeConfig(
            routes=[_object("r", network="default", **settings)],
            pools=by_path([_pool("p", _member("a:0", "10.0.0.1"))]),
        )

        item = _build_one(native)

        assert (item.uid, item.match, item.action) == ("route:/Common/r", "default", expected)
        assert item.attributes.get("members") == (["10.0.0.1:any"] if "pool" in settings else None)

    @pytest.mark.parametrize(
        ("settings", "match", "translation"),
        [
            (
                {"automap": True, "origins": [{"name": "10.0.0.0/8"}, {"name": "10.9.0.0/16"}]},
                "10.0.0.0/8, 10.9.0.0/16",
                "automap",
            ),
            ({"snatpool": "/Common/sp", "origins": ["any"]}, "any", "/Common/sp"),
            (
                {"translation": "/Common/192.0.2.1", "vlans": ["/Common/v"], "vlansEnabled": True},
                "any on /Common/v",
                "/Common/192.0.2.1",
            ),
        ],
    )
    def test_snat(self, settings: dict[str, Any], match: str, translation: str) -> None:
        native = F5NativeConfig(snats=[_object("s", **settings)], snatpools=by_path([_object("sp")]))

        item = _build_one(native)

        assert (item.uid, item.match, item.action) == ("snat:/Common/s", match, f"translate to {translation}")
        assert item.attributes == {"kind": "snat", "snat": translation}

    def test_nat(self) -> None:
        nat = _object("n", originatingAddress="10.0.0.9", translationAddress="192.0.2.9", disabled=True)

        item = _build_one(F5NativeConfig(nats=[nat]))

        assert (item.match, item.action, item.enabled) == ("10.0.0.9", "translate to 192.0.2.9", False)


class TestWholeConfiguration:
    def test_order_is_kind_then_path(self) -> None:
        native = F5NativeConfig(
            virtuals=[_virtual("b"), _virtual("a")],
            self_ips=[_object("s")],
            routes=[_object("r")],
            snats=[_object("t")],
            nats=[_object("n")],
        )

        assert [item.uid for item in build_config_items(native)] == [
            "virtual:/Common/a",
            "virtual:/Common/b",
            "self-ip:/Common/s",
            "route:/Common/r",
            "snat:/Common/t",
            "nat:/Common/n",
        ]

    def test_missing_used_objects_are_logged_once(self, mocker: MockerFixture) -> None:
        warning = mocker.patch.object(f5_normalizer.FWOLogger, "warning")
        virtuals = [_virtual(name, pool="/Common/gone", rules=["/Common/r"]) for name in ("a", "b")]

        items = build_config_items(F5NativeConfig(virtuals=virtuals))

        assert "pool" not in items[0].raw
        warning.assert_called_once()
        assert "2 used objects" in warning.call_args.args[0]
        assert "iRule /Common/r, pool /Common/gone" in warning.call_args.args[0]

    def test_change_of_a_shared_object_changes_every_item_using_it(self) -> None:
        def build(code: str) -> dict[str, dict[str, Any]]:
            native = F5NativeConfig(
                virtuals=[_virtual("a", rules=["/Common/r"]), _virtual("b", rules=["/Common/r"]), _virtual("c")],
                irules=by_path([_object("r", apiAnonymous=code)]),
            )
            return {item.uid: item.to_config_line() for item in build_config_items(native)}

        before, after = build("when A {}"), build("when B {}")

        assert [uid for uid in before if before[uid] != after[uid]] == ["virtual:/Common/a", "virtual:/Common/b"]


def test_entry_path_and_path_list() -> None:
    assert entry_path({"name": "x", "partition": "T", "subPath": "app"}) == "/T/app/x"
    assert path_list([{"name": "a"}, "b"]) == ["a", "b"]
    assert path_list("a") == []
