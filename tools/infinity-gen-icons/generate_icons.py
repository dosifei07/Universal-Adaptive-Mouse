#!/usr/bin/env python3
"""Generate src/UAM.Desktop/Theming/Icons.axaml from the selected SVGs.

The source icons come from leoerdman/Infinity-Gen-Icons at pinned commit
d3ec6386a57197d50503a88d19838c4cb1a0e460 (MIT licence). The originals are
two-tone (a solid outline plus a 20% fill). For 16-18 px UI use this script
keeps only the solid outline paths and flattens the SVG transform into plain
absolute path commands, so every icon is a single-colour geometry that
Avalonia can tint with the active theme.

This tool is run by hand when the subset changes; normal builds never call it.
"""

from __future__ import annotations

import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOURCE_DIR = Path(__file__).resolve().parent / "svg"
TARGET = ROOT / "src" / "UAM.Desktop" / "Theming" / "Icons.axaml"

# Resource key suffix -> source SVG file stem.
ICONS = {
    # Sidebar destinations, one per PageKey.
    "Dashboard": "home",
    "Analysis": "grid",
    "Optimization": "bolt",
    "Profiles": "sliders",
    "History": "clock",
    "TransformationRuns": "list",
    "Integrations": "link",
    "Crosshair": "pin",
    "Assistant": "bell",
    "Input": "toggle-on",
    "GameFeedback": "info",
    "Data": "archive",
    "Settings": "gear",
    # Action icons where an icon adds scan value.
    "Help": "help",
    "Refresh": "refresh",
    "Search": "search",
    "Warning": "warning",
    "Download": "download",
    "Upload": "upload",
    "Close": "close",
    "Check": "check",
    "Trash": "trash",
    "Copy": "copy",
}

# The pack's path transform is translate(0,256) scale(0.125,-0.125).
RAW_SCALE = 0.125

PATH_RE = re.compile(r"<path\b([^>]*)/>", re.S)
ATTR_RE = re.compile(r'([a-zA-Z-]+)="([^"]*)"')
NUMBER_RE = re.compile(r"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?")


def parse_viewbox(svg: str) -> tuple[float, float]:
    match = re.search(r'viewBox="([^"]+)"', svg)
    if not match:
        return 256.0, 256.0
    parts = [float(x) for x in match.group(1).replace(",", " ").split()]
    return parts[2], parts[3]


def flatten_path(data: str, scale_x: float, scale_y: float, height: float) -> str:
    """Turn a path with M/m/L/l/C/c/Z into absolute M/L/C/Z in a 256 box."""
    tokens = re.findall(r"[A-Za-z]|" + NUMBER_RE.pattern, data)
    out: list[str] = []
    index = 0
    command = ""
    x = y = 0.0
    start_x = start_y = 0.0

    def number() -> float:
        nonlocal index
        value = float(tokens[index])
        index += 1
        return value

    # The pack's paths are traced in a 2048-unit box and carry the SVG
    # transform translate(0,256) scale(0.125,-0.125). Apply that transform
    # before fitting the result into the 256-unit view box.
    def point(px: float, py: float) -> tuple[float, float]:
        return px * RAW_SCALE * scale_x, (height - py * RAW_SCALE) * scale_y

    while index < len(tokens):
        token = tokens[index]
        if token.isalpha():
            command = token
            index += 1
            if command in "Zz":
                out.append("Z")
                x, y = start_x, start_y
                continue
        if command in "Mm":
            px, py = number(), number()
            if command == "m":
                px += x
                py += y
            x, y = px, py
            start_x, start_y = x, y
            tx, ty = point(x, y)
            out.append(f"M{tx:.2f} {ty:.2f}")
            command = "L" if command == "M" else "l"
        elif command in "Ll":
            px, py = number(), number()
            if command == "l":
                px += x
                py += y
            x, y = px, py
            tx, ty = point(x, y)
            out.append(f"L{tx:.2f} {ty:.2f}")
        elif command in "Cc":
            x1, y1 = number(), number()
            x2, y2 = number(), number()
            px, py = number(), number()
            if command == "c":
                x1 += x
                y1 += y
                x2 += x
                y2 += y
                px += x
                py += y
            x, y = px, py
            t1 = point(x1, y1)
            t2 = point(x2, y2)
            t3 = point(x, y)
            out.append(
                f"C{t1[0]:.2f} {t1[1]:.2f} {t2[0]:.2f} {t2[1]:.2f} "
                f"{t3[0]:.2f} {t3[1]:.2f}")
        else:
            raise ValueError(f"Unsupported path command: {command}")

    return "".join(out)


def extract_outline(svg: str) -> str:
    width, height = parse_viewbox(svg)
    box = max(width, height)
    scale_x = 256.0 / box
    scale_y = 256.0 / box
    x_offset = (box - width) / 2.0 * scale_x

    parts: list[str] = []

    for attrs in PATH_RE.findall(svg):
        values = dict(ATTR_RE.findall(attrs))
        opacity = values.get("fill-opacity")
        if opacity is not None and float(opacity) < 1.0:
            # Drop the two-tone 20% fill; keep the solid outline.
            continue
        data = values.get("d", "")
        if not data:
            continue
        flattened = flatten_path(data, scale_x, scale_y, height)
        if x_offset:
            # Shift paths that sit narrower than the square view box.
            flattened = shift(flattened, x_offset)
        parts.append(flattened)

    return "".join(parts)


def shift(data: str, dx: float) -> str:
    """Move x coordinates in an absolute M/L/C/Z path to the right by dx."""
    out: list[str] = []
    tokens = re.findall(r"[MLCZ]|-?\d+(?:\.\d+)?", data)
    vertex = 0
    for token in tokens:
        if token in "MLCZ":
            out.append(token)
            vertex = 0
            continue
        value = float(token)
        # Pairs alternate x, y. M/L have 1 pair, C has 3 pairs.
        if vertex % 2 == 0:
            value += dx
        out.append(f"{value:.2f}" if vertex % 2 == 0 else token)
        vertex += 1
    return " ".join(out)


def main() -> None:
    lines = [
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
        "    <!--",
        "        Generated by tools/infinity-gen-icons/generate_icons.py from the",
        "        Infinity-Gen-Icons pack (MIT), pinned at commit",
        "        d3ec6386a57197d50503a88d19838c4cb1a0e460. Do not edit by hand;",
        "        change the selected subset or the script and run it again.",
        "    -->",
    ]

    for key, stem in ICONS.items():
        svg = (SOURCE_DIR / f"{stem}.svg").read_text(encoding="utf-8")
        geometry = extract_outline(svg)
        lines.append(f'    <StreamGeometry x:Key="Icon.{key}">{geometry}</StreamGeometry>')

    lines.append("</ResourceDictionary>")
    TARGET.parent.mkdir(parents=True, exist_ok=True)
    TARGET.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"Wrote {TARGET.relative_to(ROOT)} with {len(ICONS)} icons.")


if __name__ == "__main__":
    main()
