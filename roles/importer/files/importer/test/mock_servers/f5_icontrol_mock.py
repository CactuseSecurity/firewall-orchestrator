"""
Mock of the iControl REST API of an F5 BIG-IP, for tests and demos (#5808).

It serves the calls the importer module f5bigip15ff uses, as described in the F5 documentation of iControl REST:

    POST   /mgmt/shared/authn/login             JSON body with username and password, returns a token
    DELETE /mgmt/shared/authz/tokens/<token>    ends the session
    GET    /mgmt/tm/<collection>                objects of a collection, with the query parameters
                                                $top, $skip and expandSubcollections
    GET    /mgmt/tm/ltm/{profile,monitor,persistence}   the types below it

Every call but login needs a token (header X-F5-Auth-Token). The objects are read from a directory with one JSON file
per collection, whose path is the path of the collection: ltm/virtual.json, ltm/profile/http.json, ...

Values that change on a real device without a configuration change (generation, health check state) are different in
every answer, so a second import shows whether the importer ignores them. The mock only shows that the module matches
our reading of the documentation; it is no replacement for a test against a real device.

Run it from the importer directory:

    importer-venv/bin/python -m test.mock_servers.f5_icontrol_mock --port 4713 --password <password>

Without --cert/--key a self-signed certificate for the host is created; its path is logged so the importer
can trust it.
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from http import HTTPStatus
from typing import TYPE_CHECKING, Any, cast
from urllib.parse import parse_qs, urlencode, urlsplit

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
from utils.generic_items import as_dict

if TYPE_CHECKING:
    import threading
    from pathlib import Path

REST_PREFIX = "/mgmt/"
LOGIN_RESOURCE = "shared/authn/login"
TOKEN_RESOURCE_PREFIX = "shared/authz/tokens/"  # noqa: S105 - URL path, no credential
CONFIG_RESOURCE_PREFIX = "tm/"
TOKEN_HEADER = "X-F5-Auth-Token"  # noqa: S105 - header name, no credential
TYPED_COLLECTIONS = ("ltm/profile", "ltm/monitor", "ltm/persistence")
JSON_CONTENT_TYPE = "application/json; charset=UTF-8"
# a real device also names itself localhost in its links
LINK_BASE = "https://localhost/mgmt/tm/"
SOFTWARE_VERSION = "15.1.10"
TOKEN_TIMEOUT_SECONDS = 1200
DEFAULT_PAGE_SIZE = 1000000
MAX_BODY_BYTES = 10000
DEFAULT_PORT = 4713
SAMPLE_DATA_DIR = SAMPLE_DATA_ROOT / "f5_mock"
HEALTH_STATES = ("up", "down")

JsonObject = dict[str, Any]


def read_collections(directory: Path) -> dict[str, list[JsonObject]]:
    """Read all collections; each file holds the list of the objects of one."""
    collections: dict[str, list[JsonObject]] = {}
    for path in sorted(directory.rglob("*.json")):
        try:
            objects = json.loads(path.read_text(encoding="utf-8"))
        except ValueError as parse_error:
            raise FwoImporterError(f"f5 mock: {path.name} is no valid JSON: {parse_error}") from None
        if not isinstance(objects, list) or not all("name" in as_dict(entry) for entry in cast("list[Any]", objects)):
            raise FwoImporterError(f"f5 mock: {path.name} is no list of objects with a name")
        collections[path.relative_to(directory).with_suffix("").as_posix()] = cast("list[JsonObject]", objects)
    return collections


def get_full_path(entry: JsonObject) -> str:
    folders = [str(entry[key]) for key in ("partition", "subPath") if key in entry]
    return "/" + "/".join([*folders, str(entry["name"])])


def build_link(path: str) -> str:
    return f"{LINK_BASE}{path}?ver={SOFTWARE_VERSION}"


def build_answer_object(entry: JsonObject, collection: str, expand: bool, request_number: int) -> JsonObject:
    """An object as a device returns it: with its links, volatile values and, if expanded, its subcollections."""
    full_path = get_full_path(entry)
    resource = f"{collection}/{full_path.replace('/', '~').replace('%', '%25')}"
    kind = collection.replace("/", ":")
    answer: JsonObject = {
        "kind": f"tm:{kind}:{collection.rpartition('/')[2]}state",
        "fullPath": full_path,
        "generation": request_number,
        "selfLink": build_link(resource),
    }
    for key, value in entry.items():
        subcollection = as_dict(value).get("items") if key.endswith("Reference") else None
        if isinstance(subcollection, list):
            sub_path = f"{resource}/{key.removesuffix('Reference')}"
            answer[key] = {"link": build_link(sub_path), "isSubcollection": True}
            if expand and subcollection:
                answer[key]["items"] = [
                    build_answer_object(sub_entry, sub_path, expand, request_number)
                    for sub_entry in cast("list[JsonObject]", subcollection)
                ]
        elif key == "state" and value in HEALTH_STATES:
            answer[key] = HEALTH_STATES[request_number % len(HEALTH_STATES)]
        else:
            answer[key] = value
    return answer


def _no_collections() -> dict[str, list[JsonObject]]:
    return {}


@dataclass
class IControlState(MockState):
    """Credentials, tokens and collections of the mock."""

    collections: dict[str, list[JsonObject]] = field(default_factory=_no_collections)
    request_count: int = 0

    def next_request_number(self) -> int:
        with self.lock:
            self.request_count += 1
            return self.request_count

    def get_types(self, path: str) -> list[str]:
        return [collection for collection in self.collections if collection.startswith(f"{path}/")]


class IControlHandler(MockRequestHandler):
    """Answers the iControl REST calls; everything else gets 404."""

    mock_name = "f5 mock"

    @property
    def _state(self) -> IControlState:
        return cast("MockServer[IControlState]", self.server).state

    def answer(self, method: str) -> None:
        url = urlsplit(self.path)
        if not url.path.startswith(REST_PREFIX):
            self._send_error(HTTPStatus.NOT_FOUND, "Public URI path not registered")
            return
        resource = url.path[len(REST_PREFIX) :].rstrip("/")
        if method == "POST" and resource == LOGIN_RESOURCE:
            self._login()
        elif not self._state.has_session(self.headers.get(TOKEN_HEADER)):
            self._send_error(HTTPStatus.UNAUTHORIZED, "X-F5-Auth-Token does not exist.")
        elif method == "DELETE" and resource.startswith(TOKEN_RESOURCE_PREFIX):
            token = resource[len(TOKEN_RESOURCE_PREFIX) :]
            self._state.close_session(token)
            self._send(HTTPStatus.OK, {"token": token})
        elif method == "GET" and resource.startswith(CONFIG_RESOURCE_PREFIX):
            self._send_collection(resource[len(CONFIG_RESOURCE_PREFIX) :], parse_qs(url.query))
        else:
            self._send_error(HTTPStatus.NOT_FOUND, f"Public URI path not registered: {resource}")

    def _login(self) -> None:
        length = min(int(self.headers.get("Content-Length") or 0), MAX_BODY_BYTES)
        try:
            body = as_dict(json.loads(self.rfile.read(length)))
        except ValueError:
            body = {}
        user = str(body.get("username", ""))
        if not self._state.has_credentials(user, str(body.get("password", ""))):
            self._send_error(HTTPStatus.UNAUTHORIZED, "Authentication failed.")
            return
        token = self._state.open_session()
        self._send(
            HTTPStatus.OK,
            {
                "username": user,
                "loginProviderName": body.get("loginProviderName"),
                "token": {"token": token, "name": token, "userName": user, "timeout": TOKEN_TIMEOUT_SECONDS},
            },
        )

    def _send_collection(self, path: str, query: dict[str, list[str]]) -> None:
        if path in TYPED_COLLECTIONS:
            items: list[JsonObject] = [
                {"reference": {"link": build_link(name)}} for name in self._state.get_types(path)
            ]
            self._send(HTTPStatus.OK, {"selfLink": build_link(path), "items": items})
            return
        objects = self._state.collections.get(path)
        if objects is None:
            self._send_error(HTTPStatus.NOT_FOUND, f"Public URI path not registered: /tm/{path}")
            return
        expand = query.get("expandSubcollections") == ["true"]
        top = int(query.get("$top", [str(DEFAULT_PAGE_SIZE)])[0])
        skip = int(query.get("$skip", ["0"])[0])
        page = objects[skip : skip + top]
        request_number = self._state.next_request_number()
        answer: JsonObject = {
            "kind": f"tm:{path.replace('/', ':')}:collectionstate",
            "selfLink": build_link(path),
            "currentItemCount": len(page),
            "totalItems": len(objects),
        }
        if skip + top < len(objects):
            answer["nextLink"] = f"{LINK_BASE}{path}?{urlencode({'$top': top, '$skip': skip + top})}"
        # an empty collection has no items
        if page:
            answer["items"] = [build_answer_object(entry, path, expand, request_number) for entry in page]
        self._send(HTTPStatus.OK, answer)

    def _send(self, status: HTTPStatus, body: JsonObject) -> None:
        self.send_body(status, json.dumps(body), JSON_CONTENT_TYPE)

    def _send_error(self, status: HTTPStatus, message: str) -> None:
        self._send(status, {"code": status.value, "message": message, "errorStack": []})


MOCK = MockDefinition(
    name="f5 mock",
    description="Mock of the F5 BIG-IP iControl REST API",
    default_port=DEFAULT_PORT,
    password_variable="F5_MOCK_PASSWORD",  # noqa: S106 - name of the variable, not a password
    data_dir=SAMPLE_DATA_DIR,
    base_path="",
    handler=IControlHandler,
)


def start_mock_server(config: MockServerConfig) -> MockServerHandle[IControlState]:
    """Start the mock with the collections of its data directory."""
    collections = read_collections(config.data_dir or SAMPLE_DATA_DIR)
    return serve_mock(MOCK, config, IControlState(config.user, config.password, collections=collections))


def main(argv: list[str] | None = None, stop_event: threading.Event | None = None) -> int:
    """Run the mock until interrupted (or until stop_event is set, used by tests)."""
    return run_mock(MOCK, start_mock_server, argv, stop_event)


if __name__ == "__main__":
    raise SystemExit(main())
