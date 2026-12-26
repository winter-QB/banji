# ClassPilot远程中继 · v1.9.0 多教室房间版

> **v1.9.0 升级重点：多教室隔离。** 同一个 gy7 中继可以同时承载多个班：
> 每个班在ClassPilot端「生成房间」，手机访问 `https://gy7.tail98ac9d.ts.net/banji/<房间码>/`；
> 每个房间独立 agent，配对码/连接不会串班。旧版单教室 token 模式继续兼容。

## gy7 线上实际部署信息（2026-12-26 实测）

> **线上实际服务名为 `BanjiRelay`、目录为 `D:\banji-relay`；`/banji` 前缀与 `/hall` 不要动。**
> （历史交接文档里写的 `D:\classpilot-relay` 与 `ClassPilotRelay` 在 gy7 上并不存在，请勿照抄。）

| 项目 | gy7 实际值 |
|---|---|
| 服务名（NSSM） | `BanjiRelay`（显示名 `Banji Remote Relay`） |
| 部署目录 | `D:\banji-relay` |
| 中继脚本 | `D:\banji-relay\server.js` |
| NSSM 程序 | `D:\banji-relay\nssm.exe` |
| Node 程序 | `D:\Program\workshop\chinese-board-games\node.exe` |
| 启动参数（AppParameters） | `D:\banji-relay\server.js --port=8090 --token=<中转密钥>`（保留原 `--token`；**不加** `--agent-key`） |
| 接入密钥 | NSSM `AppEnvironmentExtra` 中的 `CLASSPILOT_RELAY_AGENT_KEY=<key>`（环境变量方式） |
| 日志 | `D:\banji-relay\logs\relay.log`、`D:\banji-relay\logs\relay.err.log` |
| 监听 / 反代 | `127.0.0.1:8090`，由 Tailscale Funnel `/banji` 反代（**不要改 tailscale serve/funnel 配置**） |

升级步骤（在 gy7 上以管理员执行，或经 WMI 远程执行）：
1. 备份现有 `D:\banji-relay\server.js` 为 `D:\banji-relay\server.js.bak-<yyyyMMdd-HHmm>`（例如 `server.js.bak-20261226-1653`），核对备份与原文件 SHA256 一致；不要删除任何旧备份。
2. 用新 `relay/server.js` 覆盖 `D:\banji-relay\server.js`，核对 SHA256 与仓库文件逐字节一致。
3. 保留原启动参数不变（`D:\banji-relay\nssm.exe get BanjiRelay AppParameters` 可查看，token 不要外泄），执行 `D:\banji-relay\nssm.exe restart BanjiRelay`。
4. 验证：`https://gy7.tail98ac9d.ts.net/banji/health` 的 `ok:true`、`relaySha` 等于新 `server.js` 的 SHA256、`relayBytes` 等于新文件字节数；`relay.log` 有新启动行、`relay.err.log` 无新错误；**不要**改 tailscale 的 `/banji` 配置，也**不要**动 `/hall`。
5. 旧版单教室入口 `https://gy7.tail98ac9d.ts.net/banji/` 继续可用（需保留原 `--token`）。

回滚：把 `server.js.bak-<时间>` 放回 `D:\banji-relay\server.js`，再 `D:\banji-relay\nssm.exe restart BanjiRelay`；若本次新增了 agent-key，按文末「回滚」重置环境变量。旧客户端兼容。
# ClassPilot远程中继（gy7 / Node 24 · 零依赖）

> 目标：让**不在教室 Wi-Fi** 的老师/同学用手机访问ClassPilot（https://gy7.tail98ac9d.ts.net/banji/）。
> 教室电脑主动长连 gy7，**不需要公网 IP、不需要装 Tailscale、不需要在教室开端口**。
> 手机侧仍然需要ClassPilot的配对码/永久授权密码；中继只做转发。

