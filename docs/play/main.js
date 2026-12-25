// The browser side of Knockdown: reads mouse and keys, places the camera, writes the text on top and plays sounds. The world itself runs
// in C# (web/game/Web.cs); both share one block of memory. This follows src/App.cs, which does the same job for the Windows version.
import { Draw, V, camera } from './draw.js';

const $ = id => document.getElementById(id), view = $('view'), hud = $('hud'), x2 = hud.getContext('2d'), Q = new URLSearchParams(location.search), TEST = Q.has('test');
const clamp = (v, a, b) => Math.min(b, Math.max(a, v)), num = v => Math.round(v).toLocaleString('en-US'), money = v => '$' + num(v), clock = t => `${Math.floor(t / 60)}:${String(Math.floor(t) % 60).padStart(2, '0')}`, dirOf = (y, p) => [Math.cos(p) * Math.cos(y), Math.sin(p), Math.cos(p) * Math.sin(y)];
const WHITE = [246, 243, 236, 1], DIM = [190, 184, 172, 1], HOT = [255, 138, 42, 1], RED = [255, 84, 66, 1], GREEN = [140, 224, 120, 1], INK = [18, 16, 14, 1], fade = (c, a) => [c[0], c[1], c[2], c[3] * clamp(a, 0, 1)];

let api, buf, I, F, S = 0, about, draw, audio, front = 0, fr = null, epoch0 = 0, wantEpoch = 0, title = true, pause = false, slow = 1, slowNow = 1, info = Q.has('info'), yaw = 0, pitch = .02, sens = 1, lastLook = 0, swayX = 0, swayY = 0, left = false, right = false, clicked = false, mouse = [0, 0], shown = 0, fps = 60, cam, fov = 1.2, W = 1, H = 1, u = 1, savedFor = -1, scale = 1, soundAt = 0, began = 0, stopped = false, locked = false, relock = 0, note = '', free = false, refused = 0;
const keys = new Set(), best = (() => { try { return JSON.parse(localStorage.getItem('knockdown') ?? '{}'); } catch { return {}; } })(), store = () => { try { localStorage.setItem('knockdown', JSON.stringify(best)); } catch { } }; best.t ??= [0, 0, 0, 0, 0]; sens = best.sens ?? 1; let muted = best.muted ?? false;

// ---- memory shared with the game ----

function heap() { const b = api.localHeapViewU8().buffer; if (b !== buf || F.byteLength !== b.byteLength) { buf = b; I = new Int32Array(b); F = new Float32Array(b); } }
const s = i => (S >> 2) + i;
function send(kind, value = 0) { const n = I[s(8)]; const at = s(16 + (n & 31) * 2); I[at] = kind; I[at + 1] = value; Atomics.store(I, s(8), n + 1); }
function take() {
  let fresh = false; if (Atomics.load(I, s(100)) & 4) { front = Atomics.exchange(I, s(100), front) & 3; fresh = true; }
  const h = I[s(110 + front)] >> 2, f = fr = { h, slots: I[h + 8], pieceTop: I[h + 9], vertTop: I[h + 10], partN: I[h + 11], chipN: I[h + 12], lightN: I[h + 13], seq: I[h + 14], epoch: I[h + 15], job: I[h + 16], moving: I[h + 17], bodies: I[h + 18], broken: I[h + 19], count: I[h + 20], armed: I[h + 21], tool: I[h + 22] };
  const b = I[h + 23]; f.fly = !!(b & 1); f.won = !!(b & 2); f.lost = !!(b & 4); f.driving = !!(b & 8); f.canDrive = !!(b & 16); f.ammo = Array.from(I.subarray(h + 24, h + 29)); const v3 = i => [F[h + i], F[h + i + 1], F[h + i + 2]];
  Object.assign(f, { interval: F[h + 30], stepMs: F[h + 31], damage: F[h + 32], combo: F[h + 33], pos: v3(34), prev: v3(37), shake: F[h + 40], swing: F[h + 41], kick: F[h + 42], bob: F[h + 43], time: F[h + 44], left: F[h + 45], done: F[h + 46], endTime: F[h + 47], speed: F[h + 48], carSlot: I[h + 49], carFwd: v3(50), carVel: v3(53), rpm: F[h + 56], carHp: F[h + 57], camDist: F[h + 58], stamp: new Float64Array(buf, (h + 60) * 4, 1)[0] });
  const arr = (T, i, n) => new T(buf, I[h + i], n); f.pieces = arr(Uint32Array, 1, f.pieceTop * 4); f.parts = arr(Float32Array, 2, f.partN * 16); f.chips = arr(Float32Array, 3, f.chipN * 12); f.lights = arr(Float32Array, 4, 96); f.scorch = arr(Float32Array, 5, 192);
  poses ??= new Float32Array(1024 * 200 * 4); const n = Math.min(f.slots * 16, poses.length); poses.set(arr(Float32Array, 0, n)); f.poses = poses; meshes(f.seq); return fresh;
}
let poses;
function meshes(seq) {
  const list = I[s(103)] >> 2, end = Atomics.load(I, s(101)); let at = I[s(102)]; for (; at !== end; at++) {
    const e = list + (at & 4095) * 2; if (I[e + 1] - seq > 0) break; const b = I[e], h = b >> 2, n = I[h]; let p = b + 4 + n * 8, k = h + 1; for (let i = 0; i < n; i++, k += 2) { let start = I[k], len = I[k + 1], q = p; while (i + 1 < n && I[k + 2] === start + len) { len += I[k + 3]; i++; k += 2; } draw.mesh(start, new Uint8Array(buf, q, len * 20)); p += len * 20; }
  } Atomics.store(I, s(102), at);
}
const now = () => performance.now(); let zero = null; function age(stamp) { zero ??= Math.abs(performance.timeOrigin + now() - stamp) < Math.abs(now() - stamp) ? performance.timeOrigin : 0; return now() + zero - stamp; }

