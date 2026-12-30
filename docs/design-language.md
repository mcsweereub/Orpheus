# Orpheus design language

**Calm precision, dark-first.** This is the shared look for Orpheus modules: near-black layered surfaces, two
bright accents that work as a pair, exact spacing, short crisp motion, and glass only on floating layers. The "futuristic" feel comes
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
- **Start from [hub-kit](../hub-kit/README.md)**: one CSS file with every variable's Graphite value, so the page also
  works outside Orpheus (e.g. `npm run dev`), plus styles for buttons, inputs, cards, tables, tabs, menus and badges.
  A page without it must give a fallback each time, `padding: var(--hub-space-md, 16px)`, using the tables below.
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
| Danger | `--hub-danger` | design v2: from theme | scheme's own, else dark `#F2545B` / light `#C42B1C` | Errors, destructive actions |
| Success | `--hub-success` | design v2: from theme | scheme's own, else dark `#3DD68C` / light `#0E7A3E` | Done, healthy, rising numbers |
| Warning | `--hub-warning` | design v2: from theme | scheme's own, else dark `#F5B83D` / light `#9A5B00` | Needs attention |
| Hover solid | `--hub-hover-solid` | **new in v2** | scheme, else surface-alt | Opaque hover and selected-nav fill |
| Track | `--hub-track` | **new in v2** | scheme, else a step between line and surface | Empty part of bars and gauges, sidebar edge |
| Text 2 | `--hub-text-2` | **new in v2** | scheme, else between text and subtext | Body text one step below headings |
| Faint | `--hub-faint` | **new in v2** | scheme, else subtext toward bg (still ≥4.5:1) | Labels, units, timestamps |
| Accent glow | `--hub-accent-glow` | **new in v2** | accent at low alpha | A soft halo around a live dot; never a fill |

