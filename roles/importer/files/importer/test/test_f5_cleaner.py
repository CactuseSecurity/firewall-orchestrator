from __future__ import annotations

from typing import Any, ClassVar

import pytest
from fw_modules.f5bigip15ff.f5_cleaner import MAX_DEPTH, clean_object, find_root, get_changed_settings, redact_text
from fw_modules.f5bigip15ff.f5_models import F5TypedObject
from fwo_exceptions import FwoGenericConfigError

HIDDEN = "***"


def _profile(settings: dict[str, Any], parent: str | None = None) -> F5TypedObject:
    return F5TypedObject(object_type="http", settings={**settings, **({"defaultsFrom": parent} if parent else {})})


class TestVolatileValues:
    def test_removed_on_every_level(self) -> None:
        volatile = {
            "kind": "tm:ltm:pool:poolstate",
            "generation": 7,
            "selfLink": "https://localhost/x",
            "creationTime": "2026-01-01T00:00:00Z",
            "lastModifiedTime": "2026-01-01T00:00:00Z",
            "vsIndex": 3,
            "apiRawValues": {"x": "y"},
        }

        cleaned = clean_object(
            {"name": "p", **volatile, "nested": {"a": 1, **volatile}, "list": [{"b": 2, **volatile}]}
        )

        assert cleaned == {"name": "p", "nested": {"a": 1}, "list": [{"b": 2}]}

    def test_links_are_dropped_and_subcollections_kept_under_their_plain_name(self) -> None:
        cleaned = clean_object(
            {
                "pool": "/Common/p",
                "poolReference": {"link": "https://localhost/p"},
                "rules": ["/Common/r"],
                "rulesReference": [{"link": "https://localhost/r"}],
                "membersReference": {"link": "x", "isSubcollection": True, "items": [{"name": "m", "generation": 1}]},
                "emptyReference": {"link": "x", "isSubcollection": True},
            }
        )

        assert cleaned == {"pool": "/Common/p", "rules": ["/Common/r"], "members": [{"name": "m"}]}

    def test_input_is_not_changed(self) -> None:
        native = {"name": "p", "generation": 1, "password": "x"}

        clean_object(native)

        assert native == {"name": "p", "generation": 1, "password": "x"}

    def test_too_deep_nesting_is_rejected(self) -> None:
        nested: dict[str, Any] = {}
        for _ in range(MAX_DEPTH + 2):
            nested = {"a": nested}

        with pytest.raises(FwoGenericConfigError, match="nested deeper"):
            clean_object(nested)


class TestSecrets:
    @pytest.mark.parametrize(
        "key",
        ["password", "passphrase", "secret", "psk", "encryptCookieSecret", "proxyCaPassphrase", "community", "apiKey"],
    )
    def test_hidden_by_key(self, key: str) -> None:
        assert clean_object({key: "value"}) == {key: HIDDEN}
        assert clean_object({"list": [{key: "value"}]}) == {"list": [{key: HIDDEN}]}
        assert clean_object({key: ["value"]}) == {key: [HIDDEN]}
        assert clean_object({key: {"x": "value"}}) == {key: HIDDEN}

    @pytest.mark.parametrize("value", ["", "none", True, 5, None])
    def test_missing_secrets_and_switches_stay_visible(self, value: Any) -> None:
        assert clean_object({"password": value}) == {"password": value}

    def test_encrypted_values_are_hidden_whatever_their_key(self) -> None:
        assert clean_object({"anything": "$M$7T$abc=="}) == {"anything": HIDDEN}

    def test_paths_of_keys_and_certificates_are_no_secrets(self) -> None:
        native = {"cert": "/Common/shop.crt", "key": "/Common/shop.key", "chain": "none"}

        assert clean_object(native) == native

    @pytest.mark.parametrize(
        ("text", "expected"),
        [
            (
                r"GET / HTTP/1.1\r\nAuthorization: Basic abc=\r\nHost: x",
                rf"GET / HTTP/1.1\r\nAuthorization: {HIDDEN}\r\nHost: x",
            ),
            ("GET /\r\nX-Api-Key: abc def\r\nHost: x", f"GET /\r\nX-Api-Key: {HIDDEN}\r\nHost: x"),
            (r"GET /\r\nCookie: a=b; c=d\r\n", rf"GET /\r\nCookie: {HIDDEN}\r\n"),
            (r"GET /check?token=abc&host=x HTTP/1.1", rf"GET /check?token={HIDDEN}&host=x HTTP/1.1"),
            (r"POST /\r\n\r\nuser=a&password=b", rf"POST /\r\n\r\nuser=a&password={HIDDEN}"),
            (r"GET /health\r\n", r"GET /health\r\n"),
        ],
    )
    def test_credentials_in_health_check_requests_are_hidden(self, text: str, expected: str) -> None:
        assert clean_object({"send": text}) == {"send": expected}

    def test_named_values_are_hidden_by_their_name(self) -> None:
        native = {
            "metadata": [{"name": "api_token", "value": "a"}, {"name": "owner", "value": "123"}],
            "records": [{"name": "db_password", "data": "b"}, {"name": "host", "data": "c"}],
            "actions": [{"tmName": "Authorization", "value": "d"}, {"tmName": "Secret-Mode", "value": ""}],
        }

        cleaned = clean_object(native)

        assert [entry["value"] for entry in cleaned["metadata"]] == [HIDDEN, "123"]
        assert [entry["data"] for entry in cleaned["records"]] == [HIDDEN, "c"]
        assert [entry["value"] for entry in cleaned["actions"]] == [HIDDEN, ""]

    @pytest.mark.parametrize("key", ["description", "apiAnonymous"])
    def test_descriptions_and_code_are_not_changed(self, key: str) -> None:
        text = "set password: abc"

        assert redact_text(key, text) == text


class TestChangedSettings:
    PROFILES: ClassVar[dict[str, F5TypedObject]] = {
        "/Common/http": _profile({"name": "http", "a": 1, "b": 1, "secret": "none"}, "none"),
        "/Common/corporate": _profile({"name": "corporate", "a": 2, "b": 1, "secret": "none"}, "/Common/http"),
        "/Common/shop": _profile(
            {"name": "shop", "description": "d", "a": 2, "b": 3, "secret": "x", "generation": 9}, "/Common/corporate"
        ),
        "/Common/orphan": _profile({"name": "orphan", "a": 1}, "/Common/missing"),
        "/Common/loop": _profile({"name": "loop", "a": 1}, "/Common/loop"),
        "/partner/own": _profile({"name": "own", "a": 1}),
    }

    def test_built_in_profile_has_none(self) -> None:
        assert get_changed_settings("/Common/http", self.PROFILES) == {}

    def test_includes_the_changes_of_custom_parents(self) -> None:
        assert get_changed_settings("/Common/shop", self.PROFILES) == {"a": 2, "b": 3, "secret": HIDDEN}

    @pytest.mark.parametrize("path", ["/Common/orphan", "/Common/loop", "/partner/own"])
    def test_all_settings_without_built_in_ancestor(self, path: str) -> None:
        assert find_root(path, self.PROFILES) is None
        assert get_changed_settings(path, self.PROFILES) == {"a": 1}
