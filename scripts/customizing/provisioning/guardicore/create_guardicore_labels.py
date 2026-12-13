#!/usr/bin/python3
"""Create Guardicore labels from FWO GraphQL data."""

from __future__ import annotations

import argparse
import json
import logging
import sys
from collections import Counter
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any, cast

if TYPE_CHECKING:
    from collections.abc import Iterable

import requests

try:
    from scripts.customizing.provisioning.guardicore.guardicore_lib import (
        HTTP_CONTENT_TYPE_JSON,
        FwoConfig,
        GuardicoreConfig,
        JsonDict,
        JsonList,
        add_secret_argument,
        apply_ssl_settings,
        build_policy_label_value,
        extract_label_items,
        login_fwo,
        login_guardicore,
        resolve_fwo_client_identity,
        resolve_secret_argument,
        resolve_ssl_verification_settings,
        run_graphql_query,
    )
except ModuleNotFoundError:
    from guardicore_lib import (  # type: ignore[import-not-found]
        HTTP_CONTENT_TYPE_JSON,
        FwoConfig,
        GuardicoreConfig,
        JsonDict,
        JsonList,
        add_secret_argument,
        apply_ssl_settings,
        build_policy_label_value,
        extract_label_items,
        login_fwo,
        login_guardicore,
        resolve_fwo_client_identity,
        resolve_secret_argument,
        resolve_ssl_verification_settings,
        run_graphql_query,
    )

DEFAULT_GUARDICORE_API_V4_BASE_ENDPOINT: str = "/api/v4.0/"
DEFAULT_GUARDICORE_LABELS_BULK_ENDPOINT: str = f"{DEFAULT_GUARDICORE_API_V4_BASE_ENDPOINT}labels/bulk"
DEFAULT_GUARDICORE_LABELS_LIST_ENDPOINT: str = f"{DEFAULT_GUARDICORE_API_V4_BASE_ENDPOINT}labels"
DEFAULT_GUARDICORE_LABELS_LIST_FIELDS: str = "id,key,value,dynamic_criteria"
DEFAULT_GUARDICORE_LABELS_PAGE_SIZE: int = 1000
DEFAULT_GUARDICORE_FIELD: str = "numeric_ip_addresses"
DEFAULT_GUARDICORE_KEY_APPZONE: str = "AppZone"
DEFAULT_GUARDICORE_KEY_APPROLE: str = "AppRole"
DEFAULT_GUARDICORE_KEY_NETWORKAREA: str = "NetworkArea"
DEFAULT_GROUP_TYPE_APPROLE: int = 20
DEFAULT_GROUP_TYPE_APPZONE: int = 21
DEFAULT_GROUP_TYPE_AREA: int = 23


def parse_app_ids(value: str) -> list[str]:
    """Parse and validate a JSON array of app IDs."""
    try:
        parsed = json.loads(value)
    except json.JSONDecodeError as exc:
        raise argparse.ArgumentTypeError('--app-ids must be valid JSON, e.g. ["APP-1234", "APP-2345"]') from exc

    if not isinstance(parsed, list):
        raise argparse.ArgumentTypeError("--app-ids must be a JSON array of strings")

    parsed_list = cast("list[object]", parsed)
    app_ids: list[str] = []
    for item in parsed_list:
        if not isinstance(item, str):
            raise argparse.ArgumentTypeError("--app-ids must be a JSON array of strings")
        app_ids.append(item)
    return app_ids


def parse_group_types(value: str) -> list[int]:
    """Parse and validate a JSON array of group types."""
    try:
        parsed = json.loads(value)
    except json.JSONDecodeError as exc:
        raise argparse.ArgumentTypeError("--include-group-types must be valid JSON, e.g. [20, 21]") from exc

    if not isinstance(parsed, list):
        raise argparse.ArgumentTypeError("--include-group-types must be a JSON array of integers")

    parsed_list = cast("list[object]", parsed)
    group_types: list[int] = []
    for item in parsed_list:
        if not isinstance(item, int):
            raise argparse.ArgumentTypeError("--include-group-types must be a JSON array of integers")
        group_types.append(item)

    if not group_types:
        raise argparse.ArgumentTypeError("--include-group-types must include at least one group type")

    return group_types


