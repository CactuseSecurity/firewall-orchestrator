"""Tests for prefetch_apt_packages.py, which the FWO Test Install workflow runs before the installer installs the .NET SDK."""

from __future__ import annotations

import hashlib
import io
import itertools
import subprocess
from pathlib import Path

import pytest

from scripts.ci import prefetch_apt_packages as prefetch
from scripts.ci.prefetch_apt_packages import (
    AptDownload,
    Prefetcher,
    PrefetchError,
    RateLimit,
    SlowMirrorError,
    candidate_urls,
    copy_response,
    parse_print_uris,
    read_mirrors,
)

MIRROR_LIST = Path("/etc/apt/apt-mirrors.txt")
AZURE = "http://azure.archive.ubuntu.com/ubuntu/"
ARCHIVE = "https://archive.ubuntu.com/ubuntu/"
SECURITY = "https://security.ubuntu.com/ubuntu/"
MIRRORS = [AZURE, ARCHIVE, SECURITY]
POOL_PATH = "pool/main/d/dotnet10/dotnet-sdk-10.0_10.0.115-0ubuntu1%7e24.04.1_amd64.deb"
FILENAME = "dotnet-sdk-10.0_10.0.115-0ubuntu1~24.04.1_amd64.deb"
PAYLOAD = b"x" * 1000
PAYLOAD_SHA512 = hashlib.sha512(PAYLOAD).hexdigest()
UNLIMITED_RATE = RateLimit(min_bytes_per_second=0.0, window_seconds=1.0)
STRICT_RATE = RateLimit(min_bytes_per_second=1e9, window_seconds=1.0)
CACHED_FILE_MODE = 0o644


def sdk_download(uri: str = f"mirror+file:{MIRROR_LIST}/{POOL_PATH}", payload: bytes = PAYLOAD) -> AptDownload:
    return AptDownload(uri, FILENAME, len(payload), "SHA512", hashlib.sha512(payload).hexdigest())


def fast_clock() -> prefetch.Clock:
    """A clock that never lets a window elapse."""
    return lambda: 0.0


def slow_clock() -> prefetch.Clock:
    """A clock that lets a full window elapse between any two readings."""
    return itertools.count(0.0, 10.0).__next__


class FakeMirrors:
    """Serves bodies by URL and records which URLs were opened."""

    def __init__(self, bodies: dict[str, bytes]) -> None:
        self.bodies = bodies
        self.opened: list[str] = []

    def __call__(self, url: str, timeout: float) -> io.BytesIO:
        assert timeout > 0
        self.opened.append(url)
        if url not in self.bodies:
            raise OSError(f"404 for {url}")
        return io.BytesIO(self.bodies[url])


def make_prefetcher(tmp_path: Path, mirrors: FakeMirrors, clock: prefetch.Clock, rate: RateLimit) -> Prefetcher:
    return Prefetcher(
        mirrors=MIRRORS, mirror_list=MIRROR_LIST, archives_dir=tmp_path, rate_limit=rate, opener=mirrors, clock=clock
    )


def test_parse_print_uris_reads_apt_lines_and_skips_others() -> None:
    text = (
        f"'mirror+file:{MIRROR_LIST}/{POOL_PATH}' {FILENAME} 100392408 SHA512:ABCDEF\n"
        "Reading package lists...\n"
        "'http://example.invalid/a.deb' a.deb notanumber SHA256:00\n"
        "'http://example.invalid/b.deb' b.deb 12 SHA256:\n"
        "'http://example.invalid/c.deb' c.deb 12 SHA256:0a\n"
    )

    downloads = parse_print_uris(text)

    assert downloads == [
        AptDownload(f"mirror+file:{MIRROR_LIST}/{POOL_PATH}", FILENAME, 100392408, "SHA512", "abcdef"),
        AptDownload("http://example.invalid/c.deb", "c.deb", 12, "SHA256", "0a"),
    ]


def test_read_mirrors_keeps_http_mirrors_in_order() -> None:
    text = (
        "http://azure.archive.ubuntu.com/ubuntu\tpriority:1\n"
        "# https://commented.example.invalid/ubuntu/\n"
        "\n"
        "file:/srv/mirror/\tpriority:2\n"
        "https://archive.ubuntu.com/ubuntu/\tpriority:3 # trailing comment\n"
    )

    assert read_mirrors(text) == [AZURE, ARCHIVE]


