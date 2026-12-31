"""Tests for the split of LDIF files into entries by the LDAP upgrade of the installer (upgrade_ldif_file.yml)."""

from __future__ import annotations

import importlib.util

import pytest

if importlib.util.find_spec("filter_plugins") is None:
    pytest.skip("Installer filter requires the source checkout", allow_module_level=True)

from filter_plugins import fwo_ldif


def test_ldif_entries_of_a_file_starting_with_an_entry() -> None:
    ldif = "dn: cn=a,dc=x\nchangetype: add\ncn: a\n\ndn: cn=b,dc=x\nchangetype: modify\n"

    assert fwo_ldif.ldif_entries(ldif) == ["cn=a,dc=x\nchangetype: add\ncn: a\n", "cn=b,dc=x\nchangetype: modify\n"]


def test_ldif_entries_drop_the_lines_before_the_first_entry() -> None:
    ldif = "# upgrade of the ldap tree\nversion: 1\n\ndn: cn=a,dc=x\nchangetype: add\n"

    assert fwo_ldif.ldif_entries(ldif) == ["cn=a,dc=x\nchangetype: add\n"]


@pytest.mark.parametrize(
    "line",
    [
        "description: moved from dn: cn=old,dc=x",
        "ownerdn: cn=owner,dc=x",
        " dn: continuation of a folded line",
    ],
    ids=["value", "attribute name", "folded line"],
)
def test_ldif_entries_split_only_at_a_dn_at_the_start_of_a_line(line: str) -> None:
    ldif = f"dn: cn=a,dc=x\nchangetype: add\n{line}\n"

    assert fwo_ldif.ldif_entries(ldif) == [f"cn=a,dc=x\nchangetype: add\n{line}\n"]


def test_ldif_entries_start_with_the_distinguished_name_for_crlf_files() -> None:
    ldif = "dn: cn=a,dc=x\r\nchangetype: add\r\n\r\ndn: cn=b,dc=x\r\nchangetype: delete\r\n"

    entries = fwo_ldif.ldif_entries(ldif)

    # upgrade_modify_routine.yml takes the first line of an entry as its distinguished name
    assert [entry.splitlines()[0] for entry in entries] == ["cn=a,dc=x", "cn=b,dc=x"]


@pytest.mark.parametrize("ldif", ["", "\n", "# no entries\n"], ids=["empty", "line break", "comment only"])
def test_ldif_entries_of_a_file_without_entries(ldif: str) -> None:
    assert fwo_ldif.ldif_entries(ldif) == []


def test_filter_module_registers_the_ldif_filter() -> None:
    assert fwo_ldif.FilterModule().filters() == {"fwo_ldif_entries": fwo_ldif.ldif_entries}
