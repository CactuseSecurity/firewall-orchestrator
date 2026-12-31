"""
Publish Guardicore policy revisions that hold only the given rulesets.

Centra v52.8 restricts a revision to the rulesets named in the field "rulesets". Centra v51.15 rejects that field
(400 {"message": {"json": {"rulesets": ["Unknown field."]}}}) and can only publish all unpublished changes. It does so
here only if no other ruleset and no label group has unpublished changes, so that changes others made in the Centra UI
are never published by these scripts; otherwise publishing fails and names them.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any, cast

import requests

try:
    from scripts.customizing.provisioning.guardicore.guardicore_lib import (
        HTTP_CONTENT_TYPE_JSON,
        GuardicoreConfig,
        JsonDict,
        apply_ssl_settings,
    )
except ModuleNotFoundError:
    from guardicore_lib import (  # type: ignore[import-not-found]
        HTTP_CONTENT_TYPE_JSON,
        GuardicoreConfig,
        JsonDict,
        apply_ssl_settings,
    )

if TYPE_CHECKING:
    from collections.abc import Callable

GUARDICORE_REVISIONS_ENDPOINT: str = "/api/v4.0/visibility/policy/revisions"
GUARDICORE_RULES_ENDPOINT: str = "/api/v4.0/visibility/policy/rules"
GUARDICORE_LABEL_GROUPS_ENDPOINT: str = "/api/v4.0/label-groups"
GUARDICORE_RULESETS_FIELD: str = "rulesets"
GUARDICORE_UNCHANGED_STATE: str = "UNCHANGED"
GUARDICORE_PAGE_SIZE: int = 1000
GUARDICORE_MAX_PAGES: int = 100
GUARDICORE_TOTAL_FIELDS: tuple[str, ...] = ("total_count", "total")
HTTP_BAD_REQUEST: int = 400
NO_RULESET: str = "(no ruleset)"


@dataclass(frozen=True)
class GuardicoreRevision:
    """A published policy revision: its number (None if the answer names none) and whether it holds all changes."""

    number: int | None
    published_all_changes: bool


@dataclass(frozen=True)
class ForeignDrafts:
    """Unpublished changes of others: the rulesets of the changed rules and the names of the changed label groups."""

    rulesets: list[str]
    label_groups: list[str]

    def describe(self) -> str:
        changed: list[str] = []
        if self.rulesets:
            changed.append(f"the rulesets {', '.join(self.rulesets)}")
        if self.label_groups:
            changed.append(f"the label groups {', '.join(self.label_groups)}")
        return " and ".join(changed)


def publish_guardicore_revision(
    config: GuardicoreConfig, rulesets: list[str], comments: str, error_cls: type[Exception]
) -> GuardicoreRevision:
    """
    Publish a revision of the given rulesets. A Centra that does not know the rulesets field publishes all changes
    instead, but only if all unpublished changes lie in these rulesets.

    Raises:
        error_cls: If a call fails, or if other rulesets or label groups have unpublished changes on a Centra that
            cannot publish single rulesets.

    """
    with requests.Session() as session:
        apply_ssl_settings(session, config.verify_ssl)
        session.headers.update({"Authorization": f"Bearer {config.token}", "Content-Type": HTTP_CONTENT_TYPE_JSON})
        response = post_revision(
            session, config, {"comments": comments, GUARDICORE_RULESETS_FIELD: rulesets}, error_cls
        )
        published_all_changes = rejects_rulesets_field(response)
        if published_all_changes:
            foreign_drafts = find_foreign_drafts(session, config, rulesets, error_cls)
            if foreign_drafts.rulesets or foreign_drafts.label_groups:
                raise error_cls(
                    "Guardicore publish failed: this Centra cannot publish single rulesets (it does not know the field "
                    f"'{GUARDICORE_RULESETS_FIELD}'), so a revision would also publish the unpublished changes in "
                    f"{foreign_drafts.describe()}. Publish or discard these changes in the Centra UI and publish again."
                )
            response = post_revision(session, config, {"comments": comments}, error_cls)
        try:
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise error_cls(f"Guardicore publish failed: {exc}") from exc
        return GuardicoreRevision(revision_number(response), published_all_changes)


def post_revision(
    session: requests.Session, config: GuardicoreConfig, payload: JsonDict, error_cls: type[Exception]
) -> requests.Response:
    """Send a publish and return the answer, also a failed one, so that the caller can read its validation errors."""
    endpoint = config.base_url.rstrip("/") + GUARDICORE_REVISIONS_ENDPOINT
    try:
        return session.post(endpoint, json=payload, timeout=config.timeout_seconds)
    except requests.exceptions.RequestException as exc:
        raise error_cls(f"Guardicore publish failed: {exc}") from exc


def read_json(response: requests.Response) -> Any:
    """Return the JSON answer, None for an answer that is no JSON."""
    try:
        return response.json()
    except ValueError:
        return None


def rejects_rulesets_field(response: requests.Response) -> bool:
    """Whether Centra answered 400 with a validation error for the rulesets field, i.e. does not know it."""
    if response.status_code != HTTP_BAD_REQUEST:
        return False
    invalid_fields = field_of(field_of(read_json(response), "message"), "json")
    return isinstance(invalid_fields, dict) and GUARDICORE_RULESETS_FIELD in invalid_fields


def field_of(value: Any, field: str) -> Any:
    """Return a field of a JSON object, None if the value is no object or lacks the field."""
    return cast("JsonDict", value).get(field) if isinstance(value, dict) else None


def revision_number(response: requests.Response) -> int | None:
    revision = field_of(read_json(response), "revision")
    return revision if isinstance(revision, int) and not isinstance(revision, bool) else None


def find_foreign_drafts(
    session: requests.Session, config: GuardicoreConfig, rulesets: list[str], error_cls: type[Exception]
) -> ForeignDrafts:
    """
    Return the rules and label groups with unpublished changes (any state but UNCHANGED, also a missing state) outside
    the given rulesets (in any case).
    """
    own_rulesets = {ruleset.casefold() for ruleset in rulesets}
    rules = get_all_objects(session, config, GUARDICORE_RULES_ENDPOINT, rule_page_params, error_cls)
    label_groups = get_all_objects(
        session, config, GUARDICORE_LABEL_GROUPS_ENDPOINT, label_group_page_params, error_cls
    )
    foreign_rulesets = {
        ruleset_of(rule)
        for rule in rules
        if has_unpublished_change(rule) and ruleset_of(rule).casefold() not in own_rulesets
    }
    changed_groups = {label_group_name(group) for group in label_groups if has_unpublished_change(group)}
    return ForeignDrafts(sorted(foreign_rulesets, key=str.casefold), sorted(changed_groups, key=str.casefold))


def has_unpublished_change(policy_object: JsonDict) -> bool:
    return str(policy_object.get("state") or "").upper() != GUARDICORE_UNCHANGED_STATE


def ruleset_of(rule: JsonDict) -> str:
    ruleset = str(rule.get("ruleset_name") or "").strip()
    return ruleset or NO_RULESET


def label_group_name(label_group: JsonDict) -> str:
    name = str(label_group.get("name") or "").strip()
    return name or str(label_group.get("id") or "")


def rule_page_params(read_count: int) -> JsonDict:
    """Page parameters of the rule list: start_at and max_results as documented, offset and limit for older releases."""
    return {
        "start_at": read_count,
        "offset": read_count,
        "max_results": GUARDICORE_PAGE_SIZE,
        "limit": GUARDICORE_PAGE_SIZE,
    }


def label_group_page_params(read_count: int) -> JsonDict:
    """Page parameters of the label group list, which only knows offset and limit."""
    return {"offset": read_count, "limit": GUARDICORE_PAGE_SIZE}


def get_all_objects(
    session: requests.Session,
    config: GuardicoreConfig,
    endpoint_suffix: str,
    page_params: Callable[[int], JsonDict],
    error_cls: type[Exception],
) -> list[JsonDict]:
    """Read all objects of a paged list, until the total the answer names is reached (without a total until a short page)."""
    url = config.base_url.rstrip("/") + endpoint_suffix
    objects: list[JsonDict] = []
    read_count = 0
    for _ in range(GUARDICORE_MAX_PAGES):
        try:
            response = session.get(url, params=page_params(read_count), timeout=config.timeout_seconds)
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise error_cls(f"Reading {endpoint_suffix} failed: {exc}") from exc
        page = read_json(response)
        page_objects = page_objects_of(page)
        read_count += len(page_objects)
        objects.extend(cast("JsonDict", obj) for obj in page_objects if isinstance(obj, dict))
        if is_last_page(len(page_objects), read_count, total_of(page)):
            return objects
    raise error_cls(f"Reading {endpoint_suffix} did not end after {GUARDICORE_MAX_PAGES} pages.")


def page_objects_of(page: Any) -> list[Any]:
    objects = field_of(page, "objects")
    return cast("list[Any]", objects) if isinstance(objects, list) else []


def total_of(page: Any) -> int | None:
    for field in GUARDICORE_TOTAL_FIELDS:
        total = field_of(page, field)
        if isinstance(total, int) and not isinstance(total, bool):
            return total
    return None


def is_last_page(page_count: int, read_count: int, total: int | None) -> bool:
    """Whether paging is done: a page is empty, the total is reached, or without a total a page is short."""
    if page_count == 0:
        return True
    return read_count >= total if total is not None else page_count < GUARDICORE_PAGE_SIZE
