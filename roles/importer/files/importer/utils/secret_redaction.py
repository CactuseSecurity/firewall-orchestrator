"""Keep credentials and tokens out of the errors of an import, which are stored and shown to users."""

import base64
import html
import json
from collections.abc import Generator
from contextlib import contextmanager
from urllib.parse import quote, quote_plus

REDACTED = "***"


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


def rebuild_error(error: Exception, message: str) -> Exception:
    """Return an error of the same type with another message; the importer errors all take a message."""
    try:
        return type(error)(message)
    except TypeError:
        return RuntimeError(message)


@contextmanager
def redacted_errors(registry: SecretRegistry) -> Generator[None, None, None]:
    """
    Redact the registered secrets in any error raised in the block. Vendor answers become part of error messages,
    and a manager may echo a password, token or API key in them.

    Raises:
        Exception: The error raised in the block, with its secrets replaced by '***'.

    """
    try:
        yield
    except Exception as error:
        message = str(error)
        redacted_message = registry.redact(message)
        if redacted_message == message:
            raise
        # 'from None': the original error, which still holds the secret, must not be logged as context
        raise rebuild_error(error, redacted_message) from None
