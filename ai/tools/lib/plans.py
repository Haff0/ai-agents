"""Shared helpers for the plan tools in ai/tools/ (import via sys.path of this folder's parent)."""
import json
import os
import re
import subprocess
import sys

for _stream in (sys.stdout, sys.stderr):
    if hasattr(_stream, "reconfigure"):
        _stream.reconfigure(encoding="utf-8")

GROUPS = ("done-verified", "done-unverified", "not-done")
STATUS_RE = re.compile(r"^\s*-\s*\*\*Tr[ạa]ng th[áa]i:?\*\*:?\s*(.*)$", re.MULTILINE)
ACCEPT_RE = re.compile(r"^\s*-\s*\*\*Nghi[ệe]m thu:?\*\*:?\s*(.*)$", re.MULTILINE)
DEPS_RE = re.compile(r"^\s*-\s*\*\*Ph[ụu] thu[ộo]c:?\*\*:?\s*(.*)$", re.MULTILINE)
OVERVIEW_RE = re.compile(r"^\s*-\s*\*\*T[ổo]ng quan kh[áa]ch h[àa]ng:?\*\*:?\s*(.*)$", re.MULTILINE)


def git(*args):
    """Output of one git command, run through the git gateway (ai/rules/git-gateway.md)."""
    gateway = os.path.join(os.path.dirname(os.path.abspath(__file__)), "../git/Invoke-Git.ps1")
    command = ["pwsh", "-NoProfile", "-File", os.path.normpath(gateway), *args]
    return subprocess.check_output(command, text=True, encoding="utf-8")


def repo_root():
    return git("rev-parse", "--show-toplevel").strip()


def load_config(root):
    with open(os.path.join(root, "ai", "project.json"), encoding="utf-8") as fh:
        return json.load(fh)


def read(path):
    with open(path, encoding="utf-8-sig") as fh:
        return fh.read()


def find_plan(root, cfg, plan_id):
    """Return (group, full_id, path) for an id like '058' or '058-cost-forecast...'. Raises on 0 or >1 hits."""
    plans = os.path.join(root, cfg["paths"]["plansDir"])
    hits = []
    for group in GROUPS + ("",):
        base = os.path.join(plans, group) if group else plans
        if not os.path.isdir(base):
            continue
        for name in sorted(os.listdir(base)):
            if not re.fullmatch(r"\d{3}-[\w.-]+", name):
                continue
            if name == plan_id or (re.fullmatch(r"\d{3}", plan_id) and name.startswith(plan_id + "-")):
                md = os.path.join(base, name, name + ".md")
                if os.path.isfile(md):
                    hits.append((group or "(ungrouped)", name, md))
    if len(hits) != 1:
        raise SystemExit(f"plan '{plan_id}' matched {len(hits)} folders")
    return hits[0]


def all_plans(root, cfg):
    """Yield (group, id, path) for every plan folder."""
    plans = os.path.join(root, cfg["paths"]["plansDir"])
    for group in GROUPS:
        base = os.path.join(plans, group)
        if not os.path.isdir(base):
            continue
        for name in sorted(os.listdir(base)):
            md = os.path.join(base, name, name + ".md")
            if re.fullmatch(r"\d{3}-[\w.-]+", name) and os.path.isfile(md):
                yield group, name, md


def section(text, heading_re):
    """Text of the first '## ' section whose heading matches heading_re, up to the next '## '."""
    m = re.search(r"^##\s+(?:" + heading_re + r").*$", text, re.MULTILINE | re.IGNORECASE)
    if not m:
        return ""
    rest = text[m.end():]
    n = re.search(r"^##\s", rest, re.MULTILINE)
    return rest[: n.start()] if n else rest


def title_of(text):
    m = re.search(r"^#\s+(.+)$", text, re.MULTILINE)
    return m.group(1).strip() if m else ""


def status_of(text):
    m = STATUS_RE.search(text)
    return m.group(1).strip() if m else ""


def status_word(status):
    """draft|approved|in-progress|done|abandoned when the text starts with one of them, else the first token."""
    low = status.strip().lower()
    m = re.match(r"(in-progress|draft|approved|done|abandoned)", low)
    if m:
        return m.group(1)
    return re.split(r"[\s—:(,.;]", low, maxsplit=1)[0] if low else ""