def test_candidate_urls_resolve_the_mirror_list_method() -> None:
    uri = f"mirror+file:{MIRROR_LIST}/{POOL_PATH}"

    assert candidate_urls(uri, MIRRORS, MIRROR_LIST) == [mirror + POOL_PATH for mirror in MIRRORS]


def test_candidate_urls_try_every_mirror_for_a_resolved_mirror_uri() -> None:
    assert candidate_urls(ARCHIVE + POOL_PATH, MIRRORS, MIRROR_LIST) == [mirror + POOL_PATH for mirror in MIRRORS]


def test_candidate_urls_keep_another_source_as_it_is() -> None:
    uri = "https://packages.microsoft.com/ubuntu/22.04/prod/pool/main/d/dotnet-sdk-10.0/x.deb"

    assert candidate_urls(uri, MIRRORS, MIRROR_LIST) == [uri]


@pytest.mark.parametrize(
    "uri",
    ["mirror+file:/etc/apt/other-mirrors.txt/pool/x.deb", "file:/srv/mirror/pool/x.deb", "cdrom:[disk]/pool/x.deb"],
)
def test_candidate_urls_have_nothing_for_unknown_methods(uri: str) -> None:
    assert candidate_urls(uri, MIRRORS, MIRROR_LIST) == []


def test_copy_response_accepts_a_matching_body() -> None:
    destination = io.BytesIO()

    copy_response(io.BytesIO(PAYLOAD), destination, sdk_download(), STRICT_RATE, fast_clock())

    assert destination.getvalue() == PAYLOAD


def test_copy_response_gives_up_below_the_minimum_rate() -> None:
    with pytest.raises(SlowMirrorError, match="below the minimum rate"):
        copy_response(io.BytesIO(PAYLOAD), io.BytesIO(), sdk_download(), STRICT_RATE, slow_clock())


def test_copy_response_without_rate_limit_waits_for_a_slow_mirror() -> None:
    destination = io.BytesIO()

    copy_response(io.BytesIO(PAYLOAD), destination, sdk_download(), None, slow_clock())

    assert destination.getvalue() == PAYLOAD


@pytest.mark.parametrize(
    ("body", "message"),
    [
        (PAYLOAD[:-1], "instead of the"),
        (PAYLOAD + b"x", "more than the"),
        (b"y" * len(PAYLOAD), "does not match"),
    ],
)
def test_copy_response_rejects_a_body_unlike_the_index(body: bytes, message: str) -> None:
    with pytest.raises(PrefetchError, match=message):
        copy_response(io.BytesIO(body), io.BytesIO(), sdk_download(), None, fast_clock())


def test_fetch_moves_on_from_a_slow_mirror(tmp_path: Path) -> None:
    mirrors = FakeMirrors({mirror + POOL_PATH: PAYLOAD for mirror in MIRRORS})
    clock = itertools.chain([0.0, 0.0, 10.0], itertools.repeat(10.0)).__next__
    prefetcher = make_prefetcher(tmp_path, mirrors, clock, RateLimit(1e9, 1.0))

    assert prefetcher.fetch(sdk_download())

    assert mirrors.opened == [AZURE + POOL_PATH, ARCHIVE + POOL_PATH]
    cached = tmp_path / FILENAME
    assert cached.read_bytes() == PAYLOAD
    assert cached.stat().st_mode & 0o777 == CACHED_FILE_MODE
    assert [path.name for path in tmp_path.iterdir()] == [FILENAME]


def test_fetch_uses_the_last_mirror_at_any_rate(tmp_path: Path) -> None:
    mirrors = FakeMirrors({mirror + POOL_PATH: PAYLOAD for mirror in MIRRORS})
    prefetcher = make_prefetcher(tmp_path, mirrors, slow_clock(), STRICT_RATE)

    assert prefetcher.fetch(sdk_download())

    assert mirrors.opened == [mirror + POOL_PATH for mirror in MIRRORS]
    assert (tmp_path / FILENAME).read_bytes() == PAYLOAD


def test_fetch_skips_a_mirror_with_a_wrong_file(tmp_path: Path) -> None:
    mirrors = FakeMirrors({AZURE + POOL_PATH: b"y" * len(PAYLOAD), ARCHIVE + POOL_PATH: PAYLOAD})
    prefetcher = make_prefetcher(tmp_path, mirrors, fast_clock(), UNLIMITED_RATE)

    assert prefetcher.fetch(sdk_download())

    assert (tmp_path / FILENAME).read_bytes() == PAYLOAD


