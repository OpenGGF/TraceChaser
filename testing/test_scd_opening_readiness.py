"""Sonic CD opening-return grammar at the portable V5 validation boundary."""

import json
import tempfile
import unittest
from pathlib import Path

from traces.validate_trace_v5 import Validation


class OpeningReadinessTests(unittest.TestCase):
    def test_each_opening_service_is_required_at_its_qualified_boundary(self):
        segments = [
            {"dir": f"{index:03}-title", "kind": "title_screen", "trace_profile": "scd_title",
             "bk2_frame_offset": offset, "trace_frame_count": 4}
            for index, offset in enumerate((10, 30))
        ]
        manifest = {"game": "scd", "segments": segments, "transitions": [
            {"from_segment": 0, "to_segment": 1, "entry_kind": "opening_return", "mode_change_bk2_frame": 14}
        ]}
        events = [
            {"event": "hardware_work_completed", "raw_frame": row, "boundary": boundary,
             "kind": "disc_work", "ordinal": ordinal, "submission_fingerprint": "sha256:" + str(ordinal) * 64}
            for ordinal, (row, boundary) in enumerate(
                ((15, "disc_program_entry"), (20, "disc_data_ready"), (30, "disc_program_entry")))
        ]
        alternatives = {"first-before-gap": (0, "raw_frame", 13),
                        "stream-before-opening": (1, "raw_frame", 15),
                        "stream-wrong-boundary": (1, "boundary", "disc_program_entry"),
                        "return-after-first-armed": (2, "raw_frame", 31),
                        "return-wrong-boundary": (2, "boundary", "disc_data_ready")}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "hardware_timing.jsonl"

            def errors(rows):
                path.write_text("".join(json.dumps(event) + "\n" for event in rows), encoding="utf-8")
                validator = Validation(path.parent)
                validator.validate_run_disc_work(path, manifest)
                return validator.errors

            self.assertEqual([], errors(events))
            for name, (index, field, value) in alternatives.items():
                with self.subTest(name=name):
                    changed = list(events)
                    changed[index] = {**changed[index], field: value}
                    self.assertTrue(errors(changed))
            for index in range(len(events)):
                with self.subTest(removed=index):
                    self.assertTrue(errors(events[:index] + events[index + 1:]))


    def test_attract_requires_its_demo_and_final_title_at_the_first_services(self):
        segments = [
            {"dir": f"{index:03}-title", "kind": "title_screen", "trace_profile": "scd_title",
             "bk2_frame_offset": offset, "trace_frame_count": 4}
            for index, offset in ((0, 10), (1, 30), (3, 70))
        ]
        segments.insert(2, {"dir": "002-DEMO11A", "kind": "level", "trace_profile": "scd_stage",
                            "bk2_frame_offset": 50, "trace_frame_count": 4,
                            "stage_file": "DEMO11A", "zone_id": 0, "act": 1})
        transitions = [{"from_segment": index, "to_segment": index + 1,
                        "entry_kind": kind, "mode_change_bk2_frame": end}
                       for index, (kind, end) in enumerate(
                           (("opening_return", 14), ("demo_entry", 34), ("demo_return", 54)))]
        events = [
            {"event": "hardware_work_completed", "raw_frame": row, "boundary": boundary,
             "kind": "disc_work", "ordinal": ordinal, "submission_fingerprint": "sha256:" + str(ordinal) * 64}
            for ordinal, (row, boundary) in enumerate(
                ((15, "disc_program_entry"), (20, "disc_data_ready"), (30, "disc_program_entry"),
                 (50, "disc_program_entry"), (70, "disc_program_entry")))
        ]
        events.insert(4, {"event": "stage_load_interrupt_count", "raw_frame": 50, "ordinal": 0,
                          "load_fingerprint": events[3]["submission_fingerprint"], "routine_zero_count": 5})
        manifest = {"game": "scd", "segments": segments, "transitions": transitions}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "hardware_timing.jsonl"

            def errors(rows):
                path.write_text("".join(json.dumps(event) + "\n" for event in rows), encoding="utf-8")
                validator = Validation(path.parent)
                validator.validate_run_disc_work(path, manifest)
                return validator.errors

            self.assertEqual([], errors(events))
            for index, key, value in ((3, "raw_frame", 49), (4, "routine_zero_count", 17),
                                      (5, "raw_frame", 69)):
                with self.subTest(index=index, field=key):
                    rows = list(events)
                    rows[index] = {**rows[index], key: value}
                    self.assertTrue(errors(rows))
            self.assertTrue(errors(events[:4] + events[5:]))
            segments[2]["stage_file"] = "R11A"
            self.assertTrue(errors(events))
