"""Map the AppRole and NetworkArea labels of Guardicore to their ids, for the rule provisioning."""

from __future__ import annotations

import re
from collections import Counter
from dataclasses import dataclass
from typing import Any, cast

import requests

try:
    from scripts.customizing.provisioning.guardicore.guardicore_lib import (
        HTTP_CONTENT_TYPE_JSON,
        GuardicoreConfig,
        JsonDict,
        JsonList,
        apply_ssl_settings,
        extract_label_items,
    )
except ModuleNotFoundError:
    from guardicore_lib import (  # type: ignore[import-not-found]
        HTTP_CONTENT_TYPE_JSON,
        GuardicoreConfig,
        JsonDict,
        JsonList,
        apply_ssl_settings,
        extract_label_items,
    )

DEFAULT_GUARDICORE_LABELS_LIST_ENDPOINT: str = "/api/v4.0/labels"
DEFAULT_GUARDICORE_KEY_APPROLE: str = "AppRole"
DEFAULT_GUARDICORE_KEY_NETWORKAREA: str = "NetworkArea"
GUARDICORE_LABELS_PAGE_SIZE: int = 1000
MAX_GUARDICORE_LABEL_PAGES: int = 10000
MAX_STAGNANT_PAGES: int = 2


@dataclass(frozen=True)
class AppRoleMapStats:
    total_approle_labels: int
    unique_label_ids: int
    unique_full_value_keys: int
    unique_role_name_keys: int
    unique_role_id_keys: int
    unique_map_keys: int
    pages_fetched: int
    raw_label_objects_seen: int
    label_candidates_seen: int
    approle_candidates_seen: int
    approle_duplicate_label_id_candidates: int
    approle_duplicate_full_value_candidates: int
    role_id_extractions_seen: int
    role_id_duplicate_candidates: int
    role_name_extractions_seen: int
    role_name_duplicate_candidates: int
    top_repeated_full_values: list[tuple[str, int]]


@dataclass
class AppRoleMapBuildState:
    app_role_map: dict[str, list[str]]
    full_value_keys: set[str]
    role_name_keys: set[str]
    role_id_keys: set[str]
    label_ids_seen: set[str]
    approle_full_value_counter: Counter[str]
    role_id_extractions_seen: int = 0
    role_name_extractions_seen: int = 0
    raw_label_objects_seen: int = 0
    label_candidates_seen: int = 0
    approle_candidates_seen: int = 0


@dataclass(frozen=True)
class PageProgress:
    next_offset: int
    should_continue: bool


def parse_existing_labels(payload: Any) -> list[JsonDict]:
    return extract_label_items(payload)


def extract_id_string_from_label_value(label_value: str) -> str | None:
    match = re.search(r"\(([^()]*)\)\s*$", label_value.strip())
    if not match:
        return None
    id_string = match.group(1).strip()
    return id_string or None


def extract_nwgroup_name_from_label_value(label_value: str) -> str | None:
    id_match = re.search(r"\(([^()]*)\)\s*$", label_value.strip())
    if not id_match:
        return None

    value_without_id = label_value[: id_match.start()].strip()
    if not value_without_id:
        return None

    nwgroup_name = value_without_id.rsplit(" - ", 1)[-1].strip() if " - " in value_without_id else value_without_id
    return nwgroup_name or None


def normalize_guardicore_label_key(key: str) -> str:
    normalized = key.strip().rstrip(":").casefold()
    return "".join(ch for ch in normalized if ch.isalnum())


def is_guardicore_policy_label_key(key: Any) -> bool:
    if not isinstance(key, str):
        return False
    normalized_key = normalize_guardicore_label_key(key)
    return normalized_key in {
        normalize_guardicore_label_key(DEFAULT_GUARDICORE_KEY_APPROLE),
        normalize_guardicore_label_key(DEFAULT_GUARDICORE_KEY_NETWORKAREA),
    }


def is_probable_policy_label(key: Any, label_value: str) -> bool:
    if is_guardicore_policy_label_key(key):
        return True
    parsed_id_string = extract_id_string_from_label_value(label_value)
    if not parsed_id_string:
        return False
    normalized_id = parsed_id_string.strip().upper()
    return normalized_id.startswith(("AR", "NA"))


