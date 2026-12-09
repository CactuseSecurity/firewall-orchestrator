#!/usr/bin/env python3
"""
Download the packages apt would fetch to install the given packages into apt's package cache,
taking each one from the first mirror of the runner's apt mirror list that delivers it fast enough.

The Ubuntu mirror of a GitHub-hosted runner is sometimes so slow that installing the .NET SDK
(about 150 MB) takes minutes instead of seconds. apt only moves on to the next mirror of its list
when a download fails, never when it is slow. This script gives up on a mirror that falls below a
minimum rate and tries the next one; the last one is used at whatever rate it delivers.

The installer is not involved: it still installs the packages through apt, which finds them in its
cache and uses them only when their size and hash match its signed package indexes. This script
places a file there only after it has checked the same size and hash itself. ``apt-get --print-uris``
names only the MD5 sum of a file, so its SHA512 or SHA256 is taken from ``apt-cache show``.

The prefetch only saves time. Whatever it does not deliver, apt downloads as usual, so no error
here fails the job: they are reported as warnings.

Run it as root after ``apt-get update``. See documentation/developer-docs/github/test-install-workflow.md.
"""

from __future__ import annotations

import argparse
import hashlib
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.parse
import urllib.request
from collections.abc import Callable, Sequence
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
from dataclasses import dataclass
from pathlib import Path
from typing import IO, Protocol

DEFAULT_MIRROR_LIST = Path("/etc/apt/apt-mirrors.txt")
DEFAULT_ARCHIVES_DIR = Path("/var/cache/apt/archives")
MIRROR_URI_PREFIX = "mirror+file:"
DOWNLOAD_SCHEMES = ("http://", "https://")
BYTES_PER_MEGABYTE = 1024 * 1024
DEFAULT_MIN_RATE_MEGABYTES = 2.0
DEFAULT_RATE_WINDOW_SECONDS = 10.0
DEFAULT_PARALLEL_DOWNLOADS = 4
SOCKET_TIMEOUT_SECONDS = 30.0
CHUNK_SIZE = 256 * 1024
CACHED_FILE_MODE = 0o644
PRINT_URIS_FIELD_COUNT = 4
DEB_FILENAME_FIELD_COUNT = 3
DEB_SUFFIX = ".deb"
# The hashes a file is verified against, strongest first. apt-get --print-uris names only the MD5
# sum, so the strong hash is read from the package index through apt-cache show.
HASH_ALGORITHMS = {"SHA512": "sha512", "SHA256": "sha256"}

PackageKey = tuple[str, str, str]
"""Package name, version and architecture of a .deb file."""

PackageRecord = tuple[int, str, str]
"""Size, hash name and lower case hash value of a .deb file as the package index has it."""


class Response(Protocol):
    """The part of an HTTP response this script reads."""

    def read(self, size: int, /) -> bytes:
        """Return up to size bytes of the body."""
        ...

    def close(self) -> None:
        """Close the response."""
        ...


Opener = Callable[[str, float], Response]
Clock = Callable[[], float]


class PrefetchError(Exception):
    """A mirror did not deliver a package as its index describes it."""


class SlowMirrorError(PrefetchError):
    """A mirror delivered a package below the minimum rate."""


@dataclass(frozen=True)
class AptDownload:
    """One file of ``apt-get install --print-uris``: where apt would get it and what it must be."""

    uri: str
    filename: str
    size: int
    hash_name: str
    hash_value: str


@dataclass(frozen=True)
class RateLimit:
    """The rate below which a mirror is given up, measured over windows of the given length."""

    min_bytes_per_second: float
    window_seconds: float


