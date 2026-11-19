#!/usr/bin/env python3
"""List corrections that qualify for promotion into LESSONS.md (AGENTS.md: repeated at least twice, or high severity).

Usage:  python ai/tools/Get-LessonCandidates.py [--all]

Reads <lessons-dir>/corrections.log.md (append-only blocks '## COR-YYYYMMDD-NNN'). A recurrence is a block that
cites an older COR id; the current count is the largest 'occurrence: N' among the chain. Prints JSON: candidates
(not yet cited in LESSONS.md) with count, severity, scope and the corrective action, plus the ids it skipped.
It only counts and filters; wording the rule stays with the AI/user. --all also lists non-qualifying entries.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
import plans  # noqa: E402

COR = re.compile(r"COR-\d{8}-\d{3}")


def main():
    root = plans.repo_root()
    cfg = plans.load_config(root)
    ldir = os.path.join(root, cfg["paths"]["lessonsDir"])
    log = plans.read(os.path.join(ldir, "corrections.log.md"))
    lessons_path = os.path.join(ldir, "LESSONS.md")
    lessons = plans.read(lessons_path) if os.path.isfile(lessons_path) else ""

    blocks = re.split(r"(?m)^(?=## COR-)", log)
    entries = []
    for b in blocks:
        m = re.match(r"## (COR-\d{8}-\d{3})", b)
        if not m:
            continue
        cid = m.group(1)
        occ = re.search(r"occurrence:\s*(\d+)", b)
        sev = re.search(r"severity:\s*(\w+)", b)
        refs = [c for c in COR.findall(b[len(m.group(0)):]) if c != cid and "ID note" not in b.split(c)[0][-60:]]
        entries.append({
            "id": cid,
            "occurrence": int(occ.group(1)) if occ else 1,
            "severity": sev.group(1) if sev else "unspecified",
            "scope": (re.search(r"^- Scope:\s*(.+)$", b, re.MULTILINE) or [None, ""])[1].strip() if re.search(r"^- Scope:\s*(.+)$", b, re.MULTILINE) else "",
            "action": (re.search(r"^- Corrective action:\s*(.+)$", b, re.MULTILINE).group(1).strip()[:300]) if re.search(r"^- Corrective action:\s*(.+)$", b, re.MULTILINE) else "",
            "refs": refs,
        })

    # Union each entry with the COR ids it cites; the chain root is the oldest id reached.
    root_of = {}
    for e in entries:  # entries are in file order (oldest first)
        cited = [r for r in e["refs"] if r in root_of]
        root_of[e["id"]] = root_of[cited[0]] if cited else e["id"]
    chains = {}
    for e in entries:
        chains.setdefault(root_of[e["id"]], []).append(e)

    out, skipped = [], []
    for rid, chain in chains.items():
        count = max(c["occurrence"] for c in chain)
        count = max(count, len(chain))
        first = next((c for c in chain if c["id"] == rid), chain[0])
        sev = "high" if any(c["severity"] == "high" for c in chain) else first["severity"]
        cited = any(c["id"] in lessons for c in chain)
        row = {"root": rid, "count": count, "severity": sev, "scope": first["scope"], "latestAction": chain[-1]["action"], "ids": [c["id"] for c in chain]}
        if cited:
            skipped.append({"root": rid, "why": "already cited in LESSONS.md"})
        elif count >= 2 or sev == "high" or "--all" in sys.argv:
            out.append(row)
        else:
            skipped.append({"root": rid, "why": "single occurrence, not high severity"})
    print(json.dumps({"candidates": out, "skipped": skipped}, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
