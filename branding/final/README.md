# ClassPilot 图标系统 v1

同一套「罗盘 C」标志，三种容器轮廓。除容器外，图形、配色、指针方向、斜率与留白完全一致。

## 三种容器

| 版本 | 文件后缀 | 用途 |
|---|---|---|
| 无圆角方形 | `-square` | 需要全出血/直角的平台、印刷、方形头像底图 |
| 圆角矩形 | `-rounded` | Windows 应用图标、安装器、任务栏、桌面、托盘、快捷方式 |
| 正圆 | `-circle` | 公众号/B站/抖音头像、网页 favicon、圆形徽章/贴纸 |

'## 浅色版本
同一套图形，浅色容器（米白渐变 + 深海军蓝罗盘）。用于浅色网页、打印、文档、浅色头像底图。
- `classpilot-light-square.svg` / `classpilot-light-rounded.svg` / `classpilot-light-circle.svg`
- `classpilot-light-<shape>-16/32/48/64/128/256/512/1024.png`
- `classpilot-light.ico`（浅色圆角矩形多尺寸）

## 透明托盘版本
透明背景，只保留 C 环、指针与琥珀点；去掉贯穿线，保证 16px 托盘清晰。
- `classpilot-tray-dark.svg`：深色 mark，用于**浅色任务栏**
- `classpilot-tray-light.svg`：浅色 mark，用于**深色任务栏**
- `classpilot-tray-dark.ico` / `classpilot-tray-light.ico`（16–256）
- 对应 16/32/48/64/128/256 PNG

Windows 端 `TrayService` 会读取系统 `AppsUseLightTheme` 自动选择深色/浅色托盘图标；应用主图标仍使用深色圆角矩形。

## 文件'

- `classpilot-icon-square.svg` / `classpilot-icon-rounded.svg` / `classpilot-icon-circle.svg`：矢量源文件（512×512 viewBox，可无限缩放）
- `classpilot-<shape>-16/32/48/64/128/256/512/1024.png`：透明 PNG 导出
- `classpilot.ico`：Windows 多尺寸主图标（深色圆角矩形，16/32/48/64/128/256）
- `classpilot-favicon.ico`：网页 favicon（正圆，16/32/48/64/128/256）
- `classpilot-app-512.png`：应用主图 512 PNG
- `classpilot-mark-transparent.svg`：无底色 mark，供单色/反白场景二次排版
- `classpilot-icon-system.png`：深色三容器总览预览\n- `classpilot-light-tray-system.png`：浅色与透明托盘总览预览

## 品牌色

- 深空海军蓝 `#07182F`
- 领航蓝 `#2F6BFF`
- 航迹青 `#67D7FF`
- 雾白 `#F5F0E6`
- 目的地琥珀 `#FFB45C`

## 使用规则

1. 不改变指针指向（右上）、不旋转 C 环、不替换品牌色。
2. 不额外加描边、阴影或第二套标志；三种容器只按场景选一种。
3. 安全留白：容器内图形到边缘的最小间距约为画布 7%；外部排版时四周至少留一个「指针宽度」的空白。
4. 小尺寸（16/32）直接使用导出的 PNG/ICO，不要现场缩放 SVG 后再锐化。
5. 深色底使用标准深色底版本；浅色底可直接使用同一图标（图标自带深色底），不要反色。
6. 网页 favicon 使用 `favicon.ico` 相对路径，兼容 `/`、`/banji/`、`/banji/<房间>/`。

## 已接入

- Windows 应用/安装器图标：`src/ClassPilot/Assets/classpilot.ico`、`src/ClassPilot.Installer/Assets/classpilot.ico`
- 安装器界面图：`src/ClassPilot.Installer/Assets/classpilot_256.png`
- 手机网页 favicon：`src/ClassPilot/Assets/classpilot-favicon.ico`（内嵌资源，`/favicon.ico` 提供）\n- 托盘图标：`src/ClassPilot/Assets/classpilot-tray-dark.ico` / `classpilot-tray-light.ico`，按系统主题自动切换

> 发布前统一版本号；本图标系统随 ClassPilot v1.9.2 发布。

