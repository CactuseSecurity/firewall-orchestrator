"""
Split an LDIF file into its entries for the LDAP upgrade of the middleware role (upgrade_ldif_file.yml).

An entry starts with a "dn: " line. Only the start of a line counts, so that "dn: " inside a value or at the end of an
attribute name (e.g. "ownerdn: ") does not start a new entry. Folded continuation lines start with a space and never
match either. Plain Python without Ansible imports, so that the split can be unit tested on its own.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    from collections.abc import Callable

ENTRY_START = "dn: "
LINE_BREAK = "\n"


def ldif_entries(ldif: str) -> list[str]:
    """
    Return the entries of an LDIF text, each without its leading "dn: ", so that it starts with the distinguished name.

    The lines before the first entry (comments, version line) are dropped.
    """
    # the leading line break makes a "dn: " in the first line a line start as well
    parts: list[str] = (LINE_BREAK + ldif).split(LINE_BREAK + ENTRY_START)
    return parts[1:]


class FilterModule:
    """Ansible filters for the LDIF files of the LDAP upgrade."""

    def filters(self) -> dict[str, Callable[..., Any]]:
        """Return the filters by name."""
        return {
            "fwo_ldif_entries": ldif_entries,
        }
