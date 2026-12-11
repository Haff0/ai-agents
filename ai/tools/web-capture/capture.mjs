// Drive the installed Microsoft Edge with Playwright and record API calls that fail.
// Usage: see README.md in this folder. Output goes under <workspace>/.ai-run/web-capture/ (gitignored).
import { chromium } from 'playwright-core';
import { mkdirSync, appendFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const SECRET_HEADERS = new Set(['authorization', 'cookie', 'set-cookie', 'x-api-key', 'x-xsrf-token', 'x-csrf-token']);
const API_TYPES = new Set(['xhr', 'fetch']);
const BODY_LIMIT = 20000;

const workspaceRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
const runRoot = join(workspaceRoot, '.ai-run', 'web-capture');

function parseArgs(argv) {
  const opts = { mode: 'manual', profile: 'default', headless: false, all: false, timeoutMin: 15, settleMs: 3000 };
  for (let i = 0; i < argv.length; i++) {
    const key = argv[i];
    const next = () => argv[++i];
    switch (key) {
      case '--url': opts.url = next(); break;
      case '--mode': opts.mode = next(); break;
      case '--steps': opts.steps = next(); break;
      case '--profile': opts.profile = next(); break;
      case '--out': opts.out = next(); break;
      case '--match': opts.match = new RegExp(next(), 'i'); break;
      case '--all': opts.all = true; break;
      case '--headless': opts.headless = true; break;
      case '--timeout-min': opts.timeoutMin = Number(next()); break;
      case '--settle-ms': opts.settleMs = Number(next()); break;
      default: throw new Error(`Unknown argument: ${key}`);
    }
  }
  if (!opts.url) throw new Error('--url is required');
  if (!['login', 'manual', 'steps'].includes(opts.mode)) throw new Error('--mode must be login, manual or steps');
  if (opts.mode === 'steps' && !opts.steps) throw new Error('--mode steps needs --steps <file.mjs>');
  if (opts.mode !== 'steps' && opts.headless) throw new Error('--headless only works with --mode steps');
  return opts;
}

function redact(headers) {
  const out = {};
  for (const [name, value] of Object.entries(headers)) {
    out[name] = SECRET_HEADERS.has(name.toLowerCase()) ? '[redacted]' : value;
  }
  return out;
}

function clip(text) {
  if (text == null) return null;
  return text.length > BODY_LIMIT ? `${text.slice(0, BODY_LIMIT)}... [${text.length - BODY_LIMIT} more chars]` : text;
}

function timestamp() {
  return new Date().toISOString().replace(/[:.]/g, '-').slice(0, 19);
}

function createRecorder(outDir, opts) {
  const callsFile = join(outDir, 'calls.jsonl');
  const consoleFile = join(outDir, 'console.jsonl');
  const pending = new Set();
  const stats = { recorded: 0, failed: 0 };

  const wanted = (request) => API_TYPES.has(request.resourceType()) && (!opts.match || opts.match.test(request.url()));

  const write = (record) => {
    appendFileSync(callsFile, `${JSON.stringify(record)}\n`);
    stats.recorded++;
    if (record.failed) {
      stats.failed++;
      const preview = (record.responseBody ?? record.error ?? '').replace(/\s+/g, ' ').slice(0, 300);
      console.log(`[FAIL] ${record.status ?? 'ERR'} ${record.method} ${record.url}\n       ${preview}`);
    }
  };

  const onResponse = (response) => {
    const request = response.request();
    if (!wanted(request)) return;
    const failed = response.status() >= 400;
    if (!failed && !opts.all) return;
    const task = (async () => {
      let body = null;
      try { body = clip(await response.text()); } catch (e) { body = `[body unavailable: ${e.message}]`; }
      write({
        time: new Date().toISOString(),
        failed,
        method: request.method(),
        url: request.url(),
        status: response.status(),
        statusText: response.statusText(),
        requestHeaders: redact(await request.allHeaders().catch(() => request.headers())),
        requestBody: clip(request.postData()),
        responseHeaders: redact(await response.allHeaders().catch(() => response.headers())),
        responseBody: body,
        pageUrl: request.frame()?.page()?.url() ?? null,
      });
    })();
    pending.add(task);
    task.finally(() => pending.delete(task));
  };

  const onRequestFailed = (request) => {
    if (!wanted(request)) return;
    write({
      time: new Date().toISOString(),
      failed: true,
      method: request.method(),
      url: request.url(),
      status: null,
      error: request.failure()?.errorText ?? 'request failed',
      requestHeaders: redact(request.headers()),
      requestBody: clip(request.postData()),
    });
  };

  const attachPage = (page) => {
    page.on('console', (msg) => {
      if (msg.type() !== 'error') return;
      appendFileSync(consoleFile, `${JSON.stringify({ time: new Date().toISOString(), page: page.url(), text: msg.text() })}\n`);
    });
    page.on('pageerror', (err) => {
      appendFileSync(consoleFile, `${JSON.stringify({ time: new Date().toISOString(), page: page.url(), text: `pageerror: ${err.message}` })}\n`);
    });
  };

  return {
    attach(context) {
      context.on('response', onResponse);
      context.on('requestfailed', onRequestFailed);
      context.pages().forEach(attachPage);
      context.on('page', attachPage);
    },
    flush: () => Promise.allSettled([...pending]),
    stats,
  };
}

function waitForClose(context, minutes) {
  return new Promise((resolveWait) => {
    const timer = setTimeout(() => resolveWait('timeout'), minutes * 60000);
    context.on('close', () => { clearTimeout(timer); resolveWait('closed'); });
  });
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const profileDir = join(runRoot, 'profiles', opts.profile);
  const outDir = resolve(opts.out ?? join(runRoot, 'runs', timestamp()));
  mkdirSync(profileDir, { recursive: true });
  mkdirSync(outDir, { recursive: true });

  const context = await chromium.launchPersistentContext(profileDir, {
    channel: 'msedge',
    headless: opts.headless,
    viewport: opts.headless ? { width: 1600, height: 1000 } : null,
    args: opts.headless ? [] : ['--start-maximized'],
  });
  const recorder = createRecorder(outDir, opts);
  if (opts.mode !== 'login') recorder.attach(context);

  const page = context.pages()[0] ?? await context.newPage();
  await page.goto(opts.url, { waitUntil: 'domcontentloaded' });

  let outcome;
  if (opts.mode === 'steps') {
    const { default: steps } = await import(pathToFileURL(resolve(opts.steps)).href);
    try {
      await steps({ page, context, log: (m) => console.log(`[step] ${m}`) });
      outcome = 'steps done';
    } catch (e) {
      outcome = `steps failed: ${e.message}`;
      console.log(`[step] ERROR ${e.message}`);
    }
    await page.waitForTimeout(opts.settleMs);
    await page.screenshot({ path: join(outDir, 'final.png'), fullPage: true }).catch(() => {});
    await recorder.flush();
    await context.close();
  } else {
    console.log(opts.mode === 'login'
      ? 'Sign in in the Edge window, then close it. The session is saved in the profile.'
      : 'Reproduce the bug in the Edge window, then close it.');
    outcome = await waitForClose(context, opts.timeoutMin);
    await recorder.flush();
    if (outcome === 'timeout') await context.close().catch(() => {});
  }

  const summary = { mode: opts.mode, outcome, url: opts.url, outDir, ...recorder.stats };
  writeFileSync(join(outDir, 'summary.json'), JSON.stringify(summary, null, 2));
  console.log(JSON.stringify(summary));
}

main().catch((e) => {
  console.error(`web-capture error: ${e.message}`);
  process.exit(1);
});
