"""
Parts of the raw value of a config item: the objects a virtual server, SNAT or route uses, cleaned and with their
content, so that a change of a used object is a change of each item using it.

Objects are shared by many items, so every part is built once and reused.
"""

from __future__ import annotations

import re
from typing import TYPE_CHECKING, Any, cast

from fw_modules.f5bigip15ff.f5_address import format_endpoint, get_folder, split_port
from fw_modules.f5bigip15ff.f5_cleaner import clean_object, get_changed_settings, has_value
from utils.vendor_normalization import dict_list

if TYPE_CHECKING:
    from collections.abc import Callable, Iterable, Mapping

    from fw_modules.f5bigip15ff.f5_models import F5NativeConfig, F5TypedObject

LINE_BREAK_PATTERN = re.compile(r"\r\n|\r|\n")
CODE_WORD_PATTERN = re.compile(r"[\w./-]+")
MONITOR_PATH_PATTERN = re.compile(r"/[^\s{}]+")
COMMON_PARTITION = "/Common"
DRAFTS_FOLDER = "Drafts"
DRAFT_STATUS = "draft"
TRUE_STRING = "true"
# a node repeats these for its member; its state is the result of the health checks
NODE_KEYS_OF_MEMBER = {"name", "partition", "subPath", "fullPath", "ephemeral"}
FORCED_OFFLINE = "user-down"
DISABLED_SESSION = "user-disabled"
# 'monitor-enabled' is 'user-enabled' after a successful health check
MONITOR_ENABLED_SESSION = "monitor-enabled"
ENABLED_SESSION = "user-enabled"


def entry_path(entry: dict[str, Any]) -> str:
    """Full path of a reference to another object, which may only have name, partition and folder."""
    full_path = entry.get("fullPath")
    if full_path:
        return str(full_path)
    folders = [str(entry[key]) for key in ("partition", "subPath") if entry.get(key)]
    return "/" + "/".join([*folders, str(entry.get("name", ""))])


def path_list(value: object) -> list[str]:
    """The paths or names of a list, whose entries may be texts or objects with a name."""
    if not isinstance(value, list):
        return []
    return [
        str(cast("dict[str, Any]", entry).get("name", "")) if isinstance(entry, dict) else str(entry)
        for entry in cast("list[object]", value)
    ]


def split_code(code: str) -> list[str]:
    """Split iRule code into lines, so that a report shows which line changed."""
    return LINE_BREAK_PATTERN.split(code)


def find_named_objects(code: str, folder: str, objects: Mapping[str, Any]) -> list[str]:
    """
    Paths of the objects whose name or path is a word of the iRule code.

    A name without path means the object in the folder of the iRule, in its partition or in /Common. This is a
    heuristic: names built at run time are not found, and a word may have another meaning.
    """
    folders = dict.fromkeys([folder, "/" + folder.strip("/").partition("/")[0], COMMON_PARTITION])
    found: set[str] = set()
    for word in set(CODE_WORD_PATTERN.findall(code)):
        candidates = [word] if word.startswith("/") else [f"{candidate}/{word}" for candidate in folders]
        found.update([path for path in candidates if path in objects][:1])
    return sorted(found)


def normalize_availability(cleaned: dict[str, Any]) -> dict[str, Any]:
    """Keep what an administrator sets (session, forced offline), drop what a health check finds out."""
    result = {key: value for key, value in cleaned.items() if key != "state"}
    if cleaned.get("state") == FORCED_OFFLINE:
        result["state"] = FORCED_OFFLINE
    if cleaned.get("session") == MONITOR_ENABLED_SESSION:
        result["session"] = ENABLED_SESSION
    return result


def is_published(policy: dict[str, Any]) -> bool:
    folders = str(policy.get("subPath") or "").split("/")
    return policy.get("status") != DRAFT_STATUS and DRAFTS_FOLDER not in folders


def format_member(member: dict[str, Any]) -> str:
    """Write a cleaned pool member as '<address or host name>:<port>', with a note if it gets no new connections."""
    name, port = split_port(str(member.get("name", "")))
    fqdn = cast("dict[str, Any]", member.get("fqdn") or {})
    host = str(fqdn.get("tmName") or member.get("address") or name)
    endpoint = format_endpoint(host, port)
    if member.get("state") == FORCED_OFFLINE:
        return f"{endpoint} (forced offline)"
    return f"{endpoint} (disabled)" if member.get("session") == DISABLED_SESSION else endpoint


