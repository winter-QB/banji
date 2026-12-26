// ClassPilot远程中继（零依赖 Node 24）· 多教室房间隔离版
// 用途：教室ClassPilot主动长连本服务（WebSocket），手机通过 https://<域名>/banji/<room>/ 访问。
// 启动：node server.js --port=8090 [--token=<旧版单教室密钥>]
// 反代：tailscale funnel --bg --set-path=/banji http://127.0.0.1:8090
// 说明：
//   - /agent?token=...            旧版单教室模式（兼容已部署的 1.8.0 客户端）
//   - /<room>/agent?secret=...    多教室模式：每个班一个房间码 + 房间密钥，互不串
//   - /<room>/...                 手机访问该房间的ClassPilot
'use strict';

const http = require('http');
const crypto = require('crypto');
const fs = require('fs');

// 中继自身的文件指纹：/health 用它证明"线上跑的到底是哪份文件"。
// 部署方按 SHA256 校验后再覆盖，就不用猜了。
// 注意：这里**不设版本号** —— 版本由 ClassPilot 应用与发布流程统一管理，
// 中继不该再自造一个和应用版本混淆的号码。
const RELAY_STARTED_AT = Date.now();
const RELAY_SELF = (() => {
  try {
    const bytes = fs.readFileSync(__filename);
    return { sha: crypto.createHash('sha256').update(bytes).digest('hex'), bytes: bytes.length };
  } catch (e) {
    return { sha: null, bytes: null };
  }
})();

function arg(name, fallback) {
  const args = process.argv.slice(2);
  const found = args.find(a => a.startsWith('--' + name + '='));
  return found ? found.slice(name.length + 3) : fallback;
}
const PORT = parseInt(arg('port', process.env.CLASSPILOT_RELAY_PORT || '8090'), 10);
const BIND = arg('bind', process.env.CLASSPILOT_RELAY_BIND || '127.0.0.1');
const LEGACY_TOKEN = arg('token', process.env.CLASSPILOT_RELAY_TOKEN || '');
const MAX_ROOMS = parseInt(arg('max-rooms', process.env.CLASSPILOT_RELAY_MAX_ROOMS || '200'), 10);
// 等待主端通过 WebSocket 回包的超时；默认 25 秒，测试/特殊部署可用 --request-timeout-ms 调小（1000..120000）。
const REQUEST_TIMEOUT = (() => {
  const n = parseInt(arg('request-timeout-ms', process.env.CLASSPILOT_RELAY_REQUEST_TIMEOUT_MS || '25000'), 10);
  return Number.isFinite(n) ? Math.min(120000, Math.max(1000, n)) : 25000;
})();
// v1.15（R7）：请求体上限默认 8MB，可用 --max-body-mb=<1..64>（或环境变量 CLASSPILOT_RELAY_MAX_BODY_MB）调整。
// 客户端分块上传每块 400KB（base64 后约 534KB），远小于该上限；上限只用于防滥用，不是分块大小。
const MAX_BODY_MB = (() => {
  const n = parseInt(arg('max-body-mb', process.env.CLASSPILOT_RELAY_MAX_BODY_MB || '8'), 10);
  return Number.isFinite(n) ? Math.min(64, Math.max(1, n)) : 8;
})();
const MAX_BODY = MAX_BODY_MB * 1024 * 1024;
// WebSocket 文本帧里装的是 base64 后的正文（约 4/3 倍）+ JSON 包装，帧上限必须大于 MAX_BODY。
const MAX_WS_MESSAGE = Math.ceil(MAX_BODY / 3) * 4 + 512 * 1024;
// v1.15：房间占位期。agent 离线后仍保留房间的 secret 绑定，期间同名房间只有原 secret 能连；
// 只有占位期结束（默认 24 小时）房间被清理后，新 secret 才能重新认领同名房间。
// 防止“空房清理后别人用新 secret 抢占老师发出去的房间码/邀请链接”。
const ROOM_RESERVED_HOURS = (() => {
  const n = parseFloat(arg('room-reserve-hours', process.env.CLASSPILOT_RELAY_ROOM_RESERVE_HOURS || '24'));
  return Number.isFinite(n) && n > 0 ? Math.min(n, 24 * 30) : 24;
})();
const ROOM_RESERVED_MS = Math.round(ROOM_RESERVED_HOURS * 60 * 60 * 1000);

