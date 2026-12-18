#!/usr/bin/python3
"""Create Guardicore policy rules from FWO active connections."""

from __future__ import annotations

import argparse
import json
import logging
import re
import sys
from dataclasses import dataclass
from typing import Any, cast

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
        login_fwo,
        login_guardicore,
        resolve_fwo_client_identity,
        resolve_secret_argument,
        resolve_ssl_verification_settings,
        run_graphql_query,
    )
try:
    from scripts.customizing.provisioning.guardicore.guardicore_publish import (
        GuardicoreRevision,
        publish_guardicore_revision,
    )
except ModuleNotFoundError:
    from guardicore_publish import (  # type: ignore[import-not-found]
        GuardicoreRevision,
        publish_guardicore_revision,
    )
try:
    from scripts.customizing.provisioning.guardicore.guardicore_approle_map import (
        AppRoleMapStats,
        fetch_guardicore_approle_map,
    )
except ModuleNotFoundError:
    from guardicore_approle_map import (  # type: ignore[import-not-found]
        AppRoleMapStats,
        fetch_guardicore_approle_map,
    )
try:
    from scripts.customizing.provisioning.guardicore.guardicore_connection_data import (
        build_graphql_query,
        build_graphql_variables,
        collect_ports_and_protocols_by_protocol,
        extract_connection_policy_groups,
        extract_services,
        get_provisioning_skip_reason,
    )
except ModuleNotFoundError:
    from guardicore_connection_data import (  # type: ignore[import-not-found]
        build_graphql_query,
        build_graphql_variables,
        collect_ports_and_protocols_by_protocol,
        extract_connection_policy_groups,
        extract_services,
        get_provisioning_skip_reason,
    )

DEFAULT_GUARDICORE_API_V4_BASE_ENDPOINT: str = "/api/v4.0/"
DEFAULT_GUARDICORE_RULES_CREATE_ENDPOINT: str = f"{DEFAULT_GUARDICORE_API_V4_BASE_ENDPOINT}visibility/policy/rules"
DEFAULT_FWO_ROLE: str = "reporter"
DEFAULT_TIMEOUT_SECONDS: int = 60


class GuardicoreRuleProvisioningError(Exception):
    """Raised when provisioning Guardicore rules fails."""


@dataclass(frozen=True)
class RuleBuildResult:
    payloads: list[JsonDict]
    skip_reason: str | None


@dataclass(frozen=True)
class AppRoleResolution:
    label_ids: list[str]
    missing_labels: list[str]
    ambiguous_labels: list[str]


def parse_app_ids(value: str) -> list[str]:
    """Parse and validate a JSON array of app IDs."""
    try:
        parsed = json.loads(value)
    except json.JSONDecodeError as exc:
        raise argparse.ArgumentTypeError('--app-ids must be valid JSON, e.g. ["APP-1234", "APP-2345"]') from exc

    if not isinstance(parsed, list):
        raise argparse.ArgumentTypeError("--app-ids must be a JSON array of strings")

    app_ids: list[str] = []
    for item in cast("list[object]", parsed):
        if not isinstance(item, str):
            raise argparse.ArgumentTypeError("--app-ids must be a JSON array of strings")
        app_ids.append(item)

    if not app_ids:
        raise argparse.ArgumentTypeError("--app-ids must include at least one app id")

    return app_ids


