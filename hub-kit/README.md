# hub-kit

The shared look for Orpheus module pages: one CSS file, plus a small React file for the two parts that need keyboard
behaviour. The reasons behind the values are in [docs/design-language.md](../docs/design-language.md).

| File | Copy into a module? | What it is |
|---|---|---|
| `hub-kit.css` | yes | Every `--hub-*` variable with its Graphite value (and Paper for light), and the `hk-*` classes |
| `HubKit.tsx` | React modules only | `Tabs`, `Menu` and `useHubTheme` |
| `demo.html`, `demo.js` | no | Every component on one page. Open `demo.html` in a browser |
| `check.js` | no | Finds contrast, focus, size and sideways-scroll problems on a page |

![The demo in Graphite](../docs/mockups/hub-kit-graphite.png)

Paper: [hub-kit-paper.png](../docs/mockups/hub-kit-paper.png)

## Using it

1. Copy `hub-kit.css` into the module's UI and load it **before** the module's own CSS. Don't edit the copy: change it
   here and copy it again. The first line has the version.
2. Lay the page out as below and use the `hk-*` classes. For anything the kit doesn't cover, write module CSS with
   `var(--hub-…)`. No fallbacks are needed, because the kit declares every variable.
3. In React, copy `HubKit.tsx` too. Buttons, cards and so on are plain elements with a class.

Inside Orpheus the hub sets the variables on `<html>`, which beats the values in the file, so the page follows the
user's scheme with no extra work.

## Module shell rules

Orpheus already draws the frame round a module: its title bar shows the module's name and state, with reload, restart
and stop buttons. The page is only the inside.

1. **No brand header.** No logo, module name, tagline or version at the top. The page starts with its nav, or straight
   away with content. A view's title (`hk-title`) names the view ("Transactions"), not the module.
2. **No accent of its own.** Never set `--hub-accent` or use a brand colour. The hub's scheme picks the accent. No theme
   picker or dark-mode switch inside Orpheus either.
3. **One inner nav at most**, flat, with an accent marker on the current view. Use `hk-tabs` across the top or, when the
   views don't fit on one line, `hk-tabs-side` down the left. Never both, and no second row of tabs under the first.
   With only one view, no nav.
4. **One primary button per view** (`hk-primary`), for the thing people came to do. Everything else is the plain outlined
   button. A view with no obvious main action has none.
5. **Panels are a surface and a 1px line.** No shadows, gradients or background pictures. Shadows are for menus and
   dialogs. Two exceptions: the page's faint corner glow (`hk-ambient` on `<body>`), and one tinted `hk-focal` card.
6. **When opened outside Orpheus** the page looks the same (Graphite). If it needs its name there, put it in `<title>`.
7. **The front page answers "what needs me?" first.** One `hk-focal` card at the top left, with a short `hk-headline` that
   says it in words and the button that deals with it. Everything else on the page is quieter.

```html
<link rel="stylesheet" href="hub-kit.css">
<link rel="stylesheet" href="module.css">

<main class="hk-page">
  <nav class="hk-tabs" aria-label="Finigan">
    <a class="hk-tab" href="#accounts" aria-current="page">Accounts</a>
    <a class="hk-tab" href="#bills">Bills <span class="hk-count">3</span></a>
  </nav>
  <div class="hk-row hk-row-between">
    <h1 class="hk-title">Accounts</h1>
    <button class="hk-btn hk-primary">Import statement</button>
  </div>
  <section class="hk-stack">
    <h2 class="hk-label">Key numbers</h2>
    <div class="hk-grid"> <div class="hk-card">…</div> </div>
  </section>
</main>
```

With a side nav, wrap both: `<div class="hk-split"><nav class="hk-tabs hk-tabs-side">…</nav><main class="hk-page">…</main></div>`.

## Classes

| For | Classes |
|---|---|
| Layout | `hk-page`, `hk-split` (side nav + page), `hk-stack` (column), `hk-row` + `hk-row-between`, `hk-grid` (cards) |
| Text | `hk-title`, `hk-subtitle`, `hk-text`, `hk-caption`, `hk-reading`, `hk-label` (uppercase section label), `hk-mono`, `hk-figure` (one big number) |
| Status text | `hk-danger`, `hk-success`, `hk-warning`: always with a word or sign too, e.g. `▲ 1.6%` |
| Buttons | `hk-btn`, plus `hk-primary`, `hk-danger`, `hk-quiet` (no outline), `hk-small`, `hk-icon` (needs an `aria-label`) |
| Inputs | `hk-field` round a label, an `hk-input` (input, select or textarea) and an `hk-caption` or `hk-error`; set `aria-invalid="true"` on a wrong one |
| Choices | `<label class="hk-check">` round a checkbox or radio; `hk-switch` on the checkbox makes a switch |
| Cards | `hk-card`; `hk-flush` lets a table reach the edges |
| Tables | `hk-table`, `hk-num` on the `th` and `td` of number columns, `hk-dense`, `hk-table-wrap` to scroll a wide one, `aria-selected="true"` on a row |
| Nav | `hk-tabs`, `hk-tabs-side`, `hk-tab`, `hk-count`; mark the current one with `aria-selected="true"` or `aria-current="page"` |
| Menus | `hk-menu-anchor`, `hk-menu` (`data-open` shows it, `hk-menu-right` lines up the right edges), `hk-menu-item` |
| Badges | `hk-badge`, plus `hk-success`, `hk-warning`, `hk-danger` or `hk-live` (working now) |
| Front page | `hk-ambient` (on `<body>`), `hk-wide` (wide card + narrow card), `hk-two`, `hk-four`, `hk-focal` + `hk-headline` + `hk-foot`, `hk-bar`, `hk-list` (with `hk-grow`, `hk-clip`), `hk-count hk-hot` |
| Nothing to show | `hk-empty`: a title, why it's empty, and one button |

Good to know:
- A menu is cut off inside anything with `overflow: hidden` or `auto`, such as `hk-flush` and `hk-table-wrap`. Put it
  outside.
- `Tabs` and `Menu` in `HubKit.tsx` handle the arrow keys, Home, End and Esc. A module without React has to add that
  itself, or use links in a `<nav>`, which need no script. Inside `<Tabs side>`, wrap each view in `hk-page`.
- Canvas and chart code doesn't follow the theme by itself: use `useHubTheme()`, or listen for `hubtheme` on `window`.

## Checking a change

```powershell
cd src/Orpheus
dotnet run -- --hubkit ../../hub-kit $env:TEMP\hub-kit   # hubkit.txt, and pictures in Graphite and Paper
```

This opens the demo in the browser modules use and checks that the values in `hub-kit.css` are exactly what Orpheus
sends, then runs `check.js` in every scheme and in a narrow window. It exits with 1 if anything fails. It doesn't
touch your settings. If you change a token in `DesignTokens.cs`, or the Graphite or Paper scheme, change `hub-kit.css`
too; this check tells you which value is wrong.

For a module page, paste `check.js` into the browser console (F12).
