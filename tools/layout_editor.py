"""Co-Volt 布局编辑器（独立工具，不影响主程序）。

用法：运行后拖动方块调整位置/大小，点“导出 JSON”，
然后让 AI 读取 tools/ui_layout_power.json 按坐标修改「功耗与散热」页。
"""
from __future__ import annotations

import json
import os
import sys

from PySide6.QtCore import QPoint, QRect, Qt
from PySide6.QtGui import QColor, QFont, QPainter, QPen
from PySide6.QtWidgets import (
    QApplication, QHBoxLayout, QLabel, QPushButton, QScrollArea, QVBoxLayout, QWidget,
)

CANVAS_W, CANVAS_H = 960, 1160
GRIP = 14

# key, 文本, 类型(row/btn/btn2/switch/label), x, y, w, h
ITEMS = [
    ("sec_power", "— 功耗墙（MSR 0x610）与 PL4 —", "label", 20, 10, 300, 24),
    ("pl1_row", "PL1 (W)  [4095.88]  [启用]   PL1 时间(s) [127]   BIOS 锁 bit63 提示", "row", 20, 38, 690, 30),
    ("btn_pl1", "应用 PL1", "btn", 790, 38, 110, 30),
    ("pl2_row", "PL2 (W)  [4095.88]  [启用]   PL2 时间(s) [6]   锁定状态: 未锁定", "row", 20, 76, 690, 30),
    ("btn_pl2", "应用 PL2", "btn", 790, 76, 110, 30),
    ("pl4_row", "PL4 (W)  [1023.88]   PL4 状态: 未锁定", "row", 20, 114, 420, 30),
    ("btn_pl4", "应用 PL4", "btn", 450, 114, 110, 30),
    ("no_pl", "不控制 PL", "switch", 790, 114, 130, 30),
    ("lock_pl", "锁定 PL（bit63）", "switch", 20, 152, 160, 30),
    ("pl_note", "0 = 关闭；超上限自动调整；锁定后需重启", "label", 200, 156, 520, 22),
    ("btn_read_power", "读取", "btn2", 700, 210, 90, 30),
    ("btn_apply_power", "应用功耗墙", "btn", 800, 210, 120, 30),

    ("sec_ratio", "— P 核睿频策略与 Ring —", "label", 20, 260, 300, 24),
    ("p_row", "1核[52] 2核[52] 3核[48] 4核[48] 5核[48] 6核[48] 7核[48] 8核[48]", "row", 20, 288, 600, 30),
    ("btn_apply_p", "应用 P 核倍频", "btn", 630, 288, 130, 30),
    ("ratio_hint", "每一档对应同时活跃的 P 核数量…", "label", 20, 322, 700, 22),
    ("allcore_row", "全核同频 [48]   [应用到全部档位]", "row", 20, 352, 290, 30),
    ("btn_read_ratio", "读取倍频", "btn2", 660, 352, 110, 30),
    ("btn_default_ratio", "恢复默认", "btn2", 780, 352, 110, 30),
    ("ring_row", "Ring 最小/最大倍频 [8] / [48]   回读: 8x/48x", "row", 20, 392, 380, 30),
    ("btn_ring", "应用 Ring 倍频", "btn", 410, 392, 130, 30),
    ("btn_all", "应用全部", "btn", 800, 392, 110, 30),
    ("ringbin_row", "Ring Down Bin（bit63）", "switch", 20, 432, 180, 30),
    ("btn_ringbin", "应用 Ring Bin", "btn", 210, 432, 120, 30),

    ("sec_hwp", "— Speed Shift / HWP 与 EPB —", "label", 20, 478, 300, 24),
    ("epp_row", "EPP (0=性能 255=省电) [84]   [持续保持 EPP]", "row", 20, 506, 420, 30),
    ("hwp_row", "HWP 最小性能 [27]   最大性能 [255]   [启用 HWP]", "row", 20, 542, 470, 30),
    ("epb_row", "EPB (0=性能 15=省电) [6]", "row", 20, 578, 260, 30),
    ("btn_epb", "应用 EPB", "btn", 290, 578, 110, 30),
    ("c1e_row", "启用 C1E      启用 SpeedStep / EIST", "row", 20, 614, 380, 30),
    ("btn_read_hwp", "读取", "btn2", 660, 506, 90, 30),
    ("btn_apply_hwp", "应用", "btn", 760, 506, 90, 30),

    ("sec_sw", "— CPU 状态开关 —", "label", 20, 660, 260, 24),
    ("turbo_row", "禁用 Turbo（MSR 0x1A0 bit38）", "switch", 20, 688, 300, 30),
    ("bd_row", "允许 BD PROCHOT（取消勾选 = 屏蔽外部降频）", "switch", 20, 724, 420, 30),
    ("cstate_row", "封装 C-State 限制 [8-C10]    PROCHOT 偏移 (°C) [3]", "row", 20, 760, 500, 30),
    ("clockmod_row", "启用 Clock Modulation（OS 级占空比限频）  占空比 [6.25%]", "row", 20, 796, 560, 30),
    ("tj_row", "温度墙 TjMax (°C)   100 °C（只读）   本机写入无效/已锁定", "row", 20, 832, 520, 30),
    ("btn_read_sw", "读取开关", "btn2", 660, 832, 110, 30),
    ("btn_apply_sw", "应用开关", "btn", 780, 832, 110, 30),

    ("sec_e", "— E 核倍频 —", "label", 20, 878, 180, 24),
    ("e_row", "E 核倍频 [37]   说明：所有 E 核同频", "row", 20, 906, 460, 30),
    ("btn_read_e", "读取 E 核", "btn2", 600, 906, 110, 30),
    ("btn_default_e", "恢复默认", "btn2", 720, 906, 100, 30),
    ("btn_apply_e", "应用 E 核", "btn", 830, 906, 110, 30),

    ("sec_icc", "— IccMax —", "label", 20, 952, 160, 24),
    ("icc_p_row", "IccMax P    [——滑块——]   [511.75 A]", "row", 20, 980, 500, 30),
    ("icc_e_row", "IccMax E    [——滑块——]   [511.75 A]", "row", 20, 1016, 500, 30),
    ("icc_r_row", "IccMax Ring [——滑块——]   [511.75 A]", "row", 20, 1052, 500, 30),
    ("icc_note", "VR 拓扑说明；511.75A = 解锁上限", "label", 20, 1088, 560, 22),
    ("btn_read_icc", "读取", "btn2", 700, 1088, 90, 30),
    ("btn_apply_icc", "应用 IccMax", "btn", 800, 1088, 120, 30),
]

