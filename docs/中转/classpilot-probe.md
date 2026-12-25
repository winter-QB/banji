# ClassPilot「手机远程连接」· gy7 服务器只读检测报告

| 项目 | 内容 |
|---|---|
| 检测对象 | `gy7`（`gy7.tail98ac9d.ts.net`） |
| 主机名 / 系统 | `WIN-V3DTQ8P2R8K` / Windows Server 2019 Standard（10.0.17763） |
| 检测时间 | 2026-12-08 21:10 – 21:30（Asia/Shanghai） |
| 检测方式 | 只读命令 + 本地/公网 HTTP 探测；**未修改任何服务、配置、端口或数据** |
| 检测执行 | gy7 本机 DSH（DeepSeek Harness 桌面版 0.2.2-rc.5） |
| 报告位置 | `C:\Users\Administrator\Desktop\中转\classpilot-probe.md` |

> 结论先行：**gy7 完全具备做中转的条件，而且 Funnel / `tailscale serve` 已经在用、加一个 `/banji` 路径不需要重启任何现有服务。** 真正的约束不是端口也不是 HTTPS，而是**内存只有 3.9 GB、当前仅剩约 0.3 GB**；另外 `/hall`、`/wall` 目前是**无鉴权公网入口**，新增入口必须带 token，不能再复制这种裸奔模式。

---

## 0. 关键结论（TL;DR）

1. **Tailscale 1.104.5**，节点名 `gy7`，IPv4 `100.121.145.114`，IPv6 `fd7a:115c:a1e0::e930:9173`，MagicDNS 已开启（tailnet 后缀 `tail98ac9d.ts.net`，密钥 2027-03-17 到期）。
2. **Funnel 已开启**：公网 443 与 10000 两个入口，证书由 Tailscale 托管（Let's Encrypt，到期 2027-02-15）。**80 端口没有监听**，所以只有 HTTPS。
3. 现有反代全部由 **`tailscale serve` / Funnel** 完成，机器上**没有 Nginx / Caddy / Apache**。
4. 现有三个常驻服务 + 一个 DSH：FileBrowser 云盘 `8443`、手谈棋馆 `3200`、校园墙 `3300/3443`、DSH Web GUI `127.0.0.1:56412`（需鉴权，401）。
5. **空闲端口 `8080`、`8090` 可用**；`8443` 已被云盘占用。防火墙已有 8080、8443、3300、3443 放行规则。
6. **磁盘很富裕**（C 剩 282.7 GB，D 剩 891.4 GB），**内存很紧张**（3.9 GB 总量、剩 0.3 GB，另有 16 GB 页面文件兜底）。
7. **推荐路线**：一阶段局域网直连（方案 A 的简化版，零服务器改动）；二阶段**方案 B**——ClassPilot长连 gy7 的常驻中继，手机只开浏览器访问 `https://gy7.tail98ac9d.ts.net/banji/`，老师零安装。**不建议把中继塞进 DSH**（手动启动、桌面会话依赖、约 1 GB 内存）。
8. 上 `/banji` 前必须做三件事：**配对码 + token 鉴权**、**备份现有配置**、**给 8443 证书续期兜底**（该证书 2026-12-17 到期，只剩 9 天）。

---

## 1. Tailscale / 网络入口

### 1.1 版本与节点

| 字段 | 值 |
|---|---|
| `tailscale_version` | **1.104.5**（`1.104.5-t7883847-gd9218e278`，go1.27.3） |
| 可执行文件 | `C:\Program Files\Tailscale\tailscale.exe` |
| 节点名 | `gy7` |
| `node_ip`（IPv4） | **`100.121.145.114`** |
| IPv6 | `fd7a:115c:a1e0::e930:9173` |
| 系统 | windows（Server 2019） |
| MagicDNS | **已开启**，tailnet 后缀 `tail98ac9d.ts.net`；`gy7.tail98ac9d.ts.net` 可解析 |
| Tailscale 服务 | Windows 服务 `Tailscale`，`Auto` 启动，运行中 |
| 密钥到期 | 2027-03-17T14:40:47Z |

