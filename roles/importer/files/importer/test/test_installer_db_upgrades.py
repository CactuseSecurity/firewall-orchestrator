"""Tests for the selection of the database upgrade scripts of the installer (#5838)."""

from __future__ import annotations

import hashlib
import importlib.util
from typing import TYPE_CHECKING, Any

import pytest

if importlib.util.find_spec("filter_plugins") is None:
    pytest.skip("Installer filter requires the source checkout", allow_module_level=True)

from filter_plugins import fwo_db_upgrades as upgrades

if TYPE_CHECKING:
    from pathlib import Path

UPGRADE_DIR = "/repo/roles/database/files/upgrade"
AVAILABLE_VERSIONS = ["9.9.4", "9.9.5", "9.9.7", "9.10.0", "10.0.0"]
CURRENT_HASH = "current"
STALE_HASH = "0" * 64


def script_content(version: str) -> bytes:
    """Return the content of the test upgrade script of a version."""
    return f"-- upgrade {version}\nSELECT 1;\n".encode()


def content_hash(version: str) -> str:
    """Return the sha256 of the test upgrade script of a version as the fixture writes it."""
    return hashlib.sha256(script_content(version)).hexdigest()


@pytest.fixture
def upgrade_dir(tmp_path: Path) -> Path:
    """Write the available test upgrade scripts, as the plan reads them to compute their hashes."""
    for version in AVAILABLE_VERSIONS:
        (tmp_path / f"{version}.sql").write_bytes(script_content(version))
    return tmp_path


def paths(versions: list[str], directory: str = UPGRADE_DIR) -> list[str]:
    """Return the upgrade script paths of the versions, deliberately not sorted."""
    return [f"{directory}/{version}.sql" for version in reversed(versions)]


def rows(versions: list[str], source: str = "executed", script_hash: str | None = CURRENT_HASH) -> list[dict[str, Any]]:
    """Return db_upgrade_history rows of the versions; CURRENT_HASH stands for the hash of each script file now."""
    return [
        {
            "script_version": version,
            "script_hash": content_hash(version) if script_hash == CURRENT_HASH else script_hash,
            "source": source,
        }
        for version in versions
    ]


def plan(
    upgrade_dir: Path,
    installed_version: str,
    target_version: str,
    history_rows: list[dict[str, Any]],
    *,
    run_missed: bool,
) -> dict[str, Any]:
    """Return the upgrade plan for the available test scripts."""
    script_paths = paths(AVAILABLE_VERSIONS, str(upgrade_dir))
    return upgrades.upgrade_plan(script_paths, installed_version, target_version, history_rows, run_missed)


def test_fresh_install_records_all_scripts_up_to_the_target_version() -> None:
    """A fresh install covers every script up to the version being installed, and none above it."""
    assert upgrades.fresh_install_versions(paths(AVAILABLE_VERSIONS), "9.10.0") == ["9.9.4", "9.9.5", "9.9.7", "9.10.0"]


def test_fresh_install_without_scripts_records_nothing() -> None:
    """An empty upgrade directory yields no rows."""
    assert upgrades.fresh_install_versions([], "9.9.8") == []


def test_first_tracked_upgrade_writes_the_baseline(upgrade_dir: Path) -> None:
    """Without recorded scripts, all scripts below the installed version are assumed applied, and none is missed."""
    result = plan(upgrade_dir, "9.9.7", "10.0.0", [], run_missed=True)

    assert result["tracking_start"] is True
    assert result["baseline"] == ["9.9.4", "9.9.5"]
    assert result["missed"] == []
    assert result["changed"] == []
    assert result["run"] == ["9.9.7", "9.10.0", "10.0.0"]
    assert result["hashes"]["9.9.4"] == content_hash("9.9.4")


def test_later_upgrade_writes_no_baseline(upgrade_dir: Path) -> None:
    """Once scripts are recorded, nothing is assumed any more."""
    result = plan(upgrade_dir, "9.9.7", "9.9.7", rows(["9.9.4", "9.9.5", "9.9.7"]), run_missed=False)

    assert result["tracking_start"] is False
    assert result["baseline"] == []
    assert result["missed"] == []
    assert result["changed"] == []
    assert result["adopt"] == []


