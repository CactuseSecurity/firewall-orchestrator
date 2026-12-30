"""
Common parts of the device API mocks in this directory: HTTPS server, sessions, server certificate, command line.

Each mock provides the request handler and the state of one device API. The mocks only show that an importer module
matches our reading of the vendor documentation; they do not replace a test against a real device.
"""

from __future__ import annotations

import argparse
import datetime as dt
import hmac
import ipaddress
import os
import secrets
import ssl
import tempfile
import threading
from dataclasses import dataclass, field
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import TYPE_CHECKING, Any, Generic, TypeVar, cast

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import NameOID
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger

if TYPE_CHECKING:
    from collections.abc import Callable
    from http import HTTPStatus

DEFAULT_HOST = "127.0.0.1"
DEFAULT_USER = "mockadmin"
SAMPLE_DATA_ROOT = Path(__file__).resolve().parent.parent / "data"
CERTIFICATE_VALIDITY_DAYS = 30
MAX_SESSIONS = 100
SESSION_ID_BYTES = 24


def _empty_sessions() -> set[str]:
    return set()


@dataclass
class MockState:
    """Credentials and open sessions of a mock; sessions are shared by all request threads."""

    user: str
    password: str
    sessions: set[str] = field(default_factory=_empty_sessions)
    lock: threading.Lock = field(default_factory=threading.Lock)

    def has_credentials(self, user: str, password: str) -> bool:
        """Check user and password in constant time."""
        user_matches = hmac.compare_digest(user.encode(), self.user.encode())
        return hmac.compare_digest(password.encode(), self.password.encode()) and user_matches

    def open_session(self) -> str:
        session_id = secrets.token_urlsafe(SESSION_ID_BYTES)
        with self.lock:
            if len(self.sessions) >= MAX_SESSIONS:
                self.sessions.clear()
            self.sessions.add(session_id)
        return session_id

    def has_session(self, session_id: str | None) -> bool:
        with self.lock:
            return session_id is not None and session_id in self.sessions

    def close_session(self, session_id: str) -> None:
        with self.lock:
            self.sessions.discard(session_id)


StateT = TypeVar("StateT", bound=MockState)


class MockServer(ThreadingHTTPServer, Generic[StateT]):
    """HTTP(S) server holding the mock state for its request handlers."""

    daemon_threads = True

    def __init__(self, address: tuple[str, int], handler: type[MockRequestHandler], state: StateT) -> None:
        super().__init__(address, handler)
        self.state = state

    @property
    def endpoint(self) -> str:
        host, port = cast("tuple[str, int]", self.server_address)
        return f"{host}:{port}"


class MockRequestHandler(BaseHTTPRequestHandler):
    """Base of the request handlers: writes requests to the debug log and sends answers with a body."""

    mock_name = "mock"

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002 - name given by BaseHTTPRequestHandler
        FWOLogger.debug(f"{self.mock_name}: {format % args}")

    def do_GET(self) -> None:
        self.answer("GET")

    def do_POST(self) -> None:
        self.answer("POST")

    def do_DELETE(self) -> None:
        self.answer("DELETE")

    def answer(self, method: str) -> None:
        """Answer one request of the device API."""
        raise NotImplementedError(f"{self.mock_name} does not answer {method}")

    def send_body(
        self, status: HTTPStatus, body: str, content_type: str, extra_headers: dict[str, str] | None = None
    ) -> None:
        payload = body.encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(payload)))
        for name, value in (extra_headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(payload)


def create_self_signed_certificate(directory: Path, host: str, file_name: str) -> tuple[Path, Path]:
    """Create a self-signed server certificate for the host (and localhost); returns certificate and key file."""
    key = ec.generate_private_key(ec.SECP256R1())
    alternative_names: list[x509.GeneralName] = [x509.DNSName("localhost")]
    try:
        alternative_names.append(x509.IPAddress(ipaddress.ip_address(host)))
    except ValueError:
        alternative_names.append(x509.DNSName(host))
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, host)])
    now = dt.datetime.now(dt.timezone.utc)
    certificate = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - dt.timedelta(minutes=1))
        .not_valid_after(now + dt.timedelta(days=CERTIFICATE_VALIDITY_DAYS))
        .add_extension(x509.SubjectAlternativeName(alternative_names), critical=False)
        .add_extension(x509.BasicConstraints(ca=True, path_length=None), critical=True)
        .sign(key, hashes.SHA256())
    )
    certificate_file = directory / f"{file_name}.crt"
    key_file = directory / f"{file_name}.key"
    certificate_file.write_bytes(certificate.public_bytes(serialization.Encoding.PEM))
    key_file.write_bytes(
        key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
    )
    key_file.chmod(0o600)
    return certificate_file, key_file


