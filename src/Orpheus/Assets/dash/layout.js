// Where panels go. Each screen size keeps its own arrangement: { id: [column, row, width, height] } on a 12-column grid
// (24 on an ultrawide). Moving or resizing one panel makes room by swapping or pushing the others, then closes the gaps.
'use strict';
// Which panels are shown, and their order, is kept for a laptop ("m", and any smaller window) and an ultrawide ("x") separately.
const side = () => st.tier === 'x' ? 'x' : 'm', SCREEN = { m: 'laptop', x: 'ultrawide' };
const bySide = (s) => { for (const [k, all] of [['order', 'orders'], ['hidden', 'hiddens']]) Object.defineProperty(s, k, { configurable: true, get: () => s[all][side()], set: (v) => { s[all][side()] = v; } }); return s; };
const COLS = { x: 24, m: 12, s: 12 };
// Which way the Swarm is shown on each screen size: "style:side" (see heroes.js), or "style:own" once it's been moved by hand.
const USUAL = { m: 'beside:right', x: 'under:centre' }, SIDE = { beside: 'right', under: 'centre', classic: 'centre' };
const heroKey = (t = st.tier) => { const k = t === 'x' ? 'x' : 'm'; return loc.setup.hero?.[k] || USUAL[k]; };
const placedKey = (t) => loc.setup.placed?.[t] || USUAL[t === 'x' ? 'x' : 'm'];
const classic = () => st.tier !== 'xs' && heroKey().startsWith('classic'); // the Swarm and a summary in one panel, no separate card
const planOf = (t, key = heroKey(t)) => PLANS[t][key] || PLANS[t][key.split(':')[0] + ':' + SIDE[key.split(':')[0]]];
const REST = { m: [3, 5], x: [4, 6], s: [2, 6] }; // the others: how many in a row, and how tall
const SIZES = { s: { m: 3, s: 4, x: 4 }, m: { m: 4, s: 6, x: 6 }, l: { m: 6, s: 8, x: 10 }, f: { m: 12, s: 12, x: 24 } };
const TALLS = { s: { m: 4, s: 5, x: 5 }, n: { m: 5, s: 6, x: 6 }, t: { m: 8, s: 10, x: 9 } };
const least = (id) => typeOf(id) === 'hero' ? (classic() ? [st.tier === 'x' ? 8 : 6, 6] : [3, 5]) : typeOf(id) === 'numbers' ? [4, 3] : [3, 3];
const usual = (id, t) => { // a panel's size before anyone has changed it: [width, height]
  const { size, tall } = pan(id).s, p = P[typeOf(id)], plan = planOf(t)[id];
  return [SIZES[size]?.[t] || plan?.[2] || p.w?.[t] || COLS[t] / REST[t][0], tall ? TALLS[tall === '1' ? 't' : 'n'][t] : plan?.[3] || (p.short ? 3 : p.tall ? TALLS.t[t] - 1 : REST[t][1])];
};

