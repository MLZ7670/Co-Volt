# -*- coding: utf-8 -*-
"""PowerPage 的 CommonMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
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

class CommonMixin:

    def _install_input_tips(self):
        """给所有输入框补一句悬浮说明（0.3 秒后显示）。"""
        tips = [
            (self.pl1, "PL1 长时功耗墙（W）：0 表示不限制；受“锁定 PL”与“不控制 PL”影响。"),
            (self.pl2, "PL2 短时功耗墙（W）：短时冲刺上限，超过 Tau 后回落到 PL1。"),
            (self.tau1, "PL1 时间窗（秒）：持续超限多久后开始降频。"),
            (self.tau2, "PL2 时间窗（秒）：允许短时冲刺的持续时间。"),
            (self.pl4, "PL4 峰值功耗墙（W）：走 MSR 0x601，部分平台不可写。"),
            (self.all_core_ratio, "全核统一倍频：默认自动读取为本机全核睿频（倍频表最后一档）；点“应用全核同频”把各档全部设为该值。"),
            (self.ring_min, "Ring（缓存）最小倍频：低负载时的下限。"),
            (self.ring_max, "Ring（缓存）最大倍频：上限；部分平台被 bit63 锁定。"),
            (self.mult_spin, "写 IA32_PERF_CTL（0x199）请求倍频；HWP 开启时会被硬件覆盖。"),
            (self.e_ratio, "E 核统一倍频：所有 E 核共用这一档。"),
            (self.cstate, "封装 C-State 上限：限制越深越省电，也越影响响应速度。"),
            (self.prochot, "PROCHOT 温度偏移（°C）：调整温度保护触发点。"),
            (self.duty, "Clock Modulation 占空比：越低越限频，用来压温度。"),
            (self.tjmax, "TjMax（°C）：温度上限；部分机器只读，程序会自动标记。"),
            (self.epb, "EPB 0=性能、15=省电（老接口；HWP 平台以 EPP 为主）。"),
        ]
        for widget, text in tips:
            widget.setToolTip(text)
        for index, spin in enumerate(self.p_ratios):
            spin.setToolTip(f"同时活跃 {index + 1} 核时的最高倍频上限"
                            "（IA32_TURBO_RATIO_LIMIT）。")
        for spin in (self.icc_p, self.icc_e, self.icc_r):
            spin.setToolTip("该域 IccMax 电流上限（A），0.25A 步进；511.75A 是解锁上限。")
        for slider in (self.icc_p_slider, self.icc_e_slider, self.icc_r_slider):
            slider.setToolTip("拖动调整该域 IccMax 上限（0.25A 步进）；"
                              "右侧输入框可精确输入。")

    def _hint_timer(self, label):
        timer = QTimer(self)
        timer.setSingleShot(True)
        timer.setInterval(5000)
        timer.timeout.connect(label.clear)
        return timer

    @staticmethod
    def _show_hint(label, timer, text):
        label.setText(text)
        timer.start()

    def _show_pl_hint(self, text):
        self._show_hint(self.pl_hint, self._pl_hint_timer, text)

    def _show_ratio_hint(self, text):
        self._show_hint(self.ratio_hint, self._ratio_hint_timer, text)

    def _show_ecore_hint(self, text):
        self._show_hint(self.ecore_hint, self._ecore_hint_timer, text)

    def set_core_counts(self, p_count: int, e_count: int):
        """按实际 P/E 核数量显示倍频输入框，多出来的直接隐藏。"""
        self.p_count = max(1, min(16, int(p_count or 8)))
        self.e_count = max(0, min(16, int(e_count or 0)))
        for i, (label, spin) in enumerate(zip(self.p_labels, self.p_ratios)):
            visible = i < self.p_count
            label.setVisible(visible)
            spin.setVisible(visible)
        self.ecore_card.setVisible(self.e_count > 0)
        # “应用 P 核睿频”跟着最后一档所在行，避免空行
        if hasattr(self, "_ratio_grid"):
            self._ratio_grid.addWidget(
                self.btn_apply_p, (self.p_count - 1) // 4, 8, 1, 1, Qt.AlignLeft)
        self._set_card_title(self.ratio_card,
                             f"P 核睿频策略（同时活跃 1-{self.p_count} 核分档）与 Ring")
        self._set_card_title(self.ecore_card,
                             f"E 核倍频（单档，全部 {self.e_count} 个 E 核同频）")
        # 无 E 核时 IccMax 的 E 核输入一并隐藏
        self.icc_e_label.setVisible(self.e_count > 0)
        self.icc_e_slider.setVisible(self.e_count > 0)
        self.icc_e.setVisible(self.e_count > 0)

    @staticmethod
    def _set_card_title(card, text):
        label = card.findChild(QLabel, "cardTitle")
        if label is not None:
            label.setText(text)

    @staticmethod
    def _spin(lo, hi, value, step):
        spin = QSpinBox()
        spin.setRange(lo, hi)
        spin.setSingleStep(step)
        spin.setValue(value)
        spin.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        spin.setFixedWidth(106)
        return spin

    @staticmethod
    def _trim_spin(lo, hi, value, step, decimals):
        spin = _TrimSpin()
        spin.setRange(lo, hi)
        spin.setDecimals(decimals)
        spin.setSingleStep(step)
        spin.setValue(value)
        spin.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        spin.setFixedWidth(106)
        return spin

    @staticmethod
    def _dspin(lo, hi, value, step, decimals):
        spin = QDoubleSpinBox()
        spin.setRange(lo, hi)
        spin.setDecimals(decimals)
        spin.setSingleStep(step)
        spin.setValue(value)
        spin.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        spin.setFixedWidth(106)
        return spin

    def save_config(self):
        """把界面上的当前值写回配置（保存 profile / 退出时用）。

        当前通道写不了的项直接跳过，避免用默认值把配置文件里的好值覆盖掉。
        """
        cfg = self.app.cfg
        cfg.set("PL", "pl1", self.pl1.value(), defer=True)
        cfg.set("PL", "pl2", self.pl2.value(), defer=True)
        cfg.set("PL", "tau1_sec", round(self.tau1.value(), 2), defer=True)
        cfg.set("PL", "tau2_sec", round(self.tau2.value(), 2), defer=True)
        cfg.set("PL", "tau_fmt", "2", defer=True)  # 2=新格式(秒数)，旧配置无此键
        cfg.set("PL", "en1", self.pl1_en.isChecked(), defer=True)
        cfg.set("PL", "en2", self.pl2_en.isChecked(), defer=True)
        cfg.set("PL", "nopl", self.no_pl.isChecked(), defer=True)
        cfg.set("PL4", "w", self.pl4.value(), defer=True)
        if self._channel_writable("ratio"):
            cfg.set("RATIO", "list", " ".join(str(s.value()) for s in self.p_ratios), defer=True)
        if self._channel_writable("ring"):
            cfg.set("RATIO", "ring", self.ring_max.value(), defer=True)
            cfg.set("RATIO", "ring_min", self.ring_min.value(), defer=True)
        if self._channel_writable("ringbin"):
            cfg.set("RATIO", "ringbin", self.ring_bin.isChecked(), defer=True)
        if self._channel_writable("ecore"):
            cfg.set("ECORE", "ratio", self.e_ratio.value(), defer=True)
        cfg.set("ICC", "p", self.icc_p.value(), defer=True)
        cfg.set("ICC", "e", self.icc_e.value(), defer=True)
        cfg.set("ICC", "r", self.icc_r.value(), defer=True)
        if self._channel_writable("hwp"):
            cfg.set("HWP", "epp", self.epp.value(), defer=True)
            cfg.set("HWP", "keep", self.keep_epp.isChecked(), defer=True)
            cfg.set("HWP", "keep_minmax", self.keep_hwp.isChecked(), defer=True)
            cfg.set("HWP", "lock", self.hwp_lock.isChecked(), defer=True)
            cfg.set("HWP", "enabled", self.hwp_en.isChecked(), defer=True)
        if self._channel_writable("epb"):
            cfg.set("HWP", "epb", self.epb.value(), defer=True)
        if self._channel_writable("switches"):
            cfg.set("SW", "c1e", self.c1e.isChecked(), defer=True)
            cfg.set("SW", "speedstep", self.speedstep.isChecked(), defer=True)
            cfg.set("SW", "turbo_disable", self.turbo_disable.isChecked(), defer=True)
            cfg.set("SW", "bd_prochot", self.bd_prochot.isChecked(), defer=True)
            cfg.set("SW", "cstate", self.cstate.currentIndex(), defer=True)
            cfg.set("SW", "clockmod", self.clock_mod.isChecked(), defer=True)
            cfg.set("SW", "duty", 15 - self.duty.currentIndex(), defer=True)
        if self._channel_writable("prochot"):
            cfg.set("SW", "prochot_offset", self.prochot.value(), defer=True)
        if self._channel_writable("tj"):
            cfg.set("TEMP", "tjmax", self.tjmax.value(), defer=True)
        if not msr.supports_hwp(self.app.cpu_gen, getattr(self.app, "cpu_arch", "")):
            cfg.set("MULT", "ratio", self.mult_spin.value(), defer=True)
        cfg.save()  # 批量写盘：以上 set 只改内存，这里一次性落盘

    def _channel_writable(self, key: str) -> bool:
        """当前 MSR 通道能不能写这一项；不能写时读配置也要跳过。

        PawnIO 这类受限通道读不到 / 写不了某些寄存器，配置里的旧值即使读进来
        也写不进硬件，界面上还会误导，所以读取时直接跳过，保留硬件现状。
        """
        support = self.app.support
        flags = {
            "ratio": support.get("write_ratio", False),
            "ring": support.get("write_ring", False),
            "ringbin": support.get("ringbin_writable", False),
            "ecore": support.get("write_ecore", False),
            "hwp": support.get("hwp_readable", True),
            "epb": support.get("epb", False),
            "switches": support.get("switches", False),
            "prochot": support.get("write_prochot", False),
            "tj": support.get("tj_writable", False),
        }
        return bool(flags.get(key, True))

    def load_config(self):
        cfg = self.app.cfg
        self.pl1.setValue(cfg.get_float("PL", "pl1", 130))
        self.pl2.setValue(cfg.get_float("PL", "pl2", 170))
        # 时间窗(Tau)恢复（通用，不依赖任何机型）：
        #   tau_fmt=2  -> 新格式，存的就是秒数，直接用；
        #   无标记(旧) -> tau*_sec 存的是 MSR 7 位字段值，用标准 y/f 公式解码成秒。
        # 这样任何机器都能从自己的配置正确还原 Tau，不写死具体数值。
        tmax = msr.time_window_max(self.app.backend) if self.app.backend else 448.0
        _pu, time_unit = msr._read_units(self.app.backend) if self.app.backend else (0.125, 1.0/1024)
        unit = time_unit if time_unit and time_unit >= 1e-6 else 1.0/1024
        new_fmt = cfg.get_int("PL", "tau_fmt", 0) == 2

        def _tau(key, default):
            raw = cfg.get_float("PL", key, -1)
            if raw < 0:
                return default  # 配置无此键：用通用默认值，不读可能被写坏的硬件值
            if new_fmt:
                v = raw  # 新格式存的就是秒数，含满值 3670016（无限制）
            else:
                # 旧格式无标记：tau*_sec 存的是 7 位字段值（0..127），
                # 用 y/f 公式解码成秒。若值超出字段范围说明是坏值。
                fld = int(round(raw))
                if fld < 0 or fld > 0x7F:
                    return default
                v = msr._decode_time_window(fld, unit)
            # 极小值（<0.5s）视为异常回退默认；满值与正常秒数均保留。
            if 0 < v < 0.5:
                v = default
            return max(0, min(tmax, v))

        self.tau1.setValue(_tau("tau1_sec", 28))
        self.tau2.setValue(_tau("tau2_sec", 8))
        self.pl1_en.setChecked(cfg.get_bool("PL", "en1", True))
        self.pl2_en.setChecked(cfg.get_bool("PL", "en2", True))
        self.no_pl.setChecked(cfg.get_bool("PL", "nopl", False))
        self._no_pl_toggled(self.no_pl.isChecked())
        self.pl4.setValue(cfg.get_float("PL4", "w", 0))
        if self._channel_writable("ratio"):
            parts = cfg.get("RATIO", "list", "").replace(",", " ").split()
            for i, spin in enumerate(self.p_ratios):
                if i < len(parts):
                    try:
                        spin.blockSignals(True)
                        spin.setValue(max(8, min(85, int(parts[i]))))
                        spin.blockSignals(False)
                    except ValueError:
                        pass
            self._normalize_ratios()
        if self._channel_writable("ring"):
            self.ring_min.setValue(cfg.get_int("RATIO", "ring_min", 8))
            self.ring_max.setValue(cfg.get_int("RATIO", "ring", 45))
        if self._channel_writable("ringbin"):
            self.ring_bin.setChecked(cfg.get_bool("RATIO", "ringbin", False))
        if self._channel_writable("hwp"):
            self.epp.setValue(cfg.get_int("HWP", "epp", 128))
            self.keep_epp.setChecked(cfg.get_bool("HWP", "keep", False))
            self.keep_hwp.setChecked(cfg.get_bool("HWP", "keep_minmax", False))
            self.hwp_lock.blockSignals(True)
            self.hwp_lock.setChecked(cfg.get_bool("HWP", "lock", False))
            self.hwp_lock.blockSignals(False)
            self.hwp_en.setChecked(cfg.get_bool("HWP", "enabled", True))
        if self._channel_writable("epb"):
            self.epb.setValue(cfg.get_int("HWP", "epb", 6))
        if self._channel_writable("switches"):
            self.c1e.setChecked(cfg.get_bool("SW", "c1e", True))
            self.speedstep.setChecked(cfg.get_bool("SW", "speedstep", True))
            self.turbo_disable.setChecked(cfg.get_bool("SW", "turbo_disable", False))
            self.bd_prochot.setChecked(cfg.get_bool("SW", "bd_prochot", True))
            self.cstate.setCurrentIndex(max(0, min(8, cfg.get_int("SW", "cstate", 8))))
            self.clock_mod.setChecked(cfg.get_bool("SW", "clockmod", False))
            self.duty.setCurrentIndex(15 - max(0, min(15, cfg.get_int("SW", "duty", 15))))
        if self._channel_writable("prochot"):
            self.prochot.setValue(cfg.get_int("SW", "prochot_offset", 0))
        if self._channel_writable("tj"):
            self.tjmax.setValue(cfg.get_int("TEMP", "tjmax", 100))
        if self._channel_writable("ecore"):
            self.e_ratio.setValue(max(8, min(85, cfg.get_int("ECORE", "ratio", 37))))
        self.icc_p.setValue(cfg.get_float("ICC", "p", 400))
        self.icc_e.setValue(cfg.get_float("ICC", "e", 400))
        self.icc_r.setValue(cfg.get_float("ICC", "r", 400))
        # PERF_CTL 倍频只在小平台（无 HWP）才有效
        if not msr.supports_hwp(self.app.cpu_gen, getattr(self.app, "cpu_arch", "")):
            ratio = cfg.get_int("MULT", "ratio", 0)
            if ratio >= 8:
                self.mult_spin.setValue(min(60, ratio))

    def apply_all(self, silent=True):
        self.apply_power_limit(silent)
        self.apply_p_ratios()
        self.apply_ring_ratio()
        self.apply_pl4()
        self.apply_ecore()
        self.apply_icc()
        self.apply_hwp()
        self.apply_switches(silent)

    def apply_and_save(self):
        """一键：写入全部功耗参数 + 保存配置 + 打开启动自动应用。"""
        self.apply_all(silent=True)
        self.save_config()
        self.app.enable_auto_apply()
        self.app.set_status("功耗设置已应用并保存，下次启动将自动应用")

    def refresh(self):
        """一次性读取本页全部数据。"""
        self.refresh_power()
        self.refresh_ratios()
        self.refresh_hwp()
        self.refresh_switches()
        self.refresh_ecore()
        self.refresh_icc()
        self.refresh_mmio()
        if self.mult_box.isVisible():
            self.refresh_multiplier()
        self.app.set_status("已读取全部数据（功耗墙 / 倍频 / Ring / HWP / 状态开关 / IccMax / MMIO）")
