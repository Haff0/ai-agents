#!/usr/bin/env python3
"""Group plan folders under <plans-dir>/ by lifecycle state and fix every reference.

Layout: <plans-dir>/<group>/NNN-slug/NNN-slug.md with group one of
  done-verified    status `done`, acceptance evidence recorded
  done-unverified  status `done`, but real-environment acceptance is still pending
  not-done         draft / approved / in-progress / abandoned

The group is computed from the plan's "Trạng thái" header line. An optional header line
`- **Nghiệm thu:** đã nghiệm thu` or `- **Nghiệm thu:** chưa nghiệm thu` overrides the
keyword heuristic for `done` plans.

Usage (run from the repository root, stage new files first because only tracked files are seen):
  python ai/tools/plan-groups.py            # dry run: list moves and edits
  python ai/tools/plan-groups.py --apply    # git mv + rewrite links/path mentions
  python ai/tools/plan-groups.py --check    # exit 1 if any plan sits in the wrong group (no changes)

Historical task logs (<docs-dir>/plan-tasks/jt-*), the corrections log and CHANGELOG.md keep old paths.
"""
import json
import os
import posixpath
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lib.plans import git  # noqa: E402  (every git command goes through the gateway)

GROUPS = ("done-verified", "done-unverified", "not-done")
PENDING = re.compile(r"để sau|còn |chưa|queue|xếp hàng|giả định", re.IGNORECASE)
STATUS = re.compile(r"^\s*-\s*\*\*Tr[ạa]ng th[áa]i:?\*\*:?\s*(.*)$", re.MULTILINE)
ACCEPT = re.compile(r"^\s*-\s*\*\*Nghi[ệe]m thu:?\*\*:?\s*(.*)$", re.MULTILINE)
APPLY = "--apply" in sys.argv
CHECK = "--check" in sys.argv

root = git("rev-parse", "--show-toplevel").strip()
os.chdir(root)
with open("ai/project.json", encoding="utf-8") as fh:
    cfg = json.load(fh)
DOCS = cfg["paths"]["docsDir"]
PLANS = cfg["paths"]["plansDir"]

files = [f for f in git("ls-files", "-z").split("\0") if f]
fileset = set(files)
dirset = set()
for f in files:
    d = posixpath.dirname(f)
    while d:
        dirset.add(d)
        d = posixpath.dirname(d)


def group_for(plan_md):
    text = open(plan_md, encoding="utf-8").read()
    m = STATUS.search(text)
    if not m:
        return "not-done"
    status = m.group(1).strip()
    word = re.split(r"[\s—:(,.;-]", status.lower(), maxsplit=1)[0]
    if word != "done":
        return "not-done"
    a = ACCEPT.search(text)
    if a:
        return "done-unverified" if re.search(r"chưa|pending", a.group(1), re.IGNORECASE) else "done-verified"
    return "done-unverified" if PENDING.search(status) else "done-verified"


def split_plan(p):
    """(group_or_None, plan_id, rest) for a path under PLANS, else None."""
    if not p.startswith(PLANS + "/"):
        return None
    parts = p[len(PLANS) + 1:].split("/")
    group = None
    if parts[0] in GROUPS:
        group, parts = parts[0], parts[1:]
    if not parts or not re.fullmatch(r"\d{3}-[\w.-]+", parts[0]):
        return None
    return group, parts[0], parts[1:]


TARGET = {}
for f in files:
    sp = split_plan(f)
    if sp and sp[1] not in TARGET:
        _, pid, _ = sp
        cands = [f"{PLANS}/{g}/{pid}/{pid}.md" for g in GROUPS] + [f"{PLANS}/{pid}/{pid}.md"]
        src = next((c for c in cands if c in fileset), None)
        if src:
            TARGET[pid] = group_for(src)


def new_path(p):
    sp = split_plan(p)
    if not sp:
        return p
    _, pid, rest = sp
    if pid not in TARGET:
        return p
    return "/".join([PLANS, TARGET[pid], pid] + rest)