// v1.15：配对 / 错 secret 尝试限流（内存滑动窗口，按来源 IP）。
// 说明：6 位数字码只有 90 万种组合，必须靠限流 + 一次性短有效期防暴力猜测。
const AUTH_ATTEMPTS_PER_MINUTE = 10;
const AUTH_WINDOW_MS = 60 * 1000;
const pairAttempts = new Map();   // ip -> 最近一分钟配对 POST 时间戳
const wsAuthFailures = new Map(); // ip -> 最近一分钟 agent 认证失败时间戳

if (!LEGACY_TOKEN) {
  console.warn(new Date().toISOString(), '[classpilot-relay] 未配置 --token：旧版单教室模式将拒绝连接；多教室房间模式仍可用');
}

// room -> { secret, agent: WsConn|null, lastSeen, classpilotVersion }
const rooms = new Map();
let legacyAgent = null;
// ClassPilot在 hello 里上报的版本；旧版单教室模式单独存一份。
let legacyVersion = null;
let nextId = 1;
const pending = new Map();

function validRoom(id) {
  return typeof id === 'string' && /^[A-Za-z0-9]{4,16}$/.test(id);
}

function base64ToBuffer(s) { return Buffer.from(s || '', 'base64'); }

// 统一 JSON 错误响应（v1.15）：503/504/400/413/429/500 都返回 {ok:false,error:"..."}，
// 网页/远端客户端读到非 JSON 时也有兜底提示，不再只看到“网络响应异常”。
function sendJsonError(res, status, message, extraHeaders) {
  try {
    if (res.headersSent) { try { res.end(); } catch (e) {} return; }
    res.writeHead(status, Object.assign({
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'no-store'
    }, extraHeaders || {}));
    res.end(JSON.stringify({ ok: false, error: String(message || '请求失败') }));
  } catch (e) { /* 连接已断开：忽略 */ }
}

// 取来源 IP：中继在本机 127.0.0.1 上由 tailscale funnel 反代，真实客户端在 X-Forwarded-For 首跳。
// 仅用于内存限流与转发给主端标注，不写日志、不返回给公网。
function clientIpOf(req) {
  const xff = req && req.headers && req.headers['x-forwarded-for'];
  if (typeof xff === 'string' && xff.trim()) {
    const first = xff.split(',')[0].trim();
    if (/^[0-9a-fA-F:.]{2,45}$/.test(first)) return first;
  }
  const addr = (req && req.socket && req.socket.remoteAddress) || '';
  return addr.replace(/^::ffff:/, '') || 'unknown';
}

function rateLimitExceeded(map, key, limit, now) {
  const list = map.get(key);
  if (!list) return false;
  while (list.length && now - list[0] >= AUTH_WINDOW_MS) list.shift();
  if (!list.length) { map.delete(key); return false; }
  return list.length >= limit;
}

function recordRateLimit(map, key, now) {
  let list = map.get(key);
  if (!list) { list = []; map.set(key, list); }
  list.push(now);
  // 防止大量伪造 IP 使限流表无限增长：超过 5000 个键时清掉窗口外的旧键。
  if (map.size > 5000) {
    for (const [k, v] of map) {
      if (!v.length || now - v[v.length - 1] >= AUTH_WINDOW_MS) map.delete(k);
    }
  }
}

// v1.15（R6）：中继按白名单透传请求/响应头，绝不透传 hop-by-hop、Cookie(请求)、Content-Length 等。
const FORWARD_REQUEST_HEADERS = [
  'authorization', 'x-classpilot-token', 'content-type', 'accept', 'range',
  'if-range', 'if-none-match', 'if-modified-since', 'cache-control'
];
const FORWARD_RESPONSE_HEADERS = ['content-type', 'content-disposition', 'cache-control', 'set-cookie'];

function canonicalHeader(name) {
  return String(name).split('-').map(w => w ? w[0].toUpperCase() + w.slice(1) : w).join('-');
}

// 从 source 中按小写名挑出白名单头；响应头的 set-cookie 允许字符串数组（多条 Cookie）。
function pickHeaders(source, names) {
  const out = {};
  if (!source || typeof source !== 'object') return out;
  for (const name of names) {
    let value;
    if (Object.prototype.hasOwnProperty.call(source, name)) value = source[name];
    else {
      const found = Object.keys(source).find(k => k.toLowerCase() === name);
      if (found) value = source[found];
    }
    if (typeof value === 'string' && value) {
      out[name] = value.slice(0, 4096);
    } else if (Array.isArray(value) && name === 'set-cookie') {
      const list = value.filter(v => typeof v === 'string' && v).slice(0, 8).map(v => v.slice(0, 4096));
      if (list.length) out[name] = list;
    }
  }
  return out;
}

