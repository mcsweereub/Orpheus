// Right-click menus, the widget gallery and the small dialogs they open. Menus are lists of rows:
// {h: heading}, {t: label, on: ticked?, f: click}, {chips: [[value, label]], cur, f} or null for a line.
'use strict';
let menuFrom = null;
function closeMenu(back) { const m = $('menu'); if (!m) return; m.remove(); if (menuFrom?.matches?.('.dots')) menuFrom.setAttribute('aria-expanded', 'false'); if (back) menuFrom?.focus?.(); menuFrom = null; }
let menuAt = [0, 0];
function openMenu(x, y, rows, from) {
  menuAt = [x, y];
  closeMenu(); menuFrom = from || document.activeElement; if (menuFrom?.matches?.('.dots')) menuFrom.setAttribute('aria-expanded', 'true'); // which keeps them showing
  const m = document.createElement('div'); m.id = 'menu'; m.setAttribute('role', 'menu'); m.tabIndex = -1;
  rows.forEach((r) => {
    let e;
    if (!r) { e = document.createElement('hr'); }
    else if (r.h) { e = document.createElement('div'); e.className = 'mh'; e.textContent = r.h; }
    else if (r.chips) {
      e = document.createElement('div'); e.className = 'mc'; e.setAttribute('role', 'group'); e.setAttribute('aria-label', r.n);
      const s = document.createElement('span'); s.textContent = r.n; e.append(s);
      for (const [v, label] of r.chips) { const b = document.createElement('button'); b.textContent = label; if (r.stay) { b.setAttribute('role', 'menuitem'); b.setAttribute('aria-label', 'Move ' + r.says[v]); } else { b.setAttribute('role', 'menuitemradio'); b.setAttribute('aria-checked', v === r.cur); } b.className = v === r.cur ? 'on' : ''; b.onclick = () => { if (!r.stay) closeMenu(true); r.f(v); if (r.stay) b.focus({ preventScroll: true }); }; e.append(b); }
    } else {
      e = document.createElement('button'); e.setAttribute('role', r.on === undefined ? 'menuitem' : 'menuitemcheckbox'); if (r.on !== undefined) e.setAttribute('aria-checked', !!r.on);
      e.className = 'mi' + (r.on ? ' on' : ''); e.disabled = !!r.off; const s = document.createElement('span'); s.textContent = r.t; e.append(s);
      if (r.hint) { const k = document.createElement('small'); k.textContent = r.hint; e.append(k); }
      e.onclick = () => { closeMenu(true); r.f(); };
    }
    m.append(e);
  });
  document.body.append(m);
  const w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = Math.max(8, Math.min(x, document.documentElement.clientWidth - w - 8)) + 'px'; m.style.top = Math.max(8, Math.min(y, innerHeight - h - 8)) + 'px';
  (m.querySelector('button:not(:disabled)') || m).focus({ preventScroll: true });
}
document.addEventListener('pointerdown', (e) => { if ($('menu') && !e.target.closest('#menu')) closeMenu(); }, true);
addEventListener('blur', () => closeMenu()); addEventListener('resize', () => closeMenu());
document.addEventListener('scroll', (e) => { if (e.target.id !== 'menu' && !$('menu')?.contains(document.activeElement)) closeMenu(); }, true);
document.addEventListener('wheel', (e) => { if (!e.target.closest?.('#menu')) closeMenu(); }, { passive: true });
document.addEventListener('keydown', (e) => {
  const m = $('menu'); if (!m) return;
  const all = [...m.querySelectorAll('button:not(:disabled)')], i = all.indexOf(document.activeElement), go = { ArrowDown: i + 1, ArrowRight: i + 1, ArrowUp: i - 1, ArrowLeft: i - 1, Home: 0, End: all.length - 1 }[e.key];
  if (go !== undefined) { e.preventDefault(); all[(go + all.length) % all.length]?.focus(); }
  else if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); e.stopPropagation(); closeMenu(true); }
}, true);
document.addEventListener('contextmenu', (e) => {
  e.preventDefault();
  if (e.target.closest('#menu, dialog')) return;
  const c = e.target.closest('.card'), key = !e.clientX && !e.clientY, r = key && (c || document.body).getBoundingClientRect(); // from the keyboard there's no pointer
  openMenu(key ? r.left + 20 : e.clientX, key ? r.top + 40 : e.clientY, menuFor(c?.dataset.id), e.target);
});

