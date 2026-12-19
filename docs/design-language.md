# Orpheus design language

**Calm precision, dark-first.** This is the shared look for Orpheus modules: near-black layered surfaces, one
bright accent, exact spacing, short crisp motion, and glass only on floating layers. The "futuristic" feel comes
from restraint and precision, not from low contrast, glow or blur behind text.

It comes from the `design-language` research skill in `claude-config` (`skills/design-language/SKILL.md`; every
rule there has graded sources in `sources.md`, with finding IDs like F-DARK quoted below). This file turns that
research into **`--hub-*` CSS variables** that Orpheus hands to every module page, so modules share one language
without copying values around.

**When rules conflict:** readable and operable (WCAG 2.2 AA) > clear > fast > beautiful.

Contents: [How modules get the tokens](#how-modules-get-the-tokens) · [Colour](#colour) · [Spacing](#spacing) ·
[Type](#type) · [Radius and depth](#radius-and-depth) · [Motion](#motion) · [States and focus](#states-and-focus) ·
[Before and after](#before-and-after) · [Module checklist](#module-checklist) · [Proposal: Orpheus's own windows](#proposal-restyling-orpheuss-own-windows)

---

## How modules get the tokens

Orpheus sets the variables on `<html>` before the page draws, sets `data-hub-theme="dark|light"`, and fires a
`hubtheme` event on `window` when the user changes theme (see README, "Module theme"). Code:
`src/Orpheus/Helpers/EmbeddedWeb.cs` (`ThemeScript`) and `src/Orpheus/Helpers/DesignTokens.cs`.

- **Existing names are unchanged** (`--hub-bg`, `--hub-surface`, `--hub-surface-alt`, `--hub-line`, `--hub-text`,
  `--hub-subtext`, `--hub-accent`, `--hub-accent-soft`, `--hub-on-accent`, `--hub-radius`, `--hub-radius-small`,
  `--hub-font`).
- **New in design version 1** (this document): everything marked *new* below. Pages that have them also get
  `data-hub-design="1"` on `<html>` and `window.__hubTheme.design === 1`. The number goes up when tokens are added
  or change meaning.
- **Always give a fallback**, so the page still works when opened outside Orpheus (e.g. `npm run dev`):
  `padding: var(--hub-space-md, 16px)`. The fallback values are the ones in the tables below.
- Colours follow the user's chosen theme. Spacing, type and motion are the same in every theme.

---

## Colour

Roles, not colours: a module asks for "the text colour", Orpheus decides what that is for the current theme.

| Role | Variable | Status | How it is set | Use |
|---|---|---|---|---|
| Background | `--hub-bg` | existing | theme | Base layer of the page |
| Surface | `--hub-surface` | existing | theme | Cards and panels (one step up) |
| Surface alt | `--hub-surface-alt` | existing | theme | Raised rows, popovers, inputs, hover |
| Line | `--hub-line` | existing | theme | **Decorative** dividers only (below 3:1 on purpose) |
| Line strong | `--hub-line-strong` | **new** | `--hub-line` moved toward `--hub-text` until it reaches 3:1 against bg and surface | Borders that *identify* a control: inputs, checkboxes, outlined buttons |
| Text | `--hub-text` | existing | theme | Primary text |
| Subtext | `--hub-subtext` | existing | theme | Secondary text. Still readable (≥4.5:1), never "faded" |
| Accent | `--hub-accent` | existing | theme | The one primary action per view, focus ring, selection, links |
| Accent soft | `--hub-accent-soft` | existing | accent at ~19% alpha | Selected row or tab background |
| On accent | `--hub-on-accent` | existing | dark or white, from accent brightness | Text on accent fills |
| Danger | `--hub-danger` | **new** | dark `#F2545B` / light `#C42B1C` | Errors, destructive actions |
| Success | `--hub-success` | **new** | dark `#3DD68C` / light `#0E7A3E` | Done, healthy |
| Warning | `--hub-warning` | **new** | dark `#F5B83D` / light `#9A5B00` | Needs attention |

Rules:
- **One accent, used sparingly** (F-ACCENT): one accent-filled primary button per view; no accent-tinted sidebars or
  headings.
- **Status colours mean something, never decorate**, and never appear alone: pair them with an icon or words
  ("⚠ Couldn't save") (F-NOTCOLOUR).
- **Text ≥4.5:1; borders that identify controls and focus rings ≥3:1** (F-CONTRAST). Use `--hub-line-strong` for
  input borders; `--hub-line` is too faint for that.
- **Accent as text** (links): fine on dark presets; on light presets check it. Today *Rose*'s accent is 3.5:1 on
  its background, so on Rose links need an underline and should not be the only cue.

How the built-in presets measure (from `uv run --no-project python scripts/theme-contrast.py`):

| Preset | text | subtext | accent | line-strong (derived) | status (worst) |
|---|---|---|---|---|---|
| Midnight | 16.0 | 6.1 | 6.4 | `#636772` 3.4 / 3.1 | 5.1 |
| Daylight | 15.0 | 4.8 | 4.5 | `#868992` 3.2 / 3.5 | 4.9 |
| Forest | 15.8 | 6.7 | 9.6 | `#5F6E66` 3.5 / 3.2 | 5.0 |
| Sunset | 15.8 | 6.5 | 8.0 | `#7D6A72` 3.7 / 3.5 | 5.1 |
| Ocean | 15.9 | 6.4 | 8.8 | `#5A6983` 3.4 / 3.1 | 5.1 |
| Graphite | 15.5 | 6.4 | 14.4 | `#6B6B6B` 3.4 / 3.1 | 4.9 |
| Rose | 15.0 | 4.8 | 3.5 | `#948589` 3.3 / 3.5 | 5.0 |
| Grape | 15.9 | 6.3 | 6.6 | `#716980` 3.7 / 3.4 | 5.3 |

(Contrast against the preset's background; line-strong is against background / surface.) Every preset passes AA.
The research aims for ~7:1 subtext on dark; the presets are at 6.1–6.7, see the proposal at the end.

---

## Spacing

A 4px scale (F-SPACE). Nothing off-scale. **More space between groups than inside them** (F-PROX).

| Variable (**new**) | Value | Typical use |
|---|---|---|
| `--hub-space-3xs` | 2px | Hairline gaps, badge padding |
| `--hub-space-2xs` | 4px | Icon-to-label gap, table cell padding (dense) |
| `--hub-space-xs` | 8px | Gap between related small items, cell padding |
| `--hub-space-sm` | 12px | Padding inside controls |
| `--hub-space-md` | 16px | Card padding, gap between fields |
| `--hub-space-lg` | 24px | Gap between cards, padding of large panels |
| `--hub-space-xl` | 32px | Between page sections |
| `--hub-space-2xl` | 48px | Between major regions |
| `--hub-space-3xl` | 64px | Page-level breathing room, empty states |

Also **new**: `--hub-control-height` = 32px (standard button/input height on desktop) and `--hub-target-min` =
24px (nothing clickable smaller than this, F-TARGET).

---

## Type

Font: `--hub-font` (the user's choice, Segoe UI by default) and **new** `--hub-font-mono` (Cascadia Mono, then
Consolas) for code, IDs, timestamps and numbers in tables.

Each type role is a CSS `font` shorthand (weight, size / line-height, family), so one line sets all three:
`font: var(--hub-type-ui)`.

| Variable (**new**) | Value | Use |
|---|---|---|
| `--hub-type-caption` | 400 12px/16px | Labels, captions, timestamps. **12px is the floor** |
| `--hub-type-ui-dense` | 400 13px/18px | Busy tables, sidebars |
| `--hub-type-ui` | 400 14px/20px | **Default app text**: buttons, forms, lists |
| `--hub-type-reading` | 400 16px/24px | Notes, reports, anything read for more than a few lines |
| `--hub-type-subtitle` | 600 20px/28px | Card and section titles |
| `--hub-type-title` | 600 24px/32px | Page title |
| `--hub-type-headline` | 600 32px/40px | Rare: big page headers |
| `--hub-type-display` | 600 40px/48px | Hero number on a dashboard only |
| `--hub-measure` | 70ch | `max-width` for blocks of reading text (45–75 characters per line, F-MEASURE) |

Rules: never use weights below 400 for UI text (F-WEIGHT); use `600` for emphasis, not colour; layouts must
not break with line-height 1.5 and extra letter spacing (WCAG 1.4.12). The `font` shorthand resets
`font-variant-numeric`, so set `font-variant-numeric: tabular-nums` **after** it on number columns.

---

## Radius and depth

| Variable | Status | Value | Use |
|---|---|---|---|
| `--hub-radius-small` | existing | 0.6 × user's radius (default 8px) | Buttons, inputs, chips, tooltips |
| `--hub-radius` | existing | user's corner radius (default 14px) | Cards, menus, dialogs |
| `--hub-radius-large` | **new** | 1.33 × user's radius (default 19px) | Full-screen sheets, large hero panels |
| `--hub-highlight` | **new** | dark `rgba(255,255,255,.06)`, light transparent | 1px top/edge highlight on raised dark surfaces |
| `--hub-shadow-overlay` | **new** | dark `0 8px 24px rgba(0,0,0,.45)`, light `0 8px 24px rgba(16,18,22,.14)` | Menus, popovers, dialogs only |
| `--hub-scrim` | **new** | dark `rgba(0,0,0,.55)`, light `rgba(16,18,22,.32)` | Dim layer behind a modal dialog |
| `--hub-glass` | **new** | surface at 72% (dark) / 80% (light) opacity | Background of glass layers (with `backdrop-filter`) |

**Four levels only** (F-DEPTH, F-DARK):

1. **Base**: `--hub-bg`.
2. **Raised** (cards, panels): `--hub-surface`, plus `box-shadow: inset 0 1px 0 var(--hub-highlight)` on dark. No
   drop shadow.
3. **Overlay** (menus, popovers, command palette, toasts): `--hub-surface-alt` + `--hub-shadow-overlay`.
4. **Modal** (dialogs): overlay + `--hub-scrim` behind it.

In dark themes height is shown by **lighter surfaces**; shadows are only a second cue. Structure should be felt,
not seen: use spacing and surface steps first, hairline `--hub-line` dividers second, and draw each border once.

**Glass** (`backdrop-filter`) only on floating, short-lived layers (command palette, menus, toasts). Never behind
body text, tables or forms; one glass layer at a time; no accent-coloured text on it; strong blur (24px+) with
the `--hub-glass` tint; an opaque fallback (F-GLASS):

```css
.palette { background: var(--hub-surface-alt); }
@supports (backdrop-filter: blur(1px)) {
  .palette { background: var(--hub-glass); backdrop-filter: blur(24px); }
}
@media (prefers-reduced-transparency: reduce) {
  .palette { background: var(--hub-surface-alt); backdrop-filter: none; }
}
```

---

## Motion

| Variable (**new**) | Value | Use |
|---|---|---|
| `--hub-duration-instant` | 100ms | Hover, press, toggle: feedback |
| `--hub-duration-fast` | 150ms | Tooltip, small fade, colour change; **exits** of menus |
| `--hub-duration-normal` | 200ms | Menu, popover, dropdown, command palette entering |
| `--hub-duration-slow` | 300ms | Dialog, side panel, page-level change |
| `--hub-ease-out` | `cubic-bezier(0.05, 0.7, 0.1, 1)` | Things **appearing** (fast start, gentle stop) |
| `--hub-ease-in` | `cubic-bezier(0.3, 0, 1, 1)` | Things **leaving** |
| `--hub-ease-standard` | `cubic-bezier(0.2, 0, 0, 1)` | Things moving or resizing on screen |

Rules (F-DUR, F-EASE, F-PERF, F-PURPOSE, F-REDUCED):
- Nothing over 500ms. Exits are 25–50% quicker than entries (in `normal`, out `fast`).
- Every action shows feedback within 100ms.
- **Animate only `transform` and `opacity`.** Never `transition: all`, never width/height/top/left, never blur.
- Motion explains where something came from or went; don't animate things people do dozens of times a day.
- `linear` only for spinners and progress.
- **Respect reduced motion** (Windows "Animation effects" off). WebView2 reports it as `prefers-reduced-motion`:

```css
@media (prefers-reduced-motion: reduce) {
  *, *::before, *::after {
    animation-duration: 1ms !important; animation-iteration-count: 1 !important;
    transition-duration: 1ms !important; scroll-behavior: auto !important;
  }
}
```

---

## States and focus

| Variable (**new**) | Value | Use |
|---|---|---|
| `--hub-hover` | text colour at 7% | Background of a hovered row or ghost button |
| `--hub-pressed` | text colour at 13% | Background while pressed |
| `--hub-focus-ring` | `0 0 0 2px <bg>, 0 0 0 4px <accent>` | `box-shadow` for `:focus-visible` (2px gap, 2px accent ring) |

Hover < pressed < selected, each a little stronger (F-STATES). Selected uses `--hub-accent-soft`. Every focusable
thing shows `--hub-focus-ring` on `:focus-visible`, never `outline: none` without a replacement (F-FOCUS).
Disabled: `opacity: .5` plus `cursor: not-allowed`, and say why nearby if it isn't obvious.

---

## Before and after

Examples of what a module's CSS looks like before and after adopting the language.

### Page and text

```css
/* Before: hard-coded colours, sizes picked by eye */
body { background: #15171c; color: #e6e8ec; font: 15px "Segoe UI"; }
.hint { color: #6b7280; font-size: 11px; }               /* 3.6:1 and below the 12px floor */

/* After */
body {
  background: var(--hub-bg, #0E1014); color: var(--hub-text, #E9EBF1);
  font: var(--hub-type-ui, 400 14px/20px "Segoe UI", system-ui, sans-serif);
}
.hint { color: var(--hub-subtext, #8A91A5); font: var(--hub-type-caption, 400 12px/16px "Segoe UI", sans-serif); }
.article { font: var(--hub-type-reading, 400 16px/24px "Segoe UI", sans-serif); max-width: var(--hub-measure, 70ch); }
```

### Card

```css
/* Before: border + shadow + accent heading, odd padding */
.card { background: #1e2128; border: 1px solid #3a3f4b; border-radius: 10px; padding: 18px;
        box-shadow: 0 4px 12px rgba(0,0,0,.5); }
.card h3 { color: #7c8cff; font-size: 19px; }

/* After: lighter surface is the depth cue; heading is neutral and bold */
.card {
  background: var(--hub-surface, #171A21); border-radius: var(--hub-radius, 14px);
  padding: var(--hub-space-md, 16px);
  box-shadow: inset 0 1px 0 var(--hub-highlight, rgba(255,255,255,.06));
}
.card h3 { margin: 0 0 var(--hub-space-xs, 8px); font: var(--hub-type-subtitle, 600 20px/28px "Segoe UI", sans-serif); }
.cards { display: grid; gap: var(--hub-space-lg, 24px); }
```

### Input and button

```css
/* Before: faint border, focus removed, transition: all */
input { border: 1px solid #2c3039; outline: none; }
button { transition: all .4s ease; }

/* After */
input {
  height: var(--hub-control-height, 32px); padding: 0 var(--hub-space-sm, 12px);
  background: var(--hub-surface-alt, #20242E); color: var(--hub-text, #E9EBF1);
  border: 1px solid var(--hub-line-strong, #636772); border-radius: var(--hub-radius-small, 8px);
}
input:focus-visible, button:focus-visible {
  outline: none; box-shadow: var(--hub-focus-ring, 0 0 0 2px #0E1014, 0 0 0 4px #7C8CFF);
}
button.primary {
  min-height: var(--hub-control-height, 32px); padding: 0 var(--hub-space-md, 16px);
  background: var(--hub-accent, #7C8CFF); color: var(--hub-on-accent, #FFFFFF);
  border: 0; border-radius: var(--hub-radius-small, 8px);
  transition: opacity var(--hub-duration-instant, 100ms) var(--hub-ease-standard, ease);
}
button.primary:hover { opacity: .9; }
button.ghost:hover { background: var(--hub-hover, rgba(233,235,241,.07)); }
```

### Menu appearing

```css
/* Before: slides 600ms with a bounce, every time */
.menu { transition: all .6s cubic-bezier(.68,-.55,.27,1.55); }

/* After: grows from its trigger in 200ms, leaves in 150ms */
.menu {
  background: var(--hub-surface-alt, #20242E); border-radius: var(--hub-radius, 14px);
  box-shadow: var(--hub-shadow-overlay, 0 8px 24px rgba(0,0,0,.45));
  transform-origin: top left; opacity: 0; transform: scale(.97);
  transition: opacity var(--hub-duration-fast, 150ms) var(--hub-ease-in, ease-in),
              transform var(--hub-duration-fast, 150ms) var(--hub-ease-in, ease-in);
}
.menu.open {
  opacity: 1; transform: none;
  transition-duration: var(--hub-duration-normal, 200ms); transition-timing-function: var(--hub-ease-out, ease-out);
}
```

### Error message

```css
/* Before: red text only */
.error { color: red; }

/* After: colour + icon + words, next to the field */
.error { color: var(--hub-danger, #F2545B); font: var(--hub-type-caption, 400 12px/16px sans-serif);
         display: flex; gap: var(--hub-space-2xs, 4px); }
.error::before { content: "⚠"; }
```

### Number table

```css
td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; }
tbody tr:hover { background: var(--hub-hover, rgba(233,235,241,.07)); }
thead th { position: sticky; top: 0; background: var(--hub-surface, #171A21); }
```

The Notes editor (`src/notes-editor/src/notes.css`) already maps `--hub-*` to its own short names with fallbacks;
that pattern (one block of `--x: var(--hub-x, fallback)` at the top) is the recommended way to adopt this.

---

## Module checklist

For every module page, and the basis for a later shared **hub-kit** template (a starter CSS file that declares
all fallbacks once, plus base styles for buttons, inputs, cards, menus and tables).

**Tokens**
- [ ] No hard-coded colours, sizes or durations: everything goes through a `--hub-*` variable with a fallback.
- [ ] Fallbacks match the values in this document (hub-kit will hold them in one place).
- [ ] The page listens for the `hubtheme` event if it draws anything in canvas/SVG with theme colours.
- [ ] Both `data-hub-theme="dark"` and `"light"` look right (switch Orpheus to Daylight and back).

**Colour**
- [ ] One accent-filled primary action per view; no accent headings or tinted panels.
- [ ] Input/checkbox borders use `--hub-line-strong`; `--hub-line` only for decorative dividers.
- [ ] Status shown with colour **and** an icon or words.
- [ ] Any new colour pair checked: text ≥4.5:1, borders and focus ≥3:1.

**Layout and type**
- [ ] Spacing only from `--hub-space-*`; bigger gaps between groups than within them.
- [ ] App text uses `--hub-type-ui`; long reading text uses `--hub-type-reading` and `max-width: var(--hub-measure)`.
- [ ] Nothing below 12px; no weights below 400.
- [ ] Number columns right-aligned with `tabular-nums`.

**Depth**
- [ ] Cards on `--hub-surface` without drop shadows; shadows only on menus, popovers and dialogs.
- [ ] Glass only on floating layers, with an opaque fallback.

**Interaction and motion**
- [ ] Every control has hover, pressed, `:focus-visible` (`--hub-focus-ring`) and disabled states.
- [ ] Clickable things are at least 24×24px; standard controls 32px tall.
- [ ] Only `transform`/`opacity` are animated, with `--hub-duration-*` and `--hub-ease-*`; no `transition: all`.
- [ ] The reduced-motion block is included.
- [ ] Esc closes overlays; Tab order makes sense; focus never hidden.

**States**
- [ ] Loading: nothing under ~300ms, skeleton for 1–10s, progress + cancel over 10s.
- [ ] Empty: says what goes here and offers one action; never "No data" while loading.
- [ ] Errors: next to the cause, plain words, keep what the user typed.

---

## Proposal: restyling Orpheus's own windows

Not done in this change; proposed as follow-up work.

1. **Use the same tokens in WPF.** Add `DesignTokens` equivalents to `Themes/Styles.xaml` (spacing as `Thickness`
   resources, type sizes, `Duration` resources for 100/150/200/300ms, and `KeySpline` easing that matches the
   cubic-beziers) so the hub and modules are built from one scale.
2. **Tune the Midnight default toward the research palette:** subtext `#8A91A5` → about `#A3A9B4` (6.1 → ~8:1),
   corner radius 14 → 12, and add the derived `LineStrong`, `Danger/Success/Warning` brushes to `ThemeService`
   (the WPF side currently has none of these).
3. **Add an "Orpheus" preset** with the research palette (bg `#0E0F12`, surface `#16181C`, surface-alt `#1E2127`,
   line `#2A2E36`, text `#ECEEF1`, subtext `#A3A9B4`, accent `#4CC2FF`) and its light twin, then consider making it
   the default for new installs only (existing users keep their theme).
4. **Rose and Daylight accents** are at 3.5:1 and about 4.5:1 (borderline) on their backgrounds: darken them
   slightly so links pass 4.5:1 with room to spare.
5. **Audit windows against the checklist above**, especially: focus visuals on custom-templated buttons, input
   borders (use `LineStrong`), animation durations, and that the animated backgrounds stop when Windows animation
   effects are off.
6. **Ship hub-kit**: a small CSS file (and React snippet) holding every fallback and the base styles, which new
   modules copy from a template, so each module isn't redoing this by hand.

To check theme presets after changing them: `uv run --no-project python scripts/theme-contrast.py`.