**New in v3** (`data-hub-design="3"`): `--hub-accent-2` (second accent), `--hub-accent-3` (third accent, for a page's one focal point only), `--hub-accent-gradient` (both, as a fill), `--hub-chart-1`,
`--hub-chart-2`, `--hub-chart-3` (graph colours) and `--hub-font-heading`. A bundled font is handed to pages as a web font, so
modules get it without installing anything.

Design version 2 added the last five rows and made danger/success/warning follow the
scheme. Every name from version 1 still exists with the same meaning; nothing was renamed.

Rules:
- **Accent used sparingly** (F-ACCENT): one accent-filled primary button per view; no accent-tinted sidebars or
  headings.
- **Status colours mean something, never decorate**, and never appear alone: pair them with an icon or words
  ("⚠ Couldn't save") (F-NOTCOLOUR).
- **Text ≥4.5:1; borders that identify controls and focus rings ≥3:1** (F-CONTRAST). Use `--hub-line-strong` for
  input borders; `--hub-line` is too faint for that.
- **Accent as text** (links): fine on every scheme (Paper's blue is the lowest at 5.0:1).

### Schemes

Thirteen schemes share one structure: a near-black (or, for the two light ones, near-white) background, an opaque panel one
step up, a hover step, a track step, a hairline, a strong line and **two accents**. Ember is the default. Corner radius 14.

| Scheme | bg | panel | hover | track | line | line-strong | accent | second accent |
|---|---|---|---|---|---|---|---|---|
| Ember | `#0A0706` | `#130E0C` | `#1C1512` | `#241B17` | `#2D231E` | `#6B5E57` | `#FF8A3D` | `#FF5C93` |
| Graphite | `#050505` | `#0E0F11` | `#16181B` | `#1C1F23` | `#23262B` | `#5F646C` | `#4CC2FF` | `#FF6FA3` |
| Ice | `#05070A` | `#0C1016` | `#131922` | `#18202A` | `#1F2833` | `#5A6675` | `#67E8F9` | `#9D8CFF` |
| Acid | `#050705` | `#0C0F0C` | `#131813` | `#182018` | `#212A21` | `#5B685B` | `#C6FF3D` | `#D27BFF` |
| Violet | `#08070C` | `#0E0D15` | `#15131F` | `#1B1928` | `#272437` | `#64607A` | `#A78BFA` | `#4CD6E8` |
| Rose | `#0A0708` | `#120D0F` | `#1A1316` | `#22181C` | `#31232A` | `#6E6067` | `#FF5C7A` | `#FFA25C` |
| Midnight | `#0A0C12` | `#121620` | `#1A1F2C` | `#20273A` | `#293046` | `#5F6884` | `#7C8CFF` | `#5CE0C8` |
| Ocean | `#060C16` | `#0D1726` | `#142134` | `#1A2A42` | `#21334F` | `#566D8C` | `#38BDF8` | `#4FE3B0` |
| Forest | `#070D0A` | `#0E1713` | `#15211B` | `#1B2A23` | `#24362D` | `#58705F` | `#4FD18B` | `#F2C14E` |
| Sunset | `#100A0D` | `#1A1115` | `#24181E` | `#2D1E26` | `#3A2731` | `#77606B` | `#FF8A5C` | `#C98BFF` |
| Grape | `#0B0812` | `#140F1E` | `#1D162A` | `#251D36` | `#312646` | `#6B5E85` | `#B57CFF` | `#FF7AB8` |
| Paper | `#F5F6F8` | `#FFFFFF` | `#E9ECF1` | `#E2E6EC` | `#D5DAE1` | `#858C96` | `#0062E6` | `#C2337E` |
| Daylight | `#F6F3EE` | `#FFFFFF` | `#EEE9E1` | `#E7E1D7` | `#DCD5CA` | `#8E877B` | `#2F55E0` | `#B8470B` |

Text roles (text, text-2, subtext, faint): dark schemes `#F2F4F7 #C9CFD8 #A3ABB8 #8A93A1`; warm dark ones (Ember, Rose, Sunset)
`#F6F1EE #D2CBC6 #ACA5A1 #968F8B`; light ones `#0B0D10 #2B3038 #4A515C #5B6370`. Text on an accent is `#0B0705` in dark schemes
and white in light ones. Warning, success and danger: dark `#FFB547 #3DDC97 #FF7A7A`, light `#A35500 #0C7F4E #C8283C`.

How they measure (`uv run --no-project python scripts/theme-contrast.py`, which reads the presets from the code; worst of
background and panel, and for text on an accent the worst point of the blend):

| Scheme | text | text-2 | subtext | sub on hover | faint | line-strong | accent | second accent | on accent | status (worst) |
|---|---|---|---|---|---|---|---|---|---|---|
| Ember | 17.1 | 12.0 | 7.9 | 7.4 | 6.0 | 3.1 | 8.2 | 6.6 | 6.9 | 7.6 |
| Graphite | 17.4 | 12.2 | 8.3 | 7.7 | 6.2 | 3.2 | 9.6 | 7.4 | 7.4 | 7.6 |
| Ice | 17.3 | 12.2 | 8.2 | 7.6 | 6.1 | 3.3 | 13.2 | 6.9 | 7.3 | 7.6 |
| Acid | 17.5 | 12.3 | 8.3 | 7.8 | 6.2 | 3.3 | 16.3 | 7.4 | 7.7 | 7.6 |
| Violet | 17.5 | 12.3 | 8.3 | 7.9 | 6.2 | 3.2 | 7.1 | 11.1 | 7.4 | 7.7 |
| Rose | 17.2 | 12.0 | 7.9 | 7.5 | 6.1 | 3.2 | 6.5 | 9.7 | 6.7 | 7.6 |
| Midnight | 16.4 | 11.5 | 7.8 | 7.1 | 5.8 | 3.3 | 6.1 | 11.2 | 6.7 | 7.2 |
| Ocean | 16.3 | 11.5 | 7.8 | 7.0 | 5.8 | 3.4 | 8.4 | 11.1 | 9.4 | 7.1 |
| Forest | 16.6 | 11.6 | 7.9 | 7.2 | 5.9 | 3.4 | 9.4 | 10.9 | 10.3 | 7.2 |
| Sunset | 16.5 | 11.5 | 7.6 | 7.1 | 5.8 | 3.2 | 8.0 | 7.6 | 8.1 | 7.3 |
| Grape | 17.1 | 12.0 | 8.1 | 7.6 | 6.1 | 3.2 | 6.5 | 7.8 | 7.0 | 7.4 |
| Paper | 18.0 | 12.3 | 7.4 | 6.8 | 5.6 | 3.1 | 5.0 | 4.8 | 5.2 | 4.7 |
| Daylight | 17.6 | 12.0 | 7.2 | 6.6 | 5.5 | 3.2 | 5.4 | 4.8 | 5.3 | 4.6 |

**Saved and edited themes** keep working: a theme without a second accent or graph colours gets them worked out from its first
accent. On the first run of this version a listed theme is refreshed to its new colours; a look you made yourself is saved as
"Previous look" before Ember is applied.

### Two accents and graph colours

- Buttons and selected chips are **solid** `--hub-accent`. The selected page in the sidebar is faint, see-through glass with an accent edge.
- The **gradient** (`--hub-accent-gradient`) is for progress only. Never on a button, never behind
  body text, never on a whole panel.
- `--hub-accent` alone is still the focus ring, selection and links.
- **Graphs use `--hub-chart-1` to `-3`**, not the accents: same hues, but adjusted so that marks reach 3:1 on the panel and the
  three can be told apart, including with colour blindness. `Orpheus.exe --selftest` checks every preset and 400 random pairs.
- One series: chart 1. Label lines at their end where there's room, and never rely on colour alone.
- Temperature and rain keep the same blue and orange in every theme, because there the colour carries the meaning.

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

Three fonts, each with one job, all chosen by the user (Settings → Appearance → Fonts):

- `--hub-font-heading` (default **Oxanium**): titles, card names and greetings, at 600 and 15px or more. Never for paragraphs.
- `--hub-font` (default **Geist**): everything you read. Pairings only use text fonts with open shapes and clear small sizes.
- `--hub-font-mono` (default **JetBrains Mono**): code, IDs, timestamps and every number read as a value: clocks, prices,
  percentages. Digits share one width, so columns line up.

They fall back to Segoe UI Variable and Cascadia Mono. A **pairing** sets all three together: characterful titles over plain
text, with numbers that match the text in weight and height. New layouts must survive the widest (Wide, Terminal) and the
narrowest (Cockpit): `ORPHEUS_TEST_DASH=1` with `--capture` checks graph labels in every pairing.

**Section labels** ("MODULES", "KEY NUMBERS"): 12px, uppercase, `--hub-faint`, with `letter-spacing:
var(--hub-label-tracking)` (+0.08em). Use them to name a group, never as a card's own title (long uppercase titles
truncate; card titles are sentence case).

Each type role is a CSS `font` shorthand (weight, size / line-height, family), so one line sets all three:
`font: var(--hub-type-ui)`.

| Variable (**new**) | Value | Use |
|---|---|---|
| `--hub-type-caption` | 400 12px/18px | Labels, captions, timestamps. **12px is the floor** |
| `--hub-type-ui-dense` | 400 13px/20px | Busy tables, sidebars |
| `--hub-type-ui` | 400 14px/23px | **Default app text**: buttons, forms, lists |
| `--hub-type-reading` | 400 16px/26px | Notes, reports, anything read for more than a few lines |
| `--hub-type-subtitle` | 600 20px/28px | Card and section titles |
| `--hub-type-title` | 600 24px/32px | Page title |
| `--hub-type-headline` | 600 32px/40px | Rare: big page headers |
| `--hub-type-display` | 600 40px/48px | Hero number on a dashboard only |
| `--hub-measure` | 49ch | `max-width` for blocks of reading text (45–75 characters per line, F-MEASURE) |

`ch` is the width of the digit 0, which is wider than an average letter, so 49ch holds far more than 49 characters.
Measured at 16px in every font a pairing uses for text (spaces included, full lines only), average characters a line
are 57–69 in the proportional fonts (longest line 75) and 46 in Geist Mono (shortest 41). At the old 70ch they were
83–100. Re-measure after changing the value or the fonts: `uv run --no-project python scripts/measure-line-length.py`.

Rules: never use weights below 400 for UI text (F-WEIGHT); use `600` for emphasis, not colour; layouts must
not break with line-height 1.5 and extra letter spacing (WCAG 1.4.12). The `font` shorthand resets
`font-variant-numeric`, so set `font-variant-numeric: tabular-nums` **after** it on number columns.

---

## Radius and depth

| Variable | Status | Value | Use |
|---|---|---|---|
| `--hub-radius-small` | existing | 0.6 × user's radius (default 7px) | Buttons, inputs, chips, tooltips |
| `--hub-radius` | existing | user's corner radius (default 12px; 14px before v2) | Cards, menus, dialogs |
| `--hub-radius-large` | **new** | 1.33 × user's radius (default 16px) | Full-screen sheets, large hero panels |
| `--hub-highlight` | **new** | dark `rgba(255,255,255,.06)`, light transparent | 1px top/edge highlight on raised dark surfaces |
| `--hub-shadow-overlay` | **new** | dark `0 8px 24px rgba(0,0,0,.45)`, light `0 8px 24px rgba(16,18,22,.14)` | Menus, popovers, dialogs only |
| `--hub-scrim` | **new** | dark `rgba(0,0,0,.55)`, light `rgba(16,18,22,.32)` | Dim layer behind a modal dialog |
| `--hub-glass` | **new** | surface at 72% (dark) / 80% (light) opacity | Background of glass layers (with `backdrop-filter`) |

**Four levels only** (F-DEPTH, F-DARK):

1. **Base**: `--hub-bg`.
2. **Raised** (cards, panels): `--hub-surface`, always opaque, with a 1px `--hub-line` border. No drop shadow.
   (The Instrument schemes are near-black, so the 1px line does the work the inset highlight used to.)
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

### Orpheus's own windows (WPF)

`Themes/Styles.xaml` has no Storyboards. A trigger sets a target on a part of the template, `h:Motion.FadeTo`, `ScaleTo`,
`ScaleYTo` or `SlideTo`, and `Helpers/Motion.cs` eases there with the tokens. With Windows' animation effects off it
jumps to the end state, and nothing scales. A test fails if a template gets a Storyboard.

| Control | What moves |
|---|---|
| Buttons, pills, chips | Hover and selected fill fades in 100ms, out 150ms; press scales to 0.97 |
| Tiles, cards | Hover grows to 1.03 / 1.015; press shrinks to 0.97 / 0.98 (a card is big, so it gives less) |
| Switch | Knob slides 16px in 100ms; track colour fades |
| Tick box | Tick fades and grows in from 0.7 |
| Text and password boxes | Hover border (`Faint`) fades in; accent while focused |
| Menus | Fade and slide 4px in 150ms (upwards if the menu opens above its button) |
| Tooltips | Fade in 150ms; `RadiusSmall` corners |

Popups leave at once (WPF closes the window before anything could fade).

**Waiting.** When you can't say how long:

- `HubProgress` with `IsIndeterminate="True"`: a segment travels along the track.
- `Controls/BusyRing`: a 16px ring for beside text or inside a button (`Fill` = `OnAccentBrush` on an accent button). Set
  `AutomationProperties.Name` to what is busy.

Both loop once per `DurationLoop` (1.2s; a loop isn't a transition, so the 500ms limit doesn't apply), stop when off
screen, and with animations off show still dashes, never a shape that could pass for finished.

To see every state: a Debug build with `--data <scratch> --capture <dir> --part controls`.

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

### Loading

Nobody should see a blank panel, or a "Loading…" that looks stuck.

| Wait | Show |
|---|---|
| Under 300ms | Nothing new, so quick work doesn't flash |
| 300ms to 10s | A still placeholder in the shape of the content, or a busy ring and what's happening |
| Over 10s | Also the step it's on, real progress, or how long it has been |
| Failed or too long | What went wrong in a sentence, and **Try again** |

- **Whole pages in Orpheus** use `Controls/LoadingCover.cs`. `Load(web, name, address)` keeps the cover up until the page
  has loaded, gives up after 30 seconds, and offers "Try again". `Busy(title, step)` is for other work, `Say(title, text, buttons)`
  for a message, and `Lift()` fades the cover out. The cover and the page take turns, because WPF can't draw over an embedded browser.
- **Dashboard panels** use `wait(key, shape)` from `dash.js`, with a shape from `SHAPES`. The card gets `aria-busy="true"` meanwhile.
- Placeholders don't shimmer: moving ones distract. With animations off, the ring is still and the cover goes at once.

---

## Before and after

Examples of what a module's CSS looks like before and after adopting the language. hub-kit already contains the "after"
of each one; these show the reasoning, and are for pages that can't use the kit. (The fallback colours in them are the
old Midnight ones; hub-kit has the current Graphite values.)

