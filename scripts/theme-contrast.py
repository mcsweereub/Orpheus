"""Checks Orpheus's theme presets against the design language (docs/design-language.md).

Run:  uv run --no-project python scripts/theme-contrast.py

Two tables:
1. The Instrument schemes (Graphite, Ice, Ember, Acid, Violet, Rose, Paper), with every role they set.
   Targets: text, text-2, sub and faint >= 4.5:1 on bg and panel (and sub on hover, where list rows
   sit); line-strong (borders that identify a control) and accent (focus ring, selection) >= 3:1 on
   bg and panel; on-accent >= 4.5:1 on accent; warn/up/down >= 4.5:1 (they are used as text).
   `line` and `track` are decorative dividers and are below 3:1 on purpose.
2. The classic presets (Midnight ... Grape), which set only the original roles; Orpheus works the
   rest out (DesignTokens.LineStrong and fixed status colours).

Keep both lists in step with src/Orpheus/Models/ThemeSettings.cs. Exit code 1 if anything fails.
"""

import sys

DARK_TEXT = ("#F2F4F7", "#C9CFD8", "#A3ABB8", "#8A93A1")  # text, text-2, sub, faint
DARK_STATUS = ("#FFB547", "#3DDC97", "#FF7A7A")           # warn, up, down

# name: bg, panel, hover, track, line, line-strong, accent, on-accent, (text, text-2, sub, faint), (warn, up, down)
SCHEMES = {
    "Graphite": ("#000000", "#0A0A0A", "#141414", "#1C1C1C", "#2A2A2A", "#5E5E5E", "#FFFFFF", "#000000", DARK_TEXT, DARK_STATUS),
    "Ice": ("#07080A", "#0D0F13", "#14171C", "#1A1E24", "#262B33", "#5F646C", "#4CC2FF", "#04121A", DARK_TEXT, DARK_STATUS),
    "Ember": ("#0A0807", "#120E0C", "#1A1512", "#221B17", "#30261F", "#69605B", "#FF8A3D", "#1A0A00", DARK_TEXT, DARK_STATUS),
    "Acid": ("#060806", "#0B0E0B", "#121612", "#181D18", "#232A23", "#5E6660", "#C6FF3D", "#0B1200", DARK_TEXT, DARK_STATUS),
    "Violet": ("#08070C", "#0E0D15", "#15131F", "#1B1928", "#272437", "#626072", "#A78BFA", "#120A2A", DARK_TEXT, DARK_STATUS),
    "Rose": ("#0A0708", "#120D0F", "#1A1316", "#22181C", "#31232A", "#6A5E65", "#FF5C7A", "#1F0309", DARK_TEXT, DARK_STATUS),
    "Paper": ("#F5F6F8", "#FFFFFF", "#E9ECF1", "#E2E6EC", "#D5DAE1", "#858C96", "#0062E6", "#FFFFFF",
              ("#0B0D10", "#2B3038", "#4A515C", "#5B6370"), ("#A35500", "#0C7F4E", "#C8283C")),
}

# The mockup's own line-strong shades, kept here so the report shows what was changed and why.
MOCKUP_LINE_STRONG = {
    "Graphite": "#383838", "Ice": "#2E343D", "Ember": "#3B2F27", "Acid": "#2D362D",
    "Violet": "#322E45", "Rose": "#3D2C34", "Paper": "#AEB6C2",
}

CLASSIC = [
    # name, bg, surface, surface-alt, line, text, subtext, accent
    ("Midnight", "#0E1014", "#171A21", "#20242E", "#2A2F3B", "#E9EBF1", "#8A91A5", "#7C8CFF"),
    ("Daylight", "#F3F4F7", "#FFFFFF", "#ECEEF2", "#DDE0E7", "#1B1F29", "#646B7D", "#3D63F2"),
    ("Forest", "#0D1411", "#141E19", "#1B2822", "#26362E", "#E3EFE8", "#86A193", "#4FD18B"),
    ("Sunset", "#1A1014", "#24161C", "#2F1D25", "#3C2630", "#F6E9EC", "#B2909A", "#FF8A5C"),
    ("Ocean", "#0A1220", "#101B2E", "#16243B", "#1F3150", "#E4EDFA", "#8399B8", "#38BDF8"),
    ("Grape", "#120E1A", "#1A1525", "#231C31", "#2E2540", "#EEE8F8", "#9B8FB3", "#B57CFF"),
]
STATUS_DARK = ("#F2545B", "#3DD68C", "#F5B83D")
STATUS_LIGHT = ("#C42B1C", "#0E7A3E", "#9A5B00")


