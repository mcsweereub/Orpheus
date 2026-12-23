// The Swarm: Orpheus's core, a live cloud of particles. No per-point sorting or colour strings, so it stays cheap.
// makeSwarm() returns { draw(canvas, dt, voice, look), word(text), level(v) }. voice is 'idle', 'listening', 'thinking' or 'talking'.
// While talking, word() makes it move with each syllable of a word as it's spoken; level(0..1) drives it from real audio.
'use strict';
const TAU = 6.28319;
const fibs = (n) => { // n points spread evenly over a sphere
  const a = new Float32Array(n * 3);
  for (let i = 0; i < n; i++) {
    const y = 1 - (i + .5) * 2 / n, r = Math.sqrt(1 - y * y), t = i * 2.399963;
    a[i * 3] = Math.cos(t) * r; a[i * 3 + 1] = y; a[i * 3 + 2] = Math.sin(t) * r;
  }
  return a;
};
const seeded = (s) => () => (s = (s * 16807) % 2147483647) / 2147483647;
const NSW = 3400, NIN = 620, NSH = 460; // skin, inside, outer shell
const SW = fibs(NSW), SH = fibs(NSH), IN = new Float32Array(NIN * 3);
{
  const r = seeded(77);
  for (let i = 0; i < NIN; i++) {
    const q = Math.cbrt(r()) * .55, t = r() * TAU, p = Math.acos(2 * r() - 1);
    IN[i * 3] = q * Math.sin(p) * Math.cos(t); IN[i * 3 + 1] = q * Math.cos(p); IN[i * 3 + 2] = q * Math.sin(p) * Math.sin(t);
  }
}
// Thoughts hop between "neurons": every 11th skin point, each knowing its near (not nearest) neighbours.
const NEU = []; for (let i = 0; i < NSW; i += 11) NEU.push(i);
const NBR = NEU.map((i) => NEU.map((j, k) => [k, (SW[j * 3] - SW[i * 3]) ** 2 + (SW[j * 3 + 1] - SW[i * 3 + 1]) ** 2 + (SW[j * 3 + 2] - SW[i * 3 + 2]) ** 2])
  .sort((a, b) => a[1] - b[1]).slice(3, 14).map((d) => d[0]));
const fld = (x, y, z, t) => Math.sin(x * 2.1 + t * .9) * Math.sin(y * 2.4 - t * .7) * Math.sin(z * 1.9 + t * .5) + .5 * Math.sin(x * 4.3 - y * 3.1 + t * 1.3) * Math.cos(z * 3.7 + t * .8);
const mixv = (a, b, k) => a.map((v, i) => Math.round(v + (b[i] - v) * k));
const col = (c, a) => `rgba(${c[0]},${c[1]},${c[2]},${a.toFixed(3)})`;