def parse_args() -> argparse.Namespace:  # pragma: no cover
    parser = argparse.ArgumentParser(description="Create Guardicore rules from FWO active connections")
    parser.add_argument("--fwo-graphql-url", required=True, help="Hasura GraphQL endpoint URL")
    add_secret_argument(parser, "--fwo-jwt", "FWO_JWT", "JWT for FWO GraphQL calls (skips login if provided)")
    parser.add_argument("--fwo-user", help="FWO username (used if --fwo-jwt not provided)")
    add_secret_argument(parser, "--fwo-password", "FWO_PASSWORD", "FWO password (used if --fwo-jwt not provided)")
    parser.add_argument("--fwo-middleware-url", help="FWO middleware base URL for login")
    parser.add_argument("--fwo-role", default=DEFAULT_FWO_ROLE, help="Hasura role for the GraphQL call")
    parser.add_argument(
        "--app-ids",
        type=parse_app_ids,
        help='Optional JSON array of external app IDs used to filter connections, e.g. ["APP-1234","APP-2345"]',
    )
    parser.add_argument(
        "--guardicore-url",
        required=True,
        help="Guardicore base URL, e.g. https://x.y.z",
    )
    add_secret_argument(parser, "--guardicore-token", "GUARDICORE_TOKEN", "Bearer token for Guardicore API")
    parser.add_argument("--guardicore-user", help="Guardicore username (used if --guardicore-token not provided)")
    add_secret_argument(
        parser,
        "--guardicore-password",
        "GUARDICORE_PASSWORD",
        "Guardicore password (used if --guardicore-token not provided)",
    )
    parser.add_argument(
        "--default-ip-protocol",
        default="TCP",
        help="Fallback ip protocol if no service protocol can be derived",
    )
    parser.add_argument(
        "--section-position",
        default="ALLOW",
        help="Guardicore section_position value",
    )
    parser.add_argument(
        "--action",
        default="ALLOW",
        help="Guardicore action value",
    )
    parser.add_argument(
        "--include-unrequested",
        action="store_true",
        help="Also provision connections that were not requested on the firewalls through the FWO workflow",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Print generated payloads instead of calling Guardicore",
    )
    parser.add_argument(
        "--publish-comments",
        default="published rules by NeMo",
        help="Comment sent when publishing created rulesets",
    )
    parser.add_argument(
        "--fwo-ca-cert",
        help="Path to a CA bundle for FWO API calls",
    )
    parser.add_argument("--fwo-client-cert", help="Path to the client certificate for FWO API calls")
    parser.add_argument("--fwo-client-key", help="Path to the client private key for FWO API calls")
    parser.add_argument(
        "--guardicore-ca-cert",
        help="Path to a CA bundle for Guardicore API calls",
    )
    parser.add_argument(
        "--fwo-insecure",
        action="store_true",
        help="Disable SSL verification for FWO API calls only",
    )
    parser.add_argument(
        "--guardicore-insecure",
        action="store_true",
        help="Disable SSL verification for Guardicore API calls only",
    )
    parser.add_argument(
        "--insecure",
        action="store_true",
        help="Disable SSL verification for both endpoints",
    )
    parser.add_argument("--timeout", type=int, default=DEFAULT_TIMEOUT_SECONDS, help="HTTP timeout in seconds")
    return parser.parse_args()


def resolve_secret_arguments(args: argparse.Namespace) -> None:
    """Read the secrets from their files, environment variables or a prompt when not given on the command line."""
    fwo_jwt = resolve_secret_argument(args, "--fwo-jwt", "FWO_JWT")
    resolve_secret_argument(args, "--fwo-password", "FWO_PASSWORD", None if fwo_jwt else "FWO password: ")
    guardicore_token = resolve_secret_argument(args, "--guardicore-token", "GUARDICORE_TOKEN")
    guardicore_prompt = None if guardicore_token else "Guardicore password: "
    resolve_secret_argument(args, "--guardicore-password", "GUARDICORE_PASSWORD", guardicore_prompt)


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
        raise GuardicoreRuleProvisioningError("Missing arguments for FWO login: " + ", ".join(missing))


def require_guardicore_fields(args: argparse.Namespace) -> None:
    if args.guardicore_token:
        return
    missing: list[str] = []
    if not args.guardicore_user:
        missing.append("--guardicore-user")
    if not args.guardicore_password:
        missing.append("--guardicore-password")
    if missing:
        raise GuardicoreRuleProvisioningError("Missing arguments for Guardicore auth: " + ", ".join(missing))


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
        GuardicoreRuleProvisioningError,
        client_identity,
    )


def get_guardicore_token(args: argparse.Namespace, guardicore_verify: bool | str) -> str:
    if args.guardicore_token:
        return args.guardicore_token
    return login_guardicore(
        args.guardicore_user,
        args.guardicore_password,
        args.guardicore_url,
        guardicore_verify,
        args.timeout,
        GuardicoreRuleProvisioningError,
    )


def fetch_connections_from_fwo(
    fwo_config: FwoConfig,
    app_ids: list[str] | None,
) -> list[JsonDict]:
    result = run_graphql_query(
        fwo_config,
        build_graphql_query(filter_by_app_ids=app_ids is not None),
        build_graphql_variables(app_ids),
        GuardicoreRuleProvisioningError,
    )
    data_obj = result.get("data")
    if not isinstance(data_obj, dict):
        return []
    data = cast("JsonDict", data_obj)
    modelling_connections_obj = data.get("modelling_connection")
    if not isinstance(modelling_connections_obj, list):
        return []
    modelling_connections = cast("JsonList", modelling_connections_obj)
    return [cast("JsonDict", item) for item in modelling_connections if isinstance(item, dict)]


