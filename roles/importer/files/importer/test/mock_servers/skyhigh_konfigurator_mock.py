"""
Mock of the Konfigurator REST API of a Skyhigh Web Gateway (on-prem), for tests and demos (#5789).

It serves the calls the importer module skyhighwebgateway12ff uses, as described in the Skyhigh
documentation of the REST interface ("Working with rule sets"):

    POST <base>/login                                  basic auth, starts a session (cookie JSESSIONID)
    GET  <base>/rulesets?topLevelOnly=true             Atom feed of the top-level rule sets
    POST <base>/rulesets/rulegroups/<id>/export        XML export of one rule set
    POST <base>/logout                                 ends the session

with <base> = https://<host>:<port>/Konfigurator/REST. Every call but login needs a valid session.
The rule sets are read from a directory with one export file (<libraryContent>) per top-level rule set.
The mock only shows that the module matches our reading of the documentation; it is no replacement for a
test against a real gateway.

Run it from the importer directory:

    importer-venv/bin/python -m test.mock_servers.skyhigh_konfigurator_mock --port 4712 --password <password>

Without --cert/--key a self-signed certificate for the host is created; its path is logged so the importer
can trust it.
"""

from __future__ import annotations

import base64
import binascii
from dataclasses import dataclass, field
from http import HTTPStatus
from http.cookies import CookieError, SimpleCookie
from typing import TYPE_CHECKING, Any, cast
from urllib.parse import urlsplit
from xml.parsers.expat import ExpatError
from xml.sax.saxutils import escape, quoteattr

import xmltodict
from fwo_exceptions import FwoImporterError
from test.mock_servers.https_mock import (
    SAMPLE_DATA_ROOT,
    MockDefinition,
    MockRequestHandler,
    MockServer,
    MockServerConfig,
    MockServerHandle,
    MockState,
    run_mock,
    serve_mock,
)

if TYPE_CHECKING:
    import threading
    from pathlib import Path

REST_PREFIX = "/Konfigurator/REST/"
SESSION_COOKIE = "JSESSIONID"
RULESET_PATH_PREFIX = "rulesets/rulegroups/"
EXPORT_SUFFIX = "/export"
XML_CONTENT_TYPE = "application/xml; charset=utf-8"
ATOM_CONTENT_TYPE = "application/atom+xml; charset=utf-8"
DEFAULT_PORT = 4712
SAMPLE_DATA_DIR = SAMPLE_DATA_ROOT / "skyhigh_mock"


@dataclass(frozen=True)
class MockRuleset:
    """One top-level rule set: id, title and enabled flag of its top rule group, and its export XML."""

    ruleset_id: str
    title: str
    enabled: bool
    export_xml: str


def read_ruleset(path: Path) -> MockRuleset:
    """Read one rule set export file; it must contain a <libraryContent> with one top <ruleGroup>."""
    export_xml = path.read_text(encoding="utf-8")
    try:
        document: dict[str, Any] = xmltodict.parse(export_xml)
    except ExpatError as parse_error:
        raise FwoImporterError(f"skyhigh mock: {path.name} is no valid XML: {parse_error}") from None
    library_content: Any = document.get("libraryContent")
    rule_group: Any = (
        cast("dict[str, Any]", library_content).get("ruleGroup") if isinstance(library_content, dict) else None
    )
    if not isinstance(rule_group, dict) or "@id" not in rule_group:
        raise FwoImporterError(f"skyhigh mock: {path.name} contains no rule set with id")
    group = cast("dict[str, Any]", rule_group)
    return MockRuleset(
        ruleset_id=str(group["@id"]),
        title=str(group.get("@name", "")),
        enabled=str(group.get("@enabled", "true")).lower() == "true",
        export_xml=export_xml,
    )


def read_rulesets(directory: Path) -> list[MockRuleset]:
    """Read all *.xml rule set exports of a directory in file name order."""
    return [read_ruleset(path) for path in sorted(directory.glob("*.xml"))]


def build_ruleset_feed(rulesets: list[MockRuleset], base_url: str) -> str:
    """Atom feed listing the top-level rule sets, each with a link to its rule group."""
    entries = "".join(
        "  <entry>\n"
        f"    <id>{escape(ruleset.ruleset_id)}</id>\n"
        f"    <title>{escape(ruleset.title)}</title>\n"
        f'    <link href={quoteattr(base_url + RULESET_PATH_PREFIX + ruleset.ruleset_id)} rel="self"/>\n'
        f"    <enabled>{'true' if ruleset.enabled else 'false'}</enabled>\n"
        "  </entry>\n"
        for ruleset in rulesets
    )
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<feed xmlns="http://www.w3.org/2005/Atom">\n'
        "  <title>rulesets</title>\n"
        f"{entries}"
        "</feed>\n"
    )


def _no_rulesets() -> list[MockRuleset]:
    return []


