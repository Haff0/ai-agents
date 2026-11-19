#!/usr/bin/env python3
"""Check (and optionally fix) that the plan index and the overview catalog match the plan files.

Usage:  python ai/tools/Check-PlanIndex.py [--fix]

Checks, per plan folder:
  - <plans-dir>/README.md index row exists, links to the plan's real path, and shows the status word
    (draft|approved|in-progress|done|abandoned) taken from the plan's "Trạng thái" line;
  - the plan header links its overview.md and overview.md exists;
  - <plans-dir>/overviews/README.md has a row linking both files (when an overview exists).
--fix rewrites ONLY the link path and the status cell of an existing index row; the title and the free-text
"Phụ thuộc" cell are hand-written and never touched. Missing rows are reported, not invented.
Exit 1 when drift remains after the run.
"""
import os
import re
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
import plans  # noqa: E402

FIX = "--fix" in sys.argv


def main():
    root = plans.repo_root()
    cfg = plans.load_config(root)
    plans_dir = os.path.join(root, cfg["paths"]["plansDir"])
    readme = os.path.join(plans_dir, "README.md")
    text = plans.read(readme)
    nl = "\r\n" if "\r\n" in text else "\n"
    lines = text.split("\n")
    lines = [l.rstrip("\r") for l in lines]

    row_idx = {}
    for i, l in enumerate(lines):
        m = re.match(r"^\|\s*(\d{3})\s*\|", l)
        if m:
            row_idx[m.group(1)] = i

    problems, fixed = [], []
    known = set()
    for group, pid, path in plans.all_plans(root, cfg):
        num = pid[:3]
        known.add(num)
        ptext = plans.read(path)
        word = plans.status_word(plans.status_of(ptext))
        rel = f"{group}/{pid}/{pid}.md"
        if num not in row_idx:
            problems.append(f"index: no row for plan {pid}")
        else:
            i = row_idx[num]
            cells = lines[i].split("|")  # '', num, title, status, deps..., ''
            if len(cells) < 5:
                problems.append(f"index: row {num} is not a 4-column row")
            else:
                new_title = re.sub(r"\]\(([^)]*)\)", lambda m: f"]({rel})" if m.group(1).endswith(f"{pid}.md") else m.group(0), cells[2])
                wrong_link = new_title != cells[2]
                wrong_status = plans.status_word(cells[3].strip()) != word and word != ""
                if wrong_link or wrong_status:
                    problems.append(f"index: row {num}: " + ", ".join(
                        x for x in (f"link should be {rel}" if wrong_link else "", f"status '{plans.status_word(cells[3].strip())}' should be '{word}'" if wrong_status else "") if x))
                    if FIX:
                        cells[2] = new_title
                        if wrong_status:
                            cells[3] = re.sub(r"^(\s*)[A-Za-z-]+", lambda m: m.group(1) + word, cells[3], count=1) if re.match(r"^\s*[A-Za-z-]+", cells[3]) else f" {word} "
                        lines[i] = "|".join(cells)
                        fixed.append(num)
                elif "]" not in cells[2]:
                    problems.append(f"index: row {num} has no link")
        folder = os.path.dirname(path)
        has_ov = os.path.isfile(os.path.join(folder, "overview.md"))
        if has_ov and not plans.OVERVIEW_RE.search(ptext):
            problems.append(f"plan {pid}: overview.md exists but the header has no 'Tổng quan khách hàng' link")
        if not has_ov and plans.OVERVIEW_RE.search(ptext):
            problems.append(f"plan {pid}: header links an overview but overview.md is missing")

    for num in sorted(set(row_idx) - known):
        problems.append(f"index: row {num} has no plan folder")

    ov_readme = os.path.join(plans_dir, "overviews", "README.md")
    if os.path.isfile(ov_readme):
        ov_text = plans.read(ov_readme)
        for group, pid, path in plans.all_plans(root, cfg):
            if os.path.isfile(os.path.join(os.path.dirname(path), "overview.md")):
                need = [f"{group}/{pid}/overview.md", f"{group}/{pid}/{pid}.md"]
                miss = [n for n in need if n not in ov_text]
                if miss:
                    problems.append(f"overviews/README.md: plan {pid} missing link(s) to {', '.join(miss)}")

    if FIX and fixed:
        with open(readme, "w", encoding="utf-8", newline="") as fh:
            fh.write(nl.join(lines))
        problems = [p for p in problems if not any(p.startswith(f"index: row {n}:") for n in fixed)]
        print(f"fixed index rows: {', '.join(fixed)}")
    for p in problems:
        print(p)
    print(f"plans checked: {len(known)}; problems: {len(problems)}")
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