// ------------------------------------------------------------ what's in each menu
const flag = (q, key, t, dflt = '0') => { const on = (q.s[key] || dflt) === '1'; return { t, on, f: () => opt(q.id, key, on ? '0' : '1') }; };
const periodRow = (q, key) => ({ n: 'Period', chips: PERIODS.map((p) => [p, p]), cur: q.s[key], f: (v) => opt(q.id, key, v) });
const placeRow = (q) => [{ t: q.place ? `Change location (${q.place})…` : 'Set location…', f: () => send({ t: 'location', id: q.id }) }];
const OPTS = {
  focus: (q) => [{ t: 'Show Claude used', on: q.s.facts !== '0', f: () => opt(q.id, 'facts', q.s.facts === '0' ? '' : '0') }],
  weather: placeRow, air: placeRow, sun: placeRow,
  market: (q) => [{ h: 'Show' }, ...(loc.setup.markets || []).map((m) => ({ t: m.name, on: m.symbol === q.s.symbol, f: () => opt(q.id, 'symbol', m.symbol) })), ...((loc.setup.markets || []).some((m) => m.symbol === q.s.symbol) ? [] : [{ t: q.s.name || q.s.symbol, on: true, f() {} }]), { t: 'Find another…', f: () => findDialog(q) }, periodRow(q, 'mp')],
  fx: (q) => [{ t: 'Choose currencies…', f: () => pairsDialog(q) }, { t: 'Swap direction', f: () => opt(q.id, 'pairs', q.s.pairs.split(',').map((p) => p.slice(3) + p.slice(0, 3)).join()) }, flag(q, 'conv', 'Show a converter'), periodRow(q, 'fp')],
  numbers: (q) => [{ h: 'Show' }, ...q.s.items.split(',').map((s) => ({ t: symbolName(s), on: true, f: () => { const v = q.s.items.split(',').filter((x) => x !== s); if (v.length) opt(q.id, 'items', v.join()); } })), { t: 'Add a market or rate…', off: q.s.items.split(',').length >= 6, f: () => findDialog(q, (s) => opt(q.id, 'items', [...new Set([...q.s.items.split(','), s.symbol])].join())) }],
  time: (q) => [{ t: 'Choose the two places…', f: () => placesDialog(q) }],
  clock: (q) => [flag(q, 'secs', 'Show seconds'), flag(q, 'h12', '12-hour clock')],
  apps: (q) => [{ h: 'Show' }, ...[['favourites', 'Pinned apps'], ['recent', 'Recent apps'], ['most', 'Most used apps']].map(([v, t]) => ({ t, on: (q.s.source || 'favourites') === v, f: () => opt(q.id, 'source', v) }))],
  search: (q) => [{ h: 'Search with' }, ...(loc.setup.engines || []).map((e) => ({ t: e.name, on: (q.s.engine || 'google') === e.key, f: () => opt(q.id, 'engine', e.key) }))],
  countdown: (q) => [{ t: q.s.date ? 'Change the event…' : 'Set the event…', f: () => eventDialog(q) }],
  todo: (q) => [flag(q, 'hidedone', 'Hide finished items'), { t: 'Clear finished items', off: !loc.todo.some((x) => x.done), f: () => loc.todo.map((x, i) => [x, i]).filter(([x]) => x.done).reverse().forEach(([x, i]) => send({ t: 'todo', op: 'remove', i, text: x.text })) }],
  ports: (q) => [flag(q, 'system', 'Show Windows services')],
  pc: (q) => [{ h: 'Programs by' }, ...[['cpu', 'Processor'], ['mem', 'Memory']].map(([v, t]) => ({ t, on: (q.s.by || 'cpu') === v, f: () => opt(q.id, 'by', v) }))],
  net: () => [{ t: 'Run a speed test', off: loc.speed.running, f: () => send({ t: 'speed' }) }],
  lights: () => [...(loc.lights?.lights.length ? [{ t: 'All on', f: () => send({ t: 'light', light: '', op: 'power', value: 1 }) }, { t: 'All off', f: () => send({ t: 'light', light: '', op: 'power', value: 0 }) }, { t: 'Look for them again', f: () => send({ t: 'light', op: 'poll' }) }] : []), { t: loc.lights?.lights.length ? 'Set up again…' : 'Set up…', f: () => send({ t: 'light', op: 'setup' }) }, { t: 'Add a light by hand…', f: () => send({ t: 'light', op: 'add' }) }],
  modules: () => [{ t: 'Add a module…', f: () => send({ t: 'addmodule' }) }],
};
const swarmRows = () => [
  { t: st.voice === 'listening' ? 'Stop listening' : 'Ask Claude', off: !loc.setup.claude, f: talk }, { t: 'Read out what’s new', off: !canRead(), f: read },
  ...(st.qa || st.last ? [{ t: 'Show the last answer', off: !st.last || !!st.qa, f: showLast }, { t: 'Open it on the Claude page', f: openAsked }, { t: 'Start a new conversation', f: newTalk }] : []),
  null, { h: 'Voice' },
  { t: `Voice and dictation…`, hint: loc.voice.say ? loc.voice.voice : '', f: voiceDialog },
  { t: 'Train it to my voice…', off: !loc.voice.included, f: () => send({ t: 'train', op: 'open' }) },
  { t: 'Send when I stop talking', on: loc.voice.autoSend, f: () => setVoice('autoSend', !loc.voice.autoSend) },
  { t: 'Answer here, not on the Claude page', on: loc.voice.here, f: () => setVoice('here', !loc.voice.here) },
  { t: 'Read answers out', on: loc.voice.speak, off: !loc.voice.here, f: () => setVoice('speak', !loc.voice.speak) },
  null, { t: 'What Claude changed, and undo…', f: () => send({ t: 'changes' }) },
];
const factsRow = (q) => ({ t: 'Show Claude used', on: q.s.facts !== '0', f: () => opt(q.id, 'facts', q.s.facts === '0' ? '' : '0') });
const heroRows = () => { const [k, side] = heroKey().split(':'); return st.tier === 'xs' ? [] : [null, { h: st.tier === 'x' ? 'On this ultrawide' : 'On this screen' },
  { n: 'Swarm', chips: [['beside', 'Card beside'], ['under', 'Card under'], ['classic', 'One panel']], cur: k, f: (v) => setHero(v + ':' + (side === 'own' ? SIDE[v] : side)) },
  { n: 'Where', chips: [['left', 'Left'], ['centre', 'Centre'], ['right', 'Right']], cur: side, f: (v) => setHero(k + ':' + v) }]; };