const hit = (a, b) => a[0] < b[0] + b[2] && b[0] < a[0] + a[2] && a[1] < b[1] + b[3] && b[1] < a[1] + a[3];
const copy = (L) => Object.fromEntries(Object.entries(L).map(([k, v]) => [k, [...v]]));
const reading = (L) => Object.keys(L).sort((a, b) => L[a][1] - L[b][1] || L[a][0] - L[b][0]);
/** Sorts out overlaps. The lead stays put; what it lands on goes above it if there's room, else below. Then everything floats up. */
function settle(L, lead) {
  const put = {}, free = (r) => !Object.values(put).some((o) => hit(r, o)), up = (r) => { while (r[1] > 0 && free([r[0], r[1] - 1, r[2], r[3]])) r[1]--; return r; };
  if (lead) put[lead] = L[lead];
  for (const id of reading(L)) {
    if (id === lead) continue;
    const r = [...L[id]];
    if (lead && hit(r, L[lead])) { const y = r[1]; r[1] = L[lead][1] - r[3]; if (r[1] < 0 || !free(r)) r[1] = Math.max(y, L[lead][1] + L[lead][3]); }
    while (!free(r)) r[1]++;
    put[id] = lead ? r : up(r);
  }
  if (!lead) return put;
  return settle(put);
}
/** Moves a panel to a column and row, starting from arrangement L. */
function shift(L, id, x, y, cols) {
  const o = L[id], n = copy(L), me = n[id]; me[0] = Math.max(0, Math.min(cols - me[2], x)); me[1] = Math.max(0, y);
  for (const [k, c] of Object.entries(n)) {
    if (k === id || !hit(me, c)) continue;
    const wide = Math.min(me[0] + me[2], c[0] + c[2]) - Math.max(me[0], c[0]);
    if (me[0] !== o[0] && c[2] <= o[2] && !hit([o[0], c[1], o[2], 1], [c[0], c[1], c[2], 1]) && wide * 2 >= Math.min(me[2], c[2])) { // side by side: change places
      c[0] = o[0] + Math.max(0, Math.min(o[2] - c[2], c[0] - me[0])); c[1] = Math.max(0, o[1] + Math.max(0, c[1] - me[1]));
    } else if (me[1] > o[1] && me[1] + me[3] > c[1] + c[3] / 2) me[1] = Math.max(me[1], c[1] + c[3] - me[3], o[1] + c[3]); // past the middle of the one below
  }
  return settle(n, id);
}
function stretch(L, id, w, h, cols) {
  const n = copy(L), r = n[id], [lw, lh] = least(id); r[2] = Math.max(lw, Math.min(cols - r[0], w)); r[3] = Math.max(lh, Math.min(24, h));
  return settle(n, id);
}
function insert(L, id, size, cols, next) { // before another panel, or in the first space it fits
  const [w, h] = [Math.min(cols, size[0]), size[1]];
  if (next) { L[id] = [Math.min(L[next][0], cols - w), L[next][1], w, h]; return settle(L, id); }
  for (let y = 0; ; y++) for (let x = 0; x + w <= cols; x++) { const r = [x, y, w, h]; if (!Object.values(L).some((o) => hit(r, o))) { L[id] = r; return L; } }
}
/** The starting arrangement: the plan, its empty places filled by other panels, then the rest in even rows. */
function plan(t, ids, key) {
  const cols = COLS[t], L = {}, [per, h] = REST[t], to = planOf(t, key); let rest = ids.filter((id) => !to[id]);
  const wide = rest.filter((id) => P[typeOf(id)].short); rest = rest.filter((id) => !wide.includes(id));
  for (const [id, r] of Object.entries(to)) { const who = ids.includes(id) ? id : rest.shift(); if (who) L[who] = [...r]; }
  let y = Math.max(0, ...Object.values(L).map((r) => r[1] + r[3]));
  for (const id of wide) { L[id] = [0, y, cols, 3]; y += 3; }
  for (let rows = Math.ceil(rest.length / per); rows > 0; rows--, y += h) { const row = rest.splice(0, Math.ceil(rest.length / rows)); row.forEach((id, i) => { const a = Math.round(i * cols / row.length); L[id] = [a, y, Math.round((i + 1) * cols / row.length) - a, h]; }); }
  return settle(L);
}
/** Where everything on show goes now. A row or column of -1 (from Orpheus) means "put me before the next in order"; a size of 0, "my usual size". */
function spots(t, ids) {
  const saved = loc.setup.spots[t], cols = COLS[t];
  if (!saved || !Object.keys(saved).length) return [plan(t, ids), true];
  let L = {}, fresh = false; const later = [];
  for (const id of ids) {
    const r = saved[id], u = usual(id, t), w = Math.min(cols, r?.[2] || u[0]), h = r?.[3] || u[1];
    if (!r || r[0] < 0) { later.push([id, [w, h]]); fresh = true; continue; }
    if (!r[2] || !r[3]) fresh = true;
    L[id] = [Math.min(r[0], cols - w), r[1], w, h];
  }
  L = settle(L);
  const o = order(); // a new one with no place of its own goes last; one that was moved goes before whatever follows it
  for (const [id, size] of later) L = insert(L, id, size, cols, saved[id] ? o.slice(o.indexOf(id) + 1).find((x) => L[x]) : null);
  return [L, fresh];
}

/** A different way of showing the Swarm was picked, here or in Settings. An arrangement that's never been changed becomes the
 *  new plan; in one of your own, only the Swarm and its card move, and whatever was in their way goes to the nearest free space. */
