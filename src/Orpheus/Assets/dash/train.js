// Voice training: a few lines to read, what was heard, and the fixes that come out of it. Orpheus picks the lines and does the comparing.
'use strict';
const tr = { on: false, d: null, words: null, res: null };
const trBody = (h) => { const b = tr.d.querySelector('.db'); b.innerHTML = h; b.scrollTop = 0; };
const trActs = (h) => { tr.d.querySelector('.acts').innerHTML = h; };
function training(m) {
  if (m.t === 'trainopen') return trainOpen(m.words);
  if (m.t === 'trainmic') { tr.on = false; return micOff('drop'); }
  if (!tr.d?.isConnected) return;
  if (m.t === 'trainheard') { const e = $('trh'); if (e) { e.textContent = m.text ? 'Heard: ' + m.text : ''; if (m.error) e.textContent = m.error; } return; }
  if (m.done) return trainDone(m);
  if (!$('trl')) {
    trBody('<div class="prog"><i></i></div><p class="faint" id="trn"></p><p id="trl" aria-live="polite"></p><div class="trm" aria-hidden="true"><i></i></div><p class="sub" id="trh"></p><p class="warn" id="trw" role="status"></p><p class="faint" id="trs"></p>');
    trActs('<button type="button" data-tr="back">Previous line</button><button type="button" data-tr="again">Start this line again</button><button type="button" data-tr="skip">Skip</button><button type="button" class="go" data-tr="next">Next</button><button type="button" data-tr="finish">Finish now</button>');
    tr.d.querySelector('[data-tr=next]').focus();
  }
  tr.d.querySelector('.prog i').style.width = m.at / m.of * 100 + '%';
  $('trn').textContent = `Line ${m.at + 1} of ${m.of}. It moves on by itself when you finish.`;
  $('trl').textContent = m.line; $('trh').textContent = ''; $('trw').textContent = m.note;
  tr.d.querySelector('[data-tr=back]').disabled = !m.at; trainMic();
}
function trainMic() { const e = $('trs'); if (e) e.textContent = mic.on && mic.stream ? 'Listening. The sound stays on this PC and isn’t saved.' : mic.on ? 'Getting the microphone ready…' : mic.note; }
function trainLevel(l) { const e = tr.on && tr.d?.querySelector('.trm i'); if (e) e.style.transform = `scaleX(${Math.min(1, l * 7)})`; }
function trainOpen(words) {
  quiet(); tr.words = words; tr.res = null;
  const d = tr.d = dialog('Train it to your voice', '', '', null, 'vox tra');
  d.onclick = (e) => { const b = e.target.closest('[data-tr]'); if (b) trainUi(b.dataset.tr); }; // a stray click outside doesn't end it
  d.addEventListener('close', () => { if (tr.d !== d) return; tr.on = false; micOff('drop'); send({ t: 'train', op: 'drop' }); });
  tr.intro = ''; trainIntro(); d.querySelector('[data-tr=start], [data-tr=get]')?.focus();
}
/** The first screen; drawn again as dictation downloads. */
function trainIntro() {
  if (!tr.d?.isConnected || tr.on || tr.res) return; const v = V();
  const typed = $('trwords')?.value; if (typed !== undefined) tr.typed = typed;
  const h = !v.included ? '<p>This copy of Orpheus was built without its own dictation, so there’s nothing to train.</p>'
    : !v.hear ? `<p>Training teaches Orpheus’s own dictation, which has to be downloaded first (${v.hearMb} MB, once). It runs on this PC.</p>${v.downloading === 'hear' ? `<div class="prog"><i style="width:${v.progress * 100}%"></i></div><p class="faint">${Math.round(v.progress * 100)}%</p>` : ''}${v.error ? `<p class="warn">${esc(v.error)}</p>` : ''}`
    : '<p>Read a few short lines aloud, in your normal voice and at your normal speed. It takes about three minutes, and you can stop early.</p><p class="sub">Orpheus compares each line with what it heard and learns which words it gets wrong. You choose what to keep at the end. The sound is never saved.</p>' + field('Names and words you use, separated by commas', '<textarea id="trwords" rows="3" maxlength="3000"></textarea>') + '<p class="faint">These are worked into the lines. People, places, your apps and work terms are the most useful.</p>';
  if (tr.intro === h) return; tr.intro = h; trBody(h);
  if ($('trwords')) $('trwords').value = tr.typed ?? tr.words.join(', ');
  trActs((!v.included ? '' : !v.hear ? (v.downloading ? '' : '<button type="button" class="go" data-tr="get">Download dictation</button>') : '<button type="button" class="go" data-tr="start">Start reading</button>') + '<button type="button" data-tr="close">Close</button>');
}
const trUse = [['always', 'Always fix it'], ['fits', 'Only when it fits'], ['never', 'Don’t keep it']];
const share = (x) => Math.round(x * 100) + '%';
function trainDone(m) {
  tr.on = false; tr.res = m;
  const better = m.had && share(m.mended) !== share(m.heard);
  trBody(!m.lines ? '<p>No lines were read, so there’s nothing to learn from yet.</p>' :
    `<div class="trr"><b class="v">${share(better ? m.mended : m.heard)}</b><span>of your words came out right${better ? `, with what it had already learnt. Without that: ${share(m.heard)}.` : `, over ${m.lines} ${m.lines === 1 ? 'line' : 'lines'}.`}</span></div>` +
    (m.found.length ? `<h3>${m.found.length === 1 ? 'One new fix' : m.found.length + ' new fixes'}</h3><div class="trf">${m.found.map((f, i) => `<div><span>${esc(f.heard)} <i aria-label="becomes">→</i> <b>${esc(f.write)}</b></span><select data-i="${i}" aria-label="${esc(f.heard)} becomes ${esc(f.write)}">${trUse.map(([v, n]) => `<option value="${v}" ${v === f.use ? 'selected' : ''}>${n}</option>`).join('')}</select></div>`).join('')}</div><p class="faint">“Only when it fits” is for ordinary words: they’re left as heard, and Claude is told what you may have said. If you misread a line, choose “Don’t keep it”.</p>` : '<p>Nothing new to fix.</p>'));
  trActs(m.lines ? '<button type="button" class="go" data-tr="save">Save</button><button type="button" data-tr="close">Discard</button>' : '<button type="button" data-tr="close">Close</button>');
  tr.d.querySelector('.acts button')?.focus();
}
function trainUi(k) {
  if (k === 'close') return tr.d.close();
  if (k === 'get') return send({ t: 'download', what: 'hear' });
  if (k === 'start') { tr.on = true; mic.note = ''; return send({ t: 'train', op: 'start', words: $('trwords').value }); }
  if (k === 'save') { const use = [...tr.d.querySelectorAll('select')].map((s) => s.value); send({ t: 'train', op: 'save', use: use.join() }); const n = use.filter((u) => u !== 'never').length; tr.d.close(); return toast(n ? `Saved ${n} ${n === 1 ? 'fix' : 'fixes'}. They’re in Settings, Voice training.` : 'Saved this session’s score.'); }
  send({ t: 'train', op: k });
}
