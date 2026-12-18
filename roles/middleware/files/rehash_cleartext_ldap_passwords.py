# ruff: noqa: INP001 - stand-alone script that the installer runs on the target host, not part of a package
"""
Re-set userPassword values that the internal OpenLDAP stores in clear text.

Passwords written by earlier middleware versions as plain modification of userPassword were stored as given. Setting
them again with the Password Modify extended operation makes slapd store them hashed. Values that already carry a
hash scheme ("{SSHA}...", "{CRYPT}...") and entries with more than one value are left alone, so the script can run
on every upgrade. The bind password is read from the environment variable FWO_LDAP_BIND_PW, never from the command
line. Prints the number of re-set passwords.

Usage: rehash_cleartext_ldap_passwords.py <ldap uri> <bind dn> <search base> <ca file or "">
"""

from __future__ import annotations

import importlib
import os
import sys
from typing import Any, Protocol

# python-ldap is present on the target host only (the installer's ldap modules need it), and ships no type information
ldap: Any = importlib.import_module("ldap")

ARGUMENT_COUNT = 5
HASH_SCHEME_PREFIX = b"{"


class LdapConnection(Protocol):
    """The part of a python-ldap connection the script uses."""

    def set_option(self, option: int, value: Any) -> None: ...

    def simple_bind_s(self, who: str, cred: str) -> Any: ...

    def search_s(
        self, base: str, scope: int, filterstr: str, attrlist: list[str]
    ) -> list[tuple[str, dict[str, list[bytes]]]]: ...

    def passwd_s(self, user: str, oldpw: str | None, newpw: str) -> Any: ...

    def unbind_s(self) -> None: ...


def connect(uri: str, bind_dn: str, ca_file: str) -> LdapConnection:
    """Binds to the directory, verifying its certificate against ca_file if one is given."""
    connection: LdapConnection = ldap.initialize(uri)
    if ca_file:
        connection.set_option(ldap.OPT_X_TLS_CACERTFILE, ca_file)
        connection.set_option(ldap.OPT_X_TLS_REQUIRE_CERT, ldap.OPT_X_TLS_DEMAND)
    else:
        connection.set_option(ldap.OPT_X_TLS_REQUIRE_CERT, ldap.OPT_X_TLS_NEVER)
    connection.set_option(ldap.OPT_X_TLS_NEWCTX, 0)
    connection.simple_bind_s(bind_dn, os.environ["FWO_LDAP_BIND_PW"])
    return connection


def cleartext_password(values: list[bytes]) -> str | None:
    """Returns the password of an entry if it holds exactly one value without hash scheme, otherwise None."""
    if len(values) != 1 or values[0].startswith(HASH_SCHEME_PREFIX):
        return None
    try:
        return values[0].decode("utf-8")
    except UnicodeDecodeError:
        return None


def main() -> int:
    """Re-sets all clear text passwords below the search base and prints their number."""
    if len(sys.argv) != ARGUMENT_COUNT:
        sys.stderr.write(__doc__ or "")
        return 2
    uri, bind_dn, search_base, ca_file = sys.argv[1:]
    connection = connect(uri, bind_dn, ca_file)
    rehashed = 0
    for dn, attributes in connection.search_s(search_base, ldap.SCOPE_SUBTREE, "(userPassword=*)", ["userPassword"]):
        password = cleartext_password(attributes.get("userPassword", []))
        if password is not None:
            connection.passwd_s(dn, None, password)
            rehashed += 1
    connection.unbind_s()
    sys.stdout.write(f"{rehashed}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
