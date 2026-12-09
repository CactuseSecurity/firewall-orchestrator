"""
Policy test that keeps the Dependabot groups for the pip pins shared by the requirements files in sync.

The installer (requirements.txt), the importer (roles/importer/files/importer/requirements.txt) and the scripts
(scripts/requirements.txt) pin some packages in more than one file. CI installs the importer and scripts files with one
pip command, so a mismatched pin fails with ResolutionImpossible, and the installer pins are meant to move in step too.
.github/dependabot.yml covers all three directories with one pip entry and lists the pins shared by at least two of the
files in two groups and in the cooldown of that entry. This test fails when a pin becomes shared without being added to
the groups and the cooldown, or stops being shared but stays in the groups; the cooldown also holds other packages
(ruff), so a pin that is no longer shared may stay there, and cryptography is left out of it on purpose. It also fails
when the shared group loses group-by: dependency-name, when either shared group applies to the wrong update type, or
when another group of the same update type comes first and would take the shared pins.
"""

from __future__ import annotations

import re
from collections import Counter
from pathlib import Path
from typing import TYPE_CHECKING, cast

import pytest
import yaml

if TYPE_CHECKING:
    from collections.abc import Sequence

REPOSITORY_ROOT = Path(__file__).parents[2]
DEPENDABOT_CONFIG_PATH = REPOSITORY_ROOT / ".github" / "dependabot.yml"
ROOT_DIRECTORY = "/"
IMPORTER_DIRECTORY = "/roles/importer/files/importer"
SCRIPTS_DIRECTORY = "/scripts"
SHARED_DIRECTORIES = (ROOT_DIRECTORY, IMPORTER_DIRECTORY, SCRIPTS_DIRECTORY)
REQUIREMENTS_FILE_NAME = "requirements.txt"
REQUIREMENTS_PATHS = tuple(
    REPOSITORY_ROOT / directory.lstrip("/") / REQUIREMENTS_FILE_NAME for directory in SHARED_DIRECTORIES
)
# a pin is shared, and must be grouped, when it occurs in at least this many requirements files
SHARED_PIN_MIN_FILES = 2
PIP_ECOSYSTEM = "pip"
SHARED_GROUP = "pip-shared"
SHARED_SECURITY_GROUP = "pip-shared-security"
# Shared pins left out of the cooldown on purpose: cryptography keeps Dependabot's default cooldown, as it had before
# the installer requirements joined the shared entry (see the cooldown comment in dependabot.yml).
COOLDOWN_EXCEPTIONS = frozenset({"cryptography"})
GROUP_BY_KEY = "group-by"
GROUP_BY_DEPENDENCY_NAME = "dependency-name"
APPLIES_TO_KEY = "applies-to"
VERSION_UPDATES = "version-updates"
SECURITY_UPDATES = "security-updates"
# the update type each shared group must apply to
SHARED_GROUP_UPDATE_TYPES = ((SHARED_GROUP, VERSION_UPDATES), (SHARED_SECURITY_GROUP, SECURITY_UPDATES))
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


def shared_pin_names(requirements: Sequence[str]) -> set[str]:
    """Return the normalized package names pinned in at least SHARED_PIN_MIN_FILES of the requirements files."""
    counts = Counter(name for text in requirements for name in requirement_names(text))
    return {name for name, count in counts.items() if count >= SHARED_PIN_MIN_FILES}


def shared_pip_entry(config: dict[str, object]) -> dict[str, object]:
    """Return the pip entry of the Dependabot config whose directories cover the root, the importer and the scripts."""
    updates = cast("list[object]", config.get("updates") or [])
    for update in updates:
        if not isinstance(update, dict):
            continue
        entry = cast("dict[str, object]", update)
        directories = entry.get("directories")
        if (
            entry.get("package-ecosystem") == PIP_ECOSYSTEM
            and isinstance(directories, list)
            and set(SHARED_DIRECTORIES) <= set(cast("list[object]", directories))
        ):
            return entry
    msg = f"no pip entry in dependabot.yml covers all of {list(SHARED_DIRECTORIES)}"
    raise AssertionError(msg)