class WsConn {
  constructor(socket) {
    this.socket = socket;
    this.buffer = Buffer.alloc(0);
    this.fragments = [];
    this.fragmentsBytes = 0;
    this.fragmentOpcode = 0;
    this.closed = false;
    this.onText = null;
    this.onClose = null;
    this.alive = true;
    this.heartbeat = setInterval(() => {
      if (this.closed) return;
      if (!this.alive) { this.close(); return; }
      this.alive = false;
      this._sendFrame(0x9, Buffer.alloc(0));
    }, 30000);
    if (this.heartbeat.unref) this.heartbeat.unref();
    socket.setKeepAlive(true, 30000);
    socket.on('data', data => this._onData(data));
    socket.on('end', () => this._closed());
    socket.on('close', () => this._closed());
    socket.on('error', () => this._closed());
  }

  _closed() {
    if (this.closed) return;
    this.closed = true;
    if (this.heartbeat) { clearInterval(this.heartbeat); this.heartbeat = null; }
    try { this.socket.destroy(); } catch (e) { /* ignore */ }
    try { if (this.onClose) this.onClose(); } catch (e) { /* ignore */ }
  }

  _onData(data) {
    if (this.closed) return;
    this.alive = true;
    this.buffer = Buffer.concat([this.buffer, data]);
    while (true) {
      if (this.buffer.length < 2) return;
      const b0 = this.buffer[0], b1 = this.buffer[1];
      const fin = (b0 & 0x80) !== 0;
      const opcode = b0 & 0x0f;
      const masked = (b1 & 0x80) !== 0;
      let len = b1 & 0x7f;
      let offset = 2;
      if (len === 126) {
        if (this.buffer.length < 4) return;
        len = this.buffer.readUInt16BE(2);
        offset = 4;
      } else if (len === 127) {
        if (this.buffer.length < 10) return;
        const hi = this.buffer.readUInt32BE(2);
        const lo = this.buffer.readUInt32BE(6);
        len = hi * 0x100000000 + lo;
        offset = 10;
      }
      if (len > MAX_WS_MESSAGE) { this.close(); return; }
      const maskLen = masked ? 4 : 0;
      if (this.buffer.length < offset + maskLen + len) return;
      let payload = this.buffer.slice(offset + maskLen, offset + maskLen + len);
      if (masked) {
        const mask = this.buffer.slice(offset, offset + 4);
        const out = Buffer.allocUnsafe(len);
        for (let i = 0; i < len; i++) out[i] = payload[i] ^ mask[i & 3];
        payload = out;
      }
      this.buffer = this.buffer.slice(offset + maskLen + len);
      if (opcode === 0x8) { this.close(); return; }
      if (opcode === 0x9) { this._sendFrame(0xA, payload); continue; }
      if (opcode === 0xA) { this.alive = true; continue; }
      if (opcode === 0x1 || opcode === 0x2) {
        this.fragmentOpcode = opcode;
        this.fragments = [payload];
        this.fragmentsBytes = payload.length;
      } else if (opcode === 0x0) {
        // 分片消息累计也不能超过帧上限，避免用大量小分片绕过内存限制。
        this.fragmentsBytes += payload.length;
        if (this.fragmentsBytes > MAX_WS_MESSAGE) { this.close(); return; }
        this.fragments.push(payload);
      } else continue;
      if (!fin) continue;
      const text = Buffer.concat(this.fragments).toString('utf8');
      this.fragments = [];
      this.fragmentsBytes = 0;
      if (this.fragmentOpcode === 0x1 && this.onText) {
        try { this.onText(text); } catch (e) { console.error('[classpilot-relay] onText 错误', e); }
      }
    }
  }

  _sendFrame(opcode, payload) {
    if (this.closed || this.socket.destroyed) return;
    const data = Buffer.isBuffer(payload) ? payload : Buffer.from(String(payload), 'utf8');
    const len = data.length;
    let header;
    if (len < 126) { header = Buffer.alloc(2); header[1] = len; }
    else if (len < 65536) { header = Buffer.alloc(4); header[1] = 126; header.writeUInt16BE(len, 2); }
    else { header = Buffer.alloc(10); header[1] = 127; header.writeUInt32BE(0, 2); header.writeUInt32BE(len, 6); }
    header[0] = 0x80 | opcode;
    try { this.socket.write(Buffer.concat([header, data])); } catch (e) { this._closed(); }
  }

