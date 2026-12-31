"""Unit tests for the test plan of the FWO Test Install workflow, see scripts/ci/install_plan.py."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest
import yaml

from scripts.ci.install_plan import (
    ALL_INSTALL_OS,
    ALL_PYTHON_VERSIONS,
    ANSIBLE_CORE_218_OS,
    DEFAULT_INSTALL_OS,
    FULL_SCENARIO,
    INSTALL_LABELS,
    INSTALL_TEST_FLAGS,
    PULL_REQUEST_PYTHON_VERSIONS,
    REQUIRED_INSTALL_LABEL,
    SPLIT_SCENARIOS,
    Plan,
    RunEvent,
    ansible_files,
    is_merged_run,
    main,
    read_changed_files,
    render_outputs,
    render_summary,
    select_plan,
)

REPOSITORY_ROOT = Path(__file__).parents[2]
WORKFLOW_PATH = REPOSITORY_ROOT / ".github" / "workflows" / "test-install.yml"
ROLE_DIRECTORIES_WITH_ANSIBLE_CODE = ("tasks", "handlers", "templates", "defaults", "vars", "meta")
ANSIBLE_PATHS = (
    "site.yml",
    "ansible.cfg",
    "requirements.txt",
    "inventory/group_vars/all.yml",
    "installer/collections/requirements.yml",
    "installer/callback_plugins/fwo_role_durations.py",
    "installer/filter_plugins/fwo_db_upgrades.py",
    "scripts/run-playbook-with-sudo.sh",
    "scripts/install-ansible-from-venv.sh",
    "scripts/re-activate-ui.yml",
    "roles/lib/tasks/main.yml",
    "roles/ui/templates/fworch-ui.service.j2",
    "roles/api/handlers/main.yml",
    "roles/database/defaults/main.yml",
    "roles/common/vars/main.yml",
    "roles/common/meta/main.yml",
    ".github/workflows/test-install.yml",
    "scripts/ci/install_plan.py",
)
NON_ANSIBLE_PATHS = (
    "roles/ui/files/FWO.UI/Pages/Index.razor",
    "roles/importer/files/importer/requirements.txt",
    "roles/database/files/upgrade/9.9.3.sql",
    "documentation/revision-history.md",
    "scripts/customizing/test_customizing_api.py",
    "scripts/tests/test-sample-auth-data.sh",
    "my-site.yml",
    "roles/tasks/main.yml",
    ".github/workflows/sonarcloud-pr.yml",
)


def pull_request(changed_files: list[str] | None = None, head_ref: str = "feature/x") -> RunEvent:
    """Build the event of a pull request into develop."""
    return RunEvent(
        event_name="pull_request",
        ref="refs/pull/1/merge",
        head_ref=head_ref,
        changed_files=changed_files or [],
    )


def workflow_jobs() -> dict[str, Any]:
    """Return the jobs of the test install workflow as parsed YAML."""
    workflow: dict[str, Any] = yaml.safe_load(WORKFLOW_PATH.read_text(encoding="utf-8"))
    jobs: dict[str, Any] = workflow["jobs"]
    return jobs


class TestMergedRun:
    @pytest.mark.parametrize("ref", ["refs/heads/develop", "refs/heads/main"])
    def test_push_to_develop_or_main_is_a_merged_run(self, ref: str) -> None:
        assert is_merged_run(RunEvent(event_name="push", ref=ref))

    def test_push_to_another_branch_is_no_merged_run(self) -> None:
        assert not is_merged_run(RunEvent(event_name="push", ref="refs/heads/feature/x"))

    def test_manual_run_with_full_plan_is_a_merged_run(self) -> None:
        assert is_merged_run(RunEvent(event_name="workflow_dispatch", ref="refs/heads/x", full_requested=True))

    def test_manual_run_without_full_plan_is_no_merged_run(self) -> None:
        assert not is_merged_run(RunEvent(event_name="workflow_dispatch", ref="refs/heads/x"))

    def test_pull_request_is_no_merged_run(self) -> None:
        assert not is_merged_run(pull_request())


class TestAnsibleFiles:
    @pytest.mark.parametrize("path", ANSIBLE_PATHS)
    def test_ansible_paths_are_recognized(self, path: str) -> None:
        assert ansible_files([path]) == [path]

    @pytest.mark.parametrize("path", NON_ANSIBLE_PATHS)
    def test_other_paths_are_ignored(self, path: str) -> None:
        assert ansible_files([path]) == []

    def test_every_role_directory_with_ansible_code_is_recognized(self) -> None:
        role_directories = sorted(path for path in (REPOSITORY_ROOT / "roles").glob("*/*") if path.is_dir())
        for directory in role_directories:
            relative_path = f"{directory.relative_to(REPOSITORY_ROOT).as_posix()}/main.yml"
            expected = [relative_path] if directory.name in ROLE_DIRECTORIES_WITH_ANSIBLE_CODE else []
            assert ansible_files([relative_path]) == expected, directory


class TestSelectPlan:
    def test_merged_run_runs_everything(self) -> None:
        plan = select_plan(RunEvent(event_name="push", ref="refs/heads/develop"))
        assert plan.install_os == ALL_INSTALL_OS
        assert plan.python_versions == ALL_PYTHON_VERSIONS

    def test_plain_pull_request_installs_once_and_tests_python_3_11(self) -> None:
        plan = select_plan(pull_request(["roles/ui/files/FWO.UI/Pages/Index.razor"]))
        assert plan.install_os == [DEFAULT_INSTALL_OS]
        assert plan.python_versions == PULL_REQUEST_PYTHON_VERSIONS

    def test_pull_request_with_ansible_change_also_installs_with_ansible_core_2_18(self) -> None:
        plan = select_plan(pull_request(["documentation/x.md", "roles/lib/tasks/main.yml"]))
        assert plan.install_os == [ANSIBLE_CORE_218_OS, DEFAULT_INSTALL_OS]
        assert "roles/lib/tasks/main.yml" in plan.reasons[0]

    def test_dependabot_pip_pull_request_tests_every_python_version(self) -> None:
        plan = select_plan(pull_request(["scripts/requirements.txt"], head_ref="dependabot/pip/develop/x-1.2"))
        assert plan.install_os == [DEFAULT_INSTALL_OS]
        assert plan.python_versions == ALL_PYTHON_VERSIONS

    def test_dependabot_pip_update_of_installer_requirements_also_installs_with_ansible_core_2_18(self) -> None:
        plan = select_plan(pull_request(["requirements.txt"], head_ref="dependabot/pip/develop/ansible-12.4"))
        assert plan.install_os == [ANSIBLE_CORE_218_OS, DEFAULT_INSTALL_OS]
        assert plan.python_versions == ALL_PYTHON_VERSIONS
        assert len(plan.reasons) == 2  # noqa: PLR2004

    def test_other_dependabot_pull_request_keeps_python_3_11(self) -> None:
        plan = select_plan(pull_request(["roles/FWO.sln"], head_ref="dependabot/nuget/develop/x-1.2"))
        assert plan.python_versions == PULL_REQUEST_PYTHON_VERSIONS

    def test_manual_run_without_full_plan_installs_once(self) -> None:
        plan = select_plan(RunEvent(event_name="workflow_dispatch", ref="refs/heads/develop"))
        assert plan.install_os == [DEFAULT_INSTALL_OS]

    @pytest.mark.parametrize(
        "event",
        [
            pull_request(),
            pull_request(["site.yml"]),
            RunEvent(event_name="push", ref="refs/heads/develop"),
            RunEvent(event_name="workflow_dispatch", ref="refs/heads/develop"),
        ],
    )
    def test_every_plan_contains_every_required_install_job(self, event: RunEvent) -> None:
        entries = select_plan(event).required_install_matrix()["include"]
        assert all(entry["os"] == DEFAULT_INSTALL_OS and entry["required"] for entry in entries)
        assert {entry["scenario"] for entry in entries} == {scenario.key for scenario in SPLIT_SCENARIOS}

    def test_pull_request_requires_only_the_ubuntu_24_04_jobs(self) -> None:
        plan = select_plan(pull_request(["site.yml"]))
        assert {(entry["os"], entry["required"]) for entry in plan.other_install_matrix()["include"]} == {
            (ANSIBLE_CORE_218_OS, False)
        }

    def test_plain_pull_request_has_no_other_install_job(self) -> None:
        # GitHub refuses a matrix without entries, so the workflow skips the job on this flag.
        plan = select_plan(pull_request())
        assert plan.other_install_matrix() == {"include": []}
        assert "other_installs=false" in render_outputs(plan).splitlines()

    def test_merged_run_requires_every_install_job(self) -> None:
        plan = select_plan(RunEvent(event_name="push", ref="refs/heads/develop"))
        entries = plan.required_install_matrix()["include"] + plan.other_install_matrix()["include"]
        assert all(entry["required"] for entry in entries)
        assert {entry["os"] for entry in plan.other_install_matrix()["include"]} == set(ALL_INSTALL_OS) - {
            DEFAULT_INSTALL_OS
        }


class TestScenarios:
    def test_split_scenarios_run_each_test_exactly_once(self) -> None:
        for flag in INSTALL_TEST_FLAGS:
            assert sum(bool(getattr(scenario, flag)) for scenario in SPLIT_SCENARIOS) == 1, flag
            assert getattr(FULL_SCENARIO, flag), flag

    def test_only_the_reset_without_rotation_seeds_a_retired_ca_name(self) -> None:
        # The record of a rotation is what gives the reset a second retired name to parse.
        seeding = [scenario for scenario in [*SPLIT_SCENARIOS, FULL_SCENARIO] if scenario.seed_retired_ca_name]
        assert len(seeding) == 1
        assert seeding[0].certificate_reset
        assert not seeding[0].ca_rotation

    def test_ubuntu_24_04_is_split_and_the_other_systems_run_everything(self) -> None:
        plan = select_plan(RunEvent(event_name="push", ref="refs/heads/develop"))
        entries = plan.required_install_matrix()["include"] + plan.other_install_matrix()["include"]
        scenarios = {(entry["os"], entry["scenario"]) for entry in entries}
        assert scenarios == {
            *((DEFAULT_INSTALL_OS, scenario.key) for scenario in SPLIT_SCENARIOS),
            *((os_name, FULL_SCENARIO.key) for os_name in ALL_INSTALL_OS if os_name != DEFAULT_INSTALL_OS),
        }

    def test_no_install_job_takes_the_name_of_the_required_check(self) -> None:
        # Branch protection requires REQUIRED_INSTALL_LABEL; only the gate job may report it.
        plan = select_plan(RunEvent(event_name="push", ref="refs/heads/develop"))
        entries = plan.required_install_matrix()["include"] + plan.other_install_matrix()["include"]
        labels = [entry["label"] for entry in entries]
        assert REQUIRED_INSTALL_LABEL not in labels
        assert len(set(labels)) == len(labels)
        assert all(
            str(label).startswith(f"{REQUIRED_INSTALL_LABEL}: ")
            for label, entry in zip(labels, entries, strict=True)
            if entry["os"] == DEFAULT_INSTALL_OS
        )


class TestRendering:
    def test_install_matrix_names_os_and_label(self) -> None:
        plan = Plan(install_os=[ANSIBLE_CORE_218_OS], python_versions=["3.11"], reasons=["r"])
        assert plan.required_install_matrix() == {"include": []}
        assert plan.other_install_matrix() == {
            "include": [
                {
                    "os": "ubuntu-22.04",
                    "label": INSTALL_LABELS["ubuntu-22.04"],
                    "scenario": "full",
                    "integration_tests": True,
                    "ca_rotation": True,
                    "certificate_reset": True,
                    "seed_retired_ca_name": False,
                    "required": False,
                }
            ]
        }

    def test_outputs_are_single_line_json(self) -> None:
        plan = select_plan(RunEvent(event_name="push", ref="refs/heads/develop"))
        lines = render_outputs(plan).splitlines()
        outputs = dict(line.split("=", 1) for line in lines)
        assert list(outputs) == ["required_install_matrix", "other_install_matrix", "other_installs", "python_versions"]
        assert json.loads(outputs["python_versions"]) == ALL_PYTHON_VERSIONS
        assert len(json.loads(outputs["required_install_matrix"])["include"]) == len(SPLIT_SCENARIOS)
        assert len(json.loads(outputs["other_install_matrix"])["include"]) == len(ALL_INSTALL_OS) - 1
        assert outputs["other_installs"] == "true"

    def test_summary_lists_installs_versions_and_reasons(self) -> None:
        summary = render_summary(select_plan(pull_request(["site.yml"])))
        assert INSTALL_LABELS[ANSIBLE_CORE_218_OS] in summary
        assert "Python unit tests: 3.11" in summary
        assert "Reason: changes Ansible files (site.yml" in summary


class TestMain:
    def test_reads_nul_separated_changed_files(self, tmp_path: Path) -> None:
        changed_files = tmp_path / "changed"
        changed_files.write_bytes(b"site.yml\0docs/a b.md\0")
        assert read_changed_files(str(changed_files)) == ["site.yml", "docs/a b.md"]

    def test_no_changed_files_without_a_file(self) -> None:
        assert read_changed_files(None) == []

    def test_writes_outputs_and_summary(self, tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
        changed_files = tmp_path / "changed"
        changed_files.write_bytes(b"roles/lib/tasks/main.yml\0")
        output = tmp_path / "output"
        summary = tmp_path / "summary"
        exit_code = main(
            [
                "--event-name",
                "pull_request",
                "--ref",
                "refs/pull/1/merge",
                "--head-ref",
                "feature/x",
                "--changed-files",
                str(changed_files),
                "--output",
                str(output),
                "--summary",
                str(summary),
            ]
        )
        assert exit_code == 0
        assert '"os":"ubuntu-22.04"' in output.read_text(encoding="utf-8")
        assert "### Test plan" in summary.read_text(encoding="utf-8")
        assert "### Test plan" in capsys.readouterr().out

    def test_full_flag_of_a_manual_run(self, tmp_path: Path) -> None:
        output = tmp_path / "output"
        main(["--event-name", "workflow_dispatch", "--ref", "refs/heads/x", "--full", "true", "--output", str(output)])
        assert '"os":"ubuntu-26.04"' in output.read_text(encoding="utf-8")


INSTALL_JOBS = ("test-install", "test-install-other")


class TestWorkflow:
    def test_workflow_runs_the_plan_script_and_uses_its_outputs(self) -> None:
        workflow = WORKFLOW_PATH.read_text(encoding="utf-8")
        assert "python3 scripts/ci/install_plan.py" in workflow
        jobs = workflow_jobs()
        assert (
            jobs["test-install"]["strategy"]["matrix"] == "${{ fromJSON(needs.plan.outputs.required_install_matrix) }}"
        )
        assert jobs["test-install-other"]["strategy"]["matrix"] == (
            "${{ fromJSON(needs.plan.outputs.other_install_matrix) }}"
        )
        assert jobs["test-install-other"]["if"] == "${{ needs.plan.outputs.other_installs == 'true' }}"
        assert "fromJSON(needs.plan.outputs.python_versions)" in workflow

    def test_install_jobs_share_their_definition(self) -> None:
        # One set of steps, written once as a YAML anchor: a step added to one job runs in both.
        jobs = workflow_jobs()
        required, other = (jobs[name] for name in INSTALL_JOBS)
        for key in ("steps", "env", "permissions", "runs-on", "name"):
            assert required[key] == other[key], key
        workflow = WORKFLOW_PATH.read_text(encoding="utf-8")
        assert "steps: &install-steps" in workflow
        assert "steps: *install-steps" in workflow

    def test_each_install_job_checks_the_version_itself(self) -> None:
        # In the install job rather than once in the plan job: "Re-run failed jobs" keeps the
        # outputs of the successful plan job, so a verdict stored there could never be refreshed.
        jobs = workflow_jobs()
        steps = jobs["test-install"]["steps"]
        version_step = next(step for step in steps if step.get("id") == "version")
        assert "scripts/ci/evaluate_version_gate.sh" in version_step["run"]
        assert "exit 1" in version_step["run"]
        assert "continue-on-error" not in version_step
        assert version_step["if"] == "${{ github.event_name == 'pull_request' }}"
        assert set(jobs["plan"]["outputs"]) == {
            "required_install_matrix",
            "other_install_matrix",
            "other_installs",
            "python_versions",
        }
        assert "evaluate_version_gate.sh" not in str(jobs["plan"]["steps"])

    def test_version_check_runs_before_anything_is_installed(self) -> None:
        step_names = [str(step.get("name", step.get("uses", ""))) for step in workflow_jobs()["test-install"]["steps"]]
        assert step_names[0].startswith("actions/checkout@")
        assert step_names[1] == "Check the version before installing"

    def test_apt_mirror_is_replaced_before_the_installer_environment_uses_apt(self) -> None:
        step_names = [str(step.get("name", "")) for step in workflow_jobs()["test-install"]["steps"]]
        mirror_step = step_names.index("Replace the EC2 apt mirror")
        assert mirror_step < step_names.index("Set up the installer environment")

    def test_diagnostics_steps_skip_a_failed_version_check(self) -> None:
        steps = workflow_jobs()["test-install"]["steps"]
        diagnostics = [step for step in steps if str(step.get("name", "")).startswith("Collect ")]
        assert diagnostics
        for step in diagnostics:
            assert step["if"] == "${{ failure() && steps.version.outcome != 'failure' }}", step["name"]

    def test_install_jobs_that_are_not_required_do_not_fail_the_run(self) -> None:
        # A pull request's Ubuntu 22.04 install stays informative, as it was before the split.
        jobs = workflow_jobs()
        assert "continue-on-error" not in jobs["test-install"]
        assert jobs["test-install-other"]["continue-on-error"] == "${{ !matrix.required }}"
        assert jobs["test-install"]["name"] == "${{ matrix.label }}"

    def test_gate_job_reports_the_required_check(self) -> None:
        gate = workflow_jobs()["test-install-gate"]
        assert gate["name"] == REQUIRED_INSTALL_LABEL
        # Not test-install-other: the required check must not wait for installs that may fail.
        assert gate["needs"] == ["plan", "test-install"]
        # always(): GitHub counts a skipped required check as passed.
        assert gate["if"] == "${{ always() }}"
        assert "permissions" not in gate
        script = gate["steps"][0]["run"]
        assert '"$PLAN_RESULT" = success' in script
        assert '"$INSTALL_RESULT" = success' in script

    @pytest.mark.parametrize(
        ("step_name", "flag"),
        [
            ("Run JWT refresh integration tests", "integration_tests"),
            ("Run Ansible integration tests with cleanup", "integration_tests"),
            ("Run Ansible CA rotation pass 1 (prepare) with integration tests", "ca_rotation"),
            ("Verify CA rotation pass 2 refuses a host that has not recorded pass 1", "ca_rotation"),
            ("Verify an interrupted CA switch refuses every run other than pass 2", "ca_rotation"),
            ("Run Ansible CA rotation pass 2 (activate) with integration tests", "ca_rotation"),
            ("Verify the CA rotation refusals after pass 2", "ca_rotation"),
            ("Record a retired internal CA name as a rotation would", "seed_retired_ca_name"),
            ("Run Ansible certificate reset upgrade with integration tests", "certificate_reset"),
        ],
    )
    def test_scenario_steps_run_only_in_their_scenario(self, step_name: str, flag: str) -> None:
        steps = {str(step.get("name", "")): step for step in workflow_jobs()["test-install"]["steps"]}
        assert steps[step_name]["if"] == f"${{{{ success() && matrix.{flag} }}}}"

    def test_retired_ca_name_is_seeded_right_before_the_reset(self) -> None:
        step_names = [str(step.get("name", "")) for step in workflow_jobs()["test-install"]["steps"]]
        seed = step_names.index("Record a retired internal CA name as a rotation would")
        assert step_names[seed + 1] == "Run Ansible certificate reset upgrade with integration tests"
