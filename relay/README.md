# ClassPilot远程中继 · v1.9.0 多教室房间版

> **v1.9.0 升级重点：多教室隔离。** 同一个 gy7 中继可以同时承载多个班：
> 每个班在ClassPilot端「生成房间」，手机访问 `https://gy7.tail98ac9d.ts.net/banji/<房间码>/`；
> 每个房间独立 agent，配对码/连接不会串班。旧版单教室 token 模式继续兼容。

## gy7 升级（DSH 执行，2026-12-09）
1. 用新 `relay/server.js` 覆盖 `D:\classpilot-relay\server.js`（保留原 `--token` 配置，旧客户端仍能连）。
2. `nssm restart ClassPilotRelay`
3. 验证：
   - `curl http://127.0.0.1:8090/health` 应含 `mode=multiroom`
   - 旧版ClassPilot（1.8.0）约 4 秒内自动重连，`legacy=1`
   - 手机/房建：ClassPilot v1.9.0 生成房间后，访问 `https://gy7.tail98ac9d.ts.net/banji/<房间码>/`
4. **不要**改 `tailscale funnel` 的 `/banji` 配置；房间路径会自动复用同一入口。
5. 旧版单教室入口 `https://gy7.tail98ac9d.ts.net/banji/` 继续可用。

回滚：把旧 server.js 放回并 `nssm restart ClassPilotRelay` 即可；旧客户端兼容。
# ClassPilot远程中继（gy7 / Node 24 · 零依赖）

> 目标：让**不在教室 Wi-Fi** 的老师/同学用手机访问ClassPilot（https://gy7.tail98ac9d.ts.net/banji/）。
> 教室电脑主动长连 gy7，**不需要公网 IP、不需要装 Tailscale、不需要在教室开端口**。
> 手机侧仍然需要ClassPilot的配对码/永久授权密码；中继只做转发。

## 组成
- `relay/server.js`：中继本体（Node 24，零外部依赖；HTTP + WebSocket + 反向请求转发）。
- ClassPilot端：「手机遥控」窗口 →「公网远程中转」卡片，填地址与中转密钥后连接。
- gy7：`tailscale serve --bg --set-path=/banji http://127.0.0.1:8090`（前缀会被剥离，中继只认 `/`、`/api/*`、`/agent`）。

## 部署到 gy7（需在 gy7 上执行；建议先备份现有 serve 配置）
```powershell
# 0) 备份现有反代状态
tailscale serve status --json > D:\backup\tailscale-serve-20261208.json

# 1) 复制 relay 目录到 D:\classpilot-relay（server.js）
# 2) 生成中转密钥（与ClassPilot窗口里填的必须一致；不要外泄）
$token = -join ((1..32) | ForEach-Object { '{0:x}' -f (Get-Random -Max 16) })

# 3) 用 NSSM 注册常驻服务（路径是 gy7 上的 node.exe）
nssm install ClassPilotRelay "C:\path\to\node.exe" "D:\classpilot-relay\server.js --port=8090 --token=$token"
nssm set ClassPilotRelay AppDirectory D:\classpilot-relay
nssm set ClassPilotRelay Start SERVICE_AUTO_START
nssm set ClassPilotRelay AppExit Default Restart
nssm set ClassPilotRelay AppThrottle 5000
nssm set ClassPilotRelay AppStdout D:\classpilot-relay\logs\relay.log
nssm set ClassPilotRelay AppStderr D:\classpilot-relay\logs\relay.err.log
nssm start ClassPilotRelay

# 4) 挂到 Funnel 的 /banji 路径（不动现有 /、/hall、/wall）
tailscale serve --bg --set-path=/banji http://127.0.0.1:8090

# 5) 验证
curl.exe -s https://gy7.tail98ac9d.ts.net/banji/health
```

## ClassPilot端
1. 设置 → 提醒与隐藏 → 打开「手机遥控」，点「启动服务」。
2. 在「公网远程中转」卡片：
   - 勾选「启用远程中转」；
   - 地址保持 `wss://gy7.tail98ac9d.ts.net/banji/agent`；
   - 填入与 gy7 相同的**中转密钥**；
   - 点「保存并连接」，看到「已连接中转」即成功。
3. 手机（不连教室 Wi-Fi）打开 `https://gy7.tail98ac9d.ts.net/banji/`，输入ClassPilot配对码/永久密码即可。

## 本地联调（不碰 gy7）
```powershell
# 1) 启动中继
node relay/server.js --port=8090 --token=classpilot-relay-test
# 2) ClassPilot QA 连接（隔离实例）
--cmd remote-start
--cmd relay-test
# 3) 验证
curl http://127.0.0.1:8090/health          # JSON：rooms/agents/classpilotVersions
curl http://127.0.0.1:8090/               # 手机页面
```

## `/health` 能读到什么

```json
{
  "ok": true, "service": "classpilot-relay",
  "mode": "multiroom", "rooms": 1, "agents": 1, "legacy": 0,
  "relaySha": "<中继自身文件的 sha256>", "relayBytes": 15588,
  "startedAt": 1797174893738, "uptimeSeconds": 3600,
  "classpilotVersion": null,
  "classpilotVersions": { "5MSRX6VC": "1.9.6" }
}
```

- **没有 `version` 字段是故意的**：版本号由 ClassPilot 应用与发布流程统一管理，中继不自造版本号，避免和应用版本混淆；中继是哪一份，看 `relaySha`。
- `relaySha` / `relayBytes` 是中继**启动时**读取自身文件算出来的，部署方按它校验「线上跑的到底是哪份」；
- `classpilotVersion` 是旧版单教室模式ClassPilot在 `hello` 里上报的应用版本；`classpilotVersions` 按房间存；
- ClassPilot没上报版本（≤1.9.6 的旧客户端）时对应值为 `null`；
- 公网可见，所以**只放哈希/连接状态/启动时间**，不放 token、路径、密钥；
- 还需要老的纯文本格式（`ok rooms=.. agents=..`）就加 `?format=text`。

## 安全与注意
- 中继必须绑 `127.0.0.1`，由 tailscaled 反代；**不要**直接监听公网 `0.0.0.0`。
- 中转密钥只用于「ClassPilot ↔ 中继」认证；手机操作仍要ClassPilot配对码/永久密码。
- 访问日志不要记录 token；`server.js` 目前只打印连接/断开，不打印 token 与请求体。
- Funnel 是公网入口，`/health` 只返回连接状态与版本/哈希，不含路径、token、密钥；建议后续加 IP/频率限制。
- gy7 内存较紧（约 0.3GB 空闲）；中继常驻约 30–60MB，若频繁换页请先清理不用的远控软件。
- 8443 源站证书 2026-12-17 到期，注意确认续期；Funnel 证书独立，不受影响。

## 回滚
```powershell
tailscale serve --set-path=/banji off
nssm stop ClassPilotRelay
nssm remove ClassPilotRelay confirm
```

