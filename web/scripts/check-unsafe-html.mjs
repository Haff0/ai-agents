// Chặn binding HTML thô trong template (inline và .html) — eslint không có rule template cho việc này.
// Plan 009: log/patch/summary do AI sinh phải hiển thị bằng interpolation {{ }} để Angular escape.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

// Tham số tuỳ chọn: thư mục cần quét (mặc định `src/`), dùng để tự kiểm script với file mẫu.
const root = process.argv[2] ?? new URL('../src/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');
const banned = [/\[\s*(innerHTML|outerHTML)\s*\]/i, /\bbypassSecurityTrust\w*/, /\binsertAdjacentHTML\b/];

function* files(dir) {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) yield* files(path);
    else if (/\.(ts|html)$/.test(name) && !name.endsWith('.spec.ts')) yield path;
  }
}

const hits = [];
for (const file of files(root)) {
  readFileSync(file, 'utf8')
    .split(/\r?\n/)
    .forEach((line, i) => {
      if (banned.some((re) => re.test(line))) hits.push(`${relative(root, file)}:${i + 1}: ${line.trim()}`);
    });
}

if (hits.length) {
  console.error('Unsafe HTML rendering is not allowed:\n' + hits.join('\n'));
  process.exit(1);
}
console.log('check-unsafe-html: no raw HTML bindings found.');
