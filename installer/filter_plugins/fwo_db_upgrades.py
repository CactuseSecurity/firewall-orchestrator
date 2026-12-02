"""
Select the database upgrade scripts an installer run applies (#5838).

The database role records each upgrade script it applied in the table db_upgrade_history. These filters
decide, without a database, which scripts a fresh install records and which scripts an upgrade runs:

- regular scripts: installed version <= script version <= version being installed (re-runs the script of
  the installed version, which feature branches need while their latest script changes without a version bump)
- missed scripts: older than the installed version and never recorded, e.g. a script that develop added below
  the version of a feature branch; they only run when the installer is told to, see db_upgrade_run_missed_scripts
- baseline: on the first upgrade with tracking, every script older than the installed version is recorded as
  applied, because that is what the installer assumed before tracking existed

Plain Python without Ansible imports, so that the selection can be unit tested on its own.
"""

from __future__ import annotations

import re
from pathlib import PurePath
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    from collections.abc import Callable, Iterable

UPGRADE_SCRIPT_SUFFIX = ".sql"
VERSION_PATTERN = re.compile(r"^\d+(\.\d+)*$")


def parse_version(version: str) -> tuple[int, ...]:
    """Return the numeric parts of a dotted version such as '9.9.5', raising ValueError for anything else."""
    if not VERSION_PATTERN.match(version):
        raise ValueError(f"'{version}' is not a dotted numeric version")
    return tuple(int(part) for part in version.split("."))


def script_version(script_path: str) -> str:
    """Return the version an upgrade script stands for: its file name without .sql."""
    file_name = PurePath(script_path).name
    if not file_name.endswith(UPGRADE_SCRIPT_SUFFIX):
        raise ValueError(f"upgrade script '{script_path}' does not end with {UPGRADE_SCRIPT_SUFFIX}")
    version = file_name[: -len(UPGRADE_SCRIPT_SUFFIX)]
    parse_version(version)
    return version


def script_paths_by_version(script_paths: Iterable[str]) -> dict[str, str]:
    """Map the version of each upgrade script to its path."""
    # lookup('fileglob') without wantlist returns the paths joined by commas, which would be read character by character
    if isinstance(script_paths, str):
        raise TypeError("expected a list of upgrade script paths, not a string")
    paths_by_version: dict[str, str] = {}
    for script_path in script_paths:
        version = script_version(script_path)
        if version in paths_by_version:
            raise ValueError(f"upgrade scripts '{paths_by_version[version]}' and '{script_path}' share a version")
        paths_by_version[version] = script_path
    return paths_by_version


def sort_versions(versions: Iterable[str]) -> list[str]:
    """Sort versions numerically, so that 9.10.0 follows 9.9.0."""
    return sorted(versions, key=parse_version)


def fresh_install_versions(script_paths: Iterable[str], target_version: str) -> list[str]:
    """
    Return the versions a fresh install records as applied: all scripts up to the version being installed.

    The creation scripts of the version being installed already contain the changes of these scripts.
    """
    target = parse_version(target_version)
    versions = script_paths_by_version(script_paths)
    return sort_versions(version for version in versions if parse_version(version) <= target)


def upgrade_plan(
    script_paths: Iterable[str],
    installed_version: str,
    target_version: str,
    applied_versions: Iterable[str],
    run_missed: bool,
) -> dict[str, Any]:
    """
    Return which upgrade scripts to record as baseline and which to run, all sorted by version.

    Keys of the result:
    - tracking_start: no script has been recorded yet, this is the first upgrade with tracking
    - baseline: versions to record as applied without running them (only with tracking_start)
    - regular: versions from the installed version up to the version being installed
    - missed: versions below the installed version that were never recorded
    - run: versions to run, regular ones plus the missed ones if run_missed is set
    - missed_not_run: missed versions that are not run because run_missed is not set
    - paths: path of the script of each version in run
    """
    installed = parse_version(installed_version)
    target = parse_version(target_version)
    paths_by_version = script_paths_by_version(script_paths)
    available = sort_versions(paths_by_version)
    recorded = set(applied_versions)

    tracking_start = len(recorded) == 0
    older_than_installed = [version for version in available if parse_version(version) < installed]
    baseline = older_than_installed if tracking_start else []
    recorded.update(baseline)

    regular = [version for version in available if installed <= parse_version(version) <= target]
    missed = [version for version in older_than_installed if version not in recorded]
    run = sort_versions(regular + missed) if run_missed else regular
    missed_not_run = [] if run_missed else missed

    return {
        "tracking_start": tracking_start,
        "baseline": baseline,
        "regular": regular,
        "missed": missed,
        "run": run,
        "missed_not_run": missed_not_run,
        "paths": {version: paths_by_version[version] for version in run},
    }


class FilterModule:
    """Ansible filters for the database upgrade bookkeeping."""

    def filters(self) -> dict[str, Callable[..., Any]]:
        """Return the filters by name."""
        return {
            "fwo_db_upgrade_fresh_install_versions": fresh_install_versions,
            "fwo_db_upgrade_plan": upgrade_plan,
        }
