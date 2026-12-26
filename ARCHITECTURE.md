# 《ClassPilot》架构说明（当前摘要 + 历史契约）

> 产品名：**ClassPilot**（Windows 10/11 x64 班级管理桌面应用）。
> 本文档分两部分：
> - **第 0 节「当前架构摘要（v1.14.1）」**：当前真实实现；改代码、查接口、写文档以此为准。
> - **「历史契约存档（第 1–15 节）」**：2026-10 ~ 2026-11 多个子智能体并行开发时留下的任务契约，只用于理解设计演进。其中多处已被后续版本取代（已在对应条目标注「历史 / 已更新」），**不再作为当前实现依据**。
> 构建与运行命令以 README「九、开发与构建」为准。

## 0. 当前架构摘要（v1.14.1）

### 0.1 进程、权限与单实例

- **主程序** `src/ClassPilot`：C# / .NET 8 / WPF（`net8.0-windows`），自包含单文件 `win-x64`。
  - 清单 `app.manifest`：v1.10.1 起为 **`requireAdministrator`**，启动时请求 UAC（系统默认音量调节、全屏提醒等需要）。安装器仍然**不需要管理员权限**。
  - **单实例**：`Mutex(@"Local\ClassPilot.SingleInstance" + 后缀)`。设置 `CLASSPILOT_INSTANCE_SUFFIX`（只保留字母数字，空则按 `qa` 处理）时，互斥量追加 `.<suffix>`，命名管道为 `ClassPilot.Ipc.<suffix>`；第二实例把命令行（无参数则 `--cmd show`）转发给首实例后退出。QA/开发用随机后缀隔离，互不抢命令。
  - 重启（含恢复备份后的自动重启）先释放单实例互斥量，再启动新进程，避免新进程抢跑误判「已有实例」而退出（v1.14.1）。
- **安装器** `src/ClassPilot.Installer`：WPF，`AssemblyName=ClassPilotInstaller`，单文件发布；`asInvoker`，只写当前用户目录、`%LOCALAPPDATA%\Microsoft\Windows\Fonts`、桌面/开始菜单快捷方式与 HKCU。`payload.zip` 以 `EmbeddedResource` 内嵌；界面安装 / 静默安装（`/S`、`/S /D=...`）/ 卸载（`/uninstall`、`/uninstall /S`）见 `InstallerArgs.cs`、`SilentRunner.cs`、`InstallerEngine.cs`。安装器自身单实例 `Local\ClassPilot.Installer.SingleInstance`。
  - 覆盖安装（安装器 README 为详细依据）：解压前逐条做 canonical 路径校验（必须位于安装目录内）；覆盖前把旧程序文件/旧卸载程序/旧快捷方式/旧字体移入安装目录旁的 `.ClassPilot-rollback-*`（失败回退临时目录），失败时 `Rollback` 移回原位，成功后 `Commit` 删除；进度只增不减（72% 字体阶段后继续递增）；旧快捷方式/旧自启项清理与迁移只在关键步骤成功后执行（`RemoveLegacyInstallation` 调用旧卸载器不可回滚，失败只记日志）。
  - 可选模型下载（`ModelDownloader.cs`）：Qwen2.5 0.5B / 1.5B GGUF，按内存自动选择；`.part` + HTTP Range 断点续传、有限重试（4 次，退避 2/4/6 秒）、头部/空闲超时 60 秒；完成后校验**精确大小与 `GGUF` 魔数**再原子改名；已有同名文件同样按大小 + 魔数校验；网络失败/取消保留 `.part`，校验失败/416 删除 `.part`；界面可取消并有失败提示。
- **老师单文件远端客户端** `src/ClassPilot.Remote`：`ClassPilotRemote.exe`（Release 资产 `ClassPilotRemote-*.exe`），普通用户权限；配置在 `%APPDATA%\ClassPilotRemote`；HKCU Run 开机自启（`--minimized`）；关闭窗口最小化到托盘；永久密钥自动重连；主端/学生传旨以全屏 `AlertWindow` + 提示音 + 中文朗读提醒（`SystemVolume.cs` 临时提升并恢复系统音量）；「更多功能」面板复用主端接口完成课表/传旨/抽签/计时。
- **手机遥控与中继**：主端 `RemoteControlService` 内嵌本地 HTTP 服务（默认端口 17890）；`RemoteRelayClient` 主动长连 gy7 中继 `wss://gy7.tail98ac9d.ts.net/banji/agent`。`relay/server.js`（Node 零依赖）支持多教室房间：`https://gy7.tail98ac9d.ts.net/banji/<房间码>/`，房间密钥只保存在主端；旧单教室模式兼容。手机页面分现代页 `RemotePage.cs` 与旧浏览器 ES5 页 `RemoteLegacyPage.cs`（`?legacy=1`）。

### 0.2 窗口模型（`src/ClassPilot/Views` 与 `Core/Tray`）

- `PetWindow`：宠物本体、头顶/侧边三角、功能区、蓝色把手（v1.5 起隐藏/空闲收起的贴边把手）、气泡锚点；**不再承载课表**（v1.6 起拆出）。
- `TimetablePanelWindow`（v1.6.0）：独立课表窗口——完整课表/折叠卡/值日行/放学后 60 分钟轮值/专注便签/拖动/缩放。位置单独保存 `PanelWindowLeft/Top`（DIP，null=自动）；拖动/空闲折叠/菜单折叠都会同步宠物三角朝向（v1.14.1）。
  - **专注便签（当前实现）**：上课专注态 = 上课后 30 秒至下课前 30 秒；课表变成 **白色实心方角标签 + 靠屏幕边缘一侧的主题蓝细条**，深色文字，**无模糊/渐隐/压暗**（v1.6.0 最终实现；v1.6 契约草稿里的渐变模糊/压暗已废弃）。9 种摆法：4 个水平 + 4 个竖直 + `Free`；长度 `FocusNoteLengthPercent` 20%～80%（默认 35%）。`FocusNoteDimPercent/BlurRadius` 仅作为旧设置字段保留兼容，当前外观不使用。v1.11 起点击便签降到 10% 透明度、5 分钟后恢复，再点立即恢复。
- `NoticeBubbleWindow`：上课/下课/大课间/午休/放学气泡提醒。**不拦截鼠标（点击穿透到 PPT 等下方窗口），不能点击收回，只在 `NoticeBubbleHoldSeconds`（默认 7，2～30）后自动收回**；午休开始标题为「午休」（v1.14.1）。`BubbleWindow` 只用于对话/抽签结果/计时显示等。
- 全屏强提醒：`TimerTimeoutWindow`/`FullscreenNoticeWindow`（计时器超时）、`NapReminderWindow`（可选 12:50 午间）、`RemoteDecreeWindow`（传旨：全屏高斯模糊 + 约 4 秒提示音 + 系统音量提升后恢复 + 中文朗读；v1.13 起学生→主端传旨自动排队）。`AlertWindow` 在远端客户端工程内。
- 功能窗口：`SettingsWindow`（含 13 项首次配置向导模式、可滚动的左侧导航、动态版本号）、`WizardChoiceWindow`、`DashboardWindow`、`RosterWindow`/`RosterImportWindow`/`ManualRosterDialog`、`TimetableWindow`/`TimetableImportWindow`/`PeriodSettingsWindow`/`DayPeriodsWindow`（当天临时时间表）、`DutyWindow`/`DutySetupWizard`、`SeatChartWindow`、`BigPickWindow`、`GroupScoreWindow`、`EndOfDayWindow`、`AiCommandWindow`/`AiProviderWindow`/`AiModelDialog`/`ChatWindow`、`RemoteControlWindow`/`RemoteMessagesWindow`、`UpdateWindow`、`DonateWindow`、`GroupingWindow`、`RingCalibrationWindow`、`ChatWindow` 等。
- `Core/Tray/TrayService.cs`：系统托盘图标（v1.6 起）——显示/隐藏宠物与课表、全部显示并拉回工作区、设置、退出等。
- 高 DPI：PerMonitorV2；窗口位置按主屏工作区计算；显示设置变化时把宠物与课表拉回工作区。

