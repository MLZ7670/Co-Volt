# -*- coding: utf-8 -*-
"""兼容性矩阵测试（用户定义术语）：
   Intel 各代际识别+能力判断+9页构造 / 多分辨率逐页溢出 / 动态拉伸 /
   高DPI / 不同型号 LOGO 识别与加载。
   本脚本用 mock 绕开沙箱禁止的 schtasks/sc 系统服务调用，只测布局与识别逻辑。
"""
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtCore import Qt, QTimer  # noqa: E402
from PySide6.QtGui import QFont, QFontMetrics  # noqa: E402
from PySide6.QtWidgets import QApplication, QAbstractSpinBox  # noqa: E402

# ---- mock 掉沙箱禁止的系统调用（不触碰被测布局/识别逻辑）----
from covolt import backend as _backend  # noqa: E402
from covolt import config as _config  # noqa: E402

_backend.open_backend = lambda *a, **k: (None, "测试环境未连接驱动")
_config.is_autostart_enabled = lambda: False

from covolt import machine, msr  # noqa: E402
from covolt.ui import MainWindow, PAGE_TITLES  # noqa: E402

ok_count = 0
fail_count = 0
fails = []


def check(label, cond, detail=""):
    global ok_count, fail_count
    if cond:
        ok_count += 1
    else:
        fail_count += 1
        fails.append(f"{label}: {detail}")


# ========== 1. Intel 代际识别 + 能力判断 ==========
# (CPU 名称样例, 期望 arch 关键字, 期望代际 int 或 None)
GENERATIONS = [
    ("Intel Core i7-2600K", "sandybridge", 2),
    ("Intel Core i7-3770K", "ivybridge", 3),
    ("Intel Core i7-4770K", "haswell", 4),
    ("Intel Core i7-5775C", "broadwell", 5),
    ("Intel Core i7-6700K", "skylake", 6),
    ("Intel Core i7-7700K", "kabylake", 7),
    ("Intel Core i7-8700K", "coffeelake", 8),
    ("Intel Core i7-9700K", "coffeelake", 9),
    ("Intel Core i7-10700K", "cometlake", 10),
    ("Intel Core i7-11700K", "rocketlake", 11),
    ("Intel Core i5-12400", "alderlake", 12),
    ("Intel Core i5-13400", "raptorlake", 13),
    ("Intel Core i7-14700K", "raptorlake", 14),
    ("Intel Core Ultra 7 155H", "meteorlake", None),
]

print("=== 1. Intel 代际识别 + 能力判断 ===")
for name, arch_exp, gen_exp in GENERATIONS:
    arch, gen, label, src = machine.detect_arch(name)
    check(f"识别 {name}", arch == arch_exp and gen == gen_exp,
          f"得到 arch={arch} gen={gen} src={src} 期望 {arch_exp}/{gen_exp}")
    # FIVR/HWP 判断不抛异常
    try:
        msr.supports_fivr(gen or 0, arch)
        msr.supports_hwp(gen or 0, arch)
        msr.limit_msrs(gen or 0, arch)
        check(f"能力判断 {name}", True)
    except Exception as e:
        check(f"能力判断 {name}", False, repr(e))

# ========== 2~4. 布局：分辨率 / 动态拉伸 / 高DPI ==========
print("=== 2~4. 布局矩阵 ===")
app = QApplication.instance() or QApplication(sys.argv)
app.setStyle("Fusion")


def page_overflow(win, index):
    """切到指定页并渲染，返回是否溢出（内容最小宽度 > 视口宽度）。"""
    win.stack.setCurrentIndex(index)
    app.processEvents()
    page = win.stack.widget(index)
    if page is None:
        return False, "无页面"
    # 让 QStackedWidget 隐藏页也完成布局
    page.show()
    app.processEvents()
    vw = win.stack.viewport().width() if hasattr(win.stack, "viewport") else win.stack.width()
    mw = page.minimumSizeHint().width()
    return (mw > vw + 2), f"min_w={mw} view_w={vw}"


def build_window():
    win = MainWindow(False, False, 0)
    win.show()  # 必须 show 后才真实布局，否则页面恒 640 的假象
    app.processEvents()
    return win


