#!/usr/bin/env python3
"""Deterministic helper of the knowledge tiers (plan 084) for the daily-knowledge-distill routine.

Usage:
  python ai/tools/Get-KnowledgeCandidates.py                 # inbox entries of every tier + similar existing cards (JSON)
  python ai/tools/Get-KnowledgeCandidates.py --check         # cards whose evidence paths no longer exist (JSON)
  python ai/tools/Get-KnowledgeCandidates.py --write-index   # regenerate INDEX.md of every tier from the cards

Tiers: general = <knowledgeDir>/ ; project = <docsDir>/<repo lower>/knowledge/ for each repo of ai/project.json,
plus <docsDir>/overview/knowledge/. Cards are '## K-<topic>-NNN · Title' blocks in <topic>.md files; inbox
entries are '## KI-YYYYMMDD-NNN' blocks in inbox.md. It only reads, counts and formats; judging, merging and
writing cards stays with the routine.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
import plans  # noqa: E402

CARD_RE = re.compile(r"(?m)^## (K-[a-z0-9-]+-\d{3})\s*·\s*(.+)$")
INBOX_RE = re.compile(r"(?m)^## (KI-\d{8}-\d{3})\s*$")
FIELD_RE = re.compile(r"(?m)^-\s*([^:\n]+):\s*(.*)$")
SKIP_FILES = {"inbox.md", "INDEX.md", "README.md", "CHANGELOG.md"}
WORD_RE = re.compile(r"[\w]{4,}", re.UNICODE)


def tiers(root, cfg):
    paths = cfg["paths"]
    out = [("general", "-", os.path.join(root, paths.get("knowledgeDir", "knowledge")))]
    for name in list(cfg.get("repos", [])) + ["overview"]:
        out.append(("project", name, os.path.join(root, paths["docsDir"], name.lower(), "knowledge")))
    return out


def blocks(text, head_re):
    marks = list(head_re.finditer(text))
    for i, m in enumerate(marks):
        end = marks[i + 1].start() if i + 1 < len(marks) else len(text)
        body = text[m.start():end]
        nxt = re.search(r"(?m)^#{1,2} (?!K-|KI-)", body[3:])
        if nxt:
            body = body[: nxt.start() + 3]
        yield m, body


def fields(body):
    return {k.strip(): v.strip() for k, v in FIELD_RE.findall(body)}


def cards_of(directory):
    out = []
    if not os.path.isdir(directory):
        return out
    for name in sorted(os.listdir(directory)):
        if not name.endswith(".md") or name in SKIP_FILES:
            continue
        text = plans.read(os.path.join(directory, name))
        for m, body in blocks(text, CARD_RE):
            f = fields(body)
            out.append({"id": m.group(1), "title": m.group(2).strip(), "file": name, "fields": f, "body": body})
    return out


def words(text):
    return {w.lower() for w in WORD_RE.findall(text or "")}


def similar(entry_text, cards, limit=3):
    a = words(entry_text)
    scored = []
    for c in cards:
        b = words(c["title"] + " " + c["fields"].get("Điều cần biết", ""))
        if a and b:
            score = len(a & b) / len(a | b)
            if score >= 0.2:
                scored.append((round(score, 2), c["id"], c["file"]))
    scored.sort(reverse=True)
    return [{"id": i, "file": f, "score": s} for s, i, f in scored[:limit]]


def evidence_paths(text):
    for token in re.findall(r"`([^`]+)`", text or ""):
        token = token.strip()
        if "://" in token or "/" not in token.replace("\\", "/"):
            continue
        path = re.sub(r":\d+(-\d+)?$", "", token)
        if re.search(r"\.[A-Za-z0-9]{1,6}$", path) or path.endswith("/"):
            yield token, path


def cmd_list(root, cfg):
    result = []
    for tier, repo, directory in tiers(root, cfg):
        inbox = os.path.join(directory, "inbox.md")
        if not os.path.isfile(inbox):
            continue
        cards = cards_of(directory)
        if tier == "project":  # a project fact may already be general knowledge
            cards = cards + cards_of(tiers(root, cfg)[0][2])
        for m, body in blocks(plans.read(inbox), INBOX_RE):
            f = fields(body)
            result.append({"id": m.group(1), "tier": tier, "repo": repo,
                           "inbox": os.path.relpath(inbox, root).replace("\\", "/"),
                           "entry": f, "similarCards": similar(f.get("Fact", "") + " " + f.get("When", ""), cards)})
    counts = {}
    for tier, repo, directory in tiers(root, cfg):
        n = len(cards_of(directory))
        if n:
            counts[f"{tier}:{repo}"] = n
    print(json.dumps({"inbox": result, "cardCounts": counts}, ensure_ascii=False, indent=1))


def cmd_check(root, cfg):
    stale = []
    for tier, repo, directory in tiers(root, cfg):
        for c in cards_of(directory):
            missing = [tok for tok, path in evidence_paths(c["fields"].get("Bằng chứng", ""))
                       if not os.path.exists(os.path.join(root, path))]
            if missing:
                stale.append({"id": c["id"], "tier": tier, "repo": repo,
                              "file": os.path.relpath(os.path.join(directory, c["file"]), root).replace("\\", "/"),
                              "missing": missing})
    print(json.dumps({"stale": stale}, ensure_ascii=False, indent=1))


def cmd_index(root, cfg):
    written = []
    for tier, repo, directory in tiers(root, cfg):
        cards = cards_of(directory)
        if not cards and not os.path.isdir(directory):
            continue
        label = "kiến thức tổng quát" if tier == "general" else f"kiến thức dự án {repo}"
        lines = [f"# Knowledge index: {label}", "",
                 "<!-- generated-by: ai/tools/Get-KnowledgeCandidates.py --write-index; không sửa tay -->", "",
                 "Mỗi thẻ một dòng: chỉ mở file chủ đề của thẻ liên quan đến việc đang làm.", ""]
        current = None
        for c in sorted(cards, key=lambda x: (x["file"], x["id"])):
            if c["file"] != current:
                current = c["file"]
                lines += ["", f"## [{current[:-3]}]({current})", ""]
            when = c["fields"].get("Khi nào dùng", "")
            trust = c["fields"].get("Độ tin cậy", "")
            flag = "" if trust.startswith("đã xác minh") or not trust else f" _({trust})_"
            lines.append(f"- `{c['id']}` {c['title']}" + (f": {when}" if when else "") + flag)
        if not cards:
            lines.append("_Chưa có thẻ._")
        os.makedirs(directory, exist_ok=True)
        path = os.path.join(directory, "INDEX.md")
        text = "\n".join(lines).replace("\n\n\n", "\n\n") + "\n"
        old = plans.read(path) if os.path.isfile(path) else None
        if old != text:
            with open(path, "w", encoding="utf-8", newline="\n") as fh:
                fh.write(text)
            written.append(os.path.relpath(path, root).replace("\\", "/"))
    print(json.dumps({"written": written}, ensure_ascii=False))


def main():
    root = plans.repo_root()
    cfg = plans.load_config(root)
    if "--check" in sys.argv:
        cmd_check(root, cfg)
    elif "--write-index" in sys.argv:
        cmd_index(root, cfg)
    else:
        cmd_list(root, cfg)


if __name__ == "__main__":
    main()
