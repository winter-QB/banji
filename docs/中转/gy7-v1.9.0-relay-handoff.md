# gy7 中继升级交接单（ClassPilot v1.9.0 · 多教室房间隔离）

- 日期：2026-12-09
- 执行方：gy7 DSH
- 目标：把 gy7 的 `ClassPilotRelay` 从单教室中继升级为**多教室房间隔离**版本，同时保持旧版客户端兼容
- 新文件 SHA256：`0f7ae776e7a1b06f74dd153db05803f45249da61a732290d32547a28218f05f3`
- 新文件大小：12810 字节
- 旧文件备份：`D:\classpilot-relay\server.js.bak-20261209`（已由 DSH 完成）
- 不需要改 tailscale / Funnel / 防火墙 / `/`、`/hall`、`/wall`；`/banji` 入口不变

## 一、获取新 server.js

### 方式 A：gy7 能直连 GitHub（推荐先试）
```powershell
$url = "https://raw.githubusercontent.com/winter-QB/ClassPilot/main/relay/server.js"
$out = "D:\classpilot-relay\server.js.new"
curl.exe -L --fail --max-time 90 -o $out $url
(Get-FileHash $out -Algorithm SHA256).Hash.ToLower()
```
预期哈希：
```text
0f7ae776e7a1b06f74dd153db05803f45249da61a732290d32547a28218f05f3
```
如果 curl 的 TLS 有问题，改用 PowerShell：
```powershell
Invoke-WebRequest -Uri $url -OutFile $out -UseBasicParsing
(Get-FileHash $out -Algorithm SHA256).Hash.ToLower()
```

### 方式 B：GitHub 走不通
从 lead 的机器上传到班级云盘，文件路径：
`D:\Program\workshop\ClassPilot\relay\server.js`
上传后下载到 gy7 的 `D:\classpilot-relay\server.js.new`，同样先校验上面的 SHA256。

## 二、替换并重启

```powershell
Copy-Item D:\classpilot-relay\server.js.new D:\classpilot-relay\server.js -Force
nssm restart ClassPilotRelay
Start-Sleep -Seconds 2
nssm status ClassPilotRelay
```
预期：`SERVICE_RUNNING`。

## 三、验收

### 1. 本地 health（关键）
```powershell
curl.exe -s http://127.0.0.1:8090/health
```
必须出现：
```text
mode=multiroom
```
完整示例：
```text
ok rooms=0 agents=0 legacy=0 mode=multiroom
```

### 2. 公网入口 / Funnel
```powershell
curl.exe -s https://gy7.tail98ac9d.ts.net/banji/health
tailscale funnel status
```
预期：公网同样返回 `mode=multiroom`，`/banji` 仍在，Funnel 仍为 on，现有 `/`、`/hall`、`/wall` 不受影响。

### 3. 旧版兼容
- ClassPilot旧版/当前连接约 4 秒内自动重连；
- health 出现 `legacy=1`；
- 中继日志出现 `旧版 agent 已连接`；
- 旧手机入口 `https://gy7.tail98ac9d.ts.net/banji/` 仍可打开、配对。

### 4. 新版房间（ClassPilot v1.9.0）
- ClassPilot：手机遥控 → 公网远程中转 → 点「生成房间」→ 复制手机地址；
- 手机地址形如 `https://gy7.tail98ac9d.ts.net/banji/<房间码>/`；
- 预期 health 出现 `rooms=1 agents=1`，日志出现 `房间 <房间码> 的 agent 已连接`；
- 手机通过该房间地址可正常配对/操作；访问不存在的房间应返回 503；
- 不同房间的手机只能访问各自房间的ClassPilot，不会串班。

## 四、行为说明

- **旧版模式**：`/banji/` + `/agent?token=...`，仍只允许一个旧版 agent；全局 token 继续有效。
- **房间模式**：`/banji/<room>/` + `/<room>/agent?secret=...`，每个房间独立 agent、独立密钥；最多 200 个房间。
- 手机 URL 由ClassPilot生成并复制，不需要在 gy7 手工建房间；房间密钥不显示、不下发手机。
- 服务端只监听 `127.0.0.1:8090`，由 `tailscale funnel /banji` 反代；不要改成 0.0.0.0。
- 日志不打印 token/secret；`health` 只返回数量与模式。
- 空房间记录在 agent 断开 15 分钟后自动清理。

## 五、回滚

```powershell
Copy-Item D:\classpilot-relay\server.js.bak-20261209 D:\classpilot-relay\server.js -Force
nssm restart ClassPilotRelay
```
旧 server.js 与旧客户端完全兼容；回滚不影响手机和现有入口。

## 六、回报给 lead

1. `nssm status ClassPilotRelay`
2. `curl http://127.0.0.1:8090/health` 完整输出
3. `tailscale funnel status` 中 `/banji` 仍存在
4. 旧版ClassPilot是否 4 秒内重连（日志/health `legacy=1`）
5. 新版房间测试结果（房间码、health、手机页面/配对）
6. 中继进程内存（预期约 30–40MB）

> 注意：这次只替换 Node 中继；不要动 8443 证书、FileBrowser、`/hall`、`/wall`。若 Funnel 配置被误改，用 `tailscale funnel --bg --set-path=/banji http://127.0.0.1:8090` 恢复，并跑一次 `tailscale funnel status`。
