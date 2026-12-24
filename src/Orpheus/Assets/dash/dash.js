// The dashboard and Today. Orpheus sends the data and does the work; this file only draws it and passes clicks on.
// From Orpheus: {t:"data", key, value:{data, at, error}} for fetched sources, {t:"local", key, data} for things it already
// knows, {t:"page"}, {t:"showing"}. To Orpheus: {t:"ready"}, "open", "start", "market", "layout", "todo", "ask"...
'use strict';
const host = window.chrome && window.chrome.webview;
const send = (m) => host && host.postMessage(m);
const $ = (id) => document.getElementById(id);

const src = {}, loc = { setup: { spots: {} }, modules: [], todo: [], events: [], notes: [], places: [], speed: {}, apps: null, lights: null, voice: {}, layouts: [], programs: null };
const st = { page: 'dashboard', showing: true, voice: 'idle', arrange: false, trial: null, tier: 'm', qa: null, last: null, cal: {}, later: new Set() };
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
const nextRain = (w = get('weather')) => { const h = w?.hourly; if (!h) return null; const now = new Date().getHours(); for (let i = now; i < Math.min(47, now + 24); i++) if ((h.rain[i] ?? 0) >= 50) return i; return null; };
const at24 = (h) => (h >= 24 ? 'tomorrow at ' : 'at ') + String(h % 24).padStart(2, '0') + ':00';

// ------------------------------------------------------------ building blocks
const act = (o, label, cls = '') => `<button class="${cls}" data-do="${esc(JSON.stringify(o))}">${esc(label)}</button>`;
const ch = (n, label = '') => `<div class="c" data-c="${n}" ${label ? `role="img" aria-label="${esc(label)}"` : ''}></div>`;
const none = (text, b = '') => `<div class="none"><span>${esc(text)}</span>${b}</div>`;
const keyOf = (...p) => p.map(([n, c]) => `<span class="key"><i style="background:var(--${c})"></i>${n}</span>`).join('');
const PERIODS = ['1D', '1W', '1M', '3M', '1Y', '5Y'];
const chips = (q, field) => q.s.size === 's' ? `<span>${SPAN[q.s[field]]}</span>` : `<div class="chips" role="group" aria-label="Period">${PERIODS.map((p) => `<button class="${p === q.s[field] ? 'on' : ''}" aria-pressed="${p === q.s[field]}" data-do="${esc(JSON.stringify({ t: 'opt', id: q.id, key: field, value: p }))}">${p}</button>`).join('')}</div>`;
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