def rgb(h):
    h = h.lstrip("#")
    return [int(h[i:i + 2], 16) for i in (0, 2, 4)]


def luminance(h):
    v = [x / 255 for x in rgb(h)]
    v = [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in v]
    return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2]


def contrast(a, b):
    la, lb = luminance(a), luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def mix(a, b, t):
    # C# Math.Round rounds halves to even, as Python's round() does.
    return "#" + "".join("%02X" % round(x + (y - x) * t) for x, y in zip(rgb(a), rgb(b)))


def line_strong(line, text, bg, surface):
    for i in range(21):
        c = mix(line, text, i / 20)
        if contrast(c, bg) >= 3 and contrast(c, surface) >= 3:
            return c
    return text


def is_light(bg):
    r, g, b = rgb(bg)
    return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255 > 0.5  # same test as ThemeService.Luminance


def check_schemes():
    failures = []
    print("Instrument schemes (worst ratio of each role across bg and panel)")
    print(f"{'scheme':9} {'text':>5} {'text2':>5} {'sub':>5} {'s/hov':>5} {'faint':>5} {'lineS':>5} {'accent':>6} {'onAcc':>5} {'status':>6}  line-strong (mockup)")
    for name, (bg, panel, hover, track, line, ls, accent, on_acc, texts, status) in SCHEMES.items():
        text, text2, sub, faint = texts

        def worst(c):
            return min(contrast(c, bg), contrast(c, panel))

        row = {
            "text": worst(text), "text2": worst(text2), "sub": worst(sub), "sub/hover": contrast(sub, hover),
            "faint": worst(faint), "line-strong": worst(ls), "accent": worst(accent),
            "on-accent": contrast(on_acc, accent), "status": min(worst(c) for c in status),
        }
        need = {"text": 4.5, "text2": 4.5, "sub": 4.5, "sub/hover": 4.5, "faint": 4.5, "line-strong": 3,
                "accent": 3, "on-accent": 4.5, "status": 4.5}
        for k, v in row.items():
            if v < need[k]:
                failures.append(f"{name} {k} {v:.2f} < {need[k]}")
        mock = MOCKUP_LINE_STRONG[name]
        print(f"{name:9} {row['text']:5.1f} {row['text2']:5.1f} {row['sub']:5.1f} {row['sub/hover']:5.1f} {row['faint']:5.1f} "
              f"{row['line-strong']:5.1f} {row['accent']:6.1f} {row['on-accent']:5.1f} {row['status']:6.1f}  "
              f"{ls} ({mock} was {worst(mock):.1f}; smallest passing mix {line_strong(mock, text, bg, panel)})")
    return failures


def check_classic():
    failures = []
    print()
    print("Classic presets (roles Orpheus derives)")
    print(f"{'preset':9} {'text':>5} {'sub':>5} {'sub/alt':>7} {'accent':>6} {'line':>5}  line-strong      status-min")
    for name, bg, surface, alt, line, text, sub, accent in CLASSIC:
        ls = line_strong(line, text, bg, surface)
        status = STATUS_LIGHT if is_light(bg) else STATUS_DARK
        smin = min(contrast(c, x) for c in status for x in (bg, surface))
        if contrast(text, bg) < 4.5 or contrast(sub, bg) < 4.5 or contrast(accent, bg) < 3:
            failures.append(f"{name} text/sub/accent")
        print(f"{name:9} {contrast(text, bg):5.1f} {contrast(sub, bg):5.1f} {contrast(sub, alt):7.1f} "
              f"{contrast(accent, bg):6.1f} {contrast(line, bg):5.2f}  {ls} {contrast(ls, bg):.1f}/{contrast(ls, surface):.1f}"
              f"   {smin:.1f}")
    return failures


def main():
    failures = check_schemes() + check_classic()
    print()
    if failures:
        print("FAIL:\n  " + "\n  ".join(failures))
        return 1
    print("All pass.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