def format_approle_identifier(name: Any, id_string: Any) -> str | None:
    name_text = name.strip() if isinstance(name, str) else ""
    id_text = id_string.strip() if isinstance(id_string, str) else ""
    if name_text and id_text:
        return f"{name_text} ({id_text})"
    if name_text:
        return name_text
    if id_text:
        return f"(id: {id_text})"
    return None


def collect_approle_identifiers(connection_approles: list[JsonDict]) -> list[str]:
    identifiers: set[str] = set()
    for connection_approle in connection_approles:
        nwgroup = connection_approle.get("nwgroup")
        if not isinstance(nwgroup, dict):
            continue
        nwgroup_dict = cast("JsonDict", nwgroup)
        identifier = format_approle_identifier(nwgroup_dict.get("name"), nwgroup_dict.get("id_string"))
        if identifier:
            identifiers.add(identifier)
    return sorted(identifiers)


def build_missing_approle_warning_details(connection: JsonDict) -> str:
    source_approles = extract_connection_policy_groups(connection, "source")
    destination_approles = extract_connection_policy_groups(connection, "destination")

    source_identifiers = collect_approle_identifiers(source_approles)
    destination_identifiers = collect_approle_identifiers(destination_approles)
    connection_json = json.dumps(connection, sort_keys=True, ensure_ascii=True)
    return (
        f"all_source_approles={source_identifiers}, "
        f"all_destination_approles={destination_identifiers}, "
        f"connection={connection_json}"
    )


def resolve_approle_labels(
    connection_approles: list[JsonDict],
    approle_id_map: dict[str, list[str]],
) -> AppRoleResolution:
    """
    Return the Guardicore label ids of the given AppRoles and NetworkAreas of a connection.

    A group is found only by the full label value built from its owner, name and id string (see
    build_policy_label_value), never by its name or id string alone: these are free text of the modellers and could
    equal those of another application. Groups without label are listed as missing, groups whose value names more than
    one label as ambiguous.
    """
    label_ids: set[str] = set()
    missing_labels: set[str] = set()
    ambiguous_labels: set[str] = set()

    for connection_approle in connection_approles:
        nwgroup = connection_approle.get("nwgroup")
        if not isinstance(nwgroup, dict):
            continue
        nwgroup_dict = cast("JsonDict", nwgroup)
        label_value = build_policy_label_value(nwgroup_dict.get("owner"), nwgroup_dict)
        matched_label_ids: set[str] = set(approle_id_map.get(label_value, [])) if label_value else set()
        if len(matched_label_ids) == 1:
            label_ids.update(matched_label_ids)
        elif matched_label_ids:
            ambiguous_labels.add(cast("str", label_value))
        else:
            identifier = label_value or format_approle_identifier(
                nwgroup_dict.get("name"), nwgroup_dict.get("id_string")
            )
            if identifier:
                missing_labels.add(identifier)

    return AppRoleResolution(
        label_ids=sorted(label_ids),
        missing_labels=sorted(missing_labels),
        ambiguous_labels=sorted(ambiguous_labels),
    )


def to_guardicore_or_labels(label_ids: list[str]) -> list[dict[str, list[str]]]:
    return [{"and_labels": [label_id]} for label_id in label_ids]


def strip_app_id_prefix(app_id_external: str) -> str:
    app_id = app_id_external.strip()
    if not app_id:
        return ""
    first_digit_match = re.search(r"\d", app_id)
    if first_digit_match:
        return app_id[first_digit_match.start() :]
    return app_id


def build_guardicore_ruleset_name(connection: JsonDict) -> str:
    connection_id = connection.get("id")
    default_ruleset_name = f"FWOC{connection_id}"
    owner = connection.get("owner")
    if not isinstance(owner, dict):
        return default_ruleset_name

    owner_dict = cast("JsonDict", owner)
    app_id_external = owner_dict.get("app_id_external")
    if not isinstance(app_id_external, str) or not app_id_external.strip():
        return default_ruleset_name

    normalized_app_id = strip_app_id_prefix(app_id_external)
    if not normalized_app_id:
        return default_ruleset_name
    return f"FWOA{normalized_app_id} {default_ruleset_name}"


