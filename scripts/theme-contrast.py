"""Checks Orpheus's theme presets against the design language (docs/design-language.md).

Run:  uv run --no-project python scripts/theme-contrast.py

Reads the presets straight from src/Orpheus/Models/ThemeSettings.cs, so there's no second list to keep in step.
Targets: text, text-2, sub, faint and the status colours (they are used as text) >= 4.5:1 on background and panel,
and sub >= 4.5:1 on hover, where list rows sit; line-strong (borders that identify a control) and both accents (focus
ring, selection) >= 3:1; text on an accent button >= 4.5:1 along the whole blend from one accent to the other.
`line` and `track` are decorative and are below 3:1 on purpose. Graph colours are checked by Orpheus.exe --selftest.
Exit code 1 if anything fails.
"""

import pathlib
import re
import sys

SOURCE = pathlib.Path(__file__).parent.parent / "src/Orpheus/Models/ThemeSettings.cs"
HEX = re.compile(r'"(#[0-9A-Fa-f]{6})"')


def rgb(h):
    return [int(h[i:i + 2], 16) for i in (1, 3, 5)]


def luminance(c):
    v = [x / 255 for x in c]
    v = [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in v]
    return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2]


def contrast(a, b):
    la, lb = luminance(a), luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def presets(src):
    def role(kind, name):
        """The value(s) a helper sets for a role: one for all, or (warm, cool) for text in dark schemes."""
        body = src[src.index(f"static ThemeSettings {kind}("):]
        return HEX.findall(re.search(rf"\b{name} = ([^,]+),", body).group(1))

    for kind, name, args in re.findall(r'^\s+(Dark|Light)\("(\w+)",(.*)\),$', src, re.M):
        colours = re.findall(r'"(#[0-9A-Fa-f]{6})"', args)[:8]
        warm = "warm: true" in args
        fixed = {r: (v[0] if warm or len(v) == 1 else v[1]) for r in
                 ("Text", "Text2", "SubText", "Faint", "Warning", "Success", "Danger", "OnAccent") for v in [role(kind, r)]}
        yield name, dict(zip(("bg", "panel", "hover", "track", "line", "strong", "a1", "a2"), colours)), fixed


def main():
    src = SOURCE.read_text(encoding="utf-8")
    found, failures = 0, []
    print("| Scheme | text | text-2 | subtext | sub on hover | faint | line-strong | accent | second accent | on accent | status (worst) |")
    print("|" + "---|" * 11)
    for name, c, f in presets(src):
        found += 1
        ground = [rgb(c["bg"]), rgb(c["panel"])]
        worst = lambda h: min(contrast(rgb(h), g) for g in ground)
        a, b = rgb(c["a1"]), rgb(c["a2"])
        blend = [[x + (y - x) * t / 20 for x, y in zip(a, b)] for t in range(21)]
        row = [
            ("text", worst(f["Text"]), 4.5), ("text-2", worst(f["Text2"]), 4.5), ("subtext", worst(f["SubText"]), 4.5),
            ("sub on hover", contrast(rgb(f["SubText"]), rgb(c["hover"])), 4.5), ("faint", worst(f["Faint"]), 4.5),
            ("line-strong", worst(c["strong"]), 3), ("accent", worst(c["a1"]), 3), ("second accent", worst(c["a2"]), 3),
            ("on accent", min(contrast(rgb(f["OnAccent"]), x) for x in blend), 4.5),
            ("status", min(worst(f[s]) for s in ("Warning", "Success", "Danger")), 4.5),
        ]
        print(f"| {name} | " + " | ".join(f"{v:.1f}" for _, v, _ in row) + " |")
        failures += [f"{name} {k} {v:.2f} < {need}" for k, v, need in row if v < need]
    listed = src[src.index("IReadOnlyList<ThemeSettings> All"):].split("};")[0].count('("')
    if found != listed or not found:
        failures.append(f"read {found} presets but the file lists {listed}")
    print()
    print("FAIL:\n  " + "\n  ".join(failures) if failures else f"All {found} pass.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
