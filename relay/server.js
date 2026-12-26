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
// v1.15.0-M1b：中继接入密钥（agent-key）。设置后，所有 agent 的 WebSocket 连接（多教室房间模式与旧版单教室模式）
// 都必须在 URL 里带 `agent=<接入密钥>`，否则在创建/认领任何房间、顶掉任何旧连接之前返回 401。
// 手机/网页端走 HTTP 代理，不需要 agent-key。为空 = 兼容旧行为，但启动时会 WARN（hello 没有凭据，知道房间码即可抢注）。
// 密钥绝不写入 /health、日志或任何响应；只在内存里做常量时间比较。
const AGENT_KEY = arg('agent-key', process.env.CLASSPILOT_RELAY_AGENT_KEY || '').trim();
const MAX_ROOMS = parseInt(arg('max-rooms', process.env.CLASSPILOT_RELAY_MAX_ROOMS || '200'), 10);
// v1.15.0-M1b：同一个来源 IP 最多同时拥有多少个“在线/占位”的 agent 房间（按创建/接管时的来源 IP 记 ownerIp）。
// 默认 20，范围 1–200；0 = 不限制。达到上限时该 IP 再新建房间返回 429（不驱逐在线房）；无 agent-key 时同样生效。
const MAX_ROOMS_PER_IP = (() => {
  const n = parseInt(arg('max-rooms-per-ip', process.env.CLASSPILOT_RELAY_MAX_ROOMS_PER_IP || '20'), 10);
  if (!Number.isFinite(n) || n < 0) return 20;
  return Math.min(n, 200);
})();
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
// v1.15-M1：空壳房（只完成 WS upgrade、从未收到 hello 的新房间）不再占用 24 小时占位期，
// 只保留短 TTL（默认 15 分钟，可用 --shell-room-ttl-minutes 调整）。收到 hello 后才升级为“已验证占位房”。
// 空壳房也不会锁死 secret：在 hello 之前，持有其它 secret 的连接可以接管该房间（见 upgrade 处理）。
const SHELL_ROOM_TTL_MINUTES = (() => {
  const n = parseFloat(arg('shell-room-ttl-minutes', process.env.CLASSPILOT_RELAY_SHELL_ROOM_TTL_MINUTES || '15'));
  return Number.isFinite(n) && n > 0 ? Math.min(n, 24 * 60) : 15;
})();
const SHELL_ROOM_TTL_MS = Math.round(SHELL_ROOM_TTL_MINUTES * 60 * 1000);
// v1.15-M1：限制同一来源 IP 在窗口内新建房间的数量（防批量刷房间码占满 MAX_ROOMS）。
// 只统计“新建房间条目”（含认领已过期房间），重连已有房间不计数。默认 10 次 / 10 分钟。
const NEW_ROOM_LIMIT = (() => {
  const n = parseInt(arg('new-room-limit', process.env.CLASSPILOT_RELAY_NEW_ROOM_LIMIT || '10'), 10);
  return Number.isFinite(n) ? Math.min(1000, Math.max(1, n)) : 10;
})();
const NEW_ROOM_WINDOW_MS = 10 * 60 * 1000;

// v1.15：配对 / 错 secret 尝试限流（内存滑动窗口，按来源 IP）。
// 说明：6 位数字码只有 90 万种组合，必须靠限流 + 一次性短有效期防暴力猜测。
const AUTH_ATTEMPTS_PER_MINUTE = 10;
const AUTH_WINDOW_MS = 60 * 1000;
const pairAttempts = new Map();   // ip -> 最近一分钟配对 POST 时间戳
const wsAuthFailures = new Map(); // ip -> 最近一分钟 agent 认证失败时间戳
const newRoomCreates = new Map(); // ip -> 最近 10 分钟新建房间的时间戳

if (!LEGACY_TOKEN) {
  console.warn(new Date().toISOString(), '[classpilot-relay] 未配置 --token：旧版单教室模式将拒绝连接；多教室房间模式仍可用');
}
if (!AGENT_KEY) {
  console.warn(new Date().toISOString(), '[classpilot-relay] 未设置 agent-key，任何知道房间码的人都可抢注（hello 无凭据）。公网部署请用 --agent-key=<随机长密钥> 或环境变量 CLASSPILOT_RELAY_AGENT_KEY 设置，并在ClassPilot主端「手机遥控 → 中继」填写同一接入密钥');
}

// room -> { secret, ownerIp, agent: WsConn|null, verified: boolean, lastSeen, classpilotVersion }
// verified=true：该房间曾收到过 agent 的 hello（或曾完成过一次 agent 会话），离线后保留 ROOM_RESERVED_MS（默认 24h）；
// verified=false：空壳房（仅 upgrade、尚未 hello），离线后只保留 SHELL_ROOM_TTL_MS（默认 15 分钟），且不锁 secret。
// ownerIp：创建/接管该房间的 agent 来源 IP（用于 --max-rooms-per-ip 的按 IP 房间数上限）。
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