def build_graphql_query(include_common_services: bool, filter_by_app_ids: bool) -> str:
    """Build GraphQL query with explicit variables and hard-coded filter structure."""
    app_id_clause = "{ app_id_external: { _in: $appIds } }" if filter_by_app_ids else ""
    base_and_clauses = "{ nwgroups: { group_type: { _in: $groupTypes } } }"
    if app_id_clause:
        base_and_clauses += f", {app_id_clause}"

    where_clause = "{ _and: [" + base_and_clauses + "] }"
    if include_common_services:
        where_clause = "{ _or: [{ _and: [" + base_and_clauses + "] }, { common_service_possible: { _eq: true } }] }"

    query = """
query getARsAndAZs($groupTypes: [Int!]!__APPIDS_DECL__) {
  owner(where: __WHERE_CLAUSE__) {
    app_id_external
    name
    common_service_possible
    nwgroups(where: { is_deleted: { _eq: false } }) {
      name
      id_string
      app_id
      group_type
      nwobject_nwgroups(where: { owner_network: { is_deleted: { _eq: false } } }) {
        owner_network {
          name
          ip
          ip_end
        }
      }
    }
  }
}
""".strip()
    app_ids_decl = ", $appIds: [String!]" if filter_by_app_ids else ""
    return query.replace("__APPIDS_DECL__", app_ids_decl).replace("__WHERE_CLAUSE__", where_clause)


def build_ownerless_areas_graphql_query() -> str:
    return """
query getOwnerlessAreas {
  modelling_nwgroup(
    where: {
      group_type: { _eq: 23 },
      is_deleted: { _eq: false },
      app_id: { _is_null: true }
    }
  ) {
    name
    id_string
    app_id
    group_type
    nwobject_nwgroups(where: { owner_network: { is_deleted: { _eq: false } } }) {
      owner_network {
        name
        ip
        ip_end
      }
    }
  }
}
""".strip()


def build_graphql_variables(
    app_ids: list[str] | None = None,
    include_group_types: list[int] | None = None,
) -> JsonDict:
    """Build GraphQL variables for explicit query parameters."""
    group_types = (
        include_group_types
        if include_group_types is not None
        else [DEFAULT_GROUP_TYPE_APPROLE, DEFAULT_GROUP_TYPE_APPZONE, DEFAULT_GROUP_TYPE_AREA]
    )
    variables: JsonDict = {"groupTypes": group_types}
    if app_ids is not None:
        variables["appIds"] = app_ids
    return variables


class GuardicoreProvisioningError(Exception):
    """Raised when Guardicore provisioning fails."""


@dataclass(frozen=True)
class Criteria:
    field: str
    op: str
    argument: str


@dataclass(frozen=True)
class LabelItem:
    key: str
    value: str
    criteria: list[Criteria]


