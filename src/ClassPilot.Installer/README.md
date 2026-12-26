# ClassPilot安装程序（ClassPilot.Installer）

自研的 WPF 安装程序，负责把《ClassPilot》主程序、鸿蒙字体、README 和字体许可证安装到当前用户环境。
**不需要管理员权限**：只写当前用户目录、HKCU 注册表和开始菜单/桌面。

## 构建

```powershell
# 开发编译（没有内嵌负载时也能编译，运行时安装会提示“安装包不完整”）
.\.dotnet\dotnet.exe build src\ClassPilot.Installer\ClassPilot.Installer.csproj -c Debug

# 正式构建由 build\build.ps1 完成：先把 payload.zip 放进 Payload\ 目录，再单文件 publish
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

正式发布参数（见 `build/build.ps1`）：

```
dotnet publish src\ClassPilot.Installer\ClassPilot.Installer.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -o build\installer
```

> 注意：安装器使用 `IncludeNativeLibrariesForSelfExtract`（而不是主程序的 `IncludeAllContentForSelfExtract`）。
> 安装器内嵌了压缩后的主程序负载（v1.14.1：安装器约 212MB，便携版 zip 约 101MB；安装后目录约 370MB，v1.10.2 起主程序单文件压缩）。如果全部解包到临时目录，首次打开会等待 20 秒以上；只解包原生库、托管程序集直接从单文件加载，首次打开通常约 10 秒、之后每次 2~3 秒（随机器性能变化）。

## 命令行参数

| 参数 | 说明 |
| --- | --- |
| （无参数） | 显示图形安装界面 |
| `/S` | 静默安装到默认目录 `%LOCALAPPDATA%\Programs\ClassPilot` |
| `/S /D=D:\temp\classpilot-test` | 静默安装到指定目录；`/D` 必须放最后、路径不加引号 |
| `/uninstall` | 图形界面卸载（中文确认） |
| `/uninstall /S` | 静默卸载 |

- 退出码：`0` 成功，`1` 失败。
- 日志：`%TEMP%\ClassPilotInstaller.log`（静默安装排错看这里）。
- 静默安装/卸载不显示任何窗口。

## 负载（payload.zip）约定

`build\build.ps1` 生成并拷贝到 `Payload\payload.zip`，作为 `EmbeddedResource` 编进 exe（`ClassPilot.Installer.payload.zip`）。zip 内结构：

```
payload.zip
├─ app\                      → 解压到安装目录根（ClassPilot.exe（含 LLamaSharp 原生库）、msvcp140.dll（VC++ 运行库）、Assets\Templates 等）
├─ fonts\                    → 解压到 安装目录\Fonts（6 个 HarmonyOS Sans SC ttf）
├─ README.md                 → 安装目录\README.md
└─ HarmonyOS_Sans_LICENSE.txt→ 安装目录\HarmonyOS_Sans_LICENSE.txt
```

## 安装时做了什么

1. 若发现旧版 `Banji` 卸载记录，先调用旧卸载程序静默清理旧安装目录（保留旧数据目录；这一步调用旧卸载器、不可回滚，失败只记日志并继续安装）；
2. 结束正在运行的 `ClassPilot.exe`（只结束后装目录里的实例，覆盖升级需要）；
3. 解压负载到安装目录（默认 `%LOCALAPPDATA%\Programs\ClassPilot`，v1.14.1 安装后约 370MB）。解压时逐条校验 zip 条目的完整路径必须位于安装目录内（越界条目直接拒绝），零字节文件也会正常解出；
4. 覆盖前把将被替换的旧程序文件、旧卸载程序与旧快捷方式移动到安装目录旁的 `.ClassPilot-rollback-*` 备份目录（同盘 rename，不额外占空间；不可用时退到临时目录）；
5. 把 6 个字体复制到 `%LOCALAPPDATA%\Microsoft\Windows\Fonts`（旧字体同样先备份；仍被其它程序占用而无法移动时沿用旧版），并写
   `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Fonts`（显示名与字体 Full Name 一致）；
6. 创建桌面快捷方式 `ClassPilot.lnk`、开始菜单 `ClassPilot\ClassPilot.lnk` 和 `ClassPilot\卸载ClassPilot.lnk`；
7. 把安装器自身复制为安装目录里的 `卸载ClassPilot.exe`（同盘时用硬链接，不额外占空间）；
8. 写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot` 卸载项
   （DisplayName/DisplayVersion/Publisher/DisplayIcon/InstallLocation/UninstallString/QuietUninstallString 等）；
