// 班机远程中继（零依赖 Node 24）
// 用途：教室班机主动长连本服务（WebSocket），手机通过 https://<域名>/banji/ 访问。
// 启动：node server.js --port=8090 --token=<中转密钥>
// 反向代理：tailscale serve --bg --set-path=/banji http://127.0.0.1:8090
// 安全：只有带正确 token 的班机 agent 才能注册；手机侧仍需班机的配对码/永久密码。
'use strict';

const http = require('http');
const crypto = require('crypto');

const args = process.argv.slice(2);
function arg(name, fallback) {
  const found = args.find(a => a.startsWith('--' + name + '='));
  return found ? found.slice(name.length + 3) : fallback;
}
const PORT = parseInt(arg('port', process.env.BANJI_RELAY_PORT || '8090'), 10);
const TOKEN = arg('token', process.env.BANJI_RELAY_TOKEN || '');
const BIND = arg('bind', process.env.BANJI_RELAY_BIND || '127.0.0.1');
const REQUEST_TIMEOUT = 25000;
const MAX_BODY = 2 * 1024 * 1024;

if (!TOKEN) {
  console.error('[banji-relay] 必须提供 --token=<中转密钥> 或 BANJI_RELAY_TOKEN');
  process.exit(1);
}

let agentConn = null;
let nextId = 1;
const pending = new Map();

function base64ToBuffer(s) { return Buffer.from(s || '', 'base64'); }

// ---------- 极简 WebSocket 服务端（RFC6455，文本帧） ----------
class WsConn {
  constructor(socket) {
    this.socket = socket;
    this.buffer = Buffer.alloc(0);
    this.fragments = [];
    this.fragmentOpcode = 0;
    this.closed = false;
    this.onText = null;
    this.onClose = null;
    socket.on('data', data => this._onData(data));
    socket.on('close', () => this._closed());
    socket.on('error', () => this._closed());
  }

  _closed() {
    if (this.closed) return;
    this.closed = true;
    try { if (this.onClose) this.onClose(); } catch (e) { /* ignore */ }
  }

  _onData(data) {
    if (this.closed) return;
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

      if (opcode === 0x8) { this.close(); return; } // close
      if (opcode === 0x9) { this._sendFrame(0xA, payload); continue; } // ping
      if (opcode === 0xA) continue; // pong
      if (opcode === 0x1 || opcode === 0x2) {
        this.fragmentOpcode = opcode;
        this.fragments = [payload];
      } else if (opcode === 0x0) {
        this.fragments.push(payload);
      } else {
        continue;
      }
      if (!fin) continue;
      const text = Buffer.concat(this.fragments).toString('utf8');
      this.fragments = [];
      if (this.fragmentOpcode === 0x1 && this.onText) {
        try { this.onText(text); } catch (e) { console.error('[banji-relay] onText 错误', e); }
      }
    }
  }

  _sendFrame(opcode, payload) {
    if (this.closed || this.socket.destroyed) return;
    const data = Buffer.isBuffer(payload) ? payload : Buffer.from(String(payload), 'utf8');
    const len = data.length;
    let header;
    if (len < 126) {
      header = Buffer.alloc(2); header[1] = len;
    } else if (len < 65536) {
      header = Buffer.alloc(4); header[1] = 126; header.writeUInt16BE(len, 2);
    } else {
      header = Buffer.alloc(10); header[1] = 127;
      header.writeUInt32BE(0, 2); header.writeUInt32BE(len, 6);
    }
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

function sendAgent(obj) {
  if (!agentConn || agentConn.closed) return false;
  agentConn.sendText(JSON.stringify(obj));
  return true;
}

const server = http.createServer((req, res) => {
  const url = new URL(req.url, 'http://localhost');
  if (url.pathname === '/health') {
    res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end(agentConn && !agentConn.closed ? 'ok agent=connected' : 'ok agent=offline');
    return;
  }
  if (!agentConn || agentConn.closed) {
    res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8', 'Cache-Control': 'no-store' });
    res.end('班机尚未连接中继（请在班机设置里开启远程中转）');
    return;
  }

  const chunks = [];
  let total = 0;
  req.on('data', c => {
    total += c.length;
    if (total > MAX_BODY) { try { req.destroy(); } catch (e) {} return; }
    chunks.push(c);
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
        res.end('班机响应超时');
      }
    }, REQUEST_TIMEOUT);

    pending.set(id, (msg) => {
      if (finished) return;
      finished = true;
      clearTimeout(timer);
      pending.delete(id);
      const status = msg.status || 502;
      const headers = { 'Cache-Control': 'no-store' };
      if (msg.contentType) headers['Content-Type'] = msg.contentType;
      if (msg.headers && msg.headers['set-cookie']) headers['Set-Cookie'] = msg.headers['set-cookie'];
      res.writeHead(status, headers);
      res.end(base64ToBuffer(msg.body));
    });

    const ok = sendAgent({
      type: 'req',
      id,
      method: req.method,
      path: req.url,
      token: req.headers['x-banji-token'] || '',
      contentType: req.headers['content-type'] || '',
      body: Buffer.concat(chunks).toString('base64')
    });
    if (!ok) {
      clearTimeout(timer);
      pending.delete(id);
      res.writeHead(503, { 'Content-Type': 'text/plain; charset=utf-8' });
      res.end('班机尚未连接中继');
    }
  });
});

server.on('upgrade', (req, socket, head) => {
  try {
    const url = new URL(req.url, 'http://localhost');
    const isAgentPath = url.pathname === '/agent' || url.pathname === '/banji/agent' || url.pathname === '/banji/agent/';
    if (!isAgentPath) {
      socket.write('HTTP/1.1 404 Not Found\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }
    if (url.searchParams.get('token') !== TOKEN) {
      socket.write('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }
    const key = req.headers['sec-websocket-key'];
    if (!key) { socket.destroy(); return; }
    socket.write(
      'HTTP/1.1 101 Switching Protocols\r\n' +
      'Upgrade: websocket\r\n' +
      'Connection: Upgrade\r\n' +
      'Sec-WebSocket-Accept: ' + acceptKey(key) + '\r\n\r\n'
    );
    const conn = new WsConn(socket);
    agentConn = conn;
    console.log(new Date().toISOString(), '[banji-relay] agent 已连接');
    conn.onText = text => {
      let msg;
      try { msg = JSON.parse(text); } catch (e) { return; }
      if (msg.type === 'res' && msg.id) {
        const cb = pending.get(msg.id);
        if (cb) cb(msg);
      } else if (msg.type === 'hello') {
        console.log('[banji-relay] agent hello:', msg.name || 'banji');
      }
    };
    conn.onClose = () => {
      if (agentConn === conn) {
        agentConn = null;
        console.log(new Date().toISOString(), '[banji-relay] agent 已断开');
      }
    };
  } catch (e) {
    console.error('[banji-relay] upgrade 错误', e);
    try { socket.destroy(); } catch (e2) {}
  }
});

server.listen(PORT, BIND, () => {
  console.log(new Date().toISOString(), `[banji-relay] 监听 ${BIND}:${PORT}（token 已配置）`);
});