// ---- mouse and keys ----

const playing = () => !title && !pause && !stopped, loading = () => fr && fr.epoch !== wantEpoch || Atomics.load(I, s(106)) === 1;
async function lock(on) {
  if (TEST) { locked = on; return; } if (!on) { if (document.pointerLockElement) document.exitPointerLock(); return; }
  if (free) { locked = true; return; } let ok = false; for (const o of [{ unadjustedMovement: true }, undefined]) if (!ok) try { await view.requestPointerLock(o); ok = true; } catch { }
  // Browsers hold the mouse back for a second after Esc. One that keeps saying no is played without catching the mouse.
  if (ok) refused = 0; else if (++refused > 2) { free = locked = true; } else { setPause(true); note = 'Click once more: the browser holds the mouse back for a moment after Esc'; }
}
function setPause(on) { pause = on; note = ''; keys.clear(); left = right = false; I[s(0)] = on ? 1 : 0; lock(!on); }
function start(job) { title = pause = false; slow = 1; yaw = about.jobs[job].yaw; pitch = .02; left = right = false; savedFor = -1; shown = 0; I[s(0)] = I[s(1)] = 0; wantEpoch++; send(1, job); lock(true); audio?.wake(); }
function menu() { title = true; pause = false; slow = 1; I[s(0)] = 0; I[s(1)] = 1; wantEpoch++; send(1, 0); lock(false); }
function pick(t, dir = 0) { for (let i = 0; i < 5 && dir && !fr.ammo[t]; i++) t = (t + dir + 5) % 5; send(2, t); }
function look(dx, dy) { yaw += dx * .0021 * sens; pitch = clamp(pitch - dy * .0021 * sens, -1.5, 1.5); swayX = clamp(swayX - dx * .0004, -.05, .05); swayY = clamp(swayY + dy * .0004, -.05, .05); lastLook = now(); }
function key(k) {
  if (k === 'KeyM') { muted = best.muted = !muted; store(); } if (k === 'F3') info = !info; const d = /^(?:Digit|Numpad)([1-5])$/.exec(k)?.[1] - 1;
  if (title) { if (d >= 0) start(d); if (k === 'Enter') start(0); return; } if (k === 'Escape') { setPause(!pause); return; } if (loading()) return;
  if (pause) { if (k === 'Enter') setPause(false); if (k === 'KeyR') start(fr.job); if (k === 'Backspace') menu(); return; }
  if (d >= 0) pick(d); else if (k === 'KeyE') { send(3); if (!fr.driving && fr.canDrive) pitch = -.12; } else if (k === 'KeyQ') slow = slow < 1 ? 1 : .2; else if (k === 'KeyV') send(4); else if (k === 'KeyR') start(fr.job); else if (k === 'Enter' && fr.won) start((fr.job + 1) % about.jobs.length); else if (k === 'Enter' && fr.lost) start(fr.job);
}
function listen() {
  addEventListener('keydown', e => { if (e.metaKey || e.altKey || e.code === 'F11' || e.code === 'F12' || e.code === 'F5' || e.ctrlKey && !playing()) return; e.preventDefault(); keys.add(e.code); if (!e.repeat) key(e.code); }); addEventListener('keyup', e => keys.delete(e.code));
  addEventListener('pointermove', e => { mouse = [e.clientX * W / innerWidth, e.clientY * H / innerHeight]; }); document.addEventListener('mousemove', e => { if (locked && playing()) look(e.movementX, e.movementY); });
  addEventListener('mousedown', e => { mouse = [e.clientX * W / innerWidth, e.clientY * H / innerHeight]; audio?.wake(); if (e.button === 0) { if (!playing()) clicked = true; left = playing(); } if (e.button === 2) right = playing(); }); addEventListener('mouseup', e => { if (e.button === 0) left = false; if (e.button === 2) right = false; }); addEventListener('contextmenu', e => e.preventDefault());
  addEventListener('wheel', e => { e.preventDefault(); if (playing() && e.deltaY && now() - relock > 70) { relock = now(); pick((fr.tool + Math.sign(e.deltaY) + 5) % 5, Math.sign(e.deltaY)); } }, { passive: false });
  document.addEventListener('pointerlockchange', () => { locked = document.pointerLockElement === view; if (!locked && playing()) { pause = true; keys.clear(); left = right = false; I[s(0)] = 1; } });
  addEventListener('blur', () => { if (playing() && !TEST) setPause(true); else keys.clear(); }); document.addEventListener('visibilitychange', () => { if (document.hidden) { if (playing()) setPause(true); else I[s(0)] = 1; } else if (title) I[s(0)] = 0; });
}
function feed(dt) {
  const on = playing() && !loading(), A = (...k) => k.some(c => keys.has(c)) ? 1 : 0;
  if (fr.driving && now() - lastLook > 1200 && V.len(fr.carVel) > 2.5) { let d = (Math.atan2(fr.carFwd[2], fr.carFwd[0]) - yaw) % (2 * Math.PI); if (d > Math.PI) d -= 2 * Math.PI; if (d < -Math.PI) d += 2 * Math.PI; yaw += d * (1 - Math.exp(-dt * 2.6)); pitch += (-.12 - pitch) * (1 - Math.exp(-dt * 1.5)); }
  F[s(2)] = slow; F[s(5)] = yaw; F[s(6)] = pitch; F[s(3)] = on ? A('KeyD', 'ArrowRight') - A('KeyA', 'ArrowLeft') : 0; F[s(4)] = on ? A('KeyW', 'ArrowUp') - A('KeyS', 'ArrowDown') : 0; I[s(7)] = on ? A('Space') | A('ShiftLeft', 'ShiftRight') << 1 | (left ? 4 : 0) | (right ? 8 : 0) | A('KeyC', 'ControlLeft') << 4 : 0;
}

