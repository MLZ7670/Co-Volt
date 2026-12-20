"""功耗与散热页。"""
from __future__ import annotations

import time

from PySide6.QtCore import QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen
from PySide6.QtWidgets import (
    QAbstractSpinBox, QComboBox, QDoubleSpinBox, QGridLayout, QHBoxLayout, QLabel, QPushButton,
    QSlider, QSpinBox, QStyle, QVBoxLayout, QWidget,
)

from . import msr, powerplan, theme
from .power_mix_common import CommonMixin
from .power_mix_power import PowerMixin
from .power_mix_ratio import RatioMixin
from .power_mix_hwp import HwpMixin
from .power_mix_switches import SwitchesMixin
from .power_mix_ecore import EcoreMixin
from .power_mix_mult import MultMixin
from ._power_common import _TrimSpin, _JumpSlider
from .widgets import Card, Switch, button

PLANE_RATIO_LABELS = [f"{i}核" for i in range(1, 17)]
PL1_MAX = 4095.88   # 0x7FFF × 0.125W
PL4_MAX = 1023.88   # 0x1FFF × 0.125W
ICC_MAX = 511.75    # 0x7FF × 0.25A


class PowerPage(CommonMixin, PowerMixin, RatioMixin, HwpMixin,
                SwitchesMixin, EcoreMixin, MultMixin, QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")
        self._last_epp_apply = 0.0
        self.p_count = 8
        self.e_count = 8
        self._mult_ratio = 0
        self._default_p_ratios = None
        self._default_e_ratio = None
        self._hwp_cap = {}
        self._epp_before_lock = 84
        self._epb_before_lock = 6
        self._min_state_before = None
        self._eist_before_lock = None
        self._c1e_before_lock = None
        self._last_plan_check = 0.0
        # 功率上限按机器实际 power_unit 动态计算（默认 0.125W → 4095.88W），
        # refresh 时按真实 power_unit 更新；输入超限时自动夹到这里。
        self._pl_max = msr.power_limit_max(0.125)
        self._mmio_pl_max = self._pl_max

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        # 顶部一键操作：整页参数写入硬件并保存配置（下次启动自动应用）
        top_row = QHBoxLayout()
        top_row.setContentsMargins(0, 0, 0, 0)
        top_row.setSpacing(8)
        self.btn_read_all = button("刷新当前值", secondary=True)
        self.btn_read_all.setToolTip("重新读取本页硬件当前值（功耗墙 / 倍频 / Ring / HWP / 开关 / IccMax / MMIO）")
        self.btn_read_all.clicked.connect(self.refresh)
        self.btn_apply_save = button("应用并保存")
        self.btn_apply_save.setToolTip("把本页全部参数写入硬件并保存到配置文件；下次启动将自动应用")
        self.btn_apply_save.clicked.connect(self.apply_and_save)
        top_row.addStretch(1)
        top_row.addWidget(self.btn_read_all)
        top_row.addWidget(self.btn_apply_save)
        root.addLayout(top_row)

        self.power_card = self._build_power_card()
        root.addWidget(self.power_card)
        self.ratio_card = self._build_ratio_card()
        root.addWidget(self.ratio_card)
        self.hwp_card = self._build_hwp_card()
        root.addWidget(self.hwp_card)
        self.sw_card = self._build_switches_card()
        root.addWidget(self.sw_card)
        self.ecore_card = self._build_ecore_card()
        root.addWidget(self.ecore_card)
        self.icc_card = self._build_icc_card()
        root.addWidget(self.icc_card)
        root.addStretch(1)
        for btn in self.findChildren(QPushButton):
            btn.setProperty("compact", True)
        # Windows 会频繁改写 PERF_CTL，用独立定时器保持
        self._mult_timer = QTimer(self)
        self._mult_timer.setInterval(200)
        self._mult_timer.timeout.connect(self.keep_multiplier_tick)
        self._mult_timer.start()
        # 各类提示只显示 5 秒，避免长期占着界面
        self._pl_hint_timer = self._hint_timer(self.pl_hint)
        self._ratio_hint_timer = self._hint_timer(self.ratio_hint)
        self._ecore_hint_timer = self._hint_timer(self.ecore_hint)
        # E 核锁频目标只在“应用倍频”后更新，改输入框（未应用）时不变。
        self._install_input_tips()
        # MMIO 输入框常驻显示：启动后读一次真实值填进去（关闭态置灰只读也显示读数）
        QTimer.singleShot(100, self.refresh_mmio)

    # ---------- 卡片 ----------

    # ---------- 工具 ----------

    # ---------- PL 锁定 ----------

    # ---------- 支持性 ----------

    # ---------- 读取 ----------

    # ---------- 写入 ----------

    # ---------- 配置 ----------
