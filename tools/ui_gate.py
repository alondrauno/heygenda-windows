"""UI quality gate screens for Windows (AL1-SPEC-0014 §10-§12; heygenda-strategy quality/TEST-MATRIX.md).

Runs the built app's own snapshot mode (--snapshot) in a throwaway --home folder per run, with the shared synthetic
dataset imported through the app's Tasks → Import validation (--import-todo) and the clock fixed to the dataset's day
(--clock), for every screen x theme x window size (100, 125 and 150 %), five screens at 175 and 200 %, and the
screens under the colors of two Windows contrast themes:

- the geometry report (<png>.txt, Shell/GeometryCheck: header and toolbar heights, insets, overflow, overlaps) has no
  FAIL line;
- under a contrast theme, the report says so and every pixel is one of the theme's colors or a blend of two;
- the accessibility report (<png>.a11y.txt, Shell/AccessibilityCheck: spoken names, 24x24 targets, nothing cut at the
  window's side) has no problem;
- with A1_VISUAL=1 (CI job ui-visual on the fixed windows-latest image), the 100 % pictures are compared with the
  reviewed baselines in tests/ui-baselines/ (a pixel differs when a channel moves by more than 24; at most 0.1 %).

    python -I tools/ui_gate.py [path\\to\\HeyGenda.exe]     # pictures and reports in artifacts/ui-gate/
"""

from __future__ import annotations

import datetime as dt
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import uuid
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "artifacts" / "ui-gate"
BASELINES = ROOT / "tests" / "ui-baselines"
DATASET = ROOT / "tests" / "ui-dataset.json"
TODAY = dt.date(2026, 11, 30)
CLOCK = "2026-11-30T10:00:00+01:00"
SIZES = {"compact": (1024, 640, "1"), "laptop": (1366, 768, "1.25"), "desktop": (1920, 1080, "1.5")}
VISUAL_SIZE = "compact"  # baselines at 100 % (the larger sizes are checked for geometry and accessibility)
# 175 and 200 % display scaling (Mail UI spec T02/T22, BL-011), at what a full-screen window has at that scale (a
# 1920x1080 screen at 175 %, a 2560x1440 one at 200 %), one theme each, for the screens with the densest layout.
SCALED = {"scale175": (1097, 617, "1.75", "light"), "scale200": (1280, 720, "2", "dark")}
SCALED_SCREENS = ("myday", "task", "mail", "notes", "settings")
# Windows contrast themes (Mail UI spec T02, BL-011): each screen under that theme's colors (--high-contrast=<name>,
# the machine's settings are not changed; CI also runs a real contrast theme, scripts/contrast-theme-check.ps1). Every
# pixel must be one of the theme's colors or a blend of two of them (anti-aliased edges): any other color is something
# that does not follow the user's contrast theme.
CONTRAST = {
    "aquatic": ("dark", ("#202020", "#FFFFFF", "#8EE3F0", "#263B50", "#75E9FC")),
    "desert": ("light", ("#FFFAEF", "#3D3D3D", "#903909", "#FFF5E3", "#1C5E75")),
}
CONTRAST_SCREENS = {"aquatic": None, "desert": ("myday", "task", "mail", "notes", "settings")}  # None: every screen
CONTRAST_TOLERANCE = 20  # distance (0-255 per channel) from the nearest blend of two theme colors
CONTRAST_MAX_OTHER = 0.001  # share of pixels allowed off the theme's colors
CONTRAST_MAX_BLENDED = 0.08  # share of pixels that are blends (anti-aliased edges) rather than a theme color itself
CONTRAST_MAX_FILL = 0.01  # share of pixels one blended color may cover (more is an area, not an edge)
# What each snapshot's report must say it shows (workspace, To-do view, open task), so a wrong option cannot pass as
# the right screen.
EXPECT = {
    "myday": {"workspace": "To-do", "view": "smart:MyDay"},
    "planned": {"workspace": "To-do", "view": "smart:Planned"},
    "list": {"workspace": "To-do", "view": "list:"},
    "task": {"workspace": "To-do", "view": "list:", "detail": "Make a packing list"},
    "myday-all": {"workspace": "To-do", "view": "smart:MyDay"},
    "mail": {"workspace": "Mail"},
    "notes": {"workspace": "Notes"},
    "calendar": {"workspace": "Calendar"},
}
SCREENS = {
    "myday": ["--open=To-do", "--select=smart:MyDay"],
    "planned": ["--open=To-do", "--select=smart:Planned"],
    "list": ["--open=To-do", "--select=list-name:Summer vacation"],
    "task": ["--open=To-do", "--select=list-name:Summer vacation", "--detail=Make a packing list"],
    # A new profile is To-do only (Todo-first desktop spec): screens of the optional modules turn them on for the run.
    # The same My Day with every module on (Todo-first desktop spec T22: To-do only and all modules), and Mail without
    # an account (its geometry at 100, 125 and 150 %).
    "myday-all": ["--features=mail,notes", "--open=To-do", "--select=smart:MyDay"],
    "mail": ["--features=mail,notes", "--open=Mail"],
    "notes": ["--features=mail,notes", "--open=Notes"],
    "calendar": ["--features=mail,notes", "--open=Calendar"],
    "settings": ["--open=To-do", "--dialog=settings"],  # opens on Settings > Features
}


