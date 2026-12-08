"""
Policy test that keeps the Dependabot groups for the pip pins shared by the importer and the scripts in sync.

CI installs roles/importer/files/importer/requirements.txt and scripts/requirements.txt with one pip command, so a pin
present in both files must be bumped in both at once, or pip fails with ResolutionImpossible. .github/dependabot.yml
lists these shared pins in two groups and in the cooldown of the pip entry covering both directories; this test fails
when a pin becomes shared or stops being shared without the lists being updated.
"""

from __future__ import annotations

import re
from pathlib import Path
from typing import cast

import pytest
import yaml

REPOSITORY_ROOT = Path(__file__).parents[2]
DEPENDABOT_CONFIG_PATH = REPOSITORY_ROOT / ".github" / "dependabot.yml"
IMPORTER_DIRECTORY = "/roles/importer/files/importer"
SCRIPTS_DIRECTORY = "/scripts"
REQUIREMENTS_FILE_NAME = "requirements.txt"
IMPORTER_REQUIREMENTS_PATH = REPOSITORY_ROOT / IMPORTER_DIRECTORY.lstrip("/") / REQUIREMENTS_FILE_NAME
SCRIPTS_REQUIREMENTS_PATH = REPOSITORY_ROOT / SCRIPTS_DIRECTORY.lstrip("/") / REQUIREMENTS_FILE_NAME
PIP_ECOSYSTEM = "pip"
SHARED_GROUP = "importer-and-scripts-shared"
SHARED_SECURITY_GROUP = "importer-and-scripts-shared-security"
# the distribution name at the start of a requirement line, before extras, version specifiers or markers
REQUIREMENT_NAME_PATTERN = re.compile(r"^\s*([A-Za-z0-9][A-Za-z0-9._-]*)")
# PEP 503 normalization: runs of "-", "_" and "." are equivalent and names are case-insensitive
NAME_SEPARATOR_PATTERN = re.compile(r"[-_.]+")


def normalize_package_name(name: str) -> str:
    """Return the PEP 503 normalized form of a package name."""
    return NAME_SEPARATOR_PATTERN.sub("-", name).lower()


def requirement_names(text: str) -> set[str]:
    """Return the normalized package names of a requirements file, ignoring comments, options and markers."""
    names: set[str] = set()
    for line in text.splitlines():
        content = line.split("#", 1)[0].strip()
        if not content or content.startswith("-"):
            continue
        match = REQUIREMENT_NAME_PATTERN.match(content)
        if match:
            names.add(normalize_package_name(match.group(1)))
    return names


def shared_pip_entry(config: dict[str, object]) -> dict[str, object]:
    """Return the pip entry of the Dependabot config whose directories cover the importer and the scripts."""
    updates = cast("list[object]", config.get("updates") or [])
    for update in updates:
        if not isinstance(update, dict):
            continue
        entry = cast("dict[str, object]", update)
        directories = entry.get("directories")
        if (
            entry.get("package-ecosystem") == PIP_ECOSYSTEM
            and isinstance(directories, list)
            and {IMPORTER_DIRECTORY, SCRIPTS_DIRECTORY} <= set(cast("list[object]", directories))
        ):
            return entry
    msg = f"no pip entry in dependabot.yml covers both {IMPORTER_DIRECTORY} and {SCRIPTS_DIRECTORY}"
    raise AssertionError(msg)


def string_list(value: object) -> list[str]:
    """Return a YAML list as a list of strings, or an empty list if the value is not a list."""
    if not isinstance(value, list):
        return []
    return [str(item) for item in cast("list[object]", value)]


def group_patterns(entry: dict[str, object], group_name: str) -> set[str]:
    """Return the normalized patterns of a group of a Dependabot entry."""
    groups = cast("dict[str, object]", entry.get("groups") or {})
    if group_name not in groups:
        msg = f"group {group_name} is missing from the shared pip entry"
        raise AssertionError(msg)
    group = cast("dict[str, object]", groups[group_name] or {})
    return {normalize_package_name(pattern) for pattern in string_list(group.get("patterns"))}


def cooldown_includes(entry: dict[str, object]) -> set[str]:
    """Return the normalized package names in the cooldown include list of a Dependabot entry."""
    cooldown = entry.get("cooldown")
    if not isinstance(cooldown, dict):
        return set()
    return {normalize_package_name(name) for name in string_list(cast("dict[str, object]", cooldown).get("include"))}


def shared_pin_drift(config: dict[str, object], importer_requirements: str, scripts_requirements: str) -> list[str]:
    """Return a description of every way the Dependabot config disagrees with the pins shared by both files."""
    shared = requirement_names(importer_requirements) & requirement_names(scripts_requirements)
    entry = shared_pip_entry(config)
    problems: list[str] = []
    for group_name in (SHARED_GROUP, SHARED_SECURITY_GROUP):
        patterns = group_patterns(entry, group_name)
        if missing := sorted(shared - patterns):
            problems.append(f"{group_name} lacks shared pins {missing}")
        if extra := sorted(patterns - shared):
            problems.append(f"{group_name} lists pins that are not shared {extra}")
    if missing_cooldown := sorted(shared - cooldown_includes(entry)):
        problems.append(f"cooldown.include lacks shared pins {missing_cooldown}")
    return problems


