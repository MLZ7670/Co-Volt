"""Windows 11 浅色主题与全局 QSS。"""
from __future__ import annotations

import os
import sys

from PySide6.QtGui import QFont

# Win11 字体：中英统一走 Microsoft YaHei UI（Win11 中文界面正文字体，
# 拉丁字形与 Segoe UI 同源），避免中英混排时字重/笔画粗细不一致。
UI_FONT_FAMILIES = ["Microsoft YaHei UI", "Segoe UI Variable Text", "Segoe UI"]


def ui_font(point_size: float = 9, weight=QFont.Weight.Normal) -> QFont:
    font = QFont()
    font.setFamilies(UI_FONT_FAMILIES)
    font.setPointSizeF(point_size)
    font.setWeight(weight)
    # 关闭次像素定位：否则同一字在不同 x 位置按不同亚像素相位光栅化，
    # 同一行里笔画会在 2px/3px 之间跳动，看起来“粗细不均、发虚”。
    font.setHintingPreference(QFont.HintingPreference.PreferFullHinting)
    return font


def _resource(name):
    if getattr(sys, "frozen", False):
        base = getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(sys.executable)))
    else:
        base = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    return os.path.join(base, "resources", name).replace("\\", "/")


ARROW_UP = _resource("arrow_up.png")
ARROW_DOWN = _resource("arrow_down.png")
CHEVRON_DOWN = _resource("chevron_down.png")

BG = "#F3F3F3"
CARD = "#FFFFFF"
BORDER = "#E5E5E5"
ACCENT = "#0067C0"
# 悬停用更亮的蓝，按下用浅蓝，和常态深蓝形成明显对比
ACCENT_HOVER = "#2E8FE2"
ACCENT_PRESSED = "#5FA9E5"
ACCENT_SOFT = "#E5F1FB"
TEXT = "#1B1B1B"
SUB = "#6E6E6E"
GREEN = "#0F7B0F"
RED = "#C42B1C"
ORANGE = "#9D5D00"
BLUE_TEXT = "#0067C0"