def parse_print_uris(text: str) -> list[AptDownload]:
    """Return the downloads of ``apt-get install --print-uris -qq`` output, skipping lines of any other form."""
    downloads: list[AptDownload] = []
    for line in text.splitlines():
        fields = line.split()
        if len(fields) != PRINT_URIS_FIELD_COUNT or not (fields[0].startswith("'") and fields[0].endswith("'")):
            continue
        uri, filename, size, checksum = fields[0][1:-1], fields[1], fields[2], fields[3]
        hash_name, _, hash_value = checksum.partition(":")
        if not size.isdigit() or not hash_value:
            continue
        downloads.append(AptDownload(uri, filename, int(size), hash_name, hash_value.lower()))
    return downloads


def parse_deb_filename(filename: str) -> PackageKey | None:
    """Return name, version and architecture of a .deb file name as apt prints it, or None."""
    if not filename.endswith(DEB_SUFFIX):
        return None
    fields = filename[: -len(DEB_SUFFIX)].split("_")
    if len(fields) != DEB_FILENAME_FIELD_COUNT or not all(fields):
        return None
    name, version, architecture = fields
    # apt writes the colon of an epoch as %3a.
    return name, urllib.parse.unquote(version), architecture


def parse_package_records(text: str) -> dict[PackageKey, PackageRecord]:
    """Return the size and strongest hash of every complete stanza of ``apt-cache show`` output."""
    records: dict[PackageKey, PackageRecord] = {}
    for stanza in text.split("\n\n"):
        fields: dict[str, str] = {}
        for line in stanza.splitlines():
            name, separator, value = line.partition(":")
            if separator and not line[:1].isspace():
                fields[name] = value.strip()
        size = fields.get("Size", "")
        key = (fields.get("Package", ""), fields.get("Version", ""), fields.get("Architecture", ""))
        strong = next(((name, fields[name]) for name in HASH_ALGORITHMS if fields.get(name)), None)
        if all(key) and size.isdigit() and strong is not None:
            records[key] = (int(size), strong[0], strong[1].lower())
    return records


def with_strong_hashes(downloads: Sequence[AptDownload], records: dict[PackageKey, PackageRecord]) -> list[AptDownload]:
    """
    Return the downloads with the strong hash of their package record instead of a weaker one.

    A download without a record of the same size keeps its hash, so that fetch skips it.
    """
    result: list[AptDownload] = []
    for download in downloads:
        key = parse_deb_filename(download.filename)
        record = records.get(key) if key is not None else None
        if download.hash_name in HASH_ALGORITHMS or record is None or record[0] != download.size:
            result.append(download)
            continue
        result.append(AptDownload(download.uri, download.filename, download.size, record[1], record[2]))
    return result


def read_mirrors(text: str) -> list[str]:
    """Return the HTTP(S) mirrors of an apt mirror list in their order, each ending with a slash."""
    mirrors: list[str] = []
    for line in text.splitlines():
        entry = line.split("#", 1)[0].split()
        if entry and entry[0].startswith(DOWNLOAD_SCHEMES):
            mirrors.append(entry[0].rstrip("/") + "/")
    return mirrors


def candidate_urls(uri: str, mirrors: Sequence[str], mirror_list: Path) -> list[str]:
    """
    Return the URLs to try for a file apt would get from uri, in order.

    A file of the mirror list (``mirror+file:<list>/pool/...``) or of one of its mirrors can come
    from any of them. Any other HTTP(S) source has only its own URL; other methods have none.
    """
    mirror_list_prefix = f"{MIRROR_URI_PREFIX}{mirror_list}/"
    if uri.startswith(mirror_list_prefix):
        relative_path = uri[len(mirror_list_prefix) :]
        return [mirror + relative_path for mirror in mirrors]
    for mirror in mirrors:
        if uri.startswith(mirror):
            relative_path = uri[len(mirror) :]
            return [candidate + relative_path for candidate in mirrors]
    if uri.startswith(DOWNLOAD_SCHEMES):
        return [uri]
    return []


def open_url(url: str, timeout: float) -> Response:
    """Open an HTTP(S) URL; candidate_urls never yields another scheme."""
    if not url.startswith(DOWNLOAD_SCHEMES):
        raise PrefetchError(f"refusing to open {url}")
    return urllib.request.urlopen(url, timeout=timeout)  # noqa: S310 - the scheme is checked above


