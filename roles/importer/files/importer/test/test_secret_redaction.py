import base64
import html
import json
from urllib.parse import quote, quote_plus

import pytest
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from utils.secret_redaction import REDACTED, SecretRegistry, rebuild_error, redacted_errors

SECRET = 'pa ss&<word>"/+%'  # noqa: S105 - test value with characters that change in each encoding


@pytest.mark.parametrize(
    "echoed",
    [SECRET, quote(SECRET, safe=""), quote_plus(SECRET), html.escape(SECRET), json.dumps(SECRET)[1:-1]],
)
def test_registry_redacts_the_secret_in_each_encoding(echoed: str) -> None:
    registry = SecretRegistry(SECRET)

    assert registry.redact(f"denied: {echoed}!") == f"denied: {REDACTED}!"


def test_registry_redacts_basic_auth_and_ignores_empty_secrets() -> None:
    registry = SecretRegistry(None, "")
    registry.add_basic_auth("admin", "")
    assert registry.redact("nothing to hide") == "nothing to hide"

    registry.add_basic_auth("admin", "s3cret")
    basic_auth = base64.b64encode(b"admin:s3cret").decode()

    assert registry.redact(f"Authorization: Basic {basic_auth}, password s3cret") == (
        f"Authorization: Basic {REDACTED}, password {REDACTED}"
    )


def test_redacted_errors_keep_the_type_and_hide_the_original() -> None:
    with pytest.raises(FwLoginFailedError) as raised, redacted_errors(SecretRegistry("tok-123")):
        raise FwLoginFailedError("token tok-123 rejected")

    assert str(raised.value) == f"token {REDACTED} rejected"
    assert raised.value.__suppress_context__ is True


def test_errors_without_secrets_are_raised_unchanged() -> None:
    error = FwApiCallFailedError("HTTP status 500")

    with pytest.raises(FwApiCallFailedError) as raised, redacted_errors(SecretRegistry("tok-123")):
        raise error

    assert raised.value is error


class TwoArgumentError(Exception):
    def __init__(self, message: str, code: int) -> None:
        super().__init__(message, code)


def test_rebuild_error_falls_back_for_other_signatures() -> None:
    rebuilt = rebuild_error(TwoArgumentError("x", 1), "redacted")

    assert isinstance(rebuilt, RuntimeError)
    assert str(rebuilt) == "redacted"