def load_dependabot_config() -> dict[str, object]:
    """Return the parsed .github/dependabot.yml."""
    return cast("dict[str, object]", yaml.safe_load(DEPENDABOT_CONFIG_PATH.read_text(encoding="utf-8")))


def test_dependabot_groups_match_shared_pip_pins() -> None:
    importer_requirements = IMPORTER_REQUIREMENTS_PATH.read_text(encoding="utf-8")
    scripts_requirements = SCRIPTS_REQUIREMENTS_PATH.read_text(encoding="utf-8")
    assert shared_pin_drift(load_dependabot_config(), importer_requirements, scripts_requirements) == []


def test_requirement_names_ignores_specifiers_markers_and_comments() -> None:
    text = (
        "# comment\n"
        "-r other.txt\n"
        "pre-commit==4.7.0; python_version >= '3.11'\n"
        "pre-commit==4.6.2; python_version < '3.11'\n"
        "GitPython==3.2.1  # trailing comment\n"
        "Some_Package.Name[extra]>=1.0\n"
        "\n"
    )
    assert requirement_names(text) == {"pre-commit", "gitpython", "some-package-name"}


def test_shared_pip_entry_requires_both_directories() -> None:
    config: dict[str, object] = {
        "updates": [{"package-ecosystem": PIP_ECOSYSTEM, "directories": [IMPORTER_DIRECTORY]}],
    }
    with pytest.raises(AssertionError, match="no pip entry"):
        shared_pip_entry(config)


IMPORTER_SAMPLE = "requests==2.0\nurllib3==2.0\npydantic==2.0\n"
SCRIPTS_SAMPLE = "Requests==2.0\nurllib3==2.0; python_version >= '3.11'\nGitPython==3.0\n"


def sample_config(shared: list[str], security: list[str], cooldown: list[str]) -> dict[str, object]:
    """Return a Dependabot config with one shared pip entry built from the given lists."""
    return {
        "updates": [
            {"package-ecosystem": "github-actions", "directory": "/"},
            {
                "package-ecosystem": PIP_ECOSYSTEM,
                "directories": [IMPORTER_DIRECTORY, SCRIPTS_DIRECTORY],
                "groups": {
                    SHARED_GROUP: {"group-by": "dependency-name", "patterns": shared},
                    SHARED_SECURITY_GROUP: {"applies-to": "security-updates", "patterns": security},
                },
                "cooldown": {"default-days": 30, "include": ["ruff", *cooldown]},
            },
        ],
    }


def test_shared_pin_drift_accepts_matching_config() -> None:
    config = sample_config(["requests", "urllib3"], ["urllib3", "requests"], ["requests", "urllib3"])
    assert shared_pin_drift(config, IMPORTER_SAMPLE, SCRIPTS_SAMPLE) == []


@pytest.mark.parametrize(
    ("config", "importer", "scripts", "expected"),
    [
        (
            sample_config(["requests"], ["requests", "urllib3"], ["requests", "urllib3"]),
            IMPORTER_SAMPLE,
            SCRIPTS_SAMPLE,
            [f"{SHARED_GROUP} lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests"], ["requests", "urllib3"]),
            IMPORTER_SAMPLE,
            SCRIPTS_SAMPLE,
            [f"{SHARED_SECURITY_GROUP} lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests"]),
            IMPORTER_SAMPLE,
            SCRIPTS_SAMPLE,
            ["cooldown.include lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests", "urllib3"]),
            IMPORTER_SAMPLE + "gitpython==3.0\n",
            SCRIPTS_SAMPLE,
            [
                f"{SHARED_GROUP} lacks shared pins ['gitpython']",
                f"{SHARED_SECURITY_GROUP} lacks shared pins ['gitpython']",
                "cooldown.include lacks shared pins ['gitpython']",
            ],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests", "urllib3"]),
            IMPORTER_SAMPLE,
            "requests==2.0\n",
            [
                f"{SHARED_GROUP} lists pins that are not shared ['urllib3']",
                f"{SHARED_SECURITY_GROUP} lists pins that are not shared ['urllib3']",
            ],
        ),
    ],
    ids=["group", "security-group", "cooldown", "new-shared-pin", "pin-no-longer-shared"],
)
def test_shared_pin_drift_detects_drift(
    config: dict[str, object], importer: str, scripts: str, expected: list[str]
) -> None:
    assert shared_pin_drift(config, importer, scripts) == expected


def test_shared_pin_drift_reports_missing_group() -> None:
    config: dict[str, object] = {
        "updates": [
            {
                "package-ecosystem": PIP_ECOSYSTEM,
                "directories": [IMPORTER_DIRECTORY, SCRIPTS_DIRECTORY],
                "groups": {SHARED_GROUP: {"patterns": ["requests", "urllib3"]}},
            },
        ],
    }
    with pytest.raises(AssertionError, match=SHARED_SECURITY_GROUP):
        shared_pin_drift(config, IMPORTER_SAMPLE, SCRIPTS_SAMPLE)