def copy_response(
    response: Response, destination: IO[bytes], expected: AptDownload, rate_limit: RateLimit | None, clock: Clock
) -> None:
    """Copy a response body to destination, checking its rate, size and hash."""
    digest = hashlib.new(HASH_ALGORITHMS[expected.hash_name])
    received = 0
    window_start = clock()
    window_bytes = 0
    while chunk := response.read(CHUNK_SIZE):
        received += len(chunk)
        if received > expected.size:
            raise PrefetchError(f"more than the {expected.size} bytes of the index")
        digest.update(chunk)
        destination.write(chunk)
        window_bytes += len(chunk)
        elapsed = clock() - window_start
        if rate_limit is not None and elapsed >= rate_limit.window_seconds:
            rate = window_bytes / elapsed
            if rate < rate_limit.min_bytes_per_second:
                raise SlowMirrorError(f"{rate / BYTES_PER_MEGABYTE:.2f} MB/s is below the minimum rate")
            window_start, window_bytes = clock(), 0
    if received != expected.size:
        raise PrefetchError(f"{received} bytes instead of the {expected.size} of the index")
    if digest.hexdigest() != expected.hash_value:
        raise PrefetchError(f"{expected.hash_name} does not match the index")


def report(message: str) -> None:
    """Write one line to the job log."""
    sys.stdout.write(f"{message}\n")
    sys.stdout.flush()


def warn(message: str) -> None:
    """Write a warning annotation to the job log."""
    report(f"::warning title=apt prefetch::{message}")


@dataclass(frozen=True)
class Prefetcher:
    """Puts the downloads of apt into its cache directory."""

    mirrors: Sequence[str]
    mirror_list: Path
    archives_dir: Path
    rate_limit: RateLimit
    opener: Opener = open_url
    clock: Clock = time.monotonic

    def fetch(self, download: AptDownload) -> bool:
        """Put one download into the cache. Return whether it is there afterwards."""
        target = self.archives_dir / download.filename
        if download.filename != Path(download.filename).name or download.filename.startswith("."):
            warn(f"skipped {download.filename}: not a plain file name")
            return False
        if target.exists():
            report(f"{download.filename} is already in the apt cache")
            return True
        if download.hash_name not in HASH_ALGORITHMS:
            warn(f"skipped {download.filename}: apt names no supported hash ({download.hash_name})")
            return False
        urls = candidate_urls(download.uri, self.mirrors, self.mirror_list)
        for index, url in enumerate(urls):
            is_last = index == len(urls) - 1
            if self.fetch_from(download, url, None if is_last else self.rate_limit):
                return True
        warn(f"left {download.filename} to apt: no mirror delivered it ({len(urls)} tried)")
        return False

    def fetch_from(self, download: AptDownload, url: str, rate_limit: RateLimit | None) -> bool:
        """Download one file from one URL into the cache. Return whether that succeeded."""
        started = self.clock()
        partial = tempfile.NamedTemporaryFile(  # noqa: SIM115 - renamed into the cache, or removed below
            dir=self.archives_dir, prefix=".fwo-prefetch-", suffix=".part", delete=False
        )
        partial_path = Path(partial.name)
        try:
            with partial, closing(self.opener(url, SOCKET_TIMEOUT_SECONDS)) as response:
                copy_response(response, partial, download, rate_limit, self.clock)
            partial_path.chmod(CACHED_FILE_MODE)
            partial_path.replace(self.archives_dir / download.filename)
        except (OSError, PrefetchError) as error:
            partial_path.unlink(missing_ok=True)
            report(f"{download.filename} from {url}: {error}")
            return False
        elapsed = max(self.clock() - started, 1e-3)
        megabytes = download.size / BYTES_PER_MEGABYTE
        report(
            f"{download.filename} ({megabytes:.1f} MB) from {url} in {elapsed:.1f}s ({megabytes / elapsed:.1f} MB/s)"
        )
        return True


