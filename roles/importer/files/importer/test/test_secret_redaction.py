import base64
import html
import json
from urllib.parse import quote, quote_plus

import pytest
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError, FwoImporterError
from utils.secret_redaction import (
    MAX_ERROR_MESSAGE_LENGTH,
    REDACTED,
    TRUNCATION_MARK,
    SecretRegistry,
    answer_text,
    collect_json_values,
    rebuild_error,
    redacted_errors,
    shorten_message,
)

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

    assert type(rebuilt) is FwoImporterError
    assert str(rebuilt) == "redacted"


class JsonAnswer:
    def __init__(self, text: str) -> None:
        self.text = text

    def json(self) -> object:
        return json.loads(self.text)


def test_answer_text_decodes_a_json_answer() -> None:
    answer = JsonAnswer('{"error": {"code": 7, "messages": [{"text": "bad \\u0026 \\/ value"}, null]}, "ok": false}')

    assert answer_text(answer) == "7; bad & / value; False"


def test_answer_text_keeps_a_non_json_answer() -> None:
    assert answer_text(JsonAnswer("<html>denied</html>")) == "<html>denied</html>"


def test_collect_json_values_handles_deep_nesting() -> None:
    nested: object = "leaf"
    for _ in range(5000):
        nested = [nested]

    assert collect_json_values(nested) == ["leaf"]


def test_redacted_errors_shorten_only_after_redaction() -> None:
    # the secret starts two characters before the message limit
    message = "x" * (MAX_ERROR_MESSAGE_LENGTH - 2) + "tok-123 and more"

    with pytest.raises(FwApiCallFailedError) as raised, redacted_errors(SecretRegistry("tok-123")):
        raise FwApiCallFailedError(message)

    assert "tok" not in str(raised.value)
    assert str(raised.value).endswith(TRUNCATION_MARK)
    assert len(str(raised.value)) == MAX_ERROR_MESSAGE_LENGTH
    assert raised.value.message == str(raised.value)


def test_redacted_errors_shorten_long_messages_without_secrets() -> None:
    with pytest.raises(FwApiCallFailedError) as raised, redacted_errors(SecretRegistry("tok-123")):
        raise FwApiCallFailedError("y" * (2 * MAX_ERROR_MESSAGE_LENGTH))

    assert len(str(raised.value)) == MAX_ERROR_MESSAGE_LENGTH
    assert raised.value.__suppress_context__ is True


def test_shorten_message_keeps_short_messages() -> None:
    assert shorten_message("short") == "short"
