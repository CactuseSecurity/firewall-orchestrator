from __future__ import annotations

import re
from datetime import datetime, timedelta, timezone
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

from fwo_exceptions import ImportInterruptionError
from pydantic import BaseModel, field_validator


def vendor_instant(value: datetime, zone_name: str) -> datetime:
    """Preserve explicit offsets and resolve missing or repeated local times like FWO schedules."""
    if value.tzinfo is not None:
        return value.astimezone(timezone.utc)
    try:
        zone = ZoneInfo(zone_name)
    except (ZoneInfoNotFoundError, ValueError) as error:
        raise ImportInterruptionError(f"Unknown management time zone {zone_name!r}") from error

    minutes_per_day = 24 * 60
    for _ in range(minutes_per_day + 1):
        instant = value.replace(tzinfo=zone, fold=0).astimezone(timezone.utc)
        if instant.astimezone(zone).replace(tzinfo=None) == value:
            return instant
        value = value.replace(second=0, microsecond=0) + timedelta(minutes=1)
    raise ImportInterruptionError(f"Cannot resolve local time in {zone_name!r}")


def validate_iso_timestamp_value(field_name: str, value: str | None) -> str | None:
    if value is None:
        return value
    try:
        normalized_value = value.strip().replace("Z", "+00:00")

        # Python 3.10 is stricter and does not always parse offsets like +0000.
        # Convert +HHMM / -HHMM to +HH:MM / -HH:MM before parsing.
        if re.search(r"[+-]\d{4}$", normalized_value):
            normalized_value = f"{normalized_value[:-5]}{normalized_value[-5:-2]}:{normalized_value[-2:]}"

        parsed_time = datetime.fromisoformat(normalized_value)

        if parsed_time.tzinfo is None:
            parsed_time = parsed_time.replace(tzinfo=timezone.utc)
        return parsed_time.astimezone(timezone.utc).isoformat(timespec="seconds")
    except ValueError:
        raise ValueError(
            f"{field_name} value '{value}' must be an ISO 8601 timestamp like YYYY-MM-DDTHH:MM[:SS][Z|±HH:MM|±HHMM]; timestamps without a timezone are treated as UTC"
        )


class TimeObject(BaseModel):
    time_obj_uid: str
    time_obj_name: str
    start_time: str | None = None
    end_time: str | None = None

    # time format must be like '1970-01-01T00:00:00+00:00'.
    # needs to match format from database, otherwise changes will be detected for all time objects during import
    # we only write UTC times to the database, so we convert any timezone-aware time to UTC and store it in that format
    @field_validator("start_time", "end_time")
    @classmethod
    def validate_time_format(cls, value: str | None) -> str | None:
        return validate_iso_timestamp_value("Time", value)


class TimeObjectForImport(BaseModel):
    """
    TimeObject model containing all fields required for import into the database.
    """

    mgm_id: int
    time_obj_uid: str
    time_obj_name: str
    start_time: str | None = None
    end_time: str | None = None
    created: int

    @classmethod
    def from_normalized(cls, time_obj: TimeObject, mgm_id: int, import_id: int) -> TimeObjectForImport:
        return cls(
            time_obj_uid=time_obj.time_obj_uid,
            time_obj_name=time_obj.time_obj_name,
            start_time=time_obj.start_time,
            end_time=time_obj.end_time,
            mgm_id=mgm_id,
            created=import_id,
        )