SKIP_PREFIX = (f"{DOCS}/plan-tasks/jt-", f"{DOCS}/.obsidian/", "worktree/")
SKIP_FILES = {f"{DOCS}/lessons/corrections.log.md", "CHANGELOG.md"}
TEXT_EXT = {".md", ".mdc", ".json", ".py", ".ps1", ".cs", ".yml", ".yaml", ".ts", ".http", ".css", ".txt", ".props", ".toml", ""}
TOKEN = re.compile(re.escape(DOCS) + r"/[\w.\-/]*|(?<![\w.\-/])(?:\.{1,2}/)*[\w.\-]+(?:/[\w.\-]+)*/?")


def exists(p):
    return p in fileset or p in dirset


def rewrite(text, oldfile, is_doc_md):
    old_dir = posixpath.dirname(oldfile)
    new_dir = posixpath.dirname(new_path(oldfile))

    def repl(m):
        tok = m.group(0)
        trail = ""
        while tok and tok[-1] == ".":
            tok, trail = tok[:-1], trail + "."
        if not tok:
            return m.group(0)
        out = None
        if tok.startswith(DOCS + "/"):
            p = tok.rstrip("/")
            if exists(p) and new_path(p) != p:
                out = new_path(p) + ("/" if tok.endswith("/") else "")
        elif is_doc_md and ("/" in tok or tok.endswith((".md", ".json", ".css"))):
            rel = tok.rstrip("/")
            cand, style = posixpath.normpath(posixpath.join(old_dir, rel)), "file"
            if not exists(cand):
                alt = posixpath.normpath(posixpath.join(DOCS, rel))
                if rel.startswith(".") or not exists(alt):
                    return m.group(0)
                cand, style = alt, "docs"
            np_ = new_path(cand)
            if np_ != cand or new_dir != old_dir:
                r = posixpath.relpath(np_, new_dir or ".") if style == "file" else np_[len(DOCS) + 1:]
                out = r + ("/" if tok.endswith("/") else "")
                if out == tok:
                    out = None
        return m.group(0) if out is None else out + trail

    return TOKEN.sub(repl, text)


edits = {}
for f in files:
    if f.startswith(SKIP_PREFIX) or f in SKIP_FILES:
        continue
    if os.path.splitext(f)[1].lower() not in TEXT_EXT:
        continue
    raw = open(f, "rb").read()
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError:
        continue
    new = rewrite(text, f, f.startswith(DOCS + "/") and f.endswith((".md", ".mdc")))
    if new != text:
        edits[f] = (new, raw.startswith(b"\xef\xbb\xbf"))

moves = sorted({(f, new_path(f)) for f in files if new_path(f) != f})
counts = {g: sum(1 for v in TARGET.values() if v == g) for g in GROUPS}
print(f"plans: {counts}; folder moves: {len({m[0].split('/')[:-1][-0] for m in moves})}; file moves: {len(moves)}; files to edit: {len(edits)}")
if CHECK:
    wrong = sorted({split_plan(o)[1] for o, _ in moves if split_plan(o)})
    if wrong:
        print("plans in the wrong group: " + ", ".join(wrong) + " -> run: python ai/tools/plan-groups.py --apply")
        sys.exit(1)
    print("all plans are in the right group")
    sys.exit(0)
if not APPLY:
    for old, new in moves[:20]:
        print(f"  {old} -> {new}")
    print("dry run: pass --apply to execute")
    sys.exit(0)

for f, (text, bom) in edits.items():
    with open(f, "wb") as fh:
        fh.write((b"\xef\xbb\xbf" if bom else b"") + text.encode("utf-8"))
for old, new in moves:
    os.makedirs(posixpath.dirname(new), exist_ok=True)
    git("mv", old, new)
print("done; review with `git status` and re-run the link check")
