"""Behavioral tests for the Version gate refresh workflow trigger."""

from __future__ import annotations

import os
import stat
import subprocess
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pytest

WORKFLOW_DIRECTORY = Path(__file__).parents[2] / ".github" / "workflows"
WORKFLOW_PATH = WORKFLOW_DIRECTORY / "version-gate-refresh.yml"
TAG_GUARD_WORKFLOW_PATH = WORKFLOW_DIRECTORY / "version-tag-guard.yml"
FAST_FORWARD_WORKFLOW_PATH = WORKFLOW_DIRECTORY / "fast-forward-main-to-release-tag.yml"
TRIGGER_STEP_NAME = "Decide whether open pull request gates need refresh"
RERUN_STEP_NAME = "Re-run the version gate for every open pull request"
PULL_REQUEST_LIMIT = 200
# The loop counts the seconds it means to sleep, so a stubbed sleep still spends the budget:
# two polls fit, whether they go to one pull request or to two.
RUN_WAIT_SECONDS = 5
RUN_WAIT_BUDGET_SECONDS = 10
BUDGETED_POLLS = RUN_WAIT_BUDGET_SECONDS // RUN_WAIT_SECONDS
RERUN_MAX_AGE_DAYS = 30
# Old enough that GitHub refuses the re-run, and a whole number of weeks for the comment.
EXPIRED_RUN_AGE_DAYS = 35
TIMESTAMP_FORMAT = "%Y-%m-%dT%H:%M:%SZ"
SCRIPT_INDENT = " " * 10


def read_workflow(path: Path = WORKFLOW_PATH) -> str:
    """Read the workflow from the repository root."""
    return path.read_text(encoding="utf-8")


def workflow_step_script(path: Path, step_name: str) -> str:
    """Extract a workflow step script so its decision branches can be exercised."""
    lines = read_workflow(path).splitlines()
    step_index = lines.index(f"      - name: {step_name}")
    run_index = lines.index("        run: |", step_index)
    script_lines: list[str] = []
    for line in lines[run_index + 1 :]:
        if line.startswith(SCRIPT_INDENT):
            script_lines.append(line[len(SCRIPT_INDENT) :])
        elif line:
            break
        else:
            script_lines.append("")
    return "\n".join(script_lines)


def write_executable(path: Path, content: str) -> None:
    """Create a fake command used to isolate workflow shell from GitHub services."""
    path.write_text(content, encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR)