// ---- sound ----

class Audio {
  constructor() {
    const c = this.c = new AudioContext(), m = this.m = c.createGain(); m.connect(c.destination); this.last = {}; this.voices = [];
    const take = ([p, n]) => { const b = c.createBuffer(1, n, 44100); b.getChannelData(0).set(new Float32Array(buf, p, n)); return b; }; this.bank = about.bank.map(k => ({ ...k, b: k.b.map(take) }));
    const loop = d => { const s = c.createBufferSource(), g = c.createGain(); s.buffer = take(d); s.loop = true; g.gain.value = 0; s.connect(g).connect(m); s.start(); return { s, g: g.gain, p: s.playbackRate }; }; this.rumble = loop(about.rumble); this.wind = loop(about.wind); this.engine = loop(about.engine); this.rg = this.eg = 0; this.ep = 1;
  }
  wake() { if (this.c.state !== 'running') this.c.resume(); }
  play(id, at, gain, pitch, slow) {
    const t = this.c.currentTime, k = this.bank[id]; if (muted || !k || this.c.state !== 'running' || t - (this.last[id] ?? -1) < (id < 2 ? .035 : .045)) return; const d = V.sub(at, cam.eye), dist = V.len(d), heard = gain * k.gain * k.ref / Math.max(k.ref, dist); if (heard < .012) return;
    // When every voice is busy the quietest one gives way.
    this.voices = this.voices.filter(v => v.until > t); if (this.voices.length >= 40) { const q = this.voices.reduce((a, b) => a.loud < b.loud ? a : b); if (q.loud > heard) return; q.s.stop(); this.voices.splice(this.voices.indexOf(q), 1); }
    this.last[id] = t; const s = this.c.createBufferSource(), g = this.c.createGain(), p = this.c.createStereoPanner(), rate = clamp(pitch * slow, .2, 2.5); s.buffer = k.b[Math.random() * k.b.length | 0]; s.playbackRate.value = rate; g.gain.value = Math.min(1, gain * k.gain) * k.ref / Math.max(k.ref, dist); p.pan.value = dist < .5 ? 0 : V.dot(d, cam.right) / dist * .8; s.connect(g).connect(p).connect(this.m); s.start(); this.voices.push({ s, loud: heard, until: t + k.len / rate });
  }
  loops(f, slow, quiet) {
    const want = muted || quiet ? 0 : Math.min(1, Math.sqrt(Math.max(0, f.moving - 40) / 1800)) * .5; this.rg += (want - this.rg) * (want > this.rg ? .1 : .03); this.rumble.g.value = this.rg; this.rumble.p.value = slow; this.wind.g.value = muted ? 0 : .1;
    this.eg += ((muted || quiet || !f.driving ? 0 : .16 + (keys.has('KeyW') ? .16 : 0)) - this.eg) * .15; this.ep += (clamp(f.rpm / 2300, .45, 2.6) - this.ep) * .2; this.engine.g.value = this.eg; this.engine.p.value = this.ep * slow;
  }
}
function sounds() {
  const end = Atomics.load(I, s(104)), at = I[s(105)] >> 2; if (end - soundAt > 200) soundAt = end - 60; for (; soundAt !== end; soundAt++) { const p = at + (soundAt & 255) * 6; if (audio) audio.play(F[p], [F[p + 1], F[p + 2], F[p + 3]], F[p + 4] * (title ? .4 : 1), F[p + 5], .35 + .65 * slowNow); } audio?.loops(fr, .4 + .6 * slowNow, pause || title);
}