def test_installed_version_script_is_rerun(upgrade_dir: Path) -> None:
    """The script of the installed version runs again, as feature branches change it without a version bump."""
    result = plan(upgrade_dir, "10.0.0", "10.0.0", rows(AVAILABLE_VERSIONS), run_missed=False)

    assert result["regular"] == ["10.0.0"]
    assert result["run"] == ["10.0.0"]


def test_missed_script_runs_when_enabled_in_version_order(upgrade_dir: Path) -> None:
    """A script develop added below the version of a feature branch runs before the regular ones."""
    result = plan(upgrade_dir, "10.0.0", "10.0.0", rows(["9.9.4", "9.9.7", "9.10.0", "10.0.0"]), run_missed=True)

    assert result["missed"] == ["9.9.5"]
    assert result["run"] == ["9.9.5", "10.0.0"]
    assert result["missed_not_run"] == []
    assert result["paths"] == {"9.9.5": f"{upgrade_dir}/9.9.5.sql", "10.0.0": f"{upgrade_dir}/10.0.0.sql"}


def test_missed_script_is_only_reported_when_disabled(upgrade_dir: Path) -> None:
    """In production a missed script is listed, but not run."""
    result = plan(upgrade_dir, "10.0.0", "10.0.0", rows(["9.9.4", "9.9.7", "9.10.0", "10.0.0"]), run_missed=False)

    assert result["missed"] == ["9.9.5"]
    assert result["run"] == ["10.0.0"]
    assert result["missed_not_run"] == ["9.9.5"]
    assert result["paths"] == {"10.0.0": f"{upgrade_dir}/10.0.0.sql"}


def test_changed_script_runs_again_when_enabled_in_version_order(upgrade_dir: Path) -> None:
    """A script that develop changed after it was applied runs again, before the regular ones."""
    history = rows(["9.9.4", "9.9.7", "9.10.0", "10.0.0"]) + rows(["9.9.5"], script_hash=STALE_HASH)

    result = plan(upgrade_dir, "10.0.0", "10.0.0", history, run_missed=True)

    assert result["missed"] == []
    assert result["changed"] == ["9.9.5"]
    assert result["run"] == ["9.9.5", "10.0.0"]
    assert result["changed_not_run"] == []
    assert result["hashes"]["9.9.5"] == content_hash("9.9.5")


def test_changed_script_is_only_reported_when_disabled(upgrade_dir: Path) -> None:
    """In production a changed script is listed, but not run again."""
    history = rows(["9.9.4", "9.9.7", "9.10.0", "10.0.0"]) + rows(["9.9.5"], script_hash=STALE_HASH)

    result = plan(upgrade_dir, "10.0.0", "10.0.0", history, run_missed=False)

    assert result["changed"] == ["9.9.5"]
    assert result["run"] == ["10.0.0"]
    assert result["changed_not_run"] == ["9.9.5"]


def test_change_of_a_single_byte_is_found(upgrade_dir: Path) -> None:
    """The hash covers the raw bytes, so even a changed comment or whitespace counts."""
    (upgrade_dir / "9.9.5.sql").write_bytes(script_content("9.9.5") + b"\n")

    result = plan(upgrade_dir, "10.0.0", "10.0.0", rows(AVAILABLE_VERSIONS), run_missed=False)

    assert result["changed"] == ["9.9.5"]


def test_changed_regular_script_is_not_listed_as_changed(upgrade_dir: Path) -> None:
    """The script of the installed version runs anyway, so a change of it is no finding of its own."""
    history = rows(["9.9.4", "9.9.5", "9.9.7", "9.10.0"]) + rows(["10.0.0"], script_hash=STALE_HASH)

    result = plan(upgrade_dir, "10.0.0", "10.0.0", history, run_missed=False)

    assert result["changed"] == []
    assert result["run"] == ["10.0.0"]


def test_recorded_scripts_without_hash_are_adopted(upgrade_dir: Path) -> None:
    """Rows written before hashes were recorded get the hash of the file now, unless the script runs anyway."""
    history = rows(["9.9.4"]) + rows(["9.9.5", "9.9.7", "9.10.0", "10.0.0"], script_hash=None)

    result = plan(upgrade_dir, "10.0.0", "10.0.0", history, run_missed=False)

    assert result["changed"] == []
    assert result["adopt"] == ["9.9.5", "9.9.7", "9.10.0"]


