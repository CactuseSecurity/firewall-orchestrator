from __future__ import annotations

from typing import Any

import pytest
from utils.generic_items import as_dict, extract_owner


@pytest.mark.parametrize(
    ("description", "expected"),
    [
        ("owner: APP-1", "APP-1"),
        ("first line\n  OWNER = APP-2 trailing", "APP-2"),
        ("the owner is APP-3", None),
        ("owner:", None),
        ("owner:\nWeb shop", None),
        ("Web shop\r\nowner: APP-4\r\n", "APP-4"),
        ("", None),
    ],
)
def test_extract_owner(description: str, expected: str | None) -> None:
    assert extract_owner(description) == expected


@pytest.mark.parametrize(("value", "expected"), [({"a": 1}, {"a": 1}), (None, {}), ("text", {}), (["a"], {})])
def test_as_dict(value: Any, expected: dict[str, Any]) -> None:
    assert as_dict(value) == expected
