"""
Preparation of iControl REST objects for storing them:

- values that change without a configuration change are removed, so that an unchanged configuration gives equal items,
- secrets are replaced by a fixed marker, as every reader of a report could see them otherwise,
- profiles and monitors, which repeat all settings of their parents, are reduced to the settings that differ.
"""

from __future__ import annotations

import re
from typing import TYPE_CHECKING, Any, cast

from fwo_exceptions import FwoGenericConfigError
from utils.generic_items import as_dict
from utils.secret_redaction import REDACTED

if TYPE_CHECKING:
    from collections.abc import Mapping

    from fw_modules.f5bigip15ff.f5_models import F5TypedObject

MAX_DEPTH = 100
VOLATILE_KEYS = {
    "apiRawValues",
    "creationTime",
    "draftCopy",
    "generation",
    "kind",
    "lastModified",
    "lastModifiedTime",
    "publishedCopy",
    "selfLink",
    "vsIndex",
}
REFERENCE_SUFFIX = "Reference"
NO_VALUE = "none"
COMMON_FOLDER = "/Common/"
# keys that identify an object instead of configuring it
IDENTITY_KEYS = {"name", "partition", "subPath", "fullPath", "defaultsFrom", "description"}
# free text shown as it is: iRule code and descriptions
PLAIN_TEXT_KEYS = {"apiAnonymous", "description"}
# marks values encrypted with the master key of the device
ENCRYPTED_PREFIX = "$M$"
SECRET_WORDS = r"(?:authorization|api-?key|community|passphrase|passwd|password|private-?key|psk|secret|token)"  # noqa: S105
SECRET_NAME_PATTERN = re.compile(SECRET_WORDS, re.IGNORECASE)
# health check requests may contain credentials: header lines, up to a (written out or real) line break ...
SECRET_HEADER_PATTERN = re.compile(
    rf"((?:cookie|{SECRET_WORDS})[\w-]*[^\S\r\n]*:[^\S\r\n]*)(?:(?!\\[rn])[^\r\n])+", re.IGNORECASE
)
# ... and parameters of the URL or a form
SECRET_PARAMETER_PATTERN = re.compile(rf"({SECRET_WORDS}[\w-]*=)[^&\s\\]+", re.IGNORECASE)
# objects with a name and a value: metadata entries, records of data groups, headers set by a policy
LABEL_KEYS = ("name", "tmName")
LABELLED_VALUE_KEYS = ("value", "data")


def is_secret_name(name: object) -> bool:
    return isinstance(name, str) and SECRET_NAME_PATTERN.search(name) is not None


def has_value(value: object) -> bool:
    """Whether a text setting is set, i.e. neither empty nor 'none'."""
    return isinstance(value, str) and value.strip().lower() not in ("", NO_VALUE)


def redact_text(key: str, text: str) -> str:
    """Hide the text if its key or value marks it as secret, and credentials contained in it."""
    if key in PLAIN_TEXT_KEYS or not has_value(text):
        return text
    if is_secret_name(key) or text.startswith(ENCRYPTED_PREFIX):
        return REDACTED
    return SECRET_PARAMETER_PATTERN.sub(rf"\1{REDACTED}", SECRET_HEADER_PATTERN.sub(rf"\1{REDACTED}", text))


def _clean_value(key: str, value: Any, depth: int) -> Any:
    if depth > MAX_DEPTH:
        raise FwoGenericConfigError(f"f5: objects are nested deeper than {MAX_DEPTH} levels")
    if isinstance(value, dict):
        return REDACTED if is_secret_name(key) else _clean_dict(cast("dict[str, Any]", value), depth)
    if isinstance(value, list):
        return [_clean_value(key, entry, depth + 1) for entry in cast("list[Any]", value)]
    return redact_text(key, value) if isinstance(value, str) else value


def _clean_dict(value: dict[str, Any], depth: int) -> dict[str, Any]:
    has_secret_label = any(is_secret_name(value.get(label)) for label in LABEL_KEYS)
    cleaned: dict[str, Any] = {}
    for key, entry in value.items():
        if key in VOLATILE_KEYS:
            continue
        if key.endswith(REFERENCE_SUFFIX):
            # an expanded subcollection is kept under its plain name, a mere link is not kept
            items = as_dict(entry).get("items")
            if isinstance(items, list):
                plain_key = key[: -len(REFERENCE_SUFFIX)]
                cleaned[plain_key] = _clean_value(plain_key, items, depth + 1)
        elif has_secret_label and key in LABELLED_VALUE_KEYS and has_value(entry):
            cleaned[key] = REDACTED
        else:
            cleaned[key] = _clean_value(key, entry, depth + 1)
    return cleaned


def clean_object(native_object: dict[str, Any]) -> dict[str, Any]:
    """
    Copy an object without volatile values and secrets.

    Raises:
        FwoGenericConfigError: If the object is nested too deeply.

    """
    return _clean_dict(native_object, 0)


def find_root(full_path: str, objects: Mapping[str, F5TypedObject]) -> F5TypedObject | None:
    """
    The built-in profile or monitor an object is derived from: the last one of the parents named by defaultsFrom.
    None if a parent is unknown or if the last one is not built in; built-in ones have no parent and are in /Common.
    """
    seen: set[str] = set()
    path = full_path
    while path in objects and path not in seen:
        seen.add(path)
        parent = objects[path].settings.get("defaultsFrom")
        if not has_value(parent):
            return objects[path] if path.startswith(COMMON_FOLDER) else None
        path = str(parent)
    return None


def get_changed_settings(full_path: str, objects: Mapping[str, F5TypedObject]) -> dict[str, Any]:
    """
    The settings in which a profile or monitor differs from the built-in one it is derived from.

    The device returns the effective settings, so this includes what a custom parent in between changes: a change of
    that parent is a change of everything using the profile. All settings are returned if there is no built-in one.
    """
    root = find_root(full_path, objects)
    root_settings = clean_object(root.settings) if root else {}
    return {
        key: value
        for key, value in clean_object(objects[full_path].settings).items()
        if key not in IDENTITY_KEYS and root_settings.get(key) != value
    }
