// More panels, off until they're added: each can be added from the profile menu or a right-click. Same shape as P in dash.js.
'use strict';
const once = (id, key, value) => esc(JSON.stringify({ t: 'opt', id, key, value }));
const CUR = { GBP: 'British pound', USD: 'US dollar', EUR: 'Euro', NZD: 'New Zealand dollar', AUD: 'Australian dollar', CAD: 'Canadian dollar', JPY: 'Japanese yen', CHF: 'Swiss franc', SEK: 'Swedish krona', NOK: 'Norwegian krone', DKK: 'Danish krone', PLN: 'Polish zloty', INR: 'Indian rupee', SGD: 'Singapore dollar', HKD: 'Hong Kong dollar', CNY: 'Chinese yuan', KRW: 'South Korean won', THB: 'Thai baht', ZAR: 'South African rand', MXN: 'Mexican peso', BRL: 'Brazilian real', TRY: 'Turkish lira', AED: 'UAE dirham' };
const hms = (secs, h12) => new Date().toLocaleTimeString('en-GB', { hour: h12 ? 'numeric' : '2-digit', minute: '2-digit', second: secs ? '2-digit' : undefined, hour12: h12 });
const span = (ms) => { const m = Math.max(0, Math.round(ms / 6e4)), h = Math.floor(m / 60); return h ? `${h} h ${m % 60} min` : `${m} min`; };
function converted(q, amount) {
  const a = parseFloat(amount ?? q.s.amount ?? 100);
  return q.s.pairs.split(',').map((p) => { const m = get(`m:${p}=X:${q.s.fp}`); return m && isFinite(a) ? (a * m.price).toLocaleString('en-GB', { maximumFractionDigits: a * m.price < 1000 ? 2 : 0 }) + ' ' + p.slice(3) : '–'; }).join(', ');
}
const symbolName = (s) => (loc.setup.markets || []).find((m) => m.symbol === s)?.name || (/^[A-Z]{6}=X$/.test(s) ? s.slice(0, 3) + ' to ' + s.slice(3, 6) : s);

/** Every second: clocks tick without redrawing anything else. */
function clocks() {
  waits();
  for (const e of document.querySelectorAll('[data-clock]')) { const s = pan(e.dataset.clock).s, t = hms(s.secs === '1', s.h12 === '1'); if (e.textContent !== t) e.textContent = t; }
}