def extract_label_id_key_value_candidates(label_item: JsonDict) -> list[tuple[str, str, str]]:
    candidates: list[tuple[str, str, str]] = []
    candidate_objects: list[JsonDict] = [label_item]

    nested_label = label_item.get("label")
    if isinstance(nested_label, dict):
        candidate_objects.append(cast("JsonDict", nested_label))

    for candidate in candidate_objects:
        candidate_key = candidate.get("key")
        candidate_value = candidate.get("value")
        candidate_id = candidate.get("id")
        if isinstance(candidate_id, int):
            candidate_id = str(candidate_id)
        if (
            not isinstance(candidate_key, str)
            or not isinstance(candidate_value, str)
            or not isinstance(candidate_id, str)
        ):
            continue
        normalized_value = candidate_value.strip()
        normalized_id = candidate_id.strip()
        if not normalized_value or not normalized_id:
            continue
        candidates.append((normalized_id, candidate_key, normalized_value))
    return candidates


def build_guardicore_label_query_params(base_params: JsonDict, offset: int) -> JsonDict:
    """Return the parameters of the label page starting at offset: start_at as documented, offset for older releases."""
    params = dict(base_params)
    params["start_at"] = offset
    params["offset"] = offset
    return params


def fetch_guardicore_label_query_page(
    session: requests.Session,
    endpoint: str,
    params: JsonDict,
    timeout_seconds: int,
    error_cls: type[Exception],
) -> Any:
    try:
        response = session.get(endpoint, params=params, timeout=timeout_seconds)
        response.raise_for_status()
    except requests.exceptions.RequestException as exc:
        raise error_cls(f"Guardicore label query failed: {exc}") from exc
    return response.json()


def update_approle_map_state(state: AppRoleMapBuildState, labels: list[JsonDict]) -> None:
    state.raw_label_objects_seen += len(labels)
    for label in labels:
        seen_candidate_ids: set[str] = set()
        for label_id, key, label_value in extract_label_id_key_value_candidates(label):
            state.label_candidates_seen += 1
            if not is_probable_policy_label(key, label_value):
                continue
            state.approle_candidates_seen += 1
            if label_id in seen_candidate_ids:
                continue
            seen_candidate_ids.add(label_id)
            state.label_ids_seen.add(label_id)
            state.approle_full_value_counter[label_value] += 1
            state.app_role_map.setdefault(label_value, []).append(label_id)
            state.full_value_keys.add(label_value)
            parsed_id_string = extract_id_string_from_label_value(label_value)
            if parsed_id_string:
                state.role_id_extractions_seen += 1
                state.app_role_map.setdefault(parsed_id_string, []).append(label_id)
                state.role_id_keys.add(parsed_id_string)
            parsed_nwgroup_name = extract_nwgroup_name_from_label_value(label_value)
            if parsed_nwgroup_name:
                state.role_name_extractions_seen += 1
                state.app_role_map.setdefault(parsed_nwgroup_name, []).append(label_id)
                state.role_name_keys.add(parsed_nwgroup_name)


def extract_page_objects(result_obj: Any) -> tuple[JsonDict | None, list[JsonDict]]:
    if not isinstance(result_obj, dict):
        return None, []
    result = cast("JsonDict", result_obj)
    objects_obj = result.get("objects")
    if not isinstance(objects_obj, list):
        return result, []
    objects = cast("JsonList", objects_obj)
    return result, [cast("JsonDict", obj) for obj in objects if isinstance(obj, dict)]


def determine_page_progress(result: JsonDict, objects: list[JsonDict], offset: int) -> PageProgress:
    """
    Return where the next label page starts and whether there is one: until the total the response names ("total" as
    documented, "total_count" as the label list also returns it), without a total until an empty page.
    """
    next_offset = offset + len(objects)
    total_obj = result.get("total", result.get("total_count"))
    if isinstance(total_obj, int):
        return PageProgress(next_offset=next_offset, should_continue=next_offset < total_obj)
    return PageProgress(next_offset=next_offset, should_continue=next_offset > offset)


