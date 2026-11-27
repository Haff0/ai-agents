#!/usr/bin/env python3
"""Claude hook that runs the read-only helper scripts automatically, so no AI has to remember them.

Registered in .claude/settings.json:
  UserPromptSubmit            -> `auto-scripts-hook.py prompt`
  PostToolUse (Edit|Write)    -> `auto-scripts-hook.py post-edit`

prompt     When the user's message names a plan (`plan 058`, `058-cost-forecast...`), inject the output of
           ai/tools/Get-PlanDigest.py (status, dependency statuses, phases, DoD) plus whether the task log exists
           (and the exact command to create it), as additional context. At most two plans, output capped.
post-edit  After an edit under <plans-dir>/<group>/NNN-*/: run ai/tools/Check-PlanIndex.py and report only the
           problems that mention that plan (old drift on other plans stays silent).
           After an edit to a task log.md: run ai/tools/Test-LogLinks.ps1 on that file and report broken links.

It only reads and reports (never writes, commits or pushes). Fail-open: any error exits 0 with no output, so a
broken helper can never block the session. Disable with AI_AUTO_SCRIPTS=0.
"""
import json
import os
import re
import subprocess
import sys

MAX_CONTEXT = 6000
MAX_PER_PLAN = 2800
TIMEOUT = 25


def out_context(event, text):
    print(json.dumps({"hookSpecificOutput": {"hookEventName": event, "additionalContext": text[:MAX_CONTEXT]}}, ensure_ascii=False))


def git_root(start):
    d = start if os.path.isdir(start) else os.path.dirname(start)
    while d and not os.path.isdir(d):
        d = os.path.dirname(d)
    # The nearest folder with a .git entry; no git process is needed for this.
    while d:
        if os.path.exists(os.path.join(d, ".git")):
            return d.replace("\\", "/")
        parent = os.path.dirname(d)
        if parent == d:
            return None
        d = parent
    return None


def run(cmd, cwd):
    r = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=TIMEOUT)
    return r.returncode, (r.stdout or "") + (r.stderr or "")


def load_cfg(root):
    with open(os.path.join(root, "ai", "project.json"), encoding="utf-8") as fh:
        return json.load(fh)


def plan_refs(prompt):
    ids = []
    for m in re.finditer(r"(?i)\bplan\s*(?:#|số\s*|so\s*)?(\d{3})(?!\d)", prompt):
        ids.append(m.group(1))
    for m in re.finditer(r"(?<![\w/])(\d{3}-[a-z][a-z0-9-]{2,})", prompt):
        ids.append(m.group(1))
    seen, uniq = set(), []
    for i in ids:
        if i not in seen:
            seen.add(i)
            uniq.append(i)
    return uniq[:2]


def mode_prompt(payload):
    prompt = payload.get("prompt") or ""
    refs = plan_refs(prompt)
    if not refs:
        return
    root = git_root(payload.get("cwd") or os.getcwd())
    if not root or not os.path.isfile(os.path.join(root, "ai", "tools", "Get-PlanDigest.py")):
        return
    cfg = load_cfg(root)
    parts = []
    for ref in refs:
        code, text = run([sys.executable, os.path.join(root, "ai", "tools", "Get-PlanDigest.py"), ref, "--open-dod", "6", "--compact"], root)
        if code != 0:
            continue  # not a plan (or ambiguous): stay silent
        try:
            pid = json.loads(text)["id"]
        except Exception:  # noqa: BLE001
            continue
        log = os.path.join(root, cfg["paths"]["planTasksDir"], f"jt-{cfg['project']}", pid, "log.md")
        if os.path.isfile(log):
            log_note = f"Task log exists: {os.path.relpath(log, root).replace(os.sep, '/')} (append to it)."
        else:
            log_note = f"No task log yet. Create it with: pwsh ai/tools/New-TaskLog.ps1 -Source plan -Id {pid} -Title \"<title>\" -Request \"<request>\""
        parts.append(f"[auto: Get-PlanDigest.py {ref}] Use this instead of re-reading the plan header and dependency plans.\n{text.strip()}\n{log_note}")
    if parts:
        out_context("UserPromptSubmit", "\n\n".join(parts))


def mode_post_edit(payload):
    fp = (payload.get("tool_input") or {}).get("file_path")
    if not fp or not fp.lower().endswith(".md"):
        return
    fp = os.path.abspath(fp)
    root = git_root(fp)
    if not root:
        return
    cfg = load_cfg(root)
    rel = os.path.relpath(fp, root).replace(os.sep, "/")
    plans_dir = cfg["paths"]["plansDir"]
    msgs = []

    m = re.match(rf"^{re.escape(plans_dir)}/(?:done-verified/|done-unverified/|not-done/)?((\d{{3}})-[^/]+)/", rel)
    if m and os.path.isfile(os.path.join(root, "ai", "tools", "Check-PlanIndex.py")):
        num = m.group(2)
        _, text = run([sys.executable, os.path.join(root, "ai", "tools", "Check-PlanIndex.py")], root)
        mine = [l for l in text.splitlines() if re.search(rf"(?<!\d){num}(?!\d)", l) and not l.startswith("plans checked")]
        if mine:
            msgs.append("[auto: Check-PlanIndex.py] Index/overview drift for this plan (fix with `python ai/tools/Check-PlanIndex.py --fix` for link/status rows, or by hand):\n" + "\n".join(mine))

    log_roots = (cfg["paths"]["planTasksDir"] + "/", cfg["paths"]["jiraTasksDir"] + "/")
    if rel.startswith(log_roots) and os.path.basename(rel) == "log.md":
        script = os.path.join(root, "ai", "tools", "Test-LogLinks.ps1")
        if os.path.isfile(script):
            for shell in ("pwsh", "powershell"):
                try:
                    code, text = run([shell, "-NoProfile", "-File", script, "-Path", fp], root)
                except FileNotFoundError:
                    continue
                if code != 0:
                    msgs.append("[auto: Test-LogLinks.ps1] Broken links in the task log you just edited:\n" + text.strip())
                break

    if msgs:
        out_context("PostToolUse", "\n\n".join(msgs))


def main():
    if os.environ.get("AI_AUTO_SCRIPTS") == "0" or len(sys.argv) < 2:
        return
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    raw = sys.stdin.buffer.read().decode("utf-8", errors="replace")
    payload = json.loads(raw) if raw.strip() else {}
    {"prompt": mode_prompt, "post-edit": mode_post_edit}.get(sys.argv[1], lambda p: None)(payload)


if __name__ == "__main__":
    try:
        main()
    except Exception:  # noqa: BLE001  fail-open: never block the session
        pass
    sys.exit(0)
