// The background behind the panels: Helix 2.0, Embers or Laurel leaves, drawn here because the frosted panels can only blur
// what's in this page. Any other background set in Settings shows here as a soft glow in the theme's two colours.
'use strict';
const scene = (() => {
  const N = 540, CL = 620, r = seeded(23), cu = [], cp = [], cr = [], cd = [], cb = [];
  for (let i = 0; i < CL; i++) { cu.push(Math.pow(r(), .8)); cp.push(r() * TAU); cr.push(.35 + (r() + r() + r()) / 2); cd.push((r() - .5) * .6); cb.push(.4 + r() * .6); }
  let T = 6, sprites = {}, key = '';
  const glow = (c) => { const k = c.join(); if (sprites[k]) return sprites[k]; const s = document.createElement('canvas'); s.width = s.height = 128; const x = s.getContext('2d'), G = x.createRadialGradient(64, 64, 0, 64, 64, 64); for (const [o, a] of [[0, .55], [.35, .22], [.7, .05], [1, 0]]) G.addColorStop(o, col(c, a)); x.fillStyle = G; x.fillRect(0, 0, 128, 128); return (sprites[k] = s); };
  function helix(g, w, h, { c1, c2, light, power }) {
    g.globalCompositeOperation = light ? 'source-over' : 'lighter'; const K = power * (light ? .5 : 1), spark = light ? c1 : [246, 241, 238];
    const ax = (u) => { const e = Math.pow(u, 1.45), b = Math.sin(u * Math.PI) * h * .08; return [w * .02 + w * 1.06 * e - b * .3, h * 1.02 - h * 1.04 * e + b]; };
    const a5 = ax(.5), a6 = ax(.6), L = Math.hypot(a6[0] - a5[0], a6[1] - a5[1]), dx = (a6[0] - a5[0]) / L, dy = (a6[1] - a5[1]) / L, R = Math.min(w, h) * .155, spin = T * .32, sc = (u) => .3 + 2.25 * Math.pow(u, 1.5);
    const dot = (x, y, s) => { g.beginPath(); g.arc(x, y, s, 0, TAU); g.fill(); }, S = [[], []];
    for (let s = 0; s < 2; s++) for (let i = 0; i < N; i++) { const u = i / (N - 1), k = sc(u), th = Math.pow(u, 1.2) * 4.2 * TAU + spin + s * Math.PI, rr = R * k * (.9 + .1 * Math.sin(u * 6 + T * .5)), z = Math.cos(th), a = ax(u), o = Math.sin(th) * rr, ed = Math.min(1, u * 10, (1 - u) * 6); S[s].push([a[0] - dy * o, a[1] + dx * o, (.28 + .72 * (z + 1) / 2) * (.45 + .55 * u) * ed, (.9 + 1.9 * (z + 1) / 2) * k, u]); }
    for (let s = 0; s < 2; s++) {
      const c = s ? c2 : c1, sp = glow(c);
      for (let i = 0; i < N; i += 3) { const p = S[s][i], q = 34 * sc(p[4]); g.globalAlpha = Math.min(1, p[2] * .3 * K); g.drawImage(sp, p[0] - q, p[1] - q, q * 2, q * 2); }
      g.globalAlpha = 1;
      for (let i = 0; i < N - 3; i += 3) { const a = S[s][i], b = S[s][i + 3]; g.strokeStyle = col(c, a[2] * .5 * K); g.lineWidth = 1.5 * sc(a[4]); g.beginPath(); g.moveTo(a[0], a[1]); g.lineTo(b[0], b[1]); g.stroke(); }
    }
    for (let i = 0; i < CL; i++) { const u = cu[i], k = sc(u), th = cp[i] + spin * (.75 + cd[i]), a = ax(u), z = Math.cos(th), o = Math.sin(th) * R * k * cr[i], q = cd[i] * R * k * .8; g.fillStyle = col(i % 5 ? mixv(c1, c2, (i % 7) / 6) : spark, (.2 + .5 * (z + 1) / 2) * cb[i] * (.4 + .6 * u) * Math.min(1, u * 8) * .8 * K); dot(a[0] - dy * o + dx * q, a[1] + dx * o + dy * q, (.6 + 1.1 * cb[i]) * k * .7); }
    for (let i = 0; i < N; i += 9) { const a = S[0][i], b = S[1][i], G = g.createLinearGradient(a[0], a[1], b[0], b[1]), al = (Math.min(a[2], b[2]) * .75 + .06) * K; G.addColorStop(0, col(c1, al)); G.addColorStop(1, col(c2, al)); g.strokeStyle = G; g.lineWidth = .8 + 1.8 * a[4]; g.beginPath(); g.moveTo(a[0], a[1]); g.lineTo(b[0], b[1]); g.stroke(); }
    for (let s = 0; s < 2; s++) for (const p of S[s]) { g.fillStyle = col(s ? c2 : c1, p[2] * K); dot(p[0], p[1], p[3]); }
  }
  function haze(g, w, h, { c1, c2, light, power }) {
    g.globalCompositeOperation = 'source-over';
    for (const [x, y, q, c] of [[.92, .06, .75, c1], [.08, .98, .7, c2]]) { const G = g.createRadialGradient(w * x, h * y, 0, w * x, h * y, Math.max(w, h) * q); G.addColorStop(0, col(c, (light ? .14 : .2) * power)); G.addColorStop(1, col(c, 0)); g.fillStyle = G; g.fillRect(0, 0, w, h); }
  }
  // ---- Embers: sparks lifting off a low fire
  const rn = (n) => { const x = Math.sin(n * 127.1 + 11.7) * 43758.5453; return x - Math.floor(x); }, pale = [255, 236, 196], many = (w, h, per, lo, hi) => Math.max(lo, Math.min(hi, Math.round(w * h / per)));
  function embers(g, w, h, { c1, c2, light, power }) {
    const K = Math.min(1.2, power) * (light ? .7 : 1), gold = mixv(c1, light ? [120, 60, 0] : pale, light ? .25 : .45), sp = [glow(c1), glow(c2)];
    g.globalCompositeOperation = light ? 'source-over' : 'lighter';
    g.save(); g.translate(w / 2, h * 1.05); g.scale(1, .42);
    for (const [x, R, c, a] of [[0, w * .72, c1, .42 + .03 * Math.sin(T * 1.1)], [w * .18 * Math.sin(T * .13), w * .4, c2, .22]]) { const G = g.createRadialGradient(x, 0, 0, x, 0, R); G.addColorStop(0, col(c, a * K * (light ? .6 : 1))); G.addColorStop(.4, col(c, a * .35 * K)); G.addColorStop(1, col(c, 0)); g.fillStyle = G; g.fillRect(-w / 2, -h * 2.6, w, h * 2.6); }
    g.restore(); g.lineCap = 'round';
    for (let i = 0, n = many(w, h, 5200, 90, 420); i < n; i++) {
      const d = rn(i + 300), life = 11 + rn(i) * 15, at = T / life + rn(i + 60), k = at % 1, go = Math.floor(at), x = (rn(i + 7 + go * 3.1) * 1.1 - .05) * w + Math.sin(k * 7 + i) * 26 * (.4 + d) + Math.sin(k * 17 + i * 2) * 7, y = h * 1.02 - k * h * (.6 + .7 * rn(i + 90));
      const a = Math.min(1, k * 8) * Math.pow(1 - k, .8) * (.75 + .25 * Math.sin(T * 3 * rn(i + 4) + i)) * K, s = 1 + 2.3 * d * d, late = k > .5;
      if (d > .72) { const q = s * 9; g.globalAlpha = Math.min(1, a * .9); g.drawImage(sp[+late], x - q, y - q, q * 2, q * 2); g.globalAlpha = 1; }
      g.strokeStyle = col(mixv(gold, late ? c2 : c1, Math.min(1, k * 1.7)), Math.min(1, a * (.65 + .3 * d))); g.lineWidth = s; g.beginPath(); g.moveTo(x, y); g.lineTo(x - Math.cos(k * 7 + i) * 3, y + 3 + 5 * d); g.stroke();
    }
  }

  // ---- Laurel leaves: the smaller, the further away: more of them, slower, fainter and more out of focus
  const TONES = 6, FAR = 6; let leafs = [], leafKey = '';
  function bake({ c1, c2, light }) { // each leaf once per colour and distance; a frame only places them
    const ramp = [mixv(c1, light ? [120, 80, 0] : [255, 225, 130], .5), c1, c2, mixv(c2, [120, 60, 170], .45)], hi = light ? [0, 0, 0] : [255, 255, 255];
    leafs = Array.from({ length: TONES }, (_, t) => { const f = t / (TONES - 1) * 2.999, c = mixv(ramp[f | 0], ramp[(f | 0) + 1], f % 1); return Array.from({ length: FAR }, (_, b) => {
      const s = document.createElement('canvas'), x = s.getContext('2d'); s.width = s.height = 160; x.translate(80, 76); const far = b / (FAR - 1); if (far) x.filter = `blur(${(1.5 + far * 12.5).toFixed(1)}px)`;
      x.beginPath(); x.moveTo(0, -48); x.bezierCurveTo(28, -19, 21, 24, 0, 42); x.bezierCurveTo(-21, 24, -28, -19, 0, -48); const G = x.createLinearGradient(-20, -38, 20, 38); G.addColorStop(0, col(mixv(c, hi, .18), .95)); G.addColorStop(1, col(c, .68 + .27 * far)); x.fillStyle = G; x.fill();
      x.beginPath(); x.moveTo(0, -38); x.lineTo(0, 55); x.strokeStyle = col(mixv(c, hi, .4), .7); x.lineWidth = 2.2; x.stroke(); return s; }); });
  }
  function leaves(g, w, h, look) {
    const k = [look.c1, look.c2, look.light].join(); if (k !== leafKey) { leafKey = k; bake(look); }
    const K = Math.min(1.15, look.power) * (look.light ? .6 : .72), n = many(w, h, 5600, 110, 460);
    g.globalCompositeOperation = 'source-over';
    for (let i = 0; i < n; i++) { // from the furthest to the nearest
      const d = Math.pow((i + .5) / n, 2.8), s = (8 + 23 * d) / 48, y = (rn(i) * 1.2 * h + T * (5 + 24 * d)) % (h * 1.2) - h * .1, x = ((rn(i + 50) * 1.15 * w + T * (1.5 + 4 * d)) % (w * 1.15)) - w * .075 + Math.sin(T * .3 * (.6 + rn(i + 3)) + i) * (10 + 40 * d);
      const turn = Math.sin(T * .4 + i * 1.9) * .8 + rn(i + 8) * TAU, flip = .3 + .7 * Math.abs(Math.cos(T * .34 * (.6 + rn(i + 4)) + i));
      g.globalAlpha = K * (.62 + .3 * Math.min(1, d * 1.6)); g.setTransform(Math.cos(turn) * s * flip, Math.sin(turn) * s * flip, -Math.sin(turn) * s, Math.cos(turn) * s, x, y);
      g.drawImage(leafs[(rn(i + 21) * TONES) | 0][Math.max(0, Math.round((1 - Math.min(1, d / .55)) * (FAR - 1)))], -80, -76);
    }
    g.setTransform(1, 0, 0, 1, 0, 0); g.globalAlpha = 1;
  }
  const DRAW = { helix, helix2: helix, embers, leaves };
  /** Draws a frame. Returns false when there was nothing new to draw. */
  const paint = (cv, dt, look, hold) => {
    const w = cv.clientWidth, h = cv.clientHeight, k = [w, h, look.c1, look.c2, look.light, look.fx, look.power].join(), moving = !!DRAW[look.fx];
    if (!w || !h || (k === key && (hold || !moving))) return false;
    if (cv.width !== w) cv.width = w; if (cv.height !== h) cv.height = h;
    key = k; if (!hold) T += dt;
    const g = cv.getContext('2d'); g.globalCompositeOperation = 'source-over'; g.clearRect(0, 0, w, h);
    if (moving) DRAW[look.fx](g, w, h, look); else if (look.fx !== 'none') haze(g, w, h, look);
    return true;
  };
  paint.quick = (fx) => fx === 'embers' || fx === 'leaves'; // small things crossing the screen need more frames than the helix
  return paint;
})();
