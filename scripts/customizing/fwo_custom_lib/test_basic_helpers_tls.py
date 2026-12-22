from __future__ import annotations

import logging
from typing import TYPE_CHECKING

import pytest

from scripts.customizing.fwo_custom_lib import basic_helpers

if TYPE_CHECKING:
    from pathlib import Path


def test_resolve_requests_verify_switched_off_returns_false(tmp_path: Path) -> None:
    bundle: Path = tmp_path / "ca.crt"
    bundle.write_text("ca")

    assert basic_helpers.resolve_requests_verify(check_certificates=False, candidates=[str(bundle)]) is False


def test_resolve_requests_verify_names_host_trust_store(tmp_path: Path) -> None:
    bundle: Path = tmp_path / "ca.crt"
    bundle.write_text("ca")

    verify: bool | str = basic_helpers.resolve_requests_verify(
        check_certificates=True, candidates=[str(tmp_path / "missing.crt"), str(bundle)]
    )

    assert verify == str(bundle)


def test_resolve_requests_verify_falls_back_to_certifi(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    class NoDefaultPaths:
        openssl_cafile: str = str(tmp_path / "missing-openssl.crt")

    monkeypatch.setattr(basic_helpers.ssl, "get_default_verify_paths", NoDefaultPaths)

    assert basic_helpers.resolve_requests_verify(check_certificates=True, candidates=[]) is True


def test_resolve_path_inside_accepts_file_in_base_dir(tmp_path: Path) -> None:
    (tmp_path / "sub").mkdir()
    (tmp_path / "sub" / "data.csv").write_text("a", encoding="utf-8")

    assert basic_helpers.resolve_path_inside(tmp_path, "sub/data.csv") == tmp_path / "sub" / "data.csv"


@pytest.mark.parametrize("relative_path", ["../outside.csv", "/etc/passwd"])
def test_resolve_path_inside_refuses_paths_leaving_base_dir(tmp_path: Path, relative_path: str) -> None:
    with pytest.raises(basic_helpers.PathOutsideBaseDirError):
        basic_helpers.resolve_path_inside(tmp_path / "repo", relative_path)


def test_resolve_path_inside_refuses_symlink_to_outside_file(tmp_path: Path) -> None:
    repo: Path = tmp_path / "repo"
    repo.mkdir()
    (tmp_path / "secret").write_text("s", encoding="utf-8")
    (repo / "data.csv").symlink_to(tmp_path / "secret")

    with pytest.raises(basic_helpers.PathOutsideBaseDirError):
        basic_helpers.resolve_path_inside(repo, "data.csv")


def test_read_secret_prefers_command_line_and_warns(caplog: pytest.LogCaptureFixture) -> None:
    logger: logging.Logger = logging.getLogger("read-secret-test")

    with caplog.at_level(logging.WARNING):
        secret = basic_helpers.read_secret("cli", None, "FWO_TEST_SECRET", None, logger)

    assert secret == "cli"
    assert "process list" in caplog.text
    assert "cli" not in caplog.text


def test_read_secret_reads_first_line_of_file(tmp_path: Path) -> None:
    secret_file: Path = tmp_path / "secret"
    secret_file.write_text("from-file \nsecond line\n", encoding="utf-8")

    assert (
        basic_helpers.read_secret(None, str(secret_file), "FWO_TEST_SECRET", None, logging.getLogger()) == "from-file"
    )


def test_read_secret_reads_environment_then_prompt(monkeypatch: pytest.MonkeyPatch) -> None:
    logger: logging.Logger = logging.getLogger("read-secret-test")
    monkeypatch.setenv("FWO_TEST_SECRET", "from-env")
    assert basic_helpers.read_secret(None, None, "FWO_TEST_SECRET", "pw: ", logger) == "from-env"

    monkeypatch.delenv("FWO_TEST_SECRET")
    monkeypatch.setattr(basic_helpers.sys.stdin, "isatty", lambda: True)
    monkeypatch.setattr(basic_helpers.getpass, "getpass", typed_for_prompt)
    assert basic_helpers.read_secret(None, None, "FWO_TEST_SECRET", "pw: ", logger) == "typed for pw: "


def test_read_secret_without_any_source_returns_none(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv("FWO_TEST_SECRET", raising=False)
    monkeypatch.setattr(basic_helpers.sys.stdin, "isatty", lambda: False)

    assert basic_helpers.read_secret(None, None, "FWO_TEST_SECRET", "pw: ", logging.getLogger()) is None


def typed_for_prompt(prompt: str) -> str:
    return f"typed for {prompt}"