> tailnet 里目前**只有 gy7 自己**（其余全是 Tailscale 自带的 `funnel-ingress-node`）。教室电脑、老师手机都还没有加入 tailnet —— 这直接决定了方案 A/C 需要额外的客户端安装成本。

### 1.2 Funnel 与 443/80 监听

`funnel_enabled = true`。当前 serve/funnel 路由表：

| 公网入口 | 路径 | 上游 | Funnel |
|---|---|---|---|
| `https://gy7.tail98ac9d.ts.net` | `/` | `https+insecure://localhost:8443`（FileBrowser 云盘） | 开 |
| 同上 | `/hall` | `http://127.0.0.1:3200`（手谈棋馆） | 开 |
| 同上 | `/wall` | `http://127.0.0.1:3300`（校园墙） | 开 |
| `https://gy7.tail98ac9d.ts.net:10000` | `/` | `http://127.0.0.1:3200`（手谈棋馆，第二个公网入口） | 开 |

监听情况：

| 端口 | 状态 | 归属 |
|---|---|---|
| 80 | **空闲**（无监听） | — |
| 443 | LISTEN | `tailscaled.exe`（Funnel 终止 TLS 后转发） |
| 8443 | LISTEN | `filebrowser.exe`（云盘 HTTPS 源站） |
| 3200 | LISTEN | `node.exe`（棋馆，`0.0.0.0`） |
| 3300 / 3443 | LISTEN | `node.exe`（校园墙 HTTP / HTTPS，`::`，IPv6 双栈） |
| 10000 | LISTEN | `tailscaled.exe`（Funnel 第二入口） |
| 56412 | LISTEN（仅 `127.0.0.1`） | DSH Web GUI |

**没有任何 80 端口服务**，因此 `http://gy7...` 不可用，只有 `https://`。

### 1.3 手机不装 Tailscale 能否打开？

**能。** 证据链：

- `tailscale funnel status` 明确显示 443、10000 均为 `Funnel on`，`AllowFunnel` 为 `true`；
- 公网 DNS（阿里 DoH / DNSPod DoH 查询）返回 **`185.40.234.37` / `.210` / `.172`** 三个 Tailscale Funnel 入口 IP，说明记录已发布到公网，不再只是 `100.x` 内网地址；
- 443 证书 `CN=gy7.tail98ac9d.ts.net`，签发者 Let's Encrypt，到期 2027-02-15，浏览器不会报证书错误；
- 经 Funnel 入口实测 `/`、`/hall`、`/hall/`、`/wall`、`/wall/`、`:10000` 均返回 200（见 `evidence\09-http-probes.txt`）。

**装了 Tailscale 时**：同样能打开，而且优先走 tailnet 直连（MagicDNS + `100.121.145.114`），延迟更低、不经过 Funnel 入口。两种方式并存，不需要改配置。

> 注意：Funnel 是**真正的公网暴露**，不是"只有 tailnet 能访问"。凡是挂到 443 上的路径，全世界都能扫到。

---

## 2. 现有服务盘点

### 2.1 总表

| 服务 | 框架 / 进程 | 本地端口 | 反代入口 | 守护方式 |
|---|---|---|---|---|
| 班级云盘 | **FileBrowser v2.63.23**（Go 单文件，`filebrowser.exe`） | `0.0.0.0:8443` HTTPS | Funnel 443 `/` → `https+insecure://localhost:8443` | NSSM 服务 `FileBrowser_ClassCloud`（Auto，失败 30s 重启） |
| 手谈棋馆 `/hall` | **自研零依赖 Node**（`server.js`，原生 http + WebSocket，v1.8.0） | `0.0.0.0:3200` | serve 443 `/hall` → `127.0.0.1:3200`；Funnel 10000 `/` → 同端口 | NSSM 服务 `ShoutanChess` + 任务计划看门狗（1 分钟）+ `run-server.cmd` 内循环 |
| 校园墙 `/wall` | **自研 Node + SQLite**（`server.js` / `db.js`） | `0.0.0.0:3300` HTTP、`::3443` HTTPS | serve 443 `/wall` → `127.0.0.1:3300` | NSSM 服务 `CampusWall` + 任务计划看门狗（1 分钟）+ `run-server.cmd` 内循环 |
| DSH | DeepSeek Harness 桌面版 **0.2.2-rc.5**（Electron） | `127.0.0.1:56412`（随机，当前值） | 无（仅本机） | **无自启**，手动启动的桌面进程 |

