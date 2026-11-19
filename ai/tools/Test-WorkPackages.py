#!/usr/bin/env python3
"""Validate a set of work packages (director flow): ids, depends_on, cycles, run order, files_scope overlap.

Usage:  python ai/tools/Test-WorkPackages.py <work-packages-dir>

Reads the YAML-like front matter of every *.md package (keys id, depends_on, files_scope, tier, cli).
Reports: duplicate ids, unknown dependencies, cycles, a topological order grouped in waves (packages in one wave
may run in parallel), and files_scope overlaps between packages that are NOT ordered by depends_on (the eng-director
rule: overlap -> add depends_on). Overlap is detected on the literal path prefix before the first wildcard, so it
can over-report (never under-report) for exotic globs. Prints JSON; exit 1 when blocking problems exist.
"""
import json
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")


def front_matter(text):
    m = re.match(r"^---\s*\n(.*?)\n---", text, re.DOTALL)
    if not m:
        return {}
    data, key = {}, None
    for raw in m.group(1).splitlines():
        line = re.sub(r"\s+#.*$", "", raw).rstrip()
        if not line.strip():
            continue
        item = re.match(r"^\s+-\s*(.+)$", line)
        if item and key:
            data.setdefault(key, [])
            if isinstance(data[key], list):
                data[key].append(item.group(1).strip().strip("'\""))
            continue
        kv = re.match(r"^([A-Za-z_][\w-]*):\s*(.*)$", line)
        if kv:
            key, val = kv.group(1), kv.group(2).strip()
            if val == "":
                data[key] = []
            elif val.startswith("[") and val.endswith("]"):
                inner = val[1:-1].strip()
                data[key] = [x.strip().strip("'\"") for x in inner.split(",")] if inner else []
            else:
                data[key] = val.strip("'\"")
    return data


def prefix(glob):
    g = glob.replace("\\", "/")
    cut = re.search(r"[*?\[]", g)
    return (g[: cut.start()] if cut else g).rstrip("/")


def overlaps(a, b):
    pa, pb = prefix(a), prefix(b)
    if pa == "" or pb == "":
        return True
    return pa == pb or pa.startswith(pb + "/") or pb.startswith(pa + "/") or pa.startswith(pb) and "*" in b or pb.startswith(pa) and "*" in a


def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    d = sys.argv[1]
    pk = {}
    problems = []
    for name in sorted(os.listdir(d)):
        if not name.endswith(".md") or name.startswith("_"):
            continue
        fm = front_matter(open(os.path.join(d, name), encoding="utf-8-sig").read())
        pid = fm.get("id")
        if not pid:
            continue
        if pid in pk:
            problems.append(f"duplicate id {pid} ({name})")
        pk[pid] = {"file": name, "deps": fm.get("depends_on", []) or [], "scope": fm.get("files_scope", []) or []}
    for pid, p in pk.items():
        for dep in p["deps"]:
            if dep not in pk:
                problems.append(f"{pid}: depends_on unknown package {dep}")

    # waves (Kahn); leftover = cycle
    remaining = {k: set(x for x in v["deps"] if x in pk) for k, v in pk.items()}
    waves = []
    while remaining:
        ready = sorted(k for k, deps in remaining.items() if not deps)
        if not ready:
            problems.append("cycle among: " + ", ".join(sorted(remaining)))
            break
        waves.append(ready)
        for k in ready:
            del remaining[k]
        for deps in remaining.values():
            deps.difference_update(ready)

    def ancestors(k, seen=None):
        seen = seen if seen is not None else set()
        for dep in pk[k]["deps"]:
            if dep in pk and dep not in seen:
                seen.add(dep)
                ancestors(dep, seen)
        return seen

    anc = {k: ancestors(k) for k in pk}
    ids = sorted(pk)
    for i, a in enumerate(ids):
        for b in ids[i + 1:]:
            if b in anc[a] or a in anc[b]:
                continue
            clash = [(x, y) for x in pk[a]["scope"] for y in pk[b]["scope"] if overlaps(x, y)]
            if clash:
                problems.append(f"files_scope overlap between unordered packages {a} and {b}: {clash[0][0]} vs {clash[0][1]} -> add depends_on")
    out = {"packages": len(pk), "waves": waves, "problems": problems}
    print(json.dumps(out, ensure_ascii=False, indent=1))
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
