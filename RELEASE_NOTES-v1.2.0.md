# ClassPilot v1.2.0 发布说明

> Windows 课堂管理桌面宠物《ClassPilot》v1.2.0 正式版。
> 本版本新增**宠物与课表分离缩放/位置**、**端侧生成式 AI（聊天窗口 + 模型管理 + AI 台词）**，并修复本地台词的语义搭配问题；版本号规则统一改为语义化版本（SemVer）。

---

## ✨ 本次更新

### 宠物与课表分离缩放 / 位置（新）

- 以前宠物和头顶课表是一起缩放的；v1.2 起**分别调节**：
  - 宠物本体缩放 **0.2～5 倍**；
  - 课表 / 信息面板缩放 **0.4～4 倍**；
  - 面板相对位置支持**横向 / 纵向**两个滑块偏移（±300 DIP）。
- 菜单里直接有滑块，设置里可以精确输入数值；旧的统一缩放设置保留兼容。

### 端侧生成式 AI（新）

- **「和ClassPilot聊天」聊天窗口**：加载本地模型后可以和它聊课堂、科目、学习生活，支持流式输出。
- **AI 模型管理**：应用内一键下载 / 加载 / 卸载 / 选择本地 `*.gguf` 模型，显示下载进度与模型状态。
  - 三档 Qwen2.5 GGUF（均从 hf-mirror 国内镜像下载）：
    | 模型 | 大小 | 说明 |
    | --- | --- | --- |
    | Qwen2.5 0.5B | 约 469MB | 轻量，下载快、内存占用小，适合先试试 |
    | **Qwen2.5 1.5B（推荐）** | 约 1.07GB | 中文对话质量明显更好，16GB 内存轻松 |
    | Qwen2.5 3B | 约 2.01GB | 更聪明，但更吃内存、生成更慢 |
  - 也可以自己下载任意 GGUF 文件，放进 `%APPDATA%\ClassPilot\models\` 后在模型管理里选择。
- **AI 宠物台词**：加载模型后摸宠物优先尝试 AI 生成；失败 / 未加载 / 关闭开关时自动回退本地台词库。
- **AI 参数可调**：推理线程数（0=自动）、上下文长度（512～8192）、温度（0～1.5）、最大 token（32～1024）、启动时自动加载模型、启用 AI 台词开关。
- **隐私**：模型完全在本机 CPU 上推理，聊天内容不上传；只有下载模型时需要联网。模型**不随安装包分发**。

### 其他改进

- 修复本地台词生成器的语义搭配问题（例如「体育这道题」「今天也要和自习好好相处」这类不合逻辑的组合）。
- 程序内置 LLamaSharp 0.30 + CPU 后端，安装包体积比上一版增加约 22MB；无需显卡即可运行。
- 版本号规则改为语义化版本（见下）；安装器、构建报告、README 与程序版本同步为 **v1.2.0**。

---

## 📦 安装

1. 下载并双击 `ClassPilot安装程序.exe`（v1.2.0，约 230MB）。
   - 首次打开需要等待十几秒自解包，属于正常现象。
   - 若 Windows 弹出 SmartScreen 提示：点「更多信息」→「仍要运行」（未购买代码签名证书）。
2. 选择安装位置（默认 `%LOCALAPPDATA%\Programs\ClassPilot`，无需管理员权限）。
3. 勾选「立即启动ClassPilot」即可开始使用。
4. 覆盖安装 = 升级，花名册 / 课表 / 设置 / 养成数据都会保留。

**静默安装（高级）**：

```powershell
.\ClassPilot安装程序.exe /S
.\ClassPilot安装程序.exe /S /D=D:\temp\classpilot-test   # /D 必须最后、路径不加引号
```

**卸载**：开始菜单 →「ClassPilot」→「卸载ClassPilot」；卸载不会删除 `%APPDATA%\ClassPilot` 里的数据。

---

## 🧠 AI 模型下载与离线说明

- 模型下载源：默认 **hf-mirror**（国内可直连），三档 Qwen2.5 GGUF：
  - 0.5B：`https://hf-mirror.com/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf`
  - 1.5B：`https://hf-mirror.com/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf`
  - 3B：`https://hf-mirror.com/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf`
- 应用内可直接下载；也可以手动下载上述文件（或任意兼容 GGUF）放进：
  `%APPDATA%\ClassPilot\models\`
- **离线使用**：模型下载完成后，聊天 / 台词生成**完全离线**，断网也能用；只有下载模型这一步需要网络。
- **隐私**：聊天内容、提示词、生成结果都只在本机内存中处理，不落盘、不上传。
- **不装模型**：程序其它功能（抽签 / 课表 / 计时 / 分组 / 积分 / 备份 / 养成等）完全不受影响，宠物台词使用本地台词库。

---

## 💻 系统要求

- Windows 10 / 11（64 位，x64）；
- 不需要安装 .NET 运行时：自包含单文件，双击即用；
- 不需要管理员权限；
- 端侧 AI（可选）建议内存 8GB 以上（16GB 可跑 3B 模型），模型额外占用 0.5～2.1GB 磁盘。

---

## 🔢 版本号规则

自 v1.2.0 起统一使用语义化版本 `vMAJOR.MINOR.PATCH`：

- **MAJOR**：不兼容改动（如配置/数据格式大改）；
- **MINOR**：新增功能（向下兼容），本版即 MINOR +1 → v1.2.0；
- **PATCH**：只修 bug / 小优化（如 v1.2.1）；
- 预发布版本使用后缀 `-rc.N`，正式版去掉；
- 不使用「SP1」「增强版」之类的后缀。

---

## ⚠️ 已知说明

- 安装包内置 LLamaSharp CPU 推理库，体积较 v1.1 增大（约 230MB），首次启动安装程序需要自解包等待。
- CPU 推理速度取决于电脑性能：0.5B 最快，3B 更聪明但更慢；暂不支持 GPU 加速。
- AI 生成内容由本地开源模型产生，可能存在误差或不合时宜的句子，不代表项目作者观点。
- 端侧 AI 为可选功能，不下载模型也完全可以使用其余所有功能。

---

## 🤖 AI 生成声明

本项目（包括全部代码、界面实现、文档、测试与打包脚本）由 AI 编程助手 **DeepSeek-V4.1-Flash**（运行于 DeepSeek Harness，模型标识 `deepseek-flash`）在用户的需求描述、修改意见与最终验收下完成；用户负责提出需求、拍板设计、真机验收与发布。Fork、二次开发或参考本项目前，请知悉这一背景。
应用内的端侧 AI 聊天/台词由用户自行下载的开源本地模型生成，内容不代表本项目作者观点。

---

## 🙏 致谢

- 字体：[HarmonyOS Sans](https://developer.huawei.com/consumer/cn/design/resource/)（Huawei Device Co., Ltd.），遵循 *HarmonyOS Sans Fonts License Agreement*。
- 端侧推理：[LLamaSharp](https://github.com/SciSharp/LLamaSharp) + llama.cpp 后端；模型：[Qwen2.5](https://github.com/QwenLM/Qwen2.5)（阿里云通义千问团队）。
- 感谢每一位在讲台上被铃声和点名支配过、却还愿意把这个工具做出来的老师和同学。

---

<sub>ClassPilot v1.2.0 · 完整使用说明见仓库 README.md</sub>
