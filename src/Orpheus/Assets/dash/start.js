// Loaded last: puts the page together and tells Orpheus it's ready for data.
'use strict';
if ('speechSynthesis' in window) speechSynthesis.onvoiceschanged = cores;
for (const id of Object.keys(T)) card(id, T[id], $('today'));
theme(); place(); draw();
setInterval(() => { if (st.showing) draw(); }, 20000);
setInterval(() => { if (st.showing) clocks(); }, 1000);
requestAnimationFrame(frame);
send({ t: 'ready' });