### 0.3 服务与模块（`Core/Boot/AppServices.cs`、`Core/Abstractions`）

- 原有核心：`Settings`、`Rosters`、`Picker`（CSPRNG 公平抽签，v1.14.1 起间隔规则按“最近 4 次抽取涉及的人”）、`Timetable`、`Schedule`、`Clock`、`Timers`、`Audio`、`Notices`。
- v1.1～v1.4：`Grouping`、`Growth`、`Backup`、`Ai`、`Duty`、`WeekParity`、`Seating`（`Core/Seating/SeatChart.cs`、`SeatChartExporter.cs`：列/排/护法位、换列/排内轮换、换座位提醒、A4 横向 XLSX 导出）。
- `Core/Updates/AutoUpdateService.cs`：每次启动检查 GitHub `winter-QB/ClassPilot` 最新正式版（预发布不参与，检查不可关闭）；发现新版提示立即更新 / 明天提醒（`UpdateSnoozeUntil`）/ 跳过此版本（`UpdateSkippedVersion`）；立即更新下载安装包、退出、静默覆盖安装并重启。
- `Core/Remote`：`RemoteControlService`（权限策略 `RemoteControlPolicy`、请求守卫 `RemoteRequestGuard`、配对/会话）、`PermanentAccessStore`（永久授权密码，只显示一次；删除即吊销会话）、`RemoteMessageStore`（`remote-messages.json` + `remote-files/` + `uploads/` 分片；v1.12.1 定向发送与设备 ID；v1.13 保留条数上限默认 500，超出顶掉最早记录并删除对应附件；启动清理 >24 小时的分片；v1.14.1 零字节上传、过期 `uploadId` 返回 400）、`RemoteRelayClient`、`RelayUrls`、`RemotePage`、`RemoteLegacyPage`。
- `Core/Ai`：`AiService`（LLamaSharp 0.30 + CPU 后端，本地 GGUF；模型目录 `%APPDATA%\ClassPilot\models`；下载/加载/卸载/生成锁；v1.14.1 卸载等待生成锁并持锁重取快照、选错路径不破坏已加载模型、外部 GGUF 只卸载不删除）、`AiCommandService`（自然语言 → 受限动作计划 → 预览确认；倒计时支持秒数；加分走 `RosterService.AddPoints`；不读写文件/不执行 shell/不改白名单外设置）、`AiProviderWindow` 支持本地 Qwen 或 DeepSeek 官方 API（Key 仅存本机 `settings.json`）。
- 其他：`Core/IO/SafeJsonStore` 原子写；`Core/Infrastructure/AppPaths`（数据目录、QA 后缀隔离、旧目录兼容）；`Core/Notices`；`Core/Backup`（`.classpilot` 备份/完整备份/恢复后禁写并自动重启）。

### 0.4 数据文件与旧名兼容