def build_rule_payload(
    connection: JsonDict,
    approle_id_map: dict[str, list[str]],
    default_ip_protocol: str,
    action: str,
    section_position: str,
) -> RuleBuildResult:
    source_approles = extract_connection_policy_groups(connection, "source")
    destination_approles = extract_connection_policy_groups(connection, "destination")

    source_resolution = resolve_approle_labels(
        source_approles,
        approle_id_map,
    )
    destination_resolution = resolve_approle_labels(
        destination_approles,
        approle_id_map,
    )

    source_ambiguous = source_resolution.ambiguous_labels
    destination_ambiguous = destination_resolution.ambiguous_labels
    if source_ambiguous or destination_ambiguous:
        return RuleBuildResult(
            payloads=[],
            skip_reason=(
                "ambiguous Guardicore AppRole/NetworkArea labels (more than one label with this value): "
                f"source={source_ambiguous}, destination={destination_ambiguous}"
            ),
        )

    source_missing = source_resolution.missing_labels
    destination_missing = destination_resolution.missing_labels
    if source_missing or destination_missing:
        return RuleBuildResult(
            payloads=[],
            skip_reason=(
                "missing Guardicore AppRole/NetworkArea labels: "
                f"source={source_missing}, destination={destination_missing}"
            ),
        )

    if not source_resolution.label_ids or not destination_resolution.label_ids:
        source_identifiers = collect_approle_identifiers(source_approles)
        destination_identifiers = collect_approle_identifiers(destination_approles)
        return RuleBuildResult(
            payloads=[],
            skip_reason=(
                "missing source/destination AppRole/NetworkArea labels: "
                f"source={source_identifiers}, destination={destination_identifiers}"
            ),
        )

    services = extract_services(connection)
    ports_by_protocol = collect_ports_and_protocols_by_protocol(services, default_ip_protocol)

    ruleset_name = build_guardicore_ruleset_name(connection)
    payloads: list[JsonDict] = []
    skipped_protocols: set[str] = set()
    for protocol, (ports, port_ranges) in ports_by_protocol.items():
        if protocol == "ESP":
            skipped_protocols.add(protocol)
            continue
        payload: JsonDict = {
            "ruleset_name": ruleset_name,
            "ip_protocols": [protocol],
            "action": action,
            "section_position": section_position,
            "source": {
                "labels": {
                    "or_labels": to_guardicore_or_labels(source_resolution.label_ids),
                }
            },
            "destination": {
                "labels": {
                    "or_labels": to_guardicore_or_labels(destination_resolution.label_ids),
                }
            },
        }
        if protocol != "ICMP":
            payload["ports"] = ports
            payload["port_ranges"] = port_ranges
        payloads.append(payload)
    if not payloads and skipped_protocols:
        return RuleBuildResult(
            payloads=[],
            skip_reason=f"unsupported Guardicore ip_protocols: {sorted(skipped_protocols)}",
        )
    return RuleBuildResult(payloads=payloads, skip_reason=None)


def post_guardicore_rule(config: GuardicoreConfig, payload: JsonDict) -> None:
    post_guardicore_json(
        config,
        DEFAULT_GUARDICORE_RULES_CREATE_ENDPOINT,
        payload,
        "Guardicore rule creation failed",
    )


def post_guardicore_json(
    config: GuardicoreConfig,
    endpoint_suffix: str,
    payload: JsonDict,
    error_message: str,
) -> Any:
    """Post a JSON payload and return the JSON answer, None for an answer that is no JSON."""
    endpoint = config.base_url.rstrip("/") + endpoint_suffix
    headers = {
        "Authorization": f"Bearer {config.token}",
        "Content-Type": HTTP_CONTENT_TYPE_JSON,
    }
    with requests.Session() as session:
        apply_ssl_settings(session, config.verify_ssl)
        session.headers.update(headers)
        try:
            response = session.post(endpoint, json=payload, timeout=config.timeout_seconds)
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise GuardicoreRuleProvisioningError(f"{error_message}: {exc}") from exc
    try:
        return response.json()
    except ValueError:
        return None