  sendText(text) { this._sendFrame(0x1, text); }

  close() {
    if (this.closed) return;
    try { this._sendFrame(0x8, Buffer.alloc(0)); } catch (e) { /* ignore */ }
    try { this.socket.end(); } catch (e) { /* ignore */ }
    this._closed();
  }
}

function acceptKey(key) {
  return crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
}

function sendJson(conn, obj) {
  if (!conn || conn.closed) return false;
  conn.sendText(JSON.stringify(obj));
  return true;
}

// 清理“占位期已过”的空房间；agent 在线期间永不清理。
// 注意：离线保留期内不删除房间，这样同名房间仍绑定原 secret，新 secret 会被 403 拒绝。
function cleanupRooms() {
  const now = Date.now();
  for (const [id, room] of rooms) {
    const offline = !room.agent || room.agent.closed;
    if (offline && now - room.lastSeen > ROOM_RESERVED_MS) rooms.delete(id);
  }
}

// secret 比较使用常量时间，避免通过网络时序逐字节猜测房间密钥。
function secretEquals(a, b) {
  const ba = Buffer.from(String(a || ''), 'utf8');
  const bb = Buffer.from(String(b || ''), 'utf8');
  if (ba.length !== bb.length) return false;
  try { return crypto.timingSafeEqual(ba, bb); } catch (e) { return false; }
}

function proxyToAgent(agent, requestPath, req, res) {
  if (!agent || agent.closed) {
    sendJsonError(res, 503, '该房间的ClassPilot尚未连接');
    return;
  }
  const chunks = [];
  let total = 0;
  let tooLarge = false;
  req.on('data', c => {
    total += c.length;
    if (total > MAX_BODY) {
      // 超过上限后不再缓存分片（内存有界），但继续把请求读完，好让客户端拿到 413 JSON。
      tooLarge = true;
      chunks.length = 0;
    } else if (!tooLarge) chunks.push(c);
  });
  req.on('end', () => {
    if (tooLarge) {
      sendJsonError(res, 413, `请求体过大（上限 ${Math.round(MAX_BODY / 1024 / 1024)} MB）`);
      return;
    }
    const id = nextId++;
    let finished = false;
    const timer = setTimeout(() => {
      if (finished) return;
      finished = true;
      pending.delete(id);
      sendJsonError(res, 504, 'ClassPilot响应超时');
    }, REQUEST_TIMEOUT);
    pending.set(id, msg => {
      if (finished) return;
      finished = true;
      clearTimeout(timer);
      pending.delete(id);
      const headers = { 'Cache-Control': 'no-store' };
      // v1.15：只回传白名单响应头（Content-Type/Content-Disposition/Cache-Control/Set-Cookie）。
      const picked = pickHeaders(msg.headers, FORWARD_RESPONSE_HEADERS);
      for (const name of FORWARD_RESPONSE_HEADERS) {
        if (!(name in picked)) continue;
        headers[canonicalHeader(name)] = picked[name];
      }
      // 兼容旧版 ClassPilot 只发 contentType 字段、没有 headers 对象的情况。
      if (!('Content-Type' in headers) && msg.contentType) headers['Content-Type'] = String(msg.contentType).slice(0, 200);
      const status = Number.isInteger(msg.status) && msg.status >= 100 && msg.status <= 599 ? msg.status : 502;
      res.writeHead(status, headers);
      res.end(base64ToBuffer(msg.body));
    });
    const ok = sendJson(agent, {
      type: 'req',
      id,
      method: req.method,
      path: requestPath,
      token: req.headers['x-classpilot-token'] || '',
      contentType: req.headers['content-type'] || '',
      // v1.15：按白名单透传请求头（Authorization/Accept/Range 等）；旧版客户端忽略该字段。
      headers: pickHeaders(req.headers, FORWARD_REQUEST_HEADERS),
      // 真实客户端 IP（中继在 127.0.0.1 上由 tailscale funnel 反代，原地址在 X-Forwarded-For）。
      forwardedFor: clientIpOf(req),
      body: Buffer.concat(chunks).toString('base64')
    });
    if (!ok) {
      clearTimeout(timer); pending.delete(id);
      sendJsonError(res, 503, '该房间的ClassPilot已断开');
    }
  });
}

