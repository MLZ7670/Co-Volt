"""限制原因窗口：红 = 正在触发（status 位），黄 = 触发过（log 位），灰 = 未触发。"""
from __future__ import annotations

import time

from PySide6.QtCore import Qt, QTimer
from PySide6.QtGui import QFont
from PySide6.QtWidgets import (
    QDialog, QGridLayout, QHBoxLayout, QLabel, QTextEdit, QVBoxLayout, QWidget,
)

from . import msr
from .widgets import Card, button

RED_STYLE = "background:#FDE8E8;color:#DC2626;border:1px solid #F7B4B4;border-radius:6px;"
YELLOW_STYLE = "background:#FEF6DA;color:#B45309;border:1px solid #F3D48A;border-radius:6px;"
OFF_STYLE = "background:#F7F8FB;color:#8B909C;border:1px solid #ECEEF4;border-radius:6px;"


class ReasonGroup(QWidget):
    def __init__(self, domain, generation=0, arch="", parent=None):
        super().__init__(parent)
        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(6)

        self.domain = domain
        self.table = msr.limit_reason_table(domain, generation, arch)
        grid = QGridLayout()
        grid.setHorizontalSpacing(6)
        grid.setVerticalSpacing(6)
        self.chips = []
        for i, (bit, name) in enumerate(sorted(self.table.items())):
            chip = QLabel(name)
            chip.setAlignment(Qt.AlignCenter)
            chip.setFixedHeight(26)
            chip.setStyleSheet(OFF_STYLE)
            grid.addWidget(chip, i // 4, i % 4)
            self.chips.append((bit, chip))
        self.other = QLabel("其他")
        self.other.setAlignment(Qt.AlignCenter)
        self.other.setFixedHeight(26)
        self.other.setStyleSheet(OFF_STYLE)
        grid.addWidget(self.other, len(self.chips) // 4, len(self.chips) % 4)
        layout.addLayout(grid)
        self._known = 0
        for bit in self.table:
            self._known |= 1 << bit

    def update_value(self, status, history):
        for bit, chip in self.chips:
            if (status >> bit) & 1:
                chip.setStyleSheet(RED_STYLE)
            elif (history >> bit) & 1:
                chip.setStyleSheet(YELLOW_STYLE)
            else:
                chip.setStyleSheet(OFF_STYLE)
        unknown_status = status & ~self._known & msr.LIMIT_STATUS_MASK
        unknown_hist = history & ~self._known & msr.LIMIT_STATUS_MASK
        if unknown_status:
            self.other.setStyleSheet(RED_STYLE)
        elif unknown_hist:
            self.other.setStyleSheet(YELLOW_STYLE)
        else:
            self.other.setStyleSheet(OFF_STYLE)


class LimitReasonsDialog(QDialog):
    def __init__(self, app, cpu_name="", parent=None):
        super().__init__(parent)
        self.app = app
        self.setWindowTitle("限制原因 - " + cpu_name)
        self.resize(880, 700)
        root = QVBoxLayout(self)
        root.setContentsMargins(16, 14, 16, 14)
        root.setSpacing(10)

        legend = QLabel("红色 = 正在触发（status 位）　黄色 = 触发过（log 位）　灰色 = 未触发")
        legend.setObjectName("muted")
        root.addWidget(legend)

        gen = 0
        self.arch = ""
        if cpu_name:
            from .machine import cpu_arch, cpu_generation
            gen, _code = cpu_generation(cpu_name)
            self.arch, _arch_label = cpu_arch(cpu_name)
        self.generation = gen
        core_msr, gfx_msr, ring_msr = msr.limit_msrs(gen, self.arch)

        self.core = self.core_card = None
        self.gfx = self.gfx_card = None
        self.ring = self.ring_card = None
        if core_msr:
            self.core, self.core_card = self._group_card(
                root, f"CORE 限制原因（MSR 0x{core_msr:03X}）", "core")
        if gfx_msr:
            self.gfx, self.gfx_card = self._group_card(
                root, f"GPU 限制原因（MSR 0x{gfx_msr:03X}）", "gfx")
        if ring_msr:
            self.ring, self.ring_card = self._group_card(
                root, f"RING 限制原因（MSR 0x{ring_msr:03X}）", "ring")

        if not core_msr:
            note_text = "当前平台不支持 Intel 性能限制原因寄存器（仅限 Intel 处理器）"
        elif not gfx_msr:
            note_text = "GPU 限制原因不可用：1-3 代没有 0x6B0 核显限制原因寄存器"
        elif getattr(app, "has_igpu", None) is False:
            note_text = "GPU 限制原因不可用：本机未检测到 Intel 核显"
        else:
            note_text = "GPU 限制原因读取失败（MSR 0x6B0）"
        self.gfx_note = QLabel(note_text)
        self.gfx_note.setObjectName("muted")
        self.gfx_note.setVisible(not core_msr or not gfx_msr)
        root.insertWidget(1, self.gfx_note)

        bottom = QHBoxLayout()
        bottom.addWidget(QLabel("变化日志"))
        bottom.addStretch(1)
        self.btn_clear_records = button("清除触发记录", secondary=True)
        self.btn_clear_records.setToolTip("清空本程序记录的“触发过”历史，并把硬件 log 位写 0 复位")
        self.btn_clear_records.setEnabled(bool(core_msr))
        self.btn_clear_records.clicked.connect(self._clear_records)
        bottom.addWidget(self.btn_clear_records)
        clear = button("清空日志", secondary=True)
        clear.clicked.connect(self._clear_text)
        bottom.addWidget(clear)
        root.addLayout(bottom)

        self.log = QTextEdit()
        self.log.setReadOnly(True)
        self.log.setFont(QFont("Consolas", 9))
        self.log.setFixedHeight(150)
        root.addWidget(self.log)

        self._last = {}
        self.timer = QTimer(self)
        self.timer.setInterval(500)
        self.timer.timeout.connect(self._tick)
        self.timer.start()
        self._tick()

    def _groups(self):
        items = []
        if self.core is not None:
            items.append(("CORE", "core", self.core, self.core_card))
        if self.gfx is not None:
            items.append(("GPU", "gfx", self.gfx, self.gfx_card))
        if self.ring is not None:
            items.append(("RING", "ring", self.ring, self.ring_card))
        return items

    def _group_card(self, root, title, domain):
        card = Card(title)
        group = ReasonGroup(domain, self.generation, self.arch)
        card.body().addWidget(group)
        root.addWidget(card)
        return group, card

    def _tick(self):
        app = self.app
        if app.backend is None:
            return
        gfx_valid = (self.gfx_card is not None
                     and getattr(app, "limit_gfx_available", False))
        if self.gfx_card is not None:
            self.gfx_card.setVisible(gfx_valid)
            self.gfx_note.setVisible(not gfx_valid)
            src = getattr(app, "limit_gfx_source", "")
            title = "GPU 限制原因" + (f"（{src}）" if src else "")
            label = self.gfx_card.findChild(QLabel, "cardTitle")
            if label is not None and label.text() != title:
                label.setText(title)
        for label, key, group, _card in self._groups():
            if key == "gfx" and not gfx_valid:
                continue
            status = app.limit_status.get(key, 0)
            history = app.limit_history.get(key, 0)
            group.update_value(status, history)
            old = self._last.get(key)
            if old is not None and status != old:
                names = []
                for bit in range(15):
                    label_text = group.table.get(bit)
                    if not label_text:
                        continue
                    if (status >> bit) & 1 and not ((old >> bit) & 1):
                        names.append(f"+{label_text}")
                    elif (old >> bit) & 1 and not ((status >> bit) & 1):
                        names.append(f"-{label_text}")
                if names:
                    self.log.append(f"[{time.strftime('%H:%M:%S')}] {label}  " + "  ".join(names))
            self._last[key] = status

    def _clear_records(self):
        self.app.reset_limit_history()
        self._last = {}
        self.log.clear()
        self.log.append(f"[{time.strftime('%H:%M:%S')}] 已清除触发记录（正在触发的红色状态不受影响）")
        self._tick()

    def _clear_text(self):
        self.log.clear()

    def closeEvent(self, event):
        self.timer.stop()
        super().closeEvent(event)
