"""
Select the database upgrade scripts an installer run applies (#5838).

The database role records each upgrade script it applied in the table db_upgrade_history. These filters
decide, without a database, which scripts a fresh install records and which scripts an upgrade runs:

- regular scripts: installed version <= script version <= version being installed (re-runs the script of
  the installed version, which feature branches need while their latest script changes without a version bump)
- missed scripts: older than the installed version and never recorded, e.g. a script that develop added below
  the version of a feature branch; they only run when the installer is told to, see db_upgrade_run_missed_scripts
- changed scripts: older than the installed version and recorded with a hash that differs from the sha256 of the
  script file now, e.g. a script that develop changed after a feature branch installation had applied it; they run
  under the same condition as missed scripts
- baseline: on the first upgrade with tracking, every script older than the installed version is recorded as
  applied, because that is what the installer assumed before tracking existed
- adopt: recorded scripts without a hash, written before hashes were recorded or by hand, get the hash of the
  script file now, so that later changes are found; scripts recorded as skipped are never compared nor adopted

The hash covers the raw bytes of a script, so that every change counts, including comments and whitespace.
Plain Python without Ansible imports, so that the selection can be unit tested on its own.
"""

from __future__ import annotations

import hashlib
import re
from pathlib import Path, PurePath
from typing import TYPE_CHECKING, Any, NamedTuple

if TYPE_CHECKING:
    from collections.abc import Callable, Iterable, Mapping

UPGRADE_SCRIPT_SUFFIX = ".sql"
VERSION_PATTERN = re.compile(r"^\d+(\.\d+)*$")
SKIPPED_SOURCE = "skipped"


class RecordedScript(NamedTuple):
    """What db_upgrade_history holds about one upgrade script."""

    script_hash: str | None
    skipped: bool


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


def script_hash(script_path: str) -> str:
    """Return the sha256 of the raw bytes of an upgrade script, as hex digits."""
    return hashlib.sha256(Path(script_path).read_bytes()).hexdigest()


def script_hashes(script_paths: Iterable[str]) -> dict[str, str]:
    """Map the version of each upgrade script to the sha256 of its file."""
    return {version: script_hash(path) for version, path in script_paths_by_version(script_paths).items()}


def recorded_scripts(history_rows: Iterable[Mapping[str, Any]]) -> dict[str, RecordedScript]:
    """Map each version in db_upgrade_history to its stored hash and whether it was recorded as skipped."""
    if isinstance(history_rows, str):
        raise TypeError("expected the rows of db_upgrade_history, not a string")
    recorded: dict[str, RecordedScript] = {}
    for row in history_rows:
        recorded[row["script_version"]] = RecordedScript(row.get("script_hash"), row.get("source") == SKIPPED_SOURCE)
    return recorded


def changed_versions(
    versions: Iterable[str], recorded: Mapping[str, RecordedScript], hashes: Mapping[str, str]
) -> list[str]:
    """Return the versions recorded with a hash that differs from the hash of their script file now."""
    changed: list[str] = []
    for version in versions:
        record = recorded.get(version)
        if record is not None and not record.skipped and record.script_hash not in (None, hashes[version]):
            changed.append(version)
    return changed


def versions_without_hash(versions: Iterable[str], recorded: Mapping[str, RecordedScript]) -> list[str]:
    """Return the versions recorded without a hash, leaving out those recorded as skipped."""
    return [
        version
        for version in versions
        if version in recorded and recorded[version].script_hash is None and not recorded[version].skipped
    ]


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
    history_rows: Iterable[Mapping[str, Any]],
    run_missed: bool,
) -> dict[str, Any]:
    """
    Return which upgrade scripts to record as baseline, which to run and which to give a hash, all sorted by version.

    history_rows are the rows of db_upgrade_history, each with script_version, script_hash and source.

    Keys of the result:
    - tracking_start: no script has been recorded yet, this is the first upgrade with tracking
    - baseline: versions to record as applied without running them (only with tracking_start)
    - regular: versions from the installed version up to the version being installed
    - missed: versions below the installed version that were never recorded
    - changed: versions below the installed version whose script changed since it was recorded
    - run: versions to run, regular ones plus the missed and changed ones if run_missed is set
    - missed_not_run, changed_not_run: missed and changed versions that are not run because run_missed is not set
    - adopt: recorded versions without a hash that are not run; they get the hash of their script file now
    - paths: path of the script of each version in run
    - hashes: sha256 of the script file of each available version
    """
    installed = parse_version(installed_version)
    target = parse_version(target_version)
    paths_by_version = script_paths_by_version(script_paths)
    hashes = {version: script_hash(path) for version, path in paths_by_version.items()}
    available = sort_versions(paths_by_version)
    recorded = recorded_scripts(history_rows)

    tracking_start = len(recorded) == 0
    older_than_installed = [version for version in available if parse_version(version) < installed]
    baseline = older_than_installed if tracking_start else []

    regular = [version for version in available if installed <= parse_version(version) <= target]
    missed = [version for version in older_than_installed if version not in recorded and version not in baseline]
    changed = changed_versions(older_than_installed, recorded, hashes)
    run = sort_versions(regular + missed + changed) if run_missed else regular
    adopt = [version for version in versions_without_hash(available, recorded) if version not in run]

    return {
        "tracking_start": tracking_start,
        "baseline": baseline,
        "regular": regular,
        "missed": missed,
        "changed": changed,
        "run": run,
        "missed_not_run": [] if run_missed else missed,
        "changed_not_run": [] if run_missed else changed,
        "adopt": adopt,
        "paths": {version: paths_by_version[version] for version in run},
        "hashes": hashes,
    }


class FilterModule:
    """Ansible filters for the database upgrade bookkeeping."""

    def filters(self) -> dict[str, Callable[..., Any]]:
        """Return the filters by name."""
        return {
            "fwo_db_upgrade_fresh_install_versions": fresh_install_versions,
            "fwo_db_upgrade_plan": upgrade_plan,
            "fwo_db_upgrade_script_hashes": script_hashes,
        }