// 取来源 IP：中继在本机 127.0.0.1 上由 tailscale funnel 反代，真实客户端在 X-Forwarded-For 里。
// v1.15-M1：取 X-Forwarded-For 的**最后一项**——反代（Go ReverseProxy/Tailscale）会把真实远端地址追加到末尾，
// 而客户端自带的 XFF 前缀可以随意伪造；取首项会让攻击者换着伪造 IP 绕过新建房间/配对限流。
// 仅用于内存限流与转发给主端标注，不写日志、不返回给公网。
function clientIpOf(req) {
  const xff = req && req.headers && req.headers['x-forwarded-for'];
  if (typeof xff === 'string' && xff.trim()) {
    const parts = xff.split(',');
    for (let i = parts.length - 1; i >= 0; i--) {
      const candidate = parts[i].trim();
      if (/^[0-9a-fA-F:.]{2,45}$/.test(candidate)) return candidate;
    }
  }
  const addr = (req && req.socket && req.socket.remoteAddress) || '';
  return addr.replace(/^::ffff:/, '') || 'unknown';
}

function rateLimitExceeded(map, key, limit, now, windowMs) {
  const win = windowMs || AUTH_WINDOW_MS;
  const list = map.get(key);
  if (!list) return false;
  while (list.length && now - list[0] >= win) list.shift();
  if (!list.length) { map.delete(key); return false; }
  return list.length >= limit;
}

