# ClassPilot 宣传片工程（Remotion）

这是一个可运行的 Remotion 4 工程：约 62.5 秒 / 24 个场景 / 4K 56.6433fps（0.945× 慢放试版）。前 16 秒问题铺垫，Logo 页 16 秒进高潮；普通场景 2 秒，Logo 4 秒，手机主界面 4 秒，权限 4 秒，开源 4 秒，结尾 5 秒。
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
cd D:\Program\workshop\ClassPilot\marketing\video\classpilot-promo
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

'## 3. 音乐

背景音乐已放在 `public/music/bgm.m4a`（113 BPM / 4/4），`src/ClassPilotPromo18.tsx` 里通过 `<BackgroundMusic />` 接入，原速播放不拉伸。

- 原曲约 63.744 秒
- 从音乐第 39 帧开始，跳过前面空白；结尾按视频长度裁切
- 成片截到 3540 帧
- 前 30 帧淡入，最后 60 帧淡出

## 4. 渲染'

```powershell
npm run render:4k
```

输出：`out/classpilot-promo-4k.mp4`（3840×2160 / 56.6433fps / 3540 帧 / 约 62.5 秒）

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

主文件：`src/ClassPilotPromo18.tsx`

19 个场景。普通 120 帧；Logo 240 帧；手机主界面 240 帧；权限 240 帧；开源 240 帧；结尾 300 帧。开头 20 帧从暗到明，结尾最后 20 帧渐暗。

| # | 场景 |
|---:|---|
| 1 | Hook：教室电脑，不该只用来放 PPT |
| 2 | Pain：它们散在不同地方 |
| 3 | Logo：ClassPilot 出现 |
| 4 | 课表：真实截图 |
| 5 | 上下课提醒 |
| 6 | 随机抽签 |
| 7 | 倒计时 / 正计时 |
| 8 | 值日 / 值周 |
| 9 | 临时调课 |
| 10 | 手机配对 |
| 11 | 手机主界面 |
| 12 | 传旨 |
| 13 | 权限 |
| 14 | 多教室房间 |
| 15 | 自动更新 |
| 16 | 隐私 |
| 17 | 开源 |
| 18 | Outro |

总长 3540 帧（56.6433fps 约 62.50 秒，整体 0.945× 慢放）。开头 20 帧从暗到明；结尾最后 20 帧渐暗。完整分镜见 `../方案.md`。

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