def parse_args() -> argparse.Namespace:  # pragma: no cover
    parser = argparse.ArgumentParser(description="Create Guardicore labels from FWO GraphQL output")
    parser.add_argument("--fwo-graphql-url", required=True, help="Hasura GraphQL endpoint URL")
    add_secret_argument(parser, "--fwo-jwt", "FWO_JWT", "JWT for FWO GraphQL calls (skips login if provided)")
    parser.add_argument("--fwo-user", help="FWO username (used if --fwo-jwt not provided)")
    add_secret_argument(parser, "--fwo-password", "FWO_PASSWORD", "FWO password (used if --fwo-jwt not provided)")
    parser.add_argument("--fwo-middleware-url", help="FWO middleware base URL for login")
    parser.add_argument("--fwo-role", default="reporter", help="Hasura role for the GraphQL call")
    parser.add_argument(
        "--guardicore-url",
        required=True,
        help="Guardicore base URL, e.g. https://x.y.z",
    )
    parser.add_argument("--guardicore-user", required=True, help="Guardicore username")
    add_secret_argument(parser, "--guardicore-password", "GUARDICORE_PASSWORD", "Guardicore password")
    parser.add_argument(
        "--guardicore-ca-cert",
        help="Path to a CA bundle for the Guardicore API (useful for self-signed certs)",
    )
    parser.add_argument(
        "--guardicore-insecure",
        action="store_true",
        help="Disable SSL verification for Guardicore API calls only (not recommended)",
    )
    parser.add_argument(
        "--batch-size",
        type=int,
        default=100,
        help="Number of labels per Guardicore bulk call",
    )
    parser.add_argument(
        "-a",
        "--app-ids",
        type=parse_app_ids,
        help='Optional JSON array of app-ids to filter, e.g. ["APP-1234","APP-2345"]',
    )
    parser.add_argument(
        "--include-common-services",
        action="store_true",
        help="Include labels belonging to owners with common_service_possible=true",
    )
    parser.add_argument(
        "--include-group-types",
        type=parse_group_types,
        default=[DEFAULT_GROUP_TYPE_APPROLE, DEFAULT_GROUP_TYPE_APPZONE, DEFAULT_GROUP_TYPE_AREA],
        help="JSON array of group types to include, e.g. [20,21,23] (default: [20,21,23])",
    )
    parser.add_argument("--include-empty", action="store_true", help="Include labels with no criteria")
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Print payload instead of calling Guardicore",
    )
    parser.add_argument(
        "--fwo-ca-cert",
        help="Path to a CA bundle for the FWO API (useful for self-signed certs)",
    )
    parser.add_argument("--fwo-client-cert", help="Path to the client certificate for FWO API calls")
    parser.add_argument("--fwo-client-key", help="Path to the client private key for FWO API calls")
    parser.add_argument(
        "--fwo-insecure",
        action="store_true",
        help="Disable SSL verification for FWO API calls only (not recommended)",
    )
    parser.add_argument(
        "--insecure",
        action="store_true",
        help="Disable SSL verification (not recommended)",
    )
    parser.add_argument("--timeout", type=int, default=60, help="HTTP timeout in seconds")
    return parser.parse_args()


def resolve_secret_arguments(args: argparse.Namespace) -> None:
    """Read the secrets from their files, environment variables or a prompt when not given on the command line."""
    fwo_jwt = resolve_secret_argument(args, "--fwo-jwt", "FWO_JWT")
    resolve_secret_argument(args, "--fwo-password", "FWO_PASSWORD", None if fwo_jwt else "FWO password: ")
    resolve_secret_argument(args, "--guardicore-password", "GUARDICORE_PASSWORD", "Guardicore password: ")


def require_login_fields(args: argparse.Namespace) -> None:
    if args.fwo_jwt:
        return
    missing: list[str] = []
    if not args.fwo_user:
        missing.append("--fwo-user")
    if not args.fwo_password:
        missing.append("--fwo-password")
    if not args.fwo_middleware_url:
        missing.append("--fwo-middleware-url")
    if missing:
        raise GuardicoreProvisioningError("Missing arguments for login: " + ", ".join(missing))


def require_guardicore_fields(args: argparse.Namespace) -> None:
    missing: list[str] = []
    if not args.guardicore_user:
        missing.append("--guardicore-user")
    if not args.guardicore_password:
        missing.append("--guardicore-password")
    if missing:
        raise GuardicoreProvisioningError("Missing arguments for Guardicore login: " + ", ".join(missing))


def normalize_ip(value: str) -> str:
    return value.split("/", maxsplit=1)[0]


def criteria_from_network(ip: str | None, ip_end: str | None) -> Criteria | None:
    if not ip or not ip_end:
        return None
    if ip == ip_end:
        return Criteria(field=DEFAULT_GUARDICORE_FIELD, op="SUBNET", argument=ip)
    return Criteria(
        field=DEFAULT_GUARDICORE_FIELD,
        op="RANGE",
        argument=f"{normalize_ip(ip)}-{normalize_ip(ip_end)}",
    )


def label_key_from_id(id_string: str) -> str | None:
    if id_string.startswith("AZ"):
        return DEFAULT_GUARDICORE_KEY_APPZONE
    if id_string.startswith("NA"):
        return DEFAULT_GUARDICORE_KEY_NETWORKAREA
    if id_string.startswith("AR"):
        return DEFAULT_GUARDICORE_KEY_APPROLE
    return None