function rehero(t, ids) {
  const to = heroKey(t), from = placedKey(t), saved = loc.setup.spots[t]; if (to === from) return;
  loc.setup.placed = { ...loc.setup.placed, [t]: to };
  if (!saved || !Object.keys(saved).length) return tell(true);
  const same = (a, b) => JSON.stringify(sorted(a)) === JSON.stringify(sorted(b)), L = Object.fromEntries(Object.entries(saved).filter(([id, r]) => r[0] >= 0 && r[2] && r[3] && (ids.includes(id) || (id === 'focus' && !from.startsWith('classic') && !hidden().has(id)))));
  const next = same(settle(copy(L)), plan(t, Object.keys(L), from)) ? plan(t, ids) : around(t, L, ids);
  loc.setup.spots[t] = { ...saved, ...next }; tell();
}
function around(t, L, ids) {
  const cols = COLS[t], put = {}, late = [], free = (r) => !Object.values(put).some((o) => hit(r, o));
  for (const id of ['hero', 'focus']) if (ids.includes(id) && planOf(t)[id]) put[id] = [...planOf(t)[id]];
  for (const id of reading(L)) if (ids.includes(id) && !put[id]) { if (free(L[id])) put[id] = [...L[id]]; else late.push(id); }
  for (const id of late) {
    const [x0, y0, w, h] = L[id]; let best = null, far = 1e9;
    for (let y = 0; y <= y0 + 60; y++) for (let x = 0; x + w <= cols; x++) { const d = Math.abs(x - x0) + Math.abs(y - y0) * 2; if (d < far && free([x, y, w, h])) { best = [x, y, w, h]; far = d; } }
    put[id] = best;
  }
  return settle(put);
}
/** Picks a way of showing the Swarm for this size of screen, and brings the Swarm back if it had been removed. */
function setHero(key) {
  const was = snap(); past.push(was);
  loc.setup.hero = { ...loc.setup.hero, [st.tier === 'x' ? 'x' : 'm']: key }; loc.setup.hidden = (loc.setup.hidden || []).filter((id) => id !== 'hero' && (id !== 'focus' || key.startsWith('classic')));
  if (heroKey() === placedKey(st.tier)) loc.setup.placed = { ...loc.setup.placed, [st.tier]: '' };
  glide(place); draw(); cores(); tray(); toast('Moved. Your other panels made room.', 'Undo', () => restore(was));
}

let now1 = {}, keepSoon = 0, look1 = null; // the arrangement on screen
const gap = () => st.tier === 'x' ? Math.max(24, Math.min(40, Math.round(innerHeight / 36))) : { m: 32, s: 20, xs: 16 }[st.tier]; // the same everywhere on screen; a short ultrawide gets smaller ones
function layout() {
  const w = innerWidth, t = w >= 2200 ? 'x' : w >= 1180 ? 'm' : w >= 760 ? 's' : 'xs';
  if (st.tier !== t || !st.told) { st.told = 1; send({ t: 'screen', tier: t }); }
  st.tier = t; for (const k of ['x', 'm', 's', 'xs']) document.body.classList.toggle(k, k === t);
  document.body.style.setProperty('--gap', gap() + 'px');
  if (st.page === 'today' || !loc.setup.panels) return;
  if (side() === 'x' && !loc.setup.wide) { loc.setup.wide = true; loc.setup.orders.x = [...loc.setup.orders.m]; loc.setup.hiddens.x = [...loc.setup.hiddens.m]; tell(true); } // a first ultrawide starts as the laptop is
  const now2 = side() + classic(); if (look1 !== now2) { if (look1 && look1[0] !== now2[0]) past.length = 0; look1 = now2; return place(); } // the other size has its own panels; the card comes and goes with the style
  const g = $('dashboard'), ids = visible();
  cards.hero?.classList.toggle('classic', classic());
  if (t === 'xs') { now1 = {}; for (const id of ids) { cards[id].style.gridArea = ''; cards[id].style.order = ''; } g.style.gridAutoRows = ''; return; }
  if (!st.trial) rehero(t, ids);
  const [L, fresh] = st.trial ? [st.trial, false] : spots(t, ids);
  show(L);
  // Rows stretch so the first screenful fits the window exactly, when it's near enough.
  const rows = Math.max(...Object.values(planOf(t)).map((r) => r[1] + r[3])), room = innerHeight - g.offsetTop - (t === 'x' ? 32 : 24), u = (room - (rows - 1) * gap()) / rows;
  g.style.gridAutoRows = Math.max(t === 'x' ? 22 : 18, Math.min(t === 'x' ? 44 : 30, u)).toFixed(2) + 'px';
  clearTimeout(keepSoon);
  if (fresh) keepSoon = setTimeout(() => { if (st.tier === t && !st.trial) { loc.setup.spots[t] = { ...loc.setup.spots[t], ...now1 }; tell(true); } }, 4000); // once modules have had time to say hello
}
function show(L) {
  now1 = L;
  for (const [id, r] of Object.entries(L)) { cards[id].style.gridArea = `${r[1] + 1} / ${r[0] + 1} / span ${r[3]} / span ${r[2]}`; }
}
/** Runs f, then slides every panel from where it was to where it is. */
function glide(f, skip) {
  if (still.matches || st.page === 'today') return f();
  const was = new Map(); for (const [id, c] of Object.entries(cards)) if (!c.hidden && !T[id]) was.set(id, [c.offsetLeft, c.offsetTop]);
  f();
  for (const [id, [x, y]] of was) { const c = cards[id]; if (!c || c.hidden || id === skip) continue; const dx = x - c.offsetLeft, dy = y - c.offsetTop; if (dx || dy) c.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.2,0,0,1)' }); }
}
/** Sends the arrangement to Orpheus. auto: Orpheus or the page worked it out, you didn't choose it. */
function tell(auto) { send({ t: 'layout', side: side(), order: loc.setup.order, hidden: loc.setup.hidden, spots: loc.setup.spots, hero: loc.setup.hero, placed: loc.setup.placed, auto: !!auto }); }

