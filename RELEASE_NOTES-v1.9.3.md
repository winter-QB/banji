# ClassPilot v1.9.3 发布说明

> 本次更新为手机遥控增加**旧浏览器兼容模式**，让 Android 7.x / 旧版 WebView 也能打开控制页面。

## 兼容模式
- 现代浏览器仍使用原页面。
- 旧浏览器（Android 7、Chrome 5x、旧微信等）打开页面时，会自动检测 ES2017 支持情况并跳转到兼容页。
- 也可以手动在地址后加 `?legacy=1`：
  - 局域网：`http://教室电脑IP:17890/?legacy=1`
  - 公网房间：`https://gy7.tail98ac9d.ts.net/banji/<房间码>/?legacy=1`
- 兼容页使用 ES5 + XMLHttpRequest + flex 布局，不需要 async/await、对象展开、CSS Grid/gap。
- 增加 `?compat=1` 诊断页：显示 UA、async/await、对象展开、fetch、Promise、CSS flex gap 支持情况，便于排查设备问题。

## 兼容范围
- 兼容页目标：Android 7.1.2 自带 WebView（约 Chrome 51–53）、旧版微信 WebView。
- 仍要求浏览器支持 HTML5、XMLHttpRequest、localStorage、基本 flexbox；不支持 IE 11。
- 若设备连诊断页都打不开，问题通常在网络/HTTPS/系统时间/设备浏览器限制，而不是页面兼容性。

## 其他
- 现代页面、手机遥控、永久授权、传旨、多教室房间等功能不变。
- 覆盖安装即可，数据和设置保留。
- 从 v1.9.2 起可自动更新到本版。

## AI 生成声明
本项目（代码、界面、文档、测试与打包脚本）由 AI 编程助手 **DeepSeek-V4.1-Flash**（运行于 DeepSeek Harness，模型标识 `deepseek-flash`）在用户需求、修改意见与验收下完成；用户负责需求、设计拍板、真机验收与发布。
