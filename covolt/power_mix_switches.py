# -*- coding: utf-8 -*-
"""PowerPage 的 SwitchesMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
from __future__ import annotations
import time
from PySide6.QtCore import QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen
from PySide6.QtWidgets import (
    QAbstractSpinBox, QComboBox, QDoubleSpinBox, QGridLayout, QHBoxLayout, QLabel,
    QPushButton, QSlider, QSpinBox, QStyle, QVBoxLayout, QWidget,
)
from . import msr, powerplan, theme, widgets
from .widgets import Card, Switch, button
from ._power_common import (
    PLANE_RATIO_LABELS, PL1_MAX, PL4_MAX, ICC_MAX, _TrimSpin, _JumpSlider,
)

class SwitchesMixin:

    def _build_switches_card(self):
        card = Card("CPU 状态开关（读-改-写，保留其它位）")
        body = card.body()
        body.setSpacing(8)

        def make_row(*widgets):
            hbox = QHBoxLayout()
            hbox.setContentsMargins(0, 0, 0, 0)
            hbox.setSpacing(8)
            for widget in widgets:
                hbox.addWidget(widget)
            hbox.addStretch(1)
            body.addLayout(hbox)
            return hbox

        self.turbo_disable = Switch("禁用 Turbo")
        self.turbo_disable.setToolTip("MSR 0x1A0 bit38")
        self.bd_prochot = Switch("允许 BD PROCHOT")
        self.bd_prochot.setToolTip("取消勾选 = 屏蔽外部降频信号")
        make_row(self.turbo_disable, self.bd_prochot)

        self.cstate_label = QLabel("封装 C-State 限制")
        self.cstate = QComboBox()
        for i, name in enumerate(["C0/C1", "C2", "C3", "C6", "C7", "C7S", "C8", "C9", "C10"]):
            self.cstate.addItem(f"{i} - {name}")
        self.cstate.setFixedWidth(140)
        self.prochot_label = QLabel("PROCHOT 偏移 (°C)")
        self.prochot = QSpinBox()
        self.prochot.setRange(0, 63)
        self.prochot.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        self.prochot.setFixedWidth(88)
        make_row(self.cstate_label, self.cstate, self.prochot_label, self.prochot)

        self.clock_mod = Switch("启用 Clock Modulation")
        self.clock_mod.setToolTip("OS 级占空比限频；对 HWP 机器效果有限")
        self.duty_label = QLabel("占空比")
        self.duty = QComboBox()
        for i in range(15, -1, -1):
            self.duty.addItem(f"{(i + 1) * 6.25:g}%")
        self.duty.setFixedWidth(104)
        make_row(self.clock_mod, self.duty_label, self.duty)

        self.tj_label = QLabel("温度墙 TjMax (°C)")
        self.tjmax = self._spin(50, 110, 100, 1)
        self.tjmax.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        self.tjmax.setFixedWidth(88)
        # 不可写时用只读文本代替输入框
        self.tj_readonly = QLabel("--")
        self.tj_readonly.setStyleSheet(f"color:{theme.RED}; font-weight:700;")
        self.tj_status = QLabel("TjMax: 检测中...")
        make_row(self.tj_label, self.tjmax, self.tj_readonly, self.tj_status)

        row = QHBoxLayout()
        row.setContentsMargins(0, 2, 0, 0)
        row.setSpacing(8)
        row.addStretch(1)
        self.btn_read_switch = button("读取开关", secondary=True)
        self.btn_read_switch.clicked.connect(self.refresh_switches)
        row.addWidget(self.btn_read_switch)
        self.btn_apply_switch = button("应用开关")
        self.btn_apply_switch.clicked.connect(self.apply_switches)
        row.addWidget(self.btn_apply_switch)
        self.btn_tj = button("应用 TjMax")
        self.btn_tj.clicked.connect(self.apply_tjmax)
        row.addWidget(self.btn_tj)
        body.addLayout(row)

        note = QLabel("限制 C-State 或 Clock Modulation 会明显影响性能与续航")
        note.setObjectName("muted")
        note.setWordWrap(True)
        body.addWidget(note)
        # 通道读不到 0x1A0/0x1FC/0x19A、或写不了 0x1A2 时（PawnIO），本卡给出原因说明
        self.switch_readonly_note = QLabel("")
        self.switch_readonly_note.setObjectName("muted")
        self.switch_readonly_note.setWordWrap(True)
        self.switch_readonly_note.setVisible(False)
        body.addWidget(self.switch_readonly_note)
        return card

    def refresh_switches(self):
        backend = self.app.backend
        if backend is None:
            return
        value = msr.read_turbo_disabled(backend)
        if value is not None:
            self.turbo_disable.setChecked(value)
        value = msr.read_bd_prochot(backend)
        if value is not None:
            self.bd_prochot.setChecked(value)
        limit = msr.read_cstate_limit(backend)
        if limit is not None:
            self.cstate.setCurrentIndex(max(0, min(8, limit)))
        offset = msr.read_prochot_offset(backend)
        if offset is not None:
            self.prochot.setValue(offset)
        cm = msr.read_clock_mod(backend)
        if cm:
            self.clock_mod.setChecked(cm[0])
            self.duty.setCurrentIndex(15 - max(0, min(15, cm[1])))
        self.tjmax.setValue(msr.read_tjmax(backend))
        raw_tj = msr.read_tjmax_raw(backend)
        if raw_tj is not None:
            tj = (raw_tj >> 16) & 0xFF
            off = (raw_tj >> 24) & 0x3F
            self.tjmax.setToolTip(
                f"MSR 0x1A2=0x{raw_tj:08X}\nTjMax=(bits23:16)={tj} °C，"
                f"PROCHOT 偏移=(bits29:24)={off}")
            self.tj_status.setToolTip(
                f"MSR 0x1A2=0x{raw_tj:08X}；Intel ARK 标称 Tjunction=100 °C。")
        self._update_tj_view()
        self.app.set_status("已读取状态开关")

    def _update_tj_view(self):
        writable = self.app.support.get("tj_writable", False)
        show = getattr(self.app, "cpu_arch", "") != "amd"
        self.tj_label.setVisible(show)
        self.tj_status.setVisible(show)
        self.tjmax.setVisible(show and writable)
        self.btn_tj.setVisible(show and writable)
        self.tj_readonly.setVisible(show and not writable)
        if not show:
            return
        if writable:
            self.tj_status.setText(f"TjMax: {self.tjmax.value()} °C（可修改）")
            self.tj_status.setStyleSheet(f"color:{theme.GREEN};")
        else:
            self.tj_readonly.setText(f"{self.tjmax.value()} °C（只读）")
            self.tj_status.setText("本机写入无效/已锁定")
            self.tj_status.setStyleSheet(f"color:{theme.RED};")

    def apply_switches(self, silent=False):
        backend = self.app.backend
        ok_all = True
        if self.app.support.get("switches", False):
            ok_all &= msr.set_turbo_disabled(backend, self.turbo_disable.isChecked())
            ok_all &= msr.set_bd_prochot(backend, self.bd_prochot.isChecked())
            ok_all &= msr.set_cstate_limit(backend, self.cstate.currentIndex())
            duty = 15 - self.duty.currentIndex()
            ok_all &= msr.set_clock_mod(backend, self.clock_mod.isChecked(), duty)
        if self.app.support.get("write_prochot", False):
            ok_all &= msr.set_prochot_offset(backend, self.prochot.value())
        cfg = self.app.cfg
        cfg.set("SW", "turbo_disable", self.turbo_disable.isChecked())
        cfg.set("SW", "bd_prochot", self.bd_prochot.isChecked())
        cfg.set("SW", "cstate", self.cstate.currentIndex())
        cfg.set("SW", "prochot_offset", self.prochot.value())
        cfg.set("SW", "clockmod", self.clock_mod.isChecked())
        cfg.set("SW", "duty", 15 - self.duty.currentIndex())
        if silent:
            return
        if not self.app.support.get("switches", False):
            self.app.set_status("仅应用了 PROCHOT 偏移；其余开关需 WinRing0")
        else:
            self.app.set_status("开关已应用" if ok_all else "部分开关写入失败")

    def apply_tjmax(self):
        if not self.app.support.get("tj_writable", False):
            self.app.set_status("本机 TjMax 写入无效或已锁定，仅只读显示")
            return
        target = self.tjmax.value()
        ok, actual = msr.set_tjmax(self.app.backend, target)
        if not ok or actual != target:
            self.app.set_status(f"TjMax 写入未生效（回读 {actual} °C）")
            return
        self.app.cfg.set("TEMP", "tjmax", actual)
        self.app.set_status(f"TjMax 已设置为 {actual} °C")
