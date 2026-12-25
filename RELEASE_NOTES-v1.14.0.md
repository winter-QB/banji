# ClassPilot v1.14.0 发布说明

> 彻底完成改名：仓库、工程、可执行文件、数据目录、安装器、资源与本地文件夹全部统一为 **ClassPilot**，并保留旧版数据、备份与自动更新兼容。

## 全面更名
- GitHub 仓库地址改为 **`https://github.com/winter-QB/ClassPilot`**（旧地址会自动跳转）。
- 源码工程与命名空间全部更名：
  - `ClassPilot.sln`，`src/ClassPilot`、`src/ClassPilot.Installer`、`src/ClassPilot.Remote`、`src/ClassPilot.Tests`
  - 命名空间 `ClassPilot.*`，测试标记 `ClassPilotTest`
  - 主程序 `ClassPilot.exe`；安装器程序集 `ClassPilotInstaller`；远端单文件 `ClassPilotRemote.exe`
  - 图标与资源改为 `classpilot.ico`、`classpilot_*.png`
- 本地目录与注册表路径统一：
  - 数据目录：`%APPDATA%\ClassPilot`
  - 远端客户端配置：`%APPDATA%\ClassPilotRemote`
  - 默认安装目录：`%LOCALAPPDATA%\Programs\ClassPilot`
  - 卸载信息：`HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot`
  - 应用注册表：`HKCU\Software\ClassPilot`
  - 桌面/开始菜单快捷方式：`ClassPilot.lnk`、`ClassPilot\ClassPilot.lnk`、`ClassPilot\卸载ClassPilot.lnk`
- 备份扩展名改为 **`.classpilot`**；旧版 `.banji` 备份仍可直接选择并恢复。
- QA / 开发环境变量改为 `CLASSPILOT_INSTANCE_SUFFIX`、`CLASSPILOT_REMOTE_CONFIG_DIR` 等。
- 发布资产改名为 `ClassPilot-Setup-*.exe`、`ClassPilot-Portable-*.zip`、`ClassPilotRemote-*.exe`；README、发布说明和构建脚本同步更新。

## 老用户升级兼容
- **数据迁移**：新版首次启动若发现 `%APPDATA%\ClassPilot` 不存在而旧的 `%APPDATA%\Banji` 存在，会自动把设置、花名册、课表、消息附件等复制到新目录（跳过旧日志与 AI 模型目录，模型原路径仍可用）。
- **远端客户端配置迁移**：首次启动若发现 `%APPDATA%\ClassPilotRemote\config.json` 不存在而旧的 `%APPDATA%\BanjiRemote\config.json` 存在，会自动复制配置；永久密钥、已配对设备和语音提醒设置保留。
- **安装器自动清理旧版**：如果系统里存在旧版卸载记录，新安装器会先调用旧卸载程序静默移除旧安装目录（不删除用户数据），再安装到新的 `ClassPilot` 目录；旧桌面/开始菜单快捷方式会清理，旧的 `Banji` 开机自启项会迁移到 `ClassPilot`。
- **自动更新兼容**：
  - 新版自动更新地址改为 `winter-QB/ClassPilot`，优先查找 `ClassPilot-Setup-*`，同时也接受旧的 `Banji-Setup-*`。
  - Release 里额外保留一份旧命名的 `Banji-Setup-1.14.0.exe` 兼容资产，方便仍在使用 v1.13.0 的旧版自动更新到 v1.14.0。
- **备份兼容**：旧 `.banji` 备份文件可在新版「从备份恢复…」中直接打开（文件对话框已同时支持 `.classpilot` 与 `.banji`）。

## 公网中转路径说明
- gy7 上已经部署的公网中转入口仍保留旧路径 `/banji/`（`wss://gy7.tail98ac9d.ts.net/banji/agent`），以免破坏线上已有服务；应用内所有名称、进程与配置仍已改为 ClassPilot。后续如需迁移中转路径，可单独在 gy7 上新增 `/classpilot/` 入口后再改默认地址。

## AI 生成声明
本项目（代码、界面、文档、测试与打包脚本）由 AI 编程助手 **DeepSeek-V4.1-Flash**（运行于 DeepSeek Harness，模型标识 `deepseek-flash`）在用户需求、修改意见与验收下完成；用户负责需求、设计拍板、真机验收与发布。