// ------------------------------------------------------------ panels (w: a usual width that isn't the common one; see layout.js)
const P = {
  hero: { n: 'The Swarm', cls: 'hero', raw: 1 },
  focus: { n: 'Needs you', cls: 'focus', has: () => !classic(), draw() {
    const all = focusList(), v = all.filter((x) => !st.later.has(x.a)), x = v[0];
    if (!x) return { b: `<div class="fh" style="--n:18">${all.length ? 'That can all wait.' : 'Nothing needs you.'}</div><p>${all.length ? `${plural(all.length, 'thing')} put off for now` : esc(calm())}</p><div class="acts">${all.length ? '<button data-ui="unlater">Show them again</button>' : act({ t: 'open', page: 'Today' }, 'See today')}</div>${useHtml()}` };
    return { b: `<div class="fh" style="--n:${Math.max(14, x.a.length)}">${esc(x.a)}</div><p class="clip">${esc(x.b)}</p><div class="fr1"><div class="acts">${act(x.o, x.go, 'go3')}<button class="soft" data-ui="later" data-key="${esc(x.a)}" title="Put it off until Orpheus restarts">Later</button></div>${v.length > 1 ? `<ul>${v.slice(1, 4).map((y) => `<li><button class="plain clip" data-do="${esc(JSON.stringify(y.go === 'Done' ? { t: 'open', page: 'Today' } : y.o))}" title="${esc(y.b)}">${esc(y.a)}</button></li>`).join('')}</ul><button class="plain more" data-do='{"t":"open","page":"Today"}'>${v.length - 1} more</button>` : ''}</div>${useHtml()}` };
  } },
  weather: { n: 'Weather', tall: 1, draw(q) {
    const k = q.src[0] || 'weather', w = get(k), place = q.place;
    if (!place) return { b: none('Set your town to see the weather here and on Today.', act({ t: 'location', id: q.id }, 'Set location', 'go')) };
    if (!w) return { b: wait(k) };
    const rain = nextRain(w), d = w.daily;
    return { r: `<button class="plain" data-do="${esc(JSON.stringify({ t: 'location', id: q.id }))}" title="Change location">${esc(place)}</button>`,
      b: `<div class="line1"><span class="big v">${Math.round(w.current.temperature_2m)}°</span><span class="sub clip">${sky(w.current.weather_code)}${rain !== null ? `. Rain likely ${rain === new Date().getHours() ? 'now' : at24(rain)}` : ', no rain likely today'}</span></div>` + ch('week', 'Seven day forecast: low and high temperature, and chance of rain') + '<div class="faint">right: chance of rain</div>',
      c: { week: { k: 'range', temp: 1, axis: false, right: 1, min: Math.min(...d.temperature_2m_min) - 5, max: Math.max(...d.temperature_2m_max) + 5, f: (v) => Math.round(v) + '°', r: d.time.map((t, i) => { const r = d.precipitation_probability_max[i] ?? 0; return { n: i ? new Date(t).toLocaleDateString('en-GB', { weekday: 'short' }) : 'Today', lo: d.temperature_2m_min[i], hi: d.temperature_2m_max[i], t: r + '%', tc: r >= 50 ? 'var(--text)' : 'var(--faint)' }; }) } } };
  } },
  market: { n: 'Markets', draw(q) {
    const { symbol, mp } = q.s, list = loc.setup.markets || [], k = `m:${symbol}:${mp}`, m = get(k), known = list.some((x) => x.symbol === symbol);
    const h = q.s.label ? undefined : `<select aria-label="Market" data-pick="${q.id}">${(known ? list : [{ symbol, name: q.s.name || symbol }, ...list]).map((x) => `<option value="${esc(x.symbol)}" ${x.symbol === symbol ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}<option value="?">Find another…</option></select>`;
    if (!m) return { h, r: chips(q, 'mp'), b: wait(k) };
    const c = (m.price / m.from - 1) * 100, f = (v) => /^\^/.test(symbol) ? int(v) : cash(v, m.currency || 'GBP', Math.abs(m.price) < 1000 ? 2 : 0);
    return { h, r: chips(q, 'mp'), b: `<div class="line1"><span class="big v">${f(m.price)}</span><span class="v ${tone(c)}">${pct(c)}</span><span class="faint clip">${SPAN[mp]}</span></div>` + ch('m', 'Price ' + SPAN[mp]),
      c: { m: { k: 'line', s: [{ n: '', v: m.v, c: 'var(--c1)' }], area: 1, ends: false, f, x: ticks(m.t, mp), xt: stamp(m.t, mp) } } };
  } },
  fx: { n: 'Exchange rates', name: (q) => q.s.pairs.split(',').every((p) => p.startsWith('GBP')) ? 'Pound against' : 'Exchange rates', draw(q) {
    const p = q.s.fp, ps = q.s.pairs.split(','), one = ps.every((x) => x.slice(0, 3) === ps[0].slice(0, 3)), nm = (x) => one ? x.slice(3) : x.slice(0, 3) + '/' + x.slice(3), r = chips(q, 'fp');
    const ms = ps.map((x) => get(`m:${x}=X:${p}`)), miss = ms.findIndex((m) => !m);
    if (miss >= 0) return { r, b: wait(`m:${ps[miss]}=X:${p}`) };
    const n = Math.min(...ms.map((m) => m.v.length)), rel = (m) => m.v.slice(-n).map((v) => (v / m.v[m.v.length - n] - 1) * 100), t = ms[0].t.slice(-n), rate = (v) => v.toFixed(v < 20 ? 4 : 2);
    const conv = q.s.conv === '1' ? `<label class="conv"><input id="amt-${q.id}" data-amt="${q.id}" inputmode="decimal" maxlength="12" aria-label="Amount in ${ps[0].slice(0, 3)}" value="${esc(q.s.amount || 100)}"><span>${ps[0].slice(0, 3)} is</span><b class="v clip" data-conv="${q.id}">${converted(q)}</b></label>` : '';
    return { r, b: `<div class="line1" style="gap:1.3em">${ps.map((x, i) => `<span class="key"><i style="background:var(--c${i + 1})"></i>${nm(x)} <b class="v" style="color:var(--text)">${rate(ms[i].price)}</b></span>`).join('')}${ps.length < 3 ? `<span class="faint clip">change ${SPAN[p]}</span>` : ''}</div>` + ch('x', 'Change in each rate') + conv,
      c: { x: { k: 'line', s: ps.map((x, i) => ({ n: nm(x), v: rel(ms[i]), c: `var(--c${i + 1})` })), f: (v) => (v > 0 ? '+' : '') + v.toFixed(Math.abs(v) < 10 ? 1 : 0) + '%', ref: { v: 0, n: '' }, x: ticks(t, p), xt: stamp(t, p) } } };
  } },
  night: { n: 'Night Shift', open: 'module:nightshift', has: () => get('jobs') || mod('nightshift'), draw() {
    if (!get('jobs')) return { b: wait('jobs') };
    const j = running(), q = jobs().filter((x) => x.status === 'queued').length, m = toMerge().length, bt = j?.budget?.turns;
    const top = j ? `<div class="line1"><b class="clip">#${esc(j.id)} ${esc(jobTitle(j))}</b><span class="faint" style="margin-left:auto">${j.turns ? `step ${j.turns}${bt ? ' of ' + bt : ''}` : 'just started'}</span></div>${bt ? `<div class="prog"><i style="width:${Math.min(100, 100 * j.turns / bt)}%"></i></div>` : ''}`
      : `<div class="line1"><span>Nothing running</span><span class="faint clip">${q ? q + ' queued' : 'queue empty'}${m ? `, ${m} to merge` : ''}</span></div>`;
    return { r: keyOf(['Claude', 'c1'], ['Local', 'c2']), b: top + ch('j', 'Jobs finished each day this week'),
      c: { j: { k: 'bars', x: dayNames(7, { weekday: 'short' }), s: [{ n: 'Claude', v: byDay(7, (x) => localJob(x) || x.status !== 'done' ? 0 : 1), c: 'var(--c1)' }, { n: 'Local', v: byDay(7, (x) => localJob(x) && x.status === 'done' ? 1 : 0), c: 'var(--c2)' }] } } };
  } },
  money: { n: 'Spending this month', open: 'module:finigan', mod: 'finigan', draw: () => fromModule('finigan', 'money', (d) => {
    if (d.empty || !d.pace) return { b: none('Finigan has no transactions yet. Import a statement there first.', act({ t: 'open', page: 'module:finigan' }, 'Open Finigan')) };
    const me = d.pace.map((p) => p.actual).filter((v) => v !== null).map((v) => v / 100), us = d.pace.map((p) => p.typical), typ = us.every((v) => v !== null) ? us.map((v) => v / 100) : null, left = d.left_to_spend;
    return { r: d.days_old > 7 ? `<span>data to ${dm(d.last_date)}</span>` : '', b: `<div class="line1"><span class="big v">${gbp((d.kpis?.spend || 0) / 100)}</span><span class="sub clip">by day ${d.day}${left !== null && left !== undefined ? (left >= 0 ? `, ${gbp(left / 100)} left` : `, ${gbp(-left / 100)} over`) : ''}</span></div>` + ch('p', 'Spending so far this month against a usual month'),
      c: { p: me.length < 2 ? null : { k: 'line', s: [{ n: 'Now', v: me, c: 'var(--c1)', len: d.pace.length, w: 2.6, solid: 1 }].concat(typ ? [{ n: 'Usual', v: typ, c: 'var(--sub)', w: 1.6 }] : []), area: 1, min: 0, f: gbp, x: ['1st', '10th', '20th', d.pace.length === 31 ? '31st' : d.pace.length + 'th'], xt: (i) => 'Day ' + (i + 1) } } };
  }) },
  pc: { n: 'This PC', draw(q) {
    let v = (get('pc') || []).filter((p) => p[0] > Date.now() / 1000 - 3600);
    for (let i = v.length - 1; i > 0; i--) if (v[i][0] - v[i - 1][0] > 200) { v = v.slice(i); break; } // asleep, or Orpheus was closed: only since then
    if (!v.length) return { b: none('Taking the first readings…') };
    const last = v[v.length - 1], ago = Math.round((last[0] - v[0][0]) / 60), of = (i) => v.map((p) => p[i]);
    const one = (n, i, x) => `<div><span class="key"><i style="background:${i < 3 ? `var(--c${i})` : 'var(--faint)'}"></i>${n}</span><b class="v" data-pc="${i}">${last[i]}%</b>${x || ''}</div>`;
    return { r: `<span>${v.length > 1 ? `last ${ago > 55 ? 'hour' : plural(Math.max(1, ago), 'minute')}` : ''}</span>`,
      b: `<div class="pcs">${one('CPU', 1)}${one('Memory', 2)}${one('Disk', 3, '<small class="faint">full</small>')}</div><div class="pcb">${v.length > 1 ? ch('pc', 'Processor and memory over the last hour') : ''}<div class="prs" data-by="${q.s.by === 'mem' ? 'mem' : 'cpu'}"></div></div>`, after: programs,
      c: v.length > 1 ? { pc: { k: 'line', area: 1, ends: false, min: 0, max: 100, f: (x) => int(x) + '%', x: [ago > 55 ? '1 hour ago' : `${Math.max(1, ago)} min ago`, 'now'], at: (k) => hm(v[Math.round(k * (v.length - 1))][0] * 1000), s: [{ n: 'CPU', v: of(1), c: 'var(--c1)', solid: 1 }, { n: 'Memory', v: of(2), c: 'var(--c2)' }] } } : {} };
  } },
  todo: { n: 'To do', draw(q) {
    const items = loc.todo.map((x, i) => ({ ...x, i })).filter((x) => q.s.hidedone !== '1' || !x.done).sort((a, b) => a.done - b.done);
    const ev = loc.events.map((e) => ({ ...e, d: Math.round((new Date(e.date + 'T00:00') - midnight()) / DAY) })).filter((e) => e.d >= 0).sort((a, b) => a.d - b.d).slice(0, 2);
    return { r: ev.length ? '' : '', b: `<div class="list">${items.map((x) => `<div class="td"><label><input type="checkbox" ${x.done ? 'checked' : ''} data-todo="${x.i}"><span>${esc(x.text)}</span></label><button data-drop="${x.i}" aria-label="Remove ${esc(x.text)}" title="Remove">×</button></div>`).join('') || '<span class="faint">Nothing to do.</span>'}</div>${ev.map((e) => `<div class="ev"><span>${esc(e.title || 'Event')}</span><span class="faint">${e.d === 0 ? 'today' : e.d === 1 ? 'tomorrow' : 'in ' + e.d + ' days'}</span></div>`).join('')}<input id="newtodo" placeholder="Add something and press Enter" aria-label="Add a to-do" maxlength="300">` };
  } },
  fares: { n: 'Flight deals', open: 'module:dealer', mod: 'dealer', draw: () => fromModule('dealer', 'deals', (d) => {
    const v = d.filter((x) => x.price > 0 && x.baseline > 0).slice(0, 5);
    if (!v.length) return { b: none('No deals below the usual price right now.') };
    return { r: '<span>line: the usual price</span>', b: ch('f', 'Today’s fares against the usual price'), c: { f: { k: 'hbar', max: 108, r: v.map((x) => ({ n: String(x.destination || '?').slice(0, 14), v: 100 * x.price / x.baseline, goal: 100, t: cash(x.price, x.currency || 'GBP'), c: x.price / x.baseline < .6 ? 'var(--c1)' : 'var(--c3)' })) } } };
  }) },
  habits: { n: 'Habits', open: 'module:momentum', mod: 'momentum', draw: () => fromModule('momentum', 'habits', (d) => {
    const S = { met: 1, partial: .5 }, v = (d.habits || []).filter((h) => (h.recent || []).length > 1).slice(0, 6);
    if (!v.length) return { b: none('No habits yet.', act({ t: 'open', page: 'module:momentum' }, 'Open Momentum')) };
    const n = Math.max(...v.map((h) => h.recent.length)), left = habitsLeft();
    return { r: `<span>${left ? left + ' left today' : 'current streak'}</span>`, b: ch('h', 'Habits over the last two weeks'), c: { h: { k: 'heat', x: [dm(midnight(1 - n)), 'today'], xt: (i) => dm(midnight(i - n + 1)), vf: (x) => x === 1 ? 'done' : x ? 'partly' : 'not done',
      r: v.map((h) => ({ n: String(h.habit?.name || h.name || '').slice(0, 14), t: h.streak ? `${h.streak} ${h.streak_unit || 'days'}` : '', v: h.recent.map((r) => S[typeof r === 'string' ? r : r.state || r.status] || 0) })) } } };
  }) },
  claude: { n: 'Claude spend', has: () => get('jobs'), draw() {
    const v = byDay(14, (j) => localJob(j) ? 0 : j.cost_usd || 0), all = jobs().reduce((a, j) => a + (localJob(j) ? 0 : j.cost_usd || 0), 0), u = get('nightstate')?.usage, sum = v.slice(-7).reduce((a, b) => a + b, 0);
    return { r: `<span>${u?.seven_day !== undefined && u.seven_day !== null ? Math.round(u.seven_day * 100) + '% of this week’s limit' : '14 days'}</span>`, b: `<div class="line1"><span class="mid v">$${sum.toFixed(2)}</span><span class="faint clip">Night Shift, last 7 days. $${all.toFixed(0)} all time</span></div>` + ch('s', 'Night Shift’s Claude spend by day, at API prices'),
      c: { s: { k: 'bars', x: dayNames(14, { day: 'numeric' }), full: dayNames(14, { day: 'numeric', month: 'short' }), s: [{ n: 'Claude', v, c: 'var(--c1)' }], f: (x) => '$' + x.toFixed(x % 1 && x < 100 ? 1 : 0) } } };
  } },
  time: { n: 'Home and away', draw(q) {
    const places = q.places || loc.places; if (places.length < 2) return { b: none('Pick two places from this panel’s menu.') };
    const here = -new Date().getTimezoneOffset(), up = (p) => { const s = (p.offset - here) / 60, r = []; for (const [a, b] of [[8, 22]]) for (const q of [-24, 0, 24]) { const x = Math.max(0, a - s + q), y = Math.min(24, b - s + q); if (y > x) r.push([x, y]); } return r; };
    const [a, b] = places.map((p) => ({ n: p.city, up: up(p) })), both = []; for (const x of a.up) for (const y of b.up) { const s = Math.max(x[0], y[0]), e = Math.min(x[1], y[1]); if (e > s) both.push([s, e]); }
    const now = new Date(), t = (p) => { const d = new Date(now.getTime() + (p.offset - here) * 6e4); return hm(d) + '</span><span class="sub">' + esc(p.city) + (d.getDate() !== now.getDate() ? ', ' + d.toLocaleDateString('en-GB', { weekday: 'short' }) : ''); };
    return { r: '<span>shaded: both up</span>', b: `<div class="line1">${places.map((p) => `<span class="mid v">${t(p)}</span>`).join('<span style="width:.6em"></span>')}</div>` + ch('a', 'When each place is awake, on your clock'), c: { a: { k: 'awake', r: [a, b], both, now: now.getHours() + now.getMinutes() / 60 } } };
  } },
  net: { n: 'Internet', draw() {
    const { rows = [], running: on, error } = loc.speed, b = `<button data-do='{"t":"speed"}' ${on ? 'disabled' : ''}>${on ? 'Testing…' : 'Test'}</button>`, l = rows[rows.length - 1];
    if (!l) return { r: rows.length ? b : '', b: none(error || (on ? 'Measuring. This takes about 20 seconds.' : 'Test your connection to start a history. Each test uses up to about 300 MB.'), on ? '' : act({ t: 'speed' }, 'Run a speed test')) };
    return { r: `<span class="clip">${error ? 'test failed' : age(l[0] * 1000)}</span>${b}`, b: `<div class="line1"><span class="mid v">${int(l[1])}</span><span class="sub">down</span><span class="mid v">${int(l[2])}</span><span class="sub">up, Mbps</span></div>` + (rows.length > 1 ? ch('n', 'Speed test history') : `<div class="none">${int(l[3])} ms ping. More tests build a graph.</div>`),
      c: rows.length > 1 ? { n: { k: 'line', s: [{ n: 'Down', v: rows.map((r) => r[1]), c: 'var(--c1)' }, { n: 'Up', v: rows.map((r) => r[2]), c: 'var(--c2)' }], min: 0, f: int, x: [dm(rows[0][0] * 1000), dm(l[0] * 1000)], xt: (i) => dm(rows[i][0] * 1000) + ', ' + hm(rows[i][0] * 1000) } } : {} };
  } },
  local: { n: 'Local model tokens', open: 'LocalAI', has: () => get('jobs') || get('localuse'), draw() {
    const used = get('localuse') || {}, day = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    const v = byDay(14, (j) => (j.local_tokens || 0) / 1000), mine = v.map((_, i) => (used[day(new Date(midnight(i - 13)))] || 0) / 1000), sum = [...v.slice(-7), ...mine.slice(-7)].reduce((a, b) => a + b, 0);
    return { r: keyOf(['Your chats', 'c1'], ['Night Shift', 'c2']), b: `<div class="line1"><span class="mid v">${sum < 10 ? sum.toFixed(1) : int(sum)}k</span><span class="faint clip">last 7 days, no charge</span></div>` + ch('l', 'Tokens used by local models each day, by your chats and by Night Shift'),
      c: { l: { k: 'bars', x: dayNames(14, { day: 'numeric' }), full: dayNames(14, { day: 'numeric', month: 'short' }), s: [{ n: 'Your chats', v: mine, c: 'var(--c1)' }, { n: 'Night Shift', v, c: 'var(--c2)' }], f: (x) => (x < 10 && x % 1 ? x.toFixed(1) : int(x)) + 'k' } } };
  } },
  budgets: { n: 'Budgets', open: 'module:finigan', mod: 'finigan', off: 1, draw: () => fromModule('finigan', 'money', (d) => {
    const v = (d.budgets || []).filter((b) => b.budget_p > 0).sort((a, b) => (b.pct || 0) - (a.pct || 0)).slice(0, 6);
    if (!v.length) return { b: none('No budgets set in Finigan yet.') };
    return { r: '<span>line: the limit</span>', b: ch('b', 'Spending against each budget'), c: { b: { k: 'hbar', max: Math.max(120, ...v.map((b) => 100 * b.spent_p / b.budget_p)), r: v.map((b) => ({ n: String(b.category).slice(0, 14), v: 100 * b.spent_p / b.budget_p, goal: 100, c: b.spent_p > b.budget_p ? 'var(--c2)' : 'var(--c1)', t: `${gbp(b.spent_p / 100)} of ${int(b.budget_p / 100)}` })) } } };
  }) },
};
P.ahead = { n: 'Coming up', draw() {
  const v = ahead(), wide = (cards.ahead?.clientWidth || 0) > 44 * parseFloat(getComputedStyle(document.body).fontSize);
  if (wide) return { r: '<span>today and tomorrow</span>', b: ch('z', 'Weather, jobs, this PC and good times to call, today and tomorrow'), c: { z: horizon() } };
  return { b: v.length ? `<div class="list tl">${v.map((x) => `<div class="tr ${x.c || ''}"><span class="v">${esc(x.w)}</span><i></i><div><b>${esc(x.a)}</b>${x.b ? `<small>${esc(x.b)}</small>` : ''}</div></div>`).join('')}</div>` : none('Nothing ahead yet. Weather, jobs and countdowns show here.') };
} };
{ const { hero, focus, ...rest } = P; for (const k of Object.keys(P)) delete P[k]; Object.assign(P, { hero, focus, ...rest }); }
const T = { // Today
  needs: { n: 'Needs you', draw() { const v = needs(); return { r: v.length ? `<span class="v">${v.length}</span>` : '', b: v.length ? `<div class="list">${v.map((x, i) => `<div class="need"><div class="nt"><div><b>${esc(x.a)}</b><small>${esc(x.b)}</small></div>${act(x.o, x.go, i ? '' : 'go')}</div>${x.c ? ch('n' + i) : ''}</div>`).join('')}</div>` : none('Nothing needs you right now.'), c: Object.fromEntries(v.map((x, i) => ['n' + i, x.c]).filter((x) => x[1])) }; } },
  core: { n: 'Orpheus', cls: 'core', raw: 1 },
  done: { n: 'Done for you', draw() { const v = done(); return { r: '<span>last 24 hours</span>', b: v.length ? `<div class="list">${v.map((x) => `<div class="dl"><span class="faint v">${hm(x.at)}</span><span class="two" title="${esc(x.a)}">${esc(x.a)}</span><small>${esc(x.b)}</small></div>`).join('')}</div>` : none('Jobs finished in the last day show here.') }; } },
  hz: { n: 'Now and next', draw() { return { r: '<span>today and tomorrow on one clock</span>', b: ch('z', 'Weather, jobs, this PC and good times to call, today and tomorrow'), c: { z: horizon() } }; } },
  feed: { n: 'Notifications', draw() {
    const v = loc.notes;
    return { r: v.length ? '<button class="plain" data-do=\'{"t":"clearnotes"}\'>Clear</button>' : '', b: v.length ? `<div class="list">${v.map((n) => {
      const h = `<small><span>${esc(n.source)}</span><span>${age(n.at)}</span></small><b>${esc(n.title)}</b>${n.body ? `<p>${esc(n.body)}</p>` : ''}`, c = `nf ${n.read ? '' : 'new1'}`;
      return n.module && mod(n.module) ? `<button class="${c}" title="Open ${esc(n.source)}" data-do="${esc(JSON.stringify({ t: 'open', page: 'module:' + n.module }))}">${h}</button>` : `<div class="${c}">${h}</div>`;
    }).join('')}</div>` : none('Nothing new. Module alerts and anything Orpheus needs to tell you show here.') };
  } },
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
/** The same for the dashboard's focal card: one headline at a time, with the merges counted together. */
function focusList() {
  const m = toMerge(), v = needs(); if (m.length < 2) return v;
  return [{ a: `${plural(m.length, 'job')} ready to merge`, b: m.map(jobTitle).join(', '), go: 'Review', o: { t: 'open', page: 'module:nightshift' } }, ...v.filter((x) => !/^Night Shift #|^waiting in Night Shift/.test(x.b))];
}
const calm = () => { const j = running(), w = get('weather'); return j ? `${jobTitle(j)} is running` : w ? `${Math.round(w.current.temperature_2m)}° and ${sky(w.current.weather_code).toLowerCase()} outside` : 'Enjoy the quiet.'; };
/** What's ahead, soonest first: only things Orpheus really knows. */
function ahead() {
  const o = [], w = get('weather'), r = nextRain(), h = new Date().getHours(), j = running(), q = jobs().filter((x) => x.status === 'queued'), pad = (x) => String(Math.floor(x) % 24).padStart(2, '0') + ':' + String(Math.round(x % 1 * 60)).padStart(2, '0');
  if (j) o.push({ s: h, w: 'Now', a: jobTitle(j), b: 'running in Night Shift', c: 'on' });
  if (r !== null) o.push({ s: r, w: r === h ? 'Now' : pad(r), a: r > 23 ? 'Rain likely tomorrow' : 'Rain likely', b: `${w.hourly.rain[r]}% chance` });
  const call = horizon().lanes.find((l) => l.n === 'Call window'), c = call?.bl.find((x) => x.b > h + .5); if (c) o.push({ s: Math.max(h, c.a), w: c.a <= h ? 'Now' : pad(c.a), a: 'Both awake', b: `${call.sub}, until ${pad(c.b)}` });
  if (q.length) o.push({ s: h + .6, w: 'Next', a: jobTitle(q[0]), b: q.length > 1 ? `and ${q.length - 1} more queued` : 'next in Night Shift' });
  const d = w?.daily; if (d?.time?.[1]) o.push({ s: 30, w: new Date(d.time[1]).toLocaleDateString('en-GB', { weekday: 'short' }), a: `${sky(d.weather_code?.[1] ?? w.current.weather_code)}, ${Math.round(d.temperature_2m_min[1])}° to ${Math.round(d.temperature_2m_max[1])}°`, b: `${d.precipitation_probability_max[1] ?? 0}% chance of rain tomorrow` });
  for (const e of loc.events) { const n = Math.round((new Date(e.date + 'T00:00') - midnight()) / DAY); if (n >= 0 && n < 60) o.push({ s: n ? n * 24 + 8 : h, w: n ? dm(e.date + 'T00:00') : 'Today', a: e.title || 'Event', b: n ? `in ${plural(n, 'day')}` : '' }); }
  return o.sort((a, b) => a.s - b.s).slice(0, 8);
}
function done() {
  const from = Date.now() - DAY;
  return jobs().filter((j) => j.status === 'done' && j.finished_at * 1000 > from).map((j) => ({ at: j.finished_at * 1000, a: jobTitle(j), b: localJob(j) ? 'Local model' : 'Night Shift' })).sort((a, b) => b.at - a.at).slice(0, 12);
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
const brief = (share) => { // share: only what may be passed to Claude with a question, so never money; what's true right now, most useful first; also what "Read it out" says
  const o = [], m = toMerge().length, j = running(), w = get('weather'), r = nextRain(), money = get('money'), h = habitsLeft();
  if (m || j) o.push([m ? `${count(m)} Night Shift ${m === 1 ? 'job is' : 'jobs are'} ready to merge.` : '', j ? `${jobTitle(j)} is running now.` : '']);
  if (w) o.push(r !== null ? [`Rain is likely ${r === new Date().getHours() ? 'now' : at24(r)}.`, `It’s ${Math.round(w.current.temperature_2m)} degrees outside.`] : [`It’s ${Math.round(w.current.temperature_2m)} degrees and ${sky(w.current.weather_code).toLowerCase()}.`, 'No rain likely in the next day.']);
  if (!share && money?.is_current && money.left_to_spend !== null && money.left_to_spend !== undefined) o.push([money.left_to_spend >= 0 ? `${gbp(money.left_to_spend / 100)} left to spend` : `${gbp(-money.left_to_spend / 100)} over budget`, 'this month.']);
  if (h) o.push([`${count(h)} ${h === 1 ? 'habit' : 'habits'} left today.`, '']);
  const t = loc.todo.filter((x) => !x.done); if (t.length) o.push([`${count(t.length)} ${t.length === 1 ? 'thing' : 'things'} on your list.`, `First: ${t[0].text}`]);
  return o.slice(0, 4);
};

/** The busiest programs, every few seconds. Filled in on their own, so the rest of the page isn't redrawn for them. */
function programs() {
  const m = loc.programs, el = document.querySelector('.prs'); if (!el || !m) return;
  const mem = el.dataset.by === 'mem', rows = mem ? m.byMem : m.byCpu, size = (x) => x >= 1000 ? (x / 1024).toFixed(1) + ' GB' : int(x) + ' MB', part = (x) => (x < 9.95 ? x.toFixed(1) : int(x)) + '%';
  const top = Math.max(mem ? 1 : 5, ...rows.map((r) => mem ? r.mb : r.cpu));
  el.innerHTML = `<div class="prh"><span>${mem ? 'Most memory' : 'Busiest programs'}</span><span>${mem ? 'Memory' : 'CPU'}</span></div>` + (rows.map((r) => `<div class="pr" title="${esc(r.name)}: ${part(r.cpu)} CPU, ${size(r.mb)}"><span class="clip">${esc(r.name)}</span><i><b style="width:${Math.max(2, 100 * (mem ? r.mb : r.cpu) / top)}%"></b></i><span class="v">${mem ? size(r.mb) : part(r.cpu)}</span></div>`).join('') || '<span class="faint">Nothing is busy.</span>');
  for (const [i, x] of [[1, m.cpu], [2, m.mem]]) { const n = document.querySelector(`[data-pc="${i}"]`); if (n) n.textContent = x + '%'; }
}

// ------------------------------------------------------------ the core
const swarm = makeSwarm();
const view = {}; // where the Swarm sits in its panel, easing over when there's text under it
window.orpheusCore = { setState: (s) => voice(['listening', 'talking'].includes(s) ? s : 'idle'), setLevel: (v) => swarm.level(v), word: (w) => swarm.word(w) };
let look = { c1: [255, 138, 61], c2: [255, 92, 147], light: false };
function heroHtml() {
  if (classic()) {
    const b = brief(), m = toMerge().length, say = st.voice === 'listening' ? askBox() : answering() ? qaBox() : `<div class="greet">${greeting()}${loc.setup.name ? ', ' + esc(loc.setup.name) : ''}</div>${b.map(([x, y]) => `<p>${x ? `<b>${esc(x)}</b> ` : ''}${esc(y)}</p>`).join('') || '<p>Nothing to report yet. Panels fill in as their data arrives.</p>'}<div class="acts">${m ? act({ t: 'open', page: 'module:nightshift' }, 'Review merges', 'go') : act({ t: 'open', page: 'Today' }, 'See today', 'go')}</div>${pan('hero').s?.facts === '0' || !planUse().length ? '' : `<p class="fc">Claude used: ${planUse().map((x) => `<b>${x.v}%</b> ${x.wk ? 'this week' : 'these 5 hours'}`).join(', ')}</p>`}`;
    return `<div class="brief">${say}</div>${pill()}`;
  }
  return `<div class="word">${st.voice === 'listening' ? askBox() : (answering() ? qaBox() : '') + pill()}</div>${st.voice === 'listening' || answering() ? '' : facts()}`;
}
/** How much of your Claude plan is used, as Night Shift last saw it. */
function planUse() {
  const u = get('nightstate')?.usage, now = Date.now() / 1000; if (!u?.at) return [];
  return [['This week', u.seven_day, u.seven_day_resets_at, 1], ['5 hours', u.five_hour, u.five_hour_resets_at, 0]].filter((x) => typeof x[1] === 'number')
    .map(([n, v, t, wk]) => ({ n, wk, v: t && t <= now ? 0 : Math.round(v * 100), t: t > now ? (wk ? new Date(t * 1000).toLocaleDateString('en-GB', { weekday: 'short' }) + ' ' : '') + hm(t * 1000) : '', at: u.at }));
}
/** The same, along the foot of the Needs you card. */
function useHtml() {
  const use = pan('focus').s?.facts === '0' ? [] : planUse(); if (!use.length) return '';
  return `<button class="use" data-do="${esc('{"t":"open","page":"module:nightshift"}')}" aria-label="Claude used: ${use.map((x) => `${x.n.toLowerCase()} ${x.v}%${x.t ? ', resets ' + x.t : ''}`).join('; ')}" title="How much of your Claude plan's limits is used, as Night Shift last saw them at ${hm(use[0].at * 1000)}.${use.filter((x) => x.t).map((x) => ` ${x.n}: resets ${x.t}.`).join('')}"><span class="ul">Claude used</span>${use.map((x) => `<span class="fu"><span>${x.n}</span><i><b style="width:${Math.min(100, x.v)}%"></b></i><b class="v">${x.v}%</b>${x.t ? `<small>resets ${x.t}</small>` : ''}</span>`).join('')}</button>`;
}
/** The one small figure in the Swarm's corner: your to-dos. */
function facts() {
  if (pan('hero').s?.facts === '0') return '';
  const left = loc.todo.filter((x) => !x.done).length;
  return loc.todo.length ? `<button class="fact br" data-do="${esc('{"t":"open","page":"Today"}')}"><small>To do</small><b>${left ? `${left} left` : 'All done'}</b></button>` : '';
}
/** The one thing under the Swarm: what it's doing, or that you can talk to it. It does the same as clicking the Swarm. */
function pill() {
  const t = { idle: loc.setup.claude ? 'Click to talk' : '', thinking: 'Thinking', talking: 'Talking' }[st.voice];
  return t ? `<button class="st" data-ui="talk" ${st.voice === 'idle' ? '' : 'title="Click to stop"'}><i></i>${t}</button>` : '';
}
function coreHtml() {
  const n = needs().length, money = get('money'), cards = get('cards')?.cards, S = [];
  const sat = (id, v) => { const x = mod(id); if (x) S.push([id, x.name, v ?? x.state]); };
  sat('finigan', money?.kpis ? gbp(money.kpis.spend / 100) + ' this month' : null);
  sat('scholar', cards ? (cards.due ? cards.due + ' to review' : 'reviews done') : null);
  sat('momentum', get('habitsToday') ? (habitsLeft() ? habitsLeft() + ' left today' : 'habits done') : null);
  sat('dealer', get('deals') ? plural(get('deals').length, 'deal') : null);
  for (const x of loc.modules) { if (S.length >= 5) break; if (x.id !== 'nightshift' && !S.some((s) => s[0] === x.id)) S.push([x.id, x.name, x.state]); }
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
      for (const k of [0, -1, 1]) { // the track itself, and a shorter one either side of it
        const gap = 7 * k, dx = Math.abs(tx - ax), dy = Math.abs(ty - ay), sy = Math.sign(ty - ay) || 1, d = Math.min(dy, Math.max(0, dx - 20)), lead = Math.max(8, (dx - d) * .4) + gap * -sy * .41, y0 = ay + gap, P = [[ax, y0]];
        if (dx < 12) continue;
        const X = (n) => ax - side * n;
        if (d >= dy - .5) P.push([X(lead), y0], [X(lead + d), y0 + sy * d], [k ? X(lead + d + (dx - lead - d) * .45) : tx, y0 + sy * d]);
        else P.push([X(lead), y0], [X(lead + d / 2), y0 + sy * d / 2], [X(lead + d / 2), ty + gap - sy * d / 2], [X(lead + d), ty + gap], [k ? X(lead + d + 4) : tx, ty + gap]);
        const [ex, ey] = P[P.length - 1];
        o.push(`<path class="${k ? 'thin' : ''}" d="M${P.map((p) => p.map((n) => n.toFixed(1)).join(' ')).join('L')}"/><circle class="${k ? 'thin' : ''}" cx="${ex.toFixed(1)}" cy="${ey.toFixed(1)}" r="${k ? 2 : 3.2}"/>`);
      }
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
  requestAnimationFrame(frame);
  if (!st.showing || document.hidden || now - last < 38) return;
  const dt = last ? Math.min(.08, (now - last) / 1000) : .04; last = now; back += dt;
  if (back > (scene.quick(look.fx) ? .03 : .066) || !drew) { scene($('bg'), Math.min(back, .2), look, still.matches); back = 0; } // the helix drifts, so 15 times a second is plenty
  if (still.matches && drew > 3 && st.voice === 'idle') return; // hold still unless it's telling you something
  const id = st.page === 'today' ? 'core' : 'hero', cv = document.querySelector(`.w-${id} canvas`), b = cv?.getBoundingClientRect();
  if (!b || !b.width || b.bottom <= 0 || b.top >= innerHeight) return;
  // It fills the room it has: all of the panel, or what the words under it leave.
  const kind = id === 'core' ? 'core' : classic() ? 'one' : 'open', words = kind === 'one' ? null : cv.parentElement.querySelector('.asking .word');
  let to = { core: [.4, .265], one: [.47, .35], open: [.45, .355] }[kind];
  if (words) { const room = Math.max(.25, 1 - (words.offsetHeight + 14) / cv.clientHeight); to = [Math.min(to[0], room * .5), Math.min(kind === 'core' ? .3 : to[1], room * .38)]; }
  if (view.kind !== kind) { view.kind = kind; view.y = 0; Object.assign(cv.dataset, { core: { cx: .5, rw: .22, floor: 0 }, one: { cx: .235, rw: .17, floor: 1 }, open: { cx: .5, rw: .42, floor: 0 } }[kind]); }
  const k = still.matches || !view.y ? 1 : Math.min(1, dt * 6);
  view.y = (view.y || 0) + (to[0] - (view.y || 0)) * k; view.r = (view.r || 0) + (to[1] - (view.r || 0)) * k; cv.dataset.cy = view.y; cv.dataset.rh = view.r;
  hearSelf(); swarm.draw(cv, dt, st.voice, look, pointing(cv, b)); drew++;
}

// ------------------------------------------------------------ drawing panels
const cards = {};
const box = new ResizeObserver((es) => { for (const e of es) { charts(e.target); if (e.target.dataset.id === 'core') wires(); } });
const DOTS = '<button class="dots" data-menu aria-haspopup="menu" aria-label="Options" title="Options (or right-click)">⋯</button>';
function card(id, p, into) {
  const el = document.createElement('section');
  el.className = `card w-${typeOf(id)} ${p.cls || ''}`; el.setAttribute('aria-label', p.n); el.dataset.id = id;
  if (p.raw) el.innerHTML = `<canvas data-floor="0" data-cx=".5" ${id === 'hero' ? 'data-cy=".45" data-rh=".355" data-rw=".42"' : 'data-cy=".4" data-rh=".265" data-rw=".22"'} role="button" tabindex="0" aria-label="Talk to Orpheus"></canvas><div class="say"></div>` + DOTS;
  else el.innerHTML = `<div class="head"><span class="h"></span><span class="r"></span>${p.today ? '' : DOTS}</div><div class="body"></div>`;
  into.append(el); cards[id] = el; box.observe(el);
}
function render(id) {
  const q = pan(id), p = P[q.type] || T[id], el = cards[id]; if (!el || !p || el.__hold) return; // held: you're dragging something in it
  if (p.raw) return cores();
  let v; try { v = p.draw(q); } catch (e) { console.error(id, e); v = { b: none('This panel’s data didn’t look right.') }; }
  const h = v.h || (p.open ? `<button class="plain" data-do="${esc(JSON.stringify({ t: 'open', page: p.open }))}" title="Open"><h2>${esc(nameOf(id))}</h2></button>` : `<h2>${esc(nameOf(id))}</h2>`);
  const key = h + (v.r || '') + v.b;
  el.__c = v.c || {};
  if (el.__key !== key) {
    const f = document.activeElement, id2 = f && el.contains(f) ? f.id : '', keep = id2 && f.value, top = el.querySelector('.list')?.scrollTop;
    el.__key = key; el.querySelector('.h').innerHTML = h; el.querySelector('.r').innerHTML = v.r || ''; el.querySelector('.body').innerHTML = v.b;
    if (id2 && $(id2)) { $(id2).value = keep; $(id2).focus(); } // don't take away what you're typing
    const l = el.querySelector('.list'); if (l && top) l.scrollTop = top;
  }
  v.after?.(el);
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
const draw = () => { topBar(); if (loc.setup.panels) visible().forEach(render); };
let queued = 0;
const soon = () => { if (!queued) queued = requestAnimationFrame(() => { queued = 0; draw(); }); };

// ------------------------------------------------------------ layout: panels fill rows in order; a short row is stretched to fit
const pan = (id) => loc.setup.panels?.[id] || { id, type: id, s: {}, src: [] };
const typeOf = (id) => pan(id).type;
const nameOf = (id) => { const q = pan(id), p = P[q.type] || T[id]; return q.s.label || (p.name ? p.name(q) : p.n); };
const usable = (id) => { const p = P[typeOf(id)]; return (!p.mod || mod(p.mod)) && (!p.has || p.has()); };
const allIds = () => Object.keys(P).concat(Object.keys(loc.setup.panels || {}).filter((id) => !P[id] && P[typeOf(id)]));
const order = () => { const all = allIds(), o = (loc.setup.order || []).filter((id) => all.includes(id)); return o.concat(all.filter((id) => !o.includes(id))).filter(usable); };
const hidden = () => { const o = loc.setup.order || []; return new Set((loc.setup.hidden || []).concat(Object.keys(P).filter((id) => P[id].off && !o.includes(id)))); };
let shownKey = '';
function place() {
  if (!loc.setup.panels) return; // nothing to lay out until Orpheus says what there is
  loc.setup.spots ||= {};
  const g = $('dashboard'), off = hidden(), all = order(), every = allIds();
  for (const id of Object.keys(cards)) if (!T[id] && !every.includes(id)) { cards[id].remove(); delete cards[id]; }
  for (const id of every) { if (!cards[id]) card(id, P[typeOf(id)], g); cards[id].hidden = off.has(id) || !all.includes(id); }
  layout();
  // In the page they follow the screen, top left to bottom right, so Tab does too. Only what's out of place is moved, so what you're typing in keeps its focus.
  const on = all.filter((id) => !off.has(id)), seen = Object.keys(now1).length ? reading(now1) : on;
  let at = g.firstElementChild;
  for (const id of [...seen, ...every.filter((id) => !seen.includes(id))]) { const c = cards[id]; if (c === at) at = at.nextElementSibling; else g.insertBefore(c, at); }
  if (on.join() !== shownKey) { shownKey = on.join(); send({ t: 'shown', ids: on }); } // Orpheus only fetches what's on screen
  arrange(); arrive();
}
function topBar() {
  $('hi').hidden = st.page === 'dashboard' && classic() && !hidden().has('hero'); // the panel says it instead
  $('hi').textContent = greeting() + (loc.setup.name ? ', ' + loc.setup.name : '');
  $('date').textContent = new Date().toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' }); $('clock').textContent = hm(Date.now());
  const h = (st.arrange ? '<button class="go" data-ui="arrange">Done</button>' : '') + '<button data-ui="options" aria-haspopup="menu">Options <span aria-hidden="true">▾</span></button>';
  if ($('tools').__h !== h) { $('tools').__h = h; $('tools').innerHTML = h; }
}
const full = () => { const o = order(); return o.concat(allIds().filter((id) => !o.includes(id) && !(P[id]?.off))); };

// ------------------------------------------------------------ coming and going: a short rise when Orpheus opens, a quicker one between pages
let arrived = false;
function rise(el, first) {
  const v = [...el.children].filter((c) => !c.hidden); if (still.matches) return;
  v.forEach((c, i) => { if (c.offsetTop > scrollY + innerHeight) return; c.animate([{ opacity: 0, translate: first ? '0 14px' : '0 6px' }, { opacity: 1, translate: '0 0' }], { duration: first ? 360 : 180, delay: first ? 60 + Math.min(i, 9) * 35 : 0, easing: 'cubic-bezier(.05,.7,.1,1)', fill: 'backwards' }); });
}
function arrive() { if (arrived || st.page === 'today') return; arrived = true; document.body.classList.remove('wait'); rise($('dashboard'), true); }

// ------------------------------------------------------------ clicks and keys
document.addEventListener('click', (e) => {
  const b = e.target.closest('button, canvas, input[type=checkbox]'); if (!b) return;
  if (b.matches('canvas')) return talk();
  if (b.closest('#menu, dialog')) return; // they handle their own
  if (b.dataset.menu !== undefined) { const r = b.getBoundingClientRect(); return openMenu(r.left, r.bottom + 4, menuFor(b.closest('.card').dataset.id), b); }
  const d = b.dataset;
  if (d.undo) return send({ t: 'undo', id: d.undo });
  if (d.do) return send(JSON.parse(d.do));
  if (d.todo !== undefined) return send({ t: 'todo', op: 'tick', i: +d.todo, text: loc.todo[+d.todo]?.text });
  if (d.drop !== undefined) return send({ t: 'todo', op: 'remove', i: +d.drop, text: loc.todo[+d.drop]?.text });
  if (d.hide) return removePanel(d.hide);
  if (d.move) { const id = b.closest('.card').dataset.id; move(id, +d.move); return cards[id].querySelector(`[data-move="${d.move}"]`)?.focus(); }
  if (d.ui === 'later') { st.later.add(d.key); render('focus'); return cards.focus.querySelector('button')?.focus(); }
  if (d.ui === 'unlater') { st.later.clear(); return render('focus'); }
  if (d.ui === 'unmove') return unmove();
  if (d.call) return CALL[d.call]?.(b);
  if (d.ui === 'arrange') return arranging(!st.arrange);
  if (d.ui === 'reset') return resetPanels();
  if (d.ui === 'options') { const r = b.getBoundingClientRect(); return openMenu(r.left, r.bottom + 6, optionRows(), b); }
  voiceUi(d.ui);
});
document.addEventListener('keydown', (e) => {
  const el = e.target;
  if (e.key === 'Escape' && !$('menu') && !document.querySelector('dialog[open]')) quiet(true);
  if (e.key === 'Enter' && el.id === 'ask' && !e.shiftKey && !e.isComposing) { e.preventDefault(); ask(); }
  if (e.key === 'Enter' && el.id === 'newtodo' && el.value.trim()) { send({ t: 'todo', op: 'add', text: el.value.trim() }); el.value = ''; }
  if ((e.key === 'Enter' || e.key === ' ') && el.matches('canvas')) { e.preventDefault(); talk(); }
});
// ------------------------------------------------------------ messages from Orpheus, theme, start
function onMessage(m) {
  if (m.t === 'data') { const had = usableKey(); src[m.key] = m.value; if (had !== usableKey()) place(); soon(); }
  else if (m.t === 'local') {
    if (m.key === 'setup' && Array.isArray(m.data?.panels)) m.data.panels = Object.fromEntries(m.data.panels.map((q) => [q.id, q]));
    if (m.key === 'setup' && m.data?.orders) bySide(m.data);
    loc[m.key] = m.data ?? loc[m.key]; if (m.key === 'programs') return programs(); if (m.key === 'voice') voiceState(); if (m.key === 'changes') changed(loc.changes); if (['setup', 'modules', 'places'].includes(m.key)) place(); soon(); }
  else if (m.t === 'page') {
    const was = st.page; st.page = m.page === 'today' ? 'today' : 'dashboard'; if (st.arrange && st.page === 'today') st.arrange = false;
    $('dashboard').hidden = st.page === 'today'; $('today').hidden = st.page !== 'today'; quiet(); drew = 0; scrollTo(0, 0); arrange(); layout(); draw(); cores();
    if (st.page === 'today') document.body.classList.remove('wait');
    if (was !== st.page) rise($(st.page));
  }
  else if (m.t === 'showing') { const was = st.showing; st.showing = m.on; if (!m.on) { quiet(); letGo(false); } else { soon(); if (!was && arrived) rise($(st.page)); } }
  else if (m.t === 'found') found(m);
  else voiceMessage(m);
}
const usableKey = () => allIds().filter(usable).join();
host && host.addEventListener('message', (e) => onMessage(e.data));
function theme() {
  const s = getComputedStyle(document.documentElement), rgb = (n, d) => { const v = s.getPropertyValue(n).trim(); return /^#[0-9a-f]{6}$/i.test(v) ? [1, 3, 5].map((i) => parseInt(v.slice(i, i + 2), 16)) : d; };
  look = { c1: rgb('--hub-accent', look.c1), c2: rgb('--hub-accent-2', look.c2), light: document.documentElement.dataset.hubTheme === 'light', fx: s.getPropertyValue('--hub-bg-effect').trim() || 'helix2', power: Math.max(.35, Math.min(1.5, (parseFloat(s.getPropertyValue('--hub-bg-strength')) || .11) / .11)) };
  drew = 0;
}
const redraw = () => { theme(); Object.values(cards).forEach((c) => charts(c, true)); };
addEventListener('hubtheme', () => { redraw(); document.fonts.ready.then(redraw); });
document.fonts.addEventListener?.('loadingdone', redraw);
let rz = 0; addEventListener('resize', () => { cancelAnimationFrame(rz); rz = requestAnimationFrame(() => { layout(); arrange(); if (loc.setup.panels) visible().forEach((id) => charts(cards[id])); }); });
