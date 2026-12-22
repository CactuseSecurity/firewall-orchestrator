from __future__ import annotations

__version__ = "2025-11-20-01"
# revision history:
# 2025-11-20-01, initial version


import getpass
import json
import logging
import os
import ssl
import sys
from pathlib import Path
from typing import Any

DEBUG_LEVEL_VERBOSE: int = 8


class FWOLogger(logging.Logger):
    def __init__(self, name: str, level: int = logging.NOTSET) -> None:
        super().__init__(name, level)
        self.debug_level: int = 0

    def configure_debug_level(self, debug_level: int) -> None:
        self.debug_level = int(debug_level)
        log_level = logging.DEBUG if self.debug_level >= 1 else logging.INFO
        self.setLevel(log_level)
        root_logger: logging.Logger = logging.getLogger()
        root_logger.setLevel(log_level)

    def is_debug_level(self, min_debug: int) -> bool:
        return self.debug_level >= min_debug

    def debug_if(self, min_debug: int, msg: str, *args: Any, **kwargs: Any) -> None:
        if self.is_debug_level(min_debug):
            self.debug(msg, *args, **kwargs)

    def info_if(self, min_debug: int, msg: str, *args: Any, **kwargs: Any) -> None:
        if self.is_debug_level(min_debug):
            self.info(msg, *args, **kwargs)

    def warning_if(self, min_debug: int, msg: str, *args: Any, **kwargs: Any) -> None:
        if self.is_debug_level(min_debug):
            self.warning(msg, *args, **kwargs)


def _consume_json_string_char(config_content: str, index: int, escaped: bool) -> tuple[int, bool]:
    if escaped:
        return 1, False
    current_char: str = config_content[index]
    if current_char == "\\":
        return 1, True
    if current_char == '"':
        return 1, False
    return 1, False


def _consume_json_block_comment_char(config_content: str, index: int) -> int:
    next_char: str = config_content[index + 1] if index + 1 < len(config_content) else ""
    return 2 if config_content[index] == "*" and next_char == "/" else 1


def _detect_json_comment_start(current_char: str, next_char: str) -> tuple[bool, bool, int] | None:
    if current_char == "/" and next_char == "/":
        return True, False, 2
    if current_char == "/" and next_char == "*":
        return False, True, 2
    if current_char == "#":
        return True, False, 1
    return None


def _is_json_trailing_comma(config_content: str, index: int) -> bool:
    lookahead_index: int = index + 1
    while lookahead_index < len(config_content) and config_content[lookahead_index].isspace():
        lookahead_index += 1
    return lookahead_index < len(config_content) and config_content[lookahead_index] in ("]", "}")


def _consume_json_line_comment_char(current_char: str, result_chars: list[str]) -> bool:
    if current_char == "\n":
        result_chars.append(current_char)
        return False
    return True


def _consume_json_string_content(
    config_content: str, index: int, current_char: str, escaped: bool
) -> tuple[int, bool, bool]:
    was_escaped: bool = escaped
    step: int
    step, escaped = _consume_json_string_char(config_content, index, escaped)
    in_string: bool = not (current_char == '"' and not was_escaped)
    return step, escaped, in_string


def _strip_json_comments(config_content: str) -> str:
    result_chars: list[str] = []
    in_string: bool = False
    escaped: bool = False
    in_line_comment: bool = False
    in_block_comment: bool = False
    i: int = 0

    while i < len(config_content):
        current_char: str = config_content[i]
        next_char: str = config_content[i + 1] if i + 1 < len(config_content) else ""

        if in_line_comment:
            in_line_comment = _consume_json_line_comment_char(current_char, result_chars)
            i += 1
            continue

        if in_block_comment:
            block_step: int = _consume_json_block_comment_char(config_content, i)
            in_block_comment = block_step != 2  # noqa: PLR2004
            i += block_step
            continue

        if in_string:
            result_chars.append(current_char)
            step: int
            step, escaped, in_string = _consume_json_string_content(config_content, i, current_char, escaped)
            i += step
            continue

        if current_char == '"':
            in_string = True
            escaped = False
            result_chars.append(current_char)
            i += 1
            continue
        comment_start: tuple[bool, bool, int] | None = _detect_json_comment_start(current_char, next_char)
        if comment_start is not None:
            in_line_comment, in_block_comment, comment_step = comment_start
            i += comment_step
            continue

        result_chars.append(current_char)
        i += 1

    return "".join(result_chars)


def _strip_trailing_commas(config_content: str) -> str:
    result_chars: list[str] = []
    in_string: bool = False
    escaped: bool = False
    i: int = 0

    while i < len(config_content):
        current_char: str = config_content[i]

        if in_string:
            result_chars.append(current_char)
            was_escaped: bool = escaped
            step: int
            step, escaped = _consume_json_string_char(config_content, i, escaped)
            if current_char == '"' and not was_escaped:
                in_string = False
            i += step
            continue

        if current_char == '"':
            in_string = True
            escaped = False
            result_chars.append(current_char)
            i += 1
            continue

        if current_char == "," and _is_json_trailing_comma(config_content, i):
            i += 1
            continue

        result_chars.append(current_char)
        i += 1

    return "".join(result_chars)