def build_approle_map_stats(state: AppRoleMapBuildState, page_count: int) -> AppRoleMapStats:
    top_repeated_full_values = [
        (value, count) for value, count in state.approle_full_value_counter.most_common(10) if count > 1
    ]
    return AppRoleMapStats(
        total_approle_labels=len(state.label_ids_seen),
        unique_label_ids=len(state.label_ids_seen),
        unique_full_value_keys=len(state.full_value_keys),
        unique_role_name_keys=len(state.role_name_keys),
        unique_role_id_keys=len(state.role_id_keys),
        unique_map_keys=len(state.app_role_map),
        pages_fetched=page_count,
        raw_label_objects_seen=state.raw_label_objects_seen,
        label_candidates_seen=state.label_candidates_seen,
        approle_candidates_seen=state.approle_candidates_seen,
        approle_duplicate_label_id_candidates=max(0, state.approle_candidates_seen - len(state.label_ids_seen)),
        approle_duplicate_full_value_candidates=max(0, state.approle_candidates_seen - len(state.full_value_keys)),
        role_id_extractions_seen=state.role_id_extractions_seen,
        role_id_duplicate_candidates=max(0, state.role_id_extractions_seen - len(state.role_id_keys)),
        role_name_extractions_seen=state.role_name_extractions_seen,
        role_name_duplicate_candidates=max(0, state.role_name_extractions_seen - len(state.role_name_keys)),
        top_repeated_full_values=top_repeated_full_values,
    )


def fetch_approle_map_pages(
    config: GuardicoreConfig,
    endpoint: str,
    headers: dict[str, str],
    base_params: JsonDict,
    error_cls: type[Exception],
) -> tuple[dict[str, list[str]], AppRoleMapStats]:
    state = AppRoleMapBuildState(
        app_role_map={},
        full_value_keys=set(),
        role_name_keys=set(),
        role_id_keys=set(),
        label_ids_seen=set(),
        approle_full_value_counter=Counter(),
    )
    offset = 0
    page_count = 0
    stagnant_pages = 0

    with requests.Session() as session:
        apply_ssl_settings(session, config.verify_ssl)
        session.headers.update(headers)
        while True:
            page_count += 1
            if page_count > MAX_GUARDICORE_LABEL_PAGES:
                raise error_cls(
                    "Guardicore label query exceeded maximum page limit; aborting to prevent endless pagination loop."
                )
            previous_unique_label_count = len(state.label_ids_seen)
            params = build_guardicore_label_query_params(base_params, offset)
            result_obj = fetch_guardicore_label_query_page(session, endpoint, params, config.timeout_seconds, error_cls)
            update_approle_map_state(state, parse_existing_labels(result_obj))
            result, objects = extract_page_objects(result_obj)
            if result is None or not objects:
                break
            stagnant_pages = stagnant_pages + 1 if len(state.label_ids_seen) == previous_unique_label_count else 0
            if stagnant_pages >= MAX_STAGNANT_PAGES:
                break
            progress = determine_page_progress(result, objects, offset)
            if not progress.should_continue:
                break
            offset = progress.next_offset

    return state.app_role_map, build_approle_map_stats(state, page_count)


def fetch_guardicore_approle_map(
    config: GuardicoreConfig, error_cls: type[Exception]
) -> tuple[dict[str, list[str]], AppRoleMapStats]:
    """
    Read the AppRole and NetworkArea labels of Guardicore and map their full values, role names and role ids to label ids.

    Failures of the label query raise error_cls.
    """
    endpoint = config.base_url.rstrip("/") + DEFAULT_GUARDICORE_LABELS_LIST_ENDPOINT
    headers = {
        "Authorization": f"Bearer {config.token}",
        "Content-Type": HTTP_CONTENT_TYPE_JSON,
    }
    base_params: JsonDict = {
        "fields": "id,key,value,dynamic_criteria",
        "max_results": GUARDICORE_LABELS_PAGE_SIZE,
        "limit": GUARDICORE_LABELS_PAGE_SIZE,
    }
    return fetch_approle_map_pages(config, endpoint, headers, base_params, error_cls)