OUT_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ui_layout_power.json")


class DragItem(QWidget):
    def __init__(self, canvas, key, text, kind, x, y, w, h):
        super().__init__(canvas)
        self.canvas = canvas
        self.key = key
        self.text = text
        self.kind = kind
        self.setGeometry(x, y, w, h)
        self.setCursor(Qt.OpenHandCursor)
        self._drag_off = None
        self._resize = False
        self.setToolTip(f"{key}\n拖动移动，拖右下角改大小")
        self.show()

    def paintEvent(self, _event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, True)
        r = self.rect().adjusted(0, 0, -1, -1)
        selected = self is self.canvas.selected
        if self.kind == "btn":
            p.setBrush(QColor("#0F6CBD"))
            p.setPen(Qt.NoPen)
            p.drawRoundedRect(r, 6, 6)
            p.setPen(QColor("#FFFFFF"))
        elif self.kind == "btn2":
            p.setBrush(QColor("#FFFFFF"))
            p.setPen(QPen(QColor("#C9CDD6"), 1))
            p.drawRoundedRect(r, 6, 6)
            p.setPen(QColor("#171717"))
        elif self.kind == "switch":
            p.setBrush(QColor("#F2F3F5"))
            p.setPen(QPen(QColor("#C9CDD6"), 1))
            p.drawRoundedRect(r, 6, 6)
            p.setPen(QColor("#171717"))
        elif self.kind == "label":
            p.setPen(QColor("#6B7280"))
        else:  # row
            p.setBrush(QColor("#FFFFFF"))
            p.setPen(QPen(QColor("#C9CDD6"), 1))
            p.drawRoundedRect(r, 6, 6)
            p.setPen(QColor("#171717"))
        if selected:
            p.setPen(QPen(QColor("#F59E0B"), 2))
            p.setBrush(Qt.NoBrush)
            p.drawRoundedRect(r, 6, 6)
        p.setFont(QFont("Microsoft YaHei UI", 9))
        p.drawText(r.adjusted(8, 0, -6, 0), Qt.AlignLeft | Qt.AlignVCenter, self.text)
        if self.kind in ("row", "switch", "btn"):
            p.setPen(QPen(QColor("#9CA3AF"), 1))
            p.drawLine(r.right() - 4, r.bottom() - 10, r.right() - 4, r.bottom() - 4)
            p.drawLine(r.right() - 10, r.bottom() - 4, r.right() - 4, r.bottom() - 4)

    def mousePressEvent(self, event):
        self.raise_()
        self.canvas.selected = self
        self.canvas.update()
        self._drag_off = event.position().toPoint()
        near = (self.width() - self._drag_off.x() < GRIP
                and self.height() - self._drag_off.y() < GRIP)
        self._resize = bool(near)
        self.setCursor(Qt.SizeFDiagCursor if self._resize else Qt.ClosedHandCursor)

    def mouseMoveEvent(self, event):
        if self._drag_off is None:
            return
        pos = event.position().toPoint()
        if self._resize:
            w = max(60, pos.x())
            h = max(24, pos.y())
            self.resize(min(w, CANVAS_W - self.x()), min(h, CANVAS_H - self.y()))
        else:
            x = max(0, min(CANVAS_W - self.width(), self.x() + pos.x() - self._drag_off.x()))
            y = max(0, min(CANVAS_H - self.height(), self.y() + pos.y() - self._drag_off.y()))
            self.move(x, y)

    def mouseReleaseEvent(self, _event):
        self._drag_off = None
        self.setCursor(Qt.OpenHandCursor)


