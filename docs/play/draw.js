// Draws the town with WebGL 2: the same passes and shaders as src/Renderer.cs.
import { code, units } from './shaders.js';
const SHADOW = 2048, BLOOM = 6, TEX = 1024, NEAR = .07, FAR = 900, REACH = [15, 48, 135], VTX = 20;
const LAYERS = ['concrete', 'brick', 'plaster', 'wood', 'steel', 'roof', 'sheet', 'bark', 'asphalt', 'grass', 'pave', 'rough', 'rubble', 'grain', 'metal'];

export const V = {
  add: (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]], sub: (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]], mul: (a, s) => [a[0] * s, a[1] * s, a[2] * s], dot: (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2],
  cross: (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]], len: a => Math.hypot(a[0], a[1], a[2]), norm: a => { const l = Math.hypot(a[0], a[1], a[2]) || 1; return [a[0] / l, a[1] / l, a[2] / l]; }, lerp: (a, b, t) => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t],
};
const SUN = V.norm([-.66, .5, .5]);
// Matrices lie in memory column after column, the way OpenGL reads them. mat(a, b) does b first.
const mat = (a, b) => { const o = new Float32Array(16); for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) o[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3]; return o; };
const look = (e, at, up) => { const z = V.norm(V.sub(e, at)), x = V.norm(V.cross(up, z)), y = V.cross(z, x); return [x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0, -V.dot(x, e), -V.dot(y, e), -V.dot(z, e), 1]; };
const persp = (fov, asp) => { const f = 1 / Math.tan(fov / 2); return [f / asp, 0, 0, 0, 0, f, 0, 0, 0, 0, (FAR + NEAR) / (NEAR - FAR), -1, 0, 0, 2 * FAR * NEAR / (NEAR - FAR), 0]; };
const ortho = (w, h, n, f) => [2 / w, 0, 0, 0, 0, 2 / h, 0, 0, 0, 0, -2 / (f - n), 0, 0, 0, -(f + n) / (f - n), 1];

export function camera(eye, fwd, roll, fov, aspect) {
  const r = V.norm(V.cross(fwd, [0, 1, 0])), u = V.cross(r, fwd), s = Math.sin(roll), c = Math.cos(roll), up = V.add(V.mul(u, c), V.mul(r, s)), right = V.cross(fwd, up); return { eye, fwd, up, right, fov, vp: mat(persp(fov, aspect), look(eye, V.add(eye, fwd), up)) };
}