`%APPDATA%\ClassPilot\`（`AppPaths`）：

| 文件/目录 | 内容 |
| --- | --- |
| `settings.json` | 设置（含 `SetupWizard*`、`SemesterFirstWeekMonday`、单双周、值日、AI、远程、更新跳过/提醒、专注便签等） |
| `rosters.json` | 花名册与课堂积分 |
| `timetable.json` | 周课表 + 课堂时段 + 午休（SchemaVersion 2，含 `WeekType`/`WeekParity`） |
| `overrides.json` | 临时换课 + 当天临时时间表（v1.7 起含当天时段覆盖） |
| `pick-history.json` / `pet-growth.json` / `duty.json` | 抽签历史 / 养成 / 值日轮值 |
| `remote-messages.json`、`remote-files/`（含 `uploads/`） | 主端双向消息记录（默认保留 500 条）与附件/分片 |
| `models/`、`logs/` | 本地 GGUF 模型（不随安装包分发）/ 运行日志 |

- 老师远端客户端配置：`%APPDATA%\ClassPilotRemote\config.json`（永久密钥、已配对设备、语音提醒开关）。
- 备份：`.classpilot`（zip，含 manifest 与 `BackupService.DataFiles`：settings/rosters/timetable/overrides/pick-history/pet-growth/duty/remote-keys；**不含 `remote-messages.json` 与 `remote-files/`**；v1.7.1 起另有「完整备份」打包程序+字体+同样这组 JSON 数据）。
- **v1.14.0 更名与兼容**：数据目录、远端配置目录、默认安装目录、卸载/应用注册表、快捷方式、可执行文件名、项目/命名空间、资产名统一为 ClassPilot；首次启动若新目录不存在而旧目录存在，自动复制旧数据与远端配置（跳过旧 `logs/` 与 `models/`）；旧扩展名备份仍可打开；自动更新兼容旧资产名；安装器会清理旧快捷方式并把旧自启项迁移为 `ClassPilot`。旧目录名仅保留在 `AppPaths` 等迁移代码中。gy7 公网中转沿用 `/banji/` 路径。

### 0.5 版本演进要点（v1.7–v1.14.1）

- **v1.7**：临时修改当天时间表（`DayPeriodsWindow`）、可选午间 12:50 强提醒（默认关）；**v1.7.1**：完整备份（换电脑用）、下课倒计时标签淡化。
- **v1.8**：自动更新；手机遥控/公网中继/永久授权密码/传旨正式转正。**v1.9**：多教室房间、新图标（罗盘 C）、旧浏览器兼容页、刷新/耗电优化、自愿捐赠入口、设置导航滚动。
- **v1.10**：座位表、大屏抽签、小组积分榜、今日收尾、AI 指令、AI 服务设置（DeepSeek API）、安装器可选模型下载；**v1.10.1/1.10.2**：传旨提示音与系统音量自动恢复、`requireAdministrator`、单文件压缩（安装后约 480→374MB），并撤销生硬动画恢复即时切换。
- **v1.11**：13 项首次配置向导（可跳过/续配）、时间彩蛋（2s→0、静止 7s、2s 恢复）、传旨朗读（SAPI/Piper，失败回退）、专注便签淡化、下课恢复课表。
- **v1.12 / v1.12.1**：主端↔远端/网页双向消息与分块附件、单文件 Windows 远端客户端、发送对象选择与消息隔离（设备 ID）。**v1.13**：学生→主端全屏传旨排队 + 提示音 + 朗读；老师端永久密钥重连/自启/托盘/已读游标；附件必须确认接收（另存先写 `.classpilot-part`，成功再替换）；对话保留条数可调。
- **v1.14.0**：全面更名与旧数据/配置/备份/更新兼容。**v1.14.1**：恢复备份后禁写并自动重启、重启先释放互斥量；远端选中消息确认接收附件、旧手机页显示/隐藏按钮、0 字节上传、过期分片清理、删除永久密钥即吊销会话；AI 卸载等待生成锁+持锁重取快照、选错路径不破坏已加载模型、倒计时秒数、外部 GGUF 不删除；抽签最近 4 次口径、午休气泡、重复课表保留末条、积分榜副标题、折叠三角同步、节次唯一索引、今日收尾应用明日临时调整与单双周口径、设置导航与动态版本号；`capture-window.ps1`/`verify-ai-singlefile.ps1` 脚本修复；新增 `RegressionV1141Tests` 7 项，全量测试 428 项通过。

### 0.6 构建、自测与文档入口（摘要）

- 构建：`powershell -ExecutionPolicy Bypass -File build\build.ps1`（参数 `-SkipTests` / `-SkipPortable` / `-KeepTemp` / `-SmokeTest`）。
- 安装器自测：`build\selftest-installer.ps1` —— 检测到真实安装默认拒绝运行，需显式 `-Force` 且先备份 HKCU 相关键/字体注册表/快捷方式/字体文件，结束后恢复；失败在 `finally` 中自动静默卸载/清理测试安装；只管理自己启动的安装器进程和测试目录里的 ClassPilot。
- 发布版 AI 验证：`build\verify-ai-release.ps1` —— 隔离数据目录 `%APPDATA%\ClassPilot-qa-<Suffix>`，`finally` 清理该目录与临时解压目录并恢复原 `CLASSPILOT_INSTANCE_SUFFIX`；命令超时先结束再取退出码，日志读全量。
- 桌面发布：`build\make-desktop-release.ps1` —— 版本读取失败即报错（不回退），校验 dist 安装程序/便携版的 ProductVersion 与 csproj 一致；已存在输出目录仅在确认是本项目 Release 输出时自动清空，否则需 `-Force`；非默认父目录的 `-OutDir` 交互式二次确认、非交互需 `-Force`。
- 截图/QA：`tools\qa.ps1`、`tools\capture-window.ps1`（默认 PrintWindow 离屏抓取；`-ScreenCapture` 回退屏幕截图，finally 恢复前台窗口与原置顶状态）、`capture-window2.ps1`、`capture-pet.ps1`（只管理自己启动的背景窗 PID）、`capture-focus-note.ps1`（屏幕取 `PrimaryScreen.WorkingArea`，进程路径由仓库根推导，finally 清理）。`build\crop_*_screenshots.py` 是历史 `logs\` 截图再生成工具，不是当前界面生成器。
- 文档：README（用户向）、RELEASE_NOTES-vX.Y.Z.md（发布说明）、`src/ClassPilot.Installer/README.md`（安装器细节）、`docs/`（设计文档；`docs/archive/original-dev/` 为历史调研产物，非构建输入）。

---

# 历史契约存档（2026-10 ~ 2026-11，多智能体开发期）

> **以下第 1–15 节为历史存档，不再是当前契约。** 多智能体分工/写作用域/冻结接口等只适用于当时的开发阶段；其中与当前实现冲突之处，以第 0 节为准。各节中已用「历史 / 已更新」标注明显被取代的内容。


## 1. 技术栈与目录

- C# / .NET 8 / WPF，自包含发布 win-x64（`self-contained`，不依赖客户机 .NET）。
- 本地 SDK：`D:\Program\workshop\ClassPilot\.dotnet\dotnet.exe`（不要用系统 dotnet，系统没有）。
- 解决方案：`ClassPilot.sln`；主工程 `src/ClassPilot/ClassPilot.csproj`；测试 `src/ClassPilot.Tests/`（控制台测试运行器，不依赖 NuGet）；安装器 `src/ClassPilot.Installer/`。
- 运行数据目录：`%APPDATA%\ClassPilot\`（settings.json / rosters.json / timetable.json / overrides.json / logs）。
- 字体：`src/ClassPilot/Assets/Fonts/HarmonyOS_Sans_SC_*.ttf`（已从用户提供的 zip 解压），嵌入资源 + 安装器安装到系统。
- 音频：`src/ClassPilot/Assets/Audio/*.wav`（清醒一下吧，自合成避免版权问题）。
- 图标：`assets/icons/*.ico|png`，最终产物 `dist/`。

### 构建命令（所有人统一）

```powershell
cd D:\Program\workshop\ClassPilot
.\.dotnet\dotnet.exe build ClassPilot.sln -c Debug
.\.dotnet\dotnet.exe run --project src\ClassPilot.Tests\ClassPilot.Tests.csproj -c Debug
.\.dotnet\dotnet.exe run --project src\ClassPilot\ClassPilot.csproj -c Debug
```

如果 `build` 因为别人的文件暂时失败：只修自己作用域内的错误，不要改别人的文件；在 `.\logs\` 无日志需求时直接重试。
UI 截图验证脚本：`tools\screenshot.ps1`（Lead 提供）。

## 2. 文件所有权（写作用域）【历史：多智能体并行开发期的分工表，已失效】

| 负责人 | 写作用域 |
|---|---|
| Lead | `ClassPilot.sln`, `src/ClassPilot/ClassPilot.csproj`, `src/ClassPilot/App.xaml*`, `AssemblyInfo.cs`, `Core/Models/**`, `Core/Settings/**`, `Core/Abstractions/**`, `Core/IO/**`, `Core/Infrastructure/**`, `Resources/**`, `Core/Boot/AppServices.cs`, `Core/Boot/ClassClock*.cs` 之外见下, `tools/**`, 根目录 md |
| `core-roster` | `src/ClassPilot/Core/Roster/**（命名空间 ClassPilot.Core.Rosters）`, `src/ClassPilot/Core/Picker/**`, `src/ClassPilot/Views/RosterWindow.*`, `src/ClassPilot/Views/RosterPickerFlyout.*`, `src/ClassPilot/Views/RosterImportWindow.*`, `src/ClassPilot/Views/ManualRosterDialog.*`, `src/ClassPilot.Tests/Roster*.cs`, `src/ClassPilot.Tests/Picker*.cs` |
| `core-schedule` | `src/ClassPilot/Core/Timetable/**`, `src/ClassPilot/Core/Schedule/**`（含 ClassClock）, `src/ClassPilot/Core/Notices/**`, `src/ClassPilot/Views/TimetableWindow.*`, `src/ClassPilot/Views/TimetableImportWindow.*`, `src/ClassPilot/Views/PeriodSettingsWindow.*`, `src/ClassPilot/Views/FullscreenNoticeWindow.*`, `src/ClassPilot.Tests/Schedule*.cs`, `src/ClassPilot.Tests/Timetable*.cs` |
| `pet-ui` | `src/ClassPilot/Views/PetWindow.*`, `src/ClassPilot/Views/BubbleWindow.*`, `src/ClassPilot/Views/MenuFlyout.*`, `src/ClassPilot/Controls/Pet/**`, `src/ClassPilot/Core/Quips/**`, `src/ClassPilot.Tests/Quip*.cs` |
| `features-ui` | `src/ClassPilot/Core/Timers/**`, `src/ClassPilot/Core/Audio/**`, `src/ClassPilot/Controls/Toolbar/**`, `src/ClassPilot/Views/TimerDialog.*`, `src/ClassPilot/Views/TimerTimeoutWindow.*`, `src/ClassPilot/Views/SettingsWindow.*`, `src/ClassPilot/Views/DashboardWindow.*`, `src/ClassPilot.Tests/Timer*.cs` |
| `packaging` | `src/ClassPilot.Installer/**`, `build/**`, `assets/**`, `README.md`, `dist/**`, `src/ClassPilot.Tests/Installer*.cs` |

Lead 会先放好**可编译的占位窗口/服务**（stub），对应负责人直接**整体覆盖**该文件即可；stub 只是保证其他人能编译。新增文件自由，但不要改别人的文件。

## 3. 进程/窗口模型（v1.0 历史；当前窗口模型见第 0.2 节）

- 单实例（**历史，已更新**）：当时为 `Mutex("ClassPilot.SingleInstance")` + 管道 `ClassPilot.Ipc`；当前为 **`Local\ClassPilot.SingleInstance` + 可选 `.后缀`**（`CLASSPILOT_INSTANCE_SUFFIX`），管道 `ClassPilot.Ipc.<后缀>`，见第 0.1 节。
- 宠物窗 `PetWindow`：`WindowStyle=None, AllowsTransparency=True, Background=Transparent, Topmost=True, ShowInTaskbar=False, ShowActivated=False`，吸附屏幕右侧、任务栏上方，可拖动。
- 气泡窗 `BubbleWindow`（**历史**）：独立置顶窗，只用于对话气泡/抽签结果/计时显示；**v1.3 起上下课提醒改由 `NoticeBubbleWindow` 显示，不拦截鼠标（点击穿透）、只在停留秒数后自动收回**。
- 全屏提示 `FullscreenNoticeWindow`（**历史**）：v1.0 用于上下课全屏提示；**v1.3 起上下课不再全屏**，v1.7 起午间强提醒为可选，当前全屏仅用于计时器超时、可选午间强提醒与传旨等。
- 计时器超时 `TimerTimeoutWindow`：全屏高斯模糊 + 居中“计时器超时” + 关闭按钮，15 秒自动关。
- 所有置顶窗口显示时需要用 `NativeMethods.SetWindowPos(HWND_TOPMOST)` + `ShowActivated=false` 重新压顶，避免被 PPT 放映抢焦点后掉层。
- 高 DPI：`app.manifest` PerMonitorV2；XAML 用设备无关单位（96dpi）。
- 分辨率无关：一律按 `SystemParameters.PrimaryScreenWidth/Height` 与工作区 `SystemParameters.WorkArea` 定位，不写死 1440×960。

## 4. 核心契约（`ClassPilot.Core.Abstractions`，Lead 冻结）【历史：v1.0 接口清单；后续新增的 Duty/WeekParity/Ai/Remote/Seating/Updates 等见第 0.3 节】

所有服务由 `AppServices.Current` 暴露（见 `Core/Boot/AppServices.cs`）：

```csharp
ISettingsService Settings;      // AppSettings 读写、Changed 事件、Update(mutate)、ResetToDefaults()
IRosterService Rosters;         // 花名册 CRUD、导入预览/导入、Active
IPickService Picker;            // 抽签（约束公平）、RecentPicks、Picked 事件、ResetSession()
ITimetableService Timetable;    // 课表导入/编辑/临时换课/课堂时段/午休
IScheduleService Schedule;      // SnapshotAt(now) -> ScheduleSnapshot（纯函数，可注入时间）
IClassClock Clock;              // 250ms Tick + 上下课/放学 Transition 事件
ITimerService Timers;           // 倒计时/正计时，Tick 事件
IAudioService Audio;            // PlayRandomSting()（清醒一下）
INotificationService Notices;   // 全屏上下课提示/计时器超时
```

窗口打开统一走 `AppServices.Current.ShowSettings()/ShowDashboard()/ShowRosterManager()/ShowTimetableEditor()/ShowTimerDialog(TimerKind)`。
退出走 `AppServices.Current.Shutdown()`。

### 抽签规则（必须单测覆盖）

1. 课堂时长 `Settings.Current.ClassDurationMinutes`（默认 45，可自定义，秒级）为约束窗口。
2. 任意滚动窗口内：某人被抽次数 ≤2，**除非**该窗口内全员都已至少被抽 1 次；
3. 同一个人两次被抽之间**至少间隔 4 次其他人的抽取**；
4. 不用伪随机玩具算法：使用 `RandomNumberGenerator`（CSPRNG）在满足约束的候选集合中等概率抽取，并用“最近最少被抽优先”的加权兜底（约束不可满足时，按间隔/次数最优解抽取，绝不死锁）；
5. 抽签结果通过 `Picked` 事件广播；姓名/学号/两者按 `Settings.Current.PickDisplay` 或花名册覆盖设置显示。
6. 每节课开始（ClassClock.Transition=ClassStarted）可重置“本节课窗口内”的计数；滚动窗口仍按时间戳判断。历史 `PickRecord` 持久化到 `%APPDATA%\ClassPilot\pick-history.json`。

### 时间与课表规则

- `IScheduleService.SnapshotAt(DateTime now)` 纯函数，不依赖真实时钟；所有时间计算都要可测试。
- 课表结构：`WeekTimetable { Periods: List<ClassPeriod>{Index,Name,Start,End}, Breaks: List<BreakSegment>, Days: Dictionary<DayOfWeek, List<TimetableEntry>> }`。
- 课堂时段/午休可自定义；默认周一~周五 8 节课 + 午休。
- 铃声误差 `BellOffsetSeconds ∈ [-60, 60]`，默认 0；**仅在展示/触发上下课提示时对课表时间做偏移**（程序显示时间与真实铃声对齐），底层时间不变。
- 快照包含：当前课、下一节课、距下课、距上课、距放学、剩余节数、当天列表、强调项（下一节课；该节课开始后 10 分钟内仍强调，之后转“历史”普通样式）、`Phase ∈ {NoTimetable, BeforeSchool, InClass, Break, LunchBreak, AfterSchool}`。
- 临时换课：`DayOverride { Date, CourseReplacements: Dictionary<int,string?>, CancelledPeriods: HashSet<int>, Note }`，按日期优先于周课表。
- 上下课提示触发：`ClassClock.Transition` 在跨过（含误差偏移后的）上课/下课/放学时刻时触发一次；精确到秒；程序挂起/休眠恢复后不能补放一堆过期提示（只触发当前时刻最近的）。

### 计时器

- `ITimerService`：倒计时/正计时二选一；`StartCountdown(TimeSpan)` / `StartStopwatch()` / `Cancel()` / `AcknowledgeExpiry()`。
- 每 100～250ms 发 `Tick`；倒计时归零发 `Expired`（只一次），`AppServices.Current.Notices.ShowTimerTimeout()` 由 Lead 接线（TimerService 只发事件）。
- 正计时无超时提醒；可取消；取消后恢复空闲。
- 显示：`TimerSnapshot.DisplayText`（`mm:ss`，超 1 小时 `h:mm:ss`）。

### 抽签/气泡/功能性 UI 的协作点

- 抽签结果：`IPickService.Picked` → PetWindow 显示 10 秒气泡（10 秒由 PetWindow 控制）。
- 计时：PetWindow 订阅 `ITimerService.Tick/StateChanged` 在气泡区域显示。
- 功能区按钮由 `features-ui` 的 `Controls/Toolbar/FunctionsBar` 实现，宠物窗直接 `<toolbar:FunctionsBar/>` 嵌入；按钮文案/顺序：抽签(+)、倒计时、正计时、清醒一下。倒计时/正计时按钮在计时中变成“取消计时”并显示强调样式。
- 菜单折叠面板由 `pet-ui` 的 `MenuFlyout` 实现；选项至少含：显示仪表盘、设置、花名册管理、课表管理、宠物大小（无极滑块+手动输入）、按钮透明度、始终置顶开关、开机自启（可选）、杀死整个程序。

## 5. 视觉规范（默认值，全部可在设置里改）

按钮：圆角矩形 R=8（Win11 输入法预览框观感），透明背景，边框 1.5px，右下 45° 阴影偏移 4px。
- 常态：字/边框 `#317FFF`，透明度 10%
- 悬浮：`#5998FF`，0%
- 按下：`#0051D6`，0%
- 强调：`#FF3030`，0%（如“取消计时”）
- 右键：保持悬浮样式，无额外反馈。
- 自定义入口需有“恢复默认”，已默认时提示“已经是默认了！”，否则“恢复默认成功！”。

气泡（**历史默认值**）：圆形/大圆角，白底 50% 透明（可调），可选高斯模糊，2px `#3E6BFF` 描边，文字 `#2E69FF`，字号随字数自适应；弹出有动画；文字打字机效果（不能肉，间隔 20～40ms/字，可跳过）。**已更新：v1.1 起默认纯白不透明、关闭高斯模糊；v1.3 起上下课气泡为 `NoticeBubbleWindow`（不拦截鼠标、按停留秒数自动收回）。**
- 抽签样式：顶部左对齐小字号 Thin “抽中的是”，中间固定字号 Bold 居中“学号”，下面灵活大字号 Bold 居中“姓名”。
- 气泡最高层（Topmost + 重新压顶）。

宠物（**历史**）：简单几何图形，两只眼睛，无鼻子嘴巴，橙色小东西；**已更新：v1.1 起为方形雾蓝小方块（`#8FB6F2` / `#6E96DA`），橙色方案废弃**；被点击（摸一摸）触发对话气泡；抽签/计时显示时气泡被征用。
- 宠物整体缩放（**历史**）：`Settings.UiScale`；**已更新：v1.2 起拆分为 `PetScale`（宠物本体）与 `PanelScale`（课表/面板），`UiScale` 仅保留兼容**。
- 课表面板：展开当天课表（每行一节，下一节强调色 `#FF3030`，上课 10 分钟后转普通），两头顶小三角（一个折叠/展开课表，一个菜单），左下角小三角（向左展开功能按钮）。
- 常驻信息框：每项一行，含 距上课/距下课、距放学+还剩几节；下课时把“距下课”行替换成“下课超时 mm:ss”显示 15 秒后恢复。

字体：HarmonyOS Sans SC，权重 Thin/Light/Regular/Medium/Bold/Black 各自 FontFamily 资源：
`Font.Thin/Light/Regular/Medium/Bold/Black`（Lead 在 `Resources/Theme.xaml` 提供）。

## 6. 数据文件（**历史 v1.0 清单；当前数据文件见第 0.4 节**）

- `settings.json`：AppSettings 序列化（System.Text.Json，camelCase，容错读取旧版本）。
- `rosters.json`：花名册列表。
- `timetable.json`：周课表 + 课堂时段 + 午休。
- `overrides.json`：临时换课（按日期）。
- `pick-history.json`：抽签历史（保留最近 30 天）。
- 写文件统一走 `Core/IO/SafeJsonStore.cs`（原子写：写 .tmp → File.Replace），避免损坏。

## 7. 测试与验收

- `src/ClassPilot.Tests` 是控制台程序：`dotnet run --project src/ClassPilot.Tests`，输出 `PASS/FAIL` 与退出码；每个 teammate 必须为自己的核心算法加测试（抽签约束统计 5000 次、导入格式、时间边界、计时器、设置 round-trip）。
- 测试不得依赖真实时间/网络/真实屏幕；对时间使用注入 `Func<DateTime>`。
- 验收硬指标：抽签 5000 次无约束违例；课表导入 4 种布局样例全部识别；上下课切换在 `[t-1s, t+1s]` 边界只触发一次；铃声误差 ±60s 生效且默认 0；设置恢复默认提示文案正确；宠物/气泡/全屏提示截图通过。
- 交付：`dist\ClassPilot安装程序.exe`（内含字体+本体，可安装、可卸载），`dist\ClassPilot.exe` 便携版（可选），`README.md`。

## 8. 协作纪律【历史：多智能体协作期约定，已失效】

1. 只写自己作用域；跨作用域需求发给 Lead（`send_message`）。
2. 每次提交前跑 `dotnet build`，自己作用域内不留编译错误；构建失败可能来自别人正在写的文件，重试或只查自己文件。
3. 不要 `git` 操作、不要 `dotnet publish`、不要动 `dist/`（packaging 除外）。
4. UI 线程：所有窗口/服务 UI 操作走 `Application.Current.Dispatcher`；定时器用 `DispatcherTimer`。
5. 异常不得吞：统一 `Log.Error(ex)` 写 `%APPDATA%\ClassPilot\logs\`。
6. 完成后在共享任务板标记完成，并给 Lead 发一条自包含总结（文件、接口、测试结果、待集成点）。

## 9. 补充约定（2026-10-30，用户反馈后）【历史；当前仅保留其设计背景，均已按后续版本更新】

1. **宠物外观（历史：v1.0 的橙色方案已被 v1.1 方形雾蓝方案取代）**：极简，**眼睛就是两个纯黑实心小圆点**；不要腮红、不要鼻子、不要嘴巴、不要眼白/高光/瞳孔。`PetStyleSettings.ShowCheeks` 默认已关闭。眨眼动画可以有，但整体保持简洁。
2. **窗口构造契约**：所有窗口必须保留**无参构造函数**（AppServices 通过无参构造创建），并保留以下属性（缺一不可）：
   - `TimerDialog.InitialKind`（`ClassPilot.Core.Models.TimerKind`）
   - `RosterImportWindow.InitialFilePath` / `TimetableImportWindow.InitialFilePath`（`string?`）
   - `SettingsWindow.InitialSection`（`string?`）
   可以新增属性，不能删除/改签名。窗口内统一通过 `AppServices.Current` 取服务。
3. **单实例与构建**：构建/运行前先 `Get-Process ClassPilot -ErrorAction SilentlyContinue | Stop-Process -Force`（exe 被占用会导致编译失败）。UI 验证统一用 `tools\qa.ps1`：`restart` → `cmd --cmd ...` → `screenshot -Out logs\xxx.png` → `stop`。多人同时验证会互相抢实例，遇到失败等 10 秒重试即可。
4. **不要修改** `Core/Models/**`、`Core/Settings/**`、`Core/Abstractions/**`、`Core/Boot/AppServices.cs`、`App.xaml*`、`Resources/**`、`ClassPilot.csproj`、`ClassPilot.sln`。确实需要加接口/字段时，先 send_message 找 Lead。
5. 组件内新增样式/资源字典放在自己的目录内（如 `Views/` 下的 `XxxStyles.xaml`），在窗口里 merge，不要动 `Resources/Theme.xaml`。
6. 中文字体统一用 `{StaticResource Font.Thin/Light/Regular/Medium/Bold/Black}`；用 `Font.Bold` 时同时 `FontWeight="Bold"`。禁止硬编码 `FontFamily="Microsoft YaHei"` 等。
7. 所有用户可见文案用简体中文；报错要用友好中文，不要直接抛英文异常给用户看。
8. **时间/随机/文件 IO 逻辑必须可测**：服务构造函数允许注入 `Func<DateTime> now`；随机用 `RandomNumberGenerator`；测试里用假时间。
9. 开发/QA 命令（首实例运行中时，第二个实例会把命令转发给首实例）：
   - `--cmd seed-demo` 生成演示花名册/课表
   - `--cmd pick` 触发抽签；`--cmd timer countdown 120` / `stopwatch` / `cancel`
   - `--cmd notice start|end|timeout` 预览全屏提示
   - `--cmd settings|dashboard|rosters|timetable|periods` 打开窗口
   - `--cmd expand true|false`、`--cmd scale 1.5`、`--cmd exit`

## 10. 第二轮需求契约（2026-11-06，Lead 已实现共享层）【历史；其中“不做单双周/值日”已被 v1.4.0 取代——两者均已实现，见第 13 节】

**用户修改意见**：① 宠物改方形/扁扁/两只方形手+两只方形脚，不要圆形、不要橙色；② 气泡多行文字叠字 bug + 气泡改白底、不要高斯模糊；③ 上课提醒必须能自动关闭；④ 课表/信息框去掉卡片背景，纯文字悬浮桌面、文字周围重高斯模糊压暗背景提高可读性。
**新增功能**（用户点名）：一键备份/恢复、考试倒计时牌、随机分组、点名积分、铃声校准（“铃声又慢了”智能侦测）、宠物养成、本地离线台词生成器。**不做**：单双周/分层课表、值日/课代表轮值（等用户另行说明）。

### 10.1 新增共享模型（`Core/Models/Extras.cs`，已实现）
- `CountdownEventItem { Id, Name, Date(DateOnly), Enabled, Color }` + `DaysLeft(today)`
- `ClassBoundary { Time, Kind(ClassStart/ClassEnd/SchoolEnd), Title, PeriodIndex }`
- `GroupingOptions { GroupCount, BalanceByScore, Title }`、`GroupingResult { Title, RosterName, TotalStudents, Groups, ToPlainText() }`、`StudentGroup { Index, Name, Students, AverageScore }`
- `StudentPoints { RosterId, StudentKey, StudentName, StudentId, Points }`
- `PetGrowthStats { FirstUseDate, LastUseDate, DaysUsed, SessionCount, PatCount, PickCount, GroupCount, NoticeCount, Achievements }`
- `Achievement { Id, Title, Description, UnlockedAt }`、`BackupInfo { CreatedAt, AppVersion, RosterCount, StudentCount, HasTimetable, HasSettings, Files }`

### 10.2 新增/变更服务契约
- `IRosterService` 新增：`AddPoints(rosterId, studentKey, delta)`、`ResetPoints(rosterId)`、`TopPoints(rosterId, count)`；`Student` 新增 `Points`。
- `IScheduleService` 新增：`UpcomingBoundaries(now, count)`（返回未来上课/下课/放学边界，已应用铃声误差）。
- 新服务（`AppServices.Current` 暴露）：`IGroupingService Grouping`、`IPetGrowthService Growth`、`IBackupService Backup`。
- `AppServices` 新增方法：`ShowGroupingWindow()`、`ShowRingCalibrationWindow()`、`RestartApplication()`；启动时 `Growth.RecordSessionStart()`；`Picker.Picked` 已自动 `Growth.RecordPick()`；上下课提示已自动 `Growth.RecordNotice()`。**不要重复接线**。
- 宠物摸头请调用 `AppServices.Current.Growth.RecordPat()`（受 `Settings.EnableGrowth` 控制）。
- 新增 QA 命令：`--cmd grouping|ring-calibration|backup-export <path>|backup-inspect <path>|backup-import <path>|restart|set-notice-duration <s>`。

### 10.3 默认值变化（Lead 已改）
- `Bubble.UseBlur=false`、`Bubble.OpacityPercent=0`（完全不透明白底）；气泡多行叠字根因：`BubbleWindow.xaml` 的 `LineHeight="1.45"` 是**绝对像素**（1.45px 行高），必须改为字号倍数换算（约 20px）或删除。
- `PetStyleSettings` 默认雾蓝色方形配色：BodyColor `#8FB6F2`、BodyShadeColor `#6E96DA`、BellyColor `#B7CFF7`；仍保留两个纯黑圆点眼睛、无腮红/鼻子/嘴巴/高光。
- 新增 `AppSettings` 字段：`ShowCountdownOnPet=true`、`CountdownEvents`、`UseLocalQuipGenerator=true`、`EnableGrowth=true`。

### 10.4 第二轮文件作用域
| 负责人 | 新增/变更 |
|---|---|
| `pet-ui` | `Views/PetWindow.*`、`BubbleWindow.*`、`MenuFlyout.*`、`Controls/Pet/**`、`Core/Quips/**`、`Core/Growth/*`（完善） |
| `features-ui` | `Views/SettingsWindow.*`、`DashboardWindow.*`、`Controls/Toolbar/**`、`Core/Backup/**`（完善）、新增 `Views/BackupWindow.*`（如需要） |
| `core-roster` | `Core/Roster/**`、`Core/Grouping/**`、`Views/RosterWindow.*`、`Views/GroupingWindow.*` |
| `core-schedule` | `Core/Schedule/**`、`Core/Notices/**`、`Views/FullscreenNoticeWindow.*`、`Views/RingCalibrationWindow.*` |
| `packaging` | 图标、README、版本 1.1.0、重新打包 dist、安装器自测 |

窗口统一保留无参构造；`SettingsWindow` 继续保留 `InitialSection`；所有新增窗口由 `AppServices` 统一创建。
**禁止**：修改 `Core/Models/**`、`Core/Settings/**`、`Core/Abstractions/**`、`Core/Boot/AppServices.cs`、`App.xaml*`、`Resources/**`、`ClassPilot.csproj`、`ClassPilot.sln`（需要改先找 Lead）。单双周/值日**不要实现**。

## 11. 第三轮需求契约（v1.2.0，2026-11-06）【历史；面板位置滑块已在 v1.5 移除，改为直接拖动课表】

**用户修改意见**：①「宠物形象」与「头顶课表」大小**分别**调节（以前是整体缩放）；② 宠物头顶课表位置可由用户用**横/纵两个滑块**调整相对位置；③ 本地台词生成器出现“体育这道题”“今天也要和自习好好相处”等不合逻辑搭配，需修复；④ 端侧生成式 AI：内存 16GB（可用约 14GB），可上更大参数模型，并在应用内提供与模型对话的**聊天窗口**。
**版本规则（此后统一）**：语义化版本 `vMAJOR.MINOR.PATCH`；新功能→MINOR（本轮 **v1.2.0**），修 bug→PATCH，不兼容→MAJOR；预发布用 `-rc.N`；不使用 “SP1” 之类后缀。

### 11.1 共享契约（Lead 已实现）
- `AppSettings` 新增：`PetScale`（宠物本体缩放 0.2～5）、`PanelScale`（课表/信息面板缩放 0.4～4）、`PanelOffsetX`/`PanelOffsetY`（面板相对默认位置偏移 DIP，±800）；`UiScale` 保留兼容（默认 1）。
- 新增 `AiSettings Ai`：`ModelPath`/`ModelName`/`LastModelId`/`EnableAiQuips`/`AutoLoadModel`/`Threads`/`ContextSize`/`Temperature`/`MaxTokens`。
- 新服务 `IAiService`（`ClassPilot.Core.Abstractions/Ai.cs`）：`Status/LoadedModelName/LoadedModelPath/ModelDirectory/ModelOptions/StatusChanged/DownloadProgress`、`LoadModelAsync/Unload/TryAutoLoad/DownloadModelAsync/GenerateChatReplyAsync/TryGenerateQuipAsync/TryGenerateGreetingAsync`；DTO：`AiModelOption/AiDownloadProgress/AiChatMessage/AiChatRole/AiModelStatus`。
- `AppServices.Current.Ai` 已接线；`Start()` 调用 `Ai.TryAutoLoad()`；新增窗口方法 `ShowChatWindow()` / `ShowAiModelManager()`。
- NuGet 已加入：`LLamaSharp 0.30.0` + `LLamaSharp.Backend.Cpu 0.30.0`（CPU 推理，win-x64 原生库随发布自解压）。
- 新增 QA 命令：`--cmd chat`、`--cmd ai-models`、`--cmd ai-status`、`--cmd ai-download <modelId>`、`--cmd ai-say <prompt>`。
- 模型目录：`%APPDATA%\ClassPilot\models`；下载源默认 hf-mirror（国内可直连），三档 Qwen2.5 GGUF：0.5B 469MB / 1.5B 1.07GB / 3B 2.01GB。模型**不随安装包分发**，由用户在应用内一键下载或选择本地 gguf。

### 11.2 第三轮文件作用域
| 负责人 | 新增/变更 |
|---|---|
| `ai-chat`（新） | `Core/Ai/**`（替换 stub 为 LLamaSharp 实现）、`Views/ChatWindow.*`、`Views/AiModelDialog.*`、`Tests/Ai*.cs` |
| `pet-ui` | `Views/PetWindow.*`、`MenuFlyout.*`、`Controls/Pet/**`、`Core/Quips/**`：分离缩放/面板偏移、菜单滑块、AI 台词接入、台词语义修复 |
| `features-ui` | `Views/SettingsWindow.*`、`DashboardWindow.*`：新增缩放/位置设置、AI 分区；版本页脚 v1.2.0 |
| `packaging` | v1.2.0 打包、README/RELEASE_NOTES 更新、模型下载说明、安装器自测 |

窗口统一保留无参构造；禁止修改 `Core/Models/**`、`Core/Settings/**`、`Core/Abstractions/**`、`Core/Boot/AppServices.cs`、`App.xaml*`、`Resources/**`、`ClassPilot.csproj`、`ClassPilot.sln`（需改先找 Lead）。

## 12. 第三轮修改契约（v1.3.0，2026-11-06 晚）【历史；v1.3 的“粗弧线/侧边弧”隐藏态在 v1.5 改为贴边蓝色把手；v1.6 起课表拆为独立窗口】

**用户反馈**：上课/下课全屏紫底太炸眼、挡住老师 PPT；除计时器外所有提醒改成**气泡**（灵动冒出→轻柔回弹→定住 7 秒→收回）；**右击宠物**直接调出右侧小箭头菜单；宠物与课表可**分别隐藏**；宠物无动态 10 分钟后**自动收进屏幕侧边变成一道粗弧线**（类似手机悬浮球）；课表无操作 10 分钟自动进入**折叠态**（只显示下节课时间和下节课内容）。
**版本**：v1.3.0（新功能 → MINOR）。

### 12.1 共享契约（Lead）
- `AppSettings` 新增：`HidePet`（手动隐藏宠物本体，保留侧边弧）、`PetIdleCollapseMinutes`（默认 10，0=关闭）、`TimetableIdleFoldMinutes`（默认 10，0=关闭）、`NoticeBubbleHoldSeconds`（默认 7）。隐藏课表沿用 `ShowTimetablePanel=false`。
- `INotificationService` 新增：
  - `event EventHandler<NoticeToast>? ToastRequested;`
  - `void ShowToast(NoticeToast toast);`
  - 新模型 `NoticeToast`（`Title`/`Message`/`Kind`/`HoldMilliseconds`）与 `NoticeToastKind{ClassStart,ClassEnd,Generic,Preview}`。
  - `ShowClassStart/ShowClassEnd` 内部改为抛 `ToastRequested`（**不再开全屏窗**）；`ShowTimerTimeout` 仍用全屏（唯一全屏提醒）；`DismissAll` 同时关闭气泡。
- 窗口气泡由 PetWindow 订阅 `ToastRequested` 并弹出 `NoticeBubbleWindow`（pet-ui 实现），无参窗口交给 PetWindow 持有；窗口 `Title="ClassPilotNotice"`（自动化探测用）。
- 宠物窗新增 QA 方法（App.xaml.cs 命令对接）：`CollapseToEdge()`、`ExpandFromEdge()`、`FoldTimetable()`、`UnfoldTimetable()`；动画/状态放 pet-ui。
- QA 命令：`--cmd collapse-pet`、`--cmd expand-pet`、`--cmd fold-timetable`、`--cmd unfold-timetable`；`--cmd set` 新增 `hidepet`、`petidle`、`tableidle`、`noticehold`。
- 版本号：主程序 csproj = **1.3.0**；`vMAJOR.MINOR.PATCH` 规则不变。

### 12.2 v1.3 文件作用域
| 负责人 | 文件 |
|---|---|
| `pet-ui` | `Views/NoticeBubbleWindow.*`（新）、`Views/PetWindow.*`（订阅气泡/右击菜单/隐身弧/折叠课表/空闲计时）、`Views/MenuFlyout.*`（隐藏开关等）、`Controls/Pet/**`、`Core/Quips/**`（不改语义）、`Tests/PetUi*` |
| `core-schedule` | `Core/Notices/NotificationService.cs`（改气泡事件）、`Views/FullscreenNoticeWindow.*`（只保留计时器用途）、`Tests/Notice*` |
| `features-ui` | `Views/SettingsWindow.*`（提示预览改气泡、自动收起/折叠设置、隐藏开关）、`Tests/Settings*` |
| `packaging` | v1.3.0 README/RELEASE_NOTES/构建/桌面发布夹 |
禁止改共享文件（`AppSettings`、`Abstractions`、`Boot/AppServices`、`App.xaml*`、`ClassPilot.csproj`、`Resources/**`、菜单以外别人的文件）；需要改先找 Lead。

## 13. v1.4.0 契约（2026-11-07，Lead 已实现；**值日/单双周已落地，不再是“不做”项**）

**设计稿（最高依据）**：`docs/值周值日与单双周设计-v1.4.md`（§29 为最终确认决定，优先于前文）。

### 13.1 已冻结的数据模型
- 新增 `Core/Models/Duty.cs`：`DutyMode`、`DutyAssignmentMode`、`DutyTask`、`DutyAssignment`、`DutyGroup`、`DutyWeekOverride`、`CommitteeRole`、`SubjectRepRole`、`DutyReminderSettings`、`DutyDisplaySettings`、`DutyCheckInItem`、`DutyConfig`、`DutyTaskView`、`DutyScheduleView`。
  - 关键：`DutyGroup.Assignments` 允许同一 `TaskId` 对应多个 `StudentId`（一个岗位安排 2 人）；岗位人数可在组内覆盖。
- `Core/Models/Timetable.cs`：`WeekType { All, Odd, Even }`、`WeekParity { Odd, Even }`、`WeekParityOverrideMode { Auto, Odd, Even }`；`TimetableEntry.Weeks`（默认 All）；`WeekTimetable.SchemaVersion = 2`；新增 `CourseAt(day, period, WeekParity)`（优先级：单/双专用 → 通用）。
- `AppSettings` 新增：`SemesterFirstWeekMonday`（开学第一周周一，值周+单双周共用，首次配置必填）、`EnableWeekParity`、`WeekParityAnchorDate`、`FirstWeekIsOdd`、`ShowWeekNumberOnPet`、`NoticeIncludeWeekParity`、`WeekParityOverride`、`WeekParityOverrideWeekStart`、`ShowDutyOnPet`、`DutySetupCompleted`。

### 13.2 已冻结的服务
- `IWeekParityService`（`Core/WeekParity/WeekParityService.cs`，已由 Lead 写最小实现）：`Enabled/AnchorMonday/CurrentParity/OverrideMode/IsCurrentWeekOverridden/GetParity(date)/GetWeekNumber(date)/Changed/Refresh()`；`ToMonday()` 辅助。
- `IDutyService`（`Core/Duty/DutyService.cs`，Lead 写的最小实现，core-roster 负责完整替换）：`Config/IsConfigured/NeedsFirstTimeSetup/Changed/Save/Reload/GetSchedule(date)/GetRotationPreview(from,weeks)/SetWeekOverride/CheckIn/GetPetPanelLines/BuildCopyText`。
- `AppServices` 已接线：`AppServices.Current.WeekParity`、`AppServices.Current.Duty`；新增 `ShowDutyWindow()`。
- `ScheduleService` 构造函数已加可选 `IWeekParityService?` 参数（AppServices 已传入），core-schedule 负责真正使用它。
- `BackupService.DataFiles` 已加入 `duty.json`。
- 版本：主程序 csproj = **1.4.0**。

### 13.3 QA 命令（Lead 已加）
`--cmd duty`（打开窗口）、`--cmd parity`（当前周/单双周/锚点）、`--cmd duty-today`（今日轮值+面板行）、`--cmd set-date semester|parityanchor yyyy-MM-dd`；`--cmd set` 新增键：`weekparity`、`firstweekodd`、`shownum`、`noticeparity`、`dutyonpet`。

### 13.4 v1.4 文件作用域
| 负责人 | 文件 |
|---|---|
| `core-roster` | `Core/Duty/**`（完整 DutyService + 预设/测试）、`Tests/Duty*` |
| `features-ui` | `Views/DutyWindow.*`、`Views/DutySetupWizard.*`（新）、`Views/SettingsWindow.*`（值日/单双周设置）、`Views/DashboardWindow.*`、`Tests/Settings*` |
| `core-schedule` | `Core/WeekParity/**`、`Core/Schedule/**`、`Core/Timetable/**`、`Views/TimetableWindow.*`、`Views/TimetableImportWindow.*`、`Tests/Parity*` |
| `pet-ui` | `Views/PetWindow.*`、`Views/MenuFlyout.*`、`Controls/Pet/**`、`Tests/PetUiV14*` |
| `ai-chat` | `Core/Ai/**`（系统提示词注入当前值日/单双周上下文）、`Tests/Ai*` |
| `packaging` | v1.4.0 README/RELEASE_NOTES/构建/桌面发布夹 |
禁止改共享文件（Models/Abstractions/Settings/Boot/App.xaml*/csproj/Resources/别人的窗口）；需要改先找 Lead。