def todo_document() -> dict:
    """The dataset as an Hey Genda to-do export (the format Tasks → Import reads), with fixed ids and times."""
    data = json.loads(DATASET.read_text(encoding="utf-8"))
    counter = iter(range(1, 10_000))
    start = dt.datetime(2026, 11, 30, 8, 0, tzinfo=dt.timezone.utc)

    def stamp() -> str:
        return (start + dt.timedelta(seconds=next(counter))).isoformat().replace("+00:00", "Z")

    def ident() -> str:
        return uuid.uuid5(uuid.NAMESPACE_URL, f"heygenda-ui-gate/{next(counter)}").hex

    def day(n: int) -> str:
        return (TODAY + dt.timedelta(days=n)).isoformat()

    def task(t: dict, list_id: str, my_day: bool, position: int) -> dict:
        created = stamp()
        out = {"id": ident(), "listId": list_id, "title": t["title"], "notes": "", "completed": bool(t.get("done")),
               "important": bool(t.get("important")), "position": position, "createdUtc": created, "modifiedUtc": created,
               "subtasks": [{"id": ident(), "title": s, "completed": False} for s in t.get("steps", [])],
               "reminders": [], "attachments": []}
        if t.get("done"):
            out["completedUtc"] = created
        if "due" in t:
            out["dueDate"] = day(t["due"])
        elif t.get("repeat"):
            out["dueDate"] = day(0)  # as the app does: choosing Repeat on a task without a date makes it due today
        if my_day:
            out["myDayDate"] = day(0)
        if t.get("repeat") == "weekly":
            out["recurrence"] = {"frequency": "Weekly", "interval": 1, "daysOfWeek": []}
        return out

    lists, tasks = [], []
    for i, l in enumerate(data["lists"]):
        entry = {"id": ident(), "name": l["name"], "position": i, "createdUtc": stamp()}
        lists.append(entry)
        tasks += [task(t, entry["id"], False, j) for j, t in enumerate(l["tasks"])]
    for j, t in enumerate(data["myDay"]):
        list_id = next(l["id"] for l in lists if l["name"] == t["list"]) if t.get("list") else ""
        tasks.append(task(t, list_id, True, 100 + j))
    return {"format": "alondra1-todo", "version": 1, "exportedUtc": stamp(), "groups": [], "lists": lists, "tasks": tasks, "history": []}