## 组成
- `relay/server.js`：中继本体（Node 24，零外部依赖；HTTP + WebSocket + 反向请求转发）。
- ClassPilot端：「手机遥控」窗口 →「公网远程中转」卡片，填地址与中转密钥后连接。
- gy7：`tailscale serve --bg --set-path=/banji http://127.0.0.1:8090`（前缀会被剥离，中继只认 `/`、`/api/*`、`/agent`）。

## 部署到 gy7（gy7 上已按此方式部署；重装/迁移时参考）

> 线上实际服务名 `BanjiRelay`、目录 `D:\banji-relay`；nssm 为 `D:\banji-relay\nssm.exe`，node 为 `D:\Program\workshop\chinese-board-games\node.exe`。**`/banji` 前缀与 `/hall` 不要动。** 以下为全新注册服务的参考步骤；gy7 上服务已存在，升级只需覆盖 `server.js` 并 `restart`，**不要重复 `install`**。

```powershell
# 0) 升级前备份现有 server.js（并留档 NSSM 启动参数，注意其中含中转密钥、不要外泄）
Copy-Item D:\banji-relay\server.js D:\banji-relay\server.js.bak-<yyyyMMdd-HHmm>
D:\banji-relay\nssm.exe get BanjiRelay AppParameters > D:\backup\classpilot-relay-params.txt

# 1) 复制新 relay/server.js 到 D:\banji-relay\server.js，并核对 SHA256
# 2) 生成中转密钥（与ClassPilot窗口里填的必须一致；不要外泄）
$token = -join ((1..32) | ForEach-Object { '{0:x}' -f (Get-Random -Max 16) })

# 3) 用 NSSM 注册常驻服务（仅在服务不存在时需要；已存在则跳过 install/set，升级只 restart）
D:\banji-relay\nssm.exe install BanjiRelay "D:\Program\workshop\chinese-board-games\node.exe" "D:\banji-relay\server.js --port=8090 --token=$token"
D:\banji-relay\nssm.exe set BanjiRelay AppDirectory D:\banji-relay
D:\banji-relay\nssm.exe set BanjiRelay Start SERVICE_AUTO_START
D:\banji-relay\nssm.exe set BanjiRelay AppExit Default Restart
D:\banji-relay\nssm.exe set BanjiRelay AppThrottle 5000
D:\banji-relay\nssm.exe set BanjiRelay AppStdout D:\banji-relay\logs\relay.log
D:\banji-relay\nssm.exe set BanjiRelay AppStderr D:\banji-relay\logs\relay.err.log
D:\banji-relay\nssm.exe start BanjiRelay

# 4) Funnel /banji 已由 gy7 现有配置挂到 http://127.0.0.1:8090；不要改 /banji 前缀、不要动 /hall
# tailscale serve --bg --set-path=/banji http://127.0.0.1:8090   # 仅在全新机器上按需执行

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
curl http://127.0.0.1:8090/health          # JSON：rooms/agents/classpilotVersions（版本号数组，不含房间码）
curl http://127.0.0.1:8090/               # 手机页面
```

## `/health` 能读到什么

```json
{
  "ok": true, "service": "classpilot-relay",
  "mode": "multiroom", "rooms": 1, "agents": 1, "legacy": 0,
  "relaySha": "<中继自身文件的 sha256>", "relayBytes": 33411,
  "startedAt": 1797174893738, "uptimeSeconds": 3600,
  "classpilotVersion": null,
  "classpilotVersions": ["1.15.0"]
}
```