## 14. v1.5.0 契约（2026-11-10）【历史；其中“不新建独立窗口，仍在 PetWindow 内实现课表”已被 v1.6.0 的 `TimetablePanelWindow` 取代】

用户要求：① 修复隐藏宠物后蓝色把手不能精准吸附屏幕边缘；② 课表与宠物彻底分开（各自折叠/隐藏，课表改用鼠标拖动、去掉两个位置滑块）；③ 功能区按钮深色壁纸不可见 → 白底；④ 修复左侧三角展开功能区失效；⑤ 完整课表/折叠课表等所有形式统一白底圆角矩形；⑥ 新增两个默认开启的“上课专注”选项：上课后 30 秒至下课前 30 秒自动隐藏宠物（连把手都不留）、自动去掉课表白底+折叠+降低不透明度。

- **Lead 决策（省改动）**：不新建独立窗口，仍在 PetWindow 内实现“视觉/交互分离”：课表可像宠物一样直接拖动（拖动改写持久化偏移），宠物与课表可分别折叠/隐藏；上课专注模式下宠物可视元素（含把手/功能区）整体隐藏，课表只剩简化形态。
- `AppSettings` 新增：`AutoHidePetDuringClass`（默认 true）、`AutoSimplifyTimetableDuringClass`（默认 true）。
- “上课专注窗口”定义（纯函数，可测）：`Phase==InClass && now >= Current.Start+30s && now <= Current.End-30s`。
- 课表位置仍持久化在 `PanelOffsetX/PanelOffsetY`（拖动写入，UI 不再提供两个滑块）；不再新增字段。
- 版本：**v1.5.0**（MINOR：交互改进 + 新开关）。