def execute_refresh_loop(
    tmp_path: Path,
    pull_requests: tuple[tuple[int, str], ...] = (),
    workflow_runs: tuple[tuple[str, int, str], ...] = (),
    failed_run_ids: tuple[int, ...] = (),
    failed_run_lookup_shas: tuple[str, ...] = (),
    run_status_sequence: tuple[str, ...] = ("completed",),
    pull_request_count: int | None = None,
    open_pull_request_total: int | None = None,
    current_heads: tuple[tuple[int, str], ...] | None = None,
    failed_head_lookups: tuple[int, ...] = (),
    draft_pull_requests: tuple[int, ...] = (),
    run_ages_days: tuple[tuple[int, int], ...] = (),
    raw_run_created_at: tuple[tuple[int, str], ...] = (),
) -> tuple[subprocess.CompletedProcess[str], list[str]]:
    """
    Execute the refresh loop with mocked pull requests and workflow runs.

    current_heads is what GitHub reports as the head of a pull request right before the re-run;
    by default the head has not moved since the pull request list was read. run_ages_days sets
    how many days ago a run was created (default: now). Like GitHub, the mock refuses to re-run
    a run that is at least RERUN_MAX_AGE_DAYS old. raw_run_created_at sets the created_at field
    of a run verbatim, for values the refresh cannot read.
    """
    fake_bin = tmp_path / "bin"
    fake_bin.mkdir()
    api_log = tmp_path / "api-log"
    rerun_log = tmp_path / "rerun-log"
    now = datetime.now(timezone.utc)
    run_created_at = {
        run_id: (now - timedelta(days=age_days)).strftime(TIMESTAMP_FORMAT) for run_id, age_days in run_ages_days
    }
    run_created_at.update(raw_run_created_at)
    expired_run_ids = [run_id for run_id, age_days in run_ages_days if age_days >= RERUN_MAX_AGE_DAYS]
    write_executable(
        fake_bin / "gh",
        """#!/bin/sh
if [ "$1" = "pr" ]; then
    printf '[]\n'
elif [ "$1" = "api" ] && [ "$2" = "graphql" ]; then
    if [ -z "$MOCK_OPEN_PR_TOTAL" ]; then
        echo "API error: 502" >&2
        exit 1
    fi
    printf '%s\n' "$MOCK_OPEN_PR_TOTAL"
elif [ "$1" = "api" ] && [ "${2#*/pulls/}" != "$2" ]; then
    number="${2##*/pulls/}"
    case " $MOCK_FAILED_HEAD_LOOKUPS " in
        *" $number "*)
            echo "API error: 502" >&2
            exit 1
            ;;
    esac
    printf '%s\n' "$MOCK_CURRENT_HEADS" | awk -v number="$number" '$1 == number { print $2; exit }'
elif [ "$1" = "api" ] && [ "${2#*/actions/runs/}" != "$2" ]; then
    attempt="$(cat "$MOCK_STATUS_CALLS" 2>/dev/null || echo 0)"
    printf '%s\n' "$((attempt + 1))" > "$MOCK_STATUS_CALLS"
    printf '%s\n' "$MOCK_RUN_STATUS_SEQUENCE" | cut -d ' ' -f "$((attempt + 1))" | grep . ||
        printf '%s\n' "$MOCK_RUN_STATUS_SEQUENCE" | awk '{print $NF}'
elif [ "$1" = "api" ]; then
    request="$2"
    printf '%s\n' "$request" >> "$MOCK_API_LOG"
    head_sha="${request#*head_sha=}"
    head_sha="${head_sha%%&*}"
    case " $MOCK_FAILED_RUN_LOOKUP_SHAS " in
        *" $head_sha "*)
            echo "API error: 502" >&2
            exit 1
            ;;
    esac
    printf '%s\n' "$MOCK_RUN_LINES" | awk -F '\t' -v sha="$head_sha" \
        '$1 == sha { print $2 "\t" $3 "\t" $4; exit }'
elif [ "$1" = "run" ] && [ "$2" = "rerun" ]; then
    run_id="$3"
    printf '%s\n' "$run_id" >> "$MOCK_RERUN_LOG"
    case " $MOCK_EXPIRED_RUN_IDS " in
        *" $run_id "*)
            echo "run $run_id cannot be rerun; Unable to retry this workflow run because it was created over a month ago" >&2
            exit 1
            ;;
    esac
    case " $MOCK_FAILED_RUN_IDS " in
        *" $run_id "*) exit 1 ;;
    esac
fi
exit 0
""",
    )
    # The loop counts the seconds it asks for, so the wait can return at once.
    write_executable(fake_bin / "sleep", "#!/bin/sh\nexit 0\n")
    write_executable(
        fake_bin / "jq",
        """#!/bin/sh
if [ "$1" = "length" ]; then
    printf '%s\n' "$MOCK_PR_COUNT"
elif [ "$1" = "-r" ]; then
    if [ -n "$MOCK_PR_LINES" ]; then
        printf '%s\n' "$MOCK_PR_LINES"
    fi
fi
exit 0
""",
    )
    effective_pull_request_count = len(pull_requests) if pull_request_count is None else pull_request_count
    effective_current_heads = pull_requests if current_heads is None else current_heads
    environment = os.environ.copy()
    environment.update(
        {
            "BASE_BRANCH": "develop",
            "GATE_WORKFLOW": "version-gate.yml",
            "GH_REPO": "CactuseSecurity/firewall-orchestrator",
            "GH_TOKEN": "test-token",
            # Same reason as the gate harness: keep any tool output the assertions read in the
            # runner's locale rather than the developer's, see F58.
            "LANGUAGE": "C",
            "LC_ALL": "C",
            "MOCK_API_LOG": str(api_log),
            "MOCK_EXPIRED_RUN_IDS": " ".join(str(run_id) for run_id in expired_run_ids),
            "MOCK_CURRENT_HEADS": "\n".join(f"{number} {head_sha}" for number, head_sha in effective_current_heads),
            "MOCK_FAILED_HEAD_LOOKUPS": " ".join(str(number) for number in failed_head_lookups),
            "MOCK_FAILED_RUN_IDS": " ".join(str(run_id) for run_id in failed_run_ids),
            "MOCK_FAILED_RUN_LOOKUP_SHAS": " ".join(failed_run_lookup_shas),
            "MOCK_RUN_STATUS_SEQUENCE": " ".join(run_status_sequence),
            "MOCK_STATUS_CALLS": str(tmp_path / "status-calls"),
            "RUN_WAIT_BUDGET_SECONDS": str(RUN_WAIT_BUDGET_SECONDS),
            "RUN_WAIT_SECONDS": str(RUN_WAIT_SECONDS),
            "MOCK_OPEN_PR_TOTAL": "" if open_pull_request_total is None else str(open_pull_request_total),
            "MOCK_PR_COUNT": str(effective_pull_request_count),
            "MOCK_PR_LINES": "\n".join(
                f"{number} {head_sha} {str(number in draft_pull_requests).lower()}"
                for number, head_sha in pull_requests
            ),
            "MOCK_RERUN_LOG": str(rerun_log),
            "MOCK_RUN_LINES": "\n".join(
                f"{head_sha}\t{run_id}\t{status}\t{run_created_at.get(run_id, now.strftime(TIMESTAMP_FORMAT))}"
                for head_sha, run_id, status in workflow_runs
            ),
            "PATH": f"{fake_bin}:{environment['PATH']}",
            "PULL_REQUEST_LIMIT": str(PULL_REQUEST_LIMIT),
            "RERUN_MAX_AGE_DAYS": str(RERUN_MAX_AGE_DAYS),
            "SINGLE_PR": "",
        }
    )
    completed = subprocess.run(  # noqa: S603
        ["/bin/bash", "-c", workflow_step_script(WORKFLOW_PATH, RERUN_STEP_NAME)],
        check=False,
        capture_output=True,
        cwd=tmp_path,
        env=environment,
        text=True,
    )
    rerun_ids = rerun_log.read_text(encoding="utf-8").splitlines() if rerun_log.exists() else []
    return (completed, rerun_ids)