进程守护细节：三个 NSSM 服务均为 `Auto` + `sc failure` 三次 `RESTART 30s`；`ShoutanChess` / `CampusWall` 另有每 1 分钟运行的任务计划看门狗，形成双保险；FileBrowser 由 NSSM 直接拉起。

### 2.2 班级云盘（FileBrowser）

- 版本：`File Browser v2.63.23/e8a388f8`
- 启动参数（NSSM 注册表 `HKLM\SYSTEM\CurrentControlSet\Services\FileBrowser_ClassCloud\Parameters`）：

  ```
  -a 0.0.0.0 -p 8443 -r D:\classcloud
  -d C:\Program Files\FileBrowser\filebrowser.db
  -l D:\fb\logs\filebrowser_https.log
  --cert D:\fb\certs\cloud.crt --key D:\fb\certs\cloud.key
  ```

- 数据目录：`D:\classcloud`，6 个顶层目录（`01_上传待审核区`、`02_各科资料存档`、`03_班级公告资料`、`04_课代表工作区`、`05_历史归档`、`00_维护`），共 **802 个文件、22.29 GB**。
- 日志：`D:\fb\logs\`（含 `filebrowser_https.log`、`nssm_stdout.log`、`cert_renew.log`）。
- 证书：`D:\fb\certs\cloud.crt`，`CN=gy7.tail98ac9d.ts.net`，Let's Encrypt，**2026-12-17 22:28 到期**；续期任务 `FileBrowser证书自动续期` 每 4 周周二 03:00 运行，上次 2026-11-16 成功，下次 **2026-12-14 03:00**。
- **上传/下载 API：已有**。FileBrowser 自带 REST API（`/api/login`、`/api/resources`、`/api/raw`、`/api/share` 等），匿名访问 `/api/resources` 返回 **401**，`/api/login` GET 返回 403，说明鉴权正常、不是公开匿名盘。云盘也支持生成分享链接。
- 反代：`tailscale serve` 的 `/` → `https+insecure://localhost:8443`（因为源站证书域名与 Funnel 域名相同但由源站自管，serve 侧跳过校验，安全上无额外损失——Funnel 外层有合法证书）。

### 2.3 手谈棋馆 `/hall`

- 入口文件 `D:\Program\workshop\chinese-board-games\server.js`（56 KB），`package.json` v1.8.0，`type: module`，**零外部依赖**，原生 WebSocket 实现（RFC 6455）。
- 启动：`run-server.cmd` → `node.exe server.js --port=3200 --public-url=https://gy7.tail98ac9d.ts.net/hall/`；脚本内 `:loop` 在 Node 退出后 5 秒重启，并在 3200 被占用时等待。
- 监听：`0.0.0.0:3200`。
- 反代：443 `/hall` → `127.0.0.1:3200`；另有 Funnel `10000` 根路径 → 同端口（历史入口）。
- **路径前缀行为（重要）**：实测本机 `http://127.0.0.1:3200/hall` 返回 **404**、`/` 返回 200，而公网 `https://gy7.../hall` 返回 **200** —— 说明 **`tailscale serve` 在转发时会剥掉挂载前缀**。新做 `/banji` 时上游应只认根路径。
- **鉴权：无**。没有 token、没有密码，靠"房间号 + 称号"入座，房间状态只在内存。公网可直连 `/hall` 开房对弈。功能上是有意设计（"无需注册"），但属于公开面。
- 访问日志：`logs\server.log` 只有启动横幅（GBK 乱码），**没有请求级访问日志**，也没有来源 IP 记录。

### 2.4 校园墙 `/wall`

