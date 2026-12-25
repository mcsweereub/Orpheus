// The Swarm on the page: the panels it lives in, the words with it, its wires to the modules on Today, and the drawing loop.
'use strict';
const swarm = makeSwarm();
const view = {}; // where the Swarm sits in its panel, easing over when there's text under it
window.orpheusCore = { setState: (s) => voice(['listening', 'talking'].includes(s) ? s : 'idle'), setLevel: (v) => swarm.level(v), word: (w) => swarm.word(w) };
let look = { c1: [255, 138, 61], c2: [255, 92, 147], light: false };
function heroHtml() {
  if (classic()) {
    const b = brief(), m = toMerge().length, say = st.voice === 'listening' ? askBox() : answering() ? qaBox() : `<div class="greet">${greeting()}${loc.setup.name ? ', ' + esc(loc.setup.name) : ''}</div>${b.map(([x, y]) => `<p>${x ? `<b>${esc(x)}</b> ` : ''}${esc(y)}</p>`).join('') || '<p>Nothing to report yet. Panels fill in as their data arrives.</p>'}<div class="acts">${m ? act({ t: 'open', page: 'module:nightshift' }, 'Review merges', 'go') : act({ t: 'open', page: 'Today' }, 'See today', 'go')}</div>${pan('hero').s?.facts === '0' || !planUse().length ? '' : `<p class="fc">Claude used: ${accountsUsed().length ? 'this week, ' + planUse().map((x) => `${esc(x.n)} <b>${x.v}%</b>`).join(', ') : planUse().map((x) => `<b>${x.v}%</b> ${x.wk ? 'this week' : 'these 5 hours'}`).join(', ')}</p>`}`;
    return `<div class="brief">${say}</div>${pill()}`;
  }
  return `<div class="word">${st.voice === 'listening' ? askBox() : (answering() ? qaBox() : '') + pill()}</div>`;
}
/** The Claude accounts Night Shift uses, when there's more than one with figures. */
function accountsUsed() {
  const a = (get('nightstate')?.accounts || []).filter((x) => x.enabled && x.usage?.at); return a.length > 1 ? a : [];
}
function useOf(u) {
  const now = Date.now() / 1000;
  return [['This week', u.seven_day, u.seven_day_resets_at, 1], ['5 hours', u.five_hour, u.five_hour_resets_at, 0]].filter((x) => typeof x[1] === 'number')
    .map(([n, v, t, wk]) => ({ n, wk, v: t && t <= now ? 0 : Math.round(v * 100), t: t > now ? (wk ? new Date(t * 1000).toLocaleDateString('en-GB', { weekday: 'short' }) + ' ' : '') + hm(t * 1000) : '', at: u.at }));
}
/** How much of your Claude plan is used, as Night Shift last saw it; with several accounts, each one's week. */
function planUse() {
  const many = accountsUsed(), u = get('nightstate')?.usage;
  if (many.length) return many.flatMap((a) => { const [wk, five] = useOf(a.usage); return wk ? [{ ...wk, n: a.name, five: five?.v }] : []; });
  return u?.at ? useOf(u) : [];
}
/** The same, along the foot of the Needs you card. */
function useHtml() {
  const use = pan('focus').s?.facts === '0' ? [] : planUse(); if (!use.length) return '';
  return `<button class="use" data-do="${esc('{"t":"open","page":"module:nightshift"}')}" aria-label="Claude used: ${use.map((x) => `${esc(x.five === undefined ? x.n.toLowerCase() : x.n + ' this week')} ${x.v}%${x.t ? ', resets ' + x.t : ''}`).join('; ')}" title="How much of your Claude plan's limits is used, as Night Shift last saw them at ${hm(use[0].at * 1000)}.${use.filter((x) => x.t).map((x) => ` ${esc(x.n)}: ${x.five === undefined ? '' : `${x.v}% of the week and ${x.five}% of the 5 hours, `}resets ${x.t}.`).join('')}"><span class="ul">Claude used</span>${use.map((x) => `<span class="fu"><span class="clip">${esc(x.n)}</span><i><b style="width:${Math.min(100, x.v)}%"></b></i><b class="v">${x.v}%</b>${x.t ? `<small>${x.five === undefined ? '' : `5 hours ${x.five}%, week `}resets ${x.t}</small>` : ''}</span>`).join('')}</button>`;
}
/** The one thing under the Swarm: what it's doing, or that you can talk to it. It does the same as clicking the Swarm. */
function pill() {
  const t = { idle: loc.setup.claude ? 'Click to talk' : '', thinking: 'Thinking', talking: 'Talking' }[st.voice];
  return t ? `<button class="st ${st.voice}" data-ui="talk" ${st.voice === 'idle' ? '' : 'title="Click to stop"'}><i></i>${t}</button>` : '';
}
function coreHtml() {
  const n = needs().length, money = get('money'), cards = get('cards')?.cards, S = [];
  const sat = (id, v) => { const x = mod(id); if (x) S.push([id, x.name, v ?? x.word]); };
  sat('finigan', money?.kpis ? gbp(money.kpis.spend / 100) + ' this month' : null);
  sat('scholar', cards ? (cards.due ? cards.due + ' to review' : 'Reviews done') : null);
  sat('momentum', get('habitsToday') ? (habitsLeft() ? habitsLeft() + ' left today' : 'Habits done') : null);
  sat('dealer', get('deals') ? plural(get('deals').length, 'deal') : null);
  for (const x of loc.modules) { if (S.length >= 5) break; if (x.id !== 'nightshift' && !S.some((s) => s[0] === x.id)) S.push([x.id, x.name, x.word]); }
  const at = [[14, 22], [86, 13], [12, 60], [90, 42], [86, 72]];
  const say = st.voice === 'listening' ? askBox() : (answering() ? qaBox() : `<div class="greet">${greeting()}. ${n ? `${count(n)} ${n === 1 ? 'thing needs' : 'things need'} you.` : 'Nothing needs you.'}</div>`) + pill();
  return `<svg class="wire" aria-hidden="true"></svg>` +
    S.map(([id, nm, v], i) => `<button class="sat ${at[i][0] < 50 ? 'l' : 'r'}" style="top:${at[i][1]}%" data-do="${esc(JSON.stringify({ t: 'open', page: 'module:' + id }))}"><small>${esc(nm)}</small><b>${esc(v)}</b></button>`).join('') + `<div class="word">${say}</div>`;
}
function voice(v) {
  if (st.voice === v) return;
  st.voice = v; cores(); if (v === 'idle') rested();
}
function cores() {
  for (const id of ['hero', 'core']) {
    const el = document.querySelector(`.w-${id} .say`); if (!el) continue;
    const box = $('ask'); if (box && el.contains(box) && st.voice === 'listening') continue; // you're typing in it
    const h = id === 'hero' ? heroHtml() : coreHtml();
    el.classList.toggle('asking', st.voice === 'listening' || !!answering());
    if (el.__h !== h) { const y = el.querySelector('.ans')?.scrollTop; el.__h = h; el.innerHTML = h; const a = el.querySelector('.ans'); if (a && y) a.scrollTop = y; if (id === 'core') wires(); }
  }
}
/** The lines from the Swarm to the modules around it on Today: straight runs joined at 45 degrees with a pad at the end, like tracks on a circuit board. */
function wires() {
  const svg = document.querySelector('.w-core .wire'), w = svg?.clientWidth, h = svg?.clientHeight; if (!w || !h) return;
  const cx = w / 2, cy = h * .4, R = Math.min(h * .265, w * .22), o = []; // where frame() puts the Swarm
  for (const side of [-1, 1]) {
    const v = [...svg.parentElement.querySelectorAll(side < 0 ? '.sat.l' : '.sat.r')].sort((a, b) => a.offsetTop - b.offsetTop);
    v.forEach((b, i) => {
      const ax = side < 0 ? b.offsetLeft + b.offsetWidth : b.offsetLeft, ay = b.offsetTop, ty = cy + R * .62 * (v.length > 1 ? 2 * i / (v.length - 1) - 1 : 0), tx = cx + side * Math.sqrt(Math.max(0, (R * .88) ** 2 - (ty - cy) ** 2));
      const dx = Math.abs(tx - ax), dy = Math.abs(ty - ay), sy = Math.sign(ty - ay), d = Math.min(dy, Math.max(0, dx - 20)), lead = Math.max(8, (dx - d) * .4), X = (n) => ax - side * n, P = [[ax, ay]];
      if (dx < 12) return;
      if (d >= dy - .5) P.push([X(lead), ay], [X(lead + d), ty]);
      else P.push([X(lead), ay], [X(lead + d / 2), ay + sy * d / 2], [X(lead + d / 2), ty - sy * d / 2], [X(lead + d), ty]); // steep: a straight drop between two corners
      P.push([tx, ty]);
      o.push(`<path d="M${P.map((p) => p.map((n) => n.toFixed(1)).join(' ')).join('L')}"/><circle cx="${tx.toFixed(1)}" cy="${ty.toFixed(1)}" r="3.2"/>`);
    });
  }
  svg.innerHTML = o.join('');
}
const still = matchMedia('(prefers-reduced-motion: reduce)');
let last = 0, drew = 0, back = 0;
const ptr = { x: -1, y: -1, on: null };
document.addEventListener('pointermove', (e) => { ptr.x = e.clientX; ptr.y = e.clientY; ptr.on = e.target; }, { passive: true });
document.documentElement.addEventListener('pointerleave', () => { ptr.on = null; });
/** Whether you're pointing at the Swarm itself, not just at its panel. */
const pointing = (cv, b) => ptr.on === cv && Math.hypot(ptr.x - b.left - b.width * cv.dataset.cx, ptr.y - b.top - b.height * cv.dataset.cy) < 1.35 * Math.min(b.height * cv.dataset.rh, b.width * cv.dataset.rw);
function frame(now) {
  // About 20 frames a second, asleep in between: asking for all 60 and skipping most still wakes the graphics chip for each.
  setTimeout(() => requestAnimationFrame(frame), st.showing ? 36 : 150);
  if (!st.showing || document.hidden || now - last < 38) return;
  const dt = last ? Math.min(.08, (now - last) / 1000) : .04; last = now; back += dt;
  if (back > (scene.quick(look.fx) ? .03 : .066) || !drew) { scene($('bg'), Math.min(back, .2), look, still.matches); back = 0; } // the helix drifts, so 15 times a second is plenty
  const id = st.page === 'today' ? 'core' : 'hero', cv = document.querySelector(`.w-${id} canvas`), b = cv?.getBoundingClientRect();
  if (!b || !b.width || b.bottom <= 0 || b.top >= innerHeight) return;
  // Pointing at the Swarm shows Click to talk under it, and for a moment after, so you can move down to press it.
  const near = pointing(cv, b), card = cv.parentElement; if (near || (card.contains(ptr.on) && ptr.on.closest?.('.st'))) view.near = now;
  card.classList.toggle('near', now - (view.near ?? -1e9) < 700);
  if (still.matches && drew > 3 && st.voice === 'idle') return; // hold still unless it's telling you something
  // It fills the room it has: all of the panel, or what the words under it leave.
  const kind = id === 'core' ? 'core' : classic() ? 'one' : 'open', words = kind === 'one' ? null : cv.parentElement.querySelector('.asking .word');
  let to = { core: [.4, .265], one: [.47, .35], open: [.45, .355] }[kind];
  if (words) { const room = Math.max(.25, 1 - (words.offsetHeight + 14) / cv.clientHeight); to = [Math.min(to[0], room * .5), Math.min(kind === 'core' ? .3 : to[1], room * .38)]; }
  if (view.kind !== kind) { view.kind = kind; view.y = 0; Object.assign(cv.dataset, { core: { cx: .5, rw: .22, floor: 0 }, one: { cx: .235, rw: .17, floor: 1 }, open: { cx: .5, rw: .42, floor: 0 } }[kind]); }
  const k = still.matches || !view.y ? 1 : Math.min(1, dt * 6);
  view.y = (view.y || 0) + (to[0] - (view.y || 0)) * k; view.r = (view.r || 0) + (to[1] - (view.r || 0)) * k; cv.dataset.cy = view.y; cv.dataset.rh = view.r;
  hearSelf(); swarm.draw(cv, dt, st.voice, look, near); drew++;
}
