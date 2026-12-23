// The background behind the panels: Orpheus's Helix 2.0, drawn here because the frosted panels can only blur what's in this
// page. Any other background set in Settings shows here as a soft glow in the theme's two colours.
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
  /** Draws a frame. Returns false when there was nothing new to draw. */
  return (cv, dt, look, hold) => {
    const w = cv.clientWidth, h = cv.clientHeight, k = [w, h, look.c1, look.c2, look.light, look.fx, look.power].join(), moving = look.fx.startsWith('helix');
    if (!w || !h || (k === key && (hold || !moving))) return false;
    if (cv.width !== w) cv.width = w; if (cv.height !== h) cv.height = h;
    key = k; if (!hold) T += dt;
    const g = cv.getContext('2d'); g.globalCompositeOperation = 'source-over'; g.clearRect(0, 0, w, h);
    if (moving) helix(g, w, h, look); else if (look.fx !== 'none') haze(g, w, h, look);
    return true;
  };
})();
