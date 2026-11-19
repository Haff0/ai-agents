#!/usr/bin/env python3
"""Rule-based first pass of the complexity-triage skill, so a model is called only for unclear cases.

Usage:
  python ai/tools/Measure-Complexity.py --title "..." [--text "..."] [--files a,b,c]
  python ai/tools/Measure-Complexity.py --package <work-package.md>

Prints the same JSON shape the triage skill must return (complexity, tier, risk, needs_design, confidence,
reasons) plus "decided": true when confidence >= 0.6 (use it as is) or false (ask the model). Deterministic:
file/project counts and keyword signals only. The product's runtime router applies its own hard rules on top.
"""
import json
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from importlib import util as _u  # noqa: E402

_spec = _u.spec_from_file_location("twp", os.path.join(os.path.dirname(os.path.abspath(__file__)), "Test-WorkPackages.py"))
_twp = _u.module_from_spec(_spec)
_spec.loader.exec_module(_twp)

HIGH = re.compile(r"\b(auth\w*|secret\w*|credential\w*|token\w*|payment\w*|migration\w*|ci/cd|docker\w*|rls|oidc|encrypt\w*)\b", re.I)
CONC = re.compile(r"\b(concurren\w*|race|lock\w*|parallel|ordering|idempoten\w*|transaction\w*)\b", re.I)
API = re.compile(r"\b(public api|breaking change|openapi|contract)\b", re.I)
MECH = re.compile(r"\b(rename|typo|docs?|documentation|comment|readme|format|string replace\w*)\b", re.I)
VAGUE = re.compile(r"\b(maybe|somehow|tbd|unclear|investigate|explore|redesign|architecture)\b|chưa rõ|cân nhắc", re.I)


def main():
    a = sys.argv[1:]
    def opt(n, d=""):
        return a[a.index(n) + 1] if n in a else d
    title, text, files = opt("--title"), opt("--text"), [f for f in opt("--files").split(",") if f]
    if opt("--package"):
        raw = open(opt("--package"), encoding="utf-8-sig").read()
        fm = _twp.front_matter(raw)
        title = title or fm.get("title", "")
        files = files or list(fm.get("files_scope", []) or [])
        text = raw
    if not (title or text or files):
        raise SystemExit(__doc__)
    blob = f"{title}\n{text}"
    projects = {re.sub(r"[*?].*$", "", f.replace("\\", "/")).split("/")[:2][-1] if f.startswith("src/") else f.split("/")[0] for f in files}
    n_files, n_proj = len(files), len(projects)
    reasons, score = [], 2
    if n_files == 0:
        reasons.append("no files_scope given")
    elif n_files <= 1 and MECH.search(blob):
        score = 1
        reasons.append("single file, mechanical wording")
    elif n_files <= 3 and n_proj <= 1:
        score = 2
        reasons.append(f"{n_files} file(s) in {max(n_proj, 1)} project")
    elif n_proj <= 1:
        score = 3
        reasons.append(f"{n_files} files in one project")
    else:
        score = 4
        reasons.append(f"{n_proj} projects")
    risk = "low"
    if HIGH.search(blob):
        score = max(score, 4)
        risk = "high"
        reasons.append("touches auth/secret/payment/migration/CI-CD")
    if CONC.search(blob):
        score = max(score, 4)
        risk = "medium" if risk == "low" else risk
        reasons.append("concurrency or ordering")
    if API.search(blob):
        score = max(score, 3)
        risk = "medium" if risk == "low" else risk
        reasons.append("public API/contract")
    vague = bool(VAGUE.search(blob))
    if vague:
        score = max(score, 4)
        reasons.append("ambiguous wording")
    conf = 0.8
    if n_files == 0:
        conf = 0.4
    if vague:
        conf = min(conf, 0.5)
    if n_files and n_files > 12:
        conf = min(conf, 0.55)
    score = min(score, 5)
    tier = {1: "T1", 2: "T2", 3: "T2", 4: "T3", 5: "T4"}[score]
    print(json.dumps({"complexity": score, "tier": tier, "risk": risk, "needs_design": vague or score >= 5, "confidence": conf,
                      "reasons": reasons[:3], "decided": conf >= 0.6}, ensure_ascii=False))


if __name__ == "__main__":
    main()
