#!/usr/bin/env python3
"""Read-only validator for the single supported v5 trace fixture contract."""

from __future__ import annotations

import argparse
import csv
import gzip
import json
import re
import sys
from pathlib import Path
from typing import Any, Iterable


# Sonic CD level traces use the ordinary 42-column level layout.
GAMES = frozenset({"s1", "s2", "s3k", "scd"})
GAME_LIST = ", ".join(sorted(GAMES))
LEGACY_KEYS = frozenset({
    "lua_script_version", "csv_version", "ss_csv_version",
    "hardware_timing_schema", "run_schema",
})
SPECIAL_STAGE_WIDTHS = {
    ("s1", "s1_special_stage"): 14,
    ("s2", "s2_special_stage"): 48,
    ("s3k", "s3k_special_stage"): 20,
    ("scd", "scd_special_stage"): 12,
    ("scd", "scd_special_results"): 10,
}
SPECIAL_STAGE_PROFILE_OWNERS = {
    profile: game for game, profile in SPECIAL_STAGE_WIDTHS
}
TIMING_FIELDS = frozenset({
    "event", "raw_frame", "boundary", "kind", "ordinal", "submission_fingerprint",
})
STAGE_LOAD_COUNT = "stage_load_interrupt_count"
STAGE_LOAD_COUNT_FIELDS = frozenset({
    "event", "raw_frame", "ordinal", "load_fingerprint", "routine_zero_count",
})
INTERSTITIAL_TIMING_FIELDS = frozenset({
    "event", "origin", "after_segment", "after_segment_index", "bk2_frame",
    "boundary", "kind", "ordinal", "submission_fingerprint",
})
BOUNDARY_ORDER = {"vint_service": 0, "post_objects": 1, "pre_main_loop": 2, "disc_program_entry": 3, "disc_data_ready": 4}
DISC_BOUNDARIES = {"disc_program_entry", "disc_data_ready"}
KIND_ORDER = {
    "kos_module_queue": 0,
    "kos_decompression_queue": 1,
    "nemesis_plc_queue": 2,
    "disc_work": 3,
}
FINGERPRINT = re.compile(r"sha256:[0-9a-f]{64}\Z")
# Sonic CD lost-V-INT admission (OpenGGF hardware-timing contract, 2026-11-13):
# one {"event":"vint_not_serviced","raw_frame":N} per trace row whose VBlank
# produced no observed interrupt entry. Only scd stage traces declare it.
VINT_SERVICE_FILE = "vint_service_timing.jsonl"
VINT_SERVICE_FIELDS = frozenset({"event", "raw_frame"})
FADE_TIMING_FILE = "special_stage_fade_timing.jsonl"
FADE_TIMING_HANDLERS = {
    "special_stage_fade_lag": "vint_lag",
    "special_stage_fade_end": "vint_copy_stage1_1",
}
TITLE_LAG_FILE = "title_lag_timing.jsonl"
RESULTS_SETUP_FILE = "special_results_setup_timing.jsonl"
RESULTS_SETUP_HANDLERS = {"results_setup_lag": "vint_lag", "results_setup_end": "vint_results"}
RESULTS_SETUP_FIELDS = frozenset({"event", "raw_frame", "setup_ordinal", "submission_fingerprint", "handler"})
SPECIAL_START_FILE = "special_stage_initialization_timing.jsonl"
SPECIAL_START_FIELDS = frozenset({
    "event", "raw_frame", "sequence", "load_ordinal", "phase_ordinal",
    "phase", "submission_fingerprint", "operation",
})
VINT_SERVICE_GAMES = frozenset({"scd"})
LEVEL_MODULE_HOLD = "s3k_level_loop_module_hold"
LEVEL_MODULE_HOLD_FIELDS = frozenset({"event", "raw_frame", "vint_return_pc"})
PARTIAL_OBJECT_PASS = "partial_object_pass"
PARTIAL_OBJECT_PASS_FIELDS = frozenset({"event", "frame", "partial_frame", "vint_return_pc"})