export class Draw {
  constructor(canvas) {
    const g = this.g = canvas.getContext('webgl2', { antialias: false, alpha: false, depth: false, stencil: false, powerPreference: 'high-performance' }); if (!g) throw new Error('This browser has no WebGL 2, which the game needs to draw.');
    if (!g.getExtension('EXT_color_buffer_float')) throw new Error('This graphics card cannot draw to bright (HDR) pictures from a browser.'); this.aniso = g.getExtension('EXT_texture_filter_anisotropic');
    this.canvas = canvas; this.size = [0, 0]; this.sh = [0, 1, 2].map(() => new Float32Array(16)); this.texel = [0, 0, 0]; this.frame = 0; this.verts = 0; this.shadows = 2;
    canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); this.lost = true; });
  }

  // Ask for every shader first and look at the results after: browsers then translate them side by side.
  async setup(url, say) {
    const g = this.g, fast = g.getExtension('KHR_parallel_shader_compile'); const pairs = { meshProgram: ['MeshVs', 'MeshFs'], meshSh: ['ShadowVs', 'ShadowFs'], ground: ['GroundVs', 'GroundFs'], chip: ['ChipVs', 'ChipFs'], part: ['PartVs', 'PartFs'], sky: ['FullVs', 'SkyFs'], ao: ['FullVs', 'AoFs'], aoMul: ['FullVs', 'AoMulFs'], down: ['FullVs', 'DownFs'], up: ['FullVs', 'UpFs'], final: ['FullVs', 'FinalFs'], image: ['ImageVs', 'ImageFs'] };
    const jobs = Object.entries(pairs).map(([k, [v, f]]) => { const p = g.createProgram(), s = [[g.VERTEX_SHADER, v], [g.FRAGMENT_SHADER, f]].map(([t, n]) => { const x = g.createShader(t); g.shaderSource(x, code[n]); g.compileShader(x); g.attachShader(p, x); return x; }); g.linkProgram(p); return { k, p, s, u: { ...units[v], ...units[f] } }; });
    const pictures = this.textures(url, say);
    for (const { k, p, s, u } of jobs) {
      while (fast && !g.getProgramParameter(p, fast.COMPLETION_STATUS_KHR)) await new Promise(r => setTimeout(r, 15));
      if (!g.getProgramParameter(p, g.LINK_STATUS)) throw new Error(`Shader ${k}: ${s.map(x => g.getShaderInfoLog(x)).join(' ')} ${g.getProgramInfoLog(p)}`);
      const loc = {}; for (let i = 0, n = g.getProgramParameter(p, g.ACTIVE_UNIFORMS); i < n; i++) { const a = g.getActiveUniform(p, i); if (a) loc[a.name.replace('[0]', '')] = g.getUniformLocation(p, a.name); }
      g.useProgram(p); for (const [n, b] of Object.entries(u)) if (loc[n]) g.uniform1i(loc[n], b); const li = g.getUniformBlockIndex(p, 'Lights'); if (li !== g.INVALID_INDEX) g.uniformBlockBinding(p, li, 4); this[k] = { p, loc };
    }
    this.empty = g.createVertexArray(); this.meshVao = g.createVertexArray(); this.vb = null; this.room(1 << 21);
    const inst = n => { const a = g.createVertexArray(), b = g.createBuffer(); g.bindVertexArray(a); g.bindBuffer(g.ARRAY_BUFFER, b); for (let i = 0; i < n; i++) { g.enableVertexAttribArray(i); g.vertexAttribPointer(i, 4, g.FLOAT, false, n * 16, i * 16); g.vertexAttribDivisor(i, 1); } return { a, b }; };
    this.chips = inst(3); this.parts = inst(4); g.bindVertexArray(null); this.lights = g.createBuffer(); g.bindBuffer(g.UNIFORM_BUFFER, this.lights); g.bufferData(g.UNIFORM_BUFFER, 12 * 32, g.DYNAMIC_DRAW);
    this.bodies = this.tex(1024, 200, g.RGBA32F, g.NEAREST); this.pieces = this.tex(1024, 120, g.RGBA32UI, g.NEAREST);
    this.shTex = g.createTexture(); g.bindTexture(g.TEXTURE_2D_ARRAY, this.shTex); g.texStorage3D(g.TEXTURE_2D_ARRAY, 1, g.DEPTH_COMPONENT24, SHADOW, SHADOW, 3); for (const [a, b] of [[g.TEXTURE_MIN_FILTER, g.LINEAR], [g.TEXTURE_MAG_FILTER, g.LINEAR], [g.TEXTURE_WRAP_S, g.CLAMP_TO_EDGE], [g.TEXTURE_WRAP_T, g.CLAMP_TO_EDGE], [g.TEXTURE_COMPARE_MODE, g.COMPARE_REF_TO_TEXTURE], [g.TEXTURE_COMPARE_FUNC, g.LEQUAL]]) g.texParameteri(g.TEXTURE_2D_ARRAY, a, b);
    this.shFbo = [0, 1, 2].map(i => { const f = g.createFramebuffer(); g.bindFramebuffer(g.FRAMEBUFFER, f); g.framebufferTextureLayer(g.FRAMEBUFFER, g.DEPTH_ATTACHMENT, this.shTex, 0, i); g.drawBuffers([g.NONE]); return f; });
    this.noise = this.makeNoise(); await pictures; this.check('setup');
  }

  async textures(url, say) {
    const g = this.g, arr = (f, size) => { const t = g.createTexture(); g.bindTexture(g.TEXTURE_2D_ARRAY, t); g.texStorage3D(g.TEXTURE_2D_ARRAY, Math.log2(size) + 1, f, size, size, LAYERS.length); return t; };
    this.alb = arr(g.SRGB8_ALPHA8, TEX); this.nrm = arr(g.RGBA8, TEX); this.rgh = arr(g.RGBA8, TEX / 2); const load = async (n, o) => { const r = await fetch(url + n); if (!r.ok) throw new Error(`${n} did not load (${r.status})`); return createImageBitmap(await r.blob(), { colorSpaceConversion: 'none', premultiplyAlpha: 'none', ...o }); }; let done = 0;
    const avg = await (await fetch(url + 'avg.json')).json(); this.avg = new Float32Array(64); LAYERS.forEach((l, i) => this.avg.set([...avg[l], 1], i * 4));
    // Rows run bottom to top so that up on a wall is up in the photo.
    await Promise.all(LAYERS.flatMap((l, i) => [['d', this.alb], ['n', this.nrm], ['r', this.rgh]].map(async ([k, t]) => { const b = await load(`${l}_${k}.webp`, { imageOrientation: 'flipY' }); g.bindTexture(g.TEXTURE_2D_ARRAY, t); g.texSubImage3D(g.TEXTURE_2D_ARRAY, 0, 0, 0, i, b.width, b.height, 1, g.RGBA, g.UNSIGNED_BYTE, b); b.close(); say?.(++done / 46); })));
    for (const t of [this.alb, this.nrm, this.rgh]) { g.bindTexture(g.TEXTURE_2D_ARRAY, t); g.generateMipmap(g.TEXTURE_2D_ARRAY); g.texParameteri(g.TEXTURE_2D_ARRAY, g.TEXTURE_MIN_FILTER, g.LINEAR_MIPMAP_LINEAR); if (this.aniso) g.texParameteri(g.TEXTURE_2D_ARRAY, this.aniso.TEXTURE_MAX_ANISOTROPY_EXT, 8); }
  }

  makeNoise() {
    const N = 512, px = new Uint8Array(N * N * 4), g = this.g; let seed = 4; const rnd = () => { seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ seed >>> 15, 1 | seed); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; }; const v = [0, 1].map(() => Float32Array.from({ length: 65536 }, rnd));
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) for (let k = 0; k < 2; k++) {
      let s = 0, a = .5, t = 0; for (let o = 0; o < 6; o++) { const c = (k ? 12 : 6) << o; if (c > 256) break; const u = x / N * c, w = y / N * c, i = u | 0, j = w | 0; let f = u - i, h = w - j; f = f * f * (3 - 2 * f); h = h * h * (3 - 2 * h); const G = (p, q) => v[k][((p % c + o * 37) & 255) * 256 + ((q % c + o * 91) & 255)], p0 = G(i, j) + (G(i + 1, j) - G(i, j)) * f, p1 = G(i, j + 1) + (G(i + 1, j + 1) - G(i, j + 1)) * f; s += a * (p0 + (p1 - p0) * h); t += a; a *= .55; }
      px[(y * N + x) * 4 + k] = Math.min(1, Math.max(0, (s / t - .5) * 1.5 + .5)) * 255;
    }
    const t = g.createTexture(); g.bindTexture(g.TEXTURE_2D, t); g.texImage2D(g.TEXTURE_2D, 0, g.RGBA8, N, N, 0, g.RGBA, g.UNSIGNED_BYTE, px); g.generateMipmap(g.TEXTURE_2D); return t;
  }

  tex(w, h, f, filter) { const g = this.g, t = g.createTexture(); g.bindTexture(g.TEXTURE_2D, t); g.texStorage2D(g.TEXTURE_2D, 1, f, w, h); for (const p of [g.TEXTURE_MIN_FILTER, g.TEXTURE_MAG_FILTER]) g.texParameteri(g.TEXTURE_2D, p, filter); for (const p of [g.TEXTURE_WRAP_S, g.TEXTURE_WRAP_T]) g.texParameteri(g.TEXTURE_2D, p, g.CLAMP_TO_EDGE); return t; }

  /** Room for this many points. The buffer doubles when it is full, so a small graphics card is not asked for everything at once. */
  room(n) {
    if (n <= this.verts) return; const g = this.g; let cap = Math.max(this.verts, 1 << 21); while (cap < n) cap *= 2; const b = g.createBuffer(); g.bindBuffer(g.COPY_WRITE_BUFFER, b); g.bufferData(g.COPY_WRITE_BUFFER, cap * VTX, g.DYNAMIC_DRAW);
    if (this.vb) { g.bindBuffer(g.COPY_READ_BUFFER, this.vb); g.copyBufferSubData(g.COPY_READ_BUFFER, g.COPY_WRITE_BUFFER, 0, 0, this.verts * VTX); g.deleteBuffer(this.vb); } this.vb = b; this.verts = cap;
    g.bindVertexArray(this.meshVao); g.bindBuffer(g.ARRAY_BUFFER, b); g.vertexAttribPointer(0, 3, g.FLOAT, false, VTX, 0); g.vertexAttribPointer(1, 4, g.BYTE, true, VTX, 12); g.vertexAttribIPointer(2, 1, g.UNSIGNED_INT, VTX, 16); for (let i = 0; i < 3; i++) g.enableVertexAttribArray(i); g.bindVertexArray(null);
  }
  /** WebGL does not take memory shared between threads everywhere, so what goes to the card is copied out first. */
  own(a) { if (typeof SharedArrayBuffer === 'undefined' || !(a.buffer instanceof SharedArrayBuffer)) return a; if (!this.tmp || this.tmp.byteLength < a.byteLength) this.tmp = new ArrayBuffer(Math.max(1 << 22, a.byteLength * 1.5 | 0)); const o = new a.constructor(this.tmp, 0, a.length); o.set(a); return o; }
  mesh(start, bytes) { const g = this.g, n = bytes.byteLength / VTX; this.room(start + n); g.bindBuffer(g.COPY_WRITE_BUFFER, this.vb); g.bufferSubData(g.COPY_WRITE_BUFFER, start * VTX, this.own(bytes)); }

  resize(w, h) {
    if (w === this.size[0] && h === this.size[1]) return; const g = this.g; if (this.size[0]) { for (const t of [this.hdr, this.depth, this.aoTex, ...this.bloom]) g.deleteTexture(t); for (const f of [this.msFbo, this.hdrFbo, this.partFbo, this.aoFbo, ...this.bloomFbo]) g.deleteFramebuffer(f); for (const r of this.ms) g.deleteRenderbuffer(r); }
    this.size = [w, h]; const fbo = (...a) => { const f = g.createFramebuffer(); g.bindFramebuffer(g.FRAMEBUFFER, f); for (const [at, t, rb] of a) rb ? g.framebufferRenderbuffer(g.FRAMEBUFFER, at, g.RENDERBUFFER, t) : g.framebufferTexture2D(g.FRAMEBUFFER, at, g.TEXTURE_2D, t, 0); return f; }; const C = g.COLOR_ATTACHMENT0, D = g.DEPTH_ATTACHMENT;
    this.ms = [g.RGBA16F, g.DEPTH_COMPONENT24].map(f => { const r = g.createRenderbuffer(); g.bindRenderbuffer(g.RENDERBUFFER, r); g.renderbufferStorageMultisample(g.RENDERBUFFER, this.samples ?? 4, f, w, h); return r; }); this.msFbo = fbo([C, this.ms[0], 1], [D, this.ms[1], 1]); if (g.checkFramebufferStatus(g.FRAMEBUFFER) !== g.FRAMEBUFFER_COMPLETE) throw new Error('This graphics card cannot make the picture the game needs.');
    this.hdr = this.tex(w, h, g.RGBA16F, g.LINEAR); this.depth = this.tex(w, h, g.DEPTH_COMPONENT24, g.NEAREST); this.hdrFbo = fbo([C, this.hdr], [D, this.depth]); this.partFbo = fbo([C, this.hdr]); this.aoTex = this.tex(w, h, g.R8, g.LINEAR); this.aoFbo = fbo([C, this.aoTex]); this.bloom = []; this.bloomFbo = [];
    for (let i = 0; i < BLOOM; i++) { this.bloom[i] = this.tex(Math.max(1, w >> i + 1), Math.max(1, h >> i + 1), g.RGBA16F, g.LINEAR); this.bloomFbo[i] = fbo([C, this.bloom[i]]); } this.frame = 0; this.check('resize');
  }

  bind(unit, t, array) { const g = this.g; g.activeTexture(g.TEXTURE0 + unit); g.bindTexture(array ? g.TEXTURE_2D_ARRAY : g.TEXTURE_2D, t); g.activeTexture(g.TEXTURE0); }
  full() { this.g.bindVertexArray(this.empty); this.g.drawArrays(this.g.TRIANGLES, 0, 3); }
  common(p, c, alpha, time, lights) {
    const g = this.g, l = p.loc; g.useProgram(p.p); if (l.uVP) g.uniformMatrix4fv(l.uVP, false, c.vp); if (l.uEye) g.uniform3fv(l.uEye, c.eye); if (l.uRight) g.uniform3fv(l.uRight, c.right); if (l.uUp) g.uniform3fv(l.uUp, c.up); if (l.uFwd) g.uniform3fv(l.uFwd, c.fwd); if (l.uAlpha) g.uniform1f(l.uAlpha, alpha); if (l.uTime) g.uniform1f(l.uTime, time); if (l.uLn) g.uniform1i(l.uLn, lights); if (l.uShTexel) g.uniform3fv(l.uShTexel, this.texel);
    if (l.uSh) { const a = this.shAll ??= new Float32Array(48); for (let i = 0; i < 3; i++) a.set(this.sh[i], i * 16); g.uniformMatrix4fv(l.uSh, false, a); }
  }
  rows(unit, t, wide, a, n, f, type) { const g = this.g; g.activeTexture(g.TEXTURE0 + unit); g.bindTexture(g.TEXTURE_2D, t); const w = wide * 4, full = Math.floor(n / w); if (full) g.texSubImage2D(g.TEXTURE_2D, 0, 0, 0, wide, full, f, type, a, 0); if (n % w) g.texSubImage2D(g.TEXTURE_2D, 0, 0, full, (n % w) / 4, 1, f, type, a, full * w); g.activeTexture(g.TEXTURE0); }

  /** f: slots, pieceTop, vertTop, partN, chipN, lightN and the arrays poses, pieces (only when new), parts, chips, lights, scorch. */
  draw(cam, f, fresh, alpha, time, dim, slow) {
    const g = this.g, [w, h] = this.size, first = this.frame++ === 0; this.rows(4, this.bodies, 1024, f.poses, f.slots * 16, g.RGBA, g.FLOAT);
    if (fresh || first) { if (f.pieceTop) this.rows(5, this.pieces, 1024, this.own(f.pieces), f.pieceTop * 4, g.RGBA_INTEGER, g.UNSIGNED_INT); if (f.chipN) { g.bindBuffer(g.ARRAY_BUFFER, this.chips.b); g.bufferData(g.ARRAY_BUFFER, this.own(f.chips), g.STREAM_DRAW); } }
    g.bindBuffer(g.UNIFORM_BUFFER, this.lights); g.bufferSubData(g.UNIFORM_BUFFER, 0, this.own(f.lights)); g.bindBufferBase(g.UNIFORM_BUFFER, 4, this.lights); this.bind(3, this.noise);
    g.enable(g.DEPTH_TEST); g.disable(g.BLEND); g.disable(g.CULL_FACE); g.depthMask(true); g.viewport(0, 0, SHADOW, SHADOW);
    for (let i = 0; i < 3; i++) {
      // The two wide shadow pictures change little from one frame to the next, so they take turns.
      if (!first && i && (this.frame + i) % this.shadows) continue; const r = REACH[i], t = 2 * r / SHADOW; this.texel[i] = t; let mid = i === 2 ? [0, 0, 0] : [cam.eye[0] + cam.fwd[0] * r * .62, 0, cam.eye[2] + cam.fwd[2] * r * .62];
      const x = V.norm(V.cross([0, 1, 0], SUN)), y = V.cross(SUN, x); mid = V.add(V.add(V.mul(x, Math.floor(V.dot(mid, x) / t) * t), V.mul(y, Math.floor(V.dot(mid, y) / t) * t)), V.mul(SUN, V.dot(mid, SUN))); this.sh[i] = mat(ortho(2 * r, 2 * r, 10, 320), look(V.add(mid, V.mul(SUN, 160)), mid, [0, 1, 0]));
      this.common(this.meshSh, cam, alpha, time, 0); g.uniformMatrix4fv(this.meshSh.loc.uLight, false, this.sh[i]); g.bindFramebuffer(g.FRAMEBUFFER, this.shFbo[i]); g.clear(g.DEPTH_BUFFER_BIT); g.bindVertexArray(this.meshVao); g.drawArrays(g.TRIANGLES, 0, f.vertTop);
    }
    g.bindFramebuffer(g.FRAMEBUFFER, this.msFbo); g.viewport(0, 0, w, h); g.clear(g.DEPTH_BUFFER_BIT); g.disable(g.DEPTH_TEST); this.common(this.sky, cam, alpha, time, 0); g.uniform1f(this.sky.loc.uAspect, w / h); g.uniform1f(this.sky.loc.uTan, Math.tan(cam.fov / 2)); this.full(); g.enable(g.DEPTH_TEST);
    this.bind(0, this.shTex, 1); this.bind(1, this.alb, 1); this.bind(2, this.nrm, 1); this.bind(6, this.rgh, 1); const m = this.meshProgram; this.common(m, cam, alpha, time, f.lightN); g.uniform1f(m.loc.uGlass, 0); g.uniform4fv(m.loc.uAvg, this.avg); g.bindVertexArray(this.meshVao); g.drawArrays(g.TRIANGLES, 0, f.vertTop);
    if (f.chipN) { this.common(this.chip, cam, alpha, time, f.lightN); g.bindVertexArray(this.chips.a); g.drawArraysInstanced(g.TRIANGLES, 0, 24, f.chipN); }
    this.common(this.ground, cam, alpha, time, f.lightN); g.uniform4fv(this.ground.loc.uScorch, this.own(f.scorch)); g.bindVertexArray(this.empty); g.drawArrays(g.TRIANGLE_STRIP, 0, 4);
    g.enable(g.BLEND); g.blendFunc(g.ONE, g.ONE_MINUS_SRC_ALPHA); g.depthMask(false); g.useProgram(m.p); g.uniform1f(m.loc.uGlass, 1); g.bindVertexArray(this.meshVao); g.drawArrays(g.TRIANGLES, 0, f.vertTop); g.depthMask(true); g.disable(g.BLEND);
    g.bindFramebuffer(g.READ_FRAMEBUFFER, this.msFbo); g.bindFramebuffer(g.DRAW_FRAMEBUFFER, this.hdrFbo); g.blitFramebuffer(0, 0, w, h, 0, 0, w, h, g.COLOR_BUFFER_BIT | g.DEPTH_BUFFER_BIT, g.NEAREST); g.disable(g.DEPTH_TEST);
    const k = .5 / Math.tan(cam.fov / 2); g.bindFramebuffer(g.FRAMEBUFFER, this.aoFbo); g.useProgram(this.ao.p); this.bind(0, null, 1); this.bind(0, this.depth); g.uniform2f(this.ao.loc.uNF, NEAR, FAR); g.uniform2f(this.ao.loc.uScale, k * h / w, k); this.full();
    g.bindFramebuffer(g.FRAMEBUFFER, this.partFbo); g.enable(g.BLEND); g.blendFunc(g.DST_COLOR, g.ZERO); g.useProgram(this.aoMul.p); this.bind(0, this.aoTex); this.full();
    if (f.partN) {
      // Smoke has to be painted from far to near.
      const n = f.partN, p = f.parts; this.keys ??= new Float64Array(16384); this.sorted ??= new Float32Array(16384 * 16); const e = V.dot(cam.eye, cam.fwd); for (let i = 0; i < n; i++) this.keys[i] = -Math.round((p[i * 16] * cam.fwd[0] + p[i * 16 + 1] * cam.fwd[1] + p[i * 16 + 2] * cam.fwd[2] - e + 2000) * 1000) * 16384 + i; const s = this.keys.subarray(0, n).sort(); for (let i = 0; i < n; i++) { const j = ((s[i] % 16384) + 16384) % 16384 * 16; for (let c = 0; c < 16; c++) this.sorted[i * 16 + c] = p[j + c]; }
      g.bindBuffer(g.ARRAY_BUFFER, this.parts.b); g.bufferData(g.ARRAY_BUFFER, this.sorted, g.STREAM_DRAW, 0, n * 16); g.blendFunc(g.ONE, g.ONE_MINUS_SRC_ALPHA); this.common(this.part, cam, alpha, time, f.lightN); g.uniform2f(this.part.loc.uNF, NEAR, FAR); g.uniform1f(this.part.loc.uDtA, (1 - alpha) / 60); this.bind(0, this.shTex, 1); this.bind(1, null, 1); this.bind(1, this.depth); g.bindVertexArray(this.parts.a); g.drawArraysInstanced(g.TRIANGLE_STRIP, 0, 4, n);
    }
    g.disable(g.BLEND); g.useProgram(this.down.p); for (let i = 0; i < BLOOM; i++) { g.bindFramebuffer(g.FRAMEBUFFER, this.bloomFbo[i]); g.viewport(0, 0, Math.max(1, w >> i + 1), Math.max(1, h >> i + 1)); this.bind(0, i ? this.bloom[i - 1] : this.hdr); g.uniform1f(this.down.loc.uFirst, i ? 0 : 1); this.full(); }
    g.useProgram(this.up.p); g.enable(g.BLEND); g.blendFunc(g.ONE, g.ONE); for (let i = BLOOM - 1; i > 0; i--) { g.bindFramebuffer(g.FRAMEBUFFER, this.bloomFbo[i - 1]); g.viewport(0, 0, Math.max(1, w >> i), Math.max(1, h >> i)); this.bind(0, this.bloom[i]); this.full(); } g.disable(g.BLEND);
    g.bindFramebuffer(g.FRAMEBUFFER, null); g.viewport(0, 0, g.drawingBufferWidth, g.drawingBufferHeight); g.useProgram(this.final.p); this.bind(0, this.hdr); this.bind(2, null, 1); this.bind(2, this.bloom[0]); g.uniform1f(this.final.loc.uDim, dim); g.uniform1f(this.final.loc.uSlow, slow); g.uniform1f(this.final.loc.uTime, time % 10); this.full(); g.bindVertexArray(null);
  }
  check(where) { const e = this.g.getError(); if (e && (this.said = (this.said ?? 0) + 1) < 8) console.error(`WebGL error 0x${e.toString(16)} at ${where}`); }
}