@dataclass
class MockServerHandle(Generic[StateT]):
    """A running mock: its server, thread and the certificate clients must trust."""

    server: MockServer[StateT]
    thread: threading.Thread
    certificate_file: Path
    base_path: str

    @property
    def port(self) -> int:
        return cast("tuple[str, int]", self.server.server_address)[1]

    @property
    def base_url(self) -> str:
        return f"https://{self.server.endpoint}{self.base_path}"

    def stop(self) -> None:
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()


@dataclass(frozen=True)
class MockDefinition:
    """What distinguishes the mocks: name, defaults of the command line, first part of its URLs, request handler."""

    name: str
    description: str
    default_port: int
    password_variable: str
    data_dir: Path
    base_path: str
    handler: type[MockRequestHandler]

    @property
    def file_name(self) -> str:
        return self.name.replace(" ", "-")


@dataclass(frozen=True)
class MockServerConfig:
    """Where and how a mock listens, and what it serves; data_dir None means its sample data."""

    password: str
    data_dir: Path | None = None
    user: str = DEFAULT_USER
    host: str = DEFAULT_HOST
    port: int = 0
    certificate_file: Path | None = None
    key_file: Path | None = None
    certificate_dir: Path | None = None


def serve_mock(definition: MockDefinition, config: MockServerConfig, state: StateT) -> MockServerHandle[StateT]:
    """Start a mock in a background thread; port 0 picks a free port."""
    if not config.password:
        raise FwoImporterError(f"{definition.name}: a password is needed")
    certificate_file, key_file = config.certificate_file, config.key_file
    if certificate_file is None or key_file is None:
        certificate_dir = config.certificate_dir or Path(tempfile.mkdtemp(prefix=f"{definition.file_name}-"))
        certificate_file, key_file = create_self_signed_certificate(certificate_dir, config.host, definition.file_name)
    server = MockServer((config.host, config.port), definition.handler, state)
    tls_context = ssl.create_default_context(ssl.Purpose.CLIENT_AUTH)
    tls_context.minimum_version = ssl.TLSVersion.TLSv1_2
    tls_context.load_cert_chain(certificate_file, key_file)
    server.socket = tls_context.wrap_socket(server.socket, server_side=True)
    thread = threading.Thread(target=server.serve_forever, name=definition.file_name, daemon=True)
    thread.start()
    return MockServerHandle(server, thread, certificate_file, definition.base_path)


def parse_mock_args(definition: MockDefinition, argv: list[str] | None = None) -> MockServerConfig:
    """Command line of a mock."""
    parser = argparse.ArgumentParser(description=definition.description)
    parser.add_argument("--host", default=DEFAULT_HOST, help="address to listen on (default: %(default)s)")
    parser.add_argument(
        "--port", type=int, default=definition.default_port, help="port to listen on (default: %(default)s)"
    )
    parser.add_argument("--data", type=Path, default=definition.data_dir, help="directory with the data to serve")
    parser.add_argument("--user", default=DEFAULT_USER, help="login user (default: %(default)s)")
    parser.add_argument(
        "--password",
        default=os.environ.get(definition.password_variable, ""),
        help=f"login password (or {definition.password_variable})",
    )
    parser.add_argument("--cert", type=Path, help="server certificate (PEM); created if missing")
    parser.add_argument("--key", type=Path, help="private key of the server certificate (PEM)")
    args = parser.parse_args(argv)
    return MockServerConfig(
        password=args.password,
        data_dir=args.data,
        user=args.user,
        host=args.host,
        port=args.port,
        certificate_file=args.cert,
        key_file=args.key,
    )


def run_mock(
    definition: MockDefinition,
    start: Callable[[MockServerConfig], MockServerHandle[StateT]],
    argv: list[str] | None = None,
    stop_event: threading.Event | None = None,
) -> int:
    """Run a mock until interrupted (or until stop_event is set, used by tests)."""
    handle = start(parse_mock_args(definition, argv))
    FWOLogger.info(f"{definition.name}: serving at {handle.base_url}, certificate: {handle.certificate_file}")
    try:
        (stop_event or threading.Event()).wait()
    except KeyboardInterrupt:
        FWOLogger.info(f"{definition.name}: stopped")
    finally:
        handle.stop()
    return 0
