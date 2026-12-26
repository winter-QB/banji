# -*- coding: utf-8 -*-
"""把历史 QA 全屏截图裁剪成 README 用的应用截图。

- 窗口类截图：自动检测浅色窗口区域（ClassPilot窗口都是浅色主题，QA 桌面背景是深色）；
- 全屏提示：直接等比缩小；
- 宠物类截图：按固定区域裁剪屏幕右侧。

注意：这是**历史截图再生成脚本**，依赖仓库 logs/ 下由旧版本 QA 留下的截图（logs 默认不入库，
新克隆的仓库里通常没有）。源文件不存在时会逐项打印“[跳过] 源文件不存在”并继续，
不会凭空生成当前版本界面；需要最新截图请用 tools/capture-*.ps1 重新拍摄。

输出到 assets/screenshots/app-*.png。
用法：<workspace-python> build/crop_screenshots.py
"""
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "logs"
OUT = ROOT / "assets" / "screenshots"


def window_crop(src: Path, dst_name: str, max_width: int = 1100, pad: int = 10) -> None:
    """检测截图中最大的一块浅色矩形（ClassPilot窗口）并裁剪。"""
    import numpy as np

    img = Image.open(src).convert("RGB")
    arr = np.asarray(img).astype(np.int16)
    light = arr.min(axis=2) > 170  # 三通道都亮 → 浅色窗口/白色背景

    def longest_run(mask_1d, min_count):
        idx = np.where(mask_1d > min_count)[0]
        if len(idx) == 0:
            return None
        best = (idx[0], idx[0])
        start = prev = idx[0]
        for i in idx[1:]:
            if i == prev + 1:
                prev = i
            else:
                if prev - start > best[1] - best[0]:
                    best = (start, prev)
                start = prev = i
        if prev - start > best[1] - best[0]:
            best = (start, prev)
        return best

    rows = light.sum(axis=1)
    cols = light.sum(axis=0)
    r = longest_run(rows, 150)
    c = longest_run(cols, 150)
    if r is None or c is None:
        raise SystemExit(f"未检测到窗口区域：{src}")
    box = (max(0, c[0] - pad), max(0, r[0] - pad), min(img.width, c[1] + pad), min(img.height, r[1] + pad))
    crop = img.crop(box)
    if crop.width > max_width:
        crop = crop.resize((max_width, round(crop.height * max_width / crop.width)), Image.LANCZOS)
    crop.save(OUT / dst_name)
    print(f"{dst_name}: {box} -> {crop.size}")


def region_crop(src: Path, dst_name: str, rel_box, max_width: int = 760) -> None:
    """按相对坐标 (x0,y0,x1,y1) 裁剪。"""
    img = Image.open(src).convert("RGB")
    w, h = img.size
    box = (round(rel_box[0] * w), round(rel_box[1] * h), round(rel_box[2] * w), round(rel_box[3] * h))
    crop = img.crop(box)
    if crop.width > max_width:
        crop = crop.resize((max_width, round(crop.height * max_width / crop.width)), Image.LANCZOS)
    crop.save(OUT / dst_name)
    print(f"{dst_name}: {box} -> {crop.size}")


def scale_copy(src: Path, dst_name: str, max_width: int = 1400) -> None:
    img = Image.open(src).convert("RGB")
    if img.width > max_width:
        img = img.resize((max_width, round(img.height * max_width / img.width)), Image.LANCZOS)
    img.save(OUT / dst_name)
    print(f"{dst_name}: {img.size}")


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    logs = {
        "settings": LOGS / "features-04-settings-general.png",
        "dashboard": LOGS / "features-06-dashboard.png",
        "rosters": LOGS / "roster-01-manager.png",
        "timetable": LOGS / "schedule-timetable-week.png",
    }
    for name, path in logs.items():
        if path.exists():
            window_crop(path, f"app-{name}.png")
        else:
            print(f"[跳过] 源文件不存在：{path.relative_to(ROOT)}")

    notices = {
        "notice-start": (LOGS / "acceptance" / "10-notice-start.png", 1400),
        "notice-end": (LOGS / "acceptance" / "11-notice-end.png", 1400),
        "timer-timeout": (LOGS / "acceptance" / "12-timer-timeout.png", 1400),
    }
    for name, (path, width) in notices.items():
        if path.exists():
            scale_copy(path, f"app-{name}.png", width)
        else:
            print(f"[跳过] 源文件不存在：{path.relative_to(ROOT)}")

    # 课表管理/课堂时段窗口：优先用队友的窗口级 QA 图；没有时回退到 acceptance 里的 09b-periods.png
    # （v1.15 修复：以前判断的是 09b-periods.png 是否存在，裁剪的却是另一个文件，条件与源不一致）
    periods_source = LOGS / "schedule-period-settings.png"
    if not periods_source.exists():
        periods_source = LOGS / "acceptance" / "09b-periods.png"
    if periods_source.exists():
        window_crop(periods_source, "app-periods.png")
    else:
        print("[跳过] 源文件不存在：logs/schedule-period-settings.png、logs/acceptance/09b-periods.png")

    # 宠物相关：屏幕右侧区域（宠物、课表面板、信息框、气泡、菜单都在右侧）
    pet_sources = {
        "pet": (LOGS / "acceptance" / "01-pet-default.png", (0.845, 0.34, 1.0, 0.97)),
        "pick": (LOGS / "acceptance" / "03-pet-pick-bubble.png", (0.72, 0.40, 1.0, 0.98)),
        "timer": (LOGS / "acceptance" / "04-pet-timer.png", (0.62, 0.30, 1.0, 0.98)),
        "menu": (LOGS / "acceptance" / "05-pet-menu.png", (0.62, 0.22, 1.0, 0.98)),
        "overrun": (LOGS / "capture-overrun2.png", (0.80, 0.30, 1.0, 0.98)),
    }
    for name, (path, box) in pet_sources.items():
        if path.exists():
            region_crop(path, f"app-{name}.png", box, 720)
        else:
            print(f"[跳过] 源文件不存在：{path.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