### 文件作用域
| 负责人 | 文件 |
|---|---|
| `pet-ui` | `Views/PetWindow.*`、`Views/MenuFlyout.*`、`Controls/Pet/**`、`Controls/Toolbar/FunctionsBar*`（白底容器）、`Tests/PetUiV15*` |
| `features-ui` | `Views/SettingsWindow.*`（两个专注开关、去掉课表位置滑块、文案）、`Tests/SettingsV15*` |
| `packaging` | v1.5.0 README/RELEASE_NOTES/构建/桌面发布夹（等信号） |
禁止改共享文件（Settings/Models/Abstractions/Boot/App.xaml*/csproj/Resources）；需要改先找 Lead。

## 15. v1.6.0 契约（2026-11-11）【历史草稿；最终实现见本节末“已更新”说明】

用户要求：① 课表与宠物**彻底分开**（拖课表时宠物不能抽动；各自拖动/隐藏/折叠，像两个独立宠物）；② 上课专注态课表改为**贴屏幕边角的便签**：8 种角/方向（左上角、上左角、左下角、下左角、右上角、上右角、右下角、下右角）+ 自由拖动 = 9 种可改样式；便签为一条沿边“横杠”，靠边端实、向屏幕中央渐弱（渐变模糊），背景极弱压暗，字体沿用，实时渲染。

