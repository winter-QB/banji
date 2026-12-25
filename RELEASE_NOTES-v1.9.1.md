# ClassPilot v1.9.1 发布说明

> 本次是**品牌更名版**：项目从「ClassPilot」更名为 **ClassPilot**，功能与数据格式不变。

## 改名
- 对外名称：**ClassPilot**（班级领航 / 班级管理）
- 定位从「桌面宠物」调整为「班级管理工具」；宠物保留为可选挂件，不再是主卖点。
- 窗口标题、托盘、安装器、快捷方式、网页标题、AI 台词中的旧名全部替换。
- 删除了旧名相关的山西话谐音彩蛋。
- 为兼容老用户，以下内部标识保持不变：
  - 数据目录 `%APPDATA%\ClassPilot`
  - 可执行文件 `ClassPilot.exe`
  - 安装包资产名 `ClassPilot-Setup-*.exe` / `ClassPilot-Portable-*.zip`
  - GitHub 仓库 `winter-QB/ClassPilot` 与自动更新地址

## 升级
- 覆盖安装即可，花名册、课表、设置、永久授权密码、远程中转配置全部保留。
- 从 v1.9.0 起可自动更新到本版。

## 已知说明
- Windows 安装包暂未做代码签名，SmartScreen 可能拦截，选择“仍要运行”即可。
- 国内访问 GitHub 不稳定时自动更新会静默失败，可手动下载安装包。

## AI 生成声明
本项目（代码、界面、文档、测试与打包脚本）由 AI 编程助手 **DeepSeek-V4.1-Flash**（运行于 DeepSeek Harness，模型标识 `deepseek-flash`）在用户需求、修改意见与验收下完成；用户负责需求、设计拍板、真机验收与发布。
