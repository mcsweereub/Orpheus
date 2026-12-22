// The dashboard and Today. Orpheus sends the data and does the work; this file only draws it and passes clicks on.
// From Orpheus: {t:"data", key, value:{data, at, error}} for fetched sources, {t:"local", key, data} for things it already
// knows, {t:"page"}, {t:"showing"}. To Orpheus: {t:"ready"}, "open", "start", "market", "layout", "todo", "ask"...
'use strict';
const host = window.chrome && window.chrome.webview;
const send = (m) => host && host.postMessage(m);
const $ = (id) => document.getElementById(id);

const src = {}, loc = { setup: {}, modules: [], todo: [], events: [], notes: [], places: [], speed: {} };
const st = { page: 'dashboard', showing: true, voice: 'idle', said: '', arrange: false, tier: 'm' };
const get = (k) => src[k]?.data ?? null;
const DAY = 864e5, HOUR = 36e5;

// ------------------------------------------------------------ words and numbers
const plural = (n, w, many) => `${n} ${n === 1 ? w : many || w + 's'}`;
const words = ['No', 'One', 'Two', 'Three', 'Four', 'Five', 'Six', 'Seven', 'Eight', 'Nine', 'Ten'];
const count = (n) => words[n] || String(n);
const hm = (d) => new Date(d).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
const dm = (d, y) => new Date(d).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: y ? 'numeric' : undefined });
const greeting = () => { const h = new Date().getHours(); return h < 5 ? 'Good night' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening'; };
const age = (at) => { const s = (Date.now() - at) / 1000; return s < 90 ? 'now' : s < 3600 ? Math.round(s / 60) + ' min ago' : Date.now() - at < DAY && new Date(at).getDate() === new Date().getDate() ? 'at ' + hm(at) : dm(at) + ', ' + hm(at); };
const cash = (v, c = 'GBP', dp = 0) => { try { return new Intl.NumberFormat('en-GB', { style: 'currency', currency: c, maximumFractionDigits: dp, minimumFractionDigits: dp }).format(v); } catch { return v.toFixed(dp) + ' ' + c; } };
const midnight = (d = 0) => { const x = new Date(); x.setHours(0, 0, 0, 0); x.setDate(x.getDate() + d); return +x; };
const SKY = [[0, 'Clear'], [1, 'Mostly clear'], [2, 'Partly cloudy'], [3, 'Cloudy'], [45, 'Fog'], [51, 'Drizzle'], [61, 'Rain'], [71, 'Snow'], [80, 'Showers'], [85, 'Snow showers'], [95, 'Thunderstorms']];
const sky = (c) => SKY.filter(([k]) => k <= c).pop()?.[1] || '';

// ------------------------------------------------------------ reading the sources
const mod = (id) => loc.modules.find((m) => m.id === id);
const jobs = () => get('jobs') || [];
const jobTitle = (j) => { const s = String(j.title || '').replace(/^(Orpheus|Night Shift|Redo on current main): /, '').replace(/ \([^)]*\)$/, ''); return s.charAt(0).toUpperCase() + s.slice(1); };
const toMerge = () => { const seen = new Set(); return jobs().filter((j) => ['done', 'failed', 'stopped'].includes(j.status) && j.branch && !j.review && !seen.has(j.repo + j.branch) && seen.add(j.repo + j.branch)); };
const running = () => jobs().find((j) => j.status === 'running');
const localJob = (j) => j.kind === 'local';
const byDay = (n, f) => { const from = midnight(1 - n), v = Array(n).fill(0); for (const j of jobs()) { const t = (j.finished_at || 0) * 1000; if (t >= from) { const i = Math.floor((new Date(t).setHours(12, 0, 0, 0) - from) / DAY); if (i >= 0 && i < n) v[i] += f(j); } } return v; };
const dayNames = (n, o) => Array.from({ length: n }, (_, i) => new Date(midnight(i - n + 1)).toLocaleDateString('en-GB', o));
const listLen = (v) => Array.isArray(v) ? v.length : typeof v === 'number' ? v : 0;
const habitsLeft = () => { const t = get('habitsToday'); if (!t || new Date(src.habitsToday.at).toDateString() !== new Date().toDateString()) return 0; const due = listLen(t.due), done = listLen(t.done); return Array.isArray(t.due) ? due : Math.max(0, due - done); };
const nextRain = () => { const h = get('weather')?.hourly; if (!h) return null; const now = new Date().getHours(); for (let i = now; i < Math.min(47, now + 24); i++) if ((h.rain[i] ?? 0) >= 50) return i; return null; };
const at24 = (h) => (h >= 24 ? 'tomorrow at ' : 'at ') + String(h % 24).padStart(2, '0') + ':00';

// ------------------------------------------------------------ building blocks
const act = (o, label, cls = '') => `<button class="${cls}" data-do="${esc(JSON.stringify(o))}">${esc(label)}</button>`;
const ch = (n, label = '') => `<div class="c" data-c="${n}" ${label ? `role="img" aria-label="${esc(label)}"` : ''}></div>`;
const none = (text, b = '') => `<div class="none"><span>${esc(text)}</span>${b}</div>`;
const keyOf = (...p) => p.map(([n, c]) => `<span class="key"><i style="background:var(--${c})"></i>${n}</span>`).join('');
const chips = (cur, field) => `<div class="chips" role="group" aria-label="Period">${['1D', '1W', '1M', '3M', '1Y', '5Y'].map((p) => `<button class="${p === cur ? 'on' : ''}" aria-pressed="${p === cur}" data-do="${esc(JSON.stringify({ t: 'market', [field]: p }))}">${p}</button>`).join('')}</div>`;
const tone = (x) => x >= 0 ? 'up' : 'down', pct = (x, d = 2) => (x >= 0 ? '▲ ' : '▼ ') + Math.abs(x).toFixed(d) + '%';
const SPAN = { '1D': 'today', '1W': 'this week', '1M': 'this month', '3M': 'in 3 months', '1Y': 'this year', '5Y': 'in 5 years' };
const wait = (k, text) => src[k]?.error ? none(src[k].error, act({ t: 'refresh' }, 'Try again')) : none(text || 'Loading…');

/** A panel fed by a module: says so when it's stopped, and marks old figures with their age. */
function fromModule(id, key, build) {
  const m = mod(id); if (!m) return { b: none('This needs a module that isn’t in Orpheus yet.') };
  const d = get(key), on = m.state === 'running', go = on ? '' : m.state === 'starting' ? '<span>starting</span>' : act({ t: 'start', id }, 'Start');
  if (!d) return { b: on ? wait(key) : none(`${m.name} is ${m.state}. Start it to see this.`, m.state === 'starting' ? '' : act({ t: 'start', id }, 'Start ' + m.name)) };
  const p = build(d);
  if (!on) p.r = `<span>${age(src[key].at)}</span>${go}`;
  return p;
}