def build_revision_payload(rulesets: list[str], comments: str) -> JsonDict:
    """
    Return the body of a publish that only includes the given rulesets, with all their unpublished changes (also those
    others made in the Centra UI), so that unpublished changes in other rulesets stay unpublished.
    """
    return {"comments": comments, "rulesets": rulesets}


def post_guardicore_revision(config: GuardicoreConfig, rulesets: list[str], comments: str) -> GuardicoreRevision | None:
    """
    Publish the given rulesets and return the new revision, None if nothing was published. A Centra that cannot
    publish single rulesets publishes all changes, if all of them lie in these rulesets (see guardicore_publish).
    """
    if not rulesets:
        return None
    return publish_guardicore_revision(config, rulesets, comments, GuardicoreRuleProvisioningError)


def build_runtime_configs(
    args: argparse.Namespace,
    fwo_verify: bool | str,
    guardicore_verify: bool | str,
    fwo_jwt: str,
    guardicore_token: str,
    client_identity: tuple[str, str] | None = None,
) -> tuple[FwoConfig, GuardicoreConfig]:
    return (
        FwoConfig(
            graphql_url=args.fwo_graphql_url,
            jwt=fwo_jwt,
            verify_ssl=fwo_verify,
            timeout_seconds=args.timeout,
            role=args.fwo_role,
            client_identity=client_identity,
        ),
        GuardicoreConfig(
            base_url=args.guardicore_url,
            token=guardicore_token,
            verify_ssl=guardicore_verify,
            timeout_seconds=args.timeout,
        ),
    )


def log_fetch_summary(logger: logging.Logger, connections: list[JsonDict], app_ids: list[str] | None) -> None:
    if app_ids is None:
        logger.info("Fetched %s FWO connections for all apps.", len(connections))
        return
    logger.info("Fetched %s filtered FWO connections.", len(connections))


def log_approle_map_stats(logger: logging.Logger, approle_map_stats: AppRoleMapStats) -> None:
    logger.info(
        "Fetched Guardicore AppRole/NetworkArea labels: total=%s, unique_label_ids=%s, full_value_keys=%s, "
        "role_name_keys=%s, role_id_keys=%s, total_map_keys=%s, pages_fetched=%s, "
        "raw_label_objects_seen=%s, label_candidates_seen=%s, approle_candidates_seen=%s.",
        approle_map_stats.total_approle_labels,
        approle_map_stats.unique_label_ids,
        approle_map_stats.unique_full_value_keys,
        approle_map_stats.unique_role_name_keys,
        approle_map_stats.unique_role_id_keys,
        approle_map_stats.unique_map_keys,
        approle_map_stats.pages_fetched,
        approle_map_stats.raw_label_objects_seen,
        approle_map_stats.label_candidates_seen,
        approle_map_stats.approle_candidates_seen,
    )
    logger.info(
        "Policy label map diagnostics: non_approle_candidates=%s, duplicate_label_id_candidates=%s, "
        "duplicate_full_value_candidates=%s, role_id_extractions=%s, duplicate_role_id_candidates=%s, "
        "role_name_extractions=%s, duplicate_role_name_candidates=%s.",
        max(0, approle_map_stats.label_candidates_seen - approle_map_stats.approle_candidates_seen),
        approle_map_stats.approle_duplicate_label_id_candidates,
        approle_map_stats.approle_duplicate_full_value_candidates,
        approle_map_stats.role_id_extractions_seen,
        approle_map_stats.role_id_duplicate_candidates,
        approle_map_stats.role_name_extractions_seen,
        approle_map_stats.role_name_duplicate_candidates,
    )
    if approle_map_stats.top_repeated_full_values:
        logger.info("Top repeated policy-label full values: %s", approle_map_stats.top_repeated_full_values)


def log_skipped_connection(logger: logging.Logger, connection: JsonDict, skip_reason: str | None) -> None:
    if skip_reason and "AppRole" in skip_reason:
        logger.warning(
            "Skipping connection id=%s name=%s: %s; %s",
            connection.get("id"),
            connection.get("name"),
            skip_reason,
            build_missing_approle_warning_details(connection),
        )
        return
    logger.warning(
        "Skipping connection id=%s name=%s: %s",
        connection.get("id"),
        connection.get("name"),
        skip_reason,
    )