def test_fetch_leaves_nothing_behind_when_every_mirror_fails(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    mirrors = FakeMirrors({})
    prefetcher = make_prefetcher(tmp_path, mirrors, fast_clock(), UNLIMITED_RATE)

    assert not prefetcher.fetch(sdk_download())

    assert list(tmp_path.iterdir()) == []
    assert "::warning title=apt prefetch::left" in capsys.readouterr().out


def test_fetch_keeps_a_file_already_in_the_cache(tmp_path: Path) -> None:
    (tmp_path / FILENAME).write_bytes(PAYLOAD)
    mirrors = FakeMirrors({})
    prefetcher = make_prefetcher(tmp_path, mirrors, fast_clock(), UNLIMITED_RATE)

    assert prefetcher.fetch(sdk_download())

    assert mirrors.opened == []


@pytest.mark.parametrize(
    "download",
    [
        AptDownload(ARCHIVE + POOL_PATH, FILENAME, len(PAYLOAD), "MD5Sum", "00"),
        AptDownload(ARCHIVE + POOL_PATH, "../escape.deb", len(PAYLOAD), "SHA512", PAYLOAD_SHA512),
        AptDownload(ARCHIVE + POOL_PATH, ".hidden.deb", len(PAYLOAD), "SHA512", PAYLOAD_SHA512),
    ],
)
def test_fetch_skips_what_it_cannot_verify_or_place(tmp_path: Path, download: AptDownload) -> None:
    mirrors = FakeMirrors({ARCHIVE + POOL_PATH: PAYLOAD})
    prefetcher = make_prefetcher(tmp_path, mirrors, fast_clock(), UNLIMITED_RATE)

    assert not prefetcher.fetch(download)

    assert mirrors.opened == []
    assert list(tmp_path.iterdir()) == []


def test_open_url_refuses_other_schemes() -> None:
    with pytest.raises(PrefetchError, match="refusing"):
        prefetch.open_url("file:///etc/passwd", 1.0)


def apt_get_found(_: str) -> str:
    return "/usr/bin/apt-get"


def apt_get_missing(_: str) -> None:
    return None


def fake_apt(returncode: int, stdout: str, stderr: str = "") -> object:
    def run(command: list[str], **_: object) -> subprocess.CompletedProcess[str]:
        assert command[1:4] == ["install", "--print-uris", "-qq"]
        return subprocess.CompletedProcess(command, returncode, stdout, stderr)

    return run


def test_main_prefetches_from_the_mirror_list(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    mirror_list = tmp_path / "apt-mirrors.txt"
    mirror_list.write_text(f"{AZURE}\tpriority:1\n{ARCHIVE}\tpriority:2\n", encoding="utf-8")
    archives = tmp_path / "archives"
    archives.mkdir()
    apt_output = f"'mirror+file:{mirror_list}/{POOL_PATH}' {FILENAME} {len(PAYLOAD)} SHA512:{PAYLOAD_SHA512}\n"
    monkeypatch.setattr(prefetch.shutil, "which", apt_get_found)
    monkeypatch.setattr(prefetch.subprocess, "run", fake_apt(0, apt_output))
    monkeypatch.setattr(prefetch.urllib.request, "urlopen", FakeMirrors({AZURE + POOL_PATH: PAYLOAD}))

    exit_code = prefetch.main(["dotnet-sdk-10.0", "--mirror-list", str(mirror_list), "--archives-dir", str(archives)])

    assert exit_code == 0
    assert (archives / FILENAME).read_bytes() == PAYLOAD
    assert "1 of 1 files in the apt cache" in capsys.readouterr().out


def test_main_succeeds_when_apt_cannot_resolve_the_packages(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.setattr(prefetch.shutil, "which", apt_get_found)
    monkeypatch.setattr(prefetch.subprocess, "run", fake_apt(100, "", "E: Unable to locate package dotnet-sdk-10.0"))

    assert prefetch.main(["dotnet-sdk-10.0"]) == 0

    output = capsys.readouterr().out
    assert "Unable to locate package" in output
    assert "Nothing to prefetch" in output


def test_main_succeeds_without_apt(monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    monkeypatch.setattr(prefetch.shutil, "which", apt_get_missing)

    assert prefetch.main(["dotnet-sdk-10.0"]) == 0

    assert "apt-get not found" in capsys.readouterr().out
