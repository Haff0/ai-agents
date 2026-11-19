#!/usr/bin/env python3
"""Mechanical pre-review of one work package result (the automatic checks of the package-reviewer skill).

Usage:
  python ai/tools/Test-WorkPackageResult.py --package <pkg.md> --run <.ai-run dir> [--schema director/result.schema.json]

Checks, in order (stops being useful at the first failures, but reports all it can):
  1. result.json is valid against the schema (jsonschema if installed, otherwise a built-in subset validator);
  2. package_id in result.json matches the package id;
  3. every files_changed path and every file in changes.patch ('+++ b/...') matches a files_scope glob;
  4. files_changed and the patch list the same files;
  5. every acceptance item has non-empty evidence; completed results have no unmet acceptance or failed verification.
Prints JSON {ok, problems}; exit 1 when problems exist. A pass means "ready for the semantic review", never "accepted".
"""
import fnmatch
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


def glob_match(path, glob):
    path, glob = path.replace("\\", "/"), glob.replace("\\", "/")
    rx = re.escape(glob).replace(r"\*\*/", "(?:.*/)?").replace(r"\*\*", ".*").replace(r"\*", "[^/]*").replace(r"\?", "[^/]")
    return re.fullmatch(rx, path) is not None or fnmatch.fnmatch(path, glob)


def type_ok(v, t):
    return {"object": isinstance(v, dict), "array": isinstance(v, list), "string": isinstance(v, str),
            "integer": isinstance(v, int) and not isinstance(v, bool), "boolean": isinstance(v, bool),
            "number": isinstance(v, (int, float)) and not isinstance(v, bool)}.get(t, True)


def validate(v, s, path="$"):
    errs = []
    if "const" in s and v != s["const"]:
        errs.append(f"{path}: must be {s['const']!r}")
    if "enum" in s and v not in s["enum"]:
        errs.append(f"{path}: {v!r} not in {s['enum']}")
    t = s.get("type")
    if t and not type_ok(v, t):
        return errs + [f"{path}: expected {t}"]
    if isinstance(v, str):
        if len(v) < s.get("minLength", 0):
            errs.append(f"{path}: shorter than {s['minLength']}")
        if "maxLength" in s and len(v) > s["maxLength"]:
            errs.append(f"{path}: longer than {s['maxLength']}")
        if "pattern" in s and not re.search(s["pattern"], v):
            errs.append(f"{path}: does not match {s['pattern']}")
    if isinstance(v, (int, float)) and not isinstance(v, bool) and "minimum" in s and v < s["minimum"]:
        errs.append(f"{path}: below {s['minimum']}")
    if isinstance(v, dict):
        for r in s.get("required", []):
            if r not in v:
                errs.append(f"{path}: missing required '{r}'")
        props = s.get("properties", {})
        if s.get("additionalProperties") is False:
            for k in v:
                if k not in props:
                    errs.append(f"{path}: unexpected property '{k}'")
        for k, sub in props.items():
            if k in v:
                errs += validate(v[k], sub, f"{path}.{k}")
    if isinstance(v, list):
        if len(v) < s.get("minItems", 0):
            errs.append(f"{path}: fewer than {s['minItems']} items")
        if "items" in s:
            for i, it in enumerate(v):
                errs += validate(it, s["items"], f"{path}[{i}]")
    for rule in s.get("allOf", []):
        cond = rule.get("if")
        if cond is None or not validate(v, cond, path):
            if "then" in rule:
                errs += validate(v, rule["then"], path)
    return errs


def main():
    a = sys.argv[1:]
    def opt(name, default=None):
        return a[a.index(name) + 1] if name in a else default
    pkg, run = opt("--package"), opt("--run")
    if not pkg or not run:
        raise SystemExit(__doc__)
    schema_path = opt("--schema", os.path.join("director", "result.schema.json"))
    problems = []

    fm = _twp.front_matter(open(pkg, encoding="utf-8-sig").read())
    scope = fm.get("files_scope", []) or []
    try:
        result = json.load(open(os.path.join(run, "result.json"), encoding="utf-8-sig"))
    except Exception as exc:  # noqa: BLE001
        print(json.dumps({"ok": False, "problems": [f"result.json unreadable: {exc}"]}))
        sys.exit(1)
    schema = json.load(open(schema_path, encoding="utf-8-sig"))
    try:
        import jsonschema  # type: ignore
        problems += [f"schema: {e.message} at {'/'.join(map(str, e.path))}" for e in jsonschema.Draft202012Validator(schema).iter_errors(result)]
    except ImportError:
        problems += ["schema: " + e for e in validate(result, schema)]

    if fm.get("id") and result.get("package_id") != fm["id"]:
        problems.append(f"package_id {result.get('package_id')!r} != package id {fm['id']!r}")

    changed = [f.get("path", "") for f in result.get("files_changed", []) if isinstance(f, dict)]
    patch_files = []
    patch = os.path.join(run, "changes.patch")
    if os.path.isfile(patch):
        patch_files = sorted(set(re.findall(r"^\+\+\+ b/(.+)$", open(patch, encoding="utf-8", errors="replace").read(), re.MULTILINE)))
    else:
        problems.append("changes.patch missing")
    for p in sorted(set(changed) | set(patch_files)):
        if not any(glob_match(p, g) for g in scope):
            problems.append(f"outside files_scope: {p}")
    if patch_files and set(changed) != set(patch_files):
        problems.append(f"files_changed vs patch differ: only in result {sorted(set(changed) - set(patch_files))}, only in patch {sorted(set(patch_files) - set(changed))}")

    for i, item in enumerate(result.get("acceptance", [])):
        if isinstance(item, dict) and not str(item.get("evidence", "")).strip():
            problems.append(f"acceptance[{i}] has empty evidence")
    if result.get("status") == "completed":
        problems += [f"completed but acceptance unmet: {x.get('criterion')}" for x in result.get("acceptance", []) if isinstance(x, dict) and not x.get("met")]
        problems += [f"completed but verification failed: {x.get('command')}" for x in result.get("verification", []) if isinstance(x, dict) and not x.get("passed")]

    print(json.dumps({"ok": not problems, "problems": problems}, ensure_ascii=False, indent=1))
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