QSS = f"""
QWidget {{
    font-family: "Microsoft YaHei UI", "Segoe UI Variable Text", "Segoe UI";
    font-size: 10pt;
    color: {TEXT};
}}
QMainWindow, QWidget#content {{
    __CONTENT_DECL__
}}
QWidget#page {{
    background: __PAGE_BG__;
}}
QWidget#sidebar {{
    background: __SIDEBAR_BG__;
    border-right: 1px solid {BORDER};
}}
QLabel#logo {{
    background: {ACCENT};
    color: white;
    border-radius: 8px;
    font-size: 10.5pt;
    font-weight: 700;
}}
QLabel#appLogo {{
    background: transparent;
}}
QLabel#brand {{
    font-size: 12.5pt;
    font-weight: 700;
    color: {TEXT};
}}
QLabel#brandSub, QLabel#pageSub, QLabel#status, QLabel#muted {{
    color: {SUB};
    font-size: 9pt;
}}
QLabel#pageTitle {{
    font-size: 19pt;
    font-weight: 700;
    color: {TEXT};
}}
QLabel#cardTitle {{
    font-size: 10.5pt;
    font-weight: 700;
    color: {TEXT};
}}
QLabel#rowLabel {{
    color: {SUB};
}}
QLabel#rowValue {{
    color: {TEXT};
}}
QLabel#accentValue {{
    color: {BLUE_TEXT};
}}
QLabel#okValue {{
    color: {GREEN};
}}
QLabel#badValue {{
    color: {RED};
}}
QLabel#warnText {{
    color: {ORANGE};
}}
QFrame#card {{
    background: __CARD_BG__;
    border: 1px solid __CARD_BORDER__;
    border-radius: 10px;
}}
QPushButton {{
    background: #0F6CBD;
    color: #FFFFFF;
    border: none;
    border-radius: 8px;
    padding: 6px 14px;
    min-height: 24px;
    font-weight: normal;
}}
QPushButton:hover {{
    background: {ACCENT_HOVER};
}}
QPushButton:pressed {{
    background: {ACCENT_PRESSED};
}}
QPushButton:disabled {{
    background: #F5F5F5;
    color: #9A9A9A;
}}
QPushButton#secondary {{
    background: #FDFDFD;
    color: {TEXT};
    border: 1px solid #D6D6D6;
    border-radius: 8px;
    font-weight: normal;
}}
QPushButton#secondary:hover {{
    background: #ECECEC;
    border-color: #B0B0B0;
}}
QPushButton#secondary:pressed {{
    background: #D8D8D8;
    border-color: #B8B8B8;
}}
QPushButton#secondary:disabled {{
    background: #F5F5F5;
    color: #A0A0A0;
    border-color: #E5E5E5;
}}
QPushButton[compact="true"] {{
    padding: 4px 10px;
    min-height: 22px;
    font-size: 9pt;
}}
QPushButton#nav {{
    background: transparent;
    color: {TEXT};
    text-align: left;
    border: none;
    border-left: 3px solid transparent;
    border-radius: 4px;
    padding: 8px 10px;
    font-weight: normal;
}}
QPushButton#nav:hover {{
    background: #EDEDED;
}}
QPushButton#nav:checked {{
    background: #EDEDED;
    border-left: 3px solid {ACCENT};
    color: {TEXT};
    font-weight: normal;
}}
QSpinBox, QDoubleSpinBox, QComboBox {{
    background: #FBFBFB;
    border: 1px solid #D6D6D6;
    border-bottom: 1px solid #8A8A8A;
    border-radius: 4px;
    padding: 3px 6px;
    min-height: 24px;
    selection-background-color: {ACCENT_SOFT};
    selection-color: {TEXT};
}}
QSpinBox:focus, QDoubleSpinBox:focus, QComboBox:focus {{
    background: #FFFFFF;
    border-bottom: 2px solid {ACCENT};
}}
QSpinBox, QDoubleSpinBox {{
    padding-right: 20px;
}}
QSpinBox::up-button, QDoubleSpinBox::up-button {{
    subcontrol-origin: border;
    subcontrol-position: top right;
    width: 18px;
    border: none;
    border-left: 1px solid #E5E5E5;
    border-top-right-radius: 4px;
    background: #F3F3F3;
}}
QSpinBox::down-button, QDoubleSpinBox::down-button {{
    subcontrol-origin: border;
    subcontrol-position: bottom right;
    width: 18px;
    border: none;
    border-left: 1px solid #E5E5E5;
    border-bottom-right-radius: 4px;
    background: #F3F3F3;
}}
QSpinBox::up-button:hover, QDoubleSpinBox::up-button:hover,
QSpinBox::down-button:hover, QDoubleSpinBox::down-button:hover {{
    background: #E4E4E4;
}}
QSpinBox::up-arrow, QDoubleSpinBox::up-arrow {{
    image: url("{ARROW_UP}");
    width: 10px;
    height: 7px;
}}
QSpinBox::down-arrow, QDoubleSpinBox::down-arrow {{
    image: url("{ARROW_DOWN}");
    width: 10px;
    height: 7px;
}}
QSpinBox:disabled, QDoubleSpinBox:disabled, QComboBox:disabled {{
    background: #F5F5F5;
    color: #9A9A9A;
    border-color: #E5E5E5;
}}
QComboBox {{
    background: #FFFFFF;
    border: 1px solid #DCDCDC;
    border-radius: 6px;
    padding: 4px 28px 4px 10px;
}}
QComboBox:hover {{
    border-color: #BFBFBF;
}}
QComboBox:focus {{
    background: #FFFFFF;
    border: 1px solid {ACCENT};
}}
QComboBox::drop-down {{
    border: none;
    width: 28px;
}}
QComboBox::down-arrow {{
    image: url("{CHEVRON_DOWN}");
    width: 12px;
    height: 8px;
}}
QComboBox QAbstractItemView {{
    background: #FFFFFF;
    border: 1px solid #D6D6D6;
    border-radius: 8px;
    padding: 4px;
    outline: 0;
    selection-background-color: transparent;
    selection-color: #FFFFFF;
}}
QComboBox QAbstractItemView::item {{
    min-height: 32px;
    padding: 0 10px;
    border: none;
    border-radius: 6px;
    background: #FFFFFF;
    color: {TEXT};
}}
QComboBox QAbstractItemView::item:hover {{
    background: #F2F2F2;
}}
QComboBox QAbstractItemView::item:selected {{
    background: #0F6CBD;
    color: #FFFFFF;
}}
QTableWidget {{
    background: white;
    alternate-background-color: #FAFAFA;
    border: none;
    gridline-color: #F0F0F0;
    selection-background-color: {ACCENT_SOFT};
    selection-color: {TEXT};
}}
QHeaderView::section {{
    background: #FAFAFA;
    color: {SUB};
    border: none;
    border-bottom: 1px solid #EDEDED;
    padding: 2px 6px;
    font-weight: 700;
}}
QTableCornerButton::section {{
    background: #FAFAFA;
    border: none;
}}
QScrollBar:vertical {{
    background: transparent;
    width: 8px;
    margin: 2px;
}}
QScrollBar::handle:vertical {{
    background: #C8C8C8;
    border-radius: 4px;
    min-height: 24px;
}}
QScrollBar::handle:vertical:hover {{
    background: #A8A8A8;
}}
QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical {{
    height: 0;
}}
QScrollBar::add-page:vertical, QScrollBar::sub-page:vertical {{
    background: transparent;
}}
QTextEdit, QLineEdit {{
    background: #FBFBFB;
    border: 1px solid #D6D6D6;
    border-bottom: 1px solid #8A8A8A;
    border-radius: 4px;
    padding: 4px;
    selection-background-color: {ACCENT_SOFT};
}}
QTextEdit:focus, QLineEdit:focus {{
    background: #FFFFFF;
    border-bottom: 2px solid {ACCENT};
}}
QToolTip {{
    background: #FFFFFF;
    color: {TEXT};
    border: 1px solid {BORDER};
    border-radius: 4px;
    padding: 4px;
}}
QMenu {{
    background: #FFFFFF;
    border: 1px solid {BORDER};
    border-radius: 8px;
    padding: 4px;
}}
QMenu::item {{
    padding: 6px 24px 6px 12px;
    border-radius: 4px;
}}
QMenu::item:selected {{
    background: #EDEDED;
}}
QDialog {{
    background: {BG};
}}
"""


