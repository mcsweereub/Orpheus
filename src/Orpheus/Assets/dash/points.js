// The Swarm's particles, drawn by the graphics chip (WebGL): 4,480 points whose movement is worked out in the shader.
// makeCloud() returns a function that draws one frame and gives back the canvas it's on, for core.js to place under its lines
// and glow. It gives back nothing on a PC with no WebGL, or for a moment while Windows restarts the graphics driver.
'use strict';
const CLOUD_VS = `#version 300 es
precision highp float;
in vec3 p; in vec2 kind; // kind: 0 skin, 1 inside, 2 shell; then the shell's colour step
uniform vec2 size; uniform float dpr, R, ps, tSkin, tIn, body, lvl; uniform vec2 mid; uniform vec4 turn; uniform float hist[90];
uniform vec3 c1, c2, inner;
out vec4 ink; flat out vec3 box; // box: left, top and side in pixels
float fld(vec3 q, float t) { return sin(q.x * 2.1 + t * .9) * sin(q.y * 2.4 - t * .7) * sin(q.z * 1.9 + t * .5) + .5 * sin(q.x * 4.3 - q.y * 3.1 + t * 1.3) * cos(q.z * 3.7 + t * .8); }
void main() {
  vec2 a = vec2(p.x * turn.z - p.z * turn.w, p.x * turn.w + p.z * turn.z); // spun, then tipped towards you
  float yy = p.y * turn.x - a.y * turn.y, zz = p.y * turn.y + a.y * turn.x, s, al, sz, k = kind.y;
  vec3 c;
  if (kind.x < .5) {
    float f = fld(p * 1.4, tSkin), wv = hist[clamp(int(5. + (1. - zz) * 19.), 0, 89)]; // a wave of sound runs front to back
    s = .74 + .19 * f + .05 * body + wv * (.08 + .06 * f); al = .62 + .3 * max(0., f) + .3 * wv; sz = 1.35;
    k = clamp(floor((.5 + .5 * f) * 6.), 0., 5.);
  } else if (kind.x < 1.5) { s = .8 + body * .12 + lvl * (.1 + .42 * fld(p * 2.6, tIn)); al = .6 + .4 * lvl; sz = 1.4 + .7 * lvl; }
  else { s = 1.3; al = .42; sz = 1.05; }
  c = kind.x > .5 && kind.x < 1.5 ? inner : mix(c1, c2, k / 5.);
  float per = 3.2 / (3.2 - zz * s);
  vec2 at = (mid + vec2(a.x, -yy) * R * s * per) * dpr;
  sz *= ps * (.6 + .5 * (zz + 1.)) * dpr;
  ink = vec4(c, (min(7., floor(al * (.35 + .325 * (zz + 1.)) * 8.)) + .7) / 8.);
  box = vec3(at, sz);
  gl_PointSize = ceil(sz) + 2.;
  gl_Position = vec4((at + sz * .5) / size * vec2(2., -2.) + vec2(-1., 1.), 0., 1.);
}`;
const CLOUD_FS = `#version 300 es
precision highp float;
in vec4 ink; flat in vec3 box; uniform vec2 size; out vec4 o;
void main() { // how much of this pixel the square covers, so small points move smoothly instead of jumping from pixel to pixel
  vec2 q = vec2(gl_FragCoord.x, size.y - gl_FragCoord.y), v = clamp(min(q + .5, box.xy + box.z) - max(q - .5, box.xy), 0., 1.);
  float a = ink.a * v.x * v.y; o = vec4(ink.rgb * a, a);
}`;
function makeCloud() {
  const cv = document.createElement('canvas');
  let gl = null, U = null, off = false;
  const start = () => {
    gl = cv.getContext('webgl2', { alpha: true, antialias: false, depth: false, premultipliedAlpha: true, powerPreference: 'low-power' });
    if (!gl) { off = true; return; }
    const pr = gl.createProgram();
    for (const [type, src] of [[gl.VERTEX_SHADER, CLOUD_VS], [gl.FRAGMENT_SHADER, CLOUD_FS]]) { const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); gl.attachShader(pr, s); }
    gl.linkProgram(pr);
    if (!gl.getProgramParameter(pr, gl.LINK_STATUS)) { if (!gl.isContextLost()) { console.error('The Swarm:', gl.getProgramInfoLog(pr), ...gl.getAttachedShaders(pr).map((s) => gl.getShaderInfoLog(s))); off = true; } return; }
    gl.useProgram(pr);
    const v = [], add = (a, n, kind) => { for (let i = 0; i < n; i++) v.push(a[i * 3], a[i * 3 + 1], a[i * 3 + 2], kind, i % 6); };
    add(SW, NSW, 0); add(IN, NIN, 1); add(SH, NSH, 2);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(v), gl.STATIC_DRAW);
    for (const [name, n, from] of [['p', 3, 0], ['kind', 2, 12]]) { const a = gl.getAttribLocation(pr, name); gl.enableVertexAttribArray(a); gl.vertexAttribPointer(a, n, gl.FLOAT, false, 20, from); }
    gl.enable(gl.BLEND);
    U = Object.fromEntries(['size', 'dpr', 'R', 'ps', 'tSkin', 'tIn', 'body', 'lvl', 'mid', 'turn', 'hist', 'c1', 'c2', 'inner'].map((n) => [n, gl.getUniformLocation(pr, n)]));
  };
  cv.addEventListener('webglcontextlost', (e) => { e.preventDefault(); U = null; });
  cv.addEventListener('webglcontextrestored', start);
  return (o) => {
    if (!gl && !off) start();
    if (off || !U) return null;
    const W = Math.round(o.w * o.dpr), H = Math.round(o.h * o.dpr), rgb = (c) => c.map((x) => x / 255);
    if (cv.width !== W) cv.width = W;
    if (cv.height !== H) cv.height = H;
    gl.viewport(0, 0, W, H); gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT);
    gl.blendFunc(gl.ONE, o.light ? gl.ONE_MINUS_SRC_ALPHA : gl.ONE); // the same rule as core.js: light adds up, ink covers
    gl.uniform2f(U.size, W, H); gl.uniform2f(U.mid, o.cx, o.cy); gl.uniform4f(U.turn, o.ct, o.st, o.cr, o.sr); gl.uniform1fv(U.hist, o.hist);
    for (const n of ['dpr', 'R', 'ps', 'body', 'lvl']) gl.uniform1f(U[n], o[n]);
    // Every wave in fld() repeats after 20 pi, and small numbers keep it smooth when Orpheus has been open for days.
    gl.uniform1f(U.tSkin, o.t * .6 % (10 * TAU)); gl.uniform1f(U.tIn, o.t * 1.1 % (10 * TAU));
    for (const n of ['c1', 'c2', 'inner']) gl.uniform3fv(U[n], rgb(o[n]));
    gl.drawArrays(gl.POINTS, 0, NSW + NIN + NSH);
    return cv;
  };
}