class Validation:
    """Collects independent contract failures without mutating the fixture root."""

    def __init__(self, root: Path, *, require_frame_keyed_auxiliary: bool = False) -> None:
        self.root = root
        self.require_frame_keyed_auxiliary = require_frame_keyed_auxiliary
        self.errors: list[str] = []
        self.s3k_visits: dict[Path, dict[str, Any]] = {}

    def reject(self, path: Path, reason: str) -> None:
        self.errors.append(f"{path}: {reason}")

    def run(self) -> list[str]:
        if not self.root.is_dir():
            self.reject(self.root, "fixture root is not a directory")
            return self.errors
        files = sorted(path for path in self.root.rglob("*") if path.is_file())
        for path in files:
            if "_retro" in path.name:
                self.reject(path, "alternate *_retro sidecars are forbidden")
        metadata_paths = [path for path in files if path.name in {"metadata.json", "metadata.json.gz"}]
        manifest_paths = [path for path in files if path.name in {"run_manifest.json", "run_manifest.json.gz"}]
        if not metadata_paths:
            self.reject(self.root, "trace fleet must contain at least one metadata document")
        fixture_directories = {path.parent for path in metadata_paths}
        run_directories = {path.parent for path in manifest_paths}
        for path in files:
            if path.name in {FADE_TIMING_FILE, FADE_TIMING_FILE + ".gz"} and path.parent not in fixture_directories:
                self.reject(path, "fade timing requires special-stage segment metadata")
            if path.name in {TITLE_LAG_FILE, TITLE_LAG_FILE + ".gz"} and path.parent not in fixture_directories:
                self.reject(path, "title lag requires a Sonic CD title member")
            if path.name in {RESULTS_SETUP_FILE, RESULTS_SETUP_FILE + ".gz"} and path.parent not in run_directories:
                self.reject(path, "results setup timing requires a Sonic CD run root")
            if path.name in {SPECIAL_START_FILE, SPECIAL_START_FILE + ".gz"} and path.parent not in run_directories:
                self.reject(path, "special-stage initialization requires an S3K run root")
        for path in metadata_paths:
            self.validate_metadata(path)
        for path in manifest_paths:
            self.validate_manifest(path)
        return self.errors

    def validate_metadata(self, path: Path) -> None:
        metadata = self.read_json(path)
        if metadata is None:
            return
        if not isinstance(metadata, dict):
            self.reject(path, "metadata must be a JSON object")
            return
        self.validate_envelope(path, metadata)
        game = metadata.get("game")
        profile = metadata.get("trace_profile")
        if game not in GAMES:
            self.reject(path, f"game must be one of {GAME_LIST}")
        # S1's native level and credits writers predate the shared profile
        # field and intentionally omit it; their v5 contract is identified by
        # the trace_type/zone surface.  S2 and S3K use the profile to select
        # their recorder-owned auxiliary surface and must publish it.
        if game in {"s2", "s3k"} and (not isinstance(profile, str) or not profile):
            self.reject(path, "trace_profile must be a non-empty string")
        owner = SPECIAL_STAGE_PROFILE_OWNERS.get(profile)
        if owner is not None and game != owner:
            self.reject(path, f"trace_profile {profile} is owned by another game")
        trace_frame_count = metadata.get("trace_frame_count")
        valid_trace_frame_count = (
            isinstance(trace_frame_count, int)
            and not isinstance(trace_frame_count, bool)
            and trace_frame_count >= 0
        )
        if not valid_trace_frame_count:
            self.reject(path, "trace_frame_count must be a non-negative integer")
        fixture_directory = path.parent
        physics = self.single_payload(fixture_directory, "physics.csv")
        if physics is not None and isinstance(game, str) and isinstance(profile, str):
            width = 3 if profile == "scd_title" else SPECIAL_STAGE_WIDTHS.get((game, profile), 42)
            special = game == "s3k" and profile == "s3k_special_stage"
            count = self.validate_rows(physics, width, indexed=special)
            # Manifests are checked after the member pass. Only an installed,
            # physically complete recording can establish a timing window.
            if special and valid_trace_frame_count and count == trace_frame_count:
                self.s3k_visits[path] = metadata
        auxiliary = self.single_payload(fixture_directory, "aux_state.jsonl", required=False)
        capabilities = metadata.get("aux_schema_extras")
        partial_pass = isinstance(capabilities, list) and PARTIAL_OBJECT_PASS in capabilities
        if partial_pass and (game != "s3k" or profile != "complete_run"
                             or metadata.get("bonus_stage_type") is not None):
            self.reject(path, "partial_object_pass requires an S3K V5 complete-run level trace")
        if auxiliary is not None and (self.require_frame_keyed_auxiliary or partial_pass):
            self.validate_auxiliary(auxiliary, physics, partial_pass)
        elif partial_pass:
            self.reject(path, "advertised partial_object_pass has no observations")
        timing = self.single_payload(fixture_directory, "hardware_timing.jsonl", required=False)
        if timing is not None and valid_trace_frame_count:
            level_physics = physics if (game == "s3k" and profile == "complete_run"
                                        and metadata.get("bonus_stage_type") is None) else None
            self.validate_timing(timing, trace_frame_count, level_physics=level_physics)
        vint_service = self.single_payload(fixture_directory, VINT_SERVICE_FILE, required=False)
        if vint_service is not None:
            if game not in VINT_SERVICE_GAMES or profile != "scd_stage":
                self.reject(vint_service, f"{VINT_SERVICE_FILE} is declared only for scd stage traces")
            elif valid_trace_frame_count and physics is not None:
                self.validate_vint_service(vint_service, physics, trace_frame_count)

        fade_timing = self.single_payload(fixture_directory, FADE_TIMING_FILE, required=False)
        if fade_timing is not None:
            if game != "scd" or profile != "scd_special_stage":
                self.reject(fade_timing, "fade timing is declared only for Sonic CD special-stage members")
            elif valid_trace_frame_count:
                self.validate_special_stage_fade(fade_timing, trace_frame_count)

        title_lag = self.single_payload(fixture_directory, TITLE_LAG_FILE, required=profile == "scd_title")
        if profile == "scd_title":
            manifest_path = fixture_directory.parent / "run_manifest.json"
            manifest = self.read_json(manifest_path) if manifest_path.is_file() else None
            members = manifest.get("segments") if isinstance(manifest, dict) else None
            member = next((item for item in members if isinstance(item, dict)
                           and item.get("dir") == fixture_directory.name), None) if isinstance(members, list) else None
            if (game != "scd" or member is None or member.get("kind") != "title_screen"
                    or manifest.get("game") != "scd"
                    or member.get("bk2_frame_offset") != metadata.get("bk2_frame_offset")
                    or member.get("trace_frame_count") != trace_frame_count
                    or manifest.get("source_bk2") != metadata.get("source_bk2")):
                self.reject(path, "scd_title must match its Sonic CD run member")
            if title_lag is not None and valid_trace_frame_count:
                self.validate_title_lag(title_lag, trace_frame_count)
        elif title_lag is not None:
            self.reject(title_lag, "title lag requires a Sonic CD title member")

    def validate_title_lag(self, path: Path, frame_count: int) -> None:
        content = self.read_text(path)
        if content is None:
            return
        if content and (not content.endswith("\n") or "\r" in content):
            self.reject(path, f"{TITLE_LAG_FILE} must use LF-terminated UTF-8 lines")
            return
        previous = 0
        for number, line in enumerate(content.splitlines(), start=1):
            try:
                event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
                if (line != line.strip() or not isinstance(event, dict)
                        or set(event) != {"event", "raw_frame", "handler"}
                        or event["event"] != "title_lag" or event["handler"] != "vint_lag"):
                    raise ValueError("has invalid title lag event or handler")
                row = event["raw_frame"]
                if type(row) is not int or not 0 < row < frame_count - 1:
                    raise ValueError("is outside the title lag phase")
                if row <= previous:
                    raise ValueError("raw_frame must be strictly increasing")
            except ValueError as error:
                self.reject(path, f"line {number} {error}")
                return
            previous = row

    def validate_special_stage_fade(self, path: Path, frame_count: int) -> None:
        content = self.read_text(path)
        if content is None:
            return
        if content and (not content.endswith("\n") or "\r" in content):
            self.reject(path, f"{FADE_TIMING_FILE} must use LF-terminated UTF-8 lines")
            return
        previous = 0
        ended = False
        for number, line in enumerate(content.splitlines(), start=1):
            try:
                name, row = self.parse_special_stage_fade_event(line)
                if ended or not 0 < row < frame_count or name == "special_stage_fade_end" and row < 24:
                    raise ValueError("is outside the entry fade")
                if row <= previous:
                    raise ValueError("raw_frame must be strictly increasing")
            except ValueError as error:
                self.reject(path, f"line {number} {error}")
                return
            previous = row
            ended = name == "special_stage_fade_end"
        if not ended:
            self.reject(path, "missing observed fade end")

    @staticmethod
    def parse_special_stage_fade_event(line: str) -> tuple[str, int]:
        if not line or line != line.strip():
            raise ValueError("must be one compact JSON event")
        try:
            event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
        except (json.JSONDecodeError, ValueError) as error:
            raise ValueError("malformed JSON or duplicate field") from error
        if not isinstance(event, dict) or set(event) != {"event", "raw_frame", "handler"}:
            raise ValueError("has unknown or missing field")
        name, row = event["event"], event["raw_frame"]
        if not isinstance(name, str) or name not in FADE_TIMING_HANDLERS:
            raise ValueError("has invalid event")
        if event["handler"] != FADE_TIMING_HANDLERS[name]:
            raise ValueError("has invalid handler for its event")
        if type(row) is not int:
            raise ValueError("has invalid raw_frame")
        return name, row

    def validate_manifest(self, path: Path) -> None:
        manifest = self.read_json(path)
        if manifest is None:
            return
        if not isinstance(manifest, dict):
            self.reject(path, "run manifest must be a JSON object")
            return
        self.validate_envelope(path, manifest)
        if manifest.get("game") not in GAMES:
            self.reject(path, f"game must be one of {GAME_LIST}")
        if not isinstance(manifest.get("run_id"), str) or not manifest["run_id"]:
            self.reject(path, "run_id must be a non-empty string")
        if not isinstance(manifest.get("segments"), list):
            self.reject(path, "segments must be an array")
        elif not manifest["segments"]:
            self.reject(path, "segments must contain at least one member")
        if not isinstance(manifest.get("transitions"), list):
            self.reject(path, "transitions must be an array")
        transitions = manifest.get("dynamic_art_gap_transitions")
        if not isinstance(transitions, list):
            self.reject(path, "dynamic_art_gap_transitions must be an array")
        self.validate_manifest_member_order(path, manifest)
        timing = self.single_payload(path.parent, "hardware_timing.jsonl", required=False)
        if manifest.get("game") == "scd":
            if timing is None:
                self.reject(path, "Sonic CD run requires recorded disc program readiness")
            else:
                self.validate_run_disc_work(timing, manifest)
        elif timing is not None:
            self.reject(timing, "stage readiness requires a Sonic CD run manifest")
        results_setup = self.single_payload(path.parent, RESULTS_SETUP_FILE, required=False)
        if results_setup is not None:
            self.validate_results_setup(results_setup, manifest)
        interstitial = self.single_payload(path.parent, "hardware_timing_interstitial.jsonl", required=False)
        if interstitial is not None:
            self.validate_interstitial_timing(interstitial)
        startup = self.single_payload(path.parent, SPECIAL_START_FILE, required=False)
        if startup is not None:
            self.validate_special_stage_initialization(startup, manifest)

    def validate_special_stage_initialization(self, path: Path, manifest: dict[str, Any]) -> None:
        if manifest.get("game") != "s3k":
            self.reject(path, "special-stage initialization requires an S3K run root")
            return
        movie = manifest.get("source_bk2")
        if not isinstance(movie, str) or not movie.strip():
            self.reject(path, "special-stage initialization requires a nonempty source_bk2")
            return
        segments = manifest.get("segments")
        if not isinstance(segments, list):
            return  # The manifest check reports the missing array.
        visits = []
        for index, segment in enumerate(segments):
            if not isinstance(segment, dict) or segment.get("kind") != "special_stage":
                continue
            start, count = segment.get("bk2_frame_offset"), segment.get("trace_frame_count")
            if type(start) is not int or start < 0 or type(count) is not int or count <= 0:
                self.reject(path, "special-stage visit requires a valid physical row range")
                return
            name = segment.get("dir")
            if not isinstance(name, str) or not name or name == ".." or Path(name).name != name:
                self.reject(path, f"segment {index} needs an installed special-stage directory")
                return
            member = self.single_payload(path.parent / name, "metadata.json")
            meta = self.s3k_visits.get(member) if member is not None else None
            if (meta is None or type(meta.get("bk2_frame_offset")) is not int
                    or meta["bk2_frame_offset"] != start or meta["trace_frame_count"] != count
                    or meta["trace_profile"] != segment.get("trace_profile")
                    or type(segment.get("special_stage_index")) is not int
                    or type(meta.get("special_stage_index")) is not int
                    or not 0 <= meta["special_stage_index"] <= 255
                    or meta["special_stage_index"] != segment["special_stage_index"]
                    or meta.get("run_id") != manifest.get("run_id")
                    or meta.get("source_bk2") != movie
                    or type(meta.get("segment_index")) is not int or meta["segment_index"] != index):
                self.reject(path, f"segment {index} does not match its installed special-stage recording")
                return
            visits.append((start, start + count))
        content = self.read_text(path)
        if content is None:
            return
        if not content.endswith("\n") or "\r" in content:
            self.reject(path, f"{SPECIAL_START_FILE} must use LF-terminated UTF-8 lines")
            return

        # Each visit owns a masked setup and one wait row. Only the tail
        # can have a second observation, a resume after routine-zero service.
        visit, phase, sequence = 1, 1, 0
        previous, expected_row, identity = -1, None, None
        for number, line in enumerate(content[:-1].split("\n"), 1):
            try:
                event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
                if (line != line.strip() or not isinstance(event, dict) or set(event) != SPECIAL_START_FIELDS
                        or event["event"] != "load_phase_timing"):
                    raise ValueError("invalid special-stage timing event or fields")
                if (type(event["load_ordinal"]) is not int or event["load_ordinal"] != visit
                        or visit > len(visits)):
                    raise ValueError("unexpected special-stage visit ordinal")
                name = "special_stage_setup" if phase == 1 else "special_stage_entry_tail"
                if (type(event["phase_ordinal"]) is not int or event["phase_ordinal"] != phase
                        or event["phase"] != name):
                    raise ValueError(f"expected phase {phase} ({name})")
                row = event["raw_frame"]
                start, end = visits[visit - 1]
                if (type(row) is not int or not start <= row < min(end, 2**31)
                        or (row <= previous if expected_row is None else row != expected_row)
                        or type(event["sequence"]) is not int or event["sequence"] != sequence):
                    raise ValueError(f"invalid physical row or sequence during {name}")
                fingerprint = event["submission_fingerprint"]
                if (not isinstance(fingerprint, str) or not FINGERPRINT.fullmatch(fingerprint)
                        or identity not in (None, fingerprint)):
                    raise ValueError(f"invalid or changed submission_fingerprint during {name}")
                operation = event["operation"]
                previous = row
                if phase == 1 and operation == "hold":
                    expected_row, identity = row + 1, fingerprint
                elif phase == 1 and operation == "resume":
                    phase, expected_row, identity = 2, row + 1, None
                elif phase == 2 and sequence == 0 and operation == "vint_0":
                    sequence, expected_row, identity = 1, row, fingerprint
                elif phase == 2 and operation == "resume":
                    visit, phase, sequence = visit + 1, 1, 0
                    expected_row, identity = None, None
                else:
                    raise ValueError(f"unexpected operation during {name}")
            except ValueError as error:
                self.reject(path, f"line {number} {error}")
                return
        if visit != len(visits) + 1:
            self.reject(path, f"incomplete special-stage initialization for visit {visit}")

    def validate_results_setup(self, path: Path, manifest: dict[str, Any]) -> None:
        if manifest.get("game") != "scd":
            self.reject(path, "results setup timing requires a Sonic CD run root")
            return
        transitions, segments = manifest.get("transitions"), manifest.get("segments")
        if not isinstance(transitions, list) or not isinstance(segments, list):
            return
        gaps = []
        for edge in transitions:
            if not isinstance(edge, dict) or edge.get("entry_kind") != "special_results":
                continue
            source, destination = edge.get("mode_change_bk2_frame"), edge.get("to_segment")
            if type(source) is not int or type(destination) is not int or not 0 <= destination < len(segments):
                return
            target = segments[destination]
            if not isinstance(target, dict) or type(target.get("bk2_frame_offset")) is not int:
                return
            gaps.append((source, target["bk2_frame_offset"]))
        content = self.read_text(path)
        if content is None:
            return
        if not content.endswith("\n") or "\r" in content:
            self.reject(path, f"{RESULTS_SETUP_FILE} must use LF-terminated UTF-8 lines")
            return
        ordinal, previous, identity = 0, None, None
        for number, line in enumerate(content.splitlines(), 1):
            try:
                event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
                if line != line.strip() or not isinstance(event, dict) or set(event) != RESULTS_SETUP_FIELDS:
                    raise ValueError("has unknown or missing field")
                name, row = event["event"], event["raw_frame"]
                if not isinstance(name, str) or RESULTS_SETUP_HANDLERS.get(name) != event["handler"] or name not in RESULTS_SETUP_HANDLERS:
                    raise ValueError("has invalid handler for its event")
                if type(event["setup_ordinal"]) is not int or event["setup_ordinal"] != ordinal or ordinal >= len(gaps):
                    raise ValueError("has invalid setup ordinal")
                start, end = gaps[ordinal]
                if type(row) is not int or not start <= row < end:
                    raise ValueError("is outside the results setup gap")
                fingerprint = event["submission_fingerprint"]
                if not isinstance(fingerprint, str) or not FINGERPRINT.fullmatch(fingerprint) or identity not in (None, fingerprint):
                    raise ValueError("has inconsistent results setup identity")
                identity = fingerprint
                if name == "results_setup_end":
                    if row != end - 1 or previous not in (None, row):
                        raise ValueError("results setup end must follow its last lag and precede first service")
                    ordinal, previous, identity = ordinal + 1, None, None
                else:
                    if previous is not None and row != previous + 1:
                        raise ValueError("setup lag rows must be consecutive and ordered")
                    previous = row
            except ValueError as error:
                self.reject(path, f"line {number} {error}")
                return
        if not gaps or ordinal != len(gaps):
            self.reject(path, "missing observed results setup end")

    def validate_envelope(self, path: Path, document: dict[str, Any]) -> None:
        for key in sorted(LEGACY_KEYS.intersection(document)):
            self.reject(path, f"forbidden legacy key {key}")
        if document.get("trace_schema") != 5 or isinstance(document.get("trace_schema"), bool):
            self.reject(path, "trace_schema must be integer 5")
        if document.get("recorder") != "native-bizhawk-headless":
            self.reject(path, "recorder must be native-bizhawk-headless")
        if document.get("recorder_version") != "3.0":
            self.reject(path, "recorder_version must be 3.0")

    def single_payload(self, directory: Path, name: str, required: bool = True) -> Path | None:
        candidates = [directory / name, directory / f"{name}.gz"]
        present = [path for path in candidates if path.is_file()]
        if len(present) == 1:
            return present[0]
        if not present and required:
            self.reject(directory / name, f"missing required {name} payload")
        elif len(present) > 1:
            self.reject(directory / name, f"both plain and gzipped {name} payloads are present")
        return None

    def validate_rows(self, path: Path, width: int, *, indexed: bool = False) -> int | None:
        content = self.read_text(path)
        if content is None:
            return None
        try:
            rows = csv.reader(content.splitlines())
            number = -1
            addressable = True
            for number, row in enumerate(rows):
                if len(row) != width:
                    self.reject(path, f"row {number} has {len(row)} columns; expected {width}")
                # Standalone V5 samples can start at any frame. Only a complete
                # zero-based visit can supply a physical timing window.
                if indexed and (not row or row[0] != ("frame" if not number else str(number - 1))):
                    addressable = False
            return number if addressable else None  # Row zero is the CSV header.
        except csv.Error as error:
            self.reject(path, f"invalid CSV: {error}")
            return None

    def validate_auxiliary(self, path: Path, physics: Path | None, partial_pass: bool) -> None:
        content = self.read_text(path)
        if content is None:
            return
        observations: list[tuple[int, int]] = []
        for number, line in enumerate(content.splitlines(), start=1):
            if not line.strip():
                continue
            try:
                event = json.loads(line)
            except json.JSONDecodeError as error:
                self.reject(path, f"line {number} malformed JSON: {error.msg}")
                continue
            if not isinstance(event, dict):
                self.reject(path, f"line {number} must be a JSON object")
                continue
            frame = event.get("frame")
            if not isinstance(frame, int) or isinstance(frame, bool):
                self.reject(path, f"line {number} has invalid or missing frame")
                continue
            if event.get("event") != PARTIAL_OBJECT_PASS:
                continue
            if not partial_pass:
                self.reject(path, f"line {number}: partial_object_pass requires its metadata capability")
                continue
            partial_frame = event.get("partial_frame")
            pc = event.get("vint_return_pc")
            if (set(event) != PARTIAL_OBJECT_PASS_FIELDS or type(partial_frame) is not int
                    or partial_frame < 0 or frame != partial_frame + 1 or type(pc) is not int
                    or pc & 1 or not 0x246DA <= pc < 0x249BA):
                self.reject(path, f"line {number} has invalid partial_object_pass evidence")
                continue
            observations.append((partial_frame, frame))
        if partial_pass and not observations:
            self.reject(path, "advertised partial_object_pass has no observations")
        if observations and physics is not None:
            self.validate_completed_object_pass_rows(path, physics, observations)

    def validate_completed_object_pass_rows(
        self, path: Path, physics: Path, observations: list[tuple[int, int]],
    ) -> None:
        content = self.read_text(physics)
        if content is None:
            return
        clock_fields = ("gameplay_frame_counter", "vblank_counter", "lag_counter")
        try:
            rows = [(int(row["frame"], 16), tuple(int(row[field], 16) for field in clock_fields))
                    for row in csv.DictReader(content.splitlines())]
        except (csv.Error, ValueError, TypeError, KeyError):
            self.reject(physics, "partial_object_pass requires readable level and VInt clocks")
            return
        indices = {frame: i for i, (frame, _) in enumerate(rows)}
        if len(indices) != len(rows):
            self.reject(physics, "duplicate trace frame in a partial_object_pass segment")
            return
        paired = set()
        for raw_frame, completed_frame in observations:
            index = indices.get(raw_frame)
            if (index is None or indices.get(completed_frame) != index + 1
                    or raw_frame in paired or completed_frame in paired):
                self.reject(path, f"partial_object_pass rows are missing, nonadjacent or overlap at frame {completed_frame}")
                continue
            level, vint, lag = rows[index][1]
            next_level, next_vint, next_lag = rows[index + 1][1]
            previous_level = rows[index - 1][1][0] if index else None
            if (min(level, vint, lag, next_level, next_vint, next_lag) < 0 or level != next_level
                    or (next_vint - vint) & 0xFFFF != 1 or (next_lag - lag) & 0xFFFF != 1
                    or (previous_level is not None and
                        (previous_level < 0 or (level - previous_level) & 0xFFFF != 1))):
                self.reject(path, f"partial_object_pass has invalid level, VInt or lag clocks at frame {completed_frame}")
            paired.update((raw_frame, completed_frame))

    def validate_level_module_holds(self, path: Path, physics: Path, holds: list[int]) -> None:
        content = self.read_text(physics)
        if content is None:
            return
        columns = ("frame", "gameplay_frame_counter", "vblank_counter", "lag_counter")
        try:
            rows = [tuple(int(row[key], 16) for key in columns)
                    for row in csv.DictReader(content.splitlines())]
        except (csv.Error, ValueError, TypeError, KeyError):
            self.reject(physics, "LevelLoop module holds require readable structural clocks")
            return
        for hold in holds:
            if hold >= len(rows) or tuple(row[0] for row in rows[hold - 2:hold + 1]) != (hold - 2, hold - 1, hold):
                self.reject(path, f"missing LevelLoop module-hold rows at frame {hold}")
                continue
            _, previous_level, _, _ = rows[hold - 2]
            _, level, vint, lag = rows[hold - 1]
            _, held_level, held_vint, held_lag = rows[hold]
            if (min(previous_level, level, vint, lag, held_level, held_vint, held_lag) < 0
                    or (level - previous_level) & 0xFFFF != 1 or held_level != level
                    or (held_vint - vint) & 0xFFFF != 1 or (held_lag - lag) & 0xFFFF != 1):
                self.reject(path, f"invalid LevelLoop module-hold clocks at frame {hold}")

    def validate_manifest_member_order(
        self, path: Path, manifest: dict[str, Any]
    ) -> None:
        segments = manifest.get("segments")
        if isinstance(segments, list):
            previous_offset: int | None = None
            for index, segment in enumerate(segments):
                if not isinstance(segment, dict):
                    self.reject(path, f"segment {index} must be a JSON object")
                    continue
                offset = segment.get("bk2_frame_offset")
                if not isinstance(offset, int) or isinstance(offset, bool):
                    self.reject(path, f"segment {index} has invalid bk2_frame_offset")
                    continue
                if previous_offset is not None and offset <= previous_offset:
                    self.reject(
                        path,
                        f"segment {index} bk2_frame_offset must be strictly increasing",
                    )
                previous_offset = offset

        transitions = manifest.get("transitions")
        if isinstance(transitions, list):
            previous_from: int | None = None
            for index, transition in enumerate(transitions):
                if not isinstance(transition, dict):
                    self.reject(path, f"transition {index} must be a JSON object")
                    continue
                from_segment = transition.get("from_segment")
                if not isinstance(from_segment, int) or isinstance(from_segment, bool):
                    self.reject(path, f"transition {index} has invalid from_segment")
                    continue
                if previous_from is not None and from_segment <= previous_from:
                    self.reject(
                        path,
                        f"transition {index} from_segment must be strictly increasing",
                    )
                previous_from = from_segment

    def validate_run_disc_work(self, path: Path, manifest: dict[str, Any]) -> None:
        if manifest.get("game") != "scd":
            self.reject(path, "stage readiness requires a Sonic CD run manifest")
            return
        segments = manifest.get("segments")
        transitions = manifest.get("transitions")
        if (not isinstance(segments, list) or len(segments) < 2
                or not isinstance(transitions, list) or len(transitions) != len(segments) - 1):
            self.reject(path, "stage readiness requires adjacent stage transitions")
            return
        opening = (len(transitions) == 1 and isinstance(transitions[0], dict)
                   and transitions[0].get("entry_kind") == "opening_return")
        attract = [edge.get("entry_kind") if isinstance(edge, dict) else None
                   for edge in transitions] == ["opening_return", "demo_entry", "demo_return"]
        entry_kinds = [edge.get("entry_kind") if isinstance(edge, dict) else None for edge in transitions]
        # ending_return joins Metallic Madness act 3 to one final returning TITLEM; it is the run's
        # last transition and cannot share a run with opening_return.
        ending = entry_kinds[-1] == "ending_return"
        if ("ending_return" in entry_kinds[:-1]
                or ending and "opening_return" in entry_kinds):
            self.reject(path, "ending_return must be the only return and the run's final transition")
            return
        profiles = {"level": "scd_stage", "title_screen": "scd_title", "special_stage": "scd_special_stage",
                    "special_stage_results": "scd_special_results"}
        for index, seg in enumerate(segments):
            if (not isinstance(seg, dict) or not isinstance(seg.get("kind"), str)
                    or seg["kind"] not in profiles
                    or seg.get("trace_profile") != profiles[seg["kind"]]
                    or type(seg.get("bk2_frame_offset")) is not int or seg["bk2_frame_offset"] < 0
                    or type(seg.get("trace_frame_count")) is not int or seg["trace_frame_count"] <= 0):
                self.reject(path, "stage readiness requires valid program spans")
                return
            if seg["kind"] == "level":
                if ("special_stage_index" in seg or not isinstance(seg.get("stage_file"), str)
                        or type(seg.get("zone_id")) is not int or type(seg.get("act")) is not int):
                    self.reject(path, "invalid Sonic CD level identity")
                    return
            elif seg["kind"] == "title_screen":
                if (index != 0 and not (opening or attract or ending and index == len(segments) - 1)
                        or any(field in seg for field in ("stage_file", "zone_id", "act", "special_stage_index"))):
                    self.reject(path, "invalid Sonic CD title identity")
                    return
            elif (type(seg.get("special_stage_index")) is not int
                  or not 0 <= seg["special_stage_index"] < 7
                  or any(field in seg for field in ("stage_file", "zone_id", "act"))):
                self.reject(path, "invalid Sonic CD special program identity")
                return
        kinds = [member["kind"] for member in segments]
        if (opening and kinds != ["title_screen", "title_screen"]
                or attract and kinds != ["title_screen", "title_screen", "level", "title_screen"]
                or ending and (kinds[0] not in ("level", "title_screen") or kinds[-2:] != ["level", "title_screen"])
                or not (opening or attract or ending)
                and (kinds[0] not in ("level", "title_screen") or kinds[-1] != "level")):
            self.reject(path, "invalid Sonic CD program endpoints")
            return
        expected_kinds = {
            ("title_screen", "title_screen"): ("opening_return",),
            ("title_screen", "level"): ("demo_entry",) if attract else ("new_game",),
            ("level", "title_screen"): ("demo_return",) if attract else ("ending_return",) if ending else (),
            ("level", "level"): ("level_advance", "time_warp"),
            ("level", "special_stage"): ("giant_ring",),
            ("special_stage", "special_stage_results"): ("special_results",),
            ("special_stage_results", "level"): ("stage_exit",),
        }
        spans = []
        load_windows = []
        first = segments[0]
        first_dir = first.get("dir")
        if first["kind"] == "level" and isinstance(first_dir, str):
            member = (path.parent / first_dir).resolve()
            metadata = member / "metadata.json"
            if path.parent.resolve() in member.parents and metadata.is_file():
                identity = self.read_json(metadata)
                if isinstance(identity, dict) and "source_bk2_saveram_sha256" in identity:
                    # The saved movie reaches the first stage through production Continue.
                    startup_window = (0, first["bk2_frame_offset"])
                    load_windows.append(startup_window)
                    spans.append(startup_window)
        for index, edge in enumerate(transitions):
            source, destination = segments[index:index + 2]
            kinds = expected_kinds.get((source["kind"], destination["kind"]), ())
            end = source["bk2_frame_offset"] + source["trace_frame_count"]
            start = destination["bk2_frame_offset"]
            if (not isinstance(edge, dict) or edge.get("from_segment") != index
                    or edge.get("to_segment") != index + 1 or edge.get("entry_kind") not in kinds
                    or edge.get("mode_change_bk2_frame") != end or start < end
                    or any(field in edge for field in ("gap_admission_runs", "rings_before", "rings_after",
                                                       "emeralds_before", "emeralds_after", "saved_x_pos",
                                                       "saved_y_pos", "last_star_post_hit", "special_bonus_entry_flag"))):
                self.reject(path, "stage readiness requires adjacent program transitions")
                return
            if edge["entry_kind"] == "new_game" and destination["stage_file"] != "R11A":
                self.reject(path, "Sonic CD New Game must enter R11A")
                return
            if attract and edge["entry_kind"] == "demo_entry" and destination["stage_file"] != "DEMO11A":
                self.reject(path, "Sonic CD attract demo must enter DEMO11A")
                return
            if edge["entry_kind"] == "ending_return" and source["stage_file"] not in ("R83C", "R83D"):
                self.reject(path, "Sonic CD ending_return must leave Metallic Madness act 3")
                return
            if edge["entry_kind"] == "special_results":
                if source["special_stage_index"] != destination["special_stage_index"]:
                    self.reject(path, "special results must retain the entering stage identity")
                    return
            else:
                spans.append((end, start))
            if destination["kind"] == "level":
                load_windows.append((end, start))
        count = segments[-1]["bk2_frame_offset"] + segments[-1]["trace_frame_count"]
        self.validate_timing(path, count, (first["bk2_frame_offset"], spans),
                             opening_window=spans[0] if opening or attract else None, load_windows=tuple(load_windows),
                             ending_window=spans[-1] if ending else None)

    def validate_timing(self, path: Path, frame_count: int,
                        disc_windows: tuple[int, list[tuple[int, int]]] | None = None,
                        opening_window: tuple[int, int] | None = None,
                        load_windows: tuple[tuple[int, int], ...] = (),
                        ending_window: tuple[int, int] | None = None,
                        level_physics: Path | None = None) -> None:
        content = self.read_text(path)
        if content is None:
            return
        if content and (not content.endswith("\n") or "\r" in content):
            self.reject(path, "hardware_timing.jsonl must use LF-terminated UTF-8 lines")
            return
        previous: tuple[int, int, int, int] | None = None
        initial_errors = len(self.errors)
        disc_events: list[tuple[int, int, str, str]] = []
        load_counts: list[tuple[int, int, str, int]] = []
        module_holds: list[int] = []
        ordinals: dict[str, int] = {}
        identities: set[tuple[str, int]] = set()
        for number, line in enumerate(content.splitlines(), start=1):
            if not line or line != line.strip():
                self.reject(path, f"line {number} must be one compact JSON event")
                continue
            event = self.parse_timing_event(path, number, line, disc_windows is not None,
                                            level_physics is not None)
            if event is None:
                continue
            raw_frame, boundary, kind, ordinal, fingerprint, count = event
            if raw_frame >= frame_count:
                self.reject(path, f"line {number} raw_frame {raw_frame} is outside [0, {frame_count})")
            if kind == LEVEL_MODULE_HOLD:
                ordering = (raw_frame, -1, 0, 0)
                if previous is not None and ordering <= previous:
                    self.reject(path, f"line {number} events must use canonical ordering")
                previous = ordering
                module_holds.append(raw_frame)
                continue
            identity = (kind, ordinal)
            if identity in identities:
                self.reject(path, f"line {number} has duplicate identity {kind}#{ordinal}")
            identities.add(identity)
            if kind in ordinals and ordinal <= ordinals[kind]:
                self.reject(path, f"line {number} ordinal must increase per kind {kind}")
            ordinals[kind] = ordinal
            ordering = (raw_frame, int(count is not None), 0, ordinal) if disc_windows is not None else (
                raw_frame, BOUNDARY_ORDER[boundary], KIND_ORDER[kind], ordinal)
            if previous is not None and ordering <= previous:
                self.reject(path, f"line {number} events must use canonical ordering")
            previous = ordering
            if count is not None:
                load_counts.append((ordinal, raw_frame, fingerprint, count))
            elif disc_windows is not None:
                disc_events.append((ordinal, raw_frame, boundary, fingerprint))
        if module_holds and level_physics is not None and len(self.errors) == initial_errors:
            self.validate_level_module_holds(path, level_physics, module_holds)
        if disc_windows is None or len(self.errors) != initial_errors:
            return
        first_row, required_entries = disc_windows
        for index, (ordinal, raw_frame, _, _) in enumerate(disc_events):
            if ordinal != index or raw_frame < first_row:
                self.reject(path, f"disc work outside its run window or nonconsecutive ordinal {ordinal}")
        if opening_window is not None:
            source_end, returning = opening_window
            expected = ("disc_program_entry", "disc_data_ready", "disc_program_entry")
            tail = required_entries[1:]
            expected += ("disc_program_entry",) * len(tail)
            if (tuple(boundary for _, _, boundary, _ in disc_events) != expected
                    or not source_end <= disc_events[0][1] < disc_events[1][1] < disc_events[2][1] == returning
                    or any(observed[1] != end for observed, (_, end) in zip(disc_events[3:], tail))):
                self.reject(path, "opening run requires OPEN_M, first OPN.STM bank and returning TITLEM services in order")
        else:
            if ending_window is not None:
                # ENDING.MMD at Start, the selected stream at its first whole bank, then TITLEM at its
                # first armed service: exactly these three disc edges, in order, close the run.
                source_end, returning = ending_window
                window = [event for event in disc_events if event[1] >= source_end]
                if (tuple(boundary for _, _, boundary, _ in window)
                        != ("disc_program_entry", "disc_data_ready", "disc_program_entry")
                        or window != disc_events[-3:]
                        or not source_end <= window[0][1] < window[1][1] < window[2][1] == returning):
                    self.reject(path, "ending run requires ENDING.MMD, its first stream bank and returning TITLEM services in order")
                required_entries = required_entries[:-1]
            for start, end in required_entries:
                if not any(start <= row <= end and boundary == "disc_program_entry"
                           for _, row, boundary, _ in disc_events):
                    self.reject(path, f"missing disc program entry in [{start}, {end}]")
        if len(load_counts) != len(load_windows):
            self.reject(path, f"expected {len(load_windows)} stage-load counts, found {len(load_counts)}")
            return
        for index, ((ordinal, row, fingerprint, count), (start, end)) in enumerate(zip(load_counts, load_windows)):
            if ordinal != index or row != end or count > end - start:
                self.reject(path, f"stage-load count has invalid ordinal, row or load window at ordinal {index}")
            identities = {fp for _, at, boundary, fp in disc_events if at == row and boundary == "disc_program_entry"}
            if identities and fingerprint not in identities:
                self.reject(path, f"stage-load count disagrees with disc program identity at ordinal {index}")

    def validate_vint_service(self, path: Path, physics: Path, frame_count: int) -> None:
        """Grammar plus one structural rule: an event row must repeat the previous
        row's gameplay_frame_counter (a VBlank-only row). A row that ran a main
        loop cannot have lost its V-INT, so an event placed there (for example
        from the first row whose vblank_counter falls short) is rejected."""
        content = self.read_text(path)
        rows = self.read_text(physics)
        if content is None or rows is None:
            return
        if content and (not content.endswith("\n") or "\r" in content):
            self.reject(path, f"{VINT_SERVICE_FILE} must use LF-terminated UTF-8 lines")
            return
        counters: list[str] = []
        try:
            reader = csv.reader(rows.splitlines())
            header = next(reader, [])
            column = header.index("gameplay_frame_counter")
            counters = [row[column] for row in reader]
        except (csv.Error, ValueError, IndexError):
            self.reject(path, "physics rows have no readable gameplay_frame_counter")
            return
        previous: int | None = None
        for number, line in enumerate(content.splitlines(), start=1):
            if not line or line != line.strip():
                self.reject(path, f"line {number} must be one compact JSON event")
                continue
            try:
                event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
            except (json.JSONDecodeError, ValueError) as error:
                self.reject(path, f"line {number} malformed JSON: {error}")
                continue
            if not isinstance(event, dict) or set(event) != VINT_SERVICE_FIELDS:
                self.reject(path, f"line {number} must have exactly the fields event and raw_frame")
                continue
            if event["event"] != "vint_not_serviced":
                self.reject(path, f"line {number} has invalid event")
            raw_frame = event["raw_frame"]
            if not isinstance(raw_frame, int) or isinstance(raw_frame, bool) or raw_frame < 0:
                self.reject(path, f"line {number} has invalid raw_frame")
                continue
            if raw_frame >= frame_count:
                self.reject(path, f"line {number} raw_frame {raw_frame} is outside [0, {frame_count})")
                continue
            if previous is not None and raw_frame <= previous:
                self.reject(path, f"line {number} raw_frame must be strictly increasing")
            previous = raw_frame
            if raw_frame == 0 or raw_frame >= len(counters) or counters[raw_frame] != counters[raw_frame - 1]:
                self.reject(path, f"line {number} raw_frame {raw_frame} ran a main loop; "
                                  "only a VBlank-only row can lose its V-INT")

    def parse_timing_event(self, path: Path, number: int, line: str, disc_run: bool = False,
                           allow_module_hold: bool = False) -> tuple[int, str | None, str, int, str, int | None] | None:
        try:
            event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
        except (json.JSONDecodeError, ValueError) as error:
            self.reject(path, f"line {number} malformed JSON: {error}")
            return None
        if not isinstance(event, dict):
            self.reject(path, f"line {number} must be a JSON object")
            return None
        if event.get("event") == LEVEL_MODULE_HOLD:
            row = event.get("raw_frame")
            pc = event.get("vint_return_pc")
            if (not allow_module_hold or set(event) != LEVEL_MODULE_HOLD_FIELDS
                    or type(row) is not int or row < 2
                    or type(pc) is not int or pc not in {0x18B3E, 0x1AB04, 0x1AB0C, 0x4EA5E, 0x5502C}):
                self.reject(path, f"line {number} has invalid LevelLoop module-hold evidence")
                return None
            return row, None, LEVEL_MODULE_HOLD, 0, "", None
        if event.get("event") == STAGE_LOAD_COUNT:
            if not disc_run:
                self.reject(path, f"line {number} stage-load count requires a Sonic CD run root")
                return None
            if set(event) != STAGE_LOAD_COUNT_FIELDS:
                unknown = sorted(set(event).symmetric_difference(STAGE_LOAD_COUNT_FIELDS))[0]
                self.reject(path, f"line {number} has unknown or missing field {unknown}")
                return None
            for key in ("raw_frame", "ordinal", "routine_zero_count"):
                if type(event[key]) is not int or not 0 <= event[key] <= (1 << 31) - 1:
                    self.reject(path, f"line {number} has invalid {key}")
                    return None
            fingerprint = event["load_fingerprint"]
            if not isinstance(fingerprint, str) or not FINGERPRINT.fullmatch(fingerprint):
                self.reject(path, f"line {number} has invalid load_fingerprint")
                return None
            return event["raw_frame"], None, STAGE_LOAD_COUNT, event["ordinal"], fingerprint, event["routine_zero_count"]
        if set(event) != TIMING_FIELDS:
            unknown = sorted(set(event).symmetric_difference(TIMING_FIELDS))[0]
            self.reject(path, f"line {number} has unknown or missing field {unknown}")
            return None
        if event["event"] != "hardware_work_completed":
            self.reject(path, f"line {number} has invalid event")
        raw_frame = event["raw_frame"]
        if not isinstance(raw_frame, int) or isinstance(raw_frame, bool) or raw_frame < 0:
            self.reject(path, f"line {number} has invalid raw_frame")
            return None
        boundary = event["boundary"]
        if (not isinstance(boundary, str) or boundary not in BOUNDARY_ORDER
                or not disc_run and boundary in DISC_BOUNDARIES):
            self.reject(path, f"line {number} has invalid boundary")
            return None
        kind = event["kind"]
        if not isinstance(kind, str) or kind not in KIND_ORDER or not disc_run and kind == "disc_work":
            self.reject(path, f"line {number} has invalid kind")
            return None
        stage_kind = kind == "disc_work"
        if disc_run != stage_kind or stage_kind != (boundary in DISC_BOUNDARIES):
            self.reject(path, f"line {number} requires a matching CD run-root disc_program_entry kind and boundary")
            return None
        ordinal = event["ordinal"]
        if not isinstance(ordinal, int) or isinstance(ordinal, bool) or ordinal < 0:
            self.reject(path, f"line {number} has invalid ordinal")
            return None
        if not isinstance(event["submission_fingerprint"], str) or not FINGERPRINT.fullmatch(event["submission_fingerprint"]):
            self.reject(path, f"line {number} has invalid submission_fingerprint")
        if kind in {"kos_decompression_queue", "nemesis_plc_queue"} and boundary != "pre_main_loop":
            self.reject(path, f"line {number} direct completion kind requires pre_main_loop boundary")
        return raw_frame, boundary, kind, ordinal, event["submission_fingerprint"], None

    def validate_interstitial_timing(self, path: Path) -> None:
        content = self.read_text(path)
        if content is None or not content:
            return
        if not content.endswith("\n") or "\r" in content:
            self.reject(path, "hardware_timing_interstitial.jsonl must use LF-terminated UTF-8 lines")
            return
        last_boundary_index: int | None = None
        names_by_index: dict[int, str | None] = {}
        last_ordinal_by_kind: dict[str, int] = {}
        identities: set[tuple[str, int]] = set()
        spans: dict[tuple[int, str], int] = {}
        for number, line in enumerate(content.splitlines(), start=1):
            if not line or line != line.strip():
                self.reject(path, f"line {number} must be one compact JSON event")
                continue
            record = self.parse_interstitial_timing_event(path, number, line)
            if record is None:
                continue
            boundary_index, segment_name, kind, ordinal = record
            if last_boundary_index is not None and boundary_index < last_boundary_index:
                self.reject(
                    path,
                    f"line {number} after_segment_index moved backward: "
                    f"{last_boundary_index} -> {boundary_index}",
                )
            last_boundary_index = boundary_index
            if boundary_index in names_by_index and names_by_index[boundary_index] != segment_name:
                self.reject(
                    path,
                    f"line {number} renames after_segment_index {boundary_index}: "
                    f"{names_by_index[boundary_index]} -> {segment_name}",
                )
            else:
                names_by_index[boundary_index] = segment_name
            identity = (kind, ordinal)
            if identity in identities:
                self.reject(path, f"line {number} repeats identity {kind}#{ordinal}")
            identities.add(identity)
            previous_ordinal = last_ordinal_by_kind.get(kind)
            if previous_ordinal is not None and ordinal <= previous_ordinal:
                self.reject(
                    path,
                    f"line {number} ordinal must increase per kind {kind}: "
                    f"{previous_ordinal} -> {ordinal}",
                )
            last_ordinal_by_kind[kind] = ordinal
            span_key = (boundary_index, kind)
            if span_key in spans and ordinal != spans[span_key] + 1:
                self.reject(
                    path,
                    f"line {number} leaves a hole in the {kind} span after segment "
                    f"{boundary_index}: expected ordinal {spans[span_key] + 1}, found {ordinal}",
                )
            else:
                spans[span_key] = ordinal

    def parse_interstitial_timing_event(
        self, path: Path, number: int, line: str
    ) -> tuple[int, str | None, str, int] | None:
        try:
            event = json.loads(line, object_pairs_hook=reject_duplicate_keys)
        except (json.JSONDecodeError, ValueError) as error:
            self.reject(path, f"line {number} malformed JSON: {error}")
            return None
        if not isinstance(event, dict):
            self.reject(path, f"line {number} must be a JSON object")
            return None
        if set(event) != INTERSTITIAL_TIMING_FIELDS:
            unknown = sorted(set(event).symmetric_difference(INTERSTITIAL_TIMING_FIELDS))[0]
            self.reject(path, f"line {number} has unknown or missing field {unknown}")
            return None
        if event["event"] != "hardware_work_completed":
            self.reject(path, f"line {number} has invalid event")
        if event["origin"] != "interstitial":
            self.reject(path, f"line {number} has invalid origin")
        boundary_index = event["after_segment_index"]
        if (
            not isinstance(boundary_index, int)
            or isinstance(boundary_index, bool)
            or boundary_index < -1
        ):
            self.reject(path, f"line {number} has invalid after_segment_index")
            return None
        segment_name = event["after_segment"]
        if boundary_index == -1:
            if segment_name is not None:
                self.reject(path, f"line {number} must name no segment before the run opens")
                return None
        elif not isinstance(segment_name, str) or not segment_name:
            self.reject(path, f"line {number} has invalid after_segment")
            return None
        bk2_frame = event["bk2_frame"]
        if not isinstance(bk2_frame, int) or isinstance(bk2_frame, bool) or bk2_frame < 0:
            self.reject(path, f"line {number} has invalid bk2_frame")
            return None
        boundary = event["boundary"]
        if not isinstance(boundary, str) or boundary not in BOUNDARY_ORDER or boundary in DISC_BOUNDARIES:
            self.reject(path, f"line {number} has invalid boundary")
            return None
        kind = event["kind"]
        if not isinstance(kind, str) or kind not in KIND_ORDER or kind == "disc_work":
            self.reject(path, f"line {number} has invalid kind")
            return None
        ordinal = event["ordinal"]
        if not isinstance(ordinal, int) or isinstance(ordinal, bool) or ordinal < 0:
            self.reject(path, f"line {number} has invalid ordinal")
            return None
        fingerprint = event["submission_fingerprint"]
        if not isinstance(fingerprint, str) or not FINGERPRINT.fullmatch(fingerprint):
            self.reject(path, f"line {number} has invalid submission_fingerprint")
        if kind in {"kos_decompression_queue", "nemesis_plc_queue"} and boundary != "pre_main_loop":
            self.reject(path, f"line {number} direct completion kind requires pre_main_loop boundary")
        return boundary_index, segment_name, kind, ordinal

    def read_json(self, path: Path) -> Any | None:
        content = self.read_text(path)
        if content is None:
            return None
        try:
            return json.loads(content, object_pairs_hook=reject_duplicate_keys)
        except (json.JSONDecodeError, ValueError) as error:
            self.reject(path, f"malformed JSON: {error}")
            return None

    def read_text(self, path: Path) -> str | None:
        try:
            if path.name.endswith(".gz"):
                content = path.read_bytes()
                if len(content) < 10 or content[:3] != b"\x1f\x8b\x08":
                    self.reject(path, "malformed gzip payload")
                    return None
                if content[3] != 0 or content[4:8] != b"\x00\x00\x00\x00":
                    self.reject(path, "gzip header is not deterministic")
                    return None
                try:
                    return gzip.decompress(content).decode("utf-8")
                except (OSError, EOFError):
                    self.reject(path, "malformed gzip payload")
                    return None
            # Path.read_text() only gained the newline= parameter in Python
            # 3.13; open() with newline="" has offered the same disabled
            # universal-newline behavior since long before that and works on
            # the 3.12 interpreter this project also targets.
            with path.open("r", encoding="utf-8", newline="") as handle:
                return handle.read()
        except UnicodeDecodeError as error:
            self.reject(path, f"cannot read UTF-8 payload: {error}")
            return None
        except OSError as error:
            self.reject(path, f"cannot read payload: {error}")
            return None


def reject_duplicate_keys(pairs: Iterable[tuple[str, Any]]) -> dict[str, Any]:
    result: dict[str, Any] = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON field {key}")
        result[key] = value
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="trace fixture root to validate without modifying")
    parser.add_argument(
        "--require-frame-keyed-auxiliary",
        action="store_true",
        help="reject aux JSONL that the OpenGGF frame-keyed event parser cannot consume",
    )
    args = parser.parse_args(argv)
    errors = Validation(
        args.root,
        require_frame_keyed_auxiliary=args.require_frame_keyed_auxiliary,
    ).run()
    if errors:
        print("trace v5 validation failed:", file=sys.stderr)
        print(*errors, sep="\n", file=sys.stderr)
        return 1
    print(f"trace v5 validation passed: {args.root}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
