"""Shared helpers for Guardicore provisioning scripts."""

from __future__ import annotations

import functools
import getpass
import json
import logging
import os
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any, TypeAlias, cast
from urllib.parse import urlparse

import requests
import urllib3

HTTP_CONTENT_TYPE_JSON: str = "application/json"
HTTP_OK: int = 200
DEFAULT_GUARDICORE_AUTH_ENDPOINT: str = "/api/v3.0/authenticate"
FWO_CONFIG_FILE: str = "/etc/fworch/fworch.json"
JsonDict: TypeAlias = dict[str, Any]
JsonList: TypeAlias = list[Any]


@dataclass(frozen=True)
class GuardicoreConfig:
    base_url: str
    token: str
    verify_ssl: bool | str
    timeout_seconds: int


@dataclass(frozen=True)
class FwoConfig:
    graphql_url: str
    jwt: str
    verify_ssl: bool | str
    timeout_seconds: int
    role: str
    client_identity: tuple[str, str] | None = None


def apply_ssl_settings(session: requests.Session, verify_setting: bool | str) -> None:
    session.verify = verify_setting
    if verify_setting is False:
        urllib3_module = cast("Any", urllib3)
        urllib3_exceptions = urllib3_module.exceptions
        disable_warnings = urllib3_module.disable_warnings
        insecure_warning = getattr(urllib3_exceptions, "InsecureRequestWarning", Warning)
        disable_warnings(insecure_warning)


@functools.lru_cache(maxsize=1)
def read_fwo_tls_config(fwo_config_filename: str) -> JsonDict:
    """
    Read the local FWO TLS paths, or return an empty mapping when there is no config file.

    These scripts also run against remote FWO installations, where there is no local
    fworch.json to read, so a missing file is not an error here. A file that exists but
    cannot be parsed is a real misconfiguration and is raised rather than silently
    degrading to "no client identity", which would surface as an opaque TLS failure.
    """
    try:
        with open(fwo_config_filename, encoding="utf-8") as config_file:
            return cast("JsonDict", json.load(config_file))
    except OSError:
        return {}


def load_fwo_client_identity(fwo_config_filename: str | None = None) -> tuple[str, str] | None:
    """Return the local FWO client certificate pair, which the API vhost requires."""
    config = read_fwo_tls_config(fwo_config_filename or FWO_CONFIG_FILE)
    certificate = config.get("tls_client_certificate")
    private_key = config.get("tls_client_private_key")
    if isinstance(certificate, str) and isinstance(private_key, str):
        return (certificate, private_key)
    return None


def load_fwo_ca_certificate(fwo_config_filename: str | None = None) -> str | None:
    """Return the internal CA bundle, which is absent from the system and certifi stores."""
    ca_certificate = read_fwo_tls_config(fwo_config_filename or FWO_CONFIG_FILE).get("tls_ca_certificate")
    return ca_certificate if isinstance(ca_certificate, str) else None


def apply_fwo_ssl_settings(
    session: requests.Session,
    verify_setting: bool | str,
    client_identity: tuple[str, str] | None = None,
) -> None:
    """Apply verification and present the configured FWO client identity."""
    apply_ssl_settings(session, verify_setting)
    effective_identity = client_identity or load_fwo_client_identity()
    if effective_identity is not None:
        session.cert = effective_identity


def resolve_fwo_client_identity(args: Any, error_cls: type[Exception]) -> tuple[str, str] | None:
    """Resolve a paired CLI or local client identity for an FWO GraphQL call."""
    certificate = getattr(args, "fwo_client_cert", None)
    private_key = getattr(args, "fwo_client_key", None)
    if bool(certificate) != bool(private_key):
        raise error_cls("--fwo-client-cert and --fwo-client-key must be provided together")

    client_identity = (certificate, private_key) if certificate and private_key else load_fwo_client_identity()
    graphql_url = getattr(args, "fwo_graphql_url", "")
    if urlparse(graphql_url).scheme.lower() == "https" and client_identity is None:
        raise error_cls(
            "The HTTPS FWO GraphQL endpoint requires a client identity. "
            "Provide --fwo-client-cert and --fwo-client-key when no local fworch.json is available."
        )
    return client_identity


def add_secret_argument(parser: Any, flag: str, env_var: str, description: str) -> None:
    """
    Add a secret option, its file variant and environment variable to an argparse parser.

    A secret on the command line is visible to every local user in the process list, so the plain option
    only stays for compatibility; FLAG-file (a file of mode 0600) or the environment variable is preferred.
    """
    parser.add_argument(flag, help=f"{description} (visible in the process list, prefer {flag}-file or {env_var})")
    parser.add_argument(f"{flag}-file", help=f"File holding the {description.lower()} (mode 0600)")


def resolve_secret_argument(args: Any, flag: str, env_var: str, prompt: str | None = None) -> str | None:
    """
    Resolve a secret added by add_secret_argument: command line, then file, then environment, then prompt.

    The resolved value is stored back in args, so the rest of the script reads it as before.
    """
    dest = flag.lstrip("-").replace("-", "_")
    value: str | None = getattr(args, dest, None)
    if value:
        logging.getLogger(__name__).warning(
            "%s on the command line is visible to other users in the process list, use %s-file or %s",
            flag,
            flag,
            env_var,
        )
    elif getattr(args, f"{dest}_file", None):
        lines = Path(getattr(args, f"{dest}_file")).read_text(encoding="utf-8").splitlines()
        value = lines[0].strip() if lines else ""
    elif os.environ.get(env_var):
        value = os.environ[env_var]
    elif prompt is not None and sys.stdin.isatty():
        value = getpass.getpass(prompt)
    setattr(args, dest, value)
    return value