- `D:\campus-wall\app\server.js`（20 KB）+ `db.js`（6 KB），Node 24 + SQLite（`D:\campus-wall\app\data\campus.db`，WAL 模式）。
- 端口：HTTP `3300`、HTTPS `3443`（证书 `campuswall.dynv6.net`，由 dynv6 DDNS + 证书任务维护）。
- 路由：`/api/health`、`/api/info`、`/api/posts`（GET/POST）、`/api/posts/:id`、`/api/upload`、`/api/posts/:id/like`、`/api/posts/:id/comments`、`/api/reports`、`/api/admin/login|logout|session|reports|logs|stats`、`/api/admin/(posts|comments)/:id/(hide|unhide|delete)`、`/uploads/*`。管理端有密码登录与会话。
- **发帖/点赞不需要登录**（实测 POST `/api/posts` 未带任何凭据即通过鉴权、进入参数校验，返回 400 是因为字段名不对，不是 401），属公开可写，靠限流（如举报 5 次/分钟）兜底。
- 反代：443 `/wall` → `127.0.0.1:3300`；3443 是 dynv6 域名直连入口，与 Funnel 并行。

### 2.5 DSH 自身

| 项 | 值 |
|---|---|
| 版本 | 桌面版 `0.2.2-rc.5`（runtime: node 24.21.0 / python 3.12.14 / pnpm 11.28.5） |
| 主程序 | `C:\Users\Administrator\AppData\Local\Programs\DeepSeek Harness\DeepSeek Harness.exe` |
| Web GUI | `http://127.0.0.1:56412`（**仅回环**，带鉴权，匿名 401） |
| 启动方式 | **手动启动的 Electron 桌面进程，无服务、无任务计划、无开机自启**；关窗口/注销即停 |
| 配置目录 | `C:\Users\Administrator\.dsh\profiles\desktop\`（`cordis.yml`、`cordis.patch.yml`、`package.json`）；全局 `C:\Users\Administrator\.dsh\` |
| 常驻成本 | 当前 4 个进程合计约 **1.0 GB** 内存（247+235+209+178 MB + 渲染/工具进程），CPU 累计已跑 190+ 秒 |

**结论：DSH 不适合当中转脚本的常驻宿主。** 它是桌面应用，重启服务器/注销会话就没了，且常驻内存约 1 GB；gy7 总内存只有 3.9 GB。中转进程应做成独立的 NSSM 服务。

### 2.6 开机自启 / 进程守护汇总

- **NSSM 服务（Auto）**：`CampusWall`、`FileBrowser_ClassCloud`、`ShoutanChess`、`Tailscale`。
- **任务计划**：`Campus Wall Backup`（每日 03:00）、`Campus Wall Watchdog`（每 1 分钟）、`Campus Wall Cert Renew`（每日 04:30）、`Campus Wall DDNS`（每 2 分钟）、`FileBrowser证书自动续期`（每 4 周周二 03:00）、`Shoutan Chess Hall Watchdog`（每 1 分钟）。所有任务 `LastTaskResult=0`。
- **启动目录**：`Common Startup` 里只有 Tailscale；另有一些桌面工具（豆包、GameViewer、AweSun）自启，占用内存。

---

## 3. 可用运行环境与端口

### 3.1 运行时 `runtime`

| 运行时 | 版本 | 位置 / 说明 |
|---|---|---|
| Node.js | **24.21.0** | **不在系统 PATH**。现有三份独立副本：`D:\Program\workshop\chinese-board-games\node.exe`、`D:\campus-wall\app\node.exe`、DSH runtime。新服务需写绝对路径 |
| npm | 未全局安装 | 随 Node 副本可用（`node.exe` 同目录无 npm shim，实际未用） |
| pnpm | 11.28.5 | 仅 DSH runtime 内置（`...\dependencies\pnpm`） |
| Python | **3.12.14** | 仅 DSH runtime 内置：`C:\Users\Administrator\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe`，含 numpy/pandas/openpyxl 等；**系统 PATH 无 python** |
| .NET | **8.0.14 Runtime**（无 SDK） | `C:\Program Files\dotnet\dotnet.exe`，`Microsoft.NETCore.App 8.0.14` |
| Go | **未安装** | — |
| Git | **未安装** | — |

### 3.2 端口

| 端口 | 状态 | 说明 |
|---|---|---|
| 80 | **空闲** | 无监听；Funnel 未开 80 |
| 443 | 占用 | tailscaled（Funnel） |
| 8080 | **空闲** | 防火墙已有放行规则 `FileBrowser 班级云盘 8080`（历史遗留，服务并未监听） |
| 8090 | **空闲** | 无防火墙规则；若只绑 `127.0.0.1` 供 serve 反代，则**无需**加规则 |
| 8443 | 占用 | FileBrowser |
| 3200 / 3300 / 3443 / 10000 | 占用 | 棋馆 / 校园墙 / 校园墙 HTTPS / Funnel |

**新路径可挂载位置：有。** `tailscale serve` 支持任意 path 前缀，现网已有 `/hall`、`/wall` 两个先例；加 `/banji` 只需一条 `tailscale serve --bg --set-path=/banji ...`，不改 Funnel 开关、不动现有路径、不重启服务。注意：**前缀会被剥离**（已由 `/hall` 实测验证），上游按根路径实现即可。

### 3.3 防火墙

- 三个配置文件（Domain/Private/Public）均启用，入站默认 `NotConfigured`（即未匹配规则时阻止）。
- 已有放行：`FileBrowser 班级云盘 8080`（Any）、`FileBrowser HTTPS 8443`（Any）、`Campus Wall 3300`（Any）、`Campus Wall 3443 HTTPS`（Any）、`Shoutan Chess Hall 3200`（仅 Private）、`Tailscale-In` / `Tailscale-Process`、远程桌面、AweSun 等。
- 网络位置：以太网 = **Private**（`192.168.3.5/24`）；Tailscale 接口 = Private。
- 只要中转进程绑 `127.0.0.1`，由 `tailscaled` 反代，就**不需要新增任何防火墙规则**，也不增加攻击面。

### 3.4 磁盘 / 内存 / 负载

| 项 | 数值 |
|---|---|
| C: 系统盘 | 总 **465.2 GB**，剩余 **282.7 GB（60.8%）** |
| D: 数据盘 | 总 **931.5 GB**，剩余 **891.4 GB（95.7%）** |
| 内存 | 总 **3.9 GB**，当前空闲 **约 0.3 GB** |
| 页面文件 | `D:\pagefile.sys`，16 GB，当前使用 339 MB |
| 提交量 | 上限 19.9 GB，已用 4.1 GB |
| CPU | Intel Pentium G3260 @ 3.30 GHz（2 核 2 线程） |
| 本次开机 | 2026-12-08 20:45（检测时开机约 45 分钟） |

内存占用 Top：AweSun 358 MB、DSH 渲染 247 MB、DSH GPU 235 MB、Defender 219 MB、DSH 主进程 209 MB、GameViewer 188 MB、DSH 工具进程 178 MB。**DSH + 远控软件 + Defender 已吃掉一大半**；再挂一个 Node 中继（约 60–120 MB）会明显吃紧，但页面文件 16 GB 能兜住，属于"能用但不宽裕"。

---

## 4. 期望的中转架构（可行性意见）

### 方案 A：教室ClassPilot + 老师手机都进 tailnet，手机直连教室电脑

- **改动量：服务器 0；客户端 2 台。** gy7 什么都不用改（可选：给教室电脑开 `tailscale serve` 提供 HTTPS）。
- 优点：链路最短、延迟最低；同 Wi-Fi 时甚至可完全绕开 Tailscale 走局域网 IP；gy7 不承载流量，不怕它内存小。
- 缺点：**老师手机要装 Tailscale 并登录**，换老师/换手机都要重新配；教室电脑也要装；还要管 tailnet 设备与 ACL。对"扫码即用"的产品目标来说门槛偏高。
- HTTPS：手机直接访问 `http://100.x.x.x:端口` 也能用（Tailscale 链路本身加密），但浏览器对部分 API（如剪贴板、PWA）要求安全上下文；需要 HTTPS 时可在教室电脑跑 `tailscale serve` 或 `tailscale cert`。
- 适用：**校内试点 / 信息老师自己用**，或作为二阶段的"同网优先"加速通道。