// ---- camera and hands ----

function aim(f, alpha, t, dt) {
  let want = 1.18, eye, fwd, roll = 0, fv; if (title) { const a = t * .045 + .9; eye = [Math.cos(a) * 58 + 2, 17 + 5 * Math.sin(t * .11), Math.sin(a) * 52]; fwd = V.norm(V.sub([3, 6, 0], eye)); fv = .95; }
  else if (f.driving && f.carSlot >= 0) { fwd = dirOf(yaw, pitch); eye = V.sub(V.add(V.lerp(f.prev, f.pos, alpha), [0, 1.8, 0]), V.mul(fwd, f.camDist)); eye[1] = Math.max(.35, eye[1]); want = 1.12 + Math.min(.25, V.len(f.carVel) * .007); }
  else { fwd = dirOf(yaw, pitch); eye = V.add(V.lerp(f.prev, f.pos, alpha), [0, 1.68 + (f.fly ? 0 : Math.sin(f.bob * 3) * .035), 0]); roll = Math.sin(f.bob * 1.5) * .003; if (keys.has('ShiftLeft') && keys.has('KeyW')) want += .07; }
  if (!title) { fov += (want - fov) * (1 - Math.exp(-dt * 7)); fv = fov; } const k = f.shake * (title ? .2 : 1), q = t * 27, n = Math.sin; fwd = V.norm(V.add(fwd, V.mul([n(q * 1.1) + n(q * 2.3), n(q * 1.7 + 1) + n(q * 2.9), n(q * 1.3 + 2)], k * .012))); cam = camera(eye, fwd, roll + n(q * 1.9) * k * .015, fv, W / H);
}
const qmul = (a, b) => [a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1], a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0], a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3], a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2]];
function qaxes(x, y, z) { // the turn that takes the plain axes to these three
  const t = x[0] + y[1] + z[2]; if (t > 0) { const s = Math.sqrt(t + 1) * 2; return [(y[2] - z[1]) / s, (z[0] - x[2]) / s, (x[1] - y[0]) / s, s / 4]; } if (x[0] > y[1] && x[0] > z[2]) { const s = Math.sqrt(1 + x[0] - y[1] - z[2]) * 2; return [s / 4, (y[0] + x[1]) / s, (z[0] + x[2]) / s, (y[2] - z[1]) / s]; }
  if (y[1] > z[2]) { const s = Math.sqrt(1 + y[1] - x[0] - z[2]) * 2; return [(y[0] + x[1]) / s, s / 4, (z[1] + y[2]) / s, (z[0] - x[2]) / s]; } const s = Math.sqrt(1 + z[2] - x[0] - y[1]) * 2; return [(z[0] + x[2]) / s, (z[1] + y[2]) / s, s / 4, (x[1] - y[0]) / s];
}
function hands(f, dt) {
  swayX *= Math.exp(-dt * 9); swayY *= Math.exp(-dt * 9); const at = i => (about.hand + i) * 16; for (let i = 0; i < 5; i++) poses[at(i) + 1] = poses[at(i) + 9] = -500; if (title || f.driving) return; const c = cam, sin = Math.sin, b = f.fly ? 0 : f.bob, k = f.kick, o = [[.32, -.42, .62], [.25, -.27, .52], [.27, -.25, .72], [.25, -.29, .52], [.30, -.33, .85]][f.tool].slice();
  let p = swayY * 2, y = swayX * 2, r = 0; o[0] += sin(b * 1.5) * .012 + swayX; o[1] += -Math.abs(Math.cos(b * 1.5)) * .014 + swayY - Math.max(0, k - 1) * .4; if (f.tool === 1 || f.tool === 3) { o[2] -= Math.min(1, k) * .16; p += Math.min(1, k) * .16; } else if (f.tool) { o[2] += Math.min(1, k) * .12; p -= .35; y += .2; }
  if (!f.tool) { const t = f.swing + dt, hit = t >= .06 && t < .15 ? (t - .06) / .09 : 0, back = t >= .15 && t < .46 ? (t - .15) / .31 : t < .15 ? 0 : 1, a = t < .06 ? .35 * t / .06 : t < .15 ? .35 - 1.95 * hit * hit : -1.6 * (1 - back * back * (3 - 2 * back)), m = t < .46 ? sin(Math.min(1, t / .46) * 3.14) : 0; p += a - .12; r = .28; y += .3 - .28 * m; o[0] -= .16 * m; o[2] += t > .06 && t < .3 ? .12 : 0; }
  const q = qmul(qaxes(c.right, c.up, V.mul(c.fwd, -1)), qmul(qmul([0, sin(y / 2), 0, Math.cos(y / 2)], [sin(p / 2), 0, 0, Math.cos(p / 2)]), [0, 0, sin(r / 2), Math.cos(r / 2)])), e = V.add(V.add(V.add(c.eye, V.mul(c.right, o[0])), V.mul(c.up, o[1])), V.mul(c.fwd, o[2])), i = at(f.tool); poses.set([...e, 0, ...q, ...e, 0, ...q], i);
}