const server = http.createServer((req, res) => {
  try {
    cleanupRooms();
    let url;
    let pathName;
    try {
      url = new URL(req.url, 'http://localhost');
      pathName = decodeURIComponent(url.pathname);
    } catch (e) {
      sendJsonError(res, 400, '请求地址格式错误');
      return;
    }
    if (pathName === '/health') {
      let active = 0;
      // v1.15：/health 公网可读，不能再把房间码当键暴露出去；
      // 只返回去重后的版本号数组（不泄露房间码、房间密钥或连接映射）。
      const versionSet = new Set();
      for (const room of rooms.values()) {
        if (room.agent && !room.agent.closed) active++;
        if (typeof room.classpilotVersion === 'string' && room.classpilotVersion) versionSet.add(room.classpilotVersion);
      }
      const classpilotVersions = Array.from(versionSet).sort();
      const legacyActive = legacyAgent && !legacyAgent.closed ? 1 : 0;
      const agents = active + legacyActive;

      // `?format=text` 保留老的纯文本格式，给只认得 `ok rooms=.. agents=..` 的脚本用。
      if (url.searchParams.get('format') === 'text') {
        res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
        res.end(`ok rooms=${rooms.size} agents=${agents} legacy=${legacyActive} mode=multiroom`);
        return;
      }

      // 公网可见：只放版本/哈希/启动时间，绝不放 token、路径、密钥。
      const body = JSON.stringify({
        ok: true,
        service: 'classpilot-relay',
        mode: 'multiroom',
        rooms: rooms.size,
        agents,
        legacy: legacyActive,
        relaySha: RELAY_SELF.sha,
        relayBytes: RELAY_SELF.bytes,
        startedAt: RELAY_STARTED_AT,
        uptimeSeconds: Math.floor((Date.now() - RELAY_STARTED_AT) / 1000),
        classpilotVersion: legacyVersion,
        classpilotVersions
      });
      res.writeHead(200, {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store',
        'Access-Control-Allow-Origin': '*'
      });
      res.end(body);
      return;
    }

    let parts = pathName.split('/').filter(Boolean);
    if (parts.length > 0 && parts[0] === 'classpilot') parts = parts.slice(1);

    // v1.15：配对 POST 按来源 IP 做滑动窗口限流（每分钟 10 次），超限 429 JSON。
    // 每次配对尝试都计数（含成功），足够挡住 6 位数字配对码/永久码的暴力猜测。
    if (req.method === 'POST' && /(^|\/)api\/pair$/.test(pathName)) {
      const now = Date.now();
      const ip = clientIpOf(req);
      if (rateLimitExceeded(pairAttempts, ip, AUTH_ATTEMPTS_PER_MINUTE, now)) {
        sendJsonError(res, 429, '配对尝试过于频繁，请稍后再试', { 'Retry-After': '60' });
        return;
      }
      recordRateLimit(pairAttempts, ip, now);
    }

    // /<room>/...（多教室）
    if (parts.length >= 1 && validRoom(parts[0])) {
      const roomId = parts[0];
      const room = rooms.get(roomId);
      if (!room || !room.agent || room.agent.closed) {
        sendJsonError(res, 503, '该房间的ClassPilot尚未连接');
        return;
      }
      room.lastSeen = Date.now();
      const subPath = '/' + parts.slice(1).join('/') + (url.search || '');
      proxyToAgent(room.agent, subPath, req, res);
      return;
    }

    // 旧版单教室模式
    if (!legacyAgent || legacyAgent.closed) {
      sendJsonError(res, 503, 'ClassPilot尚未连接中继（旧版单教室模式）');
      return;
    }
    proxyToAgent(legacyAgent, req.url, req, res);
  } catch (e) {
    console.error('[classpilot-relay] 请求错误', e);
    sendJsonError(res, 500, '中继内部错误');
  }
});