const refreshRow = { t: 'Refresh everything', f: () => send({ t: 'refresh' }) }, settingsRow = { t: 'Settings…', f: () => send({ t: 'open', page: 'Settings' }) };
/** The end of every panel's own menu. The profile menu in Orpheus's top bar has the same things, and asks for them by name (DO). */
const pageRows = () => [{ t: 'Add a widget…', f: gallery }, { t: st.arrange ? 'Finish arranging' : 'Arrange panels', on: st.arrange, f: () => arranging(!st.arrange) }, { t: 'Layouts…', f: () => { const m = $('dashboard').getBoundingClientRect(); openMenu(menuAt[0] || m.left + 20, menuAt[1] || m.top + 20, layoutRows()); } }, null, refreshRow, settingsRow];
const DO = { add: () => gallery(), arrange: () => arranging(!st.arrange), layouts: () => openMenu(innerWidth - 20, 12, layoutRows()), refresh: () => send({ t: 'refresh' }) };
function menuFor(id) {
  if (st.page === 'today') return id === 'core' ? swarmRows() : [{ t: 'Refresh', f: () => send({ t: 'refresh' }) }, { t: 'Open the dashboard', f: () => send({ t: 'open', page: 'Dashboard' }) }];
  if (!id) return [...pageRows(), { t: 'Put everything back', f: resetPanels }];
  const q = pan(id), p = P[q.type], own = q.type === 'hero' ? [...swarmRows(), ...(classic() ? [factsRow(q)] : []), ...heroRows()] : OPTS[q.type]?.(q) || [], r = now1[id], t = st.tier, grid = t !== 'xs' && r, same = (o, v) => Object.keys(o).find((k) => o[k][t] === v);
  return [{ h: nameOf(id) }, ...own, ...(p.open ? [{ t: 'Open ' + ({ Apps: 'Apps', Notes: 'Notes', LocalAI: 'Local AI' }[p.open] || mod(p.open.slice(7))?.name || 'it'), f: () => send({ t: 'open', page: p.open }) }] : []), null,
    ...(grid ? [{ n: 'Width', chips: [['s', 'S'], ['m', 'M'], ['l', 'L'], ['f', 'Full']], cur: same(SIZES, r[2]), f: (v) => resize(id, SIZES[v][t], 0) },
      { n: 'Height', chips: [['s', 'Short'], ['n', 'Normal'], ['t', 'Tall']], cur: same(TALLS, r[3]), f: (v) => resize(id, 0, TALLS[v][t]) }] : []),
    { n: 'Move', stay: 1, chips: grid ? [['-1,0', '←'], ['0,-1', '↑'], ['0,1', '↓'], ['1,0', '→']] : [['0,-1', '↑'], ['0,1', '↓']], says: { '-1,0': 'left', '0,-1': 'up', '0,1': 'down', '1,0': 'right' }, f: (v) => nudge(id, ...v.split(',').map(Number)) },
    ...(grid ? [{ t: 'Move and resize by hand…', f: () => arranging(true, id) }] : []),
    ...(q.type === 'hero' ? [] : [{ t: 'Rename…', f: () => renameDialog(q) }]),
    { t: 'Remove from dashboard', f: () => removePanel(id) }, null, ...pageRows()];
}

