# 给 gy7 服务器 DSH 的检测通知（ClassPilot手机远程连接 · 前期调研）

> 发起方：主开发机（Windows，ClassPilot项目 lead）
> 目标机器：`gy7.tail98ac9d.ts.net`（班级云盘 / 棋牌室服务器）
> 目的：为ClassPilot v1.8.0-rc.1「手机远程连接」规划局域网/远程架构，先摸清服务器现状，不改现有服务。

## 背景（一句话）
ClassPilot（Windows 课堂管理桌面宠物，当前 v1.7.1）准备加入「手机浏览器遥控」：
- 第一阶段：老师手机与教室电脑在**同一 Wi-Fi**，ClassPilot内嵌 HTTP/WebSocket 服务，扫码直接控制（抽签/计时/课表等）；
- 第二阶段：不在同一网络时，希望借 `gy7` 这台常开低功耗服务器做**中转/反代**（走 Tailscale 或 Funnel），让手机经服务器访问教室ClassPilot。

## 请检测并在报告里回答

### 1. Tailscale / 网络入口
- Tailscale 版本、节点名、Tailscale IP、MagicDNS 是否开启；
- 是否开启 **Funnel**？`gy7.tail98ac9d.ts.net` 的 80/443 目前由谁监听（Tailscale serve/funnel、Caddy、Nginx、其他）？
- 手机不装 Tailscale 时能否打开 `https://gy7.tail98ac9d.ts.net/`？装了 Tailscale 时呢？

### 2. 现有服务盘点
- 班级云盘：用什么框架/进程、本地端口、反向代理配置、上传/下载 API 是否已有；
- 棋牌室 `/hall`：框架/端口/路由方式；
- `DSH` 自身：Web GUI 端口、启动方式、配置文件位置（用于判断能否作为中转脚本的常驻宿主）；
- 以上服务的进程守护/开机自启方式（任务计划、NSSM、systemd、pm2 等）。

### 3. 可用运行环境与端口
- 已安装：Node.js / Python / .NET / Go 的版本；
- 可用的空闲本地端口（建议 8443 / 8080 / 8090），防火墙是否已放行；
- 是否有 `tailscale serve` 或反代可挂新路径（如 `/banji`）的位置；
- 磁盘剩余：500GB 系统盘、1TB 数据盘各剩多少；内存占用/负载。

### 4. 期望的中转架构（请给可行性意见）
- **方案 A（推荐，最简单）**：教室ClassPilot + 老师手机都加入 tailnet，手机直接访问教室电脑的 Tailscale IP；gy7 仅做备用中继/记录。
- **方案 B**：教室ClassPilot主动长连 gy7（WebSocket），gy7 做消息中继，手机访问 `gy7/banji`；教室电脑无需加入 tailnet，但需要 gy7 常驻中继进程与鉴权。
- **方案 C**：gy7 通过 Tailscale 内网反代到教室ClassPilot端口；需要教室电脑加入 tailnet。
- 请说明每个方案在**现有服务/防火墙/端口/HTTPS**下的改动量，并指出安全注意点（公网 Funnel 必须加 token/白名单，不能裸奔）。

### 5. 安全与合规
- Funnel/公网暴露面现状；是否允许新增一个需要 token 的 `/banji` 入口；
- 中继服务的鉴权方式建议（一次性配对码 / 长期密钥 / IP 白名单）；
- 现有服务的配置备份路径（改动前先备份）。

### 6. 输出格式
请把结果写成 Markdown（或 JSON）报告，放在以下任一位置并告知用户：
- 班级云盘可见的目录（给出文件名与链接）；或
- 服务器上的 `C:\Users\Public\classpilot-probe.md`（或对应 Linux 路径）并在回复里贴全文。

报告示例字段：`tailscale_version`、`node_ip`、`funnel_enabled`、`services[]`、`free_ports[]`、`runtime{node,python,dotnet,go}`、`disk_free_gb`、`recommended_arch`、`risks[]`。

## 约束
- 只做**只读检测**，不要改动云盘/棋牌室配置、不要重启服务；
- 不要开放无鉴权的公网入口；
- 不要动ClassPilot数据；ClassPilot安装包与源码在主开发机，不在 gy7。
