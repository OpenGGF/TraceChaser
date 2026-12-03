"""Sonic CD ending_return grammar at the portable V5 validation boundary."""

import json
import tempfile
import unittest
from pathlib import Path

from traces.validate_trace_v5 import Validation


def edge(ordinal, row, boundary):
    return {"event": "hardware_work_completed", "raw_frame": row, "boundary": boundary,
            "kind": "disc_work", "ordinal": ordinal, "submission_fingerprint": "sha256:" + str(ordinal) * 64}


class EndingReadinessTests(unittest.TestCase):
    def manifest(self, stage_file="R83D", kinds=("level_advance", "ending_return"), trailing_title=True):
        """R82A, then act 3 (`stage_file`), then the returning title."""
        level = {"kind": "level", "trace_profile": "scd_stage", "trace_frame_count": 20, "zone_id": 6}
        segments = [{**level, "dir": "000-R82A", "bk2_frame_offset": 10, "stage_file": "R82A", "act": 2},
                    {**level, "dir": "001-" + stage_file, "bk2_frame_offset": 40, "stage_file": stage_file,
                     "act": int(stage_file[2])}]
        if trailing_title:
            segments.append({"dir": "002-title", "kind": "title_screen", "trace_profile": "scd_title",
                             "bk2_frame_offset": 120, "trace_frame_count": 4})
        else:
            segments.append({**segments[1], "dir": "002-" + stage_file, "bk2_frame_offset": 120})
        transitions = [{"from_segment": index, "to_segment": index + 1, "entry_kind": kind,
                        "mode_change_bk2_frame": (30, 60)[index]} for index, kind in enumerate(kinds)]
        return {"game": "scd", "segments": segments[:len(kinds) + 1], "transitions": transitions}

    def events(self):
        """Act 3's load at its first routine-$08 service, then ENDING.MMD, its stream and TITLEM."""
        return [edge(0, 40, "disc_program_entry"),
                {"event": "stage_load_interrupt_count", "raw_frame": 40, "ordinal": 0,
                 "load_fingerprint": "sha256:" + "0" * 64, "routine_zero_count": 0},
                edge(1, 70, "disc_program_entry"), edge(2, 90, "disc_data_ready"), edge(3, 120, "disc_program_entry")]

    def errors(self, manifest, rows):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "hardware_timing.jsonl"
            path.write_text("".join(json.dumps(event) + "\n" for event in rows), encoding="utf-8")
            validator = Validation(path.parent)
            validator.validate_run_disc_work(path, manifest)
            return validator.errors

    def test_requires_ending_stream_and_returning_title_in_order(self):
        manifest, events = self.manifest(), self.events()
        self.assertEqual([], self.errors(manifest, events))
        alternatives = {"ending-before-source-end": (2, "raw_frame", 59),
                        "ending-wrong-boundary": (2, "boundary", "disc_data_ready"),
                        "stream-before-ending": (3, "raw_frame", 69),
                        "stream-wrong-boundary": (3, "boundary", "disc_program_entry"),
                        "title-early": (4, "raw_frame", 119),
                        "title-late": (4, "raw_frame", 121),
                        "title-wrong-boundary": (4, "boundary", "disc_data_ready")}
        for name, (index, field, value) in alternatives.items():
            with self.subTest(name=name):
                changed = list(events)
                changed[index] = {**changed[index], field: value}
                self.assertTrue(self.errors(manifest, changed))
        for index in (2, 3, 4):
            with self.subTest(removed=index):
                self.assertTrue(self.errors(manifest, events[:index] + events[index + 1:]))
        with self.subTest(extra="bank"):
            self.assertTrue(self.errors(manifest, events[:4] + [edge(4, 100, "disc_data_ready"), events[4]]))

    def test_rejects_ending_return_outside_its_place(self):
        events = self.events()
        not_last = self.manifest(kinds=("ending_return", "level_advance"))
        not_last["segments"] = [not_last["segments"][1], {**not_last["segments"][1], "bk2_frame_offset": 120}]
        both = self.manifest()
        both["segments"].insert(0, {"dir": "000-title", "kind": "title_screen", "trace_profile": "scd_title",
                                    "bk2_frame_offset": 0, "trace_frame_count": 4})
        both["transitions"].insert(0, {"from_segment": 0, "to_segment": 1, "entry_kind": "opening_return",
                                       "mode_change_bk2_frame": 4})
        for index, edge_ in enumerate(both["transitions"]):
            edge_.update(from_segment=index, to_segment=index + 1)
        cases = {"from-act-two": self.manifest(stage_file="R82A"),
                 "to-a-level": self.manifest(trailing_title=False),
                 "not-last": not_last,
                 "with-opening-return": both}
        for name, manifest in cases.items():
            with self.subTest(name=name):
                self.assertTrue(self.errors(manifest, events))

    def test_act_three_end_without_ending_return_stays_valid(self):
        self.assertEqual([], self.errors(self.manifest(kinds=("level_advance",)), self.events()[:2]))


if __name__ == "__main__":
    unittest.main()