// ------------------------------------------------------------ adding and removing
const ABOUT = [
  ['Everyday', { hero: 'The Swarm: click it and talk to Claude', focus: 'The one thing that needs you most', ahead: 'Rain, jobs, events and good times to call', clock: 'A big clock with the date', calendar: 'This month, with your countdowns marked', todo: 'A checklist', notes: 'A scratchpad that saves as you type', countdown: 'Days until something', apps: 'Your pinned, recent or most used apps', search: 'Search the web' }],
  ['Outside', { weather: 'Now, rain and the next seven days', sun: 'Sunrise, sunset and daylight left', air: 'Air quality and today’s pollen', time: 'Two places and when both are up' }],
  ['Money and markets', { market: 'Any share, index, fund or coin', fx: 'Up to three rates, with a converter', numbers: 'A strip of the numbers you follow', money: 'This month against a usual one, from Finigan', budgets: 'Each budget and its limit, from Finigan', fares: 'Fares below their usual price, from Dealer' }],
  ['This PC and home', { pc: 'Processor, memory, disk and the busiest programs', net: 'Speed tests over time', ports: 'Containers, and what programs are serving', security: 'What Guardian has found', modules: 'Start, stop and open your modules', lights: 'Calex and Smart Life bulbs' }],
  ['Claude and habits', { night: 'What Night Shift is doing', claude: 'What Night Shift spends', local: 'Tokens used by local models', prs: 'Open GitHub pull requests on your projects', habits: 'Streaks from Momentum' }],
];
const MANY = new Set(['weather', 'market', 'fx', 'time', 'clock', 'apps', 'search', 'calendar', 'sun', 'air', 'notes', 'countdown', 'numbers']);
const NEEDS = { finigan: 'Finigan', dealer: 'Dealer', guardian: 'Guardian', momentum: 'Momentum', nightshift: 'Night Shift' };
function addPanel(type) {
  const h = hidden(), o = full().filter((x) => x !== type); let id = type;
  if (h.has(type)) h.delete(type); // the built-in one first, with whatever options it had
  else if (MANY.has(type)) { do id = type + Math.random().toString(36).slice(2, 6); while (loc.setup.panels[id]); loc.setup.panels[id] = { ...pan(type), id, type, s: { ...pan(type).s, label: '', size: '', tall: '' }, text: '' }; }
  else return;
  for (const L of Object.values(loc.setup.spots)) delete L[id]; // it goes in the first space it fits
  save([...o, id], h);
  if (id !== type) send({ t: 'panel', id, type }); // after the layout, so Orpheus sends the new order back
  cards[id].scrollIntoView({ block: 'center', behavior: still.matches ? 'auto' : 'smooth' }); cards[id].classList.add('new'); setTimeout(() => cards[id]?.classList.remove('new'), 1600);
  return id;
}
/** Without GitHub set up it stays off the dashboard, until it's asked for: then it says what's missing. */
function showPulls() {
  const h = hidden(), o = full().filter((x) => x !== 'prs'); h.delete('prs');
  (pan('prs').s ||= {}).show = '1';
  save([...o, 'prs'], h); opt('prs', 'show', '1');
  cards.prs.scrollIntoView({ block: 'center' });
}
function removePanel(id) {
  const q = JSON.parse(JSON.stringify(pan(id))), was = snap(), o = full(), name = nameOf(id);
  if (P[id]) save(o, hidden().add(id));
  else { delete loc.setup.panels[id]; save(o.filter((x) => x !== id), hidden()); send({ t: 'unpanel', id }); }
  toast(`${name} removed.`, 'Undo', () => {
    if (!P[id]) loc.setup.panels[id] = q;
    restore(was);
    if (!P[id]) { send({ t: 'panel', id, type: q.type }); for (const [k, v] of Object.entries(q.s)) opt(id, k, v); if (q.text) send({ t: 'note', id, text: q.text }); }
  });
}
// ------------------------------------------------------------ layouts saved under a name
const layoutsHere = () => loc.layouts.filter((l) => l.side === side());
const layoutRows = () => [{ h: `Saved for ${st.tier === 'x' ? 'an ultrawide' : 'a laptop'} screen` }, ...(layoutsHere().length ? layoutsHere().map((l) => ({ t: l.name, on: l.on, f: () => useLayout(l) })) : [{ t: 'None yet', off: true, f() {} }]), null,
  { t: 'Save this layout…', f: saveLayout }, ...(layoutsHere().length ? [{ t: 'Rename or delete…', f: layoutsDialog }] : [])];
