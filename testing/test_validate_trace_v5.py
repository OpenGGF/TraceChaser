"""Executable contract tests for the read-only v5 trace fleet validator."""

from __future__ import annotations

import gzip
import hashlib
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from traces.trace_fixture_inventory import (
    InventoryVerificationError,
    build_inventory,
    verify_inventory,
    write_inventory,
)


REPOSITORY_ROOT = Path(__file__).resolve().parents[1]
VALIDATOR = REPOSITORY_ROOT / "traces" / "validate_trace_v5.py"
FINGERPRINT = "sha256:" + "a" * 64


class ValidateTraceV5Tests(unittest.TestCase):
    """Each test names the v5 contract regression it prevents."""

    def setUp(self) -> None:
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)

    def tearDown(self) -> None:
        self.temporary_directory.cleanup()

    def test_accepts_native_v5_plain_and_gzipped_payloads_without_rewriting_them(self) -> None:
        fixture = self.write_fixture("s3k", "complete_run", compressed=True)
        original = {path: path.read_bytes() for path in fixture.rglob("*") if path.is_file()}

        result = self.validate()

        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(original, {path: path.read_bytes() for path in fixture.rglob("*") if path.is_file()})

    def test_rejects_empty_and_arbitrary_directories_as_non_fleets(self) -> None:
        for label, populate in (
            ("empty", lambda: None),
            ("arbitrary", lambda: (self.root / "notes.txt").write_text("not a trace\n")),
        ):
            with self.subTest(label=label):
                populate()

                result = self.validate()

                self.assertNotEqual(0, result.returncode)
                self.assertIn("trace fleet must contain at least one metadata document", result.stderr)
                for path in self.root.iterdir():
                    path.unlink()

    def test_reports_exact_paths_for_envelope_legacy_width_timing_manifest_and_sidecar_errors(self) -> None:
        fixture = self.write_fixture("s1", "complete_run")
        metadata = json.loads((fixture / "metadata.json").read_text())
        metadata.update({
            "trace_schema": 4,
            "csv_version": 7,
            "recorder": "lua-bizhawk-diagnostic",
            "recorder_version": "9.2-s2",
        })
        (fixture / "metadata.json").write_text(json.dumps(metadata))
        (fixture / "physics.csv").write_text("a,b\n1,2\n")
        (fixture / "hardware_timing.jsonl").write_text("{\"event\":\"wrong\"}\n")
        (fixture / "physics_retro.csv").write_text("legacy\n")
        self.write_manifest({"run_schema": 2, "trace_schema": 4})

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        for path in (
            fixture / "metadata.json",
            fixture / "physics.csv",
            fixture / "hardware_timing.jsonl",
            fixture / "physics_retro.csv",
            self.root / "run_manifest.json",
        ):
            self.assertIn(str(path), result.stderr)
        self.assertIn("recorder must be native-bizhawk-headless", result.stderr)
        self.assertIn("recorder_version must be 3.0", result.stderr)

    def test_accepts_sonic_cd_stage_metadata_and_manifest_with_level_width(self) -> None:
        self.write_fixture("scd", "scd_stage")
        self.write_manifest({"game": "scd", "segments": [{"dir": "fixture"}],
                             "member_order": ["fixture"]})

        result = self.validate()

        self.assertNotIn("game must be one of", result.stderr)

    def test_sonic_cd_title_lag_uses_only_interior_physical_rows(self) -> None:
        title = self.write_fixture("scd", "scd_title", name="title")
        self.write_fixture("scd", "scd_stage", name="level")
        segments = [
            {"dir": "title", "kind": "title_screen", "trace_profile": "scd_title",
             "bk2_frame_offset": 10, "trace_frame_count": 3},
            {"dir": "level", "kind": "level", "trace_profile": "scd_stage",
             "bk2_frame_offset": 20, "trace_frame_count": 1,
             "zone_id": 0, "act": 1, "stage_file": "R11A"},
        ]
        self.write_manifest({"game": "scd", "segments": segments, "source_bk2": "title.bk2",
                             "transitions": [{"from_segment": 0, "to_segment": 1, "entry_kind": "new_game",
                                              "mode_change_bk2_frame": 13}]})
        metadata = json.loads((title / "metadata.json").read_text())
        metadata.update(bk2_frame_offset=10, trace_frame_count=3, source_bk2="title.bk2")
        (title / "metadata.json").write_text(json.dumps(metadata))
        (title / "physics.csv").write_text("frame,vint_counter,vint_routine\n0,1,0\n1,1,-1\n2,2,4\n")
        timing_events = [
            {"event": "hardware_work_completed", "raw_frame": 20, "kind": "disc_work",
             "ordinal": 0, "boundary": "disc_program_entry", "submission_fingerprint": FINGERPRINT},
            {"event": "stage_load_interrupt_count", "raw_frame": 20, "ordinal": 0,
             "load_fingerprint": FINGERPRINT, "routine_zero_count": 0},
        ]
        (self.root / "hardware_timing.jsonl").write_text(
            "".join(json.dumps(event) + "\n" for event in timing_events))
        timing = title / "title_lag_timing.jsonl"
        for row in (1, 0, 2):
            with self.subTest(row=row):
                timing.write_text(json.dumps({"event": "title_lag", "raw_frame": row,
                                               "handler": "vint_lag"}) + "\n")
                result = self.validate()
                if row == 1:
                    self.assertEqual(0, result.returncode, result.stderr)
                else:
                    self.assertNotEqual(0, result.returncode)
                    self.assertIn("line 1 is outside the title lag phase", result.stderr)

    def test_rejects_title_lag_in_a_cartridge_run(self) -> None:
        title = self.write_fixture("scd", "scd_title", name="title")
        self.write_manifest({"game": "s1", "source_bk2": "title.bk2", "segments": [
            {"dir": "title", "kind": "title_screen", "bk2_frame_offset": 10, "trace_frame_count": 1}]})
        metadata = json.loads((title / "metadata.json").read_text())
        metadata.update(bk2_frame_offset=10, source_bk2="title.bk2")
        (title / "metadata.json").write_text(json.dumps(metadata))
        (title / "physics.csv").write_text("frame,vint_counter,vint_routine\n0,1,0\n")
        (title / "title_lag_timing.jsonl").write_text("")
        result = self.validate()
        self.assertNotEqual(0, result.returncode)
        self.assertIn("scd_title must match its Sonic CD run member", result.stderr)

    def test_rejects_an_unknown_game_in_metadata_and_manifest(self) -> None:
        fixture = self.write_fixture("s4", "complete_run")
        self.write_manifest({"game": "s4"})

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        expected = "game must be one of s1, s2, s3k, scd"
        self.assertIn(f"{fixture / 'metadata.json'}: {expected}", result.stderr)
        self.assertIn(f"{self.root / 'run_manifest.json'}: {expected}", result.stderr)

    def test_rejects_sonic_cd_stage_rows_that_are_not_level_width(self) -> None:
        fixture = self.write_fixture("scd", "scd_stage")
        (fixture / "physics.csv").write_text("a,b\n1,2\n")

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(f"{fixture / 'physics.csv'}: row 1 has 2 columns; expected 42", result.stderr)

    def write_scd_vint_rows(self, fixture: Path) -> None:
        """R52A rows 1475-1479 (native): levelFrames $5AB held for three VBlank-only rows,
        then $5AC; the V-INT counter makes two increments over the last three VBlanks."""
        header = ["frame", "input", "camera_x", "camera_y", "rings", "gameplay_frame_counter",
                  "vblank_counter"] + [f"c{n}" for n in range(35)]
        rows = [header]
        for row, (frames, vint) in enumerate([("05AB", "05F3"), ("05AB", "05F4"), ("05AB", "05F4"),
                                              ("05AB", "05F4"), ("05AC", "05F6")]):
            rows.append([f"{row:04X}", "0000", "0", "0", "0", frames, vint] + ["0"] * 35)
        (fixture / "physics.csv").write_text("".join(",".join(r) + "\n" for r in rows))
        metadata = json.loads((fixture / "metadata.json").read_text())
        metadata["trace_frame_count"] = 5
        (fixture / "metadata.json").write_text(json.dumps(metadata))

    def test_accepts_sonic_cd_vint_service_events_on_vblank_only_rows_and_an_empty_stream(self) -> None:
        observed = self.write_fixture("scd", "scd_stage", name="observed")
        self.write_scd_vint_rows(observed)
        (observed / "vint_service_timing.jsonl").write_text('{"event":"vint_not_serviced","raw_frame":3}\n')
        empty = self.write_fixture("scd", "scd_stage", name="empty")
        self.write_scd_vint_rows(empty)
        (empty / "vint_service_timing.jsonl").write_text("")

        result = self.validate()

        self.assertEqual(0, result.returncode, result.stderr)

    def test_rejects_a_vint_service_event_derived_from_the_counter_shortfall(self) -> None:
        # The first row whose vblank_counter falls short of one per row is row 4, which ran a
        # main loop (levelFrames advanced): a counter-derived event lands there and is rejected.
        fixture = self.write_fixture("scd", "scd_stage")
        self.write_scd_vint_rows(fixture)
        (fixture / "vint_service_timing.jsonl").write_text('{"event":"vint_not_serviced","raw_frame":4}\n')

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("line 1 raw_frame 4 ran a main loop; only a VBlank-only row can lose its V-INT",
                      result.stderr)

    def test_rejects_malformed_vint_service_streams_and_undeclaring_games(self) -> None:
        cases = {
            "row0": ('{"event":"vint_not_serviced","raw_frame":0}\n', "raw_frame 0 ran a main loop"),
            "outside": ('{"event":"vint_not_serviced","raw_frame":5}\n', "raw_frame 5 is outside [0, 5)"),
            "duplicate": ('{"event":"vint_not_serviced","raw_frame":3}\n'
                          '{"event":"vint_not_serviced","raw_frame":3}\n', "raw_frame must be strictly increasing"),
            "field": ('{"event":"vint_not_serviced","raw_frame":3,"counter":2}\n',
                      "must have exactly the fields event and raw_frame"),
            "event": ('{"event":"vint_serviced","raw_frame":3}\n', "line 1 has invalid event"),
            "crlf": ('{"event":"vint_not_serviced","raw_frame":3}\r\n', "must use LF-terminated UTF-8 lines"),
        }
        for name, (content, message) in cases.items():
            fixture = self.write_fixture("scd", "scd_stage", name=name)
            self.write_scd_vint_rows(fixture)
            (fixture / "vint_service_timing.jsonl").write_text(content, newline="")
        s3k = self.write_fixture("s3k", "complete_run", name="s3k")
        (s3k / "vint_service_timing.jsonl").write_text("")

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        for name, (_, message) in cases.items():
            with self.subTest(case=name):
                self.assertIn(f"{self.root / name / 'vint_service_timing.jsonl'}: ", result.stderr)
                self.assertIn(message, result.stderr)
        self.assertIn(f"{s3k / 'vint_service_timing.jsonl'}: vint_service_timing.jsonl is declared only for "
                      "scd stage traces", result.stderr)

    def test_rejects_special_stage_rows_that_do_not_match_the_game_owned_width(self) -> None:
        fixture = self.write_fixture("s2", "s2_special_stage")
        (fixture / "physics.csv").write_text("a,b\n1,2\n")

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(f"{fixture / 'physics.csv'}: row 1 has 2 columns; expected 48", result.stderr)

    def test_rejects_timing_that_omits_the_current_direct_queue_grammar(self) -> None:
        fixture = self.write_fixture("s3k", "complete_run")
        (fixture / "hardware_timing.jsonl").write_text(
            json.dumps({
                "event": "hardware_work_completed",
                "raw_frame": 0,
                "boundary": "post_objects",
                "kind": "kos_decompression_queue",
                "ordinal": 0,
                "submission_fingerprint": FINGERPRINT,
            }) + "\n")

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(f"{fixture / 'hardware_timing.jsonl'}: line 1", result.stderr)
        self.assertIn("pre_main_loop", result.stderr)

    def test_accepts_current_s1_nemesis_timing_only_at_pre_main_loop(self) -> None:
        for boundary, expected_returncode in (("pre_main_loop", 0), ("post_objects", 1)):
            with self.subTest(boundary=boundary):
                fixture = self.write_fixture("s1", "complete_run", name=boundary)
                (fixture / "hardware_timing.jsonl").write_text(
                    json.dumps({
                        "event": "hardware_work_completed",
                        "raw_frame": 0,
                        "boundary": boundary,
                        "kind": "nemesis_plc_queue",
                        "ordinal": 0,
                        "submission_fingerprint": FINGERPRINT,
                    }) + "\n")

                result = self.validate(fixture)

                self.assertEqual(expected_returncode, result.returncode, result.stderr)
                if boundary != "pre_main_loop":
                    self.assertIn("pre_main_loop", result.stderr)

    def test_requires_a_non_boolean_non_negative_trace_frame_count_before_loading_timing(self) -> None:
        for invalid_count in (None, True, -1, 1.5):
            with self.subTest(invalid_count=invalid_count):
                fixture = self.write_fixture("s3k", "complete_run", name=f"invalid-count-{invalid_count}")
                metadata_path = fixture / "metadata.json"
                metadata = json.loads(metadata_path.read_text())
                if invalid_count is None:
                    del metadata["trace_frame_count"]
                else:
                    metadata["trace_frame_count"] = invalid_count
                metadata_path.write_text(json.dumps(metadata))
                self.write_timing(fixture, raw_frame=0)

                result = self.validate(fixture)

                self.assertNotEqual(0, result.returncode)
                self.assertIn(f"{metadata_path}: trace_frame_count must be a non-negative integer", result.stderr)

    def test_rejects_timing_frame_outside_the_required_trace_frame_count(self) -> None:
        fixture = self.write_fixture("s3k", "complete_run")
        self.write_timing(fixture, raw_frame=2)

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(
            f"{fixture / 'hardware_timing.jsonl'}: line 1 raw_frame 2 is outside [0, 2)",
            result.stderr,
        )

    def test_rejects_special_stage_profiles_owned_by_another_game(self) -> None:
        for game, profile in (
            ("s2", "s1_special_stage"),
            ("s3k", "s2_special_stage"),
            ("s1", "s3k_special_stage"),
        ):
            with self.subTest(game=game, profile=profile):
                fixture = self.write_fixture(game, profile, name=f"{game}-{profile}")
                (fixture / "physics.csv").write_text(
                    ",".join(["column"] * 42) + "\n" + ",".join(["0"] * 42) + "\n")

                result = self.validate(fixture)

                self.assertNotEqual(0, result.returncode)
                self.assertIn(
                    f"{fixture / 'metadata.json'}: trace_profile {profile} is owned by another game",
                    result.stderr,
                )

    def test_requires_current_manifest_gap_array_and_native_provenance(self) -> None:
        self.write_manifest({"dynamic_art_gap_transitions": {}})

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("run_manifest.json: dynamic_art_gap_transitions must be an array", result.stderr)

    def test_requires_current_run_manifest_arrays(self) -> None:
        self.write_manifest({"segments": {}})

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("run_manifest.json: segments must be an array", result.stderr)

    def test_rejects_aux_jsonl_that_java_cannot_parse_as_frame_keyed_events(self) -> None:
        fixture = self.write_fixture("s2", "complete_run")
        (fixture / "aux_state.jsonl").write_text(
            '{"frame":0,"event":"state_snapshot","tag":"accepted"}\n'
            '{"event":"state_snapshot","tag":"missing-frame"}\n'
        )

        result = self.validate(require_frame_keyed_auxiliary=True)

        self.assertNotEqual(0, result.returncode)
        self.assertIn(
            f"{fixture / 'aux_state.jsonl'}: line 2 has invalid or missing frame",
            result.stderr,
        )

    def test_rejects_malformed_and_nondeterministic_gzip_with_stable_diagnostics(self) -> None:
        for label, content, diagnostic in (
            ("malformed", b"not a gzip stream\n", "malformed gzip payload"),
            ("nondeterministic", gzip.compress(b"frame,x\n0,0\n", mtime=1),
             "gzip header is not deterministic"),
        ):
            with self.subTest(label=label):
                fixture = self.write_fixture("s2", "complete_run", name=label)
                (fixture / "physics.csv").unlink()
                (fixture / "physics.csv.gz").write_bytes(content)

                result = self.validate(fixture)

                self.assertNotEqual(0, result.returncode)
                self.assertIn(
                    f"{fixture / 'physics.csv.gz'}: {diagnostic}", result.stderr)

    def test_rejects_empty_run_manifest_segments_before_member_validation(self) -> None:
        self.write_manifest({"segments": []})

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(
            "run_manifest.json: segments must contain at least one member",
            result.stderr,
        )

    def test_rejects_run_manifest_members_that_do_not_preserve_declared_order(self) -> None:
        self.write_fixture("s2", "complete_run", name="seg0")
        self.write_fixture("s2", "complete_run", name="seg1")
        self.write_manifest({
            "segments": [
                {"dir": "seg0", "kind": "level", "trace_profile": "complete_run",
                 "bk2_frame_offset": 20, "trace_frame_count": 1},
                {"dir": "seg1", "kind": "level", "trace_profile": "complete_run",
                 "bk2_frame_offset": 10, "trace_frame_count": 1},
            ],
            "transitions": [
                {"from_segment": 1, "to_segment": 2, "entry_kind": "level_advance",
                 "mode_change_bk2_frame": 9},
                {"from_segment": 0, "to_segment": 1, "entry_kind": "level_advance",
                 "mode_change_bk2_frame": 8},
            ],
        })

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn(
            "run_manifest.json: segment 1 bk2_frame_offset must be strictly increasing",
            result.stderr,
        )
        self.assertIn(
            "run_manifest.json: transition 1 from_segment must be strictly increasing",
            result.stderr,
        )

    def test_module_hold_requires_the_audited_return_and_held_gameplay_clock(self) -> None:
        fixture = self.write_fixture("s3k", "complete_run")
        metadata = fixture / "metadata.json"
        metadata.write_text(json.dumps({**json.loads(metadata.read_text()), "trace_frame_count": 3}))
        for pc, held, error in (
                (0x1AB04, 1, None),
                (0x1AB0C, 1, None),
                (0x1AB0E, 1, "invalid LevelLoop module-hold evidence"),
                (0x1AB0C, 2, "invalid LevelLoop module-hold clocks"),
                (0x18B3E, 1, None),
                (0x18B40, 1, "invalid LevelLoop module-hold evidence"),
                (0x4EA5E, 1, None),
                (0x4EA60, 1, "invalid LevelLoop module-hold evidence"),
                (0x4EA5E, 2, "invalid LevelLoop module-hold clocks")):
            with self.subTest(pc=hex(pc), held=held):
                (fixture / "physics.csv").write_text(
                    "frame,gameplay_frame_counter,vblank_counter,lag_counter" + ",column" * 38 + "\n"
                    + "".join(row + ",0" * 38 + "\n" for row in ("0,0,1,0", "1,1,2,0", f"2,{held},3,1")))
                (fixture / "hardware_timing.jsonl").write_text(json.dumps({
                    "event": "s3k_level_loop_module_hold", "raw_frame": 2, "vint_return_pc": pc,
                }) + "\n")

                result = self.validate()

                if error is None:
                    self.assertEqual(0, result.returncode, result.stderr)
                else:
                    self.assertNotEqual(0, result.returncode)
                    self.assertIn(error, result.stderr)

    def test_compressed_interstitial_checks_identity_and_rejects_ambiguous_payloads(self) -> None:
        self.write_fixture("s3k", "complete_run")
        self.write_manifest({"game": "s3k", "segments": [
            {"dir": "fixture", "kind": "level", "bk2_frame_offset": 20, "trace_frame_count": 2},
        ]})
        event = self.interstitial_event(after_segment_index=-1, after_segment=None, ordinal=0)
        path = self.root / "hardware_timing_interstitial.jsonl"
        row = json.dumps(event, separators=(",", ":")) + "\n"
        self.write_payload(path, row, compressed=True)
        success = self.validate()
        self.assertEqual(0, success.returncode, success.stderr)

        self.write_payload(path, row * 2, compressed=True)
        duplicate = self.validate()
        self.assertNotEqual(0, duplicate.returncode)
        self.assertIn("repeats identity kos_module_queue#0", duplicate.stderr)
        self.assertIn("ordinal must increase per kind", duplicate.stderr)

        self.write_payload(path, row, compressed=True)
        self.write_interstitial([event])
        ambiguous = self.validate()
        self.assertNotEqual(0, ambiguous.returncode)
        self.assertIn("both plain and gzipped hardware_timing_interstitial.jsonl", ambiguous.stderr)

    def write_special_visit(self, name: str, offset: int, count: int, index: int = 0) -> dict[str, object]:
        fixture = self.write_fixture("s3k", "s3k_special_stage", name=name)
        details = {"trace_profile": "s3k_special_stage", "bk2_frame_offset": offset,
                   "trace_frame_count": count, "special_stage_index": index}
        metadata = fixture / "metadata.json"
        metadata.write_text(json.dumps({**json.loads(metadata.read_text()), "run_id": "fixture-run",
                                        "source_bk2": "stages.bk2", "segment_index": index, **details}))
        (fixture / "physics.csv").write_text(
            "frame" + ",column" * 19 + "\n" + "".join(f"{i}" + ",0" * 19 + "\n" for i in range(count)))
        return {"dir": name, "kind": "special_stage", **details}

    def test_special_stage_initialization_requires_an_unambiguous_run_companion(self) -> None:
        visit = self.write_special_visit("fixture", 8, 2)
        fixture = self.root / "fixture"
        self.write_manifest({"game": "s3k", "source_bk2": "stages.bk2", "segments": [visit]})
        path = self.root / "special_stage_initialization_timing.jsonl"
        rows = self.special_start(1, 8)
        self.write_payload(path, rows, compressed=True)
        result = self.validate()
        self.assertEqual(0, result.returncode, result.stderr)
        self.write_payload(path, rows, compressed=False)
        self.assertIn("both plain and gzipped " + path.name, self.validate().stderr)
        path.rename(fixture / path.name)
        self.assertIn("requires an S3K run root", self.validate().stderr)

    def test_special_stage_initialization_checks_each_visit_and_physical_row(self) -> None:
        self.write_manifest({"game": "s3k", "source_bk2": "stages.bk2", "segments": [
            self.write_special_visit("fixture", 8, 5),
            self.write_special_visit("second", 20, 2, index=1),
        ]})
        path = self.root / "special_stage_initialization_timing.jsonl"
        first = self.special_start(1, 8, held=True)
        second = self.special_start(2, 20)
        valid = first + second
        path.write_text(valid)
        result = self.validate()
        self.assertEqual(0, result.returncode, result.stderr)
        for label, bad in (
            ("missing visit", first), ("extra visit", valid + second), ("unfinished", first.rsplit("\n", 2)[0] + "\n"),
            ("visit ordinal", first + self.special_start(3, 20)),
            ("outside visit", first + self.special_start(2, 19)),
            ("phase", valid.replace("special_stage_setup", "display_clear", 1)),
            ("tail first", valid.replace('"phase_ordinal":1', '"phase_ordinal":2', 1)),
            ("setup gap", valid.replace('"raw_frame":9', '"raw_frame":10', 1)),
            ("early tail", valid.replace('"raw_frame":10', '"raw_frame":9', 1)),
            ("late tail", valid.replace('"raw_frame":10', '"raw_frame":11')),
            ("split tail", valid.replace('"raw_frame":10,"sequence":1', '"raw_frame":11,"sequence":0')),
            ("duplicate service", valid.replace('"sequence":1', '"sequence":0')),
            ("boolean", valid.replace('"sequence":1', '"sequence":true')),
            ("masked service", valid.replace('"hold"', '"vint_0"', 1)),
            ("changed identity", valid.replace(FINGERPRINT, "sha256:" + "b" * 64, 1)),
            ("extra field", valid.replace('"event":', '"rng_seed":2,"event":', 1)),
            ("duplicate key", valid.replace('"event":', '"event":"load_phase_timing","event":', 1)),
            ("missing LF", valid.rstrip()), ("invalid JSON", "not JSON\n"),
        ):
            with self.subTest(label=label):
                self.assertNotEqual(valid, bad)
                path.write_text(bad)
                result = self.validate()
                self.assertNotEqual(0, result.returncode)
                self.assertIn(str(path), result.stderr)
                self.assertNotIn("Traceback", result.stderr)

    def test_special_stage_timing_requires_a_named_movie_even_if_both_documents_agree(self) -> None:
        visit = self.write_special_visit("fixture", 8, 2)
        metadata = self.root / "fixture" / "metadata.json"
        member = json.loads(metadata.read_text())
        del member["source_bk2"]
        (self.root / "special_stage_initialization_timing.jsonl").write_text(self.special_start(1, 8))
        for movie in ({}, {"source_bk2": None}, {"source_bk2": ""}, {"source_bk2": "  "}, {"source_bk2": 1}):
            with self.subTest(movie=movie):
                self.write_manifest({"game": "s3k", "segments": [visit], **movie})
                metadata.write_text(json.dumps({**member, **movie}))
                result = self.validate()
                self.assertNotEqual(0, result.returncode)
                self.assertIn("source_bk2", result.stderr)

    def test_special_stage_visits_need_matching_installed_recordings(self) -> None:
        visit = self.write_special_visit("fixture", 8, 3)
        self.write_fixture("s3k", "complete_run", name="level")
        path = self.root / "special_stage_initialization_timing.jsonl"
        path.write_text(self.special_start(1, 8))
        for change in ({"dir": "missing"}, {"dir": "level"}, {"dir": "../fixture"},
                       {"trace_profile": "complete_run"}, {"bk2_frame_offset": 7},
                       {"trace_frame_count": 5}, {"special_stage_index": 1}, {"special_stage_index": False}):
            with self.subTest(change=change):
                self.write_manifest({"game": "s3k", "source_bk2": "stages.bk2", "segments": [{**visit, **change}]})
                self.assertIn("installed special-stage", self.validate().stderr)
        self.write_manifest({"game": "s3k", "source_bk2": "stages.bk2", "segments": [visit]})
        metadata = self.root / "fixture" / "metadata.json"
        original = json.loads(metadata.read_text())
        for field, value in (("source_bk2", "other.bk2"), ("segment_index", None),
                             ("segment_index", False), ("special_stage_index", False)):
            with self.subTest(field=field, value=value):
                metadata.write_text(json.dumps({**original, field: value}))
                self.assertIn("installed special-stage", self.validate().stderr)
        metadata.write_text(json.dumps(original))
        physics = self.root / "fixture" / "physics.csv"
        lines = physics.read_text().splitlines(keepends=True)
        for bad in (lines[:-1], lines + lines[1:2], lines[:2] + lines[1:3],
                    [lines[0].replace("frame", "wrong"), *lines[1:]]):
            with self.subTest(physical_rows=bad):
                physics.write_text("".join(bad))
                self.assertIn("installed special-stage", self.validate().stderr)

    @staticmethod
    def special_start(visit: int, row: int, *, held: bool = False) -> str:
        def event(frame: int, phase: int, operation: str, sequence: int = 0) -> str:
            return json.dumps({
                "event": "load_phase_timing", "raw_frame": frame, "sequence": sequence,
                "load_ordinal": visit, "phase_ordinal": phase,
                "phase": "special_stage_setup" if phase == 1 else "special_stage_entry_tail",
                "submission_fingerprint": FINGERPRINT, "operation": operation,
            }, separators=(",", ":")) + "\n"

        if held:
            return (event(row, 1, "hold") + event(row + 1, 1, "resume")
                    + event(row + 2, 2, "vint_0") + event(row + 2, 2, "resume", 1))
        return event(row, 1, "resume") + event(row + 1, 2, "resume")

    def test_rejects_per_segment_fields_in_interstitial_timing(self) -> None:
        self.write_fixture("s3k", "complete_run")
        self.write_manifest({})
        event = self.interstitial_event(after_segment_index=-1, after_segment=None, ordinal=0)
        event["raw_frame"] = event.pop("bk2_frame")
        self.write_interstitial([event])

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("hardware_timing_interstitial.jsonl: line 1", result.stderr)
        self.assertIn("unknown or missing field", result.stderr)

    def test_rejects_interstitial_boundary_order_and_renaming(self) -> None:
        self.write_fixture("s3k", "complete_run")
        self.write_manifest({})
        self.write_interstitial([
            self.interstitial_event(after_segment_index=1, after_segment="second", ordinal=0),
            self.interstitial_event(after_segment_index=0, after_segment="first", ordinal=1),
            self.interstitial_event(after_segment_index=1, after_segment="renamed", ordinal=2),
        ])

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("after_segment_index moved backward", result.stderr)
        self.assertIn("renames after_segment_index 1", result.stderr)

    def test_rejects_interstitial_duplicate_decreasing_and_hole_ordinals(self) -> None:
        self.write_fixture("s3k", "complete_run")
        self.write_manifest({})
        duplicate = self.interstitial_event(after_segment_index=0, after_segment="first", ordinal=2)
        self.write_interstitial([
            self.interstitial_event(after_segment_index=0, after_segment="first", ordinal=0),
            self.interstitial_event(after_segment_index=0, after_segment="first", ordinal=2),
            duplicate,
        ])

        result = self.validate()

        self.assertNotEqual(0, result.returncode)
        self.assertIn("leaves a hole", result.stderr)
        self.assertIn("repeats identity kos_module_queue#2", result.stderr)
        self.assertIn("ordinal must increase per kind", result.stderr)

    def write_fixture(
            self, game: str, profile: str, compressed: bool = False, name: str = "fixture") -> Path:
        fixture = self.root / name
        fixture.mkdir()
        metadata = {
            "game": game,
            "trace_profile": profile,
            "trace_frame_count": 2,
            "recorder": "native-bizhawk-headless",
            "recorder_version": "3.0",
            "trace_schema": 5,
        }
        self.write_payload(fixture / "metadata.json", json.dumps(metadata), compressed)
        width = {"s1_special_stage": 14, "s2_special_stage": 48,
                 "s3k_special_stage": 20}.get(profile, 42)
        row = ",".join(["column"] * width) + "\n" + ",".join(["0"] * width) + "\n"
        self.write_payload(fixture / "physics.csv", row, compressed)
        return fixture

    def write_manifest(self, updates: dict[str, object]) -> None:
        manifest = {
            "game": "s1",
            "run_id": "fixture-run",
            "recorder": "native-bizhawk-headless",
            "recorder_version": "3.0",
            "trace_schema": 5,
            "segments": [],
            "transitions": [],
            "dynamic_art_gap_transitions": [],
        }
        manifest.update(updates)
        (self.root / "run_manifest.json").write_text(json.dumps(manifest))

    def write_interstitial(self, events: list[dict[str, object]]) -> None:
        (self.root / "hardware_timing_interstitial.jsonl").write_text(
            "".join(json.dumps(event, separators=(",", ":")) + "\n" for event in events)
        )

    @staticmethod
    def interstitial_event(
            *, after_segment_index: int, after_segment: str | None, ordinal: int) -> dict[str, object]:
        return {
            "event": "hardware_work_completed",
            "origin": "interstitial",
            "after_segment": after_segment,
            "after_segment_index": after_segment_index,
            "bk2_frame": 10,
            "boundary": "vint_service",
            "kind": "kos_module_queue",
            "ordinal": ordinal,
            "submission_fingerprint": FINGERPRINT,
        }

    @staticmethod
    def write_timing(fixture: Path, raw_frame: int) -> None:
        (fixture / "hardware_timing.jsonl").write_text(
            json.dumps({
                "event": "hardware_work_completed",
                "raw_frame": raw_frame,
                "boundary": "vint_service",
                "kind": "kos_module_queue",
                "ordinal": 0,
                "submission_fingerprint": FINGERPRINT,
            }) + "\n")

    @staticmethod
    def write_payload(path: Path, content: str, compressed: bool) -> None:
        if compressed:
            payload = io.BytesIO()
            with gzip.GzipFile(
                    fileobj=payload, mode="wb", filename="", mtime=0) as output:
                output.write(content.encode("utf-8"))
            path.with_suffix(path.suffix + ".gz").write_bytes(payload.getvalue())
        else:
            path.write_text(content)

    def validate(
            self, root: Path | None = None, *,
            require_frame_keyed_auxiliary: bool = False) -> subprocess.CompletedProcess[str]:
        command = [sys.executable, str(VALIDATOR), str(root or self.root)]
        if require_frame_keyed_auxiliary:
            command.append("--require-frame-keyed-auxiliary")
        return subprocess.run(
            command,
            text=True,
            capture_output=True,
            check=False,
        )