class Canvas(QWidget):
    def __init__(self):
        super().__init__()
        self.setFixedSize(CANVAS_W, CANVAS_H)
        self.setStyleSheet("background:#FAFBFC;")
        self.selected = None
        self.items = {}
        for key, text, kind, x, y, w, h in ITEMS:
            self.items[key] = DragItem(self, key, text, kind, x, y, w, h)

    def paintEvent(self, _event):
        p = QPainter(self)
        p.setPen(QPen(QColor("#E5E7EB"), 1))
        for x in range(0, CANVAS_W, 20):
            for y in range(0, CANVAS_H, 20):
                p.drawPoint(x, y)

    def layout_dict(self):
        return {key: [w.x(), w.y(), w.width(), w.height()] for key, w in self.items.items()}

    def reset(self):
        for key, text, kind, x, y, w, h in ITEMS:
            self.items[key].setGeometry(x, y, w, h)
        self.selected = None
        self.update()


class Editor(QWidget):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Co-Volt 布局编辑器 · 拖动后导出 JSON")
        self.resize(1000, 820)
        root = QVBoxLayout(self)
        root.setContentsMargins(8, 8, 8, 8)
        root.setSpacing(6)

        bar = QHBoxLayout()
        tip = QLabel("拖动方块调整位置；拖右下角改宽度；完成后点“导出 JSON”，"
                     f"文件会保存到 tools/ui_layout_power.json")
        tip.setStyleSheet("color:#6B7280;")
        bar.addWidget(tip, 1)
        btn_reset = QPushButton("重置")
        btn_reset.clicked.connect(lambda: self.canvas.reset())
        btn_export = QPushButton("导出 JSON")
        btn_export.clicked.connect(self.export)
        btn_copy = QPushButton("复制 JSON")
        btn_copy.clicked.connect(self.copy)
        for b in (btn_reset, btn_copy, btn_export):
            b.setFixedHeight(30)
            bar.addWidget(b)
        root.addLayout(bar)

        self.status = QLabel("")
        self.status.setStyleSheet("color:#0F6CBD;")
        root.addWidget(self.status)

        scroll = QScrollArea()
        scroll.setWidgetResizable(False)
        self.canvas = Canvas()
        scroll.setWidget(self.canvas)
        root.addWidget(scroll, 1)

    def payload(self):
        return {
            "canvas": [CANVAS_W, CANVAS_H],
            "items": self.canvas.layout_dict(),
        }

    def export(self):
        data = self.payload()
        try:
            with open(OUT_PATH, "w", encoding="utf-8") as fh:
                json.dump(data, fh, ensure_ascii=False, indent=2)
        except OSError as exc:
            self.status.setText(f"写入失败: {exc}")
            return
        self.status.setText(f"已导出: {OUT_PATH}（把这个路径告诉 AI 即可）")

    def copy(self):
        QApplication.clipboard().setText(json.dumps(self.payload(), ensure_ascii=False))
        self.status.setText("JSON 已复制到剪贴板")


def main():
    app = QApplication(sys.argv)
    app.setFont(QFont("Microsoft YaHei UI", 9))
    win = Editor()
    win.show()
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