function useLayout(l) { past.length = 0; if (st.arrange) tray(); send({ t: 'saved', op: 'use', id: l.id }); toast(`Now showing “${l.name}”.`, 'Undo', () => send({ t: 'saved', op: 'undo' })); }
function saveLayout() {
  let sure = '';
  const d = dialog('Save this layout', field('Name', '<input name="n" maxlength="40" required placeholder="e.g. Work">') + '<p class="faint" id="lynote" role="status">Keeps which panels are shown, where they are and how big, and how the Swarm is shown, for ' + (st.tier === 'x' ? 'an ultrawide' : 'a laptop') + ' screen. The other size keeps its own.</p>', 'Save', () => {
    const n = val(d, 'n'), old = layoutsHere().find((l) => l.name.toLowerCase() === n.toLowerCase()); if (!n) return false;
    if (old && sure !== n) { sure = n; $('lynote').textContent = `You already have “${old.name}”. Save again to replace it.`; $('lynote').className = 'warn'; return false; }
    if (st.tier !== 'xs' && Object.keys(now1).length) loc.setup.spots[st.tier] = { ...loc.setup.spots[st.tier], ...now1 };
    tell(true); send({ t: 'saved', op: 'save', name: n }); toast(`Saved as “${n}”.`);
  });
}
function layoutsDialog() {
  const d = dialog(`Saved layouts for ${st.tier === 'x' ? 'an ultrawide' : 'a laptop'}`, '', '', null);
  const fill = () => { d.querySelector('.db').innerHTML = layoutsHere().map((l) => `<div class="ly"><input maxlength="40" value="${esc(l.name)}" data-id="${esc(l.id)}" aria-label="Name of ${esc(l.name)}"><button type="button" data-del="${esc(l.id)}" aria-label="Delete ${esc(l.name)}">Delete</button></div>`).join('') || '<p>No saved layouts left.</p>'; };
  fill();
  d.addEventListener('change', (e) => { const n = e.target.value.trim(), l = loc.layouts.find((x) => x.id === e.target.dataset.id); if (!l) return; if (!n || layoutsHere().some((x) => x !== l && x.name.toLowerCase() === n.toLowerCase())) { e.target.value = l.name; return n && toast(`You already have a layout called “${n}”.`); } send({ t: 'saved', op: 'rename', id: l.id, name: n }); });
  d.addEventListener('keydown', (e) => { if (e.key === 'Enter' && e.target.matches('input')) { e.preventDefault(); e.target.blur(); } });
  d.addEventListener('click', (e) => { const b = e.target.closest('[data-del]'); if (!b) return; if (!b.dataset.sure) { b.dataset.sure = 1; b.textContent = 'Really delete?'; return; } send({ t: 'saved', op: 'delete', id: b.dataset.del }); loc.layouts = loc.layouts.filter((l) => l.id !== b.dataset.del); fill(); d.querySelector('button, input')?.focus(); });
}
function resetPanels() { const was = snap(); past.push(was); for (const t of side() === 'x' ? ['x'] : ['m', 's']) { delete loc.setup.spots[t]; delete loc.setup.placed[t]; } delete loc.setup.hero[side()]; save([], new Set()); soon(); toast('The usual panels are back in their usual places. Any you added are still here.', 'Undo', () => restore(was)); }
function toast(text, label, f) {
  $('toast')?.remove(); const t = document.createElement('div'); t.id = 'toast'; t.setAttribute('role', 'status'); t.append(text);
  if (label) { const b = document.createElement('button'); b.textContent = label; b.onclick = (e) => { e.stopPropagation(); t.remove(); f(); }; t.append(b); }
  document.body.append(t); setTimeout(() => t.remove(), 9000);
}