def test_skipped_script_is_neither_compared_nor_adopted(upgrade_dir: Path) -> None:
    """The operator decided a skipped script is not needed, whatever its file looks like now."""
    history = (
        rows(["9.9.7", "9.10.0", "10.0.0"])
        + rows(["9.9.5"], source="skipped", script_hash=None)
        + rows(["9.9.4"], source="skipped", script_hash=STALE_HASH)
    )

    result = plan(upgrade_dir, "10.0.0", "10.0.0", history, run_missed=True)

    assert result["missed"] == []
    assert result["changed"] == []
    assert result["adopt"] == []
    assert result["run"] == ["10.0.0"]


def test_scripts_above_the_target_version_are_not_run(upgrade_dir: Path) -> None:
    """Scripts newer than the version being installed are left alone."""
    result = plan(upgrade_dir, "9.9.5", "9.9.7", rows(["9.9.4", "9.9.5"]), run_missed=True)

    assert result["run"] == ["9.9.5", "9.9.7"]


def test_script_hashes_map_versions_to_the_sha256_of_their_file(upgrade_dir: Path) -> None:
    """The fresh install records the same hash the upgrade compares with."""
    hashes = upgrades.script_hashes(paths(["9.9.4", "9.9.5"], str(upgrade_dir)))

    assert hashes == {"9.9.4": content_hash("9.9.4"), "9.9.5": content_hash("9.9.5")}


def test_history_rows_as_string_are_rejected(upgrade_dir: Path) -> None:
    """A string instead of the query rows must not be read character by character."""
    with pytest.raises(TypeError, match="not a string"):
        upgrades.upgrade_plan(paths(AVAILABLE_VERSIONS, str(upgrade_dir)), "10.0.0", "10.0.0", "9.9.4", False)  # type: ignore[arg-type]


def test_versions_sort_numerically() -> None:
    """9.10.0 follows 9.9.7, which a text sort would get wrong."""
    assert upgrades.sort_versions(["9.10.0", "10.0.0", "9.9.7", "9.0"]) == ["9.0", "9.9.7", "9.10.0", "10.0.0"]


def test_script_version_is_the_file_name_without_extension() -> None:
    """The recorded version is the file name of the script without .sql."""
    assert upgrades.script_version(f"{UPGRADE_DIR}/9.9.5.sql") == "9.9.5"


@pytest.mark.parametrize("script_path", ["/x/9.9.5.txt", "/x/9.9.5-beta.sql", "/x/.sql"])
def test_invalid_script_names_are_rejected(script_path: str) -> None:
    """A file that does not name a version stops the selection instead of being run in an unknown order."""
    with pytest.raises(ValueError, match=r"sql|version"):
        upgrades.script_version(script_path)


def test_duplicate_versions_are_rejected() -> None:
    """Two scripts for one version cannot both be recorded."""
    with pytest.raises(ValueError, match="share a version"):
        upgrades.script_paths_by_version(["/a/9.9.5.sql", "/b/9.9.5.sql"])


def test_joined_path_string_is_rejected() -> None:
    """A fileglob result joined by commas must not be read character by character."""
    with pytest.raises(TypeError, match="not a string"):
        upgrades.fresh_install_versions(f"{UPGRADE_DIR}/9.9.4.sql,{UPGRADE_DIR}/9.9.5.sql", "9.9.8")


def test_invalid_installed_version_is_rejected(upgrade_dir: Path) -> None:
    """A version that cannot be compared stops the selection."""
    with pytest.raises(ValueError, match="dotted numeric version"):
        plan(upgrade_dir, "10.0.0-dev", "10.0.0", [], run_missed=False)


def test_filter_module_exposes_the_filters() -> None:
    """Ansible finds all filters by name."""
    filters = upgrades.FilterModule().filters()

    assert filters["fwo_db_upgrade_plan"] is upgrades.upgrade_plan
    assert filters["fwo_db_upgrade_fresh_install_versions"] is upgrades.fresh_install_versions
    assert filters["fwo_db_upgrade_script_hashes"] is upgrades.script_hashes