def label_key_from_group(nwgroup: JsonDict) -> str | None:
    id_string = nwgroup.get("id_string")
    if isinstance(id_string, str):
        id_based_key = label_key_from_id(id_string)
        if id_based_key == DEFAULT_GUARDICORE_KEY_NETWORKAREA:
            return id_based_key

    group_type = nwgroup.get("group_type")
    if group_type == DEFAULT_GROUP_TYPE_APPROLE:
        return DEFAULT_GUARDICORE_KEY_APPROLE
    if group_type == DEFAULT_GROUP_TYPE_APPZONE:
        return DEFAULT_GUARDICORE_KEY_APPZONE
    if group_type == DEFAULT_GROUP_TYPE_AREA:
        return DEFAULT_GUARDICORE_KEY_NETWORKAREA
    return label_key_from_id(str(nwgroup.get("id_string")))


def extract_criteria(nwgroup: JsonDict) -> list[Criteria]:
    criteria_set: dict[tuple[str, str, str], Criteria] = {}
    for nwobject in nwgroup.get("nwobject_nwgroups", []):
        owner_network = nwobject.get("owner_network", {})
        criteria = criteria_from_network(owner_network.get("ip"), owner_network.get("ip_end"))
        if not criteria:
            continue
        criteria_set[(criteria.field, criteria.op, criteria.argument)] = criteria
    return list(criteria_set.values())


def build_label_from_group(owner: JsonDict, nwgroup: JsonDict, include_empty: bool) -> LabelItem | None:
    id_string = build_policy_label_value(owner, nwgroup)
    if id_string is None:
        return None
    key = label_key_from_group(nwgroup)
    if not key:
        return None
    criteria_list = extract_criteria(nwgroup)
    # AppRole and NetworkArea labels are required for policy rule mapping, even when they currently have no criteria.
    should_include_empty = include_empty or key in {
        DEFAULT_GUARDICORE_KEY_APPROLE,
        DEFAULT_GUARDICORE_KEY_NETWORKAREA,
    }
    if not criteria_list and not should_include_empty:
        return None
    return LabelItem(key=key, value=id_string, criteria=criteria_list)


def build_labels_from_response(
    response: JsonDict,
    include_empty: bool = False,
) -> list[LabelItem]:
    owners: list[JsonDict] = response.get("data", {}).get("owner", [])
    labels: list[LabelItem] = []

    for owner in owners:
        for nwgroup in owner.get("nwgroups", []):
            label = build_label_from_group(owner, nwgroup, include_empty)
            if label:
                labels.append(label)

    return labels


def build_labels_from_ownerless_areas_response(
    response: JsonDict,
    include_empty: bool = False,
) -> list[LabelItem]:
    nwgroups_obj = response.get("data", {}).get("modelling_nwgroup", [])
    if not isinstance(nwgroups_obj, list):
        return []

    labels: list[LabelItem] = []
    nwgroups = cast("JsonList", nwgroups_obj)
    for nwgroup_obj in nwgroups:
        if not isinstance(nwgroup_obj, dict):
            continue
        nwgroup = cast("JsonDict", nwgroup_obj)
        label = build_label_from_group({}, nwgroup, include_empty)
        if label:
            labels.append(label)
    return labels


def count_group_types_from_response(response: JsonDict) -> Counter[int]:
    counts: Counter[int] = Counter()
    owners: list[JsonDict] = response.get("data", {}).get("owner", [])
    for owner in owners:
        for nwgroup in owner.get("nwgroups", []):
            group_type = nwgroup.get("group_type")
            if isinstance(group_type, int):
                counts[group_type] += 1
    return counts


def count_group_types_from_ownerless_areas_response(response: JsonDict) -> Counter[int]:
    counts: Counter[int] = Counter()
    nwgroups_obj: Any = response.get("data", {}).get("modelling_nwgroup", [])
    if not isinstance(nwgroups_obj, list):
        return counts
    for nwgroup_obj in cast("JsonList", nwgroups_obj):
        if not isinstance(nwgroup_obj, dict):
            continue
        nwgroup = cast("JsonDict", nwgroup_obj)
        group_type = nwgroup.get("group_type")
        if isinstance(group_type, int):
            counts[group_type] += 1
    return counts


def count_labels_by_key(labels: list[LabelItem]) -> Counter[str]:
    return Counter(label.key for label in labels)


def count_existing_pairs_by_key(existing_pairs: set[tuple[str, str]]) -> Counter[str]:
    return Counter(key.strip() for key, _ in existing_pairs)