// ---- text and menus ----

// Everything is listed first and painted only when the list differs from last time, because painting text is slow.
let list = [], was = ''; const FONT = '"Bahnschrift","DIN Alternate","Avenir Next","Segoe UI",system-ui,sans-serif', BOLD = '"Arial Black","Avenir Next Heavy",system-ui,sans-serif', css = c => `rgba(${c[0]},${c[1]},${c[2]},${+c[3].toFixed(3)})`;
const rect = (x, y, w, h, c) => list.push(['r', Math.round(x), Math.round(y), Math.round(w), Math.round(h), css(c)]), dot = (x, y, r, c) => list.push(['c', x, y, r, css(c)]), text = (bold, size, x, y, c, t, align = 'left', plain) => list.push(['t', bold ? 1 : 0, Math.round(size * u), Math.round(x), Math.round(y), css(c), t, align, plain ? 0 : +(c[3] * .6).toFixed(2)]);
function paint() {
  const k = JSON.stringify(list) + W + H; if (k !== was) {
    was = k; x2.clearRect(0, 0, W, H); x2.textBaseline = 'alphabetic'; for (const e of list) {
      if (e[0] === 'r') { x2.fillStyle = e[5]; x2.fillRect(e[1], e[2], e[3], e[4]); } else if (e[0] === 'c') { x2.fillStyle = e[4]; x2.beginPath(); x2.arc(e[1], e[2], e[3], 0, 7); x2.fill(); } else if (e[0] === 'g') { const g = x2.createLinearGradient(0, 0, W * .62, 0); g.addColorStop(0, 'rgba(20,16,12,.82)'); g.addColorStop(1, 'rgba(20,16,12,0)'); x2.fillStyle = g; x2.fillRect(0, 0, W * .62, H); }
      else { const [, b, z, x, y, c, t, a, sh] = e; x2.font = `${b ? '900 ' : ''}${z * (b ? .74 : .84)}px ${b ? BOLD : FONT}`; x2.textAlign = a; const o = Math.max(1, z * .04), Y = y + z * .78; if (sh) { x2.fillStyle = `rgba(0,0,0,${sh})`; x2.fillText(t, x + o, Y + o); } x2.fillStyle = c; x2.fillText(t, x, Y); }
    }
  } list = []; clicked = false; hud.style.cursor = playing() ? 'none' : 'default';
}
function button(x, y, w, h, k, name, side, below = '') {
  const over = mouse[0] >= x && mouse[0] <= x + w && mouse[1] >= y && mouse[1] <= y + h, c = over ? INK : WHITE, d = over ? INK : DIM; rect(x, y, w, h, over ? HOT : [24, 21, 18, .73]); text(0, 24, x + 22 * u, y + h / 2 - 13 * u, d, k, 'left', over); text(1, 30, x + 60 * u, y + (below ? 9 * u : h / 2 - 17 * u), c, name, 'left', over); if (below) text(0, 22, x + 62 * u, y + 49 * u, d, below, 'left', over); text(0, 24, x + w - 22 * u, y + h / 2 - 13 * u, c, side, 'right', over); return over && clicked;
}
const help = t => text(0, 21, W / 2, H - 40 * u, [225, 220, 208, 1], t, 'center');
function overlay(f, dt) {
  if (title) return titlePage(); if (loading()) return text(1, 54, W / 2, H * .44, WHITE, 'Rebuilding the town', 'center'); if (pause) return pausePage(f); const job = about.jobs[f.job], x = 44 * u, r = W - 44 * u; shown += (f.damage - shown) * (1 - Math.exp(-dt * 7)); if (shown > f.damage || f.damage - shown < 1) shown = f.damage;
  text(0, 24, x, 34 * u, DIM, 'Damage'); text(1, 64, x - 2 * u, 52 * u, WHITE, money(shown)); if (f.combo > 4000) text(1, 30, x, 130 * u, HOT, '+' + money(f.combo));
  if (f.job > 0) {
    text(1, 30, W / 2, 28 * u, WHITE, job.goal, 'center'); const t = job.target ? f.done / job.percent : f.damage / job.money, bw = 420 * u, y = 78 * u; rect(W / 2 - bw / 2, y, bw, 12 * u, [20, 18, 16, .67]); rect(W / 2 - bw / 2, y, bw * clamp(t, 0, 1), 12 * u, t >= 1 ? GREEN : HOT);
    text(0, 24, W / 2, 98 * u, DIM, job.target ? `${Math.round(f.done * 100)}% down, ${Math.round(job.percent * 100)}% needed` : `${money(f.damage)} of ${money(job.money)}`, 'center'); if (job.seconds > 0) text(1, 54, W / 2, 128 * u, f.left < 10 ? RED : WHITE, clock(Math.ceil(f.left)), 'center');
  }
  if (slow < 1) text(1, 26, r, 34 * u, HOT, 'Slow motion', 'right'); if (f.fly && !f.driving) text(1, 26, r, 68 * u, WHITE, 'Flying', 'right');
  if (info) [`${Math.round(fps)} fps at ${draw.size[0]} x ${draw.size[1]}`, `${f.stepMs.toFixed(1)} ms physics step, ${about.cores} cores`, `${num(f.moving)} of ${num(f.bodies)} bodies moving`, `${num(f.count)} pieces`, `${num(f.broken)} joints broken`, `World speed ${Math.round(f.speed * 100)}%`].forEach((t, i) => text(0, 22, r, (110 + i * 28) * u, WHITE, t, 'right'));
  if (f.driving) { text(1, 72, r, H - 170 * u, WHITE, `${Math.round(Math.abs(V.dot(f.carVel, f.carFwd)) * 3.6)}`, 'right'); text(0, 24, r, H - 84 * u, DIM, 'km/h', 'right'); const hp = clamp(f.carHp / 100, 0, 1); rect(r - 200 * u, H - 48 * u, 200 * u, 8 * u, [20, 18, 16, .67]); rect(r - 200 * u, H - 48 * u, 200 * u * hp, 8 * u, hp < .3 ? RED : HOT); help('W A S D  drive     Space  handbrake     Right click  hop     E  get out'); }
  else {
    dot(W / 2, H / 2, 5 * u, [0, 0, 0, .43]); dot(W / 2, H / 2, 3 * u, WHITE); if (f.canDrive) text(1, 28, W / 2, H * .58, WHITE, 'E  drive', 'center'); if (f.tool === 2 && f.armed) text(1, 28, W / 2, H * .62, HOT, `Right click  blow ${f.armed} ${f.armed === 1 ? 'charge' : 'charges'}`, 'center'); const bw = 214 * u, gap = 8 * u, x0 = W / 2 - (bw * 5 + gap * 4) / 2, y = H - 112 * u;
    for (let i = 0; i < 5; i++) { const bx = x0 + i * (bw + gap), on = f.tool === i, none = !f.ammo[i], c = on ? INK : none ? fade(DIM, .5) : WHITE; rect(bx, y, bw, 54 * u, on ? HOT : [20, 18, 16, none ? .35 : .65]); text(0, 21, bx + 12 * u, y + 16 * u, fade(c, .75), `${i + 1}`, 'left', 1); text(0, 23, bx + 34 * u, y + 15 * u, c, about.tools[i], 'left', 1); if (f.ammo[i] >= 0) text(1, 22, bx + bw - 12 * u, y + 14 * u, c, `${f.ammo[i]}`, 'right', 1); }
    if (f.time < 45 || !f.job && f.time < 90) help('W A S D  walk     Shift  run     Q  slow motion     V  fly     E  drive     R  rebuild     Esc  menu');
  }
  if (f.won || f.lost) {
    if (f.won && savedFor !== f.epoch) { savedFor = f.epoch; if (!best.t[f.job] || f.time < best.t[f.job]) { best.t[f.job] = f.time; store(); } } const a = clamp(f.endTime * 3 - 1.5, 0, 1) * clamp(9 - f.endTime, f.lost ? 1 : 0, 1), y = H * .27; rect(0, y - 16 * u, W, 194 * u, [18, 16, 14, .8 * a]);
    text(1, 86, W / 2, y - 2 * u, fade(f.won ? HOT : RED, a), f.won ? 'Demolished' : 'Out of time', 'center'); text(0, 30, W / 2, y + 108 * u, fade(WHITE, a), f.won ? `${clock(f.time)}, ${money(f.damage)} of damage.   Enter  next job     R  again` : `${money(f.damage)} of ${money(job.money)}.   Enter  try again`, 'center');
  } else if ((f.job === 2 || f.job === 3) && !f.ammo[2] && !f.armed && f.moving < 30 && f.time > 8) text(1, 30, W / 2, H * .66, WHITE, 'Out of charges.   R  try again', 'center');
  if (!f.job && f.damage > best.t[0] + 1000) { best.t[0] = f.damage; best.dirty = 1; }
}
function pausePage(f) {
  if (best.dirty) { delete best.dirty; store(); } const w = 460 * u, x = W / 2 - w / 2, y = H * .3, h = 62 * u; text(1, 64, W / 2, H * .17, WHITE, 'Paused', 'center'); if (note) text(0, 24, W / 2, H * .25, HOT, note, 'center');
  if (button(x, y, w, h, '', 'Keep going', 'Enter')) setPause(false); if (button(x, y + 72 * u, w, h, '', 'Rebuild the town', 'R')) start(f.job); if (button(x, y + 144 * u, w, h, '', 'Choose a job', 'Backspace')) menu(); if (button(x, y + 216 * u, w, h, '', 'Mouse speed', `${Math.round(sens * 100)}%`)) { sens = best.sens = sens >= 1.99 ? .4 : sens + .2; store(); } if (button(x, y + 288 * u, w, h, '', 'Sound', muted ? 'Off' : 'On')) { muted = best.muted = !muted; store(); }
  text(0, 22, W / 2, y + 376 * u, WHITE, 'W A S D move    Shift run    Space jump    Left click use tool    Right click blow charges    Wheel or 1 to 5 change tool', 'center'); text(0, 22, W / 2, y + 408 * u, WHITE, 'E drive    Q slow motion    V fly, C down    F3 numbers', 'center');
}
function titlePage() {
  if (best.dirty) { delete best.dirty; store(); } const x = 84 * u; list.push(['g']); text(1, 118, x - 7 * u, 74 * u, WHITE, 'KNOCKDOWN'); text(0, 30, x, 216 * u, WHITE, 'Everything in this town comes apart.');
  about.jobs.forEach((j, i) => { const b = best.t[i]; if (button(x, (300 + i * 94) * u, 700 * u, 84 * u, `${i + 1}`, j.name, !b ? '' : i ? clock(b) : money(b), j.goal)) start(i); });
  text(0, 20, x, H - 88 * u, DIM, 'Built with BRUTAL, Copyright (c) 2024 Ahwoo Limited. Physics by Jolt. Surface photos from Poly Haven.'); text(0, 20, x, H - 58 * u, DIM, 'Click a job, or press 1 to 5.    M  sound'); if (loading()) text(0, 24, W - 44 * u, H - 62 * u, WHITE, 'Rebuilding the town', 'right');
}

