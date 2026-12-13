from __future__ import annotations

import stat
from typing import TYPE_CHECKING, Any
from unittest.mock import patch

import fwo_base
from fw_modules.fortiadom5ff import fmgr_getter
from fw_modules.fortiadom5ff import fwcommon as fmgr_fwcommon

if TYPE_CHECKING:
    from pathlib import Path


def test_fortimanager_objects_are_fetched_without_user_objects() -> None:
    requested_paths: list[str] = []

    def record_call(*args: Any, **_kwargs: Any) -> None:
        requested_paths.append(args[3])

    native_config_domain: dict[str, Any] = {"objects": [], "time_objects": []}
    native_config_global: dict[str, Any] = {"objects": [], "time_objects": []}
    with patch.object(fmgr_getter, "update_config_with_fortinet_api_call", side_effect=record_call):
        fmgr_fwcommon.get_objects(
            "sid",
            "https://fmg.invalid/jsonrpc",
            native_config_domain,
            native_config_global,
            "adom1",
            100,
            ["firewall/address"],
            ["firewall/service/custom"],
            "adom/adom1",
            None,
        )

    assert requested_paths
    assert not [path for path in requested_paths if "/obj/user/" in path]


def test_debug_dump_is_readable_only_by_its_owner(tmp_path: Path) -> None:
    dump = tmp_path / "dump.json"
    dump.write_text("old")
    dump.chmod(0o644)

    fwo_base.write_private_text_file(str(dump), '{"secret": "x"}')

    assert dump.read_text() == '{"secret": "x"}'
    assert stat.S_IMODE(dump.stat().st_mode) == fwo_base.PRIVATE_FILE_MODE


def test_new_debug_dump_is_created_private(tmp_path: Path) -> None:
    dump = tmp_path / "new.json"

    fwo_base.write_private_text_file(str(dump), "{}")

    assert stat.S_IMODE(dump.stat().st_mode) == fwo_base.PRIVATE_FILE_MODE