def chunked(items: list[LabelItem], batch_size: int) -> Iterable[list[LabelItem]]:
    for i in range(0, len(items), batch_size):
        yield items[i : i + batch_size]


def to_guardicore_payload(items: list[LabelItem]) -> list[JsonDict]:
    return [
        {
            "key": item.key,
            "value": item.value,
            "criteria": [
                {
                    "field": criteria.field,
                    "op": criteria.op,
                    "argument": criteria.argument,
                }
                for criteria in item.criteria
            ],
        }
        for item in items
    ]


def deduplicate_labels(labels: list[LabelItem]) -> list[LabelItem]:
    unique_labels: list[LabelItem] = []
    seen_pairs: set[tuple[str, str]] = set()
    for label in labels:
        pair = (label.key.strip(), label.value.strip())
        if pair in seen_pairs:
            continue
        seen_pairs.add(pair)
        unique_labels.append(label)
    return unique_labels


def _extract_nested_label_pair(label_item: JsonDict) -> tuple[Any, Any]:
    nested_label_value = label_item.get("label")
    if not isinstance(nested_label_value, dict):
        return None, None
    nested_label = cast("JsonDict", nested_label_value)
    return nested_label.get("key"), nested_label.get("value")


def parse_existing_label_pairs(payload: Any) -> set[tuple[str, str]]:
    """Extract existing key/value pairs from Guardicore label list responses."""
    label_items = extract_label_items(payload)

    existing_pairs: set[tuple[str, str]] = set()
    for label_item in label_items:
        key = label_item.get("key")
        value = label_item.get("value")
        if not isinstance(key, str) or not isinstance(value, str):
            key, value = _extract_nested_label_pair(label_item)
        if isinstance(key, str) and isinstance(value, str):
            existing_pairs.add((key.strip(), value.strip()))
    return existing_pairs


def _extract_label_result_page(result: Any) -> tuple[JsonDict | None, list[JsonDict]]:
    if not isinstance(result, dict):
        return None, []
    result_dict = cast("JsonDict", result)
    objects_value = result_dict.get("objects")
    if not isinstance(objects_value, list):
        return result_dict, []
    objects_list = cast("JsonList", objects_value)
    objects = [cast("JsonDict", obj) for obj in objects_list if isinstance(obj, dict)]
    return result_dict, objects


def _has_next_label_page(result_dict: JsonDict, object_count: int, offset: int) -> bool:
    # the API v4 documents "total"; the label list of Centra also returns the older "total_count"
    total = result_dict.get("total", result_dict.get("total_count"))
    next_offset = offset + object_count
    if isinstance(total, int):
        return next_offset < total
    return object_count >= DEFAULT_GUARDICORE_LABELS_PAGE_SIZE


def fetch_existing_guardicore_labels(config: GuardicoreConfig) -> set[tuple[str, str]]:
    """Return the key/value pairs of all labels in Guardicore."""
    return parse_existing_label_pairs(fetch_existing_guardicore_label_items(config))


def fetch_existing_guardicore_label_items(config: GuardicoreConfig) -> list[JsonDict]:
    """Return all labels in Guardicore, page by page, with their key, value and criteria."""
    headers = {
        "Authorization": f"Bearer {config.token}",
        "accept": HTTP_CONTENT_TYPE_JSON,
    }
    endpoint = config.base_url.rstrip("/") + DEFAULT_GUARDICORE_LABELS_LIST_ENDPOINT
    base_params = {
        "fields": DEFAULT_GUARDICORE_LABELS_LIST_FIELDS,
        "max_results": DEFAULT_GUARDICORE_LABELS_PAGE_SIZE,
        # Keep legacy alias for compatibility with older Guardicore releases.
        "limit": DEFAULT_GUARDICORE_LABELS_PAGE_SIZE,
    }
    label_items: list[JsonDict] = []
    offset = 0

    with requests.Session() as session:
        apply_ssl_settings(session, config.verify_ssl)
        session.headers.update(headers)
        while True:
            params = dict(base_params)
            params["start_at"] = offset
            # Keep legacy alias for compatibility with older Guardicore releases.
            params["offset"] = offset
            try:
                response = session.get(endpoint, params=params, timeout=config.timeout_seconds)
                response.raise_for_status()
            except requests.exceptions.RequestException as exc:
                raise GuardicoreProvisioningError(f"Guardicore label query failed: {exc}") from exc

            try:
                result = response.json()
            except ValueError as exc:
                raise GuardicoreProvisioningError("Guardicore label query response was not valid JSON.") from exc

            label_items.extend(extract_label_items(result))
            result_dict, objects = _extract_label_result_page(result)
            if result_dict is None or not objects:
                break

            if not _has_next_label_page(result_dict, len(objects), offset):
                break
            offset += len(objects)

    return label_items