def refresh_output_at_pr_count(
    tmp_path: Path,
    pull_request_count: int,
    open_pull_request_total: int | None = None,
) -> subprocess.CompletedProcess[str]:
    """Execute the refresh script with a mocked number of open pull requests."""
    completed, _ = execute_refresh_loop(
        tmp_path,
        pull_request_count=pull_request_count,
        open_pull_request_total=open_pull_request_total,
    )
    return completed


def refresh_decision(
    tmp_path: Path,
    event_name: str,
    ref_type: str,
    ref_name: str,
) -> str:
    """Execute the workflow decision script and return its run output."""
    output_path = tmp_path / "github-output"
    environment = os.environ.copy()
    environment.update(
        {
            "EVENT_NAME": event_name,
            "LANGUAGE": "C",
            "LC_ALL": "C",
            "GITHUB_OUTPUT": str(output_path),
            "REF_NAME": ref_name,
            "REF_TYPE": ref_type,
        }
    )
    subprocess.run(  # noqa: S603
        ["/bin/bash", "-c", workflow_step_script(WORKFLOW_PATH, TRIGGER_STEP_NAME)],
        check=True,
        capture_output=True,
        env=environment,
        text=True,
    )
    return output_path.read_text(encoding="utf-8").strip()


def test_workflow_listens_for_develop_updates() -> None:
    """Keep the base-branch trigger that resolves stale gates after a version bump."""
    workflow = read_workflow()
    expected_trigger = "  push:\n    branches:\n      - develop\n    tags:"
    assert expected_trigger in workflow


