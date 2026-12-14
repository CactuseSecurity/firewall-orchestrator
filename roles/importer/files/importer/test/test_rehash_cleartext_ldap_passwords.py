"""Tests for the installer script that re-sets clear text LDAP passwords (roles/middleware/files)."""

import importlib.util
import sys
import types
from pathlib import Path
from typing import Any

import pytest

SCRIPT_PATH: Path = Path(__file__).resolve().parents[4] / "middleware" / "files" / "rehash_cleartext_ldap_passwords.py"

# the installer runs the importer tests from the deployed importer, which does not contain the middleware role
if not SCRIPT_PATH.is_file():
    pytest.skip("The LDAP password script requires the source checkout", allow_module_level=True)


class FakeConnection:
    """Records what the script does with its LDAP connection."""

    def __init__(self, entries: list[tuple[str, dict[str, list[bytes]]]]) -> None:
        self.entries: list[tuple[str, dict[str, list[bytes]]]] = entries
        self.options: dict[int, Any] = {}
        self.bind: tuple[str, str] | None = None
        self.password_changes: list[tuple[str, str | None, str]] = []
        self.unbound: bool = False

    def set_option(self, option: int, value: Any) -> None:
        self.options[option] = value

    def simple_bind_s(self, bind_dn: str, password: str) -> None:
        self.bind = (bind_dn, password)

    def search_s(
        self, _base: str, _scope: int, _filter: str, _attributes: list[str]
    ) -> list[tuple[str, dict[str, list[bytes]]]]:
        return self.entries

    def passwd_s(self, dn: str, old_password: str | None, new_password: str) -> None:
        self.password_changes.append((dn, old_password, new_password))

    def unbind_s(self) -> None:
        self.unbound = True


def make_fake_ldap(connection: FakeConnection) -> types.ModuleType:
    """Builds a stand-in for python-ldap that hands out the given connection."""
    fake_ldap = types.ModuleType("ldap")
    fake_ldap.OPT_X_TLS_CACERTFILE = 1  # type: ignore[attr-defined]
    fake_ldap.OPT_X_TLS_REQUIRE_CERT = 2  # type: ignore[attr-defined]
    fake_ldap.OPT_X_TLS_DEMAND = 3  # type: ignore[attr-defined]
    fake_ldap.OPT_X_TLS_NEVER = 4  # type: ignore[attr-defined]
    fake_ldap.OPT_X_TLS_NEWCTX = 5  # type: ignore[attr-defined]
    fake_ldap.SCOPE_SUBTREE = 2  # type: ignore[attr-defined]
    fake_ldap.initialize = lambda _uri: connection  # type: ignore[attr-defined]
    return fake_ldap


def load_script(monkeypatch: pytest.MonkeyPatch, connection: FakeConnection) -> types.ModuleType:
    """Imports the script with the fake python-ldap in place."""
    monkeypatch.setitem(sys.modules, "ldap", make_fake_ldap(connection))
    spec = importlib.util.spec_from_file_location("rehash_cleartext_ldap_passwords", SCRIPT_PATH)
    assert spec is not None
    assert spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


@pytest.mark.parametrize(
    ("values", "expected"),
    [
        ([b"secret"], "secret"),
        ([b"{SSHA}abcdef"], None),
        ([b"{CRYPT}$6$xyz"], None),
        ([b"one", b"two"], None),
        ([], None),
        ([b"\xff\xfe"], None),
    ],
)
def test_cleartext_password(monkeypatch: pytest.MonkeyPatch, values: list[bytes], expected: str | None) -> None:
    script = load_script(monkeypatch, FakeConnection([]))

    assert script.cleartext_password(values) == expected


def test_main_resets_only_cleartext_passwords(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    connection = FakeConnection(
        [
            ("uid=plain,dc=x", {"userPassword": [b"plain-pw"]}),
            ("uid=hashed,dc=x", {"userPassword": [b"{SSHA}abc"]}),
            ("uid=multi,dc=x", {"userPassword": [b"a", b"b"]}),
        ]
    )
    script = load_script(monkeypatch, connection)
    monkeypatch.setenv("FWO_LDAP_BIND_PW", "bind-secret")
    monkeypatch.setattr(sys, "argv", ["script", "ldaps://127.0.0.1", "cn=Manager,dc=x", "dc=x", "/ca.pem"])

    assert script.main() == 0

    assert connection.bind == ("cn=Manager,dc=x", "bind-secret")
    assert connection.password_changes == [("uid=plain,dc=x", None, "plain-pw")]
    assert connection.options[2] == 3
    assert connection.options[1] == "/ca.pem"
    assert connection.unbound
    assert capsys.readouterr().out == "1\n"


def test_main_without_ca_file_skips_certificate_check(monkeypatch: pytest.MonkeyPatch) -> None:
    connection = FakeConnection([])
    script = load_script(monkeypatch, connection)
    monkeypatch.setenv("FWO_LDAP_BIND_PW", "bind-secret")
    monkeypatch.setattr(sys, "argv", ["script", "ldap://127.0.0.1", "cn=Manager,dc=x", "dc=x", ""])

    assert script.main() == 0

    assert connection.options[2] == 4
    assert 1 not in connection.options


def test_main_rejects_wrong_argument_count(monkeypatch: pytest.MonkeyPatch) -> None:
    script = load_script(monkeypatch, FakeConnection([]))
    monkeypatch.setattr(sys, "argv", ["script", "ldap://127.0.0.1"])

    assert script.main() == 2