def string_list(value: object) -> list[str]:
    """Return a YAML list as a list of strings, or an empty list if the value is not a list."""
    if not isinstance(value, list):
        return []
    return [str(item) for item in cast("list[object]", value)]


def entry_groups(entry: dict[str, object]) -> dict[str, dict[str, object]]:
    """Return the groups of a Dependabot entry in file order, with an empty mapping for a group that is not a mapping."""
    groups = entry.get("groups")
    if not isinstance(groups, dict):
        return {}
    return {
        str(name): cast("dict[str, object]", group) if isinstance(group, dict) else {}
        for name, group in cast("dict[object, object]", groups).items()
    }


def group_patterns(entry: dict[str, object], group_name: str) -> set[str]:
    """Return the normalized patterns of a group of a Dependabot entry."""
    groups = entry_groups(entry)
    if group_name not in groups:
        msg = f"group {group_name} is missing from the shared pip entry"
        raise AssertionError(msg)
    return {normalize_package_name(pattern) for pattern in string_list(groups[group_name].get("patterns"))}


def group_update_type(group: dict[str, object]) -> str:
    """Return the update type a group applies to; Dependabot defaults to version updates."""
    return str(group.get(APPLIES_TO_KEY) or VERSION_UPDATES)


def group_settings_drift(entry: dict[str, object]) -> list[str]:
    """Return the settings of the shared groups that no longer split the shared pins as intended."""
    groups = entry_groups(entry)
    problems: list[str] = []
    if groups.get(SHARED_GROUP, {}).get(GROUP_BY_KEY) != GROUP_BY_DEPENDENCY_NAME:
        problems.append(f"{SHARED_GROUP} must set {GROUP_BY_KEY}: {GROUP_BY_DEPENDENCY_NAME}")
    for group_name, update_type in SHARED_GROUP_UPDATE_TYPES:
        if group_name in groups and group_update_type(groups[group_name]) != update_type:
            problems.append(f"{group_name} must set {APPLIES_TO_KEY}: {update_type}")
    return problems


def group_order_drift(entry: dict[str, object]) -> list[str]:
    """Return the shared groups preceded by another group of the same update type, which would take their pins."""
    groups = entry_groups(entry)
    group_names = list(groups)
    problems: list[str] = []
    for group_name, update_type in SHARED_GROUP_UPDATE_TYPES:
        if group_name not in groups:
            continue
        preceding_names = group_names[: group_names.index(group_name)]
        if earlier := [name for name in preceding_names if group_update_type(groups[name]) == update_type]:
            problems.append(f"{group_name} must come before {earlier}: Dependabot uses the first group that matches")
    return problems


def cooldown_includes(entry: dict[str, object]) -> set[str]:
    """Return the normalized package names in the cooldown include list of a Dependabot entry."""
    cooldown = entry.get("cooldown")
    if not isinstance(cooldown, dict):
        return set()
    return {normalize_package_name(name) for name in string_list(cast("dict[str, object]", cooldown).get("include"))}


def shared_pin_drift(config: dict[str, object], requirements: Sequence[str]) -> list[str]:
    """Return a description of every way the Dependabot config disagrees with the pins shared by the files."""
    shared = shared_pin_names(requirements)
    entry = shared_pip_entry(config)
    problems: list[str] = []
    for group_name in (SHARED_GROUP, SHARED_SECURITY_GROUP):
        patterns = group_patterns(entry, group_name)
        if missing := sorted(shared - patterns):
            problems.append(f"{group_name} lacks shared pins {missing}")
        if extra := sorted(patterns - shared):
            problems.append(f"{group_name} lists pins that are not shared {extra}")
    if missing_cooldown := sorted(shared - COOLDOWN_EXCEPTIONS - cooldown_includes(entry)):
        problems.append(f"cooldown.include lacks shared pins {missing_cooldown}")
    return problems + group_settings_drift(entry) + group_order_drift(entry)


def load_dependabot_config() -> dict[str, object]:
    """Return the parsed .github/dependabot.yml."""
    return cast("dict[str, object]", yaml.safe_load(DEPENDABOT_CONFIG_PATH.read_text(encoding="utf-8")))


