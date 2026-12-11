# ClassPilot 宣传片工程（Remotion）

这是一个可运行的 Remotion 4 起始工程，先做横屏 1920×1080 / 30fps / 36 秒。
全部画面由代码渲染，不依赖文生视频或逐帧图片。

## 0. 你需要先装什么

- Node.js 20 LTS（或 22 LTS）：https://nodejs.org/
- 安装后确认：
```powershell
node -v
npm -v
```

> 推荐 Node 20 LTS。Node 24 也能跑，但 Remotion 依赖链以 LTS 最稳。

## 1. 安装依赖

```powershell
cd D:\Program\workshop\banji\marketing\video\classpilot-promo
npm install
```

国内网络慢时：
```powershell
npm config set registry https://registry.npmmirror.com
npm install
```

## 2. 预览

```powershell
npm run dev
```

浏览器打开 Remotion Studio（通常是 http://localhost:3000），左侧选择 `ClassPilotPromo`。

## 3. 渲染

```powershell
npm run render
```

输出：`out/classpilot-promo.mp4`（1920×1080 / 30fps）。

封面截图：
```powershell
npm run still
```

## 4. 替换素材

把文件放到 `public/assets/`：

- `classpilot-icon.png`：已内置
- `desktop.png`：桌面端截图（后续接入）
- `phone.png`：手机端截图（后续接入）
- `music.mp3`：背景音乐（可选，需可商用授权）

当前版本先用代码画 UI mock，不依赖截图；跑通后再逐步替换成真实截图。

## 5. 改分镜

主文件：`src/ClassPilotPromo.tsx`

七个场景，`Sequence` 时间点：

| 场景 | from | 时长 |
|---|---:|---:|
| Hook | 0 | 75 |
| Pain | 75 | 120 |
| Reveal | 195 | 135 |
| DesktopDemo | 330 | 240 |
| PhoneDemo | 570 | 180 |
| Trust | 750 | 180 |
| Outro | 930 | 150 |

总长 1080 帧 = 36 秒。

## 6. 用国内模型改代码

把 `方案.md`、`模型提示词.md` 和 `src/ClassPilotPromo.tsx` 一起发给 Qwen Code / Kimi / GLM / DeepSeek。

不要用 Claude 专用 skill；只要求它改指定文件、保持品牌色、先编译再渲染。

## 7. 推荐迭代顺序

1. 先 `npm run dev` 看整体节奏
2. 改文案和字号
3. 把 DesktopDemo / PhoneDemo 换成真实截图
4. 加音乐、微调转场
5. 渲染横屏
6. 再做 1080×1920 竖屏版

## 注意

- Remotion 个人使用免费；公司/团队超过 3 人需商业授权。
- 音乐、字体、截图都要确认授权与隐私。
- 本工程不包含真人、学生姓名、班级群截图。