// ------------------------------------------------------------ changing it
const past = [];
const snap = () => ({ order: [...(loc.setup.order || [])], hidden: [...(loc.setup.hidden || [])], spots: JSON.parse(JSON.stringify(loc.setup.spots || {})), hero: { ...loc.setup.hero }, placed: { ...loc.setup.placed } });
function restore(s) { glide(() => { Object.assign(loc.setup, JSON.parse(JSON.stringify(s))); tell(); place(); }); draw(); }
function keep(L, was = now1) { // a new arrangement for this screen size; the order follows it, top left to bottom right
  past.push(snap()); if (past.length > 40) past.shift();
  if (L.hero && now1.hero && String(L.hero) !== String(was.hero)) { const k = heroKey().split(':')[0] + ':own', side = st.tier === 'x' ? 'x' : 'm'; loc.setup.hero = { ...loc.setup.hero, [side]: k }; loc.setup.placed = { ...loc.setup.placed, [st.tier]: k }; if (side === 'm') loc.setup.placed.m = loc.setup.placed.s = k; }
  loc.setup.spots[st.tier] = { ...loc.setup.spots[st.tier], ...L };
  const on = reading(L), off = full().filter((id) => !on.includes(id)); loc.setup.hidden = [...hidden()]; loc.setup.order = [...on, ...off]; tell(); place(); tray();
}
/** One step in a direction: as far as it takes to change something. */
function nudge(id, dx, dy) {
  if (st.tier === 'xs') return dy && move(id, dy);
  const L = now1, cols = COLS[st.tier], r = L[id], key = JSON.stringify(L);
  for (let i = 1; i <= 30; i++) { const x = r[0] + dx * i, y = r[1] + dy * i; if (x < 0 || y < 0 || x + r[2] > cols) return; const n = shift(L, id, x, y, cols); if (JSON.stringify(sorted(n)) !== JSON.stringify(sorted(JSON.parse(key)))) { glide(() => keep(n)); return cards[id].scrollIntoView({ block: 'nearest', behavior: still.matches ? 'auto' : 'smooth' }); } }
}
const sorted = (L) => Object.entries(L).sort((a, b) => a[0] < b[0] ? -1 : 1);
function resize(id, w, h) { if (st.tier === 'xs') return; const r = now1[id]; glide(() => keep(stretch(now1, id, w || r[2], h || r[3], COLS[st.tier]))); soon(); }
function move(id, by) { const off = hidden(), o = full(), v = o.filter((x) => !off.has(x)), to = v[v.indexOf(id) + by]; if (!to) return; const i = o.indexOf(id), j = o.indexOf(to); [o[i], o[j]] = [o[j], o[i]]; save(o, off); }
function save(o, h) { loc.setup.order = o; loc.setup.hidden = [...h]; tell(); glide(() => { place(); }); draw(); }

function tray() {
  const e = $('tray'), on = st.arrange && st.page === 'dashboard'; e.hidden = !on; if (!on) return;
  e.innerHTML = `<span>${st.tier === 'xs' ? 'Use the arrows to move panels.' : 'Drag to move. Drag a corner to resize. Arrow keys work too: add Shift to resize.'}</span><button data-ui="unmove" ${past.length ? '' : 'disabled'}>Undo</button><button data-ui="reset">Put everything back</button>`;
}
function arrange() {
  const on = st.arrange && st.page === 'dashboard';
  document.body.classList.toggle('arranging', on); tray();
  if (!on) return document.querySelectorAll('.arr').forEach((e) => e.remove());
  for (const id of visible()) {
    if (cards[id].querySelector('.arr')) continue;
    const a = document.createElement('div'), n = esc(nameOf(id)); a.className = 'arr'; a.tabIndex = 0; a.setAttribute('role', 'group'); a.setAttribute('aria-label', `${nameOf(id)}: arrow keys move it, Shift and arrow keys resize it`);
    a.innerHTML = `<div class="tag"><b>${n}</b><button data-hide="${id}">Remove</button></div>${st.tier === 'xs' ? `<div class="tag"><button data-move="-1" aria-label="Move ${n} up">↑</button><button data-move="1" aria-label="Move ${n} down">↓</button></div>` : '<i class="grip" title="Drag to resize"></i>'}`;
    cards[id].append(a);
  }
}
function arranging(on, id) { st.arrange = on; if (on) past.length = 0; arrange(); topBar(); layout(); if (id) cards[id]?.querySelector('.arr')?.focus({ preventScroll: true }); }

