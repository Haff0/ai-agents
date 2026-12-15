"""Save the rendered UI of web pages as one MHTML file each (page + CSS + images + fonts).

Uses the installed Microsoft Edge through Playwright (Python). Nothing else is written
except the page files. Open the .mhtml file with Edge (double-click) to see the page offline.

Usage (from the workspace root):
    python ai/tools/web-capture/save_html.py --url <url> [--url <url2> ...]
           [--out <dir>] [--profile <name>] [--headless] [--wait-ms <n>]

--profile  reuse a login profile created by capture.mjs --mode login (kept under .ai-run/, gitignored)
--out      default: .ai-run/web-capture/html
--wait-ms  extra wait after load so client-side JavaScript can render (default 2000)
"""

import argparse
import re
import sys
import time
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlparse

from playwright.sync_api import sync_playwright

WORKSPACE_ROOT = Path(__file__).resolve().parents[3]
RUN_ROOT = WORKSPACE_ROOT / ".ai-run" / "web-capture"


def file_name_for(url: str) -> str:
    parsed = urlparse(url)
    path = "" if parsed.path in ("", "/") else parsed.path
    safe_path = "_".join(part for part in re.split(r"[^A-Za-z0-9._-]+", path) if part)
    stamp = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H-%M-%S-%fZ")[:-4] + "Z"
    host = parsed.hostname or "page"
    return f"{host}{'_' + safe_path if safe_path else ''}-{stamp}.mhtml"


def parse_args(argv):
    parser = argparse.ArgumentParser(description="Save rendered page UI as MHTML.")
    parser.add_argument("--url", action="append", required=True, help="page URL (repeat for more pages)")
    parser.add_argument("--out", default=str(RUN_ROOT / "html"), help="output folder")
    parser.add_argument("--profile", default=None, help="login profile name from capture.mjs")
    parser.add_argument("--headless", action="store_true", help="run without a visible window")
    parser.add_argument("--wait-ms", type=int, default=2000, help="extra wait after load, in ms")
    return parser.parse_args(argv)


def save_pages(args) -> int:
    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    profile_dir = RUN_ROOT / "profiles" / (args.profile or "html-anon")
    profile_dir.mkdir(parents=True, exist_ok=True)

    failed = 0
    with sync_playwright() as p:
        context = p.chromium.launch_persistent_context(
            str(profile_dir),
            channel="msedge",
            headless=args.headless,
            viewport={"width": 1600, "height": 1000} if args.headless else None,
        )
        try:
            page = context.pages[0] if context.pages else context.new_page()
            for url in args.url:
                try:
                    page.goto(url, wait_until="load", timeout=90_000)
                    time.sleep(args.wait_ms / 1000)
                    cdp = context.new_cdp_session(page)
                    data = cdp.send("Page.captureSnapshot", {"format": "mhtml"})["data"]
                    cdp.detach()
                    target = out_dir / file_name_for(page.url)
                    target.write_text(data, encoding="utf-8")
                    print(f"[saved] {target} ({target.stat().st_size} bytes)")
                except Exception as exc:  # keep going with the other URLs
                    failed += 1
                    print(f"[failed] {url}: {exc}", file=sys.stderr)
        finally:
            context.close()
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(save_pages(parse_args(sys.argv[1:])))