- **没有 `version` 字段是故意的**：版本号由 ClassPilot 应用与发布流程统一管理，中继不自造版本号，避免和应用版本混淆；中继是哪一份，看 `relaySha`。
- `relaySha` / `relayBytes` 是中继**启动时**读取自身文件算出来的，部署方按它校验「线上跑的到底是哪份」；
- `classpilotVersion` 是旧版单教室模式ClassPilot在 `hello` 里上报的应用版本；`classpilotVersions` 是各房间在 `hello` 里上报过的版本号**去重排序后的数组**（v1.15 起不再以房间码为键，避免公网 `/health` 泄露房间码）；房间数量看 `rooms`；
- ClassPilot没上报版本（≤1.9.6 的旧客户端）时 `classpilotVersion` 为 `null`，对应房间不计入数组；
- 公网可见，所以**只放哈希/连接状态/启动时间**，不放 token、路径、密钥；
- 还需要老的纯文本格式（`ok rooms=.. agents=..`）就加 `?format=text`。

## 接入密钥 agent-key（v1.15.0，防抢注；公网部署强烈建议设置）
- **作用**：`agent-key` 是 ClassPilot 主端与中继之间的共享接入密钥。设置后，**所有 agent WebSocket 连接**都必须在 URL 带上 `agent=<接入密钥>`：
  - 房间模式：`wss://<域名>/banji/<房间码>/agent?secret=<房间密钥>&agent=<接入密钥>`
  - 旧版单教室：`wss://<域名>/banji/agent?token=<中转密钥>&agent=<接入密钥>`
  - 缺少 `agent` 或值不符 → 在创建/认领任何房间、顶掉任何旧连接**之前**返回 `401`；不创建房间、不占位、不影响现有在线主端。比较使用常量时间。手机/网页端的 HTTP 代理请求不需要 agent-key，行为不变。
- **为什么需要**：`hello` 本身没有凭据。不设 agent-key 时，知道房间码的人可以用任意 secret 先连上并发 `hello`，把房间抢注为“已验证占位房”24 小时，或开大量在线房间占满 `MAX_ROOMS`。设置 agent-key 后，只有持有密钥的主端才能建连、发 hello、建房间或顶掉旧连接。
- **生成**（在 gy7 或任意机器本地执行；**不要把真实密钥写进仓库、README、聊天记录或任务树**）：
  ```powershell
  # 32 字节随机数 → 64 位十六进制
  node -e "console.log(require('crypto').randomBytes(32).toString('hex'))"
  ```
- **部署（NSSM，二选一；推荐环境变量，避免出现在命令行/进程列表；gy7 线上用方式 A）**：
  ```powershell
  # 方式 A：环境变量（推荐；gy7 线上实际采用）
  # AppParameters 保持原 --port=8090 --token=... 不变，不加 --agent-key。
  # AppEnvironmentExtra 是 REG_MULTI_SZ：若已有其他条目必须先读出并保留，再追加/更新本键，不要整段覆盖丢掉旧值。
  D:\banji-relay\nssm.exe get BanjiRelay AppEnvironmentExtra      # 先查看现有值（无输出=当前未设置）
  D:\banji-relay\nssm.exe set BanjiRelay AppEnvironmentExtra "CLASSPILOT_RELAY_AGENT_KEY=<刚生成的随机密钥>"
  D:\banji-relay\nssm.exe restart BanjiRelay
  # 方式 B：启动参数 —— 仅在无法使用环境变量时，把 --agent-key=<刚生成的随机密钥> 追加到 AppParameters 末尾（保留原 --port/--token，不要重复/覆盖）
  # D:\banji-relay\nssm.exe set BanjiRelay AppParameters "D:\banji-relay\server.js --port=8090 --token=<原token> --agent-key=<刚生成的随机密钥>"
  ```