@pytest.mark.parametrize(
    ("pull_request_count", "warning_expected"),
    [(PULL_REQUEST_LIMIT - 1, False), (PULL_REQUEST_LIMIT, True)],
)
def test_warns_when_open_pull_request_limit_is_reached(
    tmp_path: Path,
    pull_request_count: int,
    warning_expected: bool,
) -> None:
    """Warn that pull requests beyond the query cap retain stale gates."""
    completed = refresh_output_at_pr_count(tmp_path, pull_request_count, open_pull_request_total=237)

    assert completed.returncode == 0
    warning = (
        f"::warning::Refreshed {PULL_REQUEST_LIMIT} of 237 open pull requests; "
        f"{237 - PULL_REQUEST_LIMIT} were not refreshed and keep their previous gate result."
    )
    assert (warning in completed.stdout) is warning_expected


def test_stale_open_pull_request_total_falls_back_to_the_cap_warning(tmp_path: Path) -> None:
    """A pull request closed between the two queries must not produce a negative count."""
    completed = refresh_output_at_pr_count(tmp_path, PULL_REQUEST_LIMIT, open_pull_request_total=PULL_REQUEST_LIMIT - 1)

    assert completed.returncode == 0
    assert "were not refreshed and keep their previous gate result." not in completed.stdout
    assert (
        f"::warning::Open pull request query reached its limit of {PULL_REQUEST_LIMIT}; "
        "additional pull requests may exist and were not refreshed." in completed.stdout
    )


def test_unknown_open_pull_request_total_still_warns_about_the_cap(tmp_path: Path) -> None:
    """A failing count query must not hide the cap, and must not fail the job either."""
    completed = refresh_output_at_pr_count(tmp_path, PULL_REQUEST_LIMIT)

    assert completed.returncode == 0
    assert (
        f"::warning::Open pull request query reached its limit of {PULL_REQUEST_LIMIT}; "
        "additional pull requests may exist and were not refreshed." in completed.stdout
    )


def test_failing_run_lookup_keeps_refreshing_the_remaining_pull_requests(tmp_path: Path) -> None:
    """A failing run query must cost one pull request, not the rest of the loop."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((41, "head-a"), (42, "head-b"), (43, "head-c")),
        workflow_runs=(("head-a", 900, "completed"), ("head-b", 901, "completed"), ("head-c", 902, "completed")),
        failed_run_lookup_shas=("head-b",),
    )

    assert rerun_ids == ["900", "902"]
    assert "PR #41: re-running version gate run 900." in completed.stdout
    assert "PR #43: re-running version gate run 902." in completed.stdout
    assert "PR #42: could not query the version gate run for head-b." in completed.stderr
    assert "Could not refresh the version gate for 1 pull request(s)." in completed.stderr
    assert completed.returncode == 1


def test_completed_run_for_matching_head_sha_is_rerun(tmp_path: Path) -> None:
    """Match the pull request by head SHA and invoke the newest completed run."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((42, "head-a"),),
        workflow_runs=(("other-head", 800, "completed"), ("head-a", 900, "completed")),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["900"]
    assert "PR #42: re-running version gate run 900." in completed.stdout
    assert completed.stderr == ""
    api_request = (tmp_path / "api-log").read_text(encoding="utf-8")
    assert "event=pull_request_target&head_sha=head-a&per_page=1" in api_request


def test_zero_wait_interval_is_refused_before_the_loop(tmp_path: Path) -> None:
    """The budget accumulates the interval, so a zero interval would never reach it, see F42."""
    completed = subprocess.run(  # noqa: S603
        ["/bin/bash", "-c", workflow_step_script(WORKFLOW_PATH, RERUN_STEP_NAME)],
        check=False,
        capture_output=True,
        cwd=tmp_path,
        env={"PATH": os.environ["PATH"], "RUN_WAIT_SECONDS": "0"},
        text=True,
    )

    assert completed.returncode != 0
    assert "RUN_WAIT_SECONDS must be at least 1, got '0'." in completed.stderr


