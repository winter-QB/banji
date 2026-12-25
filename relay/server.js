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
const REQUEST_TIMEOUT = 25000;
const MAX_BODY = 2 * 1024 * 1024;
const ROOM_IDLE_MS = 15 * 60 * 1000;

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

class WsConn {
  constructor(socket) {
    this.socket = socket;
    this.buffer = Buffer.alloc(0);
    this.fragments = [];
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
      if (len > MAX_BODY) { this.close(); return; }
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
      } else if (opcode === 0x0) {
        this.fragments.push(payload);
      } else continue;
      if (!fin) continue;
      const text = Buffer.concat(this.fragments).toString('utf8');
      this.fragments = [];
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

function cleanupRooms() {
  const now = Date.now();
  for (const [id, room] of rooms) {
    if (!room.agent && now - room.lastSeen > ROOM_IDLE_MS) rooms.delete(id);
  }
}

function proxyToAgent(agent, requestPath, req, res) {
  if (!agent || agent.closed) {
    res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8', 'Cache-Control': 'no-store' });
    res.end('该房间的ClassPilot尚未连接');
    return;
  }
  const chunks = [];
  let total = 0;
  req.on('data', c => {
    total += c.length;
    if (total > MAX_BODY) { try { req.destroy(); } catch (e) {} }
    else chunks.push(c);
  });
  req.on('end', () => {
    const id = nextId++;
    let finished = false;
    const timer = setTimeout(() => {
      if (finished) return;
      finished = true;
      pending.delete(id);
      if (!res.headersSent) {
        res.writeHead(504, { 'Content-Type': 'text/plain; charset=utf-8' });
        res.end('ClassPilot响应超时');
      }
    }, REQUEST_TIMEOUT);
    pending.set(id, msg => {
      if (finished) return;
      finished = true;
      clearTimeout(timer);
      pending.delete(id);
      const headers = { 'Cache-Control': 'no-store' };
      if (msg.contentType) headers['Content-Type'] = msg.contentType;
      if (msg.headers && msg.headers['set-cookie']) headers['Set-Cookie'] = msg.headers['set-cookie'];
      res.writeHead(msg.status || 502, headers);
      res.end(base64ToBuffer(msg.body));
    });
    const ok = sendJson(agent, {
      type: 'req',
      id,
      method: req.method,
      path: requestPath,
      token: req.headers['x-classpilot-token'] || '',
      contentType: req.headers['content-type'] || '',
      body: Buffer.concat(chunks).toString('base64')
    });
    if (!ok) {
      clearTimeout(timer); pending.delete(id);
      res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8' });
      res.end('该房间的ClassPilot已断开');
    }
  });
}

const server = http.createServer((req, res) => {
  try {
    cleanupRooms();
    const url = new URL(req.url, 'http://localhost');
    const pathName = decodeURIComponent(url.pathname);
    if (pathName === '/health') {
      let active = 0;
      const classpilotVersions = {};
      for (const [roomId, room] of rooms.entries()) {
        if (room.agent && !room.agent.closed) active++;
        if (typeof room.classpilotVersion === 'string' && room.classpilotVersion) classpilotVersions[roomId] = room.classpilotVersion;
      }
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
    // /<room>/...（多教室）
    if (parts.length >= 1 && validRoom(parts[0])) {
      const roomId = parts[0];
      const room = rooms.get(roomId);
      if (!room || !room.agent || room.agent.closed) {
        res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8', 'Cache-Control': 'no-store' });
        res.end('该房间的ClassPilot尚未连接');
        return;
      }
      room.lastSeen = Date.now();
      const subPath = '/' + parts.slice(1).join('/') + (url.search || '');
      proxyToAgent(room.agent, subPath, req, res);
      return;
    }

    // 旧版单教室模式
    if (!legacyAgent || legacyAgent.closed) {
      res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8', 'Cache-Control': 'no-store' });
      res.end('ClassPilot尚未连接中继（旧版单教室模式）');
      return;
    }
    proxyToAgent(legacyAgent, req.url, req, res);
  } catch (e) {
    console.error('[classpilot-relay] 请求错误', e);
    try { if (!res.headersSent) res.writeHead(500); res.end('relay error'); } catch (e2) {}
  }
});

server.on('upgrade', (req, socket) => {
  try {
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

    let roomId = null;
    if (isLegacyAgent) {
      if (!LEGACY_TOKEN || url.searchParams.get('token') !== LEGACY_TOKEN) {
        socket.write('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
        socket.destroy();
        return;
      }
    } else {
      roomId = parts[0];
      const secret = url.searchParams.get('secret') || '';
      if (secret.length < 16) {
        socket.write('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
        socket.destroy();
        return;
      }
      const existing = rooms.get(roomId);
      if (existing && existing.secret !== secret) {
        socket.write('HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n');
        socket.destroy();
        return;
      }
      if (!existing && rooms.size >= MAX_ROOMS) {
        socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
        socket.destroy();
        return;
      }
      if (existing && existing.agent && !existing.agent.closed) {
        // 同一房间的新连接顶掉旧连接（ClassPilot重启/换机）
        try { existing.agent.close(); } catch (e) {}
      }
      rooms.set(roomId, { secret, agent: null, lastSeen: Date.now() });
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
