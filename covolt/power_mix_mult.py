# -*- coding: utf-8 -*-
"""PowerPage 的 MultMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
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

class MultMixin:

    def refresh_multiplier(self):
        current = msr.read_perf_ctl(self.app.backend)
        if current is None:
            self.app.set_status("读取 Multiplier 失败（MSR 0x199）")
            return
        self.mult_spin.setValue(max(8, min(60, current)))
        self.app.set_status(f"当前 Multiplier: {current}x")

    def apply_multiplier(self):
        value = self.mult_spin.value()
        if not msr.set_perf_ctl(self.app.backend, value):
            self.app.set_status("Multiplier 写入失败（MSR 0x199）")
            return
        self._mult_ratio = value
        back = msr.read_perf_ctl(self.app.backend)
        self.app.cfg.set("MULT", "ratio", value)
        self.app.set_status(f"Multiplier 已设置为 {back if back is not None else value}x")

    def keep_multiplier_tick(self):
        """Windows 会覆盖 PERF_CTL；勾选“持续保持”时周期性重写。"""
        if (self.mult_box.isHidden() or not self.keep_mult.isChecked()
                or self._mult_ratio <= 0 or self.app.backend is None):
            return
        msr.set_perf_ctl(self.app.backend, self._mult_ratio)