- 说明：实际服务名是 `BanjiRelay`（不是 `ClassPilotRelay`），目录 `D:\banji-relay`；不要误碰 `DshChatRelay`、`WristNotifyRelay` 等其他服务，也不要改 tailscale 的 `/banji` 前缀或 `/hall`。
- **在ClassPilot主端填写**：打开「手机遥控」窗口 →「公网远程中转」卡片 → 在“接入密钥（agent-key，可选，防抢注）”里填入**同一个**密钥 → 点「保存并连接」。房间模式与旧版单教室模式都会自动在 WebSocket 地址追加 `&agent=...`。中继与主端必须一致；不一致时中继侧表现为 401（并计入该 IP 的认证失败限流），主端状态停在“重连中…”。
- **未设置时**：中继保持旧行为（不要求 `agent` 参数）以便过渡，但启动日志会输出 `WARN ... 未设置 agent-key，任何知道房间码的人都可抢注（hello 无凭据）...`。公网/共享中继不应长期这样运行。
- **兼容性**：v1.15.0 之前的主端不会带 `agent` 参数。**中继一旦设置 agent-key，旧主端会收到 401 且无法连接**——请先升级主端（或两端同时升级）；手机网页、Windows 远端、永久授权不受影响。反过来，新主端连接未设置 agent-key 的中继没有问题（中继忽略该参数）。
- **密钥保密**：中继不会在 `/health`、启动日志、连接日志或任何响应里输出 agent-key（启动日志只打印“已设置/未设置”）；本仓库不保存真实密钥。agent-key 会出现在 WebSocket 握手 URL 的查询串里，必须走 `wss://`（Funnel 提供 TLS），并避免把带参数的完整 URL 贴到公开日志。
- 建议同时保留缺省 `--max-rooms-per-ip=20` 与 `--new-room-limit=10`：即使 agent-key 尚未设置，也能限制单个 IP 的占房数量。

## gy7 升级到 v1.15.0（已于 2026-12-26 部署）

> **线上实际服务名为 `BanjiRelay`、目录为 `D:\banji-relay`；`/banji` 前缀与 `/hall` 不要动。** 不要照抄历史文档里的 `D:\classpilot-relay` / `ClassPilotRelay`。

1. 备份 gy7 上现有 `D:\banji-relay\server.js` 为 `D:\banji-relay\server.js.bak-<yyyyMMdd-HHmm>`（示例：`server.js.bak-20261226-1653`），记录备份 SHA256；不要删除任何旧备份。
2. 用本仓库 v1.15.0 的 `relay/server.js` 覆盖，**保持原 NSSM 启动参数 `--token=...` 不变**；新参数均有默认值：`--agent-key=<随机长密钥>`（**公网强烈建议设置**，也可用环境变量 `CLASSPILOT_RELAY_AGENT_KEY`；不设会启动 WARN，且知道房间码的人可抢注）、`--max-rooms-per-ip=20`（同一来源 IP 的在线/占位房间数上限，1–200，0=不限）、`--max-rooms=200`、`--new-room-limit=10`（同一来源 IP 每 10 分钟最多新建/认领房间数，1–1000）、`--max-body-mb=8`（请求体上限，1–64）、`--room-reserve-hours=24`（已验证房间的离线占位期，1–720）、`--shell-room-ttl-minutes=15`（未 hello 空壳房的短 TTL，>0–1440）、`--request-timeout-ms=25000`。推荐部署参数：`--token=<原中转密钥> --agent-key=<随机密钥> --max-rooms=200 --max-rooms-per-ip=20 --new-room-limit=10 --max-body-mb=8 --room-reserve-hours=24 --shell-room-ttl-minutes=15`（或 agent-key 用环境变量提供）。
3. 启用 agent-key（gy7 线上实际方式）：先 `D:\banji-relay\nssm.exe get BanjiRelay AppEnvironmentExtra` 查看现有值（无输出=未设置；有旧值须保留后追加/更新），再执行 `D:\banji-relay\nssm.exe set BanjiRelay AppEnvironmentExtra "CLASSPILOT_RELAY_AGENT_KEY=<key>"`，最后 `D:\banji-relay\nssm.exe restart BanjiRelay`（不要杀其他服务，不要误操作 `DshChatRelay`/`WristNotifyRelay`；不要改 tailscale serve/funnel 的 `/banji` 配置，也不要动 `/hall`）。
4. 验证：`curl.exe -s https://gy7.tail98ac9d.ts.net/banji/health`：`ok:true`、`service:"classpilot-relay"`，`relaySha` 应等于新 `D:\banji-relay\server.js` 的 SHA256（v1.15.0 为 `271f8db9966f230b1273fe709cb8f2cac29a6f05cb283c0371b7ed683ffd4cd9`），`relayBytes` 应为 33411；`classpilotVersions` 已是**数组**且 `/health` 响应文本不含任何房间码、secret、token 或 agent-key；`/health?format=text` 仍以 `ok rooms=.. agents=.. legacy=.. mode=multiroom` 开头；启动日志含 `agent-key=已设置（不显示）`、**不含**“未设置 agent-key”WARN，也**不含密钥本身**；`relay.err.log` 无新错误；主端 v1.15.0 填好同一 agent-key 后 4 秒内显示“已连接中转”。（若暂未设置 agent-key：日志会有 WARN，旧主端 4 秒内自动重连，但存在被抢注风险。）
5. 回滚：把 `D:\banji-relay\server.js.bak-<时间>` 放回 `D:\banji-relay\server.js`，再 `D:\banji-relay\nssm.exe restart BanjiRelay`；若本次新增了 agent-key，执行 `D:\banji-relay\nssm.exe reset BanjiRelay AppEnvironmentExtra`（或还原旧的 env 值）；回滚后 `/health` 的 `relaySha`/`relayBytes` 应回到旧值。
6. 兼容性：未设置 agent-key 时，新中继兼容旧版 ClassPilot 主端（仍读 `token`/`contentType`，忽略 `headers`/`forwardedFor`/`agent`）；**设置 agent-key 后，v1.15.0 之前的主端（不传 `agent` 参数）会被 401 拒绝，必须先升级主端**。方法透传（PUT/PATCH/HEAD 等）、真实 IP、“主端明确拒绝永久码”的 `reason=pair_invalid` 需要主端/Windows 远端同步升级到 v1.15 才完整生效；旧的 v1.14.1 主端在配对失败时返回的仍是旧文案“配对码无效或已过期…”，新版远端可按旧文案识别明确拒绝。

