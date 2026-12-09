"""Recaptures the docs screenshots that show Mail and Notes (docs/screenshots and docs/screenshots/mail-ui).

Uses the app's own snapshot mode with sample data (--demo, a throwaway data folder; 01 uses an empty throwaway --home)
at 1440x860 and 200 % with a fixed clock, so every run draws the same pictures. The WebView2 parts (message body, Notes
editor) are taken with WebView2's own capture, so the window does not have to be in front. Review every picture before
committing it.

    python -I scripts/capture_docs_screenshots.py [path\\to\\HeyGenda.exe] [--out folder]   # default: docs/screenshots
"""

from __future__ import annotations

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FIXTURES = ROOT / "tests" / "HeyGenda.Tests" / "Fixtures" / "Mail"
CLOCK = "2026-11-15T11:00:00+01:00"
BASE = ["--width=1440", "--height=860", "--scale=2", f"--clock={CLOCK}"]
DEMO = ["--demo", "--features=todo,mail,notes"]
MAIL = [*DEMO, "--open=Mail"]

# name -> arguments (relative to the output folder)
SHOTS: dict[str, list[str]] = {
    "mail-light.png": [*MAIL, "--theme=light"],
    "mail-dark.png": [*MAIL, "--theme=dark"],
    "notes.png": [*DEMO, "--open=Notes", "--theme=light"],
    "mail-ui/01-no-account.png": ["--features=mail", "--open=Mail", "--theme=light"],  # empty --home added below
    "mail-ui/02-two-accounts-unified-dark.png": [*MAIL, "--theme=dark"],
    "mail-ui/03-two-accounts-unified-light.png": [*MAIL, "--theme=light"],
    "mail-ui/04-ten-accounts-sync-states.png": [*MAIL, "--demo-accounts=10", "--theme=light"],
    "mail-ui/05-fifteen-accounts.png": [*MAIL, "--demo-accounts=15", "--theme=light"],
    "mail-ui/06-account-folder.png": [*MAIL, "--account=Work", "--theme=light"],
    "mail-ui/07-html-cid-remote-blocked.png": [*DEMO, f"--open-eml={FIXTURES / 'M05-remote-images.eml'}", "--theme=light"],
    "mail-ui/08-plain-text-reader-details.png": [*DEMO, f"--open-eml={FIXTURES / 'M01-plain-long-url.eml'}", "--reader-details", "--theme=light"],
    "mail-ui/09-search-all.png": [*MAIL, "--search-scope=All", "--search=handoff", "--theme=light"],
    "mail-ui/10-search-all-mail.png": [*MAIL, "--search-scope=AllMail", "--search=report", "--theme=light"],
    "mail-ui/11-compact-1024.png": [*MAIL, "--theme=light", "--width=1024", "--height=768"],
    "mail-ui/12-filters-advanced.png": [*MAIL, "--mail-filter=unread,attachments", "--theme=light"],
    "mail-ui/13-filter-dialog.png": [*MAIL, "--dialog=filters", "--theme=light"],
    "mail-ui/14-date-groups-snippets.png": [*MAIL, "--group=date", "--density=comfortable", "--theme=light"],
    "mail-ui/15-high-contrast.png": [*MAIL, "--high-contrast", "--theme=light"],
    "mail-ui/16-conversations-cc.png": [*MAIL, "--group=conversations", "--reader-details", "--theme=light"],
}


def find_exe(argv: list[str]) -> Path:
    if argv:
        return Path(argv[0]).resolve()
    found = sorted((ROOT / "src" / "HeyGenda.App" / "bin").rglob("HeyGenda.exe"), key=lambda p: p.stat().st_mtime, reverse=True)
    if not found:
        raise SystemExit("no HeyGenda.exe: build first (dotnet build HeyGenda.slnx -c Release)")
    return found[0]


def main(argv: list[str]) -> int:
    out = ROOT / "docs" / "screenshots"
    if "--out" in argv:
        i = argv.index("--out")
        out = Path(argv[i + 1]).resolve()
        argv = argv[:i] + argv[i + 2:]
    exe = find_exe(argv)
    work = Path(tempfile.mkdtemp(prefix="heygenda-docs-shots-"))
    failed = []
    for name, extra in SHOTS.items():
        png = out / name
        png.parent.mkdir(parents=True, exist_ok=True)
        png.unlink(missing_ok=True)
        args = [str(exe), *extra, *BASE]  # the first of an option wins (11 sets its own size)
        if "--demo" not in extra:
            args.insert(1, f"--home={work / png.stem}")
        args += [f"--snapshot={png}", "--exit"]
        try:
            subprocess.run(args, timeout=180, check=False)
        except subprocess.TimeoutExpired:
            failed.append(f"{name}: timed out")
            continue
        for extra_file in (Path(str(png) + ".txt"), Path(str(png) + ".a11y.txt")):
            extra_file.unlink(missing_ok=True)  # reports are for the gate, not the docs
        print(("ok   " if png.exists() else "FAIL ") + name, flush=True)
        if not png.exists():
            failed.append(f"{name}: no picture")
    shutil.rmtree(work, ignore_errors=True)
    for f in failed:
        print("FAIL " + f)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