const ticks = (t, period, n = 4) => Array.from({ length: n }, (_, i) => { const d = t[Math.round(i * (t.length - 1) / (n - 1))] * 1000; return period === '1D' ? hm(d) : period === '5Y' ? String(new Date(d).getFullYear()) : period === '1Y' ? new Date(d).toLocaleDateString('en-GB', { month: 'short' }) : dm(d); });
const stamp = (t, period) => (i) => { const d = (t[Math.min(i, t.length - 1)] || 0) * 1000; return period === '1D' || period === '1W' ? new Date(d).toLocaleString('en-GB', { weekday: 'short', hour: '2-digit', minute: '2-digit' }) : dm(d, period === '1Y' || period === '5Y'); };

// ------------------------------------------------------------ panels: s = [laptop columns of 12, small-window columns of 12, ultrawide columns of 24]
const P = {
  hero: { n: 'Orpheus', s: [8, 8, 10], cls: 'hero', raw: 1, tall: 1 },
  weather: { n: 'Weather', s: [4, 4, 6], tall: 1, draw() {
    const w = get('weather'), place = loc.setup.location;
    if (!place) return { b: none('Set your town to see the weather here and on Today.', act({ t: 'location' }, 'Set location', 'go')) };
    if (!w) return { b: wait('weather') };
    const rain = nextRain(), d = w.daily;
    return { r: `<button class="plain" data-do='{"t":"location"}' title="Change location">${esc(place)}</button>`,
      b: `<div class="line1"><span class="big v">${Math.round(w.current.temperature_2m)}°</span><span class="sub clip">${sky(w.current.weather_code)}${rain !== null ? `. Rain likely ${rain === new Date().getHours() ? 'now' : at24(rain)}` : ', no rain likely today'}</span></div>` + ch('week', 'Seven day forecast: low and high temperature, and chance of rain') + '<div class="faint">right: chance of rain</div>',
      c: { week: { k: 'range', temp: 1, axis: false, right: 1, min: Math.min(...d.temperature_2m_min) - 5, max: Math.max(...d.temperature_2m_max) + 5, f: (v) => Math.round(v) + '°', r: d.time.map((t, i) => { const r = d.precipitation_probability_max[i] ?? 0; return { n: i ? new Date(t).toLocaleDateString('en-GB', { weekday: 'short' }) : 'Today', lo: d.temperature_2m_min[i], hi: d.temperature_2m_max[i], t: r + '%', tc: r >= 50 ? 'var(--text)' : 'var(--faint)' }; }) } } };
  } },
  market: { n: 'Markets', s: [5, 6, 8], draw() {
    const { market, mp, markets = [] } = loc.setup, k = `m:${market}:${mp}`, m = get(k);
    const h = `<select aria-label="Market" data-pick="market">${markets.map((x) => `<option value="${esc(x.symbol)}" ${x.symbol === market ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select>`;
    if (!m) return { h, r: chips(mp, 'mp'), b: wait(k) };
    const c = (m.price / m.from - 1) * 100, f = (v) => /^\^/.test(market) ? int(v) : cash(v, m.currency);
    return { h, r: chips(mp, 'mp'), b: `<div class="line1"><span class="big v">${f(m.price)}</span><span class="v ${tone(c)}">${pct(c)}</span><span class="faint clip">${SPAN[mp]}</span></div>` + ch('m', 'Price ' + SPAN[mp]),
      c: { m: { k: 'line', s: [{ n: '', v: m.v, c: 'var(--c1)' }], area: 1, ends: false, f, x: ticks(m.t, mp), xt: stamp(m.t, mp) } } };
  } },
  fx: { n: 'Pound against', s: [4, 6, 6], draw() {
    const p = loc.setup.fp, a = get(`m:GBPNZD=X:${p}`), b = get(`m:GBPUSD=X:${p}`);
    if (!a || !b) return { r: chips(p, 'fp'), b: wait(!a ? `m:GBPNZD=X:${p}` : `m:GBPUSD=X:${p}`) };
    const n = Math.min(a.v.length, b.v.length), rel = (m) => m.v.slice(-n).map((v) => (v / m.v[m.v.length - n] - 1) * 100), t = a.t.slice(-n);
    const one = (nm, m, c) => `<span class="key"><i style="background:var(--${c})"></i>${nm} <b class="v" style="color:var(--text)">${m.price.toFixed(4)}</b></span>`;
    return { r: chips(p, 'fp'), b: `<div class="line1" style="gap:1.3em">${one('NZD', a, 'c1')}${one('USD', b, 'c2')}<span class="faint clip">change ${SPAN[p]}</span></div>` + ch('x', 'Change in the pound against the New Zealand and US dollars'),
      c: { x: { k: 'line', s: [{ n: 'NZD', v: rel(a), c: 'var(--c1)' }, { n: 'USD', v: rel(b), c: 'var(--c2)' }], f: (v) => (v > 0 ? '+' : '') + v.toFixed(Math.abs(v) < 10 ? 1 : 0) + '%', ref: { v: 0, n: '' }, x: ticks(t, p), xt: stamp(t, p) } } };
  } },
  night: { n: 'Night Shift', s: [3, 4, 6], open: 'module:nightshift', has: () => get('jobs') || mod('nightshift'), draw() {
    if (!get('jobs')) return { b: wait('jobs') };
    const j = running(), q = jobs().filter((x) => x.status === 'queued').length, m = toMerge().length, bt = j?.budget?.turns;
    const top = j ? `<div class="line1"><b class="clip">#${esc(j.id)} ${esc(jobTitle(j))}</b><span class="faint" style="margin-left:auto">${j.turns ? `step ${j.turns}${bt ? ' of ' + bt : ''}` : 'just started'}</span></div>${bt ? `<div class="prog"><i style="width:${Math.min(100, 100 * j.turns / bt)}%"></i></div>` : ''}`
      : `<div class="line1"><span>Nothing running</span><span class="faint clip">${q ? q + ' queued' : 'queue empty'}${m ? `, ${m} to merge` : ''}</span></div>`;
    return { r: keyOf(['Claude', 'c1'], ['Local', 'c2']), b: top + ch('j', 'Jobs finished each day this week'),
      c: { j: { k: 'bars', x: dayNames(7, { weekday: 'short' }), s: [{ n: 'Claude', v: byDay(7, (x) => localJob(x) || x.status !== 'done' ? 0 : 1), c: 'var(--c1)' }, { n: 'Local', v: byDay(7, (x) => localJob(x) && x.status === 'done' ? 1 : 0), c: 'var(--c2)' }] } } };
  } },
  money: { n: 'Spending this month', s: [4, 4, 6], open: 'module:finigan', mod: 'finigan', draw: () => fromModule('finigan', 'money', (d) => {
    if (d.empty || !d.pace) return { b: none('Finigan has no transactions yet. Import a statement there first.', act({ t: 'open', page: 'module:finigan' }, 'Open Finigan')) };
    const me = d.pace.map((p) => p.actual).filter((v) => v !== null).map((v) => v / 100), us = d.pace.map((p) => p.typical), typ = us.every((v) => v !== null) ? us.map((v) => v / 100) : null, left = d.left_to_spend;
    return { r: d.days_old > 7 ? `<span>data to ${dm(d.last_date)}</span>` : '', b: `<div class="line1"><span class="big v">${gbp((d.kpis?.spend || 0) / 100)}</span><span class="sub clip">by day ${d.day}${left !== null && left !== undefined ? (left >= 0 ? `, ${gbp(left / 100)} left` : `, ${gbp(-left / 100)} over`) : ''}</span></div>` + ch('p', 'Spending so far this month against a usual month'),
      c: { p: me.length < 2 ? null : { k: 'line', s: [{ n: 'Now', v: me, c: 'var(--c1)', len: d.pace.length, w: 2.6, solid: 1 }].concat(typ ? [{ n: 'Usual', v: typ, c: 'var(--sub)', w: 1.6 }] : []), area: 1, min: 0, f: gbp, x: ['1st', '10th', '20th', d.pace.length === 31 ? '31st' : d.pace.length + 'th'], xt: (i) => 'Day ' + (i + 1) } } };
  }) },
  pc: { n: 'This PC', s: [4, 4, 3], draw() {
    const from = Date.now() / 1000 - 3600, v = (get('pc') || []).filter((p) => p[0] > from);
    if (!v.length) return { b: none('Taking the first readings…') };
    const last = v[v.length - 1], row = (n, i) => `<div class="pcrow"><span class="sub">${n}</span><b class="v">${last[i]}%</b>${ch('p' + i, `${n} over the last hour`)}</div>`;
    const c = {}; if (v.length > 1) [1, 2, 3].forEach((i) => { c['p' + i] = { k: 'spark', n: ['', 'Processor', 'Memory', 'Disk'][i], min: 0, max: 100, v: v.map((p) => p[i]), c: `var(--c${i})`, f: (x) => int(x) + '%' }; });
    return { r: '<span>last hour</span>', b: row('CPU', 1) + row('Memory', 2) + row('Disk', 3), c };
  } },
  todo: { n: 'To do', s: [4, 4, 3], draw() {
    const items = loc.todo.map((x, i) => ({ ...x, i })).sort((a, b) => a.done - b.done);
    const ev = loc.events.map((e) => ({ ...e, d: Math.round((new Date(e.date + 'T00:00') - midnight()) / DAY) })).filter((e) => e.d >= 0).sort((a, b) => a.d - b.d).slice(0, 2);
    return { r: ev.length ? '' : '', b: `<div class="list">${items.map((x) => `<div class="td"><label><input type="checkbox" ${x.done ? 'checked' : ''} data-todo="${x.i}"><span>${esc(x.text)}</span></label><button data-drop="${x.i}" aria-label="Remove ${esc(x.text)}" title="Remove">×</button></div>`).join('') || '<span class="faint">Nothing to do.</span>'}</div>${ev.map((e) => `<div class="ev"><span>${esc(e.title || 'Event')}</span><span class="faint">${e.d === 0 ? 'today' : e.d === 1 ? 'tomorrow' : 'in ' + e.d + ' days'}</span></div>`).join('')}<input id="newtodo" placeholder="Add something and press Enter" aria-label="Add a to-do" maxlength="300">` };
  } },
  fares: { n: 'Flight deals', s: [4, 4, 4], open: 'module:dealer', mod: 'dealer', draw: () => fromModule('dealer', 'deals', (d) => {
    const v = d.filter((x) => x.price > 0 && x.baseline > 0).slice(0, 5);
    if (!v.length) return { b: none('No deals below the usual price right now.') };
    return { r: '<span>line: the usual price</span>', b: ch('f', 'Today’s fares against the usual price'), c: { f: { k: 'hbar', max: 108, r: v.map((x) => ({ n: String(x.destination || '?').slice(0, 14), v: 100 * x.price / x.baseline, goal: 100, t: cash(x.price, x.currency || 'GBP'), c: x.price / x.baseline < .6 ? 'var(--c1)' : 'var(--c3)' })) } } };
  }) },
  habits: { n: 'Habits', s: [4, 4, 5], open: 'module:momentum', mod: 'momentum', draw: () => fromModule('momentum', 'habits', (d) => {
    const S = { met: 1, partial: .5 }, v = (d.habits || []).filter((h) => (h.recent || []).length > 1).slice(0, 6);
    if (!v.length) return { b: none('No habits yet.', act({ t: 'open', page: 'module:momentum' }, 'Open Momentum')) };
    const n = Math.max(...v.map((h) => h.recent.length)), left = habitsLeft();
    return { r: `<span>${left ? left + ' left today' : 'current streak'}</span>`, b: ch('h', 'Habits over the last two weeks'), c: { h: { k: 'heat', x: [dm(midnight(1 - n)), 'today'], xt: (i) => dm(midnight(i - n + 1)), vf: (x) => x === 1 ? 'done' : x ? 'partly' : 'not done',
      r: v.map((h) => ({ n: String(h.habit?.name || h.name || '').slice(0, 14), t: h.streak ? `${h.streak} ${h.streak_unit || 'days'}` : '', v: h.recent.map((r) => S[typeof r === 'string' ? r : r.state || r.status] || 0) })) } } };
  }) },
  claude: { n: 'Claude spend', s: [4, 6, 4], has: () => get('jobs'), draw() {
    const v = byDay(14, (j) => localJob(j) ? 0 : j.cost_usd || 0), all = jobs().reduce((a, j) => a + (localJob(j) ? 0 : j.cost_usd || 0), 0), u = get('nightstate')?.usage, sum = v.slice(-7).reduce((a, b) => a + b, 0);
    return { r: `<span>${u?.seven_day !== undefined && u.seven_day !== null ? Math.round(u.seven_day * 100) + '% of this week’s limit' : '14 days'}</span>`, b: `<div class="line1"><span class="mid v">$${sum.toFixed(2)}</span><span class="faint clip">Night Shift, last 7 days. $${all.toFixed(0)} all time</span></div>` + ch('s', 'Night Shift’s Claude spend by day, at API prices'),
      c: { s: { k: 'bars', x: dayNames(14, { day: 'numeric' }), full: dayNames(14, { day: 'numeric', month: 'short' }), s: [{ n: 'Claude', v, c: 'var(--c1)' }], f: (x) => '$' + x.toFixed(x % 1 && x < 100 ? 1 : 0) } } };
  } },
  time: { n: 'Home and away', s: [4, 6, 4], has: () => loc.places.length === 2, draw() {
    const here = -new Date().getTimezoneOffset(), up = (p) => { const s = (p.offset - here) / 60, r = []; for (const [a, b] of [[8, 22]]) for (const q of [-24, 0, 24]) { const x = Math.max(0, a - s + q), y = Math.min(24, b - s + q); if (y > x) r.push([x, y]); } return r; };
    const [a, b] = loc.places.map((p) => ({ n: p.city, up: up(p) })), both = []; for (const x of a.up) for (const y of b.up) { const s = Math.max(x[0], y[0]), e = Math.min(x[1], y[1]); if (e > s) both.push([s, e]); }
    const now = new Date(), t = (p) => { const d = new Date(now.getTime() + (p.offset - here) * 6e4); return hm(d) + '</span><span class="sub">' + esc(p.city) + (d.getDate() !== now.getDate() ? ', ' + d.toLocaleDateString('en-GB', { weekday: 'short' }) : ''); };
    return { r: '<span>shaded: both up</span>', b: `<div class="line1">${loc.places.map((p) => `<span class="mid v">${t(p)}</span>`).join('<span style="width:.6em"></span>')}</div>` + ch('a', 'When each place is awake, on your clock'), c: { a: { k: 'awake', r: [a, b], both, now: now.getHours() + now.getMinutes() / 60 } } };
  } },
  net: { n: 'Internet', s: [4, 6, 3], draw() {
    const { rows = [], running: on, error } = loc.speed, b = `<button data-do='{"t":"speed"}' ${on ? 'disabled' : ''}>${on ? 'Testing…' : 'Test'}</button>`, l = rows[rows.length - 1];
    if (!l) return { r: rows.length ? b : '', b: none(error || (on ? 'Measuring. This takes about 20 seconds.' : 'Test your connection to start a history. Each test uses up to about 300 MB.'), on ? '' : act({ t: 'speed' }, 'Run a speed test')) };
    return { r: `<span class="clip">${error ? 'test failed' : age(l[0] * 1000)}</span>${b}`, b: `<div class="line1"><span class="mid v">${int(l[1])}</span><span class="sub">down</span><span class="mid v">${int(l[2])}</span><span class="sub">up, Mbps</span></div>` + (rows.length > 1 ? ch('n', 'Speed test history') : `<div class="none">${int(l[3])} ms ping. More tests build a graph.</div>`),
      c: rows.length > 1 ? { n: { k: 'line', s: [{ n: 'Down', v: rows.map((r) => r[1]), c: 'var(--c1)' }, { n: 'Up', v: rows.map((r) => r[2]), c: 'var(--c2)' }], min: 0, f: int, x: [dm(rows[0][0] * 1000), dm(l[0] * 1000)], xt: (i) => dm(rows[i][0] * 1000) + ', ' + hm(rows[i][0] * 1000) } } : {} };
  } },
  local: { n: 'Local model tokens', s: [4, 6, 4], open: 'LocalAI', has: () => get('jobs'), draw() {
    const v = byDay(14, (j) => (j.local_tokens || 0) / 1000), sum = v.slice(-7).reduce((a, b) => a + b, 0);
    return { r: '<span>14 days</span>', b: `<div class="line1"><span class="mid v">${sum < 10 ? sum.toFixed(1) : int(sum)}k</span><span class="faint clip">last 7 days, no charge</span></div>` + ch('l', 'Tokens used by local models each day'),
      c: { l: { k: 'bars', x: dayNames(14, { day: 'numeric' }), full: dayNames(14, { day: 'numeric', month: 'short' }), s: [{ n: 'Local', v, c: 'var(--c2)' }], f: (x) => (x < 10 && x % 1 ? x.toFixed(1) : int(x)) + 'k' } } };
  } },
  budgets: { n: 'Budgets', s: [4, 6, 4], open: 'module:finigan', mod: 'finigan', off: 1, draw: () => fromModule('finigan', 'money', (d) => {
    const v = (d.budgets || []).filter((b) => b.budget_p > 0).sort((a, b) => (b.pct || 0) - (a.pct || 0)).slice(0, 6);
    if (!v.length) return { b: none('No budgets set in Finigan yet.') };
    return { r: '<span>line: the limit</span>', b: ch('b', 'Spending against each budget'), c: { b: { k: 'hbar', max: Math.max(120, ...v.map((b) => 100 * b.spent_p / b.budget_p)), r: v.map((b) => ({ n: String(b.category).slice(0, 14), v: 100 * b.spent_p / b.budget_p, goal: 100, c: b.spent_p > b.budget_p ? 'var(--c2)' : 'var(--c1)', t: `${gbp(b.spent_p / 100)} of ${int(b.budget_p / 100)}` })) } } };
  }) },
};
const T = { // Today
  needs: { n: 'Needs you', draw() { const v = needs(); return { r: v.length ? `<span class="v">${v.length}</span>` : '', b: v.length ? `<div class="list">${v.map((x, i) => `<div class="need"><div class="nt"><div><b>${esc(x.a)}</b><small>${esc(x.b)}</small></div>${act(x.o, x.go, i ? '' : 'go')}</div>${x.c ? ch('n' + i) : ''}</div>`).join('')}</div>` : none('Nothing needs you right now.'), c: Object.fromEntries(v.map((x, i) => ['n' + i, x.c]).filter((x) => x[1])) }; } },
  core: { n: 'Orpheus', cls: 'core', raw: 1 },
  done: { n: 'Done for you', draw() { const v = done(); return { r: '<span>last 24 hours</span>', b: v.length ? `<div class="list">${v.map((x) => `<div class="dl"><span class="faint v">${hm(x.at)}</span><span class="two" title="${esc(x.a)}">${esc(x.a)}</span><small>${esc(x.b)}</small></div>`).join('')}</div>` : none('Finished jobs and module alerts from the last day show here.') }; } },
  hz: { n: 'Now and next', draw() { return { r: '<span>today and tomorrow on one clock</span>', b: ch('z', 'Weather, jobs, this PC and good times to call, today and tomorrow'), c: { z: horizon() } }; } },
};
for (const p of Object.values(T)) p.today = 1;

// ------------------------------------------------------------ Today's three questions: what needs you, what's done, what's next
function needs() {
  const o = [], m = toMerge(), money = get('money'), cards = get('cards')?.cards, deal = (get('deals') || []).find((d) => d.grade === 'great' && d.baseline > 0);
  const open = (page) => ({ t: 'open', page });
  for (const j of m.slice(0, 3)) o.push({ a: jobTitle(j), b: `Night Shift #${j.id} ${j.status === 'done' ? 'is ready to merge' : 'stopped early, with work to look at'}`, go: 'Review', o: open('module:nightshift') });
  if (m.length > 3) o.push({ a: plural(m.length - 3, 'more branch', 'more branches'), b: 'waiting in Night Shift', go: 'See all', o: open('module:nightshift') });
  const dec = get('nightstate')?.counts?.decisions; if (dec) o.push({ a: plural(dec, 'question') + ' from Night Shift', b: 'jobs are waiting on your answer', go: 'Answer', o: open('module:nightshift') });
  if (money?.is_current) for (const b of (money.budgets || []).filter((b) => b.budget_p > 0 && b.spent_p > b.budget_p).slice(0, 2)) o.push({ a: `${b.category} is ${gbp((b.spent_p - b.budget_p) / 100)} over`, b: `${gbp(b.spent_p / 100)} of a ${gbp(b.budget_p / 100)} budget`, go: 'Look', o: open('module:finigan'), c: { k: 'hbar', r: [{ n: 'Spent', v: b.spent_p, goal: b.budget_p, c: 'var(--c2)', t: gbp(b.spent_p / 100) }] } });
  if (cards?.due) o.push({ a: plural(cards.due, 'card') + ' to review', b: 'in Scholar', go: 'Start', o: open('module:scholar') });
  const h = habitsLeft(); if (h) o.push({ a: plural(h, 'habit') + ' left today', b: 'in Momentum', go: 'Log', o: open('module:momentum') });
  if (deal) o.push({ a: `${deal.destination}, ${cash(deal.price, deal.currency || 'GBP')}`, b: `usually ${cash(deal.baseline, deal.currency || 'GBP')}${deal.depart_date ? ', leaving ' + dm(deal.depart_date) : ''}`, go: 'Look', o: open('module:dealer'), c: { k: 'hbar', max: 108, r: [{ n: 'Fare', v: 100 * deal.price / deal.baseline, goal: 100, t: cash(deal.price, deal.currency || 'GBP') }] } });
  for (const x of loc.todo.map((t, i) => ({ ...t, i })).filter((t) => !t.done).slice(0, 3)) o.push({ a: x.text, b: 'on your to-do list', go: 'Done', o: { t: 'todo', op: 'tick', i: x.i, text: x.text } });
  return o;
}
function done() {
  const from = Date.now() - DAY;
  return jobs().filter((j) => j.status === 'done' && j.finished_at * 1000 > from).map((j) => ({ at: j.finished_at * 1000, a: jobTitle(j), b: localJob(j) ? 'Local model' : 'Night Shift' }))
    .concat(loc.notes.map((n) => ({ at: n.at, a: n.title, b: n.source }))).sort((a, b) => b.at - a.at).slice(0, 12);
}
function horizon() {
  const d = new Date(), now = d.getHours() + d.getMinutes() / 60, m0 = midnight(), H = (sec) => (sec * 1000 - m0) / HOUR, w = get('weather'), lanes = [], from = now < 6 ? 0 : 6;
  // The forecast was for "today" when it was fetched; yesterday's isn't drawn as if it were today's.
  if (w && new Date(src.weather.at).toDateString() === d.toDateString()) lanes.push({ n: 'Weather', sub: String(w.place || '').split(',')[0], k: 1.7, temp: w.hourly.temp, rain: w.hourly.rain });
  if (get('jobs')) {
    const ends = [], bl = jobs().filter((j) => j.started_at && (j.finished_at || j.status === 'running')).map((j) => ({ a: H(j.started_at), b: j.status === 'running' ? now : H(j.finished_at), j })).filter((x) => x.b > from && x.a < 48).sort((a, b) => a.a - b.a)
      .map(({ a, b, j }) => { a = Math.max(from, a); let r = ends.findIndex((e) => e <= a + .01); if (r < 0) r = ends.length < 2 ? ends.push(0) - 1 : ends.indexOf(Math.min(...ends)); ends[r] = b; return { a, b, r, n: `#${j.id} ${jobTitle(j)}`, t: `#${j.id} ${j.title}, ${j.status}`, soft: j.status !== 'running', c: localJob(j) ? 'var(--c2)' : 'var(--c1)' }; });
    const q = jobs().filter((j) => j.status === 'queued').length, f = bl.filter((x) => x.soft).length;
    lanes.push({ n: 'Night Shift', sub: `${f} today, ${q} queued`, k: 1.6, rows: Math.max(1, ends.length), bl });
  }
  const pc = (get('pc') || []).map((p) => [H(p[0]), p[1]]).filter((p) => p[0] >= from); lanes.push({ n: 'This PC', sub: 'processor', k: 1, load: pc });
  if (loc.places.length === 2) {
    const here = -d.getTimezoneOffset(), awake = (p, h) => { const x = (((h + (p.offset - here) / 60) % 24) + 24) % 24; return x >= 8 && x < 22; }, bl = [];
    for (let h = from; h < 48; h += .5) if (loc.places.every((p) => awake(p, h))) { const l = bl[bl.length - 1]; if (l && l.b === h) l.b = h + .5; else bl.push({ a: h, b: h + .5, n: 'Both up', t: loc.places.map((p) => p.city).join(' and ') + ' are both up' }); }
    for (const b of bl) b.soft = !(now >= b.a && now < b.b);
    lanes.push({ n: 'Call window', sub: loc.places.map((p) => p.city).join(', '), k: .75, bl });
  }
  return { k: 'horizon', lanes, now, from, clock: hm(d) };
}
const brief = () => { // what's true right now, most useful first; also what "Read it out" says
  const o = [], m = toMerge().length, j = running(), w = get('weather'), r = nextRain(), money = get('money'), h = habitsLeft();
  if (m || j) o.push([m ? `${count(m)} Night Shift ${m === 1 ? 'job is' : 'jobs are'} ready to merge.` : '', j ? `${jobTitle(j)} is running now.` : '']);
  if (w) o.push(r !== null ? [`Rain is likely ${r === new Date().getHours() ? 'now' : at24(r)}.`, `It’s ${Math.round(w.current.temperature_2m)} degrees outside.`] : [`It’s ${Math.round(w.current.temperature_2m)} degrees and ${sky(w.current.weather_code).toLowerCase()}.`, 'No rain likely in the next day.']);
  if (money?.is_current && money.left_to_spend !== null && money.left_to_spend !== undefined) o.push([money.left_to_spend >= 0 ? `${gbp(money.left_to_spend / 100)} left to spend` : `${gbp(-money.left_to_spend / 100)} over budget`, 'this month.']);
  if (h) o.push([`${count(h)} ${h === 1 ? 'habit' : 'habits'} left today.`, '']);
  const t = loc.todo.filter((x) => !x.done); if (t.length) o.push([`${count(t.length)} ${t.length === 1 ? 'thing' : 'things'} on your list.`, `First: ${t[0].text}`]);
  return o.slice(0, 4);
};

// ------------------------------------------------------------ the core
const swarm = makeSwarm();
window.orpheusCore = { setState: (s) => voice(['listening', 'talking'].includes(s) ? s : 'idle'), setLevel: (v) => swarm.level(v), word: (w) => swarm.word(w) };
let look = { c1: [255, 138, 61], c2: [255, 92, 147], light: false };
const askBox = () => `<form class="ask"><div class="greet">Listening</div><textarea id="ask" placeholder="Say it or type it" aria-label="Ask Claude" maxlength="4000">${esc(st.draft || '')}</textarea><div class="acts"><button class="go" type="submit">Ask Claude</button><button type="button" data-ui="cancel">Cancel</button></div></form>`;
const canRead = () => 'speechSynthesis' in window && speechSynthesis.getVoices().some((v) => v.localService && /^en/i.test(v.lang));
function heroHtml() {
  const label = { idle: loc.setup.claude ? 'Click to talk' : '', listening: 'Listening', talking: 'Talking' }[st.voice];
  const b = brief(), m = toMerge().length;
  const say = st.voice === 'listening' ? askBox() : `<div class="greet">${greeting()}${loc.setup.name ? ', ' + esc(loc.setup.name) : ''}</div>${b.map(([x, y]) => `<p>${x ? `<b>${esc(x)}</b> ` : ''}${esc(y)}</p>`).join('') || '<p>Nothing to report yet. Panels fill in as their data arrives.</p>'}<div class="acts">${m ? act({ t: 'open', page: 'module:nightshift' }, 'Review merges', 'go') : act({ t: 'open', page: 'Today' }, 'See today', 'go')}${readBtn()}</div>`;
  return `<div class="brief">${say}</div>${label ? `<div class="st"><i></i>${label}</div>` : ''}`;
}
const readBtn = () => st.voice === 'talking' ? '<button data-ui="hush">Stop</button>' : canRead() ? '<button data-ui="read">Read it out</button>' : '';
function coreHtml() {
  const n = needs().length, money = get('money'), cards = get('cards')?.cards, m = toMerge().length, j = running(), S = [];
  const sat = (id, v) => { const x = mod(id); if (x) S.push([id, x.name, v ?? x.state]); };
  sat('nightshift', j ? `#${j.id} running` : m ? `${m} to merge` : 'nothing waiting');
  sat('finigan', money?.kpis ? gbp(money.kpis.spend / 100) + ' this month' : null);
  sat('scholar', cards ? (cards.due ? cards.due + ' to review' : 'reviews done') : null);
  sat('momentum', get('habitsToday') ? (habitsLeft() ? habitsLeft() + ' left today' : 'habits done') : null);
  sat('dealer', get('deals') ? plural(get('deals').length, 'deal') : null);
  for (const x of loc.modules) { if (S.length >= 5) break; if (!S.some((s) => s[0] === x.id)) S.push([x.id, x.name, x.state]); }
  const at = [[14, 22], [86, 13], [12, 60], [90, 42], [86, 72]];
  const say = st.voice === 'listening' ? askBox() : `<div class="greet">${greeting()}. ${n ? `${count(n)} ${n === 1 ? 'thing needs' : 'things need'} you.` : 'Nothing needs you.'}</div><p>${loc.setup.claude ? 'Click me to ask Claude something.' : ''}</p>${readBtn() ? `<div class="acts">${readBtn()}</div>` : ''}`;
  return `<svg class="wire" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">${S.map((_, i) => `<path d="M50 38Q${(50 + at[i][0]) / 2} ${at[i][1]} ${at[i][0]} ${at[i][1]}" fill="none" stroke="var(--line-strong)" stroke-opacity=".7" vector-effect="non-scaling-stroke"/>`).join('')}</svg>` +
    S.map(([id, nm, v], i) => `<button class="sat ${at[i][0] < 50 ? 'l' : 'r'}" style="top:${at[i][1]}%" data-do="${esc(JSON.stringify({ t: 'open', page: 'module:' + id }))}"><small>${esc(nm)}</small><b>${esc(v)}</b></button>`).join('') + `<div class="word">${say}</div>`;
}
function voice(v) {
  if (st.voice === v) return;
  st.voice = v; cores();
  if (v === 'listening') $('ask')?.focus();
}
function cores() {
  for (const id of ['hero', 'core']) {
    const el = document.querySelector(`.w-${id} .say`); if (!el) continue;
    const box = $('ask'); if (box && el.contains(box) && st.voice === 'listening') continue; // you're typing in it
    const h = id === 'hero' ? heroHtml() : coreHtml();
    el.classList.toggle('asking', st.voice === 'listening');
    if (el.__h !== h) { el.__h = h; el.innerHTML = h; }
  }
}
function talk() {
  if (st.voice === 'talking') return hush();
  if (st.voice === 'listening') return voice('idle');
  if (!loc.setup.claude) return;
  st.draft = ''; voice('listening'); send({ t: 'dictate' });
}
function read() { // Windows' own voices, on this PC; the core moves with each word
  hush();
  const text = brief().map((b) => b.filter(Boolean).join(' ')).join(' ') || 'Nothing to report yet.';
  const u = new SpeechSynthesisUtterance(greeting() + '. ' + text), v = speechSynthesis.getVoices().filter((x) => x.localService);
  u.voice = v.find((x) => x.lang === 'en-GB') || v.find((x) => /^en/i.test(x.lang)) || null;
  u.onboundary = (e) => { if (e.name === 'word') swarm.word(u.text.substr(e.charIndex, e.charLength || 6)); };
  u.onend = u.onerror = () => { if (st.voice === 'talking') voice('idle'); };
  voice('talking'); speechSynthesis.speak(u);
}
function hush() { if ('speechSynthesis' in window) speechSynthesis.cancel(); if (st.voice === 'talking') voice('idle'); }
const still = matchMedia('(prefers-reduced-motion: reduce)');
let last = 0, drew = 0;
function frame(now) {
  requestAnimationFrame(frame);
  if (!st.showing || document.hidden || now - last < 38) return;
  const dt = last ? Math.min(.08, (now - last) / 1000) : .04; last = now;
  if (still.matches && drew > 3 && st.voice === 'idle') return; // hold still unless it's telling you something
  const cv = document.querySelector(st.page === 'today' ? '.w-core canvas' : '.w-hero canvas'), b = cv?.getBoundingClientRect();
  if (b && b.width && b.bottom > 0 && b.top < innerHeight) { swarm.draw(cv, dt, st.voice, look); drew++; }
}

// ------------------------------------------------------------ drawing panels
const cards = {};
const box = new ResizeObserver((es) => { for (const e of es) charts(e.target); });
function card(id, p, into) {
  const el = document.createElement('section');
  el.className = `card w-${id} ${p.cls || ''}`; el.setAttribute('aria-label', p.n); el.dataset.id = id;
  if (p.raw) el.innerHTML = `<canvas ${id === 'hero' ? 'data-cx=".23" data-cy=".47" data-rh=".31" data-rw=".15"' : 'data-floor="0" data-cx=".5" data-cy=".38" data-rh=".235" data-rw=".165"'} role="button" tabindex="0" aria-label="Talk to Orpheus"></canvas><div class="say" style="display:contents"></div>`;
  else el.innerHTML = '<div class="head"><span class="h"></span><span class="r"></span></div><div class="body"></div>';
  into.append(el); cards[id] = el; box.observe(el);
}
function render(id) {
  const p = P[id] || T[id], el = cards[id]; if (!el || !p) return;
  if (p.raw) return cores();
  let v; try { v = p.draw(); } catch (e) { console.error(id, e); v = { b: none('This panel’s data didn’t look right.') }; }
  const h = v.h || (p.open ? `<button class="plain" data-do="${esc(JSON.stringify({ t: 'open', page: p.open }))}" title="Open"><h2>${p.n}</h2></button>` : `<h2>${p.n}</h2>`);
  const key = h + (v.r || '') + v.b;
  el.__c = v.c || {};
  if (el.__key !== key) {
    const f = document.activeElement, id2 = f && el.contains(f) ? f.id : '', keep = id2 && f.value, top = el.querySelector('.list')?.scrollTop;
    el.__key = key; el.querySelector('.h').innerHTML = h; el.querySelector('.r').innerHTML = v.r || ''; el.querySelector('.body').innerHTML = v.b;
    if (id2 && $(id2)) { $(id2).value = keep; $(id2).focus(); } // don't take away what you're typing
    const l = el.querySelector('.list'); if (l && top) l.scrollTop = top;
  }
  charts(el, true);
}
function charts(el, force) {
  for (const c of el.querySelectorAll('[data-c]')) {
    const d = el.__c?.[c.dataset.c]; if (!d || !c.clientWidth || c.clientHeight < 12) continue;
    const k = c.clientWidth + 'x' + c.clientHeight; if (!force && c.__k === k) continue; c.__k = k;
    try { c.innerHTML = F[d.k](c, d); if (c.__hit) hover(c); } catch (e) { console.error(d.k, e); c.textContent = ''; }
  }
}
const visible = () => st.page === 'today' ? Object.keys(T) : order().filter((id) => !hidden().has(id));
const draw = () => { topBar(); visible().forEach(render); };
let queued = 0;
const soon = () => { if (!queued) queued = requestAnimationFrame(() => { queued = 0; draw(); }); };

// ------------------------------------------------------------ layout: panels fill rows in order; a short row is stretched to fit
const usable = (id) => (!P[id].mod || mod(P[id].mod)) && (!P[id].has || P[id].has());
const order = () => { const all = Object.keys(P), o = (loc.setup.order || []).filter((id) => P[id]); return o.concat(all.filter((id) => !o.includes(id))).filter(usable); };
const hidden = () => { const o = loc.setup.order || []; return new Set((loc.setup.hidden || []).concat(Object.keys(P).filter((id) => P[id].off && !o.includes(id)))); };
function layout() {
  const w = innerWidth, t = w >= 2200 ? 'x' : w >= 1180 ? 'm' : w >= 760 ? 's' : 'xs', n = t === 'x' ? 24 : 12, k = t === 'x' ? 2 : t === 'm' ? 0 : 1;
  st.tier = t; document.body.className = t;
  const ids = visible(); if (st.page === 'today') return;
  let row = [], used = 0; const rows = [];
  for (const id of ids) { const s = t === 'xs' ? 12 : P[id].s[k]; if (used + s > n) { rows.push(row); row = []; used = 0; } row.push([id, s]); used += s; }
  if (row.length) rows.push(row);
  const heights = [];
  for (const r of rows) {
    const sum = r.reduce((a, x) => a + x[1], 0); let given = 0;
    r.forEach(([id, s], i) => { const v = i === r.length - 1 ? n - given : Math.round(s * n / sum); given += v; cards[id].style.gridColumn = 'span ' + v; });
    const tall = r.some(([id]) => P[id].tall); heights.push(t === 'x' ? `minmax(${tall ? 22 : 18}em, ${tall ? 1.15 : 1}fr)` : tall ? '22.5em' : '17.4em');
  }
  $('dashboard').style.gridTemplateRows = t === 'xs' ? '' : heights.join(' ');
}
function place() {
  const g = $('dashboard'), off = hidden(), all = order();
  for (const id of Object.keys(P)) if (!cards[id]) card(id, P[id], g);
  for (const id of all) { g.append(cards[id]); cards[id].hidden = off.has(id); }
  for (const id of Object.keys(P)) if (!all.includes(id)) cards[id].hidden = true;
  arrange(); layout();
}
function topBar() {
  $('date').textContent = new Date().toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' }); $('clock').textContent = hm(Date.now());
  const h = (st.page === 'dashboard' ? `<button data-ui="arrange">${st.arrange ? 'Done' : 'Arrange'}</button>` : '') + '<button data-do=\'{"t":"refresh"}\'>Refresh</button>';
  if ($('tools').__h !== h) { $('tools').__h = h; $('tools').innerHTML = h; }
}
function arrange() {
  const on = st.arrange && st.page === 'dashboard', off = hidden();
  document.querySelectorAll('.arr').forEach((e) => e.remove());
  $('tray').hidden = !on; if (!on) return;
  $('tray').innerHTML = '<span>Drag panels to move them.</span>' + order().filter((id) => off.has(id)).map((id) => `<button data-show="${id}">Add ${P[id].n}</button>`).join('') + '<button data-ui="reset">Put everything back</button>';
  for (const id of order()) { const a = document.createElement('div'); a.className = 'arr'; a.draggable = true; a.innerHTML = `<b>${P[id].n}</b><div class="acts"><button data-move="-1" aria-label="Move ${P[id].n} earlier">←</button><button data-hide="${id}">Hide</button><button data-move="1" aria-label="Move ${P[id].n} later">→</button></div>`; cards[id].append(a); }
}
function save(o, h) { loc.setup.order = o; loc.setup.hidden = [...h]; send({ t: 'layout', order: o, hidden: loc.setup.hidden }); place(); draw(); }
const full = () => { const o = order(); return o.concat(Object.keys(P).filter((id) => !o.includes(id) && !P[id].off)); };

// ------------------------------------------------------------ clicks and keys
document.addEventListener('click', (e) => {
  const b = e.target.closest('button, canvas, input[type=checkbox]'); if (!b) return;
  if (b.matches('canvas')) return talk();
  const d = b.dataset;
  if (d.do) return send(JSON.parse(d.do));
  if (d.todo !== undefined) return send({ t: 'todo', op: 'tick', i: +d.todo, text: loc.todo[+d.todo]?.text });
  if (d.drop !== undefined) return send({ t: 'todo', op: 'remove', i: +d.drop, text: loc.todo[+d.drop]?.text });
  if (d.show) { const h = hidden(); h.delete(d.show); return save([...full().filter((x) => x !== d.show), d.show], h); }
  if (d.hide) return save(full(), hidden().add(d.hide));
  if (d.move) { const id = b.closest('.card').dataset.id, off = hidden(), o = full(), v = o.filter((x) => !off.has(x)), to = v[v.indexOf(id) + +d.move]; if (!to) return; const i = o.indexOf(id), j = o.indexOf(to); [o[i], o[j]] = [o[j], o[i]]; save(o, off); return cards[id].querySelector(`[data-move="${d.move}"]`)?.focus(); }
  if (d.ui === 'arrange') { st.arrange = !st.arrange; arrange(); return topBar(); }
  if (d.ui === 'reset') return save([], new Set());
  if (d.ui === 'cancel') return voice('idle');
  if (d.ui === 'read') return read();
  if (d.ui === 'hush') return hush();
});
document.addEventListener('change', (e) => { if (e.target.dataset.pick === 'market') send({ t: 'market', symbol: e.target.value }); });
const ask = () => { const v = $('ask')?.value.trim(); if (!v) return $('ask')?.focus(); voice('idle'); send({ t: 'ask', text: v }); };
document.addEventListener('submit', (e) => { e.preventDefault(); ask(); });
document.addEventListener('input', (e) => { if (e.target.id === 'ask') st.draft = e.target.value; });
document.addEventListener('keydown', (e) => {
  const el = e.target;
  if (e.key === 'Escape') { if (st.voice === 'listening') voice('idle'); else hush(); }
  if (e.key === 'Enter' && el.id === 'ask' && !e.shiftKey && !e.isComposing) { e.preventDefault(); ask(); }
  if (e.key === 'Enter' && el.id === 'newtodo' && el.value.trim()) { send({ t: 'todo', op: 'add', text: el.value.trim() }); el.value = ''; }
  if ((e.key === 'Enter' || e.key === ' ') && el.matches('canvas')) { e.preventDefault(); talk(); }
});
let drag = null;
document.addEventListener('dragstart', (e) => { const c = e.target.closest?.('.arr')?.parentElement; if (!c) return; drag = c.dataset.id; e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', drag); c.classList.add('drag'); });
document.addEventListener('dragover', (e) => { const c = e.target.closest?.('.card'); document.querySelectorAll('.over').forEach((x) => x !== c && x.classList.remove('over')); if (drag && c && c.dataset.id !== drag) { e.preventDefault(); c.classList.add('over'); } });
document.addEventListener('dragend', () => { document.querySelectorAll('.drag, .over').forEach((x) => x.classList.remove('drag', 'over')); drag = null; });
document.addEventListener('drop', (e) => { const to = e.target.closest?.('.card')?.dataset.id; if (!drag || !to || to === drag) return; e.preventDefault(); const o = full(), after = o.indexOf(drag) < o.indexOf(to), r = o.filter((x) => x !== drag); r.splice(r.indexOf(to) + (after ? 1 : 0), 0, drag); save(r, hidden()); });

// ------------------------------------------------------------ messages from Orpheus, theme, start
function onMessage(m) {
  if (m.t === 'data') { const had = usableKey(); src[m.key] = m.value; if (had !== usableKey()) place(); soon(); }
  else if (m.t === 'local') { loc[m.key] = m.data ?? loc[m.key]; if (['setup', 'modules', 'places'].includes(m.key)) place(); soon(); }
  else if (m.t === 'page') { st.page = m.page === 'today' ? 'today' : 'dashboard'; $('dashboard').hidden = st.page === 'today'; $('today').hidden = st.page !== 'today'; if (st.voice === 'listening') st.voice = 'idle'; drew = 0; scrollTo(0, 0); arrange(); layout(); draw(); cores(); }
  else if (m.t === 'showing') { st.showing = m.on; if (!m.on) hush(); else soon(); }
}
const usableKey = () => Object.keys(P).filter(usable).join();
host && host.addEventListener('message', (e) => onMessage(e.data));
function theme() {
  const s = getComputedStyle(document.documentElement), rgb = (n, d) => { const v = s.getPropertyValue(n).trim(); return /^#[0-9a-f]{6}$/i.test(v) ? [1, 3, 5].map((i) => parseInt(v.slice(i, i + 2), 16)) : d; };
  look = { c1: rgb('--hub-accent', look.c1), c2: rgb('--hub-accent-2', look.c2), light: document.documentElement.dataset.hubTheme === 'light' };
  drew = 0;
}
const redraw = () => { theme(); Object.values(cards).forEach((c) => charts(c, true)); };
addEventListener('hubtheme', () => { redraw(); document.fonts.ready.then(redraw); });
document.fonts.addEventListener?.('loadingdone', redraw);
let rz = 0; addEventListener('resize', () => { cancelAnimationFrame(rz); rz = requestAnimationFrame(() => { layout(); visible().forEach((id) => charts(cards[id])); }); });
if ('speechSynthesis' in window) speechSynthesis.onvoiceschanged = cores;
for (const id of Object.keys(T)) card(id, T[id], $('today'));
theme(); place(); draw();
setInterval(() => { if (st.showing) draw(); }, 20000);
requestAnimationFrame(frame);
send({ t: 'ready' });
