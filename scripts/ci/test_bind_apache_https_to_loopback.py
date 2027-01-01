"""Tests for bind_apache_https_to_loopback.sh, which the FWO Test Install workflow runs before the install."""

from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

import pytest

SCRIPT_PATH = Path(__file__).with_name("bind_apache_https_to_loopback.sh")
# ports.conf as the Ubuntu package apache2 installs it
STOCK_PORTS_FILE = """\
# If you just change the port or add more ports here, you will likely also
# have to change the VirtualHost statement in
# /etc/apache2/sites-enabled/000-default.conf

Listen 80

<IfModule ssl_module>
\tListen 443
</IfModule>

<IfModule mod_gnutls.c>
\tListen 443
</IfModule>
"""
LOOPBACK_PORTS_FILE = STOCK_PORTS_FILE.replace("\tListen 443\n", "\tListen 127.0.0.1:443\n\tListen [::1]:443\n")


def run_script(ports_file: Path) -> subprocess.CompletedProcess[str]:
    """Run the script on the given Apache ports file."""
    bash = shutil.which("bash")
    if bash is None:
        pytest.fail("bash is required for the shell tests")
    return subprocess.run(  # noqa: S603
        [bash, str(SCRIPT_PATH), str(ports_file)], check=False, capture_output=True, text=True
    )


def test_limits_port_443_of_the_stock_file_to_loopback(tmp_path: Path) -> None:
    ports_file = tmp_path / "ports.conf"
    ports_file.write_text(STOCK_PORTS_FILE, encoding="utf-8")

    result = run_script(ports_file)

    assert result.returncode == 0, result.stderr
    assert ports_file.read_text(encoding="utf-8") == LOOPBACK_PORTS_FILE
    assert "to loopback" in result.stdout
    assert "::warning" not in result.stdout


def test_second_run_changes_nothing(tmp_path: Path) -> None:
    ports_file = tmp_path / "ports.conf"
    ports_file.write_text(LOOPBACK_PORTS_FILE, encoding="utf-8")

    result = run_script(ports_file)

    assert result.returncode == 0, result.stderr
    assert ports_file.read_text(encoding="utf-8") == LOOPBACK_PORTS_FILE
    assert "already limits" in result.stdout
    assert "::warning" not in result.stdout


@pytest.mark.parametrize("line", ["Listen 8443", "Listen 4430", "Listen 192.0.2.1:443", "# Listen 443"])
def test_keeps_other_lines_and_warns(tmp_path: Path, line: str) -> None:
    ports_file = tmp_path / "ports.conf"
    content = f"Listen 80\n{line}\n"
    ports_file.write_text(content, encoding="utf-8")

    result = run_script(ports_file)

    assert result.returncode == 0, result.stderr
    assert ports_file.read_text(encoding="utf-8") == content
    assert "::warning" in result.stdout
    assert "stays unchanged" in result.stdout


def test_warns_on_a_runner_without_ports_file(tmp_path: Path) -> None:
    ports_file = tmp_path / "missing.conf"

    result = run_script(ports_file)

    assert result.returncode == 0, result.stderr
    assert "::warning" in result.stdout
    assert not ports_file.exists()
