# -*- coding: utf-8 -*-
"""兼容入口：图标脚本已统一到 assets/icons/make_icon.py。

历史说明：本文件早期版本只写主程序 ico / 部分 png，不写安装器图标，容易造成主程序与安装器图标不同步。
现在直接调用唯一实现 assets/icons/make_icon.py，同时输出：
- src/ClassPilot/Assets/classpilot.ico                （主程序 csproj 引用）
- src/ClassPilot.Installer/Assets/classpilot.ico      （安装器同款）
- src/ClassPilot.Installer/Assets/classpilot_256.png  （安装器欢迎页/窗口）
- assets/icons/classpilot.ico 与 classpilot_*.png     （README/展示）

用法（工作目录为仓库根目录，二者等价）：
    python assets\\icons\\make_icon.py
    python tools\\make_icon.py
"""
from pathlib import Path
import runpy

if __name__ == "__main__":
    canonical = Path(__file__).resolve().parents[1] / "assets" / "icons" / "make_icon.py"
    runpy.run_path(str(canonical), run_name="__main__")