def test_in_progress_run_is_awaited_and_then_rerun(tmp_path: Path) -> None:
    """A run started before this refresh may carry a stale verdict, so re-run it as well."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((43, "head-b"),),
        workflow_runs=(("head-b", 901, "in_progress"),),
        run_status_sequence=("in_progress", "completed"),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["901"]
    assert completed.stdout.count("waiting for it to finish") == BUDGETED_POLLS
    assert "PR #43: re-running version gate run 901." in completed.stdout


def test_run_that_never_finishes_counts_as_unrefreshed(tmp_path: Path) -> None:
    """Give up loudly rather than declare a still-running gate result fresh."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((43, "head-b"),),
        workflow_runs=(("head-b", 901, "queued"),),
        run_status_sequence=("queued",),
    )

    assert completed.returncode == 1
    assert rerun_ids == []
    assert "run 901 is still queued, its result may predate this refresh." in completed.stderr
    assert "Could not refresh the version gate for 1 pull request(s)." in completed.stderr


def test_wait_budget_is_shared_by_the_whole_loop(tmp_path: Path) -> None:
    """One pull request waiting must not buy the next one its own wait, see F37."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((43, "head-b"), (44, "head-c"), (45, "head-d")),
        workflow_runs=(("head-b", 901, "queued"), ("head-c", 902, "queued"), ("head-d", 903, "completed")),
        run_status_sequence=("queued",),
    )

    # The budget covers two polls, both spent on the first pull request; the second is counted
    # at once and the third, whose run is complete, is still re-run.
    assert completed.stdout.count("waiting for it to finish") == BUDGETED_POLLS
    assert "PR #44: run 902 is queued, waiting for it to finish" not in completed.stdout
    assert rerun_ids == ["903"]
    assert "run 901 is still queued" in completed.stderr
    assert "run 902 is still queued" in completed.stderr
    assert "Could not refresh the version gate for 2 pull request(s)." in completed.stderr
    assert completed.returncode == 1


def test_unmatched_pull_requests_are_accumulated_and_fail(tmp_path: Path) -> None:
    """Count every missing run and fail after processing the complete pull request list."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((44, "missing-a"), (45, "missing-b")),
        workflow_runs=(("other-head", 902, "completed"),),
    )

    assert completed.returncode == 1
    assert rerun_ids == []
    assert "PR #44: no version gate run found for missing-a" in completed.stderr
    assert "PR #45: no version gate run found for missing-b" in completed.stderr
    assert "Could not refresh the version gate for 2 pull request(s)." in completed.stderr


def test_run_of_a_moved_head_is_not_rerun(tmp_path: Path) -> None:
    """
    A push during the refresh must not lose its gate result to a re-run of the older head.

    Before, that re-run cancelled the new head's gate run through the shared concurrency group.
    """
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((48, "head-old"), (49, "head-e")),
        workflow_runs=(("head-old", 905, "in_progress"), ("head-e", 906, "completed")),
        run_status_sequence=("completed",),
        current_heads=((48, "head-new"), (49, "head-e")),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["906"]
    assert "PR #48: head moved from head-old to head-new" in completed.stdout
    assert "re-running version gate run 905" not in completed.stdout


def test_failed_head_lookup_still_reruns(tmp_path: Path) -> None:
    """Without the current head the refresh cannot tell, so it re-runs rather than skip the gate."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((50, "head-f"),),
        workflow_runs=(("head-f", 907, "completed"),),
        failed_head_lookups=(50,),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["907"]
    assert "PR #50: re-running version gate run 907." in completed.stdout


def test_gate_workflow_has_no_concurrency_group() -> None:
    """A per pull request group let a refresh re-run of an older head cancel the current gate."""
    gate_workflow = read_workflow(WORKFLOW_DIRECTORY / "version-gate.yml")
    assert "\nconcurrency:" not in gate_workflow


def test_rerun_failure_is_accumulated_without_stopping_the_loop(tmp_path: Path) -> None:
    """Attempt later reruns before returning failure for a rejected rerun request."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((46, "head-c"), (47, "head-d")),
        workflow_runs=(("head-c", 903, "completed"), ("head-d", 904, "completed")),
        failed_run_ids=(903,),
    )

    assert completed.returncode == 1
    assert rerun_ids == ["903", "904"]
    assert "PR #46: could not re-run 903." in completed.stderr
    assert "PR #47: re-running version gate run 904." in completed.stdout
    assert "Could not refresh the version gate for 1 pull request(s)." in completed.stderr


