// Local test server: node serve.mjs <folder> <port> [plain]. Sends the headers that let a page use several cores, unless "plain".
import http from 'http'; import fs from 'fs'; import path from 'path';
const [dir, port, plain] = process.argv.slice(2); const T = { '.html': 'text/html', '.js': 'text/javascript', '.mjs': 'text/javascript', '.wasm': 'application/wasm', '.json': 'application/json', '.jpg': 'image/jpeg', '.png': 'image/png' };
http.createServer((q, r) => {
  if (q.method === 'POST') { let b = ''; q.on('data', d => b += d); q.on('end', () => { console.log(b); r.end(); }); return; }
  let f = path.join(dir, decodeURIComponent(q.url.split('?')[0])); if (f.endsWith(path.sep)) f += 'index.html'; const h = { 'Content-Type': T[path.extname(f)] ?? 'application/octet-stream', 'Cache-Control': 'no-store' };
  if (!plain) { h['Cross-Origin-Opener-Policy'] = 'same-origin'; h['Cross-Origin-Embedder-Policy'] = 'require-corp'; }
  if (!path.resolve(f).startsWith(path.resolve(dir)) || !fs.existsSync(f)) { r.writeHead(404); r.end(); return; } r.writeHead(200, h); fs.createReadStream(f).pipe(r);
}).listen(+port, '127.0.0.1');