def resolve_ssl_verification_settings(args: Any) -> tuple[bool | str, bool | str]:
    verify_ssl = not args.insecure
    fwo_verify: bool | str = verify_ssl
    guardicore_verify: bool | str = verify_ssl

    if args.fwo_insecure:
        fwo_verify = False
    elif args.fwo_ca_cert:
        fwo_verify = args.fwo_ca_cert
    elif verify_ssl:
        # FWO serves an internal CA certificate that no default trust store knows.
        fwo_verify = load_fwo_ca_certificate() or verify_ssl

    if args.guardicore_insecure:
        guardicore_verify = False
    elif args.guardicore_ca_cert:
        guardicore_verify = args.guardicore_ca_cert

    return fwo_verify, guardicore_verify


def login_fwo(
    user: str,
    password: str,
    middleware_url: str,
    verify_ssl: bool | str,
    timeout: int,
    error_cls: type[Exception],
    client_identity: tuple[str, str] | None = None,
) -> str:
    payload: dict[str, Any] = {"Username": user, "Password": password}
    headers: dict[str, str] = {"Content-Type": HTTP_CONTENT_TYPE_JSON}
    endpoint = middleware_url.rstrip("/") + "/api/AuthenticationToken/Get"

    with requests.Session() as session:
        apply_fwo_ssl_settings(session, verify_ssl, client_identity)
        try:
            response = session.post(endpoint, json=payload, headers=headers, timeout=timeout)
        except requests.exceptions.RequestException as exc:
            raise error_cls(f"FWO login failed for {endpoint}: {exc}") from exc

    if response.status_code != HTTP_OK:
        raise error_cls(f"FWO login failed with status {response.status_code}: {response.text}")
    return response.text


def login_guardicore(
    user: str,
    password: str,
    base_url: str,
    verify_ssl: bool | str,
    timeout: int,
    error_cls: type[Exception],
) -> str:
    payload: dict[str, Any] = {"username": user, "password": password}
    headers: dict[str, str] = {"Content-Type": HTTP_CONTENT_TYPE_JSON}
    endpoint = base_url.rstrip("/") + DEFAULT_GUARDICORE_AUTH_ENDPOINT

    with requests.Session() as session:
        apply_ssl_settings(session, verify_ssl)
        try:
            response = session.post(endpoint, json=payload, headers=headers, timeout=timeout)
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise error_cls(f"Guardicore login failed for {endpoint}: {exc}") from exc

    try:
        result = response.json()
    except ValueError as exc:
        raise error_cls("Guardicore login response was not valid JSON.") from exc

    for token_key in ("access_token", "token", "jwt", "accessToken"):
        token = result.get(token_key)
        if isinstance(token, str) and token:
            return token

    raise error_cls(f"Guardicore login response did not include a token: {result}")


def run_graphql_query(
    config: FwoConfig,
    query: str,
    variables: JsonDict,
    error_cls: type[Exception],
) -> JsonDict:
    headers: dict[str, str] = {
        "Content-Type": HTTP_CONTENT_TYPE_JSON,
        "Authorization": f"Bearer {config.jwt}",
        "x-hasura-role": config.role,
    }
    payload_query = " ".join(query.splitlines())
    payload: JsonDict = {"query": payload_query, "variables": variables}

    with requests.Session() as session:
        apply_fwo_ssl_settings(session, config.verify_ssl, config.client_identity)
        session.headers.update(headers)
        try:
            response = session.post(config.graphql_url, json=payload, timeout=config.timeout_seconds)
            response.raise_for_status()
        except requests.exceptions.RequestException as exc:
            raise error_cls(f"GraphQL query failed: {exc}") from exc

    result = response.json()
    if not isinstance(result, dict):
        raise error_cls("GraphQL response was not a JSON object.")
    result = cast("JsonDict", result)
    if "errors" in result:
        raise error_cls(f"GraphQL returned errors: {result['errors']}")
    return result


def extract_label_items(payload: Any) -> list[JsonDict]:
    if isinstance(payload, list):
        payload_list = cast("JsonList", payload)
        return [cast("JsonDict", item) for item in payload_list if isinstance(item, dict)]
    if isinstance(payload, dict):
        payload_dict = cast("JsonDict", payload)
        for key in ("objects", "items", "labels", "results", "data"):
            candidate = payload_dict.get(key)
            if isinstance(candidate, list):
                candidate_list = cast("JsonList", candidate)
                return [cast("JsonDict", item) for item in candidate_list if isinstance(item, dict)]
        return [payload_dict]
    return []


def _non_empty_text(value: Any) -> str | None:
    if isinstance(value, str) and value.strip():
        return value
    return None


def build_policy_label_value(owner: Any, nwgroup: JsonDict) -> str | None:
    """
    Return the Guardicore label value of a network group: "<owner> (<app id>) - <name> (<id string>)", or
    "<name> (<id string>)" for a group without owner name and app id. The labels are created with this value, and the
    rules find them only by it, so that the label of one application cannot be used for another one.

    Returns None for a group without name or id string.
    """
    nwgroup_name = _non_empty_text(nwgroup.get("name"))
    nwgroup_id_string = _non_empty_text(nwgroup.get("id_string"))
    if nwgroup_name is None or nwgroup_id_string is None:
        return None
    group_value = f"{nwgroup_name} ({nwgroup_id_string})"
    if not isinstance(owner, dict):
        return group_value
    owner_dict = cast("JsonDict", owner)
    owner_name = _non_empty_text(owner_dict.get("name"))
    owner_app_id = _non_empty_text(owner_dict.get("app_id_external"))
    if owner_name is None or owner_app_id is None:
        return group_value
    return f"{owner_name} ({owner_app_id}) - {group_value}"