Object.assign(P, {
  clock: { n: 'Clock', off: 1, draw: (q) => ({ r: `<span>${greeting()}</span>`, b: `<div class="fit"><div class="clk"><span class="v" data-clock="${q.id}">${hms(q.s.secs === '1', q.s.h12 === '1')}</span><small>${new Date().toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' })}</small></div></div>` }) },
  apps: { n: 'Quick launch', off: 1, open: 'Apps', draw(q) {
    const src = q.s.source || 'favourites', v = loc.apps?.[src];
    if (!v) return { b: wait('apps', 'tiles') };
    if (!v.length) return { b: none(src === 'favourites' ? 'Pin apps on the Apps page (right-click one there) and they show here. Settings, under General, has the switch for that page.' : 'Launch some apps and they’ll show here.', act({ t: 'open', page: 'Apps' }, 'Open Apps')) };
    return { r: `<span>${{ favourites: 'pinned', recent: 'recent', most: 'most used' }[src]}</span>`, b: `<div class="apps">${v.map((a) => `<button data-do="${esc(JSON.stringify({ t: 'launch', id: a.id }))}" title="${esc(a.name)}">${a.icon ? `<img src="${esc(a.icon)}" alt="">` : `<i>${esc((a.name || '?')[0].toUpperCase())}</i>`}<span>${esc(a.name)}</span></button>`).join('')}</div>` };
  } },
  search: { n: 'Web search', off: 1, short: 1, draw(q) {
    const e = (loc.setup.engines || []).find((x) => x.key === (q.s.engine || 'google'));
    return { b: `<div class="mid1"><input id="web-${q.id}" data-web="${q.id}" type="search" placeholder="Search ${esc(e?.name || 'the web')} and press Enter" aria-label="Search the web" maxlength="400"></div>` };
  } },
  calendar: { n: 'Calendar', off: 1, tall: 1, draw(q) {
    const by = st.cal[q.id] || 0, now = new Date(), m = new Date(now.getFullYear(), now.getMonth() + by, 1), lead = (m.getDay() + 6) % 7, n = new Date(m.getFullYear(), m.getMonth() + 1, 0).getDate();
    const ev = {}; for (const e of loc.events) (ev[e.date] ||= []).push(e.title || 'Event');
    let c = ['M', 'T', 'W', 'T', 'F', 'S', 'S'].map((d) => `<span class="faint">${d}</span>`).join('') + '<i></i>'.repeat(lead);
    for (let d = 1; d <= n; d++) { const k = `${m.getFullYear()}-${String(m.getMonth() + 1).padStart(2, '0')}-${String(d).padStart(2, '0')}`; c += `<b class="${!by && d === now.getDate() ? 'now' : ''} ${ev[k] ? 'ev1' : ''}" ${ev[k] ? `title="${esc(ev[k].join(', '))}"` : ''}>${d}</b>`; }
    return { r: `<button data-call="cal" data-id="${q.id}" data-by="-1" aria-label="Earlier month">‹</button><button class="plain" data-call="cal" data-id="${q.id}" data-by="0" title="Back to this month">${m.toLocaleDateString('en-GB', { month: 'long', year: m.getFullYear() === now.getFullYear() ? undefined : 'numeric' })}</button><button data-call="cal" data-id="${q.id}" data-by="1" aria-label="Later month">›</button>`, b: `<div class="cal v">${c}</div>` };
  } },
  sun: { n: 'Daylight', off: 1, draw(q) {
    if (!q.place) return { b: none('Set your town to see its daylight.', act({ t: 'location', id: q.id }, 'Set location', 'go')) };
    const d = get(q.src[0]); if (!d) return { b: wait(q.src[0]) };
    const now = Date.now(), up = d.rise && now >= d.rise && now < d.set;
    const top = !d.rise ? (d.up ? 'Up all day' : 'Down all day') : up ? span(d.set - now) : span((now < d.rise ? d.rise : d.rise2 || d.rise + DAY) - now);
    const sub = !d.rise ? '' : up ? 'of daylight left' : 'until sunrise';
    return { r: `<button class="plain" data-do="${esc(JSON.stringify({ t: 'location', id: q.id }))}" title="Change location">${esc(q.place)}</button>`, b: `<div class="line1"><span class="big v">${top}</span><span class="sub clip">${sub}</span></div>` + ch('s', 'The sun’s height through today'),
      c: { s: { k: 'sun', alt: d.alt, now: (now - midnight()) / HOUR, rise: d.rise ? [(d.rise - midnight()) / HOUR, hm(d.rise)] : null, set: d.set ? [(d.set - midnight()) / HOUR, hm(d.set)] : null } } };
  } },
  air: { n: 'Air and pollen', off: 1, draw(q) {
    if (!q.place) return { b: none('Set your town to see its air quality.', act({ t: 'location', id: q.id }, 'Set location', 'go')) };
    const d = get(q.src[0]); if (!d) return { b: wait(q.src[0]) };
    if (d.aqi === null) return { b: none('No air quality readings for this place.') };
    const band = [[20, 'Good', 'up'], [40, 'Fair', 'up'], [60, 'Moderate', 'warn'], [80, 'Poor', 'down'], [100, 'Very poor', 'down'], [1e9, 'Extremely poor', 'down']].find((b) => d.aqi <= b[0]);
    const pol = d.pollen.filter((p) => p.fill > 0), v = d.hours.filter((x) => x !== null);
    return { r: `<button class="plain" data-do="${esc(JSON.stringify({ t: 'location', id: q.id }))}" title="Change location">${esc(q.place)}</button>`,
      b: `<div class="line1"><span class="big v">${int(d.aqi)}</span><b class="${band[2]}">${band[1]}</b><span class="faint clip">PM2.5 ${int(d.pm25)}, NO₂ ${int(d.no2)}, ozone ${int(d.o3)} µg/m³</span></div>` + ch('p', pol.length ? 'Pollen today' : 'Air quality through today') + `<div class="faint">${pol.length ? 'pollen at today’s peak' : 'air quality index through today; no pollen'}</div>`,
      c: { p: pol.length ? { k: 'hbar', max: 1, r: pol.slice(0, 4).map((p) => ({ n: p.name, v: p.fill, t: p.band, c: p.fill > .5 ? 'var(--down)' : p.fill > .25 ? 'var(--warn)' : 'var(--up)' })) } : v.length > 1 ? { k: 'line', s: [{ n: 'Index', v, c: 'var(--c1)' }], area: 1, ends: false, min: 0, x: ['00:00', '12:00', '23:00'], xt: (i) => String(i).padStart(2, '0') + ':00' } : null } };
  } },
  security: { n: 'Security', off: 1, open: 'module:guardian', mod: 'guardian', draw: () => fromModule('guardian', 'security', (d) => {
    const bad = d.lines.some((l) => l.level === 'bad');
    return { b: `<div class="line1"><span class="mid ${bad ? 'down' : d.lines.length ? 'warn' : 'up'}">${bad ? 'Needs attention' : d.lines.length ? 'Worth a look' : d.level === 'unknown' ? 'Not checked yet' : 'All clear'}</span></div><div class="list">${d.lines.map((l) => `<div class="row"><i class="dot ${l.level === 'bad' ? 'down' : 'warn'}"></i><span class="clip" title="${esc(l.text)}">${esc(l.text)}</span></div>`).join('') || '<span class="sub">Guardian has nothing to report.</span>'}</div>` };
  }, 'rows') },
  modules: { n: 'Modules', off: 1, draw: () => ({ r: `<span>${loc.modules.filter((m) => m.state === 'running').length} running</span>`, b: loc.modules.length ? `<div class="list">${loc.modules.map((m) => `<div class="row"><i class="dot ${m.state === 'running' ? 'up' : m.state === 'starting' ? 'warn' : ''}"></i><button class="plain clip" data-do="${esc(JSON.stringify({ t: 'open', page: 'module:' + m.id }))}">${esc(m.name)}</button><span class="faint">${esc(m.word)}</span>${m.state === 'running' ? act({ t: 'stop', id: m.id }, 'Stop') : m.state === 'starting' ? '' : act({ t: 'start', id: m.id }, 'Start')}</div>`).join('')}</div>` : none('No modules yet.', act({ t: 'addmodule' }, 'Add a module')) }) },
  ports: { n: 'Docker and ports', off: 1, tall: 1, draw(q) {
    const d = get('ports'); if (!d) return { b: wait('ports', 'rows') };
    return { r: `<span>${plural(d.ports.length, 'port')}</span>`, b: `<div class="list"><div class="faint">Docker: ${d.docker ? d.docker.length + ' running' : esc(d.note)}</div>${(d.docker || []).map((c) => `<div class="row" title="${esc(c.status)}"><i class="dot up"></i><span class="clip">${esc(c.name)}</span><span class="faint">${esc(c.ports)}</span></div>`).join('')}${d.ports.map((p) => `<div class="row">${p.where === 'network only' ? `<span class="v pt">${p.port}</span>` : `<button class="plain v pt" data-do='{"t":"port","port":${+p.port}}' title="Open localhost:${+p.port} in your browser">${p.port}</button>`}<span class="clip">${esc(p.who)}</span><span class="faint">${p.where === 'local only' ? 'this PC only' : 'open to the network'}</span></div>`).join('')}</div>` };
  } },
  lights: { n: 'Smart lights', off: 1, tall: 1, draw() {
    const d = loc.lights; if (!d) return { b: wait('lights', 'rows') };
    if (!d.lights.length) return { b: none('Control Calex and Smart Life bulbs over your own Wi-Fi.', act({ t: 'light', op: 'setup' }, 'Set up', 'go')) };
    const on = d.lights.filter((l) => l.on).length, L = (l, op, value) => esc(JSON.stringify({ t: 'light', light: l.id, op, value }));
    return { r: `<span>${on ? on + ' on' : 'all off'}</span><button data-do='${JSON.stringify({ t: 'light', light: '', op: 'power', value: on ? 0 : 1 })}'>${on ? 'All off' : 'All on'}</button>`,
      b: `<div class="list">${d.lights.map((l) => `<div class="light ${l.on && l.ok ? '' : 'dim'}"><div class="row"><i class="dot" style="background:${esc(l.colour)}"></i><span class="clip">${esc(l.name)}</span><span class="faint">${esc(l.note)}</span><button role="switch" aria-checked="${l.on}" aria-label="${esc(l.name)}" class="sw" data-do="${L(l, 'power', l.on ? 0 : 1)}" ${l.ok ? '' : 'disabled'}><i></i></button></div>${l.on && l.ok ? `<input type="range" min="1" max="100" value="${l.level}" data-light="${esc(l.id)}" aria-label="${esc(l.name)} brightness"><div class="sws">${d.swatches.map((s, i) => `<button style="background:${esc(s.colour)}" title="${esc(s.name)}" aria-label="${esc(l.name)}: ${esc(s.name)}" data-do="${L(l, 'colour', i)}"></button>`).join('')}</div>` : ''}</div>`).join('')}</div>` };
  } },
  notes: { n: 'Quick note', off: 1, open: 'Notes', draw: (q) => ({ r: '<span>saves as you type</span>', b: `<textarea class="note" id="note-${q.id}" data-note="${q.id}" placeholder="Jot something down" aria-label="Note" maxlength="100000"></textarea>`, after(el) { const t = el.querySelector('textarea'); if (t !== document.activeElement && !t.__due && t.value !== (q.text || '')) t.value = q.text || ''; } }) },
  countdown: { n: 'Countdown', off: 1, name: (q) => q.s.title || 'Countdown', draw(q) {
    if (!q.s.date) return { b: none('Count down to something.', `<button class="go" data-call="event" data-id="${q.id}">Set the event</button>`) };
    const d = Math.round((new Date(q.s.date + 'T00:00') - midnight()) / DAY), a = Math.abs(d);
    return { b: `<div class="fit"><div class="clk"><span class="v">${d ? int(a) : 'Today'}</span><small>${d ? (a === 1 ? 'day' : 'days') + (d < 0 ? ' ago' : '') + ', ' : ''}${dm(q.s.date + 'T00:00', 1)}</small></div></div>` };
  } },
  numbers: { n: 'Key numbers', off: 1, short: 1, draw(q) {
    const c = {}, one = (n, v, d, k) => `<div class="kn"><span class="sub clip">${esc(n)}</span><div class="line1"><b class="mid v">${v}</b>${d}</div>${k ? ch(k) : ''}</div>`;
    const items = q.s.items.split(',').map((s, i) => { const m = get(`m:${s}:1M`); if (!m) return one(symbolName(s), '–', '', ''); const p = (m.price / m.from - 1) * 100; c['k' + i] = { k: 'spark', n: symbolName(s), v: m.v, c: 'var(--c1)', f: (x) => x.toLocaleString('en-GB', { maximumFractionDigits: x < 20 ? 4 : 0 }) }; return one(symbolName(s), m.price.toLocaleString('en-GB', { maximumFractionDigits: m.price < 20 ? 4 : 0 }), `<span class="v ${tone(p)}">${pct(p, 1)}</span>`, 'k' + i); });
    const pc = (get('pc') || []).slice(-60), l = pc[pc.length - 1];
    if (l) [['Processor', 1], ['Memory', 2]].forEach(([n, i]) => { if (pc.length > 1) c['p' + i] = { k: 'spark', n, min: 0, max: 100, v: pc.map((p) => p[i]), c: `var(--c${i + 1})`, f: (x) => int(x) + '%' }; items.push(one(n, l[i] + '%', '', pc.length > 1 ? 'p' + i : '')); });
    return { r: '<span>markets: this month</span>', b: `<div class="kns">${items.join('')}</div>`, c };
  } },
});