def _criteria_from_guardicore(criteria_value: Any) -> frozenset[Criteria] | None:
    if not isinstance(criteria_value, list):
        return None
    criteria: set[Criteria] = set()
    for item in cast("JsonList", criteria_value):
        if not isinstance(item, dict):
            return None
        criteria_item = cast("JsonDict", item)
        field, op, argument = criteria_item.get("field"), criteria_item.get("op"), criteria_item.get("argument")
        if not (isinstance(field, str) and isinstance(op, str) and isinstance(argument, str)):
            return None
        criteria.add(Criteria(field=field, op=op, argument=argument))
    return frozenset(criteria)


def parse_existing_label_criteria(payload: Any) -> dict[tuple[str, str], frozenset[Criteria]]:
    """Return the criteria of each Guardicore label by key/value; labels without readable criteria are left out."""
    existing_criteria: dict[tuple[str, str], frozenset[Criteria]] = {}
    for label_item in extract_label_items(payload):
        nested_label = label_item.get("label")
        source: JsonDict = cast("JsonDict", nested_label) if isinstance(nested_label, dict) else label_item
        key, value = source.get("key"), source.get("value")
        criteria = _criteria_from_guardicore(source.get("dynamic_criteria"))
        if isinstance(key, str) and isinstance(value, str) and criteria is not None:
            existing_criteria[(key.strip(), value.strip())] = criteria
    return existing_criteria


def find_labels_with_changed_criteria(
    labels: list[LabelItem], existing_criteria: dict[tuple[str, str], frozenset[Criteria]]
) -> list[LabelItem]:
    """
    Return the labels that exist in Guardicore with other criteria than FWO has now.

    Such a label still matches IPs that were removed from the app role in FWO, so they keep its access.
    """
    changed: list[LabelItem] = []
    for label in labels:
        current = existing_criteria.get((label.key.strip(), label.value.strip()))
        if current is not None and current != frozenset(label.criteria):
            changed.append(label)
    return changed


def log_labels_with_changed_criteria(
    logger: logging.Logger,
    labels: list[LabelItem],
    existing_criteria: dict[tuple[str, str], frozenset[Criteria]],
) -> None:
    changed_labels = find_labels_with_changed_criteria(labels, existing_criteria)
    for label in changed_labels:
        current = existing_criteria[(label.key.strip(), label.value.strip())]
        logger.warning(
            "Guardicore label %s=%s differs from FWO: %s criteria only in Guardicore, %s only in FWO",
            label.key,
            label.value,
            len(current - frozenset(label.criteria)),
            len(frozenset(label.criteria) - current),
        )
    if changed_labels:
        logger.warning(
            "%s Guardicore label(s) have other criteria than FWO; update them in Guardicore, "
            "this script only creates missing labels.",
            len(changed_labels),
        )


def filter_missing_labels(labels: list[LabelItem], existing_pairs: set[tuple[str, str]]) -> list[LabelItem]:
    """Filter out labels that already exist in Guardicore by key/value."""
    return [label for label in labels if (label.key.strip(), label.value.strip()) not in existing_pairs]


def post_guardicore_labels(config: GuardicoreConfig, payload: list[JsonDict]) -> None:
    if not payload:
        return

    headers = {
        "Authorization": f"Bearer {config.token}",
        "Content-Type": HTTP_CONTENT_TYPE_JSON,
    }
    endpoint = config.base_url.rstrip("/") + DEFAULT_GUARDICORE_LABELS_BULK_ENDPOINT

    with requests.Session() as session:
        apply_ssl_settings(session, config.verify_ssl)
        session.headers.update(headers)
        try:
            response = session.post(endpoint, json=cast("Any", payload), timeout=config.timeout_seconds)
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise GuardicoreProvisioningError(f"Guardicore API call failed: {exc}") from exc
        try:
            result = response.json()
        except ValueError:
            # Some versions may return no/invalid JSON on success.
            return

        if isinstance(result, dict):
            result_dict = cast("JsonDict", result)
            for error_key in ["errors", "failed", "failed_items", "rejected", "invalid_labels"]:
                errors_value = result_dict.get(error_key)
                if isinstance(errors_value, list) and errors_value:
                    error_items = cast("JsonList", errors_value)
                    raise GuardicoreProvisioningError(
                        f"Guardicore bulk label call reported {len(error_items)} rejected item(s) in '{error_key}'."
                    )


