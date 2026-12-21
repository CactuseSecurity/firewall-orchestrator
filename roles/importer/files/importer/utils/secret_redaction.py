"""Keep credentials and tokens out of the errors of an import, which are stored and shown to users."""

import base64
import html
import json
from collections.abc import Generator
from contextlib import contextmanager
from typing import Any, Protocol, TypeVar, cast
from urllib.parse import quote, quote_plus

from fwo_exceptions import FwoImporterError

REDACTED = "***"
ErrorT = TypeVar("ErrorT", bound=Exception)
# the longest error message of a vendor call; a message is shortened only after its secrets are redacted, so that
# no part of a secret cut off at the end can remain
MAX_ERROR_MESSAGE_LENGTH = 1000
TRUNCATION_MARK = " [...]"


class VendorAnswer(Protocol):
    """The part of a requests.Response that error messages use."""

    @property
    def text(self) -> str: ...

    def json(self) -> Any: ...


class SecretRegistry:
    """The secrets of one import run: credentials and the tokens or keys issued during it."""

    def __init__(self, *secrets: str | None) -> None:
        self._variants: set[str] = set()
        for secret in secrets:
            self.add(secret)

    def add(self, secret: str | None) -> None:
        """Register a secret together with the encodings in which a vendor answer may echo it."""
        if not secret:
            return
        self._variants.update(
            {
                secret,
                quote(secret, safe=""),
                quote_plus(secret),
                html.escape(secret),
                json.dumps(secret)[1:-1],
            }
        )

    def add_basic_auth(self, user: str, password: str | None) -> None:
        """Register the password and the HTTP basic authentication value built from it."""
        if not password:
            return
        self.add(password)
        self.add(base64.b64encode(f"{user}:{password}".encode()).decode())

    def redact(self, text: str) -> str:
        """Replace every registered secret in a text, longest first, so that no part of a longer one remains."""
        for variant in sorted(self._variants, key=len, reverse=True):
            text = text.replace(variant, REDACTED)
        return text


def answer_text(response: VendorAnswer) -> str:
    """
    Return the text of a vendor answer for an error message, unshortened (redacted_errors shortens it after redaction).

    For a JSON answer this is its decoded values, not the raw text, so that redaction sees the values themselves.
    """
    try:
        answer = response.json()
    except ValueError:
        return response.text
    return "; ".join(collect_json_values(answer))


def collect_json_values(answer: object) -> list[str]:
    """Return the scalar values of a JSON value in document order, without recursion (answers may be deeply nested)."""
    values: list[str] = []
    pending: list[object] = [answer]
    while pending:
        value = pending.pop()
        if isinstance(value, dict):
            pending.extend(reversed(list(cast("dict[str, object]", value).values())))
        elif isinstance(value, list):
            pending.extend(reversed(cast("list[object]", value)))
        elif value is not None:
            values.append(str(value))
    return values


def shorten_message(message: str) -> str:
    """Cut a redacted error message to MAX_ERROR_MESSAGE_LENGTH."""
    if len(message) <= MAX_ERROR_MESSAGE_LENGTH:
        return message
    return message[: MAX_ERROR_MESSAGE_LENGTH - len(TRUNCATION_MARK)] + TRUNCATION_MARK


def rebuild_error(error: ErrorT, message: str) -> ErrorT | FwoImporterError:
    """
    Return an error of the same type with another message; the importer errors all take a message. An error whose
    type takes other arguments becomes an FwoImporterError.
    """
    try:
        return type(error)(message)
    except TypeError:
        return FwoImporterError(message)


@contextmanager
def redacted_errors(registry: SecretRegistry) -> Generator[None, None, None]:
    """
    Redact the registered secrets in any error raised in the block, then shorten its message. Vendor answers become
    part of error messages unshortened, and a manager may echo a password, token or API key in them.

    Raises:
        Exception: The error raised in the block, with its secrets replaced by '***' and its message shortened to
            MAX_ERROR_MESSAGE_LENGTH.

    """
    try:
        yield
    except Exception as error:
        message = str(error)
        redacted_message = shorten_message(registry.redact(message))
        if redacted_message == message:
            raise
        # 'from None': the original error, which still holds the secret, must not be logged as context
        raise rebuild_error(error, redacted_message) from None