def test_dependabot_groups_match_shared_pip_pins() -> None:
    requirements = [path.read_text(encoding="utf-8") for path in REQUIREMENTS_PATHS]
    assert shared_pin_drift(load_dependabot_config(), requirements) == []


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


def test_shared_pin_names_counts_pins_in_at_least_two_files() -> None:
    texts = ["requests==2.0\ncryptography==1.0\n", "cryptography==1.0\nnetaddr==1.0\n", "Requests==2.0\npydantic==2\n"]
    assert shared_pin_names(texts) == {"cryptography", "requests"}


def test_shared_pip_entry_requires_all_three_directories() -> None:
    config: dict[str, object] = {
        "updates": [{"package-ecosystem": PIP_ECOSYSTEM, "directories": [IMPORTER_DIRECTORY, SCRIPTS_DIRECTORY]}],
    }
    with pytest.raises(AssertionError, match="no pip entry"):
        shared_pip_entry(config)


ROOT_SAMPLE = "ansible==12.0\npsycopg2-binary==2.9\n"
IMPORTER_SAMPLE = "requests==2.0\nurllib3==2.0\npydantic==2.0\n"
SCRIPTS_SAMPLE = "Requests==2.0\nurllib3==2.0; python_version >= '3.11'\nGitPython==3.0\n"
SAMPLE_REQUIREMENTS = [ROOT_SAMPLE, IMPORTER_SAMPLE, SCRIPTS_SAMPLE]


SAMPLE_PINS = ["requests", "urllib3"]
BUNDLE_GROUP = "pip-importer-minor-and-patch"


def sample_groups(shared: list[str], security: list[str]) -> dict[str, object]:
    """Return the groups of the shared pip entry in the order dependabot.yml uses: shared, security, bundle."""
    return {
        SHARED_GROUP: {"group-by": "dependency-name", "patterns": shared},
        SHARED_SECURITY_GROUP: {"applies-to": "security-updates", "patterns": security},
        BUNDLE_GROUP: {"update-types": ["minor", "patch"]},
    }


def config_with_groups(groups: dict[str, object], cooldown: list[str]) -> dict[str, object]:
    """Return a Dependabot config with one shared pip entry that has the given groups and cooldown list."""
    return {
        "updates": [
            {"package-ecosystem": "github-actions", "directory": "/"},
            {
                "package-ecosystem": PIP_ECOSYSTEM,
                "directories": list(SHARED_DIRECTORIES),
                "groups": groups,
                "cooldown": {"default-days": 30, "include": ["ruff", *cooldown]},
            },
        ],
    }


def sample_config(shared: list[str], security: list[str], cooldown: list[str]) -> dict[str, object]:
    """Return a Dependabot config with one shared pip entry built from the given lists."""
    return config_with_groups(sample_groups(shared, security), cooldown)


def test_shared_pin_drift_accepts_matching_config() -> None:
    config = sample_config(["requests", "urllib3"], ["urllib3", "requests"], ["requests", "urllib3"])
    assert shared_pin_drift(config, SAMPLE_REQUIREMENTS) == []


def test_shared_pin_drift_requires_shared_group_before_bundle() -> None:
    groups = sample_groups(SAMPLE_PINS, SAMPLE_PINS)
    reordered = {BUNDLE_GROUP: groups[BUNDLE_GROUP], **groups}
    config = config_with_groups(reordered, SAMPLE_PINS)
    assert shared_pin_drift(config, SAMPLE_REQUIREMENTS) == [
        f"{SHARED_GROUP} must come before ['{BUNDLE_GROUP}']: Dependabot uses the first group that matches",
    ]


def test_shared_pin_drift_requires_security_group_before_other_security_groups() -> None:
    other_security_group = {"other-security": {"applies-to": "security-updates", "patterns": ["*"]}}
    config = config_with_groups({**other_security_group, **sample_groups(SAMPLE_PINS, SAMPLE_PINS)}, SAMPLE_PINS)
    assert shared_pin_drift(config, SAMPLE_REQUIREMENTS) == [
        f"{SHARED_SECURITY_GROUP} must come before ['other-security']: Dependabot uses the first group that matches",
    ]