// ---- every picture ----

let last = 0, slowFrames = 0, quickFrames = 0;
/** Pictures that take too long are drawn with fewer dots, and sharper again once there is time to spare. */
function sharpness(dt) {
  if (TEST && !Q.has('auto') || document.hidden || loading()) return; if (dt > 1 / 45) { slowFrames++; quickFrames = 0; } else { quickFrames++; if (slowFrames > 0) slowFrames -= .5; } if (slowFrames > 40 && scale > .45) { scale = Math.max(.45, scale * .85); slowFrames = 0; tried = now(); } else if (quickFrames > 1200 && scale < 1 && now() - tried > 30000) { scale = Math.min(1, scale / .92); quickFrames = 0; tried = now(); }
}
let tried = 0;
function frame() {
  if (stopped) return; requestAnimationFrame(frame); const t = now(), dt = clamp((t - last) / 1000, .0005, .1); last = t; api.pump?.(); heap(); const dpr = Math.min(devicePixelRatio || 1, 1.5); W = Math.max(8, Math.round(innerWidth * dpr)); H = Math.max(8, Math.round(innerHeight * dpr)); u = Math.min(H / 1000, W / 1250); if (hud.width !== W || hud.height !== H) { hud.width = W; hud.height = H; view.width = W; view.height = H; }
  sharpness(dt); fps += (1 / dt - fps) * .05; const fresh = take(), f = fr, alpha = clamp(age(f.stamp) / 1000 / Math.max(f.interval, .001), 0, 1); slowNow += (slow - slowNow) * (1 - Math.exp(-dt * 9)); const c = (t - began) / 1000; feed(dt); aim(f, alpha, c, dt); hands(f, dt); sounds(); draw.resize(Math.round(W * scale), Math.round(H * scale));
  let dim = clamp(c * 1.5, 0, 1); if (!title && loading()) dim *= .25; else if (pause) dim *= .45; draw.draw(cam, f, fresh, alpha, c, dim, clamp((1 - slowNow) * 1.25, 0, 1)); overlay(f, dt); paint(); if (window.onpicture) window.onpicture(t, dt, f);
}

