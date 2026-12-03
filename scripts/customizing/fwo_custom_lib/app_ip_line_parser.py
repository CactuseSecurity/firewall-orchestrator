"""Parses the lines of the IP csv files of the app data import into the app servers of the owners."""

from __future__ import annotations

from typing import TYPE_CHECKING

from netaddr import IPAddress, IPNetwork

if TYPE_CHECKING:
    import logging
    from collections.abc import Callable

    from scripts.customizing.fwo_custom_lib.app_data_models import Appip, Owner


def parse_ip(
    line: list[str],
    app_id: str,
    ip_column_no: int,
    app_dict: dict[str, Owner],
    count_skips: int,
    app_ip_cls: Callable[..., Appip],
    logger: logging.Logger,
    debug_level: int,
) -> int:
    app_server_ip_string: str = line[ip_column_no]
    if app_server_ip_string != "":
        try:
            ip_range: IPNetwork = IPNetwork(app_server_ip_string)
        except Exception:
            if debug_level > 1:
                logger.warning(
                    "error parsing IP/network %s for app %s, skipping this entry",
                    app_server_ip_string,
                    app_id,
                )
            count_skips += 1
            return count_skips
        if ip_range.size > 1:
            ip_type: str = "network"
        else:
            ip_type = "host"

        ip_start: IPAddress = IPAddress(ip_range.first)
        ip_end: IPAddress = IPAddress(ip_range.last)
        ip_obj_name: str = f"{ip_type}_{app_server_ip_string}".replace("/", "_")
        app_server_ip: Appip = app_ip_cls(
            app_id_external=app_id, ip_start=ip_start, ip_end=ip_end, ip_type=ip_type, name=ip_obj_name
        )
        if app_server_ip not in app_dict[app_id].app_servers:
            app_dict[app_id].app_servers.append(app_server_ip)
    else:
        count_skips += 1

    return count_skips


def parse_single_ip_line(
    line: list[str],
    app_id_column_no: int,
    ip_column_no: int,
    app_dict: dict[str, Owner],
    valid_app_id_prefixes: list[str],
    app_ip_cls: Callable[..., Appip],
    logger: logging.Logger,
    debug_level: int,
) -> int:
    count_skips: int = 0
    if len(line) - 1 < app_id_column_no:
        return 1

    app_id: str = line[app_id_column_no]
    app_id_prefix: str = app_id.split("-", maxsplit=1)[0].lower() + "-"
    # TODO: deal with apps without prefix'

    if len(valid_app_id_prefixes) == 0 or app_id_prefix in valid_app_id_prefixes:
        if app_id in app_dict:
            count_skips = parse_ip(line, app_id, ip_column_no, app_dict, count_skips, app_ip_cls, logger, debug_level)
        else:
            if debug_level > 1:
                logger.debug(
                    "ignoring line from csv file as the app_id is not part of the app_list: %s inactive?",
                    app_id,
                )
            return 1
    else:
        if debug_level > 1:
            logger.info("ignoring line from csv file: %s - inconclusive appId", app_id)
        return 1
    return count_skips
