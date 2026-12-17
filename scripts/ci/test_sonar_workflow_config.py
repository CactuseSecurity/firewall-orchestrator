"""
Tests for the analysis scope of the Sonar workflows (documentation/developer-docs/github/sonarcloud-workflow.md).

Both workflows pass sonar.exclusions to the scanner. That value replaces the sonar.exclusions setting of the SonarCloud
project, so both workflows must pass the same complete list, and the list must never hide upgrade scripts that can still
change.
"""

from __future__ import annotations

import re
from pathlib import Path
from typing import Any

import pytest
import yaml

REPOSITORY_ROOT = Path(__file__).parents[2]
WORKFLOW_DIRECTORY = REPOSITORY_ROOT / ".github" / "workflows"
SONAR_WORKFLOW_PATHS = (WORKFLOW_DIRECTORY / "sonarcloud.yml", WORKFLOW_DIRECTORY / "sonarcloud-pr.yml")
UPGRADE_DIRECTORY = REPOSITORY_ROOT / "roles" / "database" / "files" / "upgrade"
ANALYZE_JOB = "analyze"
EXCLUSIONS_VARIABLE = "SONAR_EXCLUSIONS"
EXCLUSIONS_ARGUMENT = '/d:sonar.exclusions="${SONAR_EXCLUSIONS}"'
SCANNER_BEGIN_COMMAND = "dotnet-sonarscanner begin"
# the SonarCloud project setting that the workflow value replaces
PROJECT_EXCLUSIONS = (".agents/**",)
VERSION_PART_PATTERN = re.compile(r"\d+")


def read_analyze_job(path: Path) -> dict[str, Any]:
    document: dict[str, Any] = yaml.safe_load(path.read_text(encoding="utf-8"))
    return document["jobs"][ANALYZE_JOB]


def read_exclusions(path: Path) -> list[str]:
    value: str = read_analyze_job(path)["env"][EXCLUSIONS_VARIABLE]
    return [pattern.strip() for pattern in value.split(",")]


def sonar_glob_to_regex(pattern: str) -> re.Pattern[str]:
    """Translate a Sonar path pattern: ** spans directories, * and ? stay within one path segment."""
    parts: list[str] = []
    index = 0
    while index < len(pattern):
        if pattern.startswith("**/", index):
            parts.append("(?:.*/)?")
            index += len("**/")
        elif pattern.startswith("**", index):
            parts.append(".*")
            index += len("**")
        elif pattern[index] == "*":
            parts.append("[^/]*")
            index += 1
        elif pattern[index] == "?":
            parts.append("[^/]")
            index += 1
        else:
            parts.append(re.escape(pattern[index]))
            index += 1
    return re.compile("".join(parts) + r"\Z")


def is_excluded(relative_path: str, patterns: list[str]) -> bool:
    return any(sonar_glob_to_regex(pattern).match(relative_path) for pattern in patterns)


def version_key(path: Path) -> tuple[int, ...]:
    return tuple(int(part) for part in VERSION_PART_PATTERN.findall(path.stem))


def scanner_begin_commands(path: Path) -> list[str]:
    steps: list[dict[str, Any]] = read_analyze_job(path)["steps"]
    return [str(step.get("run", "")) for step in steps if SCANNER_BEGIN_COMMAND in str(step.get("run", ""))]


@pytest.mark.parametrize(
    ("pattern", "path", "expected"),
    [
        (".agents/**", ".agents/AGENTS.md", True),
        (".agents/**", "roles/.agents/x", False),
        ("roles/database/files/upgrade/8.*.sql", "roles/database/files/upgrade/8.0.3.sql", True),
        ("roles/database/files/upgrade/8.*.sql", "roles/database/files/upgrade/9.8.1.sql", False),
        ("roles/database/files/upgrade/8.*.sql", "roles/database/files/upgrade/sub/8.0.3.sql", False),
        ("**/bootstrap-icons/**", "roles/ui/css/bootstrap-icons/bootstrap-icons.css", True),
        ("a?c", "abc", True),
        ("a?c", "a/c", False),
    ],
)
def test_sonar_glob_to_regex(pattern: str, path: str, expected: bool) -> None:
    assert bool(sonar_glob_to_regex(pattern).match(path)) is expected


def test_sonar_workflows_pass_the_same_exclusions() -> None:
    branch_exclusions, pull_request_exclusions = (read_exclusions(path) for path in SONAR_WORKFLOW_PATHS)
    assert branch_exclusions == pull_request_exclusions


@pytest.mark.parametrize("workflow_path", SONAR_WORKFLOW_PATHS, ids=lambda path: path.name)
def test_sonar_workflow_keeps_the_project_exclusions(workflow_path: Path) -> None:
    assert set(PROJECT_EXCLUSIONS) <= set(read_exclusions(workflow_path))


@pytest.mark.parametrize("workflow_path", SONAR_WORKFLOW_PATHS, ids=lambda path: path.name)
def test_sonar_workflow_passes_the_exclusions_to_the_scanner(workflow_path: Path) -> None:
    commands = scanner_begin_commands(workflow_path)
    assert commands
    assert all(EXCLUSIONS_ARGUMENT in command for command in commands)


@pytest.mark.parametrize("workflow_path", SONAR_WORKFLOW_PATHS, ids=lambda path: path.name)
def test_sonar_workflow_analyzes_current_upgrade_scripts(workflow_path: Path) -> None:
    # only shipped upgrade scripts of closed major versions may be excluded, never the ones that can still change
    newest_upgrade_script = max(UPGRADE_DIRECTORY.glob("*.sql"), key=version_key)
    relative_path = newest_upgrade_script.relative_to(REPOSITORY_ROOT).as_posix()
    assert not is_excluded(relative_path, read_exclusions(workflow_path))


@pytest.mark.parametrize("workflow_path", SONAR_WORKFLOW_PATHS, ids=lambda path: path.name)
def test_sonar_workflow_exclusions_match_existing_files(workflow_path: Path) -> None:
    # a pattern without any match is a typo or a leftover and hides nothing
    for pattern in read_exclusions(workflow_path):
        if pattern in PROJECT_EXCLUSIONS:
            continue
        assert matches_any_file(pattern), pattern


def matches_any_file(pattern: str) -> bool:
    """Search below the fixed directory part of the pattern only, not the whole repository."""
    fixed_directory = pattern.split("*", 1)[0].split("?", 1)[0].rpartition("/")[0]
    regex = sonar_glob_to_regex(pattern)
    candidates = (REPOSITORY_ROOT / fixed_directory).rglob("*")
    return any(regex.match(path.relative_to(REPOSITORY_ROOT).as_posix()) for path in candidates if path.is_file())
