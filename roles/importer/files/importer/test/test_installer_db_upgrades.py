"""Tests for the selection of the database upgrade scripts of the installer (#5838)."""

from __future__ import annotations

import importlib.util
from typing import Any

import pytest

if importlib.util.find_spec("filter_plugins") is None:
    pytest.skip("Installer filter requires the source checkout", allow_module_level=True)

from filter_plugins import fwo_db_upgrades as upgrades

UPGRADE_DIR = "/repo/roles/database/files/upgrade"
AVAILABLE_VERSIONS = ["9.9.4", "9.9.5", "9.9.7", "9.10.0", "10.0.0"]


def paths(versions: list[str]) -> list[str]:
    """Return the upgrade script paths of the versions, deliberately not sorted."""
    return [f"{UPGRADE_DIR}/{version}.sql" for version in reversed(versions)]


def plan(
    installed_version: str, target_version: str, applied_versions: list[str], *, run_missed: bool
) -> dict[str, Any]:
    """Return the upgrade plan for the available test scripts."""
    return upgrades.upgrade_plan(
        paths(AVAILABLE_VERSIONS), installed_version, target_version, applied_versions, run_missed
    )


def test_fresh_install_records_all_scripts_up_to_the_target_version() -> None:
    """A fresh install covers every script up to the version being installed, and none above it."""
    assert upgrades.fresh_install_versions(paths(AVAILABLE_VERSIONS), "9.10.0") == ["9.9.4", "9.9.5", "9.9.7", "9.10.0"]


def test_fresh_install_without_scripts_records_nothing() -> None:
    """An empty upgrade directory yields no rows."""
    assert upgrades.fresh_install_versions([], "9.9.8") == []


def test_first_tracked_upgrade_writes_the_baseline() -> None:
    """Without recorded scripts, all scripts below the installed version are assumed applied, and none is missed."""
    result = plan("9.9.7", "10.0.0", [], run_missed=True)

    assert result["tracking_start"] is True
    assert result["baseline"] == ["9.9.4", "9.9.5"]
    assert result["missed"] == []
    assert result["run"] == ["9.9.7", "9.10.0", "10.0.0"]


def test_later_upgrade_writes_no_baseline() -> None:
    """Once scripts are recorded, nothing is assumed any more."""
    result = plan("9.9.7", "9.9.7", ["9.9.4", "9.9.5", "9.9.7"], run_missed=False)

    assert result["tracking_start"] is False
    assert result["baseline"] == []
    assert result["missed"] == []


def test_installed_version_script_is_rerun() -> None:
    """The script of the installed version runs again, as feature branches change it without a version bump."""
    result = plan("10.0.0", "10.0.0", ["9.9.4", "9.9.5", "9.9.7", "9.10.0", "10.0.0"], run_missed=False)

    assert result["regular"] == ["10.0.0"]
    assert result["run"] == ["10.0.0"]


def test_missed_script_runs_when_enabled_in_version_order() -> None:
    """A script develop added below the version of a feature branch runs before the regular ones."""
    result = plan("10.0.0", "10.0.0", ["9.9.4", "9.9.7", "9.10.0", "10.0.0"], run_missed=True)

    assert result["missed"] == ["9.9.5"]
    assert result["run"] == ["9.9.5", "10.0.0"]
    assert result["missed_not_run"] == []
    assert result["paths"] == {"9.9.5": f"{UPGRADE_DIR}/9.9.5.sql", "10.0.0": f"{UPGRADE_DIR}/10.0.0.sql"}


def test_missed_script_is_only_reported_when_disabled() -> None:
    """In production a missed script is listed, but not run."""
    result = plan("10.0.0", "10.0.0", ["9.9.4", "9.9.7", "9.10.0", "10.0.0"], run_missed=False)

    assert result["missed"] == ["9.9.5"]
    assert result["run"] == ["10.0.0"]
    assert result["missed_not_run"] == ["9.9.5"]
    assert result["paths"] == {"10.0.0": f"{UPGRADE_DIR}/10.0.0.sql"}


def test_scripts_above_the_target_version_are_not_run() -> None:
    """Scripts newer than the version being installed are left alone."""
    result = plan("9.9.5", "9.9.7", ["9.9.4", "9.9.5"], run_missed=True)

    assert result["run"] == ["9.9.5", "9.9.7"]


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


def test_invalid_installed_version_is_rejected() -> None:
    """A version that cannot be compared stops the selection."""
    with pytest.raises(ValueError, match="dotted numeric version"):
        plan("10.0.0-dev", "10.0.0", [], run_missed=False)


def test_filter_module_exposes_the_filters() -> None:
    """Ansible finds both filters by name."""
    filters = upgrades.FilterModule().filters()

    assert filters["fwo_db_upgrade_plan"] is upgrades.upgrade_plan
    assert filters["fwo_db_upgrade_fresh_install_versions"] is upgrades.fresh_install_versions