### Page and text

```css
/* Before: hard-coded colours, sizes picked by eye */
body { background: #15171c; color: #e6e8ec; font: 15px "Segoe UI"; }
.hint { color: #6b7280; font-size: 11px; }               /* 3.6:1 and below the 12px floor */

/* After */
body {
  background: var(--hub-bg, #0E1014); color: var(--hub-text, #E9EBF1);
  font: var(--hub-type-ui, 400 14px/23px "Segoe UI", system-ui, sans-serif);
}
.hint { color: var(--hub-subtext, #8A91A5); font: var(--hub-type-caption, 400 12px/18px "Segoe UI", sans-serif); }
.article { font: var(--hub-type-reading, 400 16px/26px "Segoe UI", sans-serif); max-width: var(--hub-measure, 49ch); }
```

### Card

```css
/* Before: border + shadow + accent heading, odd padding */
.card { background: #1e2128; border: 1px solid #3a3f4b; border-radius: 10px; padding: 18px;
        box-shadow: 0 4px 12px rgba(0,0,0,.5); }
.card h3 { color: #7c8cff; font-size: 19px; }

/* After: an opaque panel and one hairline, no shadow; heading is neutral and bold */
.card {
  background: var(--hub-surface, #0A0A0A); border-radius: var(--hub-radius, 12px);
  padding: var(--hub-space-md, 16px);
  border: 1px solid var(--hub-line, #2A2A2A);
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
.error { color: var(--hub-danger, #F2545B); font: var(--hub-type-caption, 400 12px/18px sans-serif);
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

For every module page. [hub-kit](../hub-kit/README.md) covers most of it; its `check.js`, pasted into the browser console,
finds contrast, focus, size and sideways-scroll problems.

**Shell** (the hub draws the frame; full rules in [hub-kit/README.md](../hub-kit/README.md#module-shell-rules))
- [ ] No brand header, logo or module name in the page: the hub's title bar names it.
- [ ] No accent colour of its own: `--hub-accent` is never set, only used.
- [ ] One inner nav at most, flat, with an accent marker on the current view.

**Tokens**
- [ ] No hard-coded colours, sizes or durations: everything goes through a `--hub-*` variable.
- [ ] `hub-kit.css` is loaded first and unedited (or every variable has a fallback matching this document).
- [ ] The page listens for the `hubtheme` event if it draws anything in canvas/SVG with theme colours.
- [ ] Both `data-hub-theme="dark"` and `"light"` look right (switch Orpheus to Paper and back).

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
- [ ] Loading: nothing under 1s; 1–10s a spinner for one part or a skeleton for a whole page; over 10s a progress bar or
      named steps, with Cancel where possible ([hub-kit](../hub-kit/README.md#loading-which-to-use)).
- [ ] Empty: says what goes here and offers one action; never "No data" while loading.
- [ ] Errors: next to the cause, plain words, keep what the user typed.

---

## Proposal: restyling Orpheus's own windows

Status after restyle 1/3 (the Instrument look, December 2026; before/after captures in `docs/mockups/restyle-*.png`):
steps 1, 2, 4 and 5 are **done or superseded**, 3 is superseded by the Instrument schemes, and 6 was done in restyle 2/3.

1. ✅ **Done.** **Use the same tokens in WPF.** Add `DesignTokens` equivalents to `Themes/Styles.xaml` (spacing as `Thickness`
   resources, type sizes, `Duration` resources for 100/150/200/300ms, and `KeySpline` easing that matches the
   cubic-beziers) so the hub and modules are built from one scale. `Themes/Styles.xaml` now holds type sizes,
   spacing, durations and easings, plus `SectionLabel` and `Mono` styles.
2. ✅ **Superseded.** Graphite replaced Midnight as the default, radius is 12, and `ThemeService` has LineStrong,
   Track, Hover, Text2, Faint, Danger, Success and Warning brushes. Midnight itself is unchanged. Original text: **Tune the Midnight default toward the research palette:** subtext `#8A91A5` → about `#A3A9B4` (6.1 → ~8:1),
   corner radius 14 → 12, and add the derived `LineStrong`, `Danger/Success/Warning` brushes to `ThemeService`
   (the WPF side currently has none of these).
