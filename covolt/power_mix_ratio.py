# -*- coding: utf-8 -*-
"""PowerPage 的 RatioMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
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

class RatioMixin:

    def _build_ratio_card(self):
        card = Card("P 核睿频策略（按同时活跃核心数分档）与 Ring")
        grid = QGridLayout()
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(8)
        grid.setContentsMargins(0, 2, 0, 0)
        self.p_ratios = []
        self.p_labels = []
        for i in range(16):
            label = QLabel(PLANE_RATIO_LABELS[i])
            label.setObjectName("rowLabel")
            label.setFixedWidth(38)
            spin = self._spin(0, 999, 48, 1)
            spin.setFixedWidth(84)
            spin.setKeyboardTracking(False)
            spin.setToolTip(f"同时有 {i + 1} 个 P 核活跃时，这 {i + 1} 个核心运行的倍频")
            spin.valueChanged.connect(lambda _v, idx=i: self._ratio_changed(idx))
            # 每行 4 档，输入框更宽，不显局促
            grid.addWidget(label, i // 4, (i % 4) * 2)
            grid.addWidget(spin, i // 4, (i % 4) * 2 + 1)
            if i >= 8:
                label.setVisible(False)
                spin.setVisible(False)
            self.p_ratios.append(spin)
            self.p_labels.append(label)
        self.btn_apply_p = button("应用 P 核睿频")
        self.btn_apply_p.clicked.connect(self.apply_p_ratios)
        # 按钮跟在最后一档后面，同一行
        self._ratio_grid = grid
        grid.addWidget(self.btn_apply_p, 1, 8, 1, 1, Qt.AlignLeft)
        grid.setColumnStretch(9, 1)
        card.body().addLayout(grid)
        hint = QLabel("每一档对应“同时有几个 P 核在运行”：例如 5 个 P 核同时跑时，"
                      "这 5 个核都用“5 核”档的倍频；核心越多，倍频通常越低。")
        hint.setObjectName("muted")
        hint.setWordWrap(True)
        card.body().addWidget(hint)
        self.ratio_hint = QLabel("")
        self.ratio_hint.setStyleSheet(f"color:{theme.ORANGE}; font-weight:700;")
        self.ratio_hint.setWordWrap(True)
        # 固定留出一行提示位置，提示出现/消失时卡片不跳动
        self.ratio_hint.setMinimumHeight(18)
        card.body().addWidget(self.ratio_hint)

        all_row = QHBoxLayout()
        all_row.setContentsMargins(0, 0, 0, 0)
        all_row.setSpacing(8)
        all_row.addWidget(QLabel("全核同频"))
        self.all_core_ratio = self._spin(8, 85, 48, 1)
        self.all_core_ratio.setFixedWidth(68)
        self.all_core_ratio.setKeyboardTracking(False)
        self.all_core_ratio.setToolTip(
            "把全部 P 核档位统一成这个倍频（点“应用全核同频”或“应用 P 核睿频”生效）；"
            "默认自动读取为本机全核睿频（倍频表最后一档）")
        all_row.addWidget(self.all_core_ratio)
        self.btn_all_core = button("应用全核同频")
        self.btn_all_core.clicked.connect(self.apply_all_core_ratio)
        all_row.addWidget(self.btn_all_core)
        all_row.addStretch(1)
        card.body().addLayout(all_row)

        row = QHBoxLayout()
        row.setContentsMargins(0, 2, 0, 0)
        row.setSpacing(8)
        self.ring_label = QLabel("Ring 最小/最大倍频")
        row.addWidget(self.ring_label)
        self.ring_min = self._spin(8, 60, 8, 1)
        self.ring_min.setFixedWidth(62)
        self.ring_min.setKeyboardTracking(False)
        self.ring_min.setToolTip("缓存/Ring 最小倍频（MSR 0x620 bits15:8）")
        row.addWidget(self.ring_min)
        self.ring_sep = QLabel("/")
        row.addWidget(self.ring_sep)
        self.ring_max = self._spin(8, 60, 45, 1)
        self.ring_max.setFixedWidth(62)
        self.ring_max.setKeyboardTracking(False)
        self.ring_max.setToolTip("缓存/Ring 最大倍频（MSR 0x620 bits7:0）")
        row.addWidget(self.ring_max)
        self.ring_limits = QLabel("回读: --")
        self.ring_limits.setStyleSheet(f"color:{theme.BLUE_TEXT};")
        row.addWidget(self.ring_limits)
        self.btn_apply_ring = button("应用 Ring 倍频")
        self.btn_apply_ring.clicked.connect(self.apply_ring_ratio)
        row.addWidget(self.btn_apply_ring)
        row.addStretch(1)
        card.body().addLayout(row)

        row2 = QHBoxLayout()
        row2.setContentsMargins(0, 0, 0, 0)
        row2.setSpacing(8)
        self.ring_bin = Switch("Ring Down Bin（bit63）")
        self.ring_bin.setToolTip("写 MSR 0x620 bit63；本机不支持（写入被拒绝）时该选项自动隐藏")
        row2.addWidget(self.ring_bin)
        row2.addStretch(1)
        card.body().addLayout(row2)

        # 其余按钮统一放在卡片右下角
        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 2, 0, 0)
        btn_row.setSpacing(8)
        btn_row.addStretch(1)
        self.btn_read_ratio = button("读取倍频", secondary=True)
        self.btn_read_ratio.clicked.connect(self.refresh_ratios)
        self.btn_ratio_default = button("恢复默认", secondary=True)
        self.btn_ratio_default.clicked.connect(self.restore_default_ratios)
        self.btn_apply_all_ratio = button("应用倍频")
        self.btn_apply_all_ratio.setToolTip("同时应用 P 核睿频与 Ring 倍频")
        self.btn_apply_all_ratio.clicked.connect(self.apply_all_ratios)
        self.btn_apply_ring_bin = button("应用 Ring Bin")
        self.btn_apply_ring_bin.clicked.connect(self.apply_ring_bin)
        for widget in (self.btn_read_ratio, self.btn_ratio_default,
                       self.btn_apply_all_ratio, self.btn_apply_ring_bin):
            btn_row.addWidget(widget)
        card.body().addLayout(btn_row)

        # 当前通道写不了倍频时，这里给一句明确说明（输入框与按钮同时置灰）
        self.ratio_readonly_note = QLabel("")
        self.ratio_readonly_note.setObjectName("muted")
        self.ratio_readonly_note.setWordWrap(True)
        self.ratio_readonly_note.setVisible(False)
        card.body().addWidget(self.ratio_readonly_note)

        self.mult_box = QWidget()
        mrow = QHBoxLayout(self.mult_box)
        mrow.setContentsMargins(0, 0, 0, 0)
        mrow.setSpacing(8)
        label = QLabel("Multiplier（IA32_PERF_CTL 0x199）")
        mrow.addWidget(label)
        self.mult_spin = self._spin(8, 60, 0, 1)
        self.mult_spin.setFixedWidth(62)
        self.mult_spin.setToolTip("TS 的 Set Multiplier：写 MSR 0x199 bits15:8（8-60）")
        mrow.addWidget(self.mult_spin)
        self.btn_read_mult = button("读取", secondary=True)
        self.btn_read_mult.clicked.connect(self.refresh_multiplier)
        mrow.addWidget(self.btn_read_mult)
        self.btn_apply_mult = button("应用倍频")
        self.btn_apply_mult.clicked.connect(self.apply_multiplier)
        mrow.addWidget(self.btn_apply_mult)
        self.keep_mult = Switch("持续保持（防系统覆盖）")
        self.keep_mult.setChecked(True)
        self.keep_mult.setToolTip("Windows 会不断改写 IA32_PERF_CTL；开启后每秒重写一次")
        mrow.addWidget(self.keep_mult)
        mrow.addStretch(1)
        card.body().addWidget(self.mult_box)
        self.mult_box.setVisible(False)

        return card

    def _set_ratio(self, index, value):
        spin = self.p_ratios[index]
        spin.blockSignals(True)
        spin.setValue(value)
        spin.blockSignals(False)
        # 仅改输入框值，不同步 HWP 锁频目标——锁频目标只在“应用倍频”成功后更新。

    def _ratio_notice(self, text):
        self._show_ratio_hint(text)
        self.app.set_status(text)

    def _ratio_changed(self, index):
        """倍频防呆：8-85、核心越多倍频不高于核心越少，越界自动修正并提示。"""
        spin = self.p_ratios[index]
        value = spin.value()
        target = max(8, min(85, value))
        if target != value:
            self._set_ratio(index, target)
            self._ratio_notice(f"倍频需在 8-85 之间，{index + 1} 核档已自动调整为 {target}x")
            value = target
        if index > 0:
            prev = self.p_ratios[index - 1].value()
            if value > prev:
                self._set_ratio(index, prev)
                self._ratio_notice(
                    f"{index + 1} 核档不能高于 {index} 核档，已自动调整为 {prev}x")
                value = prev
        lowered = [j + 1 for j in range(index + 1, self.p_count)
                   if self.p_ratios[j].value() > value]
        for j in range(index + 1, self.p_count):
            if self.p_ratios[j].value() > value:
                self._set_ratio(j, value)
        if lowered:
            self._ratio_notice(
                f"{index + 1} 核档设为 {value}x，{', '.join(map(str, lowered))} 核档已同步下调")

    def _normalize_ratios(self):
        """应用前统一校验：倍频限制在 8-85，并保证随活跃核心数不递增。"""
        changed = False
        prev = 85
        for i in range(self.p_count):
            value = max(8, min(85, self.p_ratios[i].value()))
            if value > prev:
                value = prev
            if self.p_ratios[i].value() != value:
                self._set_ratio(i, value)
                changed = True
            prev = value
        if changed:
            self._ratio_notice("已按“核心越多、倍频不高于核心越少”的规则修正倍频顺序")
        return changed

    def apply_all_core_ratio(self):
        """全核联动：把全部 P 核档位统一成同一个倍频。"""
        value = self.all_core_ratio.value()
        for i in range(self.p_count):
            self._set_ratio(i, value)
        self._ratio_notice(f"已把全部 {self.p_count} 个 P 核档位设为 {value}x，点“应用倍频”写入")

    def restore_default_ratios(self):
        if not self._default_p_ratios:
            self.app.set_status("还没有读到默认 P 核倍频，请先点“读取倍频”")
            return
        for i, value in enumerate(self._default_p_ratios[:self.p_count]):
            self._set_ratio(i, max(8, min(85, value)))
        self._ratio_notice("已恢复为启动时读取的默认 P 核倍频（点“应用倍频”写入）")

    def refresh_ratios(self):
        """只读 P 核倍频、Ring 倍频与 Ring Down Bin。"""
        backend = self.app.backend
        if backend is None:
            return
        ratios = msr.read_turbo_ratios(backend, getattr(self.app, "cpu_arch", ""))
        if ratios:
            if self._default_p_ratios is None:
                self._default_p_ratios = [max(8, min(85, v)) for v in ratios]
            for spin, value in zip(self.p_ratios[:max(self.p_count, 1)], ratios):
                spin.blockSignals(True)
                spin.setValue(max(8, min(85, value)))
                spin.blockSignals(False)
            # 全核同频默认同步为硬件的“全核睿频”：倍频表最后一档（全部 P 核
            # 同时活跃时的倍频），与 HWP 锁频目标取 p_val 的口径一致。
            # 这样不再写死 48，读取/启动时自动反映本机真实全核睿频。
            boost_index = max(0, min(self.p_count, len(ratios)) - 1)
            all_core_boost = max(8, min(85, ratios[boost_index]))
            self.all_core_ratio.blockSignals(True)
            self.all_core_ratio.setValue(all_core_boost)
            self.all_core_ratio.blockSignals(False)
        ring = msr.read_ring_ratio(backend)
        if ring:
            self.ring_min.setValue(max(8, min(60, ring[0])))
            self.ring_max.setValue(max(8, min(60, ring[1])))
            self.ring_limits.setText(f"回读: {ring[0]}x/{ring[1]}x")
        rb = msr.read_ring_down_bin(backend)
        if rb is not None:
            self.ring_bin.setChecked(rb)
        self.app.set_status("已读取 P 核倍频与 Ring")

    def apply_p_ratios(self):
        support = self.app.support
        arch = getattr(self.app, "cpu_arch", "")
        if not support.get("write_ratio"):
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self.app.set_status(
                f"{channel} 不允许写 P 核倍频（MSR 0x1AD）；请在设置里把 MSR 通道改成 Co-Volt WinRing0")
            return False
        self._normalize_ratios()
        ratios = [spin.value() for spin in self.p_ratios[:self.p_count]]
        if not msr.write_turbo_ratios(self.app.backend, ratios, arch):
            self.app.set_status("P 核倍频写入失败")
            return False
        back = msr.read_turbo_ratios(self.app.backend, arch)
        if back:
            self.app.cfg.set("RATIO", "list", " ".join(str(v) for v in back))
        # 应用成功后才同步 HWP 锁频目标（改输入框未应用时保持不变）
        sync = getattr(self, "_sync_hwp_lock_view", None)
        if sync:
            sync()
        self.app.set_status(f"P 核倍频已应用（{self.p_count} 个档位）")
        return True

    def apply_ring_ratio(self):
        support = self.app.support
        if not support.get("read_ring", False):
            self.app.set_status("当前平台没有 Ring 倍频寄存器（0x620）")
            return False
        if not support.get("write_ring", False):
            self.app.set_status("Ring 倍频在当前通道只读")
            return False
        minimum = self.ring_min.value()
        maximum = self.ring_max.value()
        if minimum > maximum:
            self.ring_min.setValue(maximum)
            minimum = maximum
        if not msr.write_ring_ratio(self.app.backend, minimum, maximum):
            self.app.set_status("Ring 最小/最大倍频写入失败")
            return False
        self.app.cfg.set("RATIO", "ring_min", minimum)
        self.app.cfg.set("RATIO", "ring", maximum)
        back_ring = msr.read_ring_ratio(self.app.backend)
        if back_ring:
            self.ring_min.setValue(max(8, min(60, back_ring[0])))
            self.ring_max.setValue(max(8, min(60, back_ring[1])))
            self.ring_limits.setText(f"回读: {back_ring[0]}x/{back_ring[1]}x")
        self.app.set_status(f"Ring 倍频已应用：最小 {minimum}x / 最大 {maximum}x")
        return True

    def apply_all_ratios(self):
        """同时应用 P 核倍频与 Ring 倍频。"""
        ok_p = self.apply_p_ratios()
        ok_r = self.apply_ring_ratio()
        if ok_p and ok_r:
            self.app.set_status(
                f"P 核倍频（{self.p_count} 档）与 Ring 倍频（{self.ring_min.value()}-"
                f"{self.ring_max.value()}x）已全部应用")
        elif ok_r and not ok_p:
            self.app.set_status("Ring 倍频已应用，但 P 核倍频未应用（详见上次提示）")

    def apply_ring_bin(self):
        if not self.app.support.get("ringbin_writable", False):
            self.app.set_status("本机 Ring Down Bin（0x620 bit63）不可写或已锁定")
            return
        target = self.ring_bin.isChecked()
        if not msr.set_ring_down_bin(self.app.backend, target):
            self.app.set_status("Ring Down Bin 写入失败")
            return
        back = msr.read_ring_down_bin(self.app.backend)
        if back is not None and back != target:
            self.ring_bin.setChecked(back)
            self.app.set_status(f"Ring Down Bin 写入未生效（回读 {'开' if back else '关'}）")
            return
        self.app.cfg.set("RATIO", "ringbin", target)
        self.app.set_status("Ring Down Bin 已" + ("开启" if target else "关闭"))