- `AppSettings` 新增：`PanelWindowLeft/Top`（课表独立窗口位置 DIP，null=自动）、`FocusNotePlacement`（枚举，4 角 × 水平/竖直 + Free）、`FocusNoteLengthPercent`(20~80，默认35)、`FocusNoteDimPercent`(0~40，默认12)、`FocusNoteBlurRadius`(0~24，默认10)、`FocusNoteFreeLeft/Top`。
- 枚举 `FocusNotePlacement` 定义在 `Core/Models/Timetable.cs`：`TopLeftHorizontal/TopLeftVertical/BottomLeftHorizontal/BottomLeftVertical/TopRightHorizontal/TopRightVertical/BottomRightHorizontal/BottomRightVertical/Free`（依次对应左上角、上左角、左下角、下左角、右上角、上右角、右下角、下右角、自由拖动）。
- 新窗口 `Views/TimetablePanelWindow.*`：课表/白卡/折叠/值日/放学后/专注便签/拖动/缩放全部迁入；PetWindow 只保留宠物本体/三角/功能区/把手/气泡锚点，窗口尺寸不再包含课表。面板窗口由 PetWindow 创建持有。
- 版本：**v1.6.0**（MINOR：窗口架构变化 + 新交互）。
- 作用域：pet-ui（PetWindow/TimetablePanelWindow/MenuFlyout/Controls/Tests）、features-ui（SettingsWindow 的 9 位置选择与参数、文案、Tests）、packaging（文档/构建）。

> **已更新（最终 v1.6.0 实现）**：专注便签最终为 **白色实心方角标签 + 靠屏幕边缘一侧的主题蓝细条**，深色文字，**无模糊、无渐隐、无压暗**（上面的“向屏幕中央渐弱/渐变模糊/背景压暗”草稿已废弃）；`FocusNoteDimPercent`、`FocusNoteBlurRadius` 仅在设置里保留字段兼容，当前外观不使用。`TimetablePanelWindow` 已按上述拆分落地；v1.11 起专注便签支持点击淡化到 10%、5 分钟后恢复。