3. ✅ **Superseded** by the seven Instrument schemes (Ice is close to this palette). Original text: **Add an "Orpheus" preset** with the research palette (bg `#0E0F12`, surface `#16181C`, surface-alt `#1E2127`,
   line `#2A2E36`, text `#ECEEF1`, subtext `#A3A9B4`, accent `#4CC2FF`) and its light twin, then consider making it
   the default for new installs only (existing users keep their theme).
4. ✅ **Partly superseded.** The old light Rose is gone (Rose is now a dark scheme, accent 6.5:1). Daylight's accent
   is still 4.5:1 and unchanged, since it's a classic preset kept as it was. Original text: **Rose and Daylight
   accents** are at 3.5:1 and about 4.5:1 (borderline) on their backgrounds: darken them slightly so links pass
   4.5:1 with room to spare.
5. ✅ **Done.** Custom buttons share a `FocusRing` focus visual; inputs, toggles and outlined buttons use
   LineStrong; the speed dial animates for 300ms; the background effect is off by default, draws one still frame
   when Windows animations are off, and never shows through panels (panels are always opaque, and the card-opacity
   slider was removed). Original text: **Audit windows against the checklist above**, especially: focus visuals on custom-templated buttons, input
   borders (use `LineStrong`), animation durations, and that the animated backgrounds stop when Windows animation
   effects are off.
6. ✅ **Done** (restyle 2/3): [`hub-kit/`](../hub-kit/README.md). Captures: `docs/mockups/hub-kit-graphite.png` and
   `hub-kit-paper.png`. Moving the modules onto it is restyle 3/3. Original text: **Ship hub-kit**: a small CSS file (and
   React snippet) holding every fallback and the base styles, which new modules copy from a template, so each module
   isn't redoing this by hand.

To check theme presets after changing them: `uv run --no-project python scripts/theme-contrast.py`.
