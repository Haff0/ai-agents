"""Finish a freshly generated EF Core 'Baseline' migration for the local fast-build worktree.

Used by the `fast-build` skill (ai-project/skills/fast-build/SKILL.md) right after
`dotnet ef migrations add Baseline ...` for one DbContext.

Usage:
    python Set-EfBaseline.py <entities-project-dir> <migrations-subdir> <new-id-prefix>

    <entities-project-dir>  folder of Entities.csproj, for example BoApi/Entities
    <migrations-subdir>     'CustomerDb', 'TransactionDb', ... or '' for the Migrations root
    <new-id-prefix>         14 digits, for example 20261023000000 (must sort after the last old migration)

What it does:
  1. Moves the model snapshot next to the baseline. When no snapshot exists yet, EF writes it to
     <project>/Entities/Migrations/<sub>/ (namespace-derived path) instead of <project>/Migrations/<sub>/.
  2. Renames <timestamp>_Baseline(.Designer).cs to <new-id-prefix>_Baseline(.Designer).cs and fixes the
     [Migration("...")] id in the Designer file.
  3. Replaces Up() and Down() with empty bodies. The baseline stands for a schema that the removed
     migrations already created, so it must not create anything.
  4. Removes the stray <project>/Entities folder when it is empty.
"""
import os
import re
import shutil
import sys

if len(sys.argv) != 4:
    raise SystemExit(__doc__)

proj, sub, new_ts = sys.argv[1], sys.argv[2], sys.argv[3]
if not re.fullmatch(r"\d{14}", new_ts):
    raise SystemExit("new-id-prefix must be 14 digits")

mig_dir = os.path.join(proj, "Migrations", sub) if sub else os.path.join(proj, "Migrations")

# 1. snapshot
stray_root = os.path.join(proj, "Entities")
stray_dir = os.path.join(stray_root, "Migrations", sub) if sub else os.path.join(stray_root, "Migrations")
if os.path.isdir(stray_dir):
    for name in os.listdir(stray_dir):
        if name.endswith("ModelSnapshot.cs"):
            dst = os.path.join(mig_dir, name)
            if os.path.exists(dst):
                os.remove(dst)
            shutil.move(os.path.join(stray_dir, name), dst)
            print("moved snapshot", name)

# 2. rename the generated baseline files
old_ts = None
for name in os.listdir(mig_dir):
    m = re.match(r"^(\d{14})_Baseline(\.Designer)?\.cs$", name)
    if m:
        old_ts = m.group(1)
        break
if old_ts is None:
    raise SystemExit("no generated Baseline found in " + mig_dir)

old_id, new_id = old_ts + "_Baseline", new_ts + "_Baseline"
if old_id != new_id:
    for suffix in (".cs", ".Designer.cs"):
        os.replace(os.path.join(mig_dir, old_id + suffix), os.path.join(mig_dir, new_id + suffix))

designer = os.path.join(mig_dir, new_id + ".Designer.cs")
text = open(designer, "rb").read().decode("utf-8-sig")
attribute_old = '[Migration("' + old_id + '")]'
if attribute_old not in text and ('[Migration("' + new_id + '")]') not in text:
    raise SystemExit("[Migration] attribute not found in " + designer)
text = text.replace(attribute_old, '[Migration("' + new_id + '")]')
open(designer, "wb").write(("﻿" + text).encode("utf-8"))

# 3. empty Up/Down
main = os.path.join(mig_dir, new_id + ".cs")
text = open(main, "rb").read().decode("utf-8-sig")
ns = re.search(r"^namespace\s+([\w.]+)", text, re.M).group(1)
nl = "\r\n" if "\r\n" in text else "\n"
body = f"""using Microsoft.EntityFrameworkCore.Migrations;

namespace {ns}
{{
    // Local fast-build baseline. It stands for the schema that the older migrations already created,
    // so Up and Down are empty on purpose. Never push this branch.
    public partial class Baseline : Migration
    {{
        protected override void Up(MigrationBuilder migrationBuilder)
        {{
        }}

        protected override void Down(MigrationBuilder migrationBuilder)
        {{
        }}
    }}
}}
""".replace("\n", nl)
open(main, "wb").write(("﻿" + body).encode("utf-8"))

# 4. remove the stray folder when empty
if os.path.isdir(stray_root):
    for root, dirs, files in os.walk(stray_root, topdown=False):
        if not files and not os.listdir(root):
            os.rmdir(root)
    if os.path.isdir(stray_root):
        print("stray folder not empty:", stray_root)

print("baseline", new_id, "in", mig_dir, "files:", sorted(os.listdir(mig_dir)))