### 方案 B：教室ClassPilot主动长连 gy7，gy7 做消息中继（**推荐**）

- **改动量：gy7 加 1 个常驻 Node 服务 + 1 条 serve 命令；ClassPilot客户端加一段长连逻辑；现有服务 0 改动、0 重启。**
- 具体落点：
  - 中继进程绑 **`127.0.0.1:8090`**（8080/8090 都空闲，选 8090 避开历史 8080 规则）；
  - `tailscale serve --bg --set-path=/banji http://127.0.0.1:8090`，公网即得 `https://gy7.tail98ac9d.ts.net/banji/`；
  - 用 NSSM 注册为服务（Auto + 失败重启），**不要挂 DSH**；
  - 无防火墙改动、无新端口对外、无现有服务重启。
- 协议：
  - ClassPilot → `wss://gy7.../banji/agent`（出站长连，教室无需公网 IP、无需 tailnet）；
  - 手机 → `https://gy7.../banji/?code=XXXXXX`，页面内升级 WebSocket `/banji/control`；
  - 中继按"教室会话 ID"配对，双向转发 JSON 帧；消息不落盘。
- 鉴权：**一次性 6 位配对码（5 分钟有效）+ 配对后下发长期房间 token**；token 只存在ClassPilot与手机本地；中继校验 token + Origin + 连接数上限。
- 优点：老师**零安装**，扫码/输码即用；教室电脑不需要公网、不需要 tailnet；gy7 只做轻量转发，60–120 MB 内存可控；与现有 Funnel 体系天然兼容（WebSocket over 443 可用）。
- 缺点/风险：gy7 成为单点（已有 NSSM + 常开，可接受）；中继能看到明文（可做端到端加密规避）；Funnel 公网入口需防滥用（限流、配对失败锁定）。
- **工作量估计：中继服务 0.5–1 天，ClassPilot客户端长连 + 重连 0.5 天，联调 0.5 天。**