## 协议与限制（v1.15）
- **请求体上限**：默认 `8 MB`，可用 `--max-body-mb=<1..64>`（或环境变量 `CLASSPILOT_RELAY_MAX_BODY_MB`）调整；超限返回 `413 {"ok":false,"error":"请求体过大（上限 8 MB）"}`。手机网页与 Windows 远端仍按 400KB 原始数据分块上传（base64 后约 534KB），远小于该上限；不要靠调大上限来放大单次内存占用（gy7 只有约 3.9GB 内存）。
- **错误响应统一为 JSON**：`503`（房间/ClassPilot 未连接）、`504`（ClassPilot 响应超时）、`413`（请求体过大）、`429`（尝试过于频繁）、`400`（地址格式错误）、`500`（中继内部错误）都返回 `{"ok":false,"error":"中文说明"}`，`Content-Type: application/json; charset=utf-8`。
- **成功响应**：只**原样透传响应正文**（手机页面、主端 API 的 JSON/附件）；**响应头不是全部原样透传**，中继只保留下一节列出的 4 个白名单响应头（`Content-Type`、`Content-Disposition`、`Cache-Control`、`Set-Cookie`），其余头（如 `Content-Length`、`X-*`、`Server`、hop-by-hop 头）一律丢弃并由中继按实际正文重算必要的长度/连接头。
- **WebSocket 帧**：
  - 主端 → 中继：`{"type":"hello","name":"ClassPilot","version":"1.15.0"}`；`{"type":"res","id":N,"status":200,"contentType":"...","headers":{...},"body":"<base64>"}`。
  - 中继 → 主端：`{"type":"req","id":N,"method":"GET|POST|PUT|DELETE|HEAD|PATCH","path":"/api/...","token":"...","contentType":"...","headers":{...},"forwardedFor":"<客户端 IP>","body":"<base64>"}`。
  - 旧版主端仍可只读 `token` / `contentType` / `body`；旧版中继仍可只读 `headers["set-cookie"]` 与 `contentType`（向后兼容）。
