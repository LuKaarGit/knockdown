// Turns src/Shaders.cs into shaders the browser takes (WebGL 2). usage: node shaders.mjs <Shaders.cs> <out.js>
import fs from 'fs';
const src = fs.readFileSync(process.argv[2], 'utf8').replace(/\r\n/g, '\n'), all = {}; const re = /(?:public )?const string (\w+) = /g; let m;
while ((m = re.exec(src))) {
  let i = re.lastIndex, out = '';
  for (;;) {
    while (/[\s+]/.test(src[i])) i++; if (src[i] === ';') break;
    if (src.startsWith('"""', i)) { const e = src.indexOf('"""', i + 3), lines = src.slice(i + 3, e).split('\n').slice(1), pad = lines.pop().length; out += lines.map(l => l.slice(Math.min(pad, l.length - l.trimStart().length))).join('\n'); i = e + 3; }
    else if (src[i] === '"') { let e = i + 1; while (src[e] !== '"') e += src[e] === '\\' ? 2 : 1; out += JSON.parse(src.slice(i, e + 1)); i = e + 1; }
    else { const n = /^\w+/.exec(src.slice(i))[0]; if (!(n in all)) throw new Error('unknown part ' + n); out += all[n]; i += n.length; }
  }
  all[m[1]] = out; re.lastIndex = i;
}
const must = (s, a, b) => { if (!s.includes(a)) throw new Error('not found: ' + a.slice(0, 60)); return s.replaceAll(a, b); };
const web = {}, units = {};
for (const [k, v] of Object.entries(all)) {
  if (!v.startsWith('#version')) continue; let s = v; units[k] = {};
  s = s.replace(/layout\(binding = (\d+)\) uniform (\w+) (\w+)/g, (_, b, t, n) => { units[k][n] = +b; return `uniform ${t} ${n}`; }).replaceAll('layout(std140, binding = 4)', 'layout(std140)');
  s = s.replace(/^#version 430 core\n/, '#version 300 es\nprecision highp float; precision highp int; precision highp sampler2D; precision highp usampler2D; precision highp sampler2DArray; precision highp sampler2DArrayShadow;\n');
  if (s.includes('std430')) {
    // No storage buffers in a browser: bodies and pieces are read from two textures instead.
    s = s.replace(/layout\(std430, binding = 0\)[^;]*\{[^}]*\};/, '').replace(/layout\(std430, binding = 1\)[^;]*\{[^}]*\};/, 'uniform highp sampler2D uBodies; uniform highp usampler2D uPieces;\nPose poseOf(uint i) { ivec2 t = ivec2(int(i & 255u) * 4, int(i >> 8)); return Pose(texelFetch(uBodies, t, 0), texelFetch(uBodies, t + ivec2(1, 0), 0), texelFetch(uBodies, t + ivec2(2, 0), 0), texelFetch(uBodies, t + ivec2(3, 0), 0)); }\nPiece pieceOf(uint i) { uvec4 v = texelFetch(uPieces, ivec2(int(i & 1023u), int(i >> 10)), 0); return Piece(v.x, v.y, uintBitsToFloat(v.z), uintBitsToFloat(v.w)); }\n');
    s = must(must(s, 'pieces[id]', 'pieceOf(id)'), 'bodies[k.body]', 'poseOf(k.body)'); units[k].uBodies = 4; units[k].uPieces = 5;
  }
  if (s.includes('uAlb;')) { s = must(s, 'uniform sampler2DArray uAlb;', 'uniform sampler2DArray uAlb; uniform sampler2DArray uRgh;'); s = must(s, 'texture(uAlb, vec3(uv, layer))', 'vec4(texture(uAlb, vec3(uv, layer)).rgb, texture(uRgh, vec3(uv, layer)).r)'); units[k].uRgh = 6; }
  s = s.replaceAll('textureLod(uDepth, t, 0)', 'textureLod(uDepth, t, 0.0)').replaceAll('uv.x * 2 - 1', 'uv.x * 2.0 - 1.0').replaceAll('uv.y * 2 - 1', 'uv.y * 2.0 - 1.0'); web[k] = s;
}
fs.writeFileSync(process.argv[3], '// Made from src/Shaders.cs by web/shaders.mjs\nexport const code = ' + JSON.stringify(web, null, 1) + ';\nexport const units = ' + JSON.stringify(units) + ';\n');