### 方案 C：gy7 通过 Tailscale 内网反代到教室ClassPilot端口

- **改动量：教室电脑装 Tailscale 并保持在线；gy7 侧加反代/路由逻辑；手机仍访问 gy7 `/banji`。**
- 问题：教室电脑必须常驻 tailnet（等于方案 A 的客户端成本），gy7 还要为每台教室机维护目标地址/路由；教室机离线时入口直接 502；相比 B 多一层依赖、少一点灵活性。
- 结论：**不划算**，除非将来教室电脑本来就统一纳入 tailnet 管理（那可以直接用方案 A 直连，绕过 gy7）。

### 推荐组合

1. **一阶段（v1.8.0 局域网）**：ClassPilot内嵌 HTTP/WS，手机与教室电脑同 Wi-Fi 时直连局域网 IP —— 零服务器依赖，先把这个跑通。
2. **二阶段（公网远程）**：**方案 B**。手机在教室 Wi-Fi 时自动走局域网直连，不在同一网络时自动切到 `https://gy7.tail98ac9d.ts.net/banji/`；ClassPilot同时支持"被直连"和"主动长连"两种模式。
3. **方案 A 作为增强项**：给愿意装 Tailscale 的老师/信息员提供 tailnet 直连入口，延迟更低。
4. **不要**把中继塞进 DSH，也不要在 gy7 上再加 Nginx/Caddy —— 现有 `tailscale serve` 已经够用。

### 新服务落地清单（供后续实施，本次未执行）