- **请求头白名单**（中继 → 主端）：`Authorization`、`X-ClassPilot-Token`、`Content-Type`、`Accept`、`Range`、`If-Range`、`If-None-Match`、`If-Modified-Since`、`Cache-Control`；不转发 `Cookie`、`Host`、`Origin`、`Referer` 等。
- **响应头白名单**（主端 → 中继 → 手机）：`Content-Type`、`Content-Disposition`、`Cache-Control`、`Set-Cookie`（多条时为数组）；不转发 `Content-Length` 等 hop-by-hop 头，由中继按实际正文重算。
- **HTTP 方法**：`GET/POST/PUT/DELETE/HEAD/PATCH` 原样透传到主端本机服务（旧版客户端只认 POST/GET，其余按 GET 处理；建议中继与主端一起升级）。
- `forwardedFor`：中继从 `X-Forwarded-For` 最后一项（由 Tailscale Funnel 等最近的反代追加；缺失时用 socket 地址）取得真实客户端 IP，随 `req` 帧传给主端；主端用它在会话列表显示真实 IP，并对经中继的请求标注“经中继 · ip”。

## 房间占位与密钥绑定（v1.15，含 M1 审计修正）
- **两类房间状态**（按房间是否收到过 agent 的 `hello` 区分）：
  - **已验证占位房**：`/<room>/agent?secret=...` 连上后至少收到过一次 `hello`（ClassPilot 主端连接后立即发送）。在线期间永不清理；agent 离线后保留 **24 小时**占位期（`--room-reserve-hours`，默认 24，范围 1–720；`lastSeen` 取最近一次 agent 连接/断开或手机访问时间）。占位期内同名房间只有**原 secret** 能重连，别人用新 secret 会得到 `403 Forbidden`——堵住“空房清理后别人用新 secret 抢占老师发出去的房间码/邀请链接”。
  - **空壳房**：只完成了 WebSocket upgrade、**从未收到 hello** 的房间条目（例如有人拿着房间码随手发起一次连接就断开）。它只保留 **短 TTL（默认 15 分钟，`--shell-room-ttl-minutes`，>0–1440）**，不会占用 24 小时；而且**空壳房不锁 secret**：在它 hello 之前，任何用其它 secret 连上同一房间码的连接都可以直接接管该房间（旧空壳连接被关闭，新 secret 成为房间密钥）。因此既不能靠“先连一下”把老师的房间码长期锁住，也不能靠空壳房长期占位。