def list_downloads(packages: Sequence[str]) -> str:
    """Return what ``apt-get install --print-uris`` says it would download, or an empty string."""
    apt_get = shutil.which("apt-get")
    if apt_get is None:
        warn("apt-get not found, nothing prefetched")
        return ""
    result = subprocess.run(  # noqa: S603 - fixed program, package names from the workflow
        [apt_get, "install", "--print-uris", "-qq", *packages], check=False, capture_output=True, text=True
    )
    if result.returncode != 0:
        warn(f"apt-get cannot resolve {' '.join(packages)}, nothing prefetched: {result.stderr.strip()}")
        return ""
    return result.stdout


def list_package_records(downloads: Sequence[AptDownload]) -> str:
    """Return the ``apt-cache show`` stanzas of the downloads' package versions, or an empty string."""
    keys = {key for download in downloads if (key := parse_deb_filename(download.filename)) is not None}
    apt_cache = shutil.which("apt-cache")
    if not keys or apt_cache is None:
        return ""
    versions = sorted(f"{name}={version}" for name, version, _ in keys)
    # A version apt cannot find makes apt-cache fail, but it still prints the others.
    result = subprocess.run(  # noqa: S603 - fixed program, package versions from apt-get
        [apt_cache, "show", "--no-all-versions", *versions], check=False, capture_output=True, text=True
    )
    return result.stdout


def build_parser() -> argparse.ArgumentParser:
    """Return the command line parser."""
    parser = argparse.ArgumentParser(description="Download apt packages into apt's cache from a fast mirror")
    parser.add_argument("packages", nargs="+", help="packages as apt-get install takes them")
    parser.add_argument("--mirror-list", type=Path, default=DEFAULT_MIRROR_LIST)
    parser.add_argument("--archives-dir", type=Path, default=DEFAULT_ARCHIVES_DIR)
    parser.add_argument("--min-rate", type=float, default=DEFAULT_MIN_RATE_MEGABYTES, help="MB/s")
    parser.add_argument("--rate-window", type=float, default=DEFAULT_RATE_WINDOW_SECONDS, help="seconds")
    parser.add_argument("--parallel", type=int, default=DEFAULT_PARALLEL_DOWNLOADS)
    return parser


def main(argv: list[str] | None = None) -> int:
    """Prefetch the packages; always succeed, as apt downloads whatever is left."""
    arguments = build_parser().parse_args(argv)
    downloads = parse_print_uris(list_downloads(arguments.packages))
    downloads = with_strong_hashes(downloads, parse_package_records(list_package_records(downloads)))
    if not downloads:
        report("Nothing to prefetch: the packages are installed or apt could not resolve them.")
        return 0
    mirror_list: Path = arguments.mirror_list
    mirrors = read_mirrors(mirror_list.read_text(encoding="utf-8")) if mirror_list.is_file() else []
    report(f"Prefetching {len(downloads)} files, mirrors in order: {', '.join(mirrors) or 'none'}")
    prefetcher = Prefetcher(
        mirrors=mirrors,
        mirror_list=mirror_list,
        archives_dir=arguments.archives_dir,
        rate_limit=RateLimit(arguments.min_rate * BYTES_PER_MEGABYTE, arguments.rate_window),
    )
    started = time.monotonic()
    # The largest first, so that the SDK itself does not wait for a free download slot.
    largest_first = sorted(downloads, key=lambda download: download.size, reverse=True)
    with ThreadPoolExecutor(max_workers=max(arguments.parallel, 1)) as executor:
        cached = sum(executor.map(prefetcher.fetch, largest_first))
    report(f"{cached} of {len(downloads)} files in the apt cache after {time.monotonic() - started:.1f}s")
    return 0


if __name__ == "__main__":
    sys.exit(main())
