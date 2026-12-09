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


def fake_apt(returncode: int, stdout: str, stderr: str = "", records: str = "") -> object:
    """Stand in for apt-get install --print-uris and apt-cache show."""

    def run(command: list[str], **_: object) -> subprocess.CompletedProcess[str]:
        if command[1:3] == ["show", "--no-all-versions"]:
            return subprocess.CompletedProcess(command, 0, records, "")
        assert command[1:4] == ["install", "--print-uris", "-qq"]
        return subprocess.CompletedProcess(command, returncode, stdout, stderr)

    return run


def sdk_record(sha512: str | None = PAYLOAD_SHA512, size: int = len(PAYLOAD)) -> str:
    """An apt-cache show stanza of the SDK as the Ubuntu index has it."""
    strong = f"SHA512: {sha512}\n" if sha512 else ""
    return (
        "Package: dotnet-sdk-10.0\n"
        "Architecture: amd64\n"
        "Version: 10.0.115-0ubuntu1~24.04.1\n"
        "Depends: dotnet-runtime-10.0 (= 10.0.15-0ubuntu1~24.04.1),\n"
        " aspnetcore-runtime-10.0 (= 10.0.15-0ubuntu1~24.04.1)\n"
        f"Filename: {POOL_PATH.replace('%7e', '~')}\n"
        f"Size: {size}\n"
        "MD5sum: 0123456789abcdef0123456789abcdef\n"
        f"SHA256: {hashlib.sha256(PAYLOAD).hexdigest().upper()}\n"
        f"{strong}"
        "Description-md5: fedcba9876543210fedcba9876543210\n"
    )


@pytest.mark.parametrize(
    ("filename", "expected"),
    [
        (FILENAME, ("dotnet-sdk-10.0", "10.0.115-0ubuntu1~24.04.1", "amd64")),
        ("libldap2-dev_2.6.10+dfsg-0ubuntu0.24.04.1_all.deb", ("libldap2-dev", "2.6.10+dfsg-0ubuntu0.24.04.1", "all")),
        ("python3-yaml_1%3a6.0.1-2build2_amd64.deb", ("python3-yaml", "1:6.0.1-2build2", "amd64")),
        ("not-a-package.deb", None),
        ("a_b_c_d.deb", None),
        ("dotnet-sdk-10.0_10.0.115_amd64.tar", None),
    ],
)
def test_parse_deb_filename_reads_name_version_and_architecture(
    filename: str, expected: tuple[str, str, str] | None
) -> None:
    assert prefetch.parse_deb_filename(filename) == expected


def test_parse_package_records_keep_the_strongest_hash() -> None:
    sha256_only = (
        "Package: dotnet-host-10.0\nArchitecture: amd64\nVersion: 10.0.15-0ubuntu1~24.04.1\nSize: 12\n"
        "MD5sum: 00\nSHA256: 0A\n"
    )
    md5_only = "Package: legacy\nArchitecture: all\nVersion: 1\nSize: 1\nMD5sum: 00\n"
    no_size = "Package: broken\nArchitecture: all\nVersion: 1\nSHA512: 00\n"

    records = prefetch.parse_package_records(f"{sdk_record()}\n{sha256_only}\n{md5_only}\n{no_size}")

    assert records == {
        ("dotnet-sdk-10.0", "10.0.115-0ubuntu1~24.04.1", "amd64"): (len(PAYLOAD), "SHA512", PAYLOAD_SHA512),
        ("dotnet-host-10.0", "10.0.15-0ubuntu1~24.04.1", "amd64"): (12, "SHA256", "0a"),
    }


def test_with_strong_hashes_replaces_the_md5_of_print_uris() -> None:
    md5 = AptDownload(ARCHIVE + POOL_PATH, FILENAME, len(PAYLOAD), "MD5Sum", "00")
    unknown = AptDownload(ARCHIVE + "pool/x.deb", "x_1_all.deb", 1, "MD5Sum", "00")
    resized = AptDownload(ARCHIVE + POOL_PATH, FILENAME, len(PAYLOAD) + 1, "MD5Sum", "00")
    records = prefetch.parse_package_records(sdk_record())

    assert prefetch.with_strong_hashes([md5, unknown, resized], records) == [
        sdk_download(ARCHIVE + POOL_PATH),
        unknown,
        resized,
    ]


def test_main_prefetches_from_the_mirror_list(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    mirror_list = tmp_path / "apt-mirrors.txt"
    mirror_list.write_text(f"{AZURE}\tpriority:1\n{ARCHIVE}\tpriority:2\n", encoding="utf-8")
    archives = tmp_path / "archives"
    archives.mkdir()
    # apt-get --print-uris always names the MD5 sum, the strong hash comes from apt-cache show.
    apt_output = (
        f"'mirror+file:{mirror_list}/{POOL_PATH}' {FILENAME} {len(PAYLOAD)} MD5Sum:0123456789abcdef0123456789abcdef\n"
    )
    monkeypatch.setattr(prefetch.shutil, "which", apt_get_found)
    monkeypatch.setattr(prefetch.subprocess, "run", fake_apt(0, apt_output, records=sdk_record()))
    monkeypatch.setattr(prefetch.urllib.request, "urlopen", FakeMirrors({AZURE + POOL_PATH: PAYLOAD}))

    exit_code = prefetch.main(["dotnet-sdk-10.0", "--mirror-list", str(mirror_list), "--archives-dir", str(archives)])

    assert exit_code == 0
    assert (archives / FILENAME).read_bytes() == PAYLOAD
    assert "1 of 1 files in the apt cache" in capsys.readouterr().out


def test_main_skips_a_file_apt_cache_has_no_strong_hash_for(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    archives = tmp_path / "archives"
    archives.mkdir()
    apt_output = f"'{ARCHIVE}{POOL_PATH}' {FILENAME} {len(PAYLOAD)} MD5Sum:0123456789abcdef0123456789abcdef\n"
    monkeypatch.setattr(prefetch.shutil, "which", apt_get_found)
    monkeypatch.setattr(prefetch.subprocess, "run", fake_apt(0, apt_output, records=""))
    mirrors = FakeMirrors({ARCHIVE + POOL_PATH: PAYLOAD})
    monkeypatch.setattr(prefetch.urllib.request, "urlopen", mirrors)

    assert prefetch.main(["dotnet-sdk-10.0", "--archives-dir", str(archives)]) == 0

    assert mirrors.opened == []
    output = capsys.readouterr().out
    assert "apt names no supported hash (MD5Sum)" in output
    assert "0 of 1 files in the apt cache" in output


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
