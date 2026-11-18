import contextlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("replay_transcript", ROOT / "scripts/replay-transcript.py")
REPLAY = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(REPLAY)


class ReplayTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.path = Path(self.temp.name) / "transcript.jsonl"

    def tearDown(self):
        self.temp.cleanup()

    @staticmethod
    def event(seq=1, kind="stdout", text="safe output", at="2026-10-17T11:30:00+07:00"):
        return {"Seq": seq, "AtUtc": at, "Kind": kind, "Text": text}

    def write(self, *events):
        self.path.write_text("".join(json.dumps(e) + "\n" for e in events), encoding="utf-8")

    def test_paging_resumes_without_reprinting_previous_events(self):
        self.write(self.event(1, text="first"), self.event(2, text="second"), self.event(3, text="third"))
        output = io.StringIO()
        self.assertEqual(1, REPLAY.replay(self.path, after=1, take=1, output=output))
        self.assertIn("second", output.getvalue())
        self.assertNotIn("first", output.getvalue())
        self.assertNotIn("third", output.getvalue())

    def test_filter_keeps_original_sequence_identity(self):
        self.write(self.event(1), self.event(2, "stderr", "diagnostic"))
        output = io.StringIO()
        self.assertEqual(1, REPLAY.replay(self.path, kind="stderr", as_json=True, output=output))
        row = json.loads(output.getvalue())
        self.assertEqual(2, row["seq"])
        self.assertEqual("stderr", row["kind"])

    def test_replay_never_executes_a_recorded_command(self):
        sentinel = Path(self.temp.name) / "must-not-exist"
        self.write(self.event(1, "command", "touch " + str(sentinel)))
        REPLAY.replay(self.path, output=io.StringIO())
        self.assertFalse(sentinel.exists())

    def test_terminal_escape_sequences_and_control_characters_are_removed(self):
        self.write(self.event(text="\x1b[31mred\x1b[0m\x1b]8;;https://evil.invalid\x07link\x1b]8;;\x07\x00\u202e"))
        output = io.StringIO()
        REPLAY.replay(self.path, as_json=True, output=output)
        text = json.loads(output.getvalue())["text"]
        self.assertEqual("redlink", text)

    def test_unicode_text_is_preserved(self):
        self.write(self.event(text="Xin chào 🙂"))
        output = io.StringIO()
        REPLAY.replay(self.path, as_json=True, output=output)
        self.assertEqual("Xin chào 🙂", json.loads(output.getvalue())["text"])

    def test_out_of_sequence_rows_are_rejected_without_echoing_content(self):
        self.write(self.event(1), self.event(3, text="private-sentinel"))
        with self.assertRaisesRegex(ValueError, "out-of-sequence") as failure:
            REPLAY.replay(self.path, output=io.StringIO())
        self.assertNotIn("private-sentinel", str(failure.exception))

    def test_boolean_sequence_is_not_accepted_as_integer(self):
        self.write(self.event(True))
        with self.assertRaises(ValueError):
            REPLAY.replay(self.path, output=io.StringIO())

    def test_unknown_event_kind_is_rejected(self):
        self.write(self.event(kind="execute"))
        with self.assertRaises(ValueError):
            REPLAY.replay(self.path, output=io.StringIO())

    def test_timezone_is_required(self):
        self.write(self.event(at="2026-10-17T11:30:00"))
        with self.assertRaises(ValueError):
            REPLAY.replay(self.path, output=io.StringIO())

    def test_incomplete_line_is_strict_by_default(self):
        self.path.write_text(json.dumps(self.event()), encoding="utf-8")
        with self.assertRaises(ValueError):
            REPLAY.replay(self.path, output=io.StringIO())

    def test_recovery_prints_only_valid_prefix_and_reports_incomplete_capture(self):
        self.write(self.event())
        with self.path.open("a") as output:
            output.write('{"Seq":2,"Text":"private-incomplete')
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stderr(stderr):
            self.assertEqual(1, REPLAY.replay(self.path, allow_incomplete=True, output=stdout))
        self.assertNotIn("private-incomplete", stdout.getvalue())
        self.assertIn("last complete valid event", stderr.getvalue())

    def test_file_and_line_caps_are_enforced(self):
        self.write(self.event(text="x" * 500))
        with patch.object(REPLAY, "MAX_FILE_BYTES", 100):
            with self.assertRaises(ValueError):
                REPLAY.replay(self.path, output=io.StringIO())
        with patch.object(REPLAY, "MAX_LINE_BYTES", 100):
            with self.assertRaises(ValueError):
                REPLAY.replay(self.path, output=io.StringIO())

    def test_bad_cursor_and_take_are_rejected(self):
        self.write(self.event())
        for after, take in [(-1, 1), (0, 0), (0, 10001)]:
            with self.assertRaises(ValueError):
                REPLAY.replay(self.path, after, take, output=io.StringIO())

    def test_cli_failures_use_safe_messages_and_exit_one(self):
        self.path.write_text("private-invalid-json\n", encoding="utf-8")
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            self.assertEqual(1, REPLAY.main([str(self.path)]))
            self.assertEqual(1, REPLAY.main([str(Path(self.temp.name) / "missing")]))
        self.assertNotIn("private-invalid-json", stderr.getvalue())
        self.assertNotIn(self.temp.name, stderr.getvalue())

    def test_camelcase_exported_api_rows_are_also_replayable(self):
        self.write({"seq": 1, "atUtc": "2026-10-17T11:30:00Z", "kind": "status", "text": "completed"})
        self.assertEqual(1, REPLAY.replay(self.path, output=io.StringIO()))


if __name__ == "__main__":
    unittest.main()
