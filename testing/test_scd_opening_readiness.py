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