class TraceFixtureInventoryTests(unittest.TestCase):
    """Regression coverage for the immutable installed-fixture inventory."""

    def setUp(self) -> None:
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name) / "traces"
        self.root.mkdir()

    def tearDown(self) -> None:
        self.temporary_directory.cleanup()

    def test_records_sorted_paths_file_kinds_and_stored_and_logical_gzip_hashes(self) -> None:
        (self.root / "s1").mkdir()
        (self.root / "s1" / "metadata.json").write_text("{\"trace_schema\":5}\n")
        with gzip.GzipFile(self.root / "s1" / "physics.csv.gz", "wb", mtime=0) as output:
            output.write(b"x,y\\n1,2\\n")

        inventory = build_inventory(self.root)

        self.assertEqual("openggf-trace-fixture-inventory-v1", inventory["format"])
        self.assertEqual("s1/metadata.json", inventory["files"][0]["path"])
        self.assertEqual("metadata", inventory["files"][0]["kind"])
        self.assertNotIn("logical_sha256", inventory["files"][0])
        compressed = inventory["files"][1]
        self.assertEqual("s1/physics.csv.gz", compressed["path"])
        self.assertEqual("physics", compressed["kind"])
        self.assertEqual((self.root / "s1/physics.csv.gz").stat().st_size, compressed["stored_size"])
        self.assertEqual(10, compressed["logical_size"])
        self.assertEqual(
            hashlib.sha256(b"x,y\\n1,2\\n").hexdigest(), compressed["logical_sha256"]
        )
        self.assertEqual(build_inventory(self.root), inventory)

    def test_verifier_reports_added_removed_and_changed_paths(self) -> None:
        (self.root / "metadata.json").write_text("baseline\\n")
        (self.root / "physics.csv").write_text("baseline\\n")
        expected = build_inventory(self.root)
        (self.root / "metadata.json").write_text("changed\\n")
        (self.root / "physics.csv").unlink()
        (self.root / "aux_state.jsonl").write_text("added\\n")

        with self.assertRaises(InventoryVerificationError) as raised:
            verify_inventory(self.root, expected)

        self.assertEqual(
            [
                "added aux_state.jsonl",
                "changed metadata.json stored_sha256",
                "changed metadata.json stored_size",
                "removed physics.csv",
            ],
            raised.exception.differences,
        )

    def test_verifier_reports_a_changed_logical_hash_for_a_gzip_payload(self) -> None:
        payload = self.root / "physics.csv.gz"
        with gzip.GzipFile(payload, "wb", mtime=0) as output:
            output.write(b"before\n")
        expected = build_inventory(self.root)
        with gzip.GzipFile(payload, "wb", mtime=0) as output:
            output.write(b"after\n")

        with self.assertRaises(InventoryVerificationError) as raised:
            verify_inventory(self.root, expected)

        self.assertIn("changed physics.csv.gz logical_sha256", raised.exception.differences)

    def test_verifier_rejects_an_inventory_with_a_tampered_aggregate_hash(self) -> None:
        (self.root / "metadata.json").write_text("baseline\\n")
        expected = build_inventory(self.root)
        expected["aggregate_sha256"] = "0" * 64

        with self.assertRaises(InventoryVerificationError) as raised:
            verify_inventory(self.root, expected)

        self.assertEqual(["inventory aggregate_sha256 does not match its files"], raised.exception.differences)

    def test_inventory_writer_refuses_to_create_an_artifact_inside_the_fixture_root(self) -> None:
        (self.root / "metadata.json").write_text("baseline\n")
        before = {path: path.read_bytes() for path in self.root.rglob("*") if path.is_file()}

        with self.assertRaises(ValueError):
            write_inventory(build_inventory(self.root), self.root, self.root / "inventory.json")

        self.assertEqual(before, {path: path.read_bytes() for path in self.root.rglob("*") if path.is_file()})

if __name__ == "__main__":
    unittest.main()