server.on('upgrade', (req, socket) => {
  try {
    // v1.15：先清理占位期已过的空房间，过期后同名房间才允许被新 secret 重新认领。
    cleanupRooms();
    const url = new URL(req.url, 'http://localhost');
    const pathName = decodeURIComponent(url.pathname);
    let parts = pathName.split('/').filter(Boolean);
    if (parts.length > 0 && parts[0] === 'classpilot') parts = parts.slice(1);
    const isLegacyAgent = parts.length === 1 && parts[0] === 'agent';
    const isRoomAgent = parts.length === 2 && parts[1] === 'agent' && validRoom(parts[0]);
    if (!isLegacyAgent && !isRoomAgent) {
      socket.write('HTTP/1.1 404 Not Found\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }

    const key = req.headers['sec-websocket-key'];
    if (!key) { socket.destroy(); return; }

    // v1.15：按来源 IP 限制 agent 认证失败（错 secret / 错 token）次数，超限 429。
    const authIp = clientIpOf(req);
    const authNow = Date.now();
    const rejectAuth = (status, reason) => {
      recordRateLimit(wsAuthFailures, authIp, authNow);
      socket.write('HTTP/1.1 ' + status + ' ' + reason + '\r\nConnection: close\r\n\r\n');
      socket.destroy();
    };
    if (rateLimitExceeded(wsAuthFailures, authIp, AUTH_ATTEMPTS_PER_MINUTE, authNow)) {
      socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }

    let roomId = null;
    if (isLegacyAgent) {
      if (!LEGACY_TOKEN || url.searchParams.get('token') !== LEGACY_TOKEN) {
        rejectAuth('401', 'Unauthorized');
        return;
      }
    } else {
      roomId = parts[0];
      const secret = url.searchParams.get('secret') || '';
      if (secret.length < 16) {
        rejectAuth('401', 'Unauthorized');
        return;
      }
      const existing = rooms.get(roomId);
      if (existing && !secretEquals(existing.secret, secret)) {
        // 占位期内（agent 离线也保留）只有原 secret 能重连，新 secret 一律 403。
        rejectAuth('403', 'Forbidden');
        return;
      }
      if (!existing && rooms.size >= MAX_ROOMS) {
        socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
        socket.destroy();
        return;
      }
      if (existing && existing.agent && !existing.agent.closed) {
        // 同一房间的新连接顶掉旧连接（ClassPilot重启/换机），前提是 secret 已校验一致。
        try { existing.agent.close(); } catch (e) {}
      }
      if (existing) {
        // 复用原房间对象：保留 secret 绑定与上次上报的版本，等新连接 hello 再覆盖。
        existing.agent = null;
        existing.lastSeen = Date.now();
      } else {
        rooms.set(roomId, { secret, agent: null, lastSeen: Date.now(), classpilotVersion: null });
      }
    }

    socket.write(
      'HTTP/1.1 101 Switching Protocols\r\n' +
      'Upgrade: websocket\r\n' +
      'Connection: Upgrade\r\n' +
      'Sec-WebSocket-Accept: ' + acceptKey(key) + '\r\n\r\n'
    );
    const conn = new WsConn(socket);
    if (isLegacyAgent) {
      legacyAgent = conn;
      console.log(new Date().toISOString(), '[classpilot-relay] 旧版 agent 已连接');
    } else {
      const room = rooms.get(roomId);
      room.agent = conn;
      room.lastSeen = Date.now();
      console.log(new Date().toISOString(), `[classpilot-relay] 房间 ${roomId} 的 agent 已连接`);
    }
    conn.onText = text => {
      let msg;
      try { msg = JSON.parse(text); } catch (e) { return; }
      if (msg.type === 'res' && msg.id) {
        const cb = pending.get(msg.id);
        if (cb) cb(msg);
      } else if (msg.type === 'hello') {
        // ClassPilot在 hello 里上报自身版本；中继只记录，不做校验（版本由发布流程保证）。
        const version = typeof msg.version === 'string' ? msg.version.trim().slice(0, 64) : '';
        if (isLegacyAgent) {
          legacyVersion = version || null;
        } else {
          const room = rooms.get(roomId);
          if (room) room.classpilotVersion = version || null;
        }
        console.log('[classpilot-relay] agent hello:', msg.name || 'classpilot', version ? `v${version}` : '(未上报 version)');
      }
    };
    conn.onClose = () => {
      if (isLegacyAgent) {
        if (legacyAgent === conn) legacyAgent = null;
        console.log(new Date().toISOString(), '[classpilot-relay] 旧版 agent 已断开');
      } else {
        const room = rooms.get(roomId);
        if (room && room.agent === conn) {
          room.agent = null;
          room.lastSeen = Date.now();
          console.log(new Date().toISOString(), `[classpilot-relay] 房间 ${roomId} 的 agent 已断开`);
        }
      }
    };
  } catch (e) {
    console.error('[classpilot-relay] upgrade 错误', e);
    try { socket.destroy(); } catch (e2) {}
  }
});

server.listen(PORT, BIND, () => {
  console.log(new Date().toISOString(), `[classpilot-relay] 监听 ${BIND}:${PORT}（多教室房间模式；旧版单教室=${LEGACY_TOKEN ? '已启用' : '未配置 token'}；maxRooms=${MAX_ROOMS}）`);
});