def read_png(path: Path) -> tuple[int, int, bytes]:
    """Width, height and RGBA bytes of an 8-bit RGB or RGBA, non-interlaced PNG (what the app's snapshot writes)."""
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{path} is not a PNG")
    pos, idat, width = 8, b"", 0
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        chunk = data[pos + 8:pos + 8 + length]
        if kind == b"IHDR":
            width, height, depth, color, _, _, interlace = struct.unpack(">IIBBBBB", chunk)
            if depth != 8 or color not in (2, 6) or interlace:
                raise ValueError(f"{path}: unsupported PNG (depth {depth}, color {color}, interlace {interlace})")
            bpp = 4 if color == 6 else 3
        elif kind == b"IDAT":
            idat += chunk
        pos += 12 + length
    raw = zlib.decompress(idat)
    stride = width * bpp
    out = bytearray(width * height * 4)
    prev = bytearray(stride)
    for y in range(height):
        f = raw[y * (stride + 1)]
        line = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        for i in range(stride):
            a = line[i - bpp] if i >= bpp else 0
            b = prev[i]
            c = prev[i - bpp] if i >= bpp else 0
            if f == 1:
                line[i] = (line[i] + a) & 0xFF
            elif f == 2:
                line[i] = (line[i] + b) & 0xFF
            elif f == 3:
                line[i] = (line[i] + (a + b) // 2) & 0xFF
            elif f == 4:
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 0xFF
        for x in range(width):
            px = line[x * bpp:(x + 1) * bpp]
            out[(y * width + x) * 4:(y * width + x) * 4 + 4] = px if bpp == 4 else px + b"\xff"
        prev = line
    return width, height, bytes(out)


def visual_problem(actual: Path, baseline: Path) -> str | None:
    if not baseline.exists():
        return f"no reviewed baseline tests/ui-baselines/{baseline.name} (run the ci workflow with visual_candidates)"
    w1, h1, a = read_png(actual)
    w2, h2, b = read_png(baseline)
    if (w1, h1) != (w2, h2):
        return f"size {w1}x{h1}, baseline {w2}x{h2}"
    differing = sum(1 for i in range(0, len(a), 4) if a[i:i + 4] != b[i:i + 4]
                    and max(abs(a[i + k] - b[i + k]) for k in range(4)) > 24)
    ratio = differing / (w1 * h1)
    return f"{ratio * 100:.2f} % of pixels differ from the baseline" if ratio > 0.001 else None


def hex_rgb(value: str) -> tuple[int, int, int]:
    return int(value[1:3], 16), int(value[3:5], 16), int(value[5:7], 16)


def off_theme(rgb: tuple[int, int, int], colors: list[tuple[int, int, int]], tolerance: int = CONTRAST_TOLERANCE) -> bool:
    """True when the color is not within the tolerance of a theme color or of a blend of two theme colors."""
    best = None
    for i, a in enumerate(colors):
        for b in colors[i:]:
            d = [b[k] - a[k] for k in range(3)]
            length = sum(x * x for x in d)
            t = 0.0 if length == 0 else max(0.0, min(1.0, sum((rgb[k] - a[k]) * d[k] for k in range(3)) / length))
            distance = max(abs(rgb[k] - (a[k] + t * d[k])) for k in range(3))
            best = distance if best is None else min(best, distance)
    return best is None or best > tolerance


def contrast_problem(png: Path, theme: tuple[str, ...]) -> str | None:
    """Pixels that are not the contrast theme's colors (or a blend of two), when more than CONTRAST_MAX_OTHER of them."""
    width, height, data = read_png(png)
    counts: dict[tuple[int, int, int], int] = {}
    for i in range(0, len(data), 4):
        if data[i + 3] == 0:
            continue
        key = (data[i], data[i + 1], data[i + 2])
        counts[key] = counts.get(key, 0) + 1
    colors = [hex_rgb(c) for c in theme]

    def listed(found: dict) -> str:
        return ", ".join(f"#{r:02X}{g:02X}{b:02X} x{n}" for (r, g, b), n in sorted(found.items(), key=lambda kv: -kv[1])[:5])

    total = width * height
    other = {rgb: n for rgb, n in counts.items() if off_theme(rgb, colors)}
    if sum(other.values()) / total > CONTRAST_MAX_OTHER:
        return f"{sum(other.values()) / total * 100:.2f} % of pixels are not the contrast theme's colors (most: {listed(other)})"
    # Blends are edges (text, icons, outlines), not areas: a gray between the theme's text and background color filling
    # a panel would pass the test above but is not the theme's color.
    blended = {rgb: n for rgb, n in counts.items() if min(max(abs(rgb[k] - c[k]) for k in range(3)) for c in colors) > 4}
    fills = {rgb: n for rgb, n in blended.items() if n / total > CONTRAST_MAX_FILL}
    if sum(blended.values()) / total > CONTRAST_MAX_BLENDED or fills:
        return (f"{sum(blended.values()) / total * 100:.2f} % of pixels are blends of the contrast theme's colors, areas of a"
                f" blend: {listed(fills) or 'none'} (most: {listed(blended)})")
    return None


def find_exe(argv: list[str]) -> Path:
    if argv:
        return Path(argv[0]).resolve()
    found = sorted((ROOT / "src" / "HeyGenda.App" / "bin").rglob("HeyGenda.exe"), key=lambda p: p.stat().st_mtime, reverse=True)
    if not found:
        raise SystemExit("no HeyGenda.exe: build first (dotnet build HeyGenda.slnx -c Release)")
    return found[0]


def main(argv: list[str]) -> int:
    exe = find_exe(argv)
    visual = os.environ.get("A1_VISUAL") == "1"
    shutil.rmtree(OUT, ignore_errors=True)
    OUT.mkdir(parents=True)
    work = Path(tempfile.mkdtemp(prefix="heygenda-ui-gate-"))
    doc = work / "dataset.atodo.json"
    doc.write_text(json.dumps(todo_document(), indent=2), encoding="utf-8")
    problems, runs = [], 0
    # (folder, size, width, height, scale, theme, screen, extra arguments, contrast theme name)
    plan = [(size, size, w, h, scale, theme, screen, extra, None)
            for size, (w, h, scale) in SIZES.items() for theme in ("light", "dark") for screen, extra in SCREENS.items()]
    plan += [(size, size, w, h, scale, theme, screen, SCREENS[screen], None)
             for size, (w, h, scale, theme) in SCALED.items() for screen in SCALED_SCREENS]
    plan += [("contrast", "compact", *SIZES["compact"], base, screen, [*SCREENS[screen], f"--high-contrast={name}"], name)
             for name, (base, _) in CONTRAST.items() for screen in (CONTRAST_SCREENS[name] or SCREENS)]
    for folder, size, width, height, scale, theme, screen, extra, contrast in plan:
        (OUT / folder).mkdir(exist_ok=True)
        name = f"{screen}-{contrast or theme}"
        png = OUT / folder / f"{name}.png"
        home = work / f"{folder}-{name}"
        args = [str(exe), f"--home={home}", f"--import-todo={doc}", f"--theme={theme}", f"--clock={CLOCK}",
                f"--width={width}", f"--height={height}", f"--scale={scale}", *extra, f"--snapshot={png}", "--exit"]
        runs += 1
        label = f"{folder} {name}"
        try:
            subprocess.run(args, timeout=120, check=False)
        except subprocess.TimeoutExpired:
            problems.append(f"{label}: timed out")
            continue
        if not png.exists():
            problems.append(f"{label}: no snapshot (logs in {home / 'logs'})")
            continue
        geometry = Path(str(png) + ".txt")
        if geometry.exists():
            lines = geometry.read_text(encoding="utf-8-sig").splitlines()
            problems += [f"{label}: {line}" for line in lines if line.startswith("FAIL ")]
            shown = dict(line.split("=", 1) for line in lines if "=" in line and not line.startswith(("ok ", "FAIL ")))
            for key, want in EXPECT.get(screen, {}).items():
                if not shown.get(key, "").startswith(want):
                    problems.append(f"{label}: shows {key}={shown.get(key)!r}, expected {want!r}")
            if contrast and "--dialog=settings" not in extra and shown.get("contrast") != f"forced:{contrast}":
                problems.append(f"{label}: shows contrast={shown.get('contrast')!r}, expected 'forced:{contrast}'")
        a11y = Path(str(png) + ".a11y.txt")
        if a11y.exists():
            lines = a11y.read_text(encoding="utf-8-sig").splitlines()
            problems += [f"{label}: {line}" for line in lines[1:]]
            print(f"ok   {label}: {lines[0] if lines else ''}" if len(lines) <= 1 else f"FAIL {label}", flush=True)
        elif "--dialog=settings" not in extra:
            problems.append(f"{label}: no accessibility report")
        if contrast:
            problem = contrast_problem(png, CONTRAST[contrast][1])
            if problem:
                problems.append(f"{label}: {problem}")
        if visual and folder == VISUAL_SIZE and not contrast:
            problem = visual_problem(png, BASELINES / f"{name}.png")
            if problem:
                problems.append(f"{label}: {problem}")
    shutil.rmtree(work, ignore_errors=True)
    (OUT / "report.json").write_text(json.dumps({"runs": runs, "visual": visual, "problems": problems}, indent=2), encoding="utf-8")
    for p in problems:
        print("FAIL " + p)
    print(f"ui gate: {runs} snapshots, {len(problems)} problem(s){'' if visual else ' (visual comparison not run: A1_VISUAL=1 in CI)'}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