export function fail(e) { stopped = true; console.error(e); const m = $('msg'); $('load').classList.remove('gone'); $('load').classList.add('bad'); m.textContent = `Knockdown stopped: ${e?.message ?? e}`; if (document.pointerLockElement) document.exitPointerLock(); }
export async function run(mt) {
  const bar = $('bar'), part = [0, 0], show = (i, v) => { part[i] = v; bar.style.width = `${Math.round((part[0] * .55 + part[1] * .35) * 100)}%`; }; const logo = now(); draw = new Draw(view); const art = draw.setup(new URL('./tex/', import.meta.url), v => show(1, v)); art.catch(() => { });
  const { dotnet } = await import(mt ? './mt/_framework/dotnet.js' : './st/_framework/dotnet.js'); let ready; const up = new Promise(r => ready = r); const args = Q.has('bench') ? ['bench'] : [];
  if (+Q.get('cores')) dotnet.withEnvironmentVariable('DOTNET_PROCESSOR_COUNT', (+Q.get('cores')).toString(16)); api = await dotnet.withModuleConfig({ onDownloadResourceProgress: (a, b) => show(0, b ? a / b : 0) }).withApplicationArguments(...args).create(); api.setModuleImports('page', { ready: (p, about) => ready([p, about]) }); const cfg = api.getConfig().mainAssemblyName; if (!mt) { const ex = await api.getAssemblyExports(cfg); api.pump = () => ex.Knockdown.Web.Pump(); }
  const main = api.runMain(cfg, args); main.then(c => { if (!args.length) fail(new Error(`the simulation ended (${c})`)); else console.log('EXIT'); }, fail); const [p, text] = await Promise.race([up, main.then(() => new Promise(() => { }))]); $('msg').textContent = 'Building the town'; await art; S = p; F = new Float32Array(0); heap(); about = JSON.parse(text); yaw = about.jobs[0].yaw; try { audio = new Audio(); } catch (e) { console.warn('No sound', e); } listen(); bar.style.width = '100%';
  // BRUTAL's licence asks for its logo before play: it stays up for at least a moment.
  await new Promise(r => setTimeout(r, Math.max(0, 2000 - (now() - logo)))); began = last = now(); $('load').classList.add('gone'); window.game = { start, menu, setPause, key, keys, look: (y, p) => { yaw = y; pitch = p; }, press: v => left = v, press2: v => right = v, get f() { return fr; }, get draw() { return draw; }, get heap() { return Math.round(buf.byteLength / 1048576); }, get cores() { return about.cores; }, get sound() { return audio?.c.state + " " + audio?.voices.length; }, get state() { return { title, pause, loading: loading(), fps, scale, W, H }; } }; requestAnimationFrame(frame);
}
