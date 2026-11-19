#!/usr/bin/env python3
"""Tutor spaced review without an AI: list due cards, and apply grades to cards.md.

Usage:
  python ai/tools/Get-DueCards.py list [--today YYYY-MM-DD] [--limit 15]
  python ai/tools/Get-DueCards.py grade <card-id>=<got|hesitated|missed> [...] [--today YYYY-MM-DD]

Cards live in <learning-dir>/<topic>/cards.md in the format of ai/skills/tutor/references/spaced-review.md
(fields learned/due/box/streak/lapses). `list` prints due cards (most overdue first, topics interleaved, capped)
as JSON with q only (answers stay hidden until the tutor asks). `grade` updates box/streak/lapses/due with the
schedule table of that reference (1,3,7,14,30,60 days) in one write per file. Grading judgement stays with the tutor.
"""
import datetime
import json
import os
import re
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
import plans  # noqa: E402

INTERVALS = {1: 1, 2: 3, 3: 7, 4: 14, 5: 30, 6: 60}


def load(root, cfg):
    ldir = os.path.join(root, cfg["paths"]["learningDir"])
    cards = []
    if not os.path.isdir(ldir):
        return cards
    for topic in sorted(os.listdir(ldir)):
        f = os.path.join(ldir, topic, "cards.md")
        if not os.path.isfile(f):
            continue
        text = plans.read(f)
        for m in re.finditer(r"(?ms)^### (\S+)\s*\n(.*?)(?=^### |\Z)", text):
            body = m.group(2)
            def field(name, default=""):
                x = re.search(rf"^- {name}:\s*(.*)$", body, re.MULTILINE)
                return x.group(1).strip() if x else default
            cards.append({"id": m.group(1), "topic": topic, "file": f, "q": field("q"), "due": field("due"),
                          "box": int(field("box", "1") or 1), "streak": int(field("streak", "0") or 0),
                          "lapses": int(field("lapses", "0") or 0)})
    return cards


def set_field(block, name, value):
    if re.search(rf"^- {name}:", block, re.MULTILINE):
        return re.sub(rf"^(- {name}:).*$", lambda m: f"{m.group(1)} {value}", block, flags=re.MULTILINE)
    return block.rstrip("\n") + f"\n- {name}: {value}\n"


def main():
    a = sys.argv[1:]
    if not a or a[0] not in ("list", "grade"):
        raise SystemExit(__doc__)
    today = datetime.date.fromisoformat(a[a.index("--today") + 1]) if "--today" in a else datetime.date.today()
    root = plans.repo_root()
    cfg = plans.load_config(root)
    cards = load(root, cfg)
    if a[0] == "list":
        limit = int(a[a.index("--limit") + 1]) if "--limit" in a else 15
        due = [c for c in cards if c["due"] and datetime.date.fromisoformat(c["due"]) <= today]
        due.sort(key=lambda c: c["due"])
        by_topic = {}
        for c in due:
            by_topic.setdefault(c["topic"], []).append(c)
        mixed = []
        while any(by_topic.values()) and len(mixed) < limit:
            for t in list(by_topic):
                if by_topic[t] and len(mixed) < limit:
                    mixed.append(by_topic[t].pop(0))
        print(json.dumps({"today": today.isoformat(), "dueTotal": len(due), "cards": [
            {"id": c["id"], "topic": c["topic"], "q": c["q"], "due": c["due"], "box": c["box"], "lapses": c["lapses"]} for c in mixed],
            "rewriteSuggested": [c["id"] for c in cards if c["lapses"] >= 3]}, ensure_ascii=False, indent=1))
        return
    grades = {}
    for arg in a[1:]:
        if "=" in arg and not arg.startswith("--"):
            k, v = arg.split("=", 1)
            if v not in ("got", "hesitated", "missed"):
                raise SystemExit(f"bad grade '{v}' for {k}")
            grades[k] = v
    byid = {c["id"]: c for c in cards}
    unknown = [k for k in grades if k not in byid]
    if unknown:
        raise SystemExit("unknown card id(s): " + ", ".join(unknown))
    files = {}
    for cid, g in grades.items():
        c = byid[cid]
        box, streak, lapses = c["box"], c["streak"], c["lapses"]
        if g == "got":
            box, streak = min(6, box + 1), streak + 1
            due = today + datetime.timedelta(days=INTERVALS[box])
        elif g == "hesitated":
            streak = 0
            due = today + datetime.timedelta(days=INTERVALS[box])
        else:
            box, streak, lapses = max(1, box - 2), 0, lapses + 1
            due = today + datetime.timedelta(days=1)
        text = files.setdefault(c["file"], plans.read(c["file"]))
        def edit(m, box=box, streak=streak, lapses=lapses, due=due):
            b = m.group(0)
            for n, v in (("due", due.isoformat()), ("box", box), ("streak", streak), ("lapses", lapses)):
                b = set_field(b, n, v)
            return b
        files[c["file"]] = re.sub(rf"(?ms)^### {re.escape(cid)}\s*\n.*?(?=^### |\Z)", edit, text, count=1)
    for f, t in files.items():
        with open(f, "w", encoding="utf-8", newline="") as fh:
            fh.write(t)
    print(json.dumps({"graded": grades, "files": [os.path.relpath(f, root).replace("\\", "/") for f in files]}, ensure_ascii=False))


if __name__ == "__main__":
    main()