def test_shared_pin_drift_requires_group_by_dependency_name() -> None:
    groups = {**sample_groups(SAMPLE_PINS, SAMPLE_PINS), SHARED_GROUP: {"patterns": SAMPLE_PINS}}
    config = config_with_groups(groups, SAMPLE_PINS)
    assert shared_pin_drift(config, SAMPLE_REQUIREMENTS) == [
        f"{SHARED_GROUP} must set group-by: dependency-name",
    ]


def test_shared_pin_drift_requires_security_group_to_apply_to_security_updates() -> None:
    groups = {**sample_groups(SAMPLE_PINS, SAMPLE_PINS), SHARED_SECURITY_GROUP: {"patterns": SAMPLE_PINS}}
    config = config_with_groups(groups, SAMPLE_PINS)
    assert shared_pin_drift(config, SAMPLE_REQUIREMENTS) == [
        f"{SHARED_SECURITY_GROUP} must set applies-to: security-updates",
    ]


@pytest.mark.parametrize(
    ("config", "requirements", "expected"),
    [
        (
            sample_config(["requests"], ["requests", "urllib3"], ["requests", "urllib3"]),
            SAMPLE_REQUIREMENTS,
            [f"{SHARED_GROUP} lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests"], ["requests", "urllib3"]),
            SAMPLE_REQUIREMENTS,
            [f"{SHARED_SECURITY_GROUP} lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests"]),
            SAMPLE_REQUIREMENTS,
            ["cooldown.include lacks shared pins ['urllib3']"],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests", "urllib3"]),
            [ROOT_SAMPLE, IMPORTER_SAMPLE + "gitpython==3.0\n", SCRIPTS_SAMPLE],
            [
                f"{SHARED_GROUP} lacks shared pins ['gitpython']",
                f"{SHARED_SECURITY_GROUP} lacks shared pins ['gitpython']",
                "cooldown.include lacks shared pins ['gitpython']",
            ],
        ),
        (
            sample_config(["requests", "urllib3"], ["requests", "urllib3"], ["requests", "urllib3"]),
            [ROOT_SAMPLE, IMPORTER_SAMPLE, "requests==2.0\n"],
            [
                f"{SHARED_GROUP} lists pins that are not shared ['urllib3']",
                f"{SHARED_SECURITY_GROUP} lists pins that are not shared ['urllib3']",
            ],
        ),
        (
            sample_config(SAMPLE_PINS, SAMPLE_PINS, SAMPLE_PINS),
            [ROOT_SAMPLE + "pydantic==2.0\n", IMPORTER_SAMPLE, SCRIPTS_SAMPLE],
            [
                f"{SHARED_GROUP} lacks shared pins ['pydantic']",
                f"{SHARED_SECURITY_GROUP} lacks shared pins ['pydantic']",
                "cooldown.include lacks shared pins ['pydantic']",
            ],
        ),
    ],
    ids=["group", "security-group", "cooldown", "new-shared-pin", "pin-no-longer-shared", "root-and-importer-pin"],
)
def test_shared_pin_drift_detects_drift(
    config: dict[str, object], requirements: list[str], expected: list[str]
) -> None:
    assert shared_pin_drift(config, requirements) == expected


def test_shared_pin_drift_reports_missing_group() -> None:
    config: dict[str, object] = {
        "updates": [
            {
                "package-ecosystem": PIP_ECOSYSTEM,
                "directories": list(SHARED_DIRECTORIES),
                "groups": {SHARED_GROUP: {"patterns": ["requests", "urllib3"]}},
            },
        ],
    }
    with pytest.raises(AssertionError, match=SHARED_SECURITY_GROUP):
        shared_pin_drift(config, SAMPLE_REQUIREMENTS)


def test_shared_pin_drift_exempts_cryptography_from_the_cooldown() -> None:
    pins = [*SAMPLE_PINS, "cryptography"]
    requirements = [ROOT_SAMPLE + "cryptography==50.0\n", IMPORTER_SAMPLE + "cryptography==50.0\n", SCRIPTS_SAMPLE]
    assert shared_pin_drift(sample_config(pins, pins, SAMPLE_PINS), requirements) == []
