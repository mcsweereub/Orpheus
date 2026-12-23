// Talking to the Swarm. The microphone and speakers are here; Orpheus runs the speech models (on this PC) and Claude.
// Sound goes to Orpheus as 16 kHz pieces and comes back as words; answers go as sentences and come back as sound.
'use strict';
const V = () => loc.voice;
const windowsVoice = () => 'speechSynthesis' in window && speechSynthesis.getVoices().some((v) => v.localService && /^en/i.test(v.lang));
const canRead = () => !!V().say || windowsVoice();
const setVoice = (key, value) => send({ t: 'voice', key, value: value === true ? '1' : value === false ? '0' : String(value) });
const bytes = (b64) => { const s = atob(b64), u = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) u[i] = s.charCodeAt(i); return u; };
const base64 = (u) => { let s = ''; for (let i = 0; i < u.length; i += 8192) s += String.fromCharCode(...u.subarray(i, i + 8192)); return btoa(s); };

// ------------------------------------------------------------ speaking
const spk = { ctx: null, an: null, buf: null, at: 0, n: 0, cut: 0, open: new Set(), live: new Set(), more: false };
function speaker() {
  if (!spk.ctx) { spk.ctx = new AudioContext(); spk.an = spk.ctx.createAnalyser(); spk.an.fftSize = 1024; spk.buf = new Float32Array(1024); spk.an.connect(spk.ctx.destination); }
  if (spk.ctx.state === 'suspended') spk.ctx.resume();
  return spk.ctx;
}
/** Sentences out of growing text: what's complete, and how much of the text that covers. */
function sentences(text, done) {
  const o = []; let at = 0; const re = /[.!?…]+["'’”)\]]*(?=\s)|\n+/g; let m;
  while ((m = re.exec(text))) { const end = m.index + m[0].length, s = text.slice(at, end); if (s.trim().length < 12 || /\b(e\.g|i\.e|Mr|Mrs|Dr|vs|approx)\.$/.test(s)) continue; o.push(s.trim()); at = end; }
  if (done && text.slice(at).trim()) { o.push(text.slice(at).trim()); at = text.length; }
  return [o, at];
}
function say(text) {
  if (!/[\p{L}\p{N}]/u.test(text)) return;
  const n = ++spk.n; spk.open.add(n);
  if (V().say) { speaker(); return send({ t: 'say', n, text }); }
  const u = new SpeechSynthesisUtterance(text), v = speechSynthesis.getVoices().filter((x) => x.localService);
  u.voice = v.find((x) => x.lang === 'en-GB') || v.find((x) => /^en/i.test(x.lang)) || null;
  u.onstart = () => voice('talking'); u.onboundary = (e) => { if (e.name === 'word') swarm.word(text.substr(e.charIndex, e.charLength || 6)); };
  u.onend = () => { spk.open.delete(n); saidAll(); }; u.onerror = () => { unheard(); u.onend(); };
  speechSynthesis.speak(u);
}
function heardBack(m) { // a piece of speech from Orpheus
  if (m.n <= spk.cut) return;
  if (m.done) { spk.open.delete(m.n); if (m.error) { unheard(); toast(m.error); } return saidAll(); }
  const i16 = new Int16Array(bytes(m.pcm).buffer), c = speaker(), b = c.createBuffer(1, i16.length, m.rate), f = b.getChannelData(0);
  for (let i = 0; i < i16.length; i++) f[i] = i16[i] / 32768;
  const s = c.createBufferSource(); s.buffer = b; s.connect(spk.an);
  spk.at = Math.max(spk.at, c.currentTime + .05); s.start(spk.at); spk.at += b.duration;
  spk.live.add(s); s.onended = () => { spk.live.delete(s); saidAll(); };
  voice('talking');
}
function saidAll() { if (st.voice === 'talking' && !spk.open.size && !spk.live.size && !spk.more) voice('idle'); }
function hush() {
  spk.cut = spk.n; spk.open.clear(); spk.more = false; spk.at = 0;
  for (const s of spk.live) { s.onended = null; try { s.stop(); } catch { } } spk.live.clear();
  if ('speechSynthesis' in window) speechSynthesis.cancel();
  send({ t: 'hush' });
  if (st.voice === 'talking') voice('idle');
}
/** Every frame while it talks: the Swarm moves with the sound that's playing now. */
function hearSelf() {
  if (st.voice !== 'talking' || !spk.live.size) { if (st.voice !== 'listening') swarm.level(0); return; }
  spk.an.getFloatTimeDomainData(spk.buf); let s = 0; for (const x of spk.buf) s += x * x;
  swarm.level(Math.min(1, Math.sqrt(s / spk.buf.length) * 3.8));
}
function read() { hush(); const text = brief().map((b) => b.filter(Boolean).join(' ')).join(' ') || 'Nothing to report yet.'; voice('talking'); for (const s of sentences(greeting() + '. ' + text, true)[0]) say(s); }

// ------------------------------------------------------------ listening
const mic = { on: false, stream: null, ctx: null, base: '', text: '', edited: false, held: false, sending: 0, note: '', bad: false, out: [] };
async function micOn() { // Orpheus is ready for sound
  if ((st.voice !== 'listening' && !tr.on) || mic.on) return;
  mic.on = true;
  try {
    const s = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
    if (!mic.on) return s.getTracks().forEach((t) => t.stop()); // changed your mind meanwhile
    mic.stream = s; const c = mic.ctx = new AudioContext({ sampleRate: 16000 });
    await c.audioWorklet.addModule('mic.js'); if (mic.ctx !== c) return;
    const w = new AudioWorkletNode(c, 'mic'); c.createMediaStreamSource(s).connect(w);
    w.port.onmessage = (e) => { if (!mic.on) return; swarm.level(Math.min(1, e.data.level * 7)); trainLevel(e.data.level); send({ t: 'mic', pcm: base64(new Uint8Array(e.data.pcm)) }); };
    mic.note = 'Listening…'; mic.bad = false;
  } catch (e) {
    micOff('drop'); mic.bad = true;
    mic.note = e.name === 'NotFoundError' ? 'No microphone found. You can type instead.' : e.name === 'NotAllowedError' ? 'Windows isn’t letting Orpheus use the microphone. Turn on “Let desktop apps access your microphone” in Windows Settings, Privacy & security, Microphone.' : 'The microphone didn’t start. You can type instead.';
  }
  askInfo(); trainMic();
}
function micOff(how) {
  if (!mic.on) return; mic.on = false; swarm.level(0);
  mic.stream?.getTracks().forEach((t) => t.stop()); mic.ctx?.close(); mic.stream = mic.ctx = null;
  send({ t: 'micend', how });
}
function talk() {
  if (st.voice === 'talking' || st.voice === 'thinking') return quiet(true);
  if (st.voice === 'listening') return $('ask')?.value.trim() && !mic.held ? ask() : quiet(true); // once you're typing, only Enter sends
  if (!loc.setup.claude) return;
  hush(); putAway(); Object.assign(mic, { base: '', text: '', edited: false, held: false, sending: 0, note: '', bad: false }); st.draft = '';
  voice('listening'); $('ask')?.focus();
  if (V().hear) send({ t: 'listen' }); else send({ t: 'dictate' }); // Windows' own voice typing until the better one is downloaded
  askInfo();
}
const askBox = () => `<form class="ask"><textarea id="ask" rows="1" aria-label="Ask Claude. Enter sends, Escape cancels." maxlength="4000">${esc(st.draft || '')}</textarea><div id="askinfo" class="faint"></div></form>`;
/** The box's own hint says how it's going; a line under it only when there's something to know or do. */
function askInfo() {
  const e = $('askinfo'), box = $('ask'); if (!e) return; const v = V();
  box.placeholder = mic.held ? 'Type your question' : v.hear && !mic.bad ? mic.note || 'Getting the microphone ready…' : 'Type your question';
  const h = mic.held ? 'Enter to send, Esc to cancel' : v.hear ? (mic.bad ? esc(mic.note) : !v.autoSend && box.value.trim() ? 'Enter to send, or say “never mind”' : '') : !v.included ? 'Using Windows voice typing. Enter to send.' : v.downloading === 'hear' ? `Downloading dictation: ${Math.round(v.progress * 100)}%` : `${v.error ? esc(v.error) + ' ' : ''}Better dictation runs on this PC, after a ${v.hearMb} MB download. <button type="button" class="plain act1" data-ui="get-hear">Download it</button>`;
  if (e.__h !== h) { e.__h = h; e.innerHTML = h; }
}
/** You're typing now: stop listening, keep what was heard, and wait for Enter however long you take. */
function hold() {
  if (mic.held || mic.sending || st.voice !== 'listening') return;
  mic.held = true; micOff('finish'); askInfo();
}
document.addEventListener('pointerdown', (e) => { if (e.target.id === 'ask') hold(); });
/** "Never mind", by itself or after a change of heart ("What's the… no, forget it."). Not "cancel my 3 o'clock". */
const NEVER = /(?:^|[.,!?;:…–—-]\s*|\b(?:actually|no|oh|okay|ok|wait|um|uh)\s+)(?:never ?mind(?: (?:that|it|then))?|cancel(?: (?:that|it|this))?|forget (?:it|that|about (?:it|that))|scrap (?:that|it)|stop(?: listening)?|don['’]?t worry(?: about (?:it|that))?|leave it)(?:,? (?:please|thanks|thank you|claude|orpheus))?[.!…\s]*$/i;
const calledOff = (t) => !mic.held && !!mic.text && NEVER.test(t.trim());
function heard(m) {
  if (m.error) { mic.note = m.error; mic.bad = true; askInfo(); }
  if (mic.sending) { if (m.done) { if (m.text && !mic.edited) st.draft = (mic.base + m.text).trim(); submit(st.draft); } return; }
  const box = $('ask'); if (!box || st.voice !== 'listening') return;
  if (m.text && m.text !== mic.text && !mic.edited) {
    const at = mic.held ? [box.selectionStart, box.selectionEnd, box.selectionStart === box.value.length] : null; // your cursor stays where you put it
    mic.text = m.text; box.value = st.draft = mic.base + m.text; box.scrollTop = box.scrollHeight; if (at && !at[2]) box.setSelectionRange(at[0], at[1]); askInfo();
  }
  if (mic.held) return;
  if (m.quiet > .9 && calledOff(st.draft)) return quiet(true);
  if (V().autoSend && mic.text && m.quiet > 2.2) ask();
}
document.addEventListener('input', (e) => { if (e.target.id !== 'ask') return; st.draft = e.target.value; if (!V().hear) return; hold(); mic.edited = true; });

// ------------------------------------------------------------ asking, and the answer
function ask() {
  const v = $('ask')?.value.trim() || ''; if (mic.sending) return;
  if (!mic.on) return v ? submit(v) : $('ask')?.focus();
  st.draft = v; mic.sending = setTimeout(() => submit(st.draft), 3000); // Orpheus writes the last words first
  micOff('finish'); mic.note = 'Sending…'; askInfo();
}
function submit(text) {
  clearTimeout(mic.sending); mic.sending = 0; if (st.voice !== 'listening') return;
  if (!text) { mic.note = 'I didn’t catch that. Type it, or click me twice to try again.'; mic.bad = true; mic.held = false; return askInfo(); }
  if (calledOff(text)) return quiet(true);
  if (!V().here) { st.voice = 'idle'; cores(); return send({ t: 'ask', text }); }
  spk.more = !!V().speak && canRead(); st.qa = { q: text, a: '', said: 0, done: false, loud: spk.more }; st.voice = 'thinking'; cores();
  send({ t: 'ask', text, spoken: !!mic.text, context: brief(true).map((b) => b.filter(Boolean).join(' ')).join(' ') });
}
function answered(m) {
  const q = st.qa; if (!q || q.done) return;
  if (m.text !== undefined) q.a = m.text;
  if (m.done) { q.done = true; q.err = m.error; }
  if (spk.more) { const [s, at] = sentences(q.a.slice(q.said), q.done); q.said += at; s.forEach(say); }
  if (q.done) { spk.more = false; if (!spk.open.size && !spk.live.size && st.voice !== 'listening') voice('idle'); }
  cores(); rested();
}
const plain = (t) => esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/\n+/g, '<br>');
const openAsked = () => { const q = (st.qa || st.last)?.q || ''; quiet(true); send({ t: 'askopen', text: q }); };
const newTalk = () => { quiet(true); st.last = null; send({ t: 'askforget' }); toast('Claude will start afresh.'); };
/** What Claude changed for this question, each with its own way back. */
const didRows = () => (loc.changes || []).filter((c) => c.here).map((c) => `<div class="did${c.undone ? ' off' : ''}"><span>${esc(c.what)}</span>${c.can ? `<button type="button" data-undo="${c.id}" aria-label="${c.undone ? 'Put back' : 'Undo'}: ${esc(c.what)}">${c.undone ? 'Put back' : 'Undo'}</button>` : `<small title="${esc(c.why)}">Can’t be undone</small>`}</div>`).join('');
/** Changes from elsewhere (the Claude page, another program) get a passing message with Undo. */
let known = null;
function changed(list) {
  const fresh = known ? list.filter((c) => !known.has(c.id)) : []; known = new Set(list.map((c) => c.id));
  const c = fresh.filter((x) => (!x.here || !st.qa) && !x.undone).pop(); if (c) toast(`Claude: ${c.what}.`, c.can ? 'Undo' : '', () => send({ t: 'undo', id: c.id }));
  if (st.qa) cores();
}
const answering = () => st.qa && (st.qa.a || st.qa.err || didRows());
function qaBox() {
  const q = st.qa;
  return `<div class="ans" tabindex="0" aria-live="polite">${plain(q.a)}${q.err ? `<span class="warn">${esc(q.err)}</span>` : ''}${didRows()}</div>`;
}
/** An answer you've heard goes by itself soon after, unless you're pointing at it. One that was only written, or didn't work, stays until you're done with it. */
let resting = 0;
function rested() {
  clearTimeout(resting); const q = st.qa;
  if (q?.done && q.loud && !q.err && st.voice === 'idle') resting = setTimeout(() => { if (st.qa !== q || st.voice !== 'idle') return; if (document.querySelector('.ans:hover, .ans:focus-within')) rested(); else putAway(); }, 2500);
}
const unheard = () => { if (st.qa) st.qa.loud = false; };
/** Back to "Click to talk". The answer can be brought back from the menu, and what Claude changed can still be undone. */
function putAway() {
  clearTimeout(resting); const q = st.qa; if (!q) return;
  if (q.a || q.err) st.last = q; st.qa = null; cores();
  const c = (loc.changes || []).filter((x) => x.here && !x.undone); if (!c.length || q.told) return; q.told = true;
  if (c.length === 1) toast(`Claude: ${c[0].what}.`, c[0].can ? 'Undo' : '', () => send({ t: 'undo', id: c[0].id })); else toast(`Claude made ${c.length} changes.`, 'See them', () => send({ t: 'changes' }));
}
function showLast() { if (!st.last) return; quiet(true); st.qa = { ...st.last, done: true, loud: false }; cores(); }
/** Stop whatever it's doing: listening, thinking or talking. When it was you who stopped it, the answer goes too. */
function quiet(you) {
  clearTimeout(mic.sending); mic.sending = 0; micOff('drop');
  if (st.qa && !st.qa.done) { st.qa.done = true; send({ t: 'askstop' }); if (!st.qa.a) st.qa = null; }
  hush(); if (st.voice !== 'idle') { st.voice = 'idle'; cores(); }
  if (you) putAway(); else rested();
}
function voiceUi(k) {
  if (k === 'talk') return talk();
  if (k === 'get-hear') return send({ t: 'download', what: 'hear' });
}
document.addEventListener('submit', (e) => { if (e.target.matches('.ask')) { e.preventDefault(); ask(); } });

function voiceMessage(m) {
  if (m.t === 'told') toast(m.text); else if (m.t === 'pcm') heardBack(m); else if (m.t === 'heard') heard(m); else if (m.t === 'answer') answered(m); else if (m.t === 'listening') micOn(); else if (m.t.startsWith('train')) training(m);
  else if (m.t === 'sample' && V().say) { hush(); say(`Hello, I’m ${V().voice}. This is how I sound.`); }
}

// ------------------------------------------------------------ voice options
let vd = null;
const about = { say: ['Speaking', 'Reads answers and summaries out in a natural voice.', 'Phonon by Gradium'], hear: ['Dictation', 'Writes what you say, as you say it.', 'Parakeet by NVIDIA'] };
function voiceBody() {
  const v = V(), part = (k) => { const [n, a, by] = about[k], busy = v.downloading === k; return `<div class="vp"><div><b>${n}</b><small>${a} ${by}. ${v[k] ? '' : `${v[k + 'Mb']} MB to download from Hugging Face.`}</small>${busy ? `<div class="prog"><i style="width:${v.progress * 100}%"></i></div>` : ''}</div>${v[k] ? '<span class="up">Ready</span>' : busy ? '<button type="button" data-v="stop">Stop</button>' : `<button type="button" class="go" data-v="${k}" ${v.downloading ? 'disabled' : ''}>Download</button>`}</div>`; };
  if (!v.included) return '<p class="sub">This copy of Orpheus was built without its own voice, so it uses the Windows voice and Windows voice typing. scripts/build-voice.ps1 adds it.</p>';
  return `${part('say')}${part('hear')}${v.error ? `<p class="warn">${esc(v.error)}</p>` : ''}<p class="faint">Both run on this PC. Your voice is never saved or sent anywhere; the words you ask go to Claude.</p>${v.hear ? `<div class="vp"><div><b>Voice training</b><small>Read a few lines aloud so it learns the words it mishears from you.${v.fixes ? ` ${v.fixes} learnt so far.` : ''}</small></div><button type="button" data-v="train">Start</button></div>` : ''}` +
    (v.say ? `<h3>Voice</h3><div class="vs">${v.voices.map((x) => `<button type="button" data-v="voice" data-n="${esc(x.name)}" class="${x.name === v.voice ? 'on' : ''}" aria-pressed="${x.name === v.voice}"><b>${esc(x.name)}</b><small>${esc(x.about)}</small></button>`).join('')}</div><div class="mc"><span>Speed</span>${[[.85, 'Slower'], [1, 'Normal'], [1.15, 'Faster'], [1.3, 'Fastest']].map(([s, n]) => `<button type="button" data-v="speed" data-n="${s}" class="${Math.abs(v.speed - s) < .01 ? 'on' : ''}">${n}</button>`).join('')}</div>` : '');
}
function voiceState() {
  trainIntro();
  if (vd?.isConnected) { const b = vd.querySelector('.db'), h = voiceBody(); if (b.__h !== h) { b.__h = h; const y = b.scrollTop; b.innerHTML = h; b.scrollTop = y; } }
  askInfo();
  if (V().say && !spk.warm && st.voice === 'listening') { spk.warm = 1; send({ t: 'warm' }); }
}
function voiceDialog() {
  vd = dialog('Voice and dictation', voiceBody(), '', null, 'vox');
  vd.addEventListener('click', (e) => { const b = e.target.closest('[data-v]'); if (!b) return; const k = b.dataset.v; if (k === 'stop') send({ t: 'nodownload' }); else if (k === 'train') send({ t: 'train', op: 'open' }); else if (k === 'voice' || k === 'speed') { speaker(); setVoice(k, b.dataset.n); } else send({ t: 'download', what: k }); });
  vd.addEventListener('close', hush);
}