def test_expired_run_of_a_draft_is_only_logged(tmp_path: Path) -> None:
    """A draft cannot merge, and ready for review starts a fresh gate run, see #5866."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((60, "head-g"),),
        workflow_runs=(("head-g", 910, "completed"),),
        draft_pull_requests=(60,),
        run_ages_days=((910, EXPIRED_RUN_AGE_DAYS),),
    )

    assert completed.returncode == 0
    # GitHub would refuse the re-run, so it is not even tried.
    assert rerun_ids == []
    assert (
        f"PR #60: run 910 is {EXPIRED_RUN_AGE_DAYS} days old and cannot be re-run; the pull request is a draft"
        in completed.stdout
    )
    assert "::warning::" not in completed.stdout
    assert completed.stderr == ""


def test_expired_run_of_a_ready_pull_request_only_warns(tmp_path: Path) -> None:
    """Nothing the refresh does would change an expired run, so it names it instead of failing, see #5866."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((61, "head-h"),),
        workflow_runs=(("head-h", 911, "completed"),),
        run_ages_days=((911, EXPIRED_RUN_AGE_DAYS),),
    )

    assert completed.returncode == 0
    assert rerun_ids == []
    assert (
        f"::warning::PR #61: version gate run 911 is {EXPIRED_RUN_AGE_DAYS} days old and cannot be re-run, "
        "so its result may be stale." in completed.stdout
    )
    assert completed.stderr == ""


def test_expired_runs_do_not_stop_the_refresh_of_other_pull_requests(tmp_path: Path) -> None:
    """Expired runs are reported on the way, the rest of the loop still re-runs."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((62, "head-i"), (63, "head-j"), (64, "head-k")),
        workflow_runs=(("head-i", 912, "completed"), ("head-j", 913, "completed"), ("head-k", 914, "completed")),
        draft_pull_requests=(62,),
        run_ages_days=((912, EXPIRED_RUN_AGE_DAYS), (913, EXPIRED_RUN_AGE_DAYS)),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["914"]
    assert "PR #62: run 912 is" in completed.stdout
    assert "::warning::PR #63: version gate run 913" in completed.stdout
    assert "PR #64: re-running version gate run 914." in completed.stdout
    assert completed.stderr == ""


def test_run_exactly_at_the_age_limit_is_not_rerun(tmp_path: Path) -> None:
    """The limit is inclusive: a run of RERUN_MAX_AGE_DAYS is reported, not re-run."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((69, "head-p"),),
        workflow_runs=(("head-p", 919, "completed"),),
        run_ages_days=((919, RERUN_MAX_AGE_DAYS),),
    )

    assert completed.returncode == 0
    assert rerun_ids == []
    assert f"::warning::PR #69: version gate run 919 is {RERUN_MAX_AGE_DAYS} days old" in completed.stdout


def test_rejected_rerun_of_a_younger_run_still_fails(tmp_path: Path) -> None:
    """Only the age of the run is reported instead of counted, not any re-run failure."""
    completed, _ = execute_refresh_loop(
        tmp_path,
        pull_requests=((68, "head-o"),),
        workflow_runs=(("head-o", 918, "completed"),),
        run_ages_days=((918, RERUN_MAX_AGE_DAYS - 1),),
        failed_run_ids=(918,),
    )

    assert completed.returncode == 1
    assert "PR #68: re-running version gate run 918." in completed.stdout
    assert "PR #68: could not re-run 918." in completed.stderr
    assert "Could not refresh the version gate for 1 pull request(s)." in completed.stderr