function recordRateLimit(map, key, now, windowMs) {
  const win = windowMs || AUTH_WINDOW_MS;
  let list = map.get(key);
  if (!list) { list = []; map.set(key, list); }
  list.push(now);
  // 防止大量伪造 IP 使限流表无限增长：超过 5000 个键时清掉窗口外的旧键。
  if (map.size > 5000) {
    for (const [k, v] of map) {
      if (!v.length || now - v[v.length - 1] >= win) map.delete(k);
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

function roomIsOffline(room) {
  return !room.agent || room.agent.closed;
}

// 已验证占位房离线保留 24h（ROOM_RESERVED_MS）；空壳房（从未 hello）只有短 TTL（SHELL_ROOM_TTL_MS）。
function roomReserveMs(room) {
  return room.verified ? ROOM_RESERVED_MS : SHELL_ROOM_TTL_MS;
}

// 清理“占位期已过”的离线房间；agent 在线期间永不清理。
// 注意：离线保留期内不删除房间，这样已验证房间仍绑定原 secret，新 secret 会被 403 拒绝；
// 空壳房不锁 secret，且短 TTL 后即释放，不能长期占用房间码。
function cleanupRooms() {
  const now = Date.now();
  for (const [id, room] of rooms) {
    if (roomIsOffline(room) && now - room.lastSeen > roomReserveMs(room)) rooms.delete(id);
  }
}

// v1.15.0-M1b：统计某来源 IP 当前拥有（创建/接管）的房间条目数——map 里的房间都已由 cleanupRooms 清理过，
// 所以它们要么在线、要么仍在占位期内，正好对应“在线/占位”的房间数。
function countRoomsForIp(ip) {
  let count = 0;
  for (const room of rooms.values()) {
    if (room.ownerIp === ip) count++;
  }
  return count;
}

// v1.15-M1：MAX_ROOMS 满时挑选要淘汰的离线占位房（在线房间永不驱逐）。
// 优先淘汰空壳房（未验证、保留价值最低）；同类里淘汰最久没活动的（lastSeen 最早）。
function pickEvictionCandidate() {
  let bestId = null;
  let bestShellRank = 2;
  let bestLastSeen = 0;
  for (const [id, room] of rooms) {
    if (!roomIsOffline(room)) continue; // 在线房间不驱逐
    const shellRank = room.verified ? 1 : 0;
    if (bestId === null || shellRank < bestShellRank || (shellRank === bestShellRank && room.lastSeen < bestLastSeen)) {
      bestId = id;
      bestShellRank = shellRank;
      bestLastSeen = room.lastSeen;
    }
  }
  return bestId;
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

    // v1.15：按来源 IP 限制 agent 认证失败（错 secret / 错 token / 错 agent-key）次数，超限 429。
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

    // v1.15.0-M1b：接入密钥校验。必须在任何房间查询/创建/认领/顶掉旧连接之前完成：
    // 设置 agent-key 后，缺 `agent` 或值不符的 agent 连接一律 401，不会创建房间、不会占位、也不会顶掉在线主端。
    // 常量时间比较；密钥本身绝不写日志/响应。房间模式与旧版单教室模式都适用；手机/网页的 HTTP 代理不校验它。
    if (AGENT_KEY) {
      const providedAgent = url.searchParams.get('agent') || '';
      if (!secretEquals(AGENT_KEY, providedAgent)) {
        rejectAuth('401', 'Unauthorized');
        return;
      }
    }

    let roomId = null;
    if (isLegacyAgent) {
      if (!LEGACY_TOKEN || !secretEquals(LEGACY_TOKEN, url.searchParams.get('token') || '')) {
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
      let existing = rooms.get(roomId);
      // v1.15-M1：已验证占位房（曾收到 hello）保留 secret 绑定：占位期内新 secret 一律 403。
      // 空壳房（只 upgrade、未 hello）不锁 secret：别人用新 secret 可接管，避免抢注者把房间码/邀请锁住。
      if (existing && existing.verified && !secretEquals(existing.secret, secret)) {
        rejectAuth('403', 'Forbidden');
        return;
      }
      const takingOverShell = !!existing && !existing.verified && !secretEquals(existing.secret, secret);
      if (!existing || takingOverShell) {
        // v1.15.0-M1b：同一来源 IP 的“在线/占位”agent 房间数上限（--max-rooms-per-ip，默认 20，0=不限）。
        // 达到上限时该 IP 再新建/接管房间返回 429；不驱逐任何在线房，也不影响其它 IP。
        // 同 secret 重连已有房间不走这里，不计数；接管自己名下的空壳房不重复计数。
        if (MAX_ROOMS_PER_IP > 0) {
          const owned = countRoomsForIp(authIp) - (existing && existing.ownerIp === authIp ? 1 : 0);
          if (owned >= MAX_ROOMS_PER_IP) {
            socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
            socket.destroy();
            return;
          }
        }
        // 新建房间条目（含接管空壳房 / 认领已过期房间）：按来源 IP 限流，防批量刷房间码占满 MAX_ROOMS。
        if (rateLimitExceeded(newRoomCreates, authIp, NEW_ROOM_LIMIT, authNow, NEW_ROOM_WINDOW_MS)) {
          socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
          socket.destroy();
          return;
        }
        recordRateLimit(newRoomCreates, authIp, authNow, NEW_ROOM_WINDOW_MS);
        // MAX_ROOMS 满时先淘汰最老的离线占位房（空壳优先），而不是一律 429；在线房间永不驱逐，全是在线才 429。
        if (rooms.size >= MAX_ROOMS) {
          const victim = pickEvictionCandidate();
          if (victim === null) {
            socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
            socket.destroy();
            return;
          }
          rooms.delete(victim);
          console.log(new Date().toISOString(), `[classpilot-relay] MAX_ROOMS 已满，淘汰最老的离线占位房 ${victim}`);
        }
        if (existing && existing.agent && !existing.agent.closed) {
          try { existing.agent.close(); } catch (e) {}
        }
        // ownerIp：创建/接管该房间的 agent 来源 IP（用 XFF 最后一项，已由 clientIpOf 处理），供按 IP 房间数上限统计。
        rooms.set(roomId, { secret, ownerIp: authIp, agent: null, verified: false, lastSeen: authNow, classpilotVersion: null });
        existing = rooms.get(roomId);
      } else {
        // 同 secret：复用原房间对象（保留 verified 与上次上报的版本）；
        // 同一房间的新连接顶掉旧连接（ClassPilot 重启/换机），前提是 secret 已校验一致。
        if (existing.agent && !existing.agent.closed) {
          try { existing.agent.close(); } catch (e) {}
        }
        existing.agent = null;
        existing.lastSeen = authNow;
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
          // 只有当前连接仍是该房间的 agent 时才把房间升级为“已验证占位房”（收到 hello 才享 24h 占位）。
          if (room && room.agent === conn) {
            room.verified = true;
            room.lastSeen = Date.now();
            room.classpilotVersion = version || null;
          }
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
  // 注意：只打印“已设置/未设置”，绝不打印 agent-key 本身。
  console.log(new Date().toISOString(), `[classpilot-relay] 监听 ${BIND}:${PORT}（多教室房间模式；旧版单教室=${LEGACY_TOKEN ? '已启用' : '未配置 token'}；agent-key=${AGENT_KEY ? '已设置（不显示）' : '未设置（WARN）'}；maxRooms=${MAX_ROOMS}；每 IP 房间上限=${MAX_ROOMS_PER_IP > 0 ? MAX_ROOMS_PER_IP : '不限'}；已验证房离线占位=${ROOM_RESERVED_HOURS}h；空壳房 TTL=${SHELL_ROOM_TTL_MINUTES}min；每 IP 新建房间上限=${NEW_ROOM_LIMIT}/${NEW_ROOM_WINDOW_MS / 60000}min；请求体上限=${MAX_BODY_MB}MB）`);
});
