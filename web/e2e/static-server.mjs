// Server tĩnh cho e2e: phục vụ bản build production như nginx (SPA fallback, nonce CSP, header từ
// deploy/security-headers.conf). API được Playwright chặn và giả lập trong trình duyệt (page.route).
import { randomBytes } from 'node:crypto';
import { existsSync, readFileSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = fileURLToPath(new URL('.', import.meta.url));
const root = join(here, '..', 'dist', 'hrm-dashboard', 'browser');
const port = Number(process.env.PORT ?? 4310);
const headerLines = readFileSync(join(here, '..', 'deploy', 'security-headers.conf'), 'utf8')
  .split(/\r?\n/)
  .map((line) => /^add_header\s+(\S+)\s+"(.*)"\s+always;$/.exec(line.trim()))
  .filter(Boolean)
  .map(([, name, value]) => [name, value]);

const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.css': 'text/css', '.ico': 'image/x-icon', '.json': 'application/json' };

createServer((req, res) => {
  const url = new URL(req.url ?? '/', 'http://localhost');
  if (url.pathname.startsWith('/api/') || url.pathname.startsWith('/health')) {
    res.writeHead(502, { 'Content-Type': 'text/plain' }).end('API is not available in e2e; mock it with page.route.');
    return;
  }
  let file = normalize(join(root, decodeURIComponent(url.pathname)));
  if (!file.startsWith(root) || !existsSync(file) || statSync(file).isDirectory()) file = join(root, 'index.html');
  const isHtml = file.endsWith('.html');
  const nonce = randomBytes(16).toString('base64');
  const headers = { 'Content-Type': types[extname(file)] ?? 'application/octet-stream' };
  if (isHtml) {
    for (const [name, value] of headerLines) headers[name] = value.replaceAll('$request_id', nonce);
    headers['Cache-Control'] = 'no-store';
    res.writeHead(200, headers).end(readFileSync(file, 'utf8').replaceAll('__CSP_NONCE__', nonce));
  } else {
    headers['X-Content-Type-Options'] = 'nosniff';
    res.writeHead(200, headers).end(readFileSync(file));
  }
}).listen(port, () => console.log(`e2e static server on http://localhost:${port}`));
