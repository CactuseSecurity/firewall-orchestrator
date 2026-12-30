"""Helpers shared by the importer modules of generic (non-firewall) devices such as proxies or load balancers."""

from __future__ import annotations

import re
from typing import Any, cast

# a description line 'owner: <external app id>' (or 'owner = ...'), for objects without a better place for it;
# the value has to be on the same line, so that an empty tag does not take the first word of the next line
OWNER_TAG_PATTERN = re.compile(r"^\s*owner\s*[:=][^\S\r\n]*(\S+)", re.IGNORECASE | re.MULTILINE)


def extract_owner(description: str) -> str | None:
    """Owner tag of a config item: a description line 'owner: <external app id>'."""
    match = OWNER_TAG_PATTERN.search(description)
    return match.group(1) if match else None


def as_dict(value: Any) -> dict[str, Any]:
    """The value if it is a dict; anything else (text, missing element) gives an empty dict."""
    return cast("dict[str, Any]", value) if isinstance(value, dict) else {}