```text
1) 目录：D:\classpilot-relay\（server.js + package.json，零依赖，Node 24 绝对路径）
2) 服务：nssm install ClassPilotRelay "D:\Program\workshop\chinese-board-games\node.exe" "D:\classpilot-relay\server.js"
         nssm set ClassPilotRelay AppDirectory D:\classpilot-relay
         nssm set ClassPilotRelay Start SERVICE_AUTO_START
         nssm set ClassPilotRelay AppExit Default Restart
         nssm set ClassPilotRelay AppThrottle 5000
         （日志重定向到 D:\classpilot-relay\logs）
3) 反代：tailscale serve --bg --set-path=/banji http://127.0.0.1:8090
4) 校验：curl https://gy7.tail98ac9d.ts.net/banji/health
5) 回滚：tailscale serve --set-path=/banji off ；nssm remove ClassPilotRelay confirm
```

---

## 5. 安全与合规

### 5.1 当前公网暴露面

| 入口 | 鉴权 | 风险 |
|---|---|---|
| `https://gy7.../`（FileBrowser） | 登录（匿名 401） | 中；注意弱口令/暴力破解，建议加失败锁定 |
| `https://gy7.../hall` | **无** | **高**：任何人可开房、占房、发 WS 消息；无请求日志 |
| `https://gy7.../wall` | 读**无**、写**无**（仅限流） | **中高**：匿名可发帖/点赞，可能被刷广告；管理端有密码 |
| `https://gy7...:10000/`（棋馆） | **无** | **高**：与 `/hall` 同源的第二公网入口，建议关闭或加鉴权 |
| `https://gy7.../banji`（拟新增） | **必须 token** | 设计得当则低 |

> 现状等于"公网可自由下棋、自由发墙"，作为班级内部工具尚可接受，但**不能把这种模式复制到 `/banji`**——ClassPilot入口能操作教室电脑，必须强鉴权。

### 5.2 是否允许新增 `/banji`

**允许，前提是带鉴权。** 技术上不加任何监听端口、不动防火墙、不影响现有路径；风险完全取决于鉴权实现。建议：

- 配对码：6 位数字，**5 分钟有效、一次性、错误 5 次锁定 10 分钟**；配对码只在ClassPilot屏幕显示，不写日志。
- 长期凭据：配对成功后下发 **256-bit 随机 token**（HMAC 签名、可吊销、按教室绑定），手机存 `localStorage`，ClassPilot存 DPAPI/凭据管理器。
- token 传输：放 URL **fragment**（`#token=...`，不进服务端日志/Referer）或 POST body；不要放 query string。
- 连接约束：单教室并发上限、空闲超时、心跳；校验 `Origin`，拒绝非预期来源；对配对接口做 IP/设备维度限流。
- 可选：**端到端加密**——ClassPilot与手机用配对码派生密钥（HKDF）加密业务帧，中继只转发密文，即使 gy7 被拿下也看不到课堂内容。
- 若只在校内/ tailnet 使用，改用 `tailscale serve`（不加 `--funnel`）即可完全不进公网；但老师手机不装 Tailscale 时走不通，所以二阶段仍建议 Funnel + token。

### 5.3 现有配置备份（改动前先做）