function makeSwarm() {
  const CB = 6, AB = 8, buckets = Array.from({ length: (CB + 1) * AB }, () => []);
  const PX = new Float32Array(NSW * 3), hist = new Float32Array(90);
  const S = { t: 40 * Math.random(), e: 0, lvl: 0, body: 0, ext: 0, pace: 1, beats: [], th: [], hop: 0, acc: 0, rnd: seeded(5) };
  const spawn = () => ({ at: (S.rnd() * NEU.length) | 0, tr: [], life: 10 + ((S.rnd() * 14) | 0), hue: S.rnd() });
  const think = (want) => {
    while (S.th.length < want) S.th.push(spawn());
    S.th = S.th.filter((h) => { h.tr.push(h.at); if (h.tr.length > 9) h.tr.shift(); const nb = NBR[h.at]; h.at = nb[(S.rnd() * nb.length) | 0]; return --h.life > 0; });
  };
  for (let i = 0; i < 6; i++) think(6);
  const loud = () => {
    let v = S.ext;
    S.beats = S.beats.filter((b) => S.t - b[0] < .5);
    for (const [b, a] of S.beats) { const d = (S.t - b - .09) / .075; if (d > -4 && d < 4) v = Math.max(v, a * Math.exp(-d * d * .5)); }
    return v;
  };
  function draw(cv, dt, voice, look, near) {
    const dpr = Math.min(window.devicePixelRatio || 1, 1.5), w = cv.clientWidth, h = cv.clientHeight;
    if (!w || !h) return;
    if (cv.width !== Math.round(w * dpr)) cv.width = Math.round(w * dpr);
    if (cv.height !== Math.round(h * dpr)) cv.height = Math.round(h * dpr);
    const g = cv.getContext('2d'); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h);
    const cx = w * +cv.dataset.cx, cy = h * +cv.dataset.cy, R = Math.min(h * +cv.dataset.rh, w * +cv.dataset.rw);
    const { c1, c2, light } = look, hot = light ? mixv(c1, [0, 0, 0], .25) : [255, 243, 230];
    // A third faster while you point at it. The thoughts keep their own slow pace, and talking keeps time with the sound.
    S.pace += ((near && voice !== 'talking' ? 4 / 3 : 1) - S.pace) * Math.min(1, dt * 4);
    S.t += dt * S.pace; S.e += ((voice === 'listening' ? 1 : voice === 'thinking' ? .55 : 0) - S.e) * Math.min(1, dt * 3);
    const want = voice === 'talking' ? loud() : voice === 'listening' ? S.ext * .45 : 0; // it stirs with your voice too
    S.acc += dt;
    while (S.acc > 1 / 90) { S.acc -= 1 / 90; S.lvl += (want - S.lvl) * (want > S.lvl ? .22 : .08); S.body += (want - S.body) * .031; hist.copyWithin(1, 0); hist[0] = S.lvl; }
    S.hop += dt; const hl = .55 - .15 * S.e; while (S.hop > hl) { S.hop -= hl; think(Math.round(6 + 5 * S.e)); }
    const u0 = Math.min(1, S.hop / hl), hopT = u0 * u0 * (3 - 2 * u0), t = S.t, e = S.e;
    const ct = Math.cos(.38), st = Math.sin(.38), cr = Math.cos(t * .1), sr = Math.sin(t * .1), ps = Math.max(.75, R / 150);
    for (const b of buckets) b.length = 0;
    const put = (x, y, z, s, a, k, sz) => {
      const X = x * cr - z * sr, Z = x * sr + z * cr, yy = y * ct - Z * st, zz = y * st + Z * ct, p = 3.2 / (3.2 - zz * s), px = cx + X * R * s * p, py = cy - yy * R * s * p;
      const q = a * (.35 + .65 * (zz + 1) / 2);
      buckets[k * AB + Math.min(AB - 1, (q * AB) | 0)].push(px, py, sz * ps * (.6 + .5 * (zz + 1)));
      return [px, py, zz];
    };
    for (let i = 0; i < NSW; i++) {
      const x = SW[i * 3], y = SW[i * 3 + 1], z = SW[i * 3 + 2], f = fld(x * 1.4, y * 1.4, z * 1.4, t * .6);
      const far = (1 - (x * sr + z * cr) * ct - y * st) / 2, wv = hist[Math.max(0, Math.min(89, (5 + far * 38) | 0))];
      const q = put(x, y, z, .74 + .19 * f + .05 * S.body + wv * (.08 + .06 * f), .62 + .3 * Math.max(0, f) + .3 * wv, Math.max(0, Math.min(CB - 1, ((.5 + .5 * f) * CB) | 0)), 1.35);
      PX[i * 3] = q[0]; PX[i * 3 + 1] = q[1]; PX[i * 3 + 2] = q[2];
    }
    for (let i = 0; i < NIN; i++) {
      const x = IN[i * 3], y = IN[i * 3 + 1], z = IN[i * 3 + 2];
      put(x, y, z, .8 + S.body * .12 + S.lvl * (.1 + .42 * fld(x * 2.6, y * 2.6, z * 2.6, t * 1.1)), .6 + .4 * S.lvl, CB, 1.4 + .7 * S.lvl);
    }
    for (let i = 0; i < NSH; i++) put(SH[i * 3], SH[i * 3 + 1], SH[i * 3 + 2], 1.3, .42, i % CB, 1.05);
    // Light adds up on a dark panel; on a light one the particles are ink, so they're simply drawn over it.
    g.globalCompositeOperation = light ? 'source-over' : 'lighter';
    if (cv.dataset.floor !== '0') { // rippling floor across the whole panel
      for (let j = 0; j < 9; j++) {
        const d = j / 8, y = h * .84 + d ** 1.5 * h * .15, n = Math.min(110, Math.round(w / (9 + 5 * d)));
        g.fillStyle = col(mixv(c1, c2, d), .34 - .22 * d);
        for (let i = 0; i <= n; i++) {
          const x = w * i / n, dx = (x - cx) / w; if (Math.abs(dx) > .62) continue;
          g.fillRect(x, y + (2 + 5 * d) * Math.sin(Math.hypot(dx * 9, d * 2) * 2.4 - t * 1.3), 1.3 + d * .7, 1.3 + d * .7);
        }
      }
    }
    for (let k = 0; k <= CB; k++) {
      const c = k === CB ? mixv(hot, c1, .3) : mixv(c1, c2, k / (CB - 1));
      for (let a = 0; a < AB; a++) { const b = buckets[k * AB + a]; if (!b.length) continue; g.fillStyle = col(c, (a + .7) / AB); for (let i = 0; i < b.length; i += 3) g.fillRect(b[i], b[i + 1], b[i + 2], b[i + 2]); }
    }
    const br = R * (.44 + .07 * S.body + .16 * S.lvl), gr = g.createRadialGradient(cx, cy, 0, cx, cy, br * 1.3), gk = light ? .55 : 1;
    gr.addColorStop(0, col(hot, (.5 + .2 * e + .25 * S.lvl) * gk)); gr.addColorStop(.4, col(c1, (.3 + .3 * S.lvl) * gk)); gr.addColorStop(1, col(c2, 0));
    g.fillStyle = gr; g.beginPath();
    for (let i = 0; i <= 72; i++) { const a = i / 72 * TAU, q = br * (1 + (.05 + .3 * S.lvl) * (.6 * Math.sin(a * 3 + t * .9) + .4 * Math.sin(a * 5 - t * 1.3) + .4 * Math.sin(a * 2 - t * .7))); g.lineTo(cx + Math.cos(a) * q, cy + Math.sin(a) * q); }
    g.fill();
    g.lineCap = 'round';
    for (const h2 of S.th) { // thoughts, with a glowing head and a fading tail
      const P = [...h2.tr, h2.at].map((k) => NEU[k] * 3), n = P.length, c = mixv(c1, c2, h2.hue);
      for (let s = 1; s < n; s++) {
        const x0 = PX[P[s - 1]], y0 = PX[P[s - 1] + 1], hd = s === n - 1, x1 = x0 + (PX[P[s]] - x0) * (hd ? hopT : 1), y1 = y0 + (PX[P[s] + 1] - y0) * (hd ? hopT : 1);
        const mx = (x0 + x1) / 2, my = (y0 + y1) / 2, ol = Math.hypot(mx - cx, my - cy) || 1, bw = Math.hypot(x1 - x0, y1 - y0) * .3, k = s / (n - 1), dp = .45 + .28 * (PX[P[s] + 2] + 1);
        g.beginPath(); g.moveTo(x0, y0); g.quadraticCurveTo(mx + (mx - cx) / ol * bw, my + (my - cy) / ol * bw, x1, y1);
        g.strokeStyle = col(c, .2 * k * dp); g.lineWidth = 5 * ps; g.stroke();
        g.strokeStyle = col(mixv(c, hot, .45 * k), Math.min(1, .85 * k * dp)); g.lineWidth = 1.4 * ps; g.stroke();
        if (hd) { const q = 10 * ps, rg = g.createRadialGradient(x1, y1, 0, x1, y1, q); rg.addColorStop(0, col(hot, Math.min(1, .9 * dp))); rg.addColorStop(.3, col(c, .5 * dp)); rg.addColorStop(1, col(c, 0)); g.fillStyle = rg; g.beginPath(); g.arc(x1, y1, q, 0, TAU); g.fill(); }
      }
    }
    g.globalCompositeOperation = 'source-over';
    for (const [ry, rad, sp, c, a] of [[-1, .8, .3, c1, .5], [1.02, 1.12, -.22, c2, .55], [.12, 1.5, .15, c1, .25]]) { // orbits
      const y = cy + ry * R, rx = Math.min(rad * R, Math.max(R, Math.min(cx, w - cx) - 4)), // kept inside the panel
        rz = rx * .16;
      g.lineWidth = 1; g.strokeStyle = col(c, a * .35); g.beginPath(); g.ellipse(cx, y, rx, rz, 0, 0, TAU); g.stroke();
      g.lineWidth = 1.8; g.strokeStyle = col(c, a);
      for (let k = 0; k < 3; k++) { const q = t * sp + k * 2.1; g.beginPath(); g.ellipse(cx, y, rx, rz, 0, q, q + .5 + .2 * k); g.stroke(); }
    }
    const ring = Math.max(R * 1.12, Math.min(R * 1.36, Math.min(cx, w - cx, cy, h - cy) / 1.07 - 2));
    if (e > .02) for (let L = 0; L < 2; L++) { // listening ring
      g.strokeStyle = col(L ? c2 : c1, .7 * e); g.lineWidth = 1.5; g.beginPath();
      for (let i = 0; i <= 120; i++) { const a = i / 120 * TAU, v = Math.sin(a * 7 + t * 2.2 + L) * Math.sin(a * 3 - t * 1.5), q = ring * (1 + .045 * v * e + L * .018); g.lineTo(cx + Math.cos(a) * q, cy + Math.sin(a) * q); }
      g.stroke();
    }
  }
  return {
    draw, pace: () => S.pace,
    level(v) { S.ext = Math.max(0, Math.min(1, +v || 0)); },
    word(text) { // one beat a syllable, the first strongest
      const n = Math.max(1, (String(text).toLowerCase().replace(/e\b/, '').match(/[aeiouy]+/g) || []).length);
      for (let i = 0; i < Math.min(n, 6); i++) S.beats.push([S.t + i * .19, i ? .62 : .9]);
    },
  };
}