// ------------------------------------------------------------ dialogs
function dialog(title, body, ok, done, cls = '') {
  document.querySelector('dialog')?.remove();
  const d = document.createElement('dialog'); d.className = cls; d.setAttribute('aria-label', title);
  d.innerHTML = `<form method="dialog"><h2>${esc(title)}</h2><div class="db">${body}</div><div class="acts">${ok ? `<button class="go" type="submit" value="ok">${esc(ok)}</button>` : ''}<button type="button" data-x>${ok ? 'Cancel' : 'Close'}</button></div></form>`;
  document.body.append(d);
  d.querySelector('[data-x]').onclick = () => d.close();
  d.querySelector('form').onsubmit = (e) => { e.stopPropagation(); if (done && done(d) === false) e.preventDefault(); };
  d.onclose = () => d.remove(); d.onclick = (e) => { if (e.target === d) d.close(); };
  d.showModal(); d.querySelector('input, select')?.select?.();
  return d;
}
const field = (label, html) => `<label class="fd"><span>${label}</span>${html}</label>`;
const picks = (list, cur, name) => `<select name="${name}">${list.map(([v, n]) => `<option value="${esc(v)}" ${v === cur ? 'selected' : ''}>${esc(n)}</option>`).join('')}</select>`;
const val = (d, n) => d.querySelector(`[name=${n}]`).value.trim();
const renameDialog = (q) => dialog('Rename this panel', field('Name', `<input name="n" maxlength="40" value="${esc(nameOf(q.id))}">`) + '<p class="faint">Leave it empty to go back to the usual name.</p>', 'Rename', (d) => { const n = val(d, 'n'), p = P[q.type]; opt(q.id, 'label', n === (p.name ? p.name({ ...q, s: { ...q.s, label: '' } }) : p.n) ? '' : n); });
const eventDialog = (q) => dialog('Count down to', field('Event', `<input name="n" maxlength="80" placeholder="e.g. Flight home" value="${esc(q.s.title || '')}">`) + field('Date', `<input name="d" type="date" required value="${esc(q.s.date || '')}">`), 'Save', (d) => { if (!val(d, 'd')) return false; opt(q.id, 'title', val(d, 'n')); opt(q.id, 'date', val(d, 'd')); });
const placesDialog = (q) => { const c = (loc.setup.cities || []).map((x) => [x.id, x.city]), [a, b] = q.places || []; dialog('Two places', field('First', picks(c, a?.id, 'a')) + field('Second', picks(c, b?.id, 'b')), 'Save', (d) => { opt(q.id, 'a', val(d, 'a')); opt(q.id, 'b', val(d, 'b')); }); };
const pairsDialog = (q) => {
  const c = Object.entries(CUR).map(([k, n]) => [k, `${k}, ${n}`]), ps = q.s.pairs.split(','), row = (i) => `<div class="fd2">${picks(i ? [['', 'None'], ...c] : c, ps[i]?.slice(0, 3) || '', 'a' + i)}<span>to</span>${picks(c, ps[i]?.slice(3) || 'EUR', 'b' + i)}</div>`;
  dialog('Exchange rates', [0, 1, 2].map(row).join(''), 'Save', (d) => { const v = [0, 1, 2].map((i) => val(d, 'a' + i) + val(d, 'b' + i)).filter((x) => x.length === 6 && x.slice(0, 3) !== x.slice(3)); if (!v.length) return false; opt(q.id, 'pairs', [...new Set(v)].join()); });
};
let finding = null;
function findDialog(q, pick) {
  const d = dialog('Find a market', '<input name="q" type="search" placeholder="A company, fund, index, coin or currency" aria-label="Search markets" maxlength="60" autocomplete="off"><div class="fr" role="listbox" aria-label="Results"><span class="faint">Searches Yahoo Finance as you type.</span></div>', '', null, 'find');
  const box = d.querySelector('input'); let due = 0;
  finding = { d, pick: pick || ((s) => { opt(q.id, 'name', s.name); opt(q.id, 'symbol', s.symbol); }) };
  box.oninput = () => { clearTimeout(due); due = setTimeout(() => box.value.trim().length > 1 && send({ t: 'find', q: box.value.trim() }), 350); };
  d.querySelector('form').onsubmit = (e) => { e.preventDefault(); e.stopPropagation(); (d.querySelector('.fr button') || box).focus(); };
}
function found(m) {
  const d = finding?.d; if (!d?.isConnected || d.querySelector('input').value.trim() !== m.q) return;
  const r = d.querySelector('.fr'); r.innerHTML = !m.list ? '<span class="faint">Couldn’t reach Yahoo Finance just now.</span>' : m.list.length ? '' : '<span class="faint">Nothing found.</span>';
  for (const s of m.list || []) { const b = document.createElement('button'); b.type = 'button'; b.innerHTML = `<b>${esc(s.name)}</b><small>${esc([s.symbol, s.kind, s.where].filter(Boolean).join(', '))}</small>`; b.onclick = () => { d.close(); finding.pick(s); }; r.append(b); }
}
function gallery() {
  const off = hidden(), card1 = (type, about) => {
    const p = P[type], miss = p.mod && !mod(p.mod), on = !off.has(type) && !miss && (type !== 'prs' || usable(type)), more = on && MANY.has(type);
    return `<button type="button" data-add="${type}" ${on && !more ? 'disabled' : ''}><b>${p.n}</b><small>${esc(about)}</small><em>${miss ? `Needs ${NEEDS[p.mod] || p.mod}` : more ? 'Add another' : on ? 'On your dashboard' : 'Add'}</em></button>`;
  };
  const spare = Object.keys(loc.setup.panels).filter((id) => !P[id] && P[typeOf(id)] && off.has(id));
  const d = dialog('Add a widget', (spare.length ? `<h3>Added before</h3><div class="gg">${spare.map((id) => `<button type="button" data-back="${id}"><b>${esc(nameOf(id))}</b><small>${P[typeOf(id)].n}, with the options it had</small><em>Add</em></button>`).join('')}</div>` : '') + ABOUT.map(([g, v]) => `<h3>${g}</h3><div class="gg">${Object.entries(v).map(([t, a]) => card1(t, a)).join('')}</div>`).join('') + '<p class="faint">Right-click any panel on the dashboard to change what it shows.</p>', '', null, 'gal');
  d.querySelectorAll('[data-back]').forEach((b) => { b.onclick = () => { d.close(); const h = hidden(); h.delete(b.dataset.back); save(full(), h); cards[b.dataset.back]?.scrollIntoView({ block: 'center' }); }; });
  d.querySelectorAll('[data-add]').forEach((b) => { b.onclick = () => { const p = P[b.dataset.add]; d.close(); if (p.mod && !mod(p.mod)) return send({ t: 'addmodule' }); if (b.dataset.add === 'prs' && !usable('prs')) return showPulls(); const id = addPanel(b.dataset.add); if (id && typeOf(id) === 'countdown' && !pan(id).s.date) eventDialog(pan(id)); }; });
}