| 对象 | 路径 | 备份命令示例 |
|---|---|---|
| Tailscale 反代配置 | 运行时状态 | `tailscale serve status --json > D:\backup\tailscale-serve-20261208.json`；`tailscale funnel status > ...txt` |
| NSSM 服务参数 | 注册表 | `reg export HKLM\SYSTEM\CurrentControlSet\Services\ShoutanChess D:\backup\ShoutanChess.reg`（`CampusWall`、`FileBrowser_ClassCloud` 同理） |
| 云盘数据库/证书 | `C:\Program Files\FileBrowser\filebrowser.db`、`D:\fb\certs\` | 复制到 `D:\backup\fb-20261208\` |
| 校园墙数据库 | `D:\campus-wall\app\data\campus.db`（含 `-wal`/`-shm`） | 已有每日 03:00 备份到 `D:\campus-wall\backups\`，保留 14 天；周日另存 zip 到 `D:\classcloud\05_历史归档\校园墙备份` |
| 棋馆 | `D:\Program\workshop\chinese-board-games\`（无数据库，状态在内存） | 复制 `server.js`、`run-server.cmd`、`package.json` 即可 |
| 站点脚本 | `D:\campus-wall\scripts\`、`D:\scripts\renew_cert.ps1` | 复制到 `D:\backup\scripts-20261208\` |

### 5.4 其他风险点

1. **8443 证书 9 天后到期**（2026-12-17）。续期任务 12-14 03:00 才会跑；若失败，`https://127.0.0.1:8443` 直连会告警，但 Funnel 走 `https+insecure` 不受影响。建议本周手动确认一次续期结果。
2. **内存余量仅 0.3 GB**。新增中继前建议关掉不用的豆包/GameViewer/AweSun，或加内存条（DDR3 便宜）；否则高峰期会频繁换页。
3. **棋馆有 `:10000` 第二公网入口**，属于历史遗留，建议后续统一收敛到 443 `/hall`，减少暴露面。
4. **无请求级访问日志**（棋馆），出问题无法追溯来源；新增 `/banji` 时中继必须自己记结构化日志（脱敏、不含 token）。
5. **DSH 无自启**：如果将来真要让 DSH 参与中转，必须解决开机自启与会话依赖；目前结论是不要。
6. **Funnel 依赖 `tailscaled` 常开**；Tailscale 服务已是 Auto，但升级/重启期间公网入口会短暂中断。

---

## 6. 输出与交付

本报告及结构化数据均已放在桌面新建的 **`中转`** 文件夹：

| 文件 | 说明 |
|---|---|
| `C:\Users\Administrator\Desktop\中转\classpilot-probe.md` | 本报告（人读版） |
| `C:\Users\Administrator\Desktop\中转\classpilot-probe.json` | 结构化字段（机器读版，含 `tailscale_version`、`node_ip`、`funnel_enabled`、`services[]`、`free_ports[]`、`runtime{}`、`disk_free_gb`、`recommended_arch`、`risks[]`） |
| `C:\Users\Administrator\Desktop\中转\evidence\` | 原始检测证据（Tailscale 状态、监听端口、NSSM 参数、serve 配置、防火墙、任务计划、运行时、存储） |

按通知要求，**未改动云盘/棋馆/校园墙配置，未重启任何服务，未开放任何新入口，未触碰ClassPilot数据**。所有 HTTP 探测均为 GET/只读；唯一一次 POST 是校园墙发帖鉴权探测，因字段不合法被 400 拒绝，未写入任何数据。

---

## 附录 A：结构化结果（JSON 摘要）

```json
{
  "tailscale_version": "1.104.5",
  "node_name": "gy7",
  "node_ip": "100.121.145.114",
  "magicdns": true,
  "funnel_enabled": true,
  "public_dns": ["185.40.234.37", "185.40.234.210", "185.40.234.172"],
  "services": [
    {"name": "班级云盘", "impl": "FileBrowser v2.63.23", "port": 8443, "scheme": "https", "auth": true},
    {"name": "手谈棋馆", "impl": "Node 24 自研 http+ws v1.8.0", "port": 3200, "auth": false},
    {"name": "校园墙", "impl": "Node 24 + SQLite", "port": 3300, "https_port": 3443, "auth": "读写匿名，管理端密码"},
    {"name": "DSH", "impl": "DeepSeek Harness 0.2.2-rc.5", "port": 56412, "bind": "127.0.0.1", "auth": true}
  ],
  "free_ports": [8080, 8090],
  "runtime": {"node": "24.21.0", "python": "3.12.14", "dotnet": "8.0.14", "go": null},
  "disk_free_gb": {"C": 282.7, "D": 891.4},
  "memory_total_gb": 3.9,
  "memory_free_gb": 0.3,
  "recommended_arch": "phase1: LAN direct; phase2: plan B (gy7 Node relay + tailscale serve /banji + token)",
  "risks": [
    "/hall 与 :10000 无鉴权公网可访问",
    "/wall 匿名可读可写（仅限流）",
    "8443 证书 2026-12-17 到期",
    "内存余量仅约 0.3GB",
    "DSH 无开机自启，不适合常驻中继",
    "棋馆无请求级访问日志"
  ]
}
```
