// Compilers leave the full path of this folder in their output. This blanks it, at the same length, and refreshes the
// checksums the .NET loader keeps of each file. usage: node web/clean.mjs <_framework folder>
import fs from 'fs'; import path from 'path'; import { createHash } from 'crypto';
const dir = process.argv[2], root = path.resolve(import.meta.dirname, '..'), sum = b => 'sha256-' + createHash('sha256').update(b).digest('base64'), swaps = []; let files = 0;
const forms = [root, root.replaceAll('\\', '/'), root.replaceAll('\\', '\\\\')];
for (const f of fs.readdirSync(dir)) {
  const p = path.join(dir, f), b = fs.readFileSync(p), was = sum(b); let hit = false;
  for (const w of forms) for (let i = -1; (i = b.indexOf(w, i + 1)) >= 0;) { b.fill('.', i, i + w.length); hit = true; }
  if (hit) { fs.writeFileSync(p, b); swaps.push([was, sum(b)]); files++; }
}
const boot = path.join(dir, 'dotnet.js'); let s = fs.readFileSync(boot, 'utf8'), n = 0;
for (const [a, b] of swaps) if (s.includes(a)) { s = s.replaceAll(a, b); n++; }
fs.writeFileSync(boot, s); console.log(`cleaned ${files} files, ${n} checksums`);
