// Checks a page drawn with hub-kit, using the colours the browser really shows. `Orpheus --hubkit` runs it on the demo;
// it also works on any module page: paste it into the browser console (F12). The result is a list of problems.
//
// - Every visible piece of text: at least 4.5:1 against what's behind it (3:1 if large).
// - Every input, checkbox and outlined button: a border or fill at least 3:1 against what's behind it.
// - Text colours on hovered rows and menu items, which can't be seen without a mouse.
// - Everything focusable shows a focus ring; everything clickable is at least 24px; nothing is below 12px.
// - The page doesn't scroll sideways.
// - Loading parts say what they are: progress bars have a name and sensible values, spinners have words, skeletons are
//   hidden from screen readers, busy buttons are also aria-disabled and are as wide as when idle. The progress fill
//   shows up against its track.
(() => {
  "use strict";
  const problems = [];
  let checked = 0, lowest = { ratio: 99, what: "" };

  // A canvas turns any CSS colour (hex, rgba, color-mix) into red, green, blue and alpha.
  const ctx = Object.assign(document.createElement("canvas"), { width: 1, height: 1 }).getContext("2d", { willReadFrequently: true });
  function rgba(css) {
    ctx.clearRect(0, 0, 1, 1);
    ctx.fillStyle = css;
    ctx.fillRect(0, 0, 1, 1);
    const [r, g, b, a] = ctx.getImageData(0, 0, 1, 1).data;
    return [r, g, b, a / 255];
  }
  const over = (top, under) => [0, 1, 2].map((i) => top[i] * top[3] + under[i] * (1 - top[3])).concat(1);
  function luminance(c) {
    const [r, g, b] = c.map((v) => ((v /= 255) <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }
  function contrast(a, b) {
    const x = luminance(a), y = luminance(b);
    return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
  }

  /** The colour behind an element: its own background and its ancestors', stacked. */
  function ground(el) {
    const layers = [];
    for (let e = el; e; e = e.parentElement) {
      const c = rgba(getComputedStyle(e).backgroundColor);
      if (c[3] > 0) layers.push(c);
      if (c[3] >= 1) break;
    }
    return layers.reduceRight((under, top) => over(top, under), [255, 255, 255, 1]);
  }

  const name = (el) => {
    const cls = typeof el.className === "string" && el.className ? "." + el.className.trim().replace(/\s+/g, ".") : "";
    return `${el.tagName.toLowerCase()}${cls} "${(el.textContent || el.id || "").trim().slice(0, 30)}"`;
  };
  function need(ratio, min, what) {
    checked++;
    if (min === 4.5 && ratio < lowest.ratio) lowest = { ratio, what };
    if (ratio < min) problems.push(`${ratio.toFixed(2)}:1, needs ${min}: ${what}`);
  }

  const visible = (el) => el.checkVisibility({ visibilityProperty: true, opacityProperty: true });
  // Disabled controls are faded on purpose, and WCAG doesn't ask them to meet a ratio. A busy button isn't faded and
  // keeps the focus, so it is checked like any other.
  const disabled = (el) => el.closest(":disabled, [aria-disabled=true]:not([aria-busy=true])") || el.closest("label")?.querySelector(":disabled");

  for (const el of document.body.querySelectorAll("*")) {
    if (!visible(el) || disabled(el) || el.closest("svg, script, style, .hk-sr")) continue;
    const style = getComputedStyle(el);
    const isField = el.matches("input:not([type=checkbox], [type=radio]), textarea, select");
    const hasText = isField || [...el.childNodes].some((n) => n.nodeType === 3 && n.data.trim());
    // A busy icon button's glyph is see-through on purpose: the ring stands in for it.
    if (hasText && !el.matches(".hk-icon[aria-busy=true]")) {
      const size = parseFloat(style.fontSize);
      if (size < 12) problems.push(`${size}px text, the smallest allowed is 12px: ${name(el)}`);
      const large = size >= 24 || (size >= 18.66 && Number(style.fontWeight) >= 700);
      const back = ground(el);
      need(contrast(over(rgba(style.color), back), back), large ? 3 : 4.5, "text " + name(el));
      if (isField && el.placeholder) {
        need(contrast(over(rgba(getComputedStyle(el, "::placeholder").color), back), back), 4.5, "placeholder " + name(el));
      }
    }
    if (el.matches("input, textarea, select, .hk-btn:not(.hk-quiet)")) {
      const back = ground(el.parentElement);
      const edge = contrast(over(rgba(style.borderTopColor), back), back);
      const fill = contrast(ground(el), back);
      need(Math.max(edge, fill), 3, "outline of " + name(el));
    }
  }

  // Loading parts.
  for (const el of document.querySelectorAll("[role=progressbar]")) {
    const attr = (a) => el.getAttribute(a);
    if (!attr("aria-label") && !attr("aria-labelledby")) problems.push("progress bar without a name: " + name(el));
    const min = Number(attr("aria-valuemin") ?? 0), max = Number(attr("aria-valuemax") ?? 100);
    const now = attr("aria-valuenow");
    if (!(max > min)) problems.push(`progress bar with aria-valuemax ${max} not above aria-valuemin ${min}: ${name(el)}`);
    if (now !== null) {
      if (now === "" || !(Number(now) >= min && Number(now) <= max)) problems.push(`progress bar with aria-valuenow "${now}" outside ${min} to ${max}: ${name(el)}`);
      else if (el.matches(".hk-progress")) {
        const shown = Number(getComputedStyle(el).getPropertyValue("--hk-value") || 0);
        if (Math.abs(shown - (now - min) / (max - min)) > 0.01) problems.push(`progress bar draws ${shown} but says ${now} of ${max}: ${name(el)}`);
      }
    }
  }
  for (const el of document.querySelectorAll(".hk-spinner")) {
    if (!el.textContent.trim() && !el.getAttribute("aria-label") && !el.closest("[aria-hidden=true]")) problems.push("spinner without words: " + name(el));
  }
  for (const el of document.querySelectorAll(".hk-skeleton")) {
    if (!el.closest("[aria-hidden=true]")) problems.push("skeleton not aria-hidden: " + name(el));
  }
  for (const el of document.querySelectorAll(".hk-btn[aria-busy=true]")) {
    if (el.getAttribute("aria-disabled") !== "true") problems.push("busy button without aria-disabled: " + name(el));
    const busy = el.getBoundingClientRect().width;
    el.removeAttribute("aria-busy");
    const idle = el.getBoundingClientRect().width;
    el.setAttribute("aria-busy", "true");
    if (Math.abs(busy - idle) > 0.5) problems.push(`busy button changes width, ${idle}px to ${busy}px: ${name(el)}`);
  }

  // Hover and selection, worked out from the variables.
  const root = getComputedStyle(document.documentElement);
  const probe = document.body.appendChild(document.createElement("i"));
  const token = (v) => { probe.style.color = `var(${v})`; return rgba(getComputedStyle(probe).color); };
  if (root.getPropertyValue("--hk-danger-text")) {
    const hover = token("--hub-hover"), panel = token("--hub-surface"), alt = token("--hub-surface-alt");
    const status = ["--hk-danger-text", "--hk-success-text", "--hk-warning-text"];
    const grounds = {
      "a hovered row": [over(hover, panel), ["--hub-text", "--hub-text-2", "--hub-subtext", "--hub-accent", ...status]],
      "a selected row": [over(token("--hub-accent-soft"), panel), ["--hub-text", "--hub-text-2", ...status]],
      "a hovered menu item": [over(hover, alt), ["--hub-text", "--hub-subtext", "--hk-danger-text"]],
      "a hovered primary button": [token("--hk-accent-hover"), ["--hub-on-accent"]],
      "a pressed primary button": [token("--hk-accent-pressed"), ["--hub-on-accent"]],
      "the far end of a primary button": [token("--hub-accent-2"), ["--hub-on-accent"]],
    };
    for (const [where, [back, texts]] of Object.entries(grounds)) {
      for (const t of texts) need(contrast(over(token(t), back), back), 4.5, `${t} on ${where}`);
    }
    const track = over(token("--hub-track"), panel);
    for (const t of ["--hub-accent", "--hub-accent-2"]) need(contrast(over(token(t), track), track), 3, `progress fill ${t} on its track`);
  }
  probe.remove();

  // Focus and size.
  const before = document.activeElement;
  let focusable = 0;
  for (const el of document.querySelectorAll("a[href], button, input, select, textarea, [tabindex]")) {
    if (!visible(el) || disabled(el)) continue;
    const plain = getComputedStyle(el).boxShadow;
    el.focus({ focusVisible: true, preventScroll: true });
    if (document.activeElement === el) {
      focusable++;
      const s = getComputedStyle(el);
      const outlined = s.outlineStyle !== "none" && parseFloat(s.outlineWidth) >= 1 && rgba(s.outlineColor)[3] > 0;
      if (s.boxShadow === plain && !outlined) problems.push("no focus ring: " + name(el));
    }
    // A checkbox counts as big as the label you can click; a link inside a sentence or cell may be text height.
    const box = (el.closest("label") || el).getBoundingClientRect();
    const inText = el.matches("a:not([class])");
    if (!inText && (box.height < 24 || box.width < 24)) problems.push(`${Math.round(box.width)}x${Math.round(box.height)}px, smaller than 24px: ${name(el)}`);
  }
  if (before instanceof HTMLElement) before.focus({ preventScroll: true });
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur();

  const page = document.documentElement;
  if (page.scrollWidth > page.clientWidth) problems.push(`the page scrolls sideways (${page.scrollWidth} > ${page.clientWidth})`);

  return { problems, checked, focusable, lowest: `${lowest.ratio.toFixed(2)}:1 ${lowest.what}` };
})();