def _load_custom_config(config_filename: str) -> dict[str, Any]:
    with open(config_filename, encoding="utf-8") as custom_config_fh:
        config_content: str = custom_config_fh.read()
    commentless_content: str = _strip_json_comments(config_content)
    sanitized_content: str = _strip_trailing_commas(commentless_content)
    loaded_config: dict[str, Any] = json.loads(sanitized_content)
    return loaded_config


def read_custom_config(config_filename: str, key_to_get: str, logger: logging.Logger) -> Any:
    try:
        custom_config: dict[str, Any] = _load_custom_config(config_filename)
        return custom_config[key_to_get]

    except KeyError:
        logger.warning("could not read key %s from config file %s", key_to_get, config_filename)
    except Exception:
        logger.exception("could not read config file %s", config_filename)
        sys.exit(1)


def read_custom_config_with_default(
    config_filename: str,
    key_to_get: str,
    default_value: Any,
    logger: logging.Logger,
) -> Any:
    try:
        custom_config: dict[str, Any] = _load_custom_config(config_filename)
        return custom_config.get(key_to_get, default_value)

    except Exception:
        logger.exception("could not read key %s from config file %s", key_to_get, config_filename)
        sys.exit(1)


# The operating system trust stores of the supported platforms (Debian/Ubuntu, Red Hat/Rocky).
# requests would otherwise use the certifi bundle, which ignores CAs an operator added to the host.
SYSTEM_CA_BUNDLE_CANDIDATES: list[str] = [
    "/etc/ssl/certs/ca-certificates.crt",
    "/etc/pki/tls/certs/ca-bundle.crt",
]


def resolve_requests_verify(check_certificates: bool, candidates: list[str] | None = None) -> bool | str:
    """
    Translate a certificate checking decision into the value requests expects for verify.

    False switches checking off. Otherwise the host trust store is named explicitly, so a CA
    the operator added to the host is honoured; True (the certifi bundle) is the fallback.
    """
    if not check_certificates:
        return False
    paths: list[str] = list(SYSTEM_CA_BUNDLE_CANDIDATES if candidates is None else candidates)
    paths.append(ssl.get_default_verify_paths().openssl_cafile)
    for path in paths:
        if path and Path(path).is_file():
            return path
    return True


class PathOutsideBaseDirError(ValueError):
    """Raised when a file named relative to a base directory, such as a cloned repository, resolves outside of it."""


def resolve_path_inside(base_dir: str | Path, relative_path: str) -> Path:
    """
    Return base_dir/relative_path, refusing absolute paths and paths that resolve outside base_dir.

    A cloned repository may contain symbolic links, so the check follows them: a link that points out of
    the repository would otherwise let its committer have the scripts read (and log) any file on the host.
    The returned path keeps base_dir as its prefix, it is not resolved.
    """
    base_path: Path = Path(base_dir)
    if Path(relative_path).is_absolute():
        raise PathOutsideBaseDirError(f"{relative_path} must be a path relative to {base_path}")
    file_path: Path = base_path / relative_path
    if not file_path.resolve().is_relative_to(base_path.resolve()):
        raise PathOutsideBaseDirError(f"{relative_path} resolves to a file outside of {base_path}")
    return file_path


def read_secret(
    cli_value: str | None,
    secret_file: str | None,
    env_var: str,
    prompt: str | None,
    logger: logging.Logger,
) -> str | None:
    """
    Read a secret from the command line, a file, an environment variable or a prompt, in that order.

    A secret on the command line is visible to every local user in the process list, so it only stays
    for compatibility and is reported with a warning. The prompt is only shown on a terminal.
    """
    if cli_value:
        logger.warning("a secret on the command line is visible in the process list, use a file or %s", env_var)
        return cli_value
    if secret_file:
        lines: list[str] = Path(secret_file).read_text(encoding="utf-8").splitlines()
        return lines[0].strip() if lines else ""
    env_value: str | None = os.environ.get(env_var)
    if env_value:
        return env_value
    if prompt is not None and sys.stdin.isatty():
        return getpass.getpass(prompt)
    return None


def get_logger(debug_level_in: int = 0) -> FWOLogger:
    debug_level: int = int(debug_level_in)
    log_level = logging.DEBUG if debug_level >= 1 else logging.INFO

    logging.setLoggerClass(FWOLogger)
    logger = logging.getLogger("import-fworch-app-data")
    if not isinstance(logger, FWOLogger):
        logger = FWOLogger("import-fworch-app-data")
        logging.Logger.manager.loggerDict["import-fworch-app-data"] = logger
    logformat = "%(asctime)s [%(levelname)-5.5s] [%(filename)-10.10s:%(funcName)-10.10s:%(lineno)4d] %(message)s"
    logging.basicConfig(format=logformat, datefmt="%Y-%m-%dT%H:%M:%S%z", level=log_level)
    logger.configure_debug_level(debug_level)

    connection_log: logging.Logger = logging.getLogger("urllib3.connectionpool")
    connection_log.setLevel(logging.WARNING)
    connection_log.propagate = True

    if debug_level > DEBUG_LEVEL_VERBOSE:
        logger.debug("debug_level=%s", debug_level)
    return logger