def apply_rule_payloads(
    args: argparse.Namespace,
    logger: logging.Logger,
    guardicore_config: GuardicoreConfig,
    connection: JsonDict,
    payloads: list[JsonDict],
) -> set[str]:
    created_rulesets: set[str] = set()
    for payload in payloads:
        if args.dry_run:
            logger.info("Dry run payload for connection id=%s: %s", connection.get("id"), json.dumps(payload))
        else:
            post_guardicore_rule(guardicore_config, payload)
        ruleset_name = payload.get("ruleset_name")
        if isinstance(ruleset_name, str) and ruleset_name:
            created_rulesets.add(ruleset_name)
    return created_rulesets


def process_connections(
    args: argparse.Namespace,
    logger: logging.Logger,
    connections: list[JsonDict],
    approle_id_map: dict[str, list[str]],
    guardicore_config: GuardicoreConfig,
) -> tuple[int, int, list[str]]:
    created = 0
    skipped = 0
    created_rulesets: set[str] = set()
    for connection in connections:
        provisioning_skip_reason: str | None = get_provisioning_skip_reason(connection, args.include_unrequested)
        if provisioning_skip_reason:
            skipped += 1
            log_skipped_connection(logger, connection, provisioning_skip_reason)
            continue
        result = build_rule_payload(
            connection=connection,
            approle_id_map=approle_id_map,
            default_ip_protocol=args.default_ip_protocol,
            action=args.action,
            section_position=args.section_position,
        )
        if not result.payloads:
            skipped += 1
            log_skipped_connection(logger, connection, result.skip_reason)
            continue
        created_rulesets.update(apply_rule_payloads(args, logger, guardicore_config, connection, result.payloads))
        created += len(result.payloads)
    return created, skipped, sorted(created_rulesets)


def publish_revision_if_needed(
    args: argparse.Namespace,
    logger: logging.Logger,
    guardicore_config: GuardicoreConfig,
    rulesets: list[str],
) -> None:
    if args.dry_run:
        logger.info("Dry run publish payload: %s", json.dumps(build_revision_payload(rulesets, args.publish_comments)))
        return
    revision = post_guardicore_revision(guardicore_config, rulesets, args.publish_comments)
    if revision is None:
        return
    if revision.published_all_changes:
        logger.warning(
            "This Centra cannot publish single rulesets: published revision %s of all unpublished changes, "
            "which only the rulesets %s had.",
            revision.number,
            ", ".join(rulesets),
        )
        return
    logger.info("Published revision %s of the rulesets %s.", revision.number, ", ".join(rulesets))


def main() -> int:  # pragma: no cover
    logging.basicConfig(level=logging.INFO, format="%(levelname)s: %(message)s")
    logger = logging.getLogger(__name__)
    args = parse_args()
    resolve_secret_arguments(args)

    try:
        require_login_fields(args)
        require_guardicore_fields(args)
        client_identity = resolve_fwo_client_identity(args, GuardicoreRuleProvisioningError)
    # resolve_fwo_client_identity reads the local fworch.json, which raises
    # JSONDecodeError when that file is corrupt rather than pretending no client
    # identity is configured.
    except (GuardicoreRuleProvisioningError, json.JSONDecodeError):
        logger.exception("Argument validation failed.")
        return 2

    try:
        fwo_verify, guardicore_verify = resolve_ssl_verification_settings(args)
        fwo_jwt = get_fwo_jwt(args, fwo_verify, client_identity)
        guardicore_token = get_guardicore_token(args, guardicore_verify)
        fwo_config, guardicore_config = build_runtime_configs(
            args,
            fwo_verify,
            guardicore_verify,
            fwo_jwt,
            guardicore_token,
            client_identity,
        )
        connections = fetch_connections_from_fwo(fwo_config, app_ids=args.app_ids)
        log_fetch_summary(logger, connections, args.app_ids)
        approle_id_map, approle_map_stats = fetch_guardicore_approle_map(
            guardicore_config, GuardicoreRuleProvisioningError
        )
        log_approle_map_stats(logger, approle_map_stats)
        created, skipped, sorted_rulesets = process_connections(
            args,
            logger,
            connections,
            approle_id_map,
            guardicore_config,
        )
        publish_revision_if_needed(args, logger, guardicore_config, sorted_rulesets)
        logger.info("Done. Created %s rule(s), skipped %s connection(s).", created, skipped)
        return 0
    except (GuardicoreRuleProvisioningError, json.JSONDecodeError):
        logger.exception("Guardicore rule provisioning failed.")
        return 1


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