# --- 6 档分辨率逐页 ---
RESOLUTIONS = [
    (960, 560), (1280, 720), (1600, 900),
    (1920, 1080), (2560, 1440), (3840, 2160),
]
win = build_window()
for w, h in RESOLUTIONS:
    win.resize(w, h)
    app.processEvents()
    for i, title in enumerate(PAGE_TITLES):
        bad, detail = page_overflow(win, i)
        check(f"分辨率 {w}x{h} 页[{title}]", not bad, detail)

# --- 动态连续拉伸 ---
for size in [(960, 560), (1900, 1000), (960, 560), (1800, 900), (1100, 700)]:
    win.resize(*size)
    app.processEvents()
    for i in (0, 2, 3, 6):  # 概览/电压/功耗/设备信息（内容最密）
        bad, detail = page_overflow(win, i)
        check(f"拉伸 {size[0]}x{size[1]} 页[{PAGE_TITLES[i]}]", not bad, detail)

# --- 高 DPI 4 档（字号模拟）---
base_font = QFont("Microsoft YaHei UI", 9)
for pt in (9, 11, 14, 18):
    f = QFont(base_font)
    f.setPointSize(pt)
    app.setFont(f)
    app.processEvents()
    win.resize(1280, 720)
    app.processEvents()
    for i in (0, 2, 3, 6):
        bad, detail = page_overflow(win, i)
        check(f"DPI {pt}pt 页[{PAGE_TITLES[i]}]", not bad, detail)
app.setFont(base_font)
win._quitting = True
win.close()

# ========== 5. 不同型号 LOGO 识别与加载 ==========
print("=== 5. 型号 LOGO 测试 ===")
from covolt import brand  # noqa: E402

RES = os.path.join(ROOT, "resources")
MODELS = [
    ("LENOVO", "ThinkBook 14", "Lenovo"),
    ("LENOVO", "Legion Y540", "Lenovo"),
    ("ASUS", "ROG Zephyrus", "ASUS"),
    ("ASUS", "TUF Gaming", "ASUS"),
    ("HP", "OMEN 15", "HP"),
    ("DELL", "XPS 15", "Dell"),
    ("HUAWEI", "MateBook X Pro", "Huawei"),
    ("ACER", "Predator Helios", "Acer"),
    ("MSI", "GS75", "MSI"),
    ("TOSHIBA", "Satellite", "Toshiba"),
    ("SAMSUNG", "Galaxy Book", "Samsung"),
    ("FUJITSU", "Lifebook", "Fujitsu"),
    ("SONY", "VAIO", "Sony"),
    ("MICRO-STAR", "Stealth", "MSI"),
]
for mfr, model, main_exp in MODELS:
    main, sub, series, logo = brand.detect(mfr, model, "", "", "", "", "", "")
    # 品牌识别大小写无关（detect 内部 _norm 已 .upper() 归一化），断言也不区分大小写
    check(f"品牌 {model}", main.upper() == main_exp.upper(), f"得到 {main} 期望 {main_exp}")
    exists = bool(logo) and os.path.isfile(os.path.join(RES, logo))
    check(f"LOGO {model} 存在", exists, f"路径 {logo}")

# 大小写混合输入：品牌/子品牌/LOGO 路径应与全大写输入完全一致
print("--- 大小写混合输入 ---")
for mfr_n, model_n, mfr_u, model_u in [
    ("lenovo", "thinkbook 14", "LENOVO", "THINKBOOK 14"),
    ("dell", "xps 15", "DELL", "XPS 15"),
    ("AsUs", "rOg zephyrus", "ASUS", "ROG ZEPHYRUS"),
    ("huAwei", "mATEbOOK x pro", "HUAWEI", "MATEBOOK X PRO"),
]:
    main_n, sub_n, _ser_n, logo_n = brand.detect(mfr_n, model_n, "", "", "", "", "", "")
    main_u, sub_u, _ser_u, logo_u = brand.detect(mfr_u, model_u, "", "", "", "", "", "")
    check(f"大小写无关 {model_n} 品牌", main_n == main_u, f"{main_n} != {main_u}")
    check(f"大小写无关 {model_n} 子品牌", sub_n == sub_u, f"{sub_n!r} != {sub_u!r}")
    check(f"大小写无关 {model_n} LOGO", logo_n == logo_u, f"{logo_n} != {logo_u}")

print()
print(f"总计: 通过 {ok_count}, 失败 {fail_count}")
if fails:
    print("--- 失败项 ---")
    for f in fails:
        print("  " + f)
sys.exit(1 if fail_count else 0)
