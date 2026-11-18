#!/usr/bin/env python3
"""Render a captured JSONL transcript offline. Never execute commands, apply patches, or contact a provider."""
import argparse
import datetime
import json
from pathlib import Path
import sys
import unicodedata

MAX_FILE_BYTES = 32 * 1024 * 1024
MAX_LINE_BYTES = 1024 * 1024
KINDS = {"prompt", "stdout", "stderr", "command", "status"}


def safe_text(text):
    # Drop terminal escapes as entire CSI/OSC sequences, then other control/format characters.
    import re
    text = re.sub(r"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)", "", text)
    text = re.sub(r"\x1b\[[0-?]*[ -/]*[@-~]", "", text)
    return "".join(c for c in text if c in "\n\t" or not unicodedata.category(c).startswith("C"))


def replay(path, after=0, take=10000, kind=None, as_json=False, allow_incomplete=False, output=None):
    output = output or sys.stdout
    if after < 0 or not 1 <= take <= 10000:
        raise ValueError("Invalid replay cursor or page size.")
    if path.stat().st_size > MAX_FILE_BYTES:
        raise ValueError("Transcript exceeds the replay size limit.")
    expected, total, emitted = 1, 0, 0
    with path.open("rb") as source:
        while True:
            raw = source.readline(MAX_LINE_BYTES + 1)
            if not raw:
                break
            total += len(raw)
            if len(raw) > MAX_LINE_BYTES or total > MAX_FILE_BYTES:
                raise ValueError("Transcript exceeds the replay size limit.")
            try:
                if not raw.endswith(b"\n"):
                    raise ValueError("Incomplete final transcript line.")
                row = json.loads(raw)
                seq = row.get("Seq", row.get("seq"))
                at = row.get("AtUtc", row.get("atUtc"))
                event_kind = row.get("Kind", row.get("kind"))
                text = row.get("Text", row.get("text"))
                if type(seq) is not int or seq != expected or event_kind not in KINDS or not isinstance(text, str) or not isinstance(at, str):
                    raise ValueError("Invalid transcript event or sequence.")
                if datetime.datetime.fromisoformat(at.replace("Z", "+00:00")).utcoffset() is None:
                    raise ValueError("Transcript timestamps require a timezone.")
            except (ValueError, TypeError, AttributeError, UnicodeError):
                if allow_incomplete:
                    print("Replay stopped at the last complete valid event.", file=sys.stderr)
                    break
                raise ValueError("Invalid, incomplete or out-of-sequence transcript; no event content is included in this error.") from None
            expected += 1
            if seq <= after or kind and event_kind != kind:
                continue
            if as_json:
                print(json.dumps({"seq": seq, "atUtc": at, "kind": event_kind, "text": safe_text(text)}, ensure_ascii=True), file=output)
            else:
                print(f"[{seq} {at} {event_kind}] {safe_text(text)}", file=output)
            emitted += 1
            if emitted >= take:
                break
    return emitted


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("file", type=Path)
    parser.add_argument("--after", type=int, default=0)
    parser.add_argument("--take", type=int, default=10000)
    parser.add_argument("--kind", choices=sorted(KINDS))
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--allow-incomplete", action="store_true")
    args = parser.parse_args(argv)
    try:
        replay(args.file, args.after, args.take, args.kind, args.json, args.allow_incomplete)
        return 0
    except (OSError, ValueError):
        print("Replay failed: unreadable, invalid or oversized transcript.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