# jq's @tsv turns a missing created_at into an empty field, and date -d "" would read it as today.
@pytest.mark.parametrize("created_at", ["", "not-a-date"])
def test_unreadable_run_age_is_rerun_and_a_refusal_fails(tmp_path: Path, created_at: str) -> None:
    """
    Without an age the refresh cannot tell an expired run, so it takes the safe side, see #5867.

    Treating the run as expired instead would leave a possibly stale green gate with a warning only.
    """
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((71, "head-r"),),
        workflow_runs=(("head-r", 921, "completed"),),
        raw_run_created_at=((921, created_at),),
        failed_run_ids=(921,),
    )

    assert completed.returncode == 1
    assert rerun_ids == ["921"]
    assert "::warning::" not in completed.stdout
    assert "PR #71: could not re-run 921." in completed.stderr
    assert "Could not refresh the version gate for 1 pull request(s)." in completed.stderr


def test_unreadable_run_age_is_rerun(tmp_path: Path) -> None:
    """A run whose re-run GitHub accepts is refreshed normally, whatever its created_at says."""
    completed, rerun_ids = execute_refresh_loop(
        tmp_path,
        pull_requests=((72, "head-s"),),
        workflow_runs=(("head-s", 922, "completed"),),
        raw_run_created_at=((922, "not-a-date"),),
    )

    assert completed.returncode == 0
    assert rerun_ids == ["922"]
    assert completed.stderr == ""


@pytest.mark.parametrize(
    ("event_name", "ref_type", "ref_name"),
    [
        ("workflow_dispatch", "branch", "develop"),
        ("push", "branch", "develop"),
        ("push", "tag", "v9.4.6"),
        ("push", "tag", "9.4.6-dev"),
    ],
)
def test_refreshes_for_manual_develop_and_sealing_tag_events(
    tmp_path: Path,
    event_name: str,
    ref_type: str,
    ref_name: str,
) -> None:
    """Refresh whenever an event can make an existing gate verdict stale."""
    assert refresh_decision(tmp_path, event_name, ref_type, ref_name) == "run=true"


@pytest.mark.parametrize(
    "tag",
    ["v9.4.6-rc1", "v9.4.6-beta", "v09.4.6", "v9.04.6", "v9.4.06", "documentation-update"],
)
def test_skips_non_sealing_tags(tmp_path: Path, tag: str) -> None:
    """Do not refresh all pull requests for tags that leave versions open."""
    assert refresh_decision(tmp_path, "push", "tag", tag) == "run=false"


@pytest.mark.parametrize("tag", ["v09.4.6", "v9.04.6", "v9.4.06"])
def test_tag_guard_does_not_treat_zero_padded_tags_as_sealing(tag: str) -> None:
    """Keep malformed tags out of the sealing-tag ancestry path."""
    environment = os.environ.copy()
    environment["TAG_NAME"] = tag
    completed = subprocess.run(  # noqa: S603
        [
            "/bin/bash",
            "-c",
            workflow_step_script(TAG_GUARD_WORKFLOW_PATH, "Check that a sealing tag points at a released line"),
        ],
        check=True,
        capture_output=True,
        env=environment,
        text=True,
    )
    assert "does not seal a version" in completed.stdout


@pytest.mark.parametrize(
    ("tag", "expected"),
    [("v9.4.6", "stable=true"), ("9.4.6", "stable=true"), ("v09.4.6", "stable=false"), ("v9.04.6", "stable=false")],
)
def test_only_canonical_tags_can_fast_forward_main(tmp_path: Path, tag: str, expected: str) -> None:
    """Grant release-app access only to canonically formatted stable tags."""
    output_path = tmp_path / "github-output"
    environment = os.environ.copy()
    environment.update({"GITHUB_OUTPUT": str(output_path), "TAG_NAME": tag})
    subprocess.run(  # noqa: S603
        [
            "/bin/bash",
            "-c",
            workflow_step_script(FAST_FORWARD_WORKFLOW_PATH, "Validate stable release tag"),
        ],
        check=True,
        capture_output=True,
        env=environment,
        text=True,
    )
    assert output_path.read_text(encoding="utf-8").strip() == expected