9. 以上关键步骤全部成功后，才清理旧 Banji 快捷方式并把旧 `Banji` 开机自启项迁移为 `ClassPilot`（这最后一步不可回滚，失败只记日志）；随后校正 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `ClassPilot` 值：**只有该值原本已存在时**才改写为本次安装的 `ClassPilot.exe` 带引号完整路径（即使旧值指向已不存在的旧安装目录也会修正，保留用户“开机自启开启”的意图）；值不存在时不新建（保持默认不开启），只读写值名 `ClassPilot`，不触碰其它程序的 Run 值；最后删除本次备份目录；
10. 任何一步失败都会回滚：删除本次新建的文件、恢复被覆盖的旧文件/旧字体/旧快捷方式、还原字体注册表与新建的注册表项，并给出中文错误提示。安装进度 2%→10%→72%（解压结束）→76%→84%→93%→97%→100% 只增不减。

> AI 模型（GGUF）**不随安装包分发**：安装在 `%APPDATA%\ClassPilot\models`，由用户在“设置 → 端侧 AI → 打开模型管理”里下载或选择本地文件；卸载安装版不会删除该目录。

### 安装器内的可选模型下载（欢迎页勾选）

- 下载地址为 hf-mirror 上的 Qwen2.5 0.5B（491,400,032 字节）或 1.5B（1,117,320,736 字节）GGUF，按本机内存自动选择；默认不勾选。
- 支持断点续传：未完成的文件保存为 `*.gguf.part`，下次下载用 HTTP Range 从断点继续；服务器忽略 Range / 返回 416 时自动丢弃 `.part` 从头下载。
- 连接头超时 60 秒、读数据空闲超时 60 秒，失败最多尝试 4 次（退避 2/4/6 秒；4xx 等永久错误不重试）。
- 完成后校验**精确文件大小**与文件头 4 字节 `GGUF` 魔数，再原子改名为正式文件；已存在的同名模型也按这两项校验，不满足则视为无效并重新下载。
- 网络失败/用户取消时保留 `.part` 以便续传；校验失败（大小/魔数不符）或 416 时删除 `.part`。
- 界面下载过程中显示「取消下载模型」按钮；取消或失败都会提示，且不影响 ClassPilot 本体已安装成功。

## 卸载时做了什么

删除快捷方式 → 移除用户字体文件和字体注册 → 删除卸载信息/应用注册表 → 清理 `Run\ClassPilot` → 删除安装目录（卸载程序自己在目录里时，退出后由一条延迟 cmd 命令删除整个目录）。
`Run\ClassPilot` 只在它指向本次卸载的安装目录、或指向已不存在的路径时删除；若指向另一份存活的 ClassPilot 安装则保留，且不会改动其它程序的 Run 值。
**不会删除** `%APPDATA%\ClassPilot` 里的花名册、课表、设置和抽签历史。

## 文件说明

| 文件 | 作用 |
| --- | --- |
| `App.xaml(.cs)` | 应用入口；区分界面安装 / 静默安装 / 卸载；单实例互斥 |
| `MainWindow.xaml(.cs)` | 四页安装界面：欢迎 → 选择目录 → 进度 → 完成 |
| `InstallerEngine.cs` | 安装/卸载核心逻辑、字体/快捷方式/注册表、回滚 |
| `SilentRunner.cs` | `/S`、`/uninstall /S` 静默执行体 |
| `InstallerArgs.cs` | 命令行参数解析 |
| `CleanupScheduler.cs` | 卸载后延迟删除自身所在安装目录 |
| `InstallerLog.cs` | 写 `%TEMP%\ClassPilotInstaller.log` |
| `Assets\` | 图标、界面用 png、界面内嵌的 Regular/Bold 两款鸿蒙字体 |

## 自测

```powershell
powershell -ExecutionPolicy Bypass -File build\selftest-installer.ps1
```