/** Pull requests: one word for where each stands, worst news first. Titles are other people's words. */
const prState = (p) => p.checks === 'fail' ? ['Checks failed', 'down'] : p.checks === 'wait' ? ['Checks running', 'warn'] : p.conflict ? ['Conflicts', 'warn'] : p.draft ? ['Draft', ''] : p.approved ? ['Approved', 'up'] : ['Ready', 'up'];
P.prs = { n: 'Pull requests', has() { const d = get('prs'); return d?.state === 'ok' || pan('prs').s.show === '1'; }, draw() {
  const d = get('prs'); if (!d) return { b: wait('prs', 'rows') };
  if (d.state === 'nogh') return { b: none('The GitHub command line (gh) isn’t installed. It’s what finds your pull requests.', act({ t: 'open', page: 'Settings:Setup' }, 'Set up')) };
  if (d.state === 'signin') return { b: none('You’re not signed in to GitHub.', act({ t: 'open', page: 'Settings:Keys' }, 'Sign in')) };
  return { r: `<span>${d.list.length} open</span>`, b: d.list.length ? `<div class="list">${d.list.map((p) => { const [word, c] = prState(p); return `<div class="row pull"><i class="dot ${c}"></i><div><button class="plain clip" data-do="${esc(JSON.stringify({ t: 'pr', url: p.url }))}" title="${esc(p.title)}">${esc(p.title)}</button><span class="faint clip">${esc(word)}, ${esc(p.repo)} #${esc(p.n)}${p.by ? ', from ' + esc(prBy(p)) : ''}</span></div></div>`; }).join('')}</div>` : none('No open pull requests.') };
} };

// The sun's height through the day: above the line it's up.
F.sun = (el, d) => {
  const [w, h, fs] = dim(el), B = fs * 1.7, T = fs * .6, hi = Math.max(12, ...d.alt), lo = Math.min(-12, ...d.alt), X = (v) => w * v / 24, Y = (v) => T + (h - T - B) * (1 - (v - lo) / (hi - lo)), id = 'g' + (++UID);
  const at = (t) => { const i = Math.min(47, Math.max(0, Math.floor(t * 2))), k = t * 2 - i; return d.alt[i] + (d.alt[i + 1] - d.alt[i]) * k; };
  const path = 'M' + d.alt.map((v, i) => X(i / 2).toFixed(1) + ' ' + Y(v).toFixed(1)).join('L'), y0 = Y(0), ny = Y(at(d.now)), up = at(d.now) > -.8;
  let o = `<defs><clipPath id="${id}"><rect x="0" y="0" width="${w}" height="${y0}"/></clipPath><linearGradient id="${id}f" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--warm)" stop-opacity=".45"/><stop offset="1" stop-color="var(--warm)" stop-opacity=".04"/></linearGradient></defs>`;
  o += `<path d="${path}L${w} ${y0}L0 ${y0}Z" fill="url(#${id}f)" clip-path="url(#${id})"/><path d="${path}" fill="none" stroke="var(--track2)" stroke-width="2"/><path d="${path}" fill="none" stroke="var(--warm)" stroke-width="2.4" clip-path="url(#${id})"/><line x1="0" x2="${w}" y1="${y0}" y2="${y0}" stroke="var(--line-strong)"/>`;
  for (const [e, a] of [[d.rise, 'middle'], [d.set, 'middle']]) if (e) o += `<line x1="${X(e[0])}" x2="${X(e[0])}" y1="${y0 - 4}" y2="${y0 + 4}" stroke="var(--text)"/>` + txt(Math.max(fs * 1.6, Math.min(w - fs * 1.6, X(e[0]))), h - fs * .3, e[1], `text-anchor="${a}" fill="var(--text-2)"`);
  o += `<circle cx="${X(d.now).toFixed(1)}" cy="${ny.toFixed(1)}" r="${fs * .5}" fill="${up ? 'var(--warm)' : 'var(--track2)'}" stroke="var(--panel)" stroke-width="2"/>`;
  return svg(w, h, o);
};

/** Buttons that do something in the page itself. */
const CALL = {
  cal(b) { const id = b.dataset.id, by = +b.dataset.by; st.cal[id] = by ? (st.cal[id] || 0) + by : 0; render(id); },
  event(b) { eventDialog(pan(b.dataset.id)); },
};
const opt = (id, key, value) => send({ t: 'opt', id, key, value: String(value ?? '') });

document.addEventListener('change', (e) => {
  const d = e.target.dataset;
  if (d.pick) { if (e.target.value === '?') { e.target.value = pan(d.pick).s.symbol; return findDialog(pan(d.pick)); } opt(d.pick, 'symbol', e.target.value); }
  if (d.light !== undefined) { e.target.closest('.card').__hold = false; send({ t: 'light', light: d.light, op: 'level', value: +e.target.value }); }
  if (d.amt) opt(d.amt, 'amount', parseFloat(e.target.value) || 100);
});
document.addEventListener('pointerdown', (e) => { if (e.target.dataset?.light !== undefined) { const c = e.target.closest('.card'); c.__hold = true; addEventListener('pointerup', () => setTimeout(() => { c.__hold = false; }, 50), { once: true }); } });
const saveNote = (t) => { clearTimeout(t.__due); t.__due = 0; const q = pan(t.dataset.note); q.text = t.value; send({ t: 'note', id: q.id, text: t.value }); };
document.addEventListener('input', (e) => {
  const t = e.target, d = t.dataset;
  if (d.note) { clearTimeout(t.__due); t.__due = setTimeout(saveNote, 500, t); }
  if (d.amt) { const c = document.querySelector(`[data-conv="${d.amt}"]`); if (c) c.textContent = converted(pan(d.amt), t.value); }
});
document.addEventListener('focusout', (e) => { if (e.target.__due) saveNote(e.target); });
document.addEventListener('keydown', (e) => { const t = e.target; if (e.key === 'Enter' && t.dataset?.web && t.value.trim()) { send({ t: 'web', id: t.dataset.web, q: t.value.trim() }); t.value = ''; } });
