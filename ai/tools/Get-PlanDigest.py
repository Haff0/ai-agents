#!/usr/bin/env python3
"""Print a compact JSON digest of one plan so an AI does not have to read the whole file (and its dependencies).

Usage (from inside the repo):  python ai/tools/Get-PlanDigest.py 058 [--open-dod 15] [--no-deps] [--compact]
--compact: one short JSON line group (status/deps/phases shortened), used by the auto hook to save context.

Fields: id, title, path, group, status, accept, overview, deps[{id,group,status}], phases[...] (rows of the phase
table), dod{ticked,total,open[...]}, lastChange (last row of the change log). Pure text extraction, no judgement:
statuses are copied from each plan's "Trạng thái" line.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
import plans  # noqa: E402


def cut(s, n=160):
    s = re.sub(r"\s+", " ", s).strip()
    return s if len(s) <= n else s[: n - 1] + "…"


def main(argv):
    if not argv or argv[0].startswith("-"):
        raise SystemExit(__doc__)
    open_n = int(argv[argv.index("--open-dod") + 1]) if "--open-dod" in argv else 12
    want_deps = "--no-deps" not in argv
    root = plans.repo_root()
    cfg = plans.load_config(root)
    group, pid, path = plans.find_plan(root, cfg, argv[0])
    text = plans.read(path)

    status = plans.status_of(text)
    acc = plans.ACCEPT_RE.search(text)
    deps_line = (plans.DEPS_RE.search(text) or [None, ""])[1] if plans.DEPS_RE.search(text) else ""
    dep_ids = []
    for d in re.findall(r"(?<!\d)(\d{3})(?!\d)", deps_line):
        if d not in dep_ids and d != pid[:3]:
            dep_ids.append(d)

    deps = []
    if want_deps:
        for d in dep_ids:
            try:
                g, full, p = plans.find_plan(root, cfg, d)
                deps.append({"id": full, "group": g, "status": cut(plans.status_of(plans.read(p)), 100)})
            except SystemExit:
                deps.append({"id": d, "group": None, "status": "plan folder not found"})

    phase_rows = []
    for line in plans.section(text, r"\d+\.?\s*Phase").splitlines():
        m = re.match(r"^\|\s*(\d+[a-z]?)\s*\|\s*([^|]+?)\s*\|\s*([^|]*?)\s*\|", line)
        if m:
            phase_rows.append({"phase": m.group(1), "name": cut(m.group(2), 90), "after": m.group(3)})

    dod_text = plans.section(text, r"\d+\.?\s*Tiêu chí hoàn thành")
    ticked = len(re.findall(r"^\s*-\s*\[[xX]\]", dod_text, re.MULTILINE))
    open_items = [cut(m.group(1)) for m in re.finditer(r"^\s*-\s*\[ \]\s*(.+)$", dod_text, re.MULTILINE)]

    last_change = ""
    for line in plans.section(text, r"\d+\.?\s*Nhật ký thay đổi").splitlines():
        if line.startswith("|") and not re.match(r"^\|\s*(Ngày|-+)", line):
            last_change = line

    folder = os.path.dirname(path)
    out = {
        "id": pid,
        "title": cut(plans.title_of(text), 120),
        "path": os.path.relpath(path, root).replace("\\", "/"),
        "group": group,
        "status": cut(status, 300),
        "accept": cut(acc.group(1), 120) if acc else None,
        "overview": os.path.isfile(os.path.join(folder, "overview.md")),
        "deps": deps if want_deps else dep_ids,
        "depsNotDone": [d["id"] for d in deps if d["group"] != "done-verified" and d["group"] is not None],
        "phases": phase_rows,
        "dod": {"ticked": ticked, "total": ticked + len(open_items), "open": open_items[:open_n], "openMore": max(0, len(open_items) - open_n)},
        "lastChange": cut(last_change, 260),
    }
    if "--compact" in argv:
        out["status"] = cut(status, 140)
        out["deps"] = [f"{d['id']} [{d['group']}] {cut(d['status'], 45)}" if isinstance(d, dict) else d for d in out["deps"]]
        out["phases"] = [f"{p['phase']} {cut(p['name'], 45)} (after {p['after']})" for p in out["phases"]]
        out["dod"]["open"] = [cut(x, 90) for x in out["dod"]["open"]]
        out["lastChange"] = cut(last_change, 140)
        out.pop("path")
        print(json.dumps(out, ensure_ascii=False, separators=(",", ":")))
        return
    print(json.dumps(out, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main(sys.argv[1:])