let held = null;
document.addEventListener('pointerdown', (e) => {
  const a = e.target.closest?.('.arr'); if (!a || e.button || e.target.closest('button') || st.tier === 'xs') return;
  const c = a.parentElement, id = c.dataset.id, g = $('dashboard'), gp = gap(), cs = getComputedStyle(g);
  held = { id, c, sized: !!e.target.closest('.grip'), from: copy(now1), key: '', px: e.clientX, py: e.clientY, sy: scrollY, x0: c.offsetLeft, y0: c.offsetTop, w0: c.offsetWidth, h0: c.offsetHeight, cw: (g.clientWidth + gp) / COLS[st.tier], rh: parseFloat(cs.gridAutoRows) + gp, gx: g.offsetLeft, gy: g.offsetTop, gap: gp };
  a.setPointerCapture(e.pointerId); c.classList.add('held'); a.focus({ preventScroll: true }); e.preventDefault();
});
function dragTo(e) {
  const h = held, dx = e.clientX - h.px, dy = e.clientY - h.py + scrollY - h.sy, cols = COLS[st.tier]; h.last = e;
  let L, key;
  if (h.sized) { const r = h.from[h.id], w = Math.round((h.w0 + dx + h.gap) / h.cw), t = Math.round((h.h0 + dy + h.gap) / h.rh); key = w + ',' + t; if (key !== h.key) L = stretch(h.from, h.id, w, t, cols); }
  else { const x = Math.round((h.x0 - h.gx + dx) / h.cw), y = Math.round((h.y0 - h.gy + dy) / h.rh); key = x + ',' + y; if (key !== h.key) L = shift(h.from, h.id, x, y, cols); }
  if (L) { h.key = key; glide(() => { st.trial = L; show(L); }, h.id); }
  if (!h.sized) h.c.style.transform = `translate(${h.x0 + dx - h.c.offsetLeft}px, ${h.y0 + dy - h.c.offsetTop}px)`;
}
document.addEventListener('pointermove', (e) => { if (held) dragTo(e); });
setInterval(() => { // near the top or bottom edge, the page scrolls under what you're holding
  const y = held?.last?.clientY; if (y === undefined) return;
  const by = y < 50 ? -14 : y > innerHeight - 50 ? 14 : 0; if (by) { scrollBy(0, by); dragTo(held.last); }
}, 16);
function letGo(drop) {
  const h = held; if (!h) return; held = null;
  const L = st.trial; st.trial = null; h.c.classList.remove('held');
  const x = h.c.offsetLeft, y = h.c.offsetTop, t = h.c.style.transform; h.c.style.transform = '';
  if (drop && L) keep(L, h.from); else glide(() => show(h.from), h.id);
  if (t && !still.matches) h.c.animate([{ transform: `translate(${x - h.c.offsetLeft}px, ${y - h.c.offsetTop}px) ${t}` }, { transform: 'none' }], { duration: 200, easing: 'cubic-bezier(.05,.7,.1,1)' });
  soon();
}
document.addEventListener('pointerup', () => letGo(true));
document.addEventListener('pointercancel', () => letGo(false));
document.addEventListener('keydown', (e) => {
  if (held && e.key === 'Escape') { e.stopPropagation(); return letGo(false); }
  if (st.arrange && (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z' && !e.target.closest('input, textarea')) { e.preventDefault(); return unmove(); }
  if (st.arrange && e.key === 'Escape' && !$('menu') && !document.querySelector('dialog[open]')) return arranging(false);
  const a = e.target.closest?.('.arr'); if (!a || e.target !== a) return;
  const d = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key]; if (!d) return;
  e.preventDefault(); const id = a.parentElement.dataset.id, r = now1[id];
  if (e.shiftKey) { if (r) resize(id, r[2] + d[0], r[3] + d[1]); } else nudge(id, d[0], d[1]);
  a.focus({ preventScroll: true });
}, true);
function unmove() { const s = past.pop(); if (s) { restore(s); arrange(); } }
