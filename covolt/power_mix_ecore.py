# -*- coding: utf-8 -*-
"""PowerPage 的 EcoreMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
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

class EcoreMixin:

    def _build_ecore_card(self):
        card = Card("E 核倍频（单档策略，全部 E 核同频）")
        body = card.body()
        body.setSpacing(8)

        row = QHBoxLayout()
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(8)
        label = QLabel("E 核倍频")
        label.setFixedWidth(84)
        row.addWidget(label)
        self.e_ratio = self._spin(0, 999, 37, 1)
        self.e_ratio.setFixedWidth(74)
        self.e_ratio.setKeyboardTracking(False)
        self.e_ratio.setToolTip("E 核只有一档睿频策略：不管 1 个还是全部 E 核在运行，都用这个倍频")
        self.e_ratio.valueChanged.connect(self._ecore_changed)
        row.addWidget(self.e_ratio)
        row.addStretch(1)
        body.addLayout(row)

        note = QLabel("全部 E 核共用这一档倍频，不随活跃核心数变化。")
        note.setObjectName("muted")
        note.setWordWrap(True)
        body.addWidget(note)
        # 当前通道读不到/写不了 0x650 时（PawnIO），在卡片里一并说明
        self.ecore_readonly_note = QLabel("")
        self.ecore_readonly_note.setObjectName("muted")
        self.ecore_readonly_note.setWordWrap(True)
        self.ecore_readonly_note.setVisible(False)
        body.addWidget(self.ecore_readonly_note)
        self.ecore_hint = QLabel("")
        self.ecore_hint.setStyleSheet(f"color:{theme.ORANGE}; font-weight:700;")
        self.ecore_hint.setMinimumHeight(18)
        body.addWidget(self.ecore_hint)

        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 2, 0, 0)
        btn_row.setSpacing(8)
        btn_row.addStretch(1)
        self.btn_read_e = button("读取倍频", secondary=True)
        self.btn_read_e.clicked.connect(self.refresh_ecore)
        btn_row.addWidget(self.btn_read_e)
        self.btn_e_default = button("恢复默认", secondary=True)
        self.btn_e_default.clicked.connect(self.restore_default_ecore)
        btn_row.addWidget(self.btn_e_default)
        self.btn_apply_e = button("应用倍频")
        self.btn_apply_e.clicked.connect(self.apply_ecore)
        btn_row.addWidget(self.btn_apply_e)
        body.addLayout(btn_row)
        return card

    def set_ecore_visible(self, visible: bool):
        self.ecore_card.setVisible(visible)

    def restore_default_ecore(self):
        if self._default_e_ratio is None:
            self.app.set_status("还没有读到默认 E 核倍频，请先点“读取 E 核”")
            return
        self.e_ratio.blockSignals(True)
        self.e_ratio.setValue(max(8, min(85, self._default_e_ratio)))
        self.e_ratio.blockSignals(False)
        text = "已恢复为启动时读取的默认 E 核倍频（点“应用 E 核”写入）"
        self._show_ecore_hint(text)
        self.app.set_status(text)

    def _ecore_changed(self, value):
        target = max(8, min(85, value))
        if target == value:
            return
        self.e_ratio.blockSignals(True)
        self.e_ratio.setValue(target)
        self.e_ratio.blockSignals(False)
        text = f"E 核倍频需在 8-85 之间，已自动调整为 {target}x"
        self._show_ecore_hint(text)
        self.app.set_status(text)

    def refresh_ecore(self):
        """只读 E 核倍频（唯一睿频组）。"""
        backend = self.app.backend
        if backend is None:
            return
        res = msr.read_ecore_ratio(backend)
        if res:
            if self._default_e_ratio is None:
                self._default_e_ratio = max(8, min(85, res[0]))
            self.e_ratio.setValue(max(8, min(85, res[0])))
        self.app.set_status("已读取 E 核倍频（单组）")

    def apply_ecore(self):
        if self.e_count <= 0:
            self.app.set_status("本机没有 E 核，跳过 E 核倍频")
            return
        if not self.app.support.get("write_ecore", False):
            self.app.set_status("当前通道不允许写 E 核倍频（0x650）")
            return
        ratio = self.e_ratio.value()
        if not msr.write_ecore_ratio(self.app.backend, ratio, self.e_count):
            self.app.set_status("E 核倍频写入失败")
            return
        back = msr.read_ecore_ratio(self.app.backend)
        if back:
            self.app.cfg.set("ECORE", "ratio", back[0])
            self.e_ratio.setValue(max(8, min(85, back[0])))
        # 应用成功后才同步 HWP 锁频目标（改输入框未应用时保持不变）
        sync = getattr(self, "_sync_hwp_lock_view", None)
        if sync:
            sync()
        self.app.set_status(f"E 核倍频已应用：全部 {self.e_count} 个 E 核 = {back[0] if back else ratio}x")