def get_fwo_jwt(
    args: argparse.Namespace,
    fwo_verify: bool | str,
    client_identity: tuple[str, str] | None = None,
) -> str:
    if args.fwo_jwt:
        return args.fwo_jwt
    return login_fwo(
        args.fwo_user,
        args.fwo_password,
        args.fwo_middleware_url,
        fwo_verify,
        args.timeout,
        GuardicoreProvisioningError,
        client_identity,
    )


def fetch_labels_from_fwo(
    args: argparse.Namespace,
    jwt: str,
    fwo_verify: bool | str,
    client_identity: tuple[str, str] | None = None,
) -> tuple[list[LabelItem], Counter[int]]:
    fwo_config = FwoConfig(
        graphql_url=args.fwo_graphql_url,
        jwt=jwt,
        verify_ssl=fwo_verify,
        timeout_seconds=args.timeout,
        role=args.fwo_role,
        client_identity=client_identity,
    )
    response = run_graphql_query(
        fwo_config,
        build_graphql_query(
            include_common_services=args.include_common_services,
            filter_by_app_ids=args.app_ids is not None,
        ),
        build_graphql_variables(
            args.app_ids,
            include_group_types=args.include_group_types,
        ),
        GuardicoreProvisioningError,
    )
    labels = build_labels_from_response(response, include_empty=args.include_empty)
    group_type_counts = count_group_types_from_response(response)

    include_group_types = set(args.include_group_types)
    if DEFAULT_GROUP_TYPE_AREA in include_group_types:
        ownerless_area_response = run_graphql_query(
            fwo_config,
            build_ownerless_areas_graphql_query(),
            {},
            GuardicoreProvisioningError,
        )
        labels.extend(
            build_labels_from_ownerless_areas_response(ownerless_area_response, include_empty=args.include_empty)
        )
        group_type_counts.update(count_group_types_from_ownerless_areas_response(ownerless_area_response))

    return deduplicate_labels(labels), group_type_counts


def build_guardicore_config(args: argparse.Namespace, guardicore_verify: bool | str) -> GuardicoreConfig:
    return GuardicoreConfig(
        base_url=args.guardicore_url,
        token=login_guardicore(
            args.guardicore_user,
            args.guardicore_password,
            args.guardicore_url,
            guardicore_verify,
            args.timeout,
            GuardicoreProvisioningError,
        ),
        verify_ssl=guardicore_verify,
        timeout_seconds=args.timeout,
    )


def send_labels_in_batches(
    args: argparse.Namespace,
    labels_to_create: list[LabelItem],
    guardicore_config: GuardicoreConfig,
    logger: logging.Logger,
) -> tuple[int, Counter[str]]:
    total_sent = 0
    sent_by_key: Counter[str] = Counter()
    for batch in chunked(labels_to_create, args.batch_size):
        payload = to_guardicore_payload(batch)
        if args.dry_run:
            logger.info("Dry run payload: %s", json.dumps(payload, indent=2))
        else:
            post_guardicore_labels(guardicore_config, payload)
        total_sent += len(batch)
        sent_by_key.update(label.key for label in batch)
    return total_sent, sent_by_key


