"""Checks Orpheus's theme presets against the design language (docs/design-language.md).

Run:  uv run --no-project python scripts/theme-contrast.py

Prints WCAG 2 contrast ratios for each preset in src/Orpheus/Models/ThemeSettings.cs, plus the
--hub-line-strong colour DesignTokens.LineStrong works out for it. Targets: text and subtext >= 4.5
(aim 7 on dark), accent and line-strong >= 3. Keep the PRESETS list in step with ThemeSettings.cs.
"""

PRESETS = [
    # name, bg, surface, surface-alt, line, text, subtext, accent
    ("Midnight", "#0E1014", "#171A21", "#20242E", "#2A2F3B", "#E9EBF1", "#8A91A5", "#7C8CFF"),
    ("Daylight", "#F3F4F7", "#FFFFFF", "#ECEEF2", "#DDE0E7", "#1B1F29", "#646B7D", "#3D63F2"),
    ("Forest", "#0D1411", "#141E19", "#1B2822", "#26362E", "#E3EFE8", "#86A193", "#4FD18B"),
    ("Sunset", "#1A1014", "#24161C", "#2F1D25", "#3C2630", "#F6E9EC", "#B2909A", "#FF8A5C"),
    ("Ocean", "#0A1220", "#101B2E", "#16243B", "#1F3150", "#E4EDFA", "#8399B8", "#38BDF8"),
    ("Graphite", "#161616", "#1F1F1F", "#292929", "#333333", "#EDEDED", "#9A9A9A", "#E5E5E5"),
    ("Rose", "#FBF5F6", "#FFFFFF", "#F5EBED", "#EBDADE", "#2A1D21", "#7D676D", "#E0517A"),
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


def main():
    print(f"{'preset':9} {'text':>5} {'sub':>5} {'sub/alt':>7} {'accent':>6} {'line':>5}  line-strong      status-min")
    for name, bg, surface, alt, line, text, sub, accent in PRESETS:
        ls = line_strong(line, text, bg, surface)
        status = STATUS_LIGHT if is_light(bg) else STATUS_DARK
        smin = min(contrast(c, x) for c in status for x in (bg, surface))
        print(f"{name:9} {contrast(text, bg):5.1f} {contrast(sub, bg):5.1f} {contrast(sub, alt):7.1f} "
              f"{contrast(accent, bg):6.1f} {contrast(line, bg):5.2f}  {ls} {contrast(ls, bg):.1f}/{contrast(ls, surface):.1f}"
              f"   {smin:.1f}")


if __name__ == "__main__":
    main()