class SectionBuilder:
    """Builds the parts of the raw values from the native configuration."""

    def __init__(self, native_config: F5NativeConfig) -> None:
        self.native_config = native_config
        self.policies = {path: policy for path, policy in native_config.policies.items() if is_published(policy)}
        # references to objects that do not exist in the configuration read
        self.unresolved: set[str] = set()
        self._cache: dict[tuple[str, str], Any] = {}

    def _cached(self, section: str, path: str, objects: Mapping[str, Any], build: Callable[[], Any]) -> Any:
        """Return the section of an object, None if the object is unknown."""
        key = (section, path)
        if key not in self._cache:
            if path not in objects:
                self.unresolved.add(f"{section} {path}")
            self._cache[key] = build() if path in objects else None
        return self._cache[key]

    def _sections(self, paths: Iterable[str], build: Callable[[str], dict[str, Any] | None]) -> list[dict[str, Any]]:
        sections = [build(path) for path in paths]
        return [section for section in sections if section is not None]

    def simple(self, section: str, path: str, objects: Mapping[str, dict[str, Any]]) -> dict[str, Any] | None:
        """An object without references of its own (SNAT pool, address list, ...)."""
        return self._cached(section, path, objects, lambda: clean_object(objects[path]))

    def typed(self, section: str, path: str, objects: Mapping[str, F5TypedObject]) -> dict[str, Any] | None:
        """A profile, monitor or persistence profile with the settings differing from the built-in one."""

        def build() -> dict[str, Any]:
            settings = objects[path].settings
            result: dict[str, Any] = {"name": path, "type": objects[path].object_type}
            result.update(
                {key: settings[key] for key in ("defaultsFrom", "description") if has_value(settings.get(key))}
            )
            return {**result, "settings": get_changed_settings(path, objects)}

        return self._cached(section, path, objects, build)

    def monitors(self, objects: Iterable[dict[str, Any]]) -> list[dict[str, Any]]:
        """The monitors of pools, members and nodes, named in expressions like 'min 1 of { /Common/http /Common/tcp }'."""
        paths: set[str] = set()
        for monitored in objects:
            paths.update(MONITOR_PATH_PATTERN.findall(str(monitored.get("monitor") or "")))
        return self._sections(sorted(paths), lambda path: self.typed("monitor", path, self.native_config.monitors))

    def _member(self, member: dict[str, Any]) -> dict[str, Any]:
        """A cleaned pool member with the settings of its node, which also apply to it."""
        result = normalize_availability(member)
        result.pop("ephemeral", None)
        node_path = f"{get_folder(entry_path(member))}/{split_port(str(member.get('name', '')))[0]}"
        node = self.native_config.nodes.get(node_path)
        if node is not None:
            cleaned_node = normalize_availability(clean_object(node))
            result["node"] = {key: value for key, value in cleaned_node.items() if key not in NODE_KEYS_OF_MEMBER}
        return result

    def pool(self, path: str) -> dict[str, Any] | None:
        """A pool with members and monitors; members found by resolving a host name come and go, so they are left out."""

        def build() -> dict[str, Any]:
            cleaned = clean_object(self.native_config.pools[path])
            members = [
                self._member(member)
                for member in sorted(dict_list(cleaned.get("members")), key=entry_path)
                if str(member.get("ephemeral")).lower() != TRUE_STRING
            ]
            nodes = [cast("dict[str, Any]", member["node"]) for member in members if "node" in member]
            return {**cleaned, "members": members, "monitors": self.monitors([cleaned, *members, *nodes])}

        return self._cached("pool", path, self.native_config.pools, build)

    def pools(self, paths: Iterable[str]) -> list[dict[str, Any]]:
        return self._sections(paths, self.pool)

    def irules(self, paths: Iterable[str]) -> list[dict[str, Any]]:
        def build(path: str) -> dict[str, Any] | None:
            irules = self.native_config.irules
            return self._cached(
                "iRule",
                path,
                irules,
                lambda: {"name": path, "code_lines": split_code(str(irules[path].get("apiAnonymous", "")))},
            )

        return self._sections(paths, build)

    def policy_sections(self, paths: Iterable[str]) -> list[dict[str, Any]]:
        def build_policy(path: str) -> dict[str, Any]:
            cleaned = clean_object(self.policies[path])
            rules = sorted(
                dict_list(cleaned.get("rules")), key=lambda rule: (rule.get("ordinal") or 0, str(rule.get("name")))
            )
            return {"name": path, "strategy": cleaned.get("strategy"), "rules": rules}

        return self._sections(
            paths, lambda path: self._cached("policy", path, self.policies, lambda: build_policy(path))
        )

    def find_in_irules(self, irule_paths: Iterable[str], section: str, objects: Mapping[str, Any]) -> list[str]:
        """Paths of the objects (data groups or pools) named in the code of the iRules."""
        found: set[str] = set()
        for path in irule_paths:
            irule = self.native_config.irules.get(path)
            if irule is None:
                continue
            key = (f"{section} in iRule", path)
            if key not in self._cache:
                code = str(irule.get("apiAnonymous", ""))
                self._cache[key] = find_named_objects(code, get_folder(path), objects)
            found.update(self._cache[key])
        return sorted(found)

    def data_groups(self, irule_paths: list[str], policies: list[dict[str, Any]]) -> list[dict[str, Any]]:
        """The internal data groups named in iRules or compared with in conditions of policies."""
        data_groups = self.native_config.data_groups
        paths = set(self.find_in_irules(irule_paths, "data group", data_groups))
        paths.update(path for path in find_policy_values(policies, "conditions", "datagroup") if path in data_groups)
        return self._sections(sorted(paths), lambda path: self.simple("data group", path, data_groups))

    def lists(
        self, section: str, path: str, objects: Mapping[str, dict[str, Any]], nested_key: str
    ) -> list[dict[str, Any]]:
        """An address or port list together with the lists it contains."""
        sections: list[dict[str, Any]] = []
        seen: set[str] = set()
        pending = [path]
        while pending:
            current = pending.pop(0)
            if current in seen:
                continue
            seen.add(current)
            cleaned = self.simple(section, current, objects)
            if cleaned is not None:
                sections.append(cleaned)
                pending.extend(entry_path(entry) for entry in dict_list(cleaned.get(nested_key)))
        return sections


def find_policy_values(policies: list[dict[str, Any]], part: str, key: str) -> set[str]:
    """Values of a key in the conditions or actions of all rules of policy sections."""
    return {
        str(entry[key])
        for policy in policies
        for rule in dict_list(policy.get("rules"))
        for entry in dict_list(rule.get(part))
        if has_value(entry.get(key))
    }