def main() -> int:  # pragma: no cover
    logging.basicConfig(level=logging.INFO, format="%(levelname)s: %(message)s")
    logger = logging.getLogger(__name__)
    args = parse_args()
    resolve_secret_arguments(args)

    try:
        require_login_fields(args)
        require_guardicore_fields(args)
        client_identity = resolve_fwo_client_identity(args, GuardicoreProvisioningError)
    # resolve_fwo_client_identity reads the local fworch.json, which raises
    # JSONDecodeError when that file is corrupt rather than pretending no client
    # identity is configured.
    except (GuardicoreProvisioningError, json.JSONDecodeError):
        logger.exception("Argument validation failed.")
        return 2

    try:
        fwo_verify, guardicore_verify = resolve_ssl_verification_settings(args)
        jwt = get_fwo_jwt(args, fwo_verify, client_identity)
        labels, fwo_group_type_counts = fetch_labels_from_fwo(args, jwt, fwo_verify, client_identity)
        built_by_key = count_labels_by_key(labels)
        logger.info(
            "FWO nwgroups summary: total=%s, type20=%s, type21=%s, type23=%s.",
            sum(fwo_group_type_counts.values()),
            fwo_group_type_counts.get(DEFAULT_GROUP_TYPE_APPROLE, 0),
            fwo_group_type_counts.get(DEFAULT_GROUP_TYPE_APPZONE, 0),
            fwo_group_type_counts.get(DEFAULT_GROUP_TYPE_AREA, 0),
        )
        logger.info(
            "Built labels summary: total=%s, AppRole=%s, AppZone=%s, NetworkArea=%s.",
            len(labels),
            built_by_key.get(DEFAULT_GUARDICORE_KEY_APPROLE, 0),
            built_by_key.get(DEFAULT_GUARDICORE_KEY_APPZONE, 0),
            built_by_key.get(DEFAULT_GUARDICORE_KEY_NETWORKAREA, 0),
        )

        if not labels:
            logger.info("No labels to send.")
            return 0

        guardicore_config = build_guardicore_config(args, guardicore_verify)
        existing_label_items = fetch_existing_guardicore_label_items(guardicore_config)
        existing_label_pairs = parse_existing_label_pairs(existing_label_items)
        log_labels_with_changed_criteria(logger, labels, parse_existing_label_criteria(existing_label_items))
        existing_by_key = count_existing_pairs_by_key(existing_label_pairs)
        logger.info(
            "Existing Guardicore labels summary: total_pairs=%s, AppRole=%s, AppZone=%s, NetworkArea=%s.",
            len(existing_label_pairs),
            existing_by_key.get(DEFAULT_GUARDICORE_KEY_APPROLE, 0),
            existing_by_key.get(DEFAULT_GUARDICORE_KEY_APPZONE, 0),
            existing_by_key.get(DEFAULT_GUARDICORE_KEY_NETWORKAREA, 0),
        )
        labels_to_create = filter_missing_labels(labels, existing_label_pairs)
        to_create_by_key = count_labels_by_key(labels_to_create)
        skipped_existing = len(labels) - len(labels_to_create)
        skipped_existing_approle = built_by_key.get(DEFAULT_GUARDICORE_KEY_APPROLE, 0) - to_create_by_key.get(
            DEFAULT_GUARDICORE_KEY_APPROLE, 0
        )
        logger.info(
            "To-create labels summary: total=%s, AppRole=%s, AppZone=%s, NetworkArea=%s, skipped_existing=%s, skipped_existing_approle=%s.",
            len(labels_to_create),
            to_create_by_key.get(DEFAULT_GUARDICORE_KEY_APPROLE, 0),
            to_create_by_key.get(DEFAULT_GUARDICORE_KEY_APPZONE, 0),
            to_create_by_key.get(DEFAULT_GUARDICORE_KEY_NETWORKAREA, 0),
            skipped_existing,
            skipped_existing_approle,
        )
        if not labels_to_create:
            logger.info("All %s labels already exist. Nothing to create.", len(labels))
            return 0

        total_sent, sent_by_key = send_labels_in_batches(args, labels_to_create, guardicore_config, logger)

        logger.info(
            "Processed %s label(s): created=%s, created_approle=%s, created_appzone=%s, created_networkarea=%s, skipped_existing=%s.",
            len(labels),
            total_sent,
            sent_by_key.get(DEFAULT_GUARDICORE_KEY_APPROLE, 0),
            sent_by_key.get(DEFAULT_GUARDICORE_KEY_APPZONE, 0),
            sent_by_key.get(DEFAULT_GUARDICORE_KEY_NETWORKAREA, 0),
            skipped_existing,
        )
        return 0

    except (GuardicoreProvisioningError, json.JSONDecodeError):
        logger.exception("Guardicore provisioning failed.")
        return 1


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