@dataclass
class KonfiguratorState(MockState):
    """Credentials, open sessions and rule sets of the mock."""

    rulesets: list[MockRuleset] = field(default_factory=_no_rulesets)

    def check_credentials(self, authorization: str | None) -> bool:
        """Check a basic auth header in constant time."""
        if not authorization or not authorization.startswith("Basic "):
            return False
        try:
            decoded = base64.b64decode(authorization[len("Basic ") :], validate=True).decode("utf-8")
        except (binascii.Error, UnicodeDecodeError):
            return False
        user, _, password = decoded.partition(":")
        return self.has_credentials(user, password)

    def find_ruleset(self, ruleset_id: str) -> MockRuleset | None:
        return next((ruleset for ruleset in self.rulesets if ruleset.ruleset_id == ruleset_id), None)


class KonfiguratorHandler(MockRequestHandler):
    """Answers the Konfigurator REST calls; everything else gets 404."""

    mock_name = "skyhigh mock"

    @property
    def _state(self) -> KonfiguratorState:
        return cast("MockServer[KonfiguratorState]", self.server).state

    def answer(self, method: str) -> None:
        path = urlsplit(self.path).path
        if not path.startswith(REST_PREFIX):
            self._send(HTTPStatus.NOT_FOUND)
            return
        resource = path[len(REST_PREFIX) :].rstrip("/")
        if method == "POST" and resource == "login":
            self._login()
            return
        session_id = self._session_id()
        if not self._state.has_session(session_id):
            self._send(HTTPStatus.UNAUTHORIZED)
            return
        self._handle_authenticated(method, resource, cast("str", session_id))

    def _handle_authenticated(self, method: str, resource: str, session_id: str) -> None:
        if method == "POST" and resource == "logout":
            self._state.close_session(session_id)
            self._send(HTTPStatus.OK)
        elif method == "GET" and resource == "rulesets":
            self._send(HTTPStatus.OK, build_ruleset_feed(self._state.rulesets, self._base_url()), ATOM_CONTENT_TYPE)
        elif method == "POST" and resource.startswith(RULESET_PATH_PREFIX) and resource.endswith(EXPORT_SUFFIX):
            ruleset_id = resource[len(RULESET_PATH_PREFIX) : -len(EXPORT_SUFFIX)]
            ruleset = self._state.find_ruleset(ruleset_id)
            if ruleset is None:
                self._send(HTTPStatus.NOT_FOUND)
            else:
                self._send(HTTPStatus.OK, ruleset.export_xml, XML_CONTENT_TYPE)
        else:
            self._send(HTTPStatus.NOT_FOUND)

    def _login(self) -> None:
        if not self._state.check_credentials(self.headers.get("Authorization")):
            self._send(HTTPStatus.UNAUTHORIZED)
            return
        session_id = self._state.open_session()
        cookie = f"{SESSION_COOKIE}={session_id}; Path=/Konfigurator; HttpOnly; Secure"
        self._send(HTTPStatus.OK, extra_headers={"Set-Cookie": cookie})

    def _session_id(self) -> str | None:
        cookie_header = self.headers.get("Cookie")
        if not cookie_header:
            return None
        cookies: SimpleCookie = SimpleCookie()
        try:
            cookies.load(cookie_header)
        except CookieError:
            return None
        morsel = cookies.get(SESSION_COOKIE)
        return morsel.value if morsel else None

    def _base_url(self) -> str:
        host = self.headers.get("Host") or cast("MockServer[KonfiguratorState]", self.server).endpoint
        return f"https://{host}{REST_PREFIX}"

    def _send(
        self,
        status: HTTPStatus,
        body: str = "",
        content_type: str = XML_CONTENT_TYPE,
        extra_headers: dict[str, str] | None = None,
    ) -> None:
        self.send_body(status, body, content_type, extra_headers)


MOCK = MockDefinition(
    name="skyhigh mock",
    description="Mock of the Skyhigh Web Gateway Konfigurator REST API",
    default_port=DEFAULT_PORT,
    password_variable="SKYHIGH_MOCK_PASSWORD",  # noqa: S106 - name of the variable, not a password
    data_dir=SAMPLE_DATA_DIR,
    base_path=REST_PREFIX,
    handler=KonfiguratorHandler,
)


def start_mock_server(config: MockServerConfig) -> MockServerHandle[KonfiguratorState]:
    """Start the mock with the rule sets of its data directory."""
    rulesets = read_rulesets(config.data_dir or SAMPLE_DATA_DIR)
    return serve_mock(MOCK, config, KonfiguratorState(config.user, config.password, rulesets=rulesets))


def main(argv: list[str] | None = None, stop_event: threading.Event | None = None) -> int:
    """Run the mock until interrupted (or until stop_event is set, used by tests)."""
    return run_mock(MOCK, start_mock_server, argv, stop_event)


if __name__ == "__main__":
    raise SystemExit(main())
