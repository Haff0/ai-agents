'use strict';
// Proxy HTTP CONNECT lọc theo domain (allowlist) cho sandbox plan 012.
//
// Chạy làm sidecar trong mạng Docker --internal: container sandbox không có đường ra ngoài trừ qua proxy này,
// nên CLI bỏ qua biến HTTPS_PROXY cũng không ra được mạng. Chỉ dùng module có sẵn của Node (không phụ thuộc gói ngoài).
//
// Môi trường:
//   ALLOWED_DOMAINS   danh sách domain phân tách bằng dấu phẩy; "*.example.com" khớp mọi subdomain (không khớp apex)
//   ALLOWED_PORTS     cổng đích cho phép, mặc định "443"
//   PROXY_PORT        cổng lắng nghe, mặc định 3128
//   PROXY_HOST        địa chỉ lắng nghe, mặc định 0.0.0.0
//   MAX_CONNECTIONS   số kết nối đồng thời tối đa, mặc định 256
//   IDLE_TIMEOUT_MS   timeout không hoạt động của một tunnel, mặc định 300000
//   TEST_ALLOW_LOOPBACK_UPSTREAM=1  CHỈ cho test: cho phép đích phân giải ra loopback (không bao giờ đặt trong production)
//
// Mỗi sự kiện là một dòng JSON trên stdout: ready | allowed | blocked. Worker đọc `docker logs` để ghi nhận các kết nối bị chặn.

const http = require('http');
const net = require('net');
const dns = require('dns');

const allowed = (process.env.ALLOWED_DOMAINS || '')
  .split(',')
  .map((s) => s.trim().toLowerCase())
  .filter(Boolean);
const allowedPorts = (process.env.ALLOWED_PORTS || '443')
  .split(',')
  .map((s) => Number(s.trim()))
  .filter((n) => Number.isInteger(n) && n > 0 && n < 65536);
const listenPort = Number(process.env.PROXY_PORT || 3128);
const listenHost = process.env.PROXY_HOST || '0.0.0.0';
const maxConnections = Number(process.env.MAX_CONNECTIONS || 256);
const idleTimeoutMs = Number(process.env.IDLE_TIMEOUT_MS || 300000);
const allowLoopback = process.env.TEST_ALLOW_LOOPBACK_UPSTREAM === '1';

function log(event) {
  process.stdout.write(JSON.stringify({ ts: new Date().toISOString(), ...event }) + '\n');
}

function hostAllowed(host) {
  const h = host.toLowerCase().replace(/\.$/, '');
  return allowed.some((pattern) => {
    if (pattern.startsWith('*.')) {
      const suffix = pattern.slice(1); // ".example.com"
      return h.length > suffix.length && h.endsWith(suffix);
    }
    return h === pattern;
  });
}

function isPrivateAddress(address) {
  if (net.isIPv4(address)) {
    const [a, b] = address.split('.').map(Number);
    return (
      a === 0 ||
      a === 10 ||
      a === 127 ||
      (a === 100 && b >= 64 && b <= 127) ||
      (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && b === 168) ||
      a >= 224
    );
  }
  if (net.isIPv6(address)) {
    const lower = address.toLowerCase();
    if (lower === '::1' || lower === '::') return true;
    if (lower.startsWith('fc') || lower.startsWith('fd')) return true; // fc00::/7
    if (lower.startsWith('fe8') || lower.startsWith('fe9') || lower.startsWith('fea') || lower.startsWith('feb')) return true; // fe80::/10
    const mapped = lower.match(/^::ffff:(\d+\.\d+\.\d+\.\d+)$/);
    if (mapped) return isPrivateAddress(mapped[1]);
    return false;
  }
  return true;
}

function parseAuthority(authority) {
  // host:port hoặc [v6]:port
  const m = /^\[([^\]]+)\]:(\d+)$/.exec(authority) || /^([^:]+):(\d+)$/.exec(authority);
  if (!m) return null;
  return { host: m[1], port: Number(m[2]) };
}

function deny(socket, status, text, event) {
  log({ event: 'blocked', ...event });
  try {
    socket.end(`HTTP/1.1 ${status} ${text}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n`);
  } catch (_) {
    socket.destroy();
  }
}

let active = 0;
const server = http.createServer((req, res) => {
  // HTTP thường (không CONNECT): không hỗ trợ — API của nhà cung cấp AI dùng HTTPS.
  log({ event: 'blocked', host: (req.headers.host || '').split(':')[0], port: 80, reason: 'plain-http-not-supported' });
  res.writeHead(403, { Connection: 'close', 'Content-Length': '0' });
  res.end();
});

server.on('connect', (req, clientSocket, head) => {
  const target = parseAuthority(req.url || '');
  if (!target) {
    return deny(clientSocket, 400, 'Bad Request', { host: String(req.url), port: 0, reason: 'bad-authority' });
  }
  const { host, port } = target;

  if (!hostAllowed(host)) {
    return deny(clientSocket, 403, 'Forbidden', { host, port, reason: 'not-allowlisted' });
  }
  if (!allowedPorts.includes(port)) {
    return deny(clientSocket, 403, 'Forbidden', { host, port, reason: 'port-not-allowed' });
  }
  if (active >= maxConnections) {
    return deny(clientSocket, 503, 'Service Unavailable', { host, port, reason: 'too-many-connections' });
  }

  dns.lookup(host, { verbatim: true }, (err, address) => {
    if (err) {
      return deny(clientSocket, 502, 'Bad Gateway', { host, port, reason: 'dns-failed' });
    }
    // Chặn SSRF: domain nằm trong allowlist nhưng trỏ về địa chỉ nội bộ vẫn bị từ chối.
    if (isPrivateAddress(address) && !(allowLoopback && (address === '127.0.0.1' || address === '::1'))) {
      return deny(clientSocket, 403, 'Forbidden', { host, port, reason: 'private-address' });
    }

    active += 1;
    let established = false;
    const upstream = net.connect({ host: address, port }, () => {
      established = true;
      log({ event: 'allowed', host, port });
      clientSocket.write('HTTP/1.1 200 Connection Established\r\n\r\n');
      if (head && head.length) upstream.write(head);
      upstream.pipe(clientSocket);
      clientSocket.pipe(upstream);
    });
    let closed = false;
    const finish = () => {
      if (closed) return;
      closed = true;
      active -= 1;
      upstream.destroy();
      clientSocket.destroy();
    };
    upstream.setTimeout(idleTimeoutMs, finish);
    clientSocket.setTimeout(idleTimeoutMs, finish);
    upstream.on('error', () => {
      if (!established && clientSocket.writable) {
        log({ event: 'blocked', host, port, reason: 'upstream-connect-failed' });
        try {
          clientSocket.write('HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n');
        } catch (_) {
          // client đã đóng
        }
      }
      finish();
    });
    upstream.on('close', finish);
    clientSocket.on('error', finish);
    clientSocket.on('close', finish);
  });
});

server.on('clientError', (_err, socket) => {
  socket.destroy();
});

if (require.main === module) {
  server.listen(listenPort, listenHost, () => {
    log({ event: 'ready', host: listenHost, port: listenPort, allowed, allowedPorts });
  });

  for (const signal of ['SIGTERM', 'SIGINT']) {
    process.on(signal, () => server.close(() => process.exit(0)));
  }
}

// Cho test đơn vị (require() không khởi động server).
module.exports = { hostAllowed, isPrivateAddress, parseAuthority };