def _hex_to_rgba(hex_color, alpha):
    """#RRGGBB -> rgba(r,g,b,a)，alpha 为 0..255。"""
    h = hex_color.lstrip("#")
    r, g, b = int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16)
    return f"rgba({r},{g},{b},{alpha})"


def resolve_background(value):
    """把配置里的背景值解析成实际路径。

    '@builtin' 是内置背景标记（打包后路径每次启动会变，不能存绝对路径）。
    """
    if not value:
        return ""
    if value == "@builtin":
        return _resource("background.png")
    return value


def build_qss(background_image="", card_opacity=100, sidebar_opacity=100):
    """生成带背景图/半透明卡片的 QSS。

    background_image: 背景图路径（留空则用纯色 BG）；
    card_opacity: 卡片不透明度 0..100（100=完全不透明，越小越透出背景）；
    sidebar_opacity: 侧边栏不透明度 0..100。
    """
    if background_image:
        # Windows 路径转 Qt 可识别的 URL
        path = background_image.replace("\\", "/")
        content_decl = f"border-image: url('{path}') 0 0 0 0 stretch stretch;"
        page_bg = "transparent"  # 页面透明，只让 content 画一次背景图
    else:
        content_decl = f"background: {BG};"
        page_bg = BG
    sidebar_bg = _hex_to_rgba("#FAFAFA", int(255 * max(0, min(100, sidebar_opacity)) / 100))
    card_alpha = int(255 * max(0, min(100, card_opacity)) / 100)
    card_bg = _hex_to_rgba(CARD, card_alpha)
    card_border = _hex_to_rgba(BORDER, card_alpha)
    return (_QSS_TEMPLATE
            .replace("__CONTENT_DECL__", content_decl)
            .replace("__PAGE_BG__", page_bg)
            .replace("__SIDEBAR_BG__", sidebar_bg)
            .replace("__CARD_BG__", card_bg)
            .replace("__CARD_BORDER__", card_border))


# 保存模板副本（build_qss 必须基于模板，不能基于已替换的结果）
_QSS_TEMPLATE = QSS
# 默认 QSS（无背景图、完全不透明），供未调用 build_qss 的场合使用
QSS = build_qss()