- 已验证占位期满且无 agent 在线时房间才会被清理；之后同名房间可被新 secret 重新认领（重新认领按“新建房间”计数并受限流约束）。空壳房在短 TTL 到期后同样被清理。
- agent 在线时，同一 room + 同一 secret 的新连接仍会顶掉旧连接（ClassPilot 重启/换机场景）。
- **`MAX_ROOMS`（默认 200）满时**：新房间不再一律 429，而是先淘汰**最老的离线占位房**——优先淘汰空壳房，其次按 `lastSeen` 最早淘汰已验证的离线占位房；**在线房间永不被驱逐**；只有全部房间都在线时才返回 `429`。被淘汰的离线房间原 secret 失效，需要重新连接/认领。
- **按 IP 限制新建房间速率**：同一来源 IP 每 10 分钟最多新建/认领 `--new-room-limit`（默认 10，1–1000）个房间条目（含接管空壳房）；重连已有房间不计数。超限返回 `429`。来源 IP 取 `X-Forwarded-For` 的**最后一项**（由最近的反代追加，客户端自填的前缀不可信，防伪造 IP 绕过限流；没有该头时用 socket 地址）。
- **每个来源 IP 的房间数上限（v1.15.0）**：`--max-rooms-per-ip`（默认 20，1–200，0=不限）。每个房间在创建/接管空壳房时记下 `ownerIp`（同一来源 IP 取值逻辑：`X-Forwarded-For` 最后一项，否则 socket 地址）。同一 IP 当前**在线或仍在占位期**的 agent 房间数达到上限时，该 IP 再新建/接管房间返回 `429`——既不驱逐任何在线房，也不影响其他 IP；同 secret 重连已有房间不计数，接管自己名下的空壳房不重复计数。**未设置 agent-key 时该上限同样生效**，可挡住“一个 IP 开大量在线 hello 房占满 MAX_ROOMS”。持有 agent-key 的主端若大量建离线房，仍受新建限流（`--new-room-limit`）+ 本上限 + `MAX_ROOMS` 淘汰离线房多重约束。
- 因此：**换教室电脑/重装后若原已验证房间仍在 24 小时占位期内，需要沿用原 `RemoteRelaySecret`，或换一个新的房间码**；在ClassPilot端重新点“生成房间 → 保存并连接”使用新房间码即可。
- 中继与主端都对配对尝试做了限流：同一来源 IP 每分钟超过 10 次配对/错 secret 尝试会被拒绝（中继/主端返回 `429`）。

## 安全与注意
- 中继必须绑 `127.0.0.1`，由 tailscaled 反代；**不要**直接监听公网 `0.0.0.0`。
- 中转密钥只用于「ClassPilot ↔ 中继」认证；手机操作仍要ClassPilot配对码/永久密码。
- agent-key 用于证明“这是持有密钥的ClassPilot主端”（防房间抢注/占满），与手机配对码、永久密码无关；手机网页/Windows 远端的 HTTP 请求不携带也不需要它。
- **权限等级（产品契约）**：配对码是 6 位数字（一次性、默认 10 分钟有效）；永久授权密码同样是 6 位数字、永久有效，登录后角色固定为 **Manager**（可传旨、改课、管理永久密码、删除自己的授权码）。开发者固定码是设计中预留的后门（仅用于维护，不可删除），请勿外传。
- 由于 6 位数字空间只有 90 万种，防暴力猜测依赖限流（每分钟 10 次/IP）与一次性配对码短有效期；请勿在公网关闭限流或直接暴露主端 HTTP 端口。
- 访问日志不要记录 token/secret/agent-key；`server.js` 只打印连接/断开、hello 的名称与版本，不打印 URL 查询串、token、secret、agent-key 与请求体（启动日志仅说明 agent-key 已设置/未设置）。
- Funnel 是公网入口，`/health` 只返回连接状态与版本/哈希，不含路径、token、密钥；建议后续加 IP/频率限制。
- gy7 内存较紧（约 0.3GB 空闲）；中继常驻约 30–60MB，若频繁换页请先清理不用的远控软件。
- 8443 源站证书 2026-12-17 到期，注意确认续期；Funnel 证书独立，不受影响。

## 回滚
```powershell
# 推荐：只回滚 server.js 到上一版（保留服务与 /banji 配置，不动 /hall）
Copy-Item D:\banji-relay\server.js.bak-<yyyyMMdd-HHmm> D:\banji-relay\server.js -Force
# 若本次新增过 agent-key（部署前没有 AppEnvironmentExtra 值）：重置环境变量；若原来已有旧 env 值则还原旧值
D:\banji-relay\nssm.exe reset BanjiRelay AppEnvironmentExtra
D:\banji-relay\nssm.exe restart BanjiRelay
# 验证
curl.exe -s https://gy7.tail98ac9d.ts.net/banji/health

# 仅当明确要彻底下线 /banji 时才移除服务（会中断入口；不要动 /hall）
# tailscale serve --set-path=/banji off
# D:\banji-relay\nssm.exe stop BanjiRelay
# D:\banji-relay\nssm.exe remove BanjiRelay confirm
```
