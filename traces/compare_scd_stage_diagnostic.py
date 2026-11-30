#!/usr/bin/env python3
"""Compare a BizHawk Lua diagnostic against the native V5 trace of the same BK2."""

import argparse
import csv
import gzip
import json
import sys
from pathlib import Path


PHYSICS_FIELDS = (
    "camera_x", "camera_y", "rings", "gameplay_frame_counter", "vblank_counter",
    "player_x", "player_y", "player_x_sub", "player_y_sub", "player_x_speed",
    "player_y_speed", "player_g_speed", "player_angle", "player_routine",
    "player_status_byte", "player_animation_id", "player_mapping_frame",
)


def open_payload(root, name):
    plain, compressed = root / name, root / (name + ".gz")
    if plain.is_file() and compressed.is_file():
        raise ValueError(f"ambiguous plain and gzip copies of {name}")
    if compressed.is_file():
        return gzip.open(compressed, "rt", encoding="utf-8", newline="")
    return plain.open(encoding="utf-8", newline="")


def compare(trace, diagnostic):
    metadata = json.loads((trace / "metadata.json").read_text(encoding="utf-8"))
    with open_payload(trace, "aux_state.jsonl") as stream:
        events = (json.loads(line) for line in stream)
        lag = {event["frame"]: event for event in events if event["event"] == "lag_state"}

    offset = metadata["bk2_frame_offset"]
    header = [
        "scd-stage-diagnostic-v1", metadata["source_bk2_sha256"], str(offset),
        *(str(metadata[key]) for key in ("zone_id", "act", "time_zone_id", "good_future")),
        *(str(int(metadata[key], 16)) for key in ("start_x", "start_y")),
    ]
    with diagnostic.open(encoding="utf-8", newline="") as lua_stream, \
            open_payload(trace, "physics.csv") as native_stream:
        actual_header = lua_stream.readline().rstrip("\n").split(",")
        if actual_header != header:
            raise ValueError(f"movie or stage-entry mismatch: Lua {actual_header}, native {header}")
        rows = 0
        lua_rows = csv.DictReader(lua_stream)
        for index, (native, lua) in enumerate(zip(csv.DictReader(native_stream), lua_rows, strict=True)):
            completed_frame = offset + index + 1
            if int(native["frame"], 16) != index or int(lua["completed_frame"]) != completed_frame:
                raise ValueError(f"row {index}: expected completed frame {completed_frame}")
            expected = {field: int(native[field], 16) for field in PHYSICS_FIELDS}
            expected.update(lagged=int(lag[index]["lagged"]), lagcount=lag[index]["lagcount"])
            for field, value in expected.items():
                if int(lua[field]) != value:
                    raise ValueError(f"row {index}, completed frame {completed_frame}, {field}: "
                                     f"Lua {lua[field]}, native {value}")
            rows += 1
    if not rows or rows != metadata["trace_frame_count"]:
        raise ValueError(f"compared {rows} rows, metadata declares {metadata['trace_frame_count']}")
    return rows, rows * (len(PHYSICS_FIELDS) + 2)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", type=Path)
    parser.add_argument("diagnostic", type=Path)
    args = parser.parse_args()
    try:
        rows, values = compare(args.trace, args.diagnostic)
    except (OSError, EOFError, ValueError, KeyError, TypeError) as error:
        print(f"Sonic CD diagnostic mismatch: {error}", file=sys.stderr)
        return 1
    print(f"Sonic CD diagnostic matched native: {rows} rows, {values} values plus stage entry")
    return 0


if __name__ == "__main__":
    sys.exit(main())
