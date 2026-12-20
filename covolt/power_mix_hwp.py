# -*- coding: utf-8 -*-
"""PowerPage 的 HwpMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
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

class HwpMixin:

    def _build_hwp_card(self):
        card = Card("Speed Shift / HWP 与 EPB")
        self.hwp_card = card
        body = card.body()
        body.setSpacing(8)

        # 通道读不到 HWP 寄存器时置顶提示（PawnIO 的 IntelMSR 模块限制）
        self.hwp_channel_note = QLabel("")
        self.hwp_channel_note.setObjectName("muted")
        self.hwp_channel_note.setWordWrap(True)
        self.hwp_channel_note.setVisible(False)
        body.addWidget(self.hwp_channel_note)

        def row(*widgets, stretch=True):
            hbox = QHBoxLayout()
            hbox.setContentsMargins(0, 0, 0, 0)
            hbox.setSpacing(8)
            for widget in widgets:
                hbox.addWidget(widget)
            if stretch:
                hbox.addStretch(1)
            body.addLayout(hbox)
            return hbox

        def name_label(text, width=76):
            label = QLabel(text)
            label.setFixedWidth(width)
            return label

        # 输入区：标签宽度统一，三行输入框左边缘对齐
        self.epp_label = name_label("EPP")
        self.epp_label.setToolTip("0=性能，255=省电")
        self.epp = self._spin(0, 255, 128, 1)
        self.epp.setFixedWidth(96)
        row(self.epp_label, self.epp)

        self.hwp_min_label = name_label("HWP 最小")
        self.hwp_min = self._spin(0, 255, 1, 1)
        self.hwp_min.setFixedWidth(96)
        self.hwp_min.setToolTip("HWP 请求的最小性能级别（0-255，通常对应最低倍频）")
        self.hwp_max_label = name_label("HWP 最大")
        self.hwp_max = self._spin(0, 255, 255, 1)
        self.hwp_max.setFixedWidth(96)
        self.hwp_max.setToolTip("HWP 请求的最大性能级别（0-255，通常对应最高倍频）")
        row(self.hwp_min_label, self.hwp_min, self.hwp_max_label, self.hwp_max)

        # 应用 EPB 与 EPB 同行
        self.epb_label = name_label("EPB")
        self.epb_label.setToolTip("0=性能，15=省电")
        self.epb = self._spin(0, 15, 6, 1)
        self.epb.setFixedWidth(96)  # 与 EPP / HWP 最小 / 最大 输入框同宽，右边缘对齐
        self.btn_apply_epb = button("应用 EPB")
        self.btn_apply_epb.clicked.connect(self.apply_epb)
        row(self.epb_label, self.epb, self.btn_apply_epb)

        # 所有开关合并一行，避免各行参差不齐
        self.keep_epp = Switch("持续保持 EPP")
        self.keep_epp.setToolTip("每 1 秒重写一次 EPP，防止被系统覆盖")
        self.keep_hwp = Switch("持续保持 HWP 范围（1 秒）")
        self.keep_hwp.setToolTip("每 1 秒重写一次 HWP 最小/最大性能级别，"
                                 "防止被 Windows 电源方案改回去")
        self.hwp_en = Switch("启用 HWP")
        self.hwp_en.setToolTip("Speed Shift（硬件自主调频）总开关")
        self.hwp_lock = Switch("HWP 锁频（P/E 核）")
        self.hwp_lock.setToolTip("勾选：P 核取倍频表最后一档（全核睿频）、E 核取 E 核倍频，"
                                 "写入 HWP 的最小、最大、期望值锁死；同时强制 EPP=0、"
                                 "关闭 C1E / SpeedStep、EPB=0，尽量防止掉频。"
                                 "对应倍频为 0 的核类型不控制。")
        self.hwp_lock_target = QLabel("")
        self.hwp_lock_target.setObjectName("muted")
        self.hwp_lock_target.setVisible(False)
        self.c1e = Switch("启用 C1E")
        self.c1e.setToolTip("MSR 0x1FC bit1：只管空闲 C1E 状态，不影响 EIST/HWP 降频；"
                            "想锁频请关 HWP 与 SpeedStep 后再锁倍频")
        self.speedstep = Switch("启用 SpeedStep / EIST")
        self.speedstep.setToolTip("MSR 0x1A0 bit16：传统动态调频；"
                                  "HWP 开启时被硬件接管，关掉也不锁频")
        self.hwp_lock.toggled.connect(self._on_hwp_lock_toggled)
        # 锁频目标只在“应用倍频”后更新：改输入框（未应用）时保持不变。
        # 因此这里不再把 p_ratios 的 valueChanged 连到 _sync_hwp_lock_view。
        row(self.hwp_lock, self.hwp_lock_target)
        # 关锁操作建议：常驻显示（关锁后用户也能看到），紧跟锁频开关/目标下方
        self.hwp_lock_hint = QLabel("关闭HWP锁频时，建议先点击读取再点击应用")
        self.hwp_lock_hint.setObjectName("muted")
        # 不换行：保持单行显示（默认 wordWrap=False），窄屏由布局横向容纳
        self.hwp_lock_hint.setWordWrap(False)
        row(self.hwp_lock_hint)
        row(self.hwp_en, self.keep_epp, self.keep_hwp)
        row(self.c1e, self.speedstep)

        # 右下角：读取 / 应用
        self.btn_read_hwp = button("读取", secondary=True)
        self.btn_read_hwp.clicked.connect(self.refresh_hwp)
        self.btn_apply_hwp = button("应用")
        self.btn_apply_hwp.clicked.connect(self.apply_hwp)
        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 2, 0, 0)
        btn_row.setSpacing(8)
        btn_row.addStretch(1)
        btn_row.addWidget(self.btn_read_hwp)
        btn_row.addWidget(self.btn_apply_hwp)
        body.addLayout(btn_row)
        return card

    def apply_support(self):
        support = self.app.support
        hwp = support.get("hwp", False)
        epb = support.get("epb", False)
        icc = support.get("icc", False)
        ratio_ok = support.get("read_ratio", False)
        ring_ok = support.get("read_ring", False)
        pl4_ok = support.get("read_pl4", False)
        rb_ok = support.get("ringbin_writable", False)

        # PL1/PL2 卡：1 代没有 MSR 0x610 时整卡隐藏
        self.power_card.setVisible(support.get("read_pl", True))

        # PL4：本代没有该寄存器时整行隐藏
        for widget in (self.pl4_label, self.pl4, self.btn_apply_pl4, self.pl4_status):
            widget.setVisible(pl4_ok)
        pl4_write = pl4_ok and support.get("write_pl4", False) and not self.no_pl.isChecked()
        self.pl4.setEnabled(pl4_write)
        self.btn_apply_pl4.setEnabled(pl4_write)

        # 倍频卡：没有 0x1AD/0x620 时整卡隐藏
        self.ratio_card.setVisible(bool(ratio_ok or ring_ok))
        for spin in self.p_ratios:
            spin.setEnabled(support.get("write_ratio", False))
        self.ring_label.setVisible(ring_ok)
        self.ring_min.setVisible(ring_ok)
        self.ring_sep.setVisible(ring_ok)
        self.ring_max.setVisible(ring_ok)
        self.ring_limits.setVisible(ring_ok)
        self.ring_min.setEnabled(support.get("write_ring", False))
        self.ring_max.setEnabled(support.get("write_ring", False))
        self.btn_apply_ring.setVisible(ring_ok)
        self.btn_apply_ring.setEnabled(ring_ok and support.get("write_ring", False))
        self.btn_apply_p.setEnabled(bool(ratio_ok and support.get("write_ratio", False)))
        # 全核同频同样要写 0x1AD，通道不允许写时一起置灰
        self.all_core_ratio.setEnabled(bool(support.get("write_ratio", False)))
        self.btn_all_core.setEnabled(bool(support.get("write_ratio", False)))
        self.btn_apply_all_ratio.setEnabled(
            bool(support.get("write_ratio", False) or support.get("write_ring", False)))
        # 写不了时给出原因，避免按钮点了没反应
        if not support.get("write_ratio", False):
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            reason = f"{channel} 不允许写 MSR 0x1AD（P 核倍频），切到 Co-Volt WinRing0 后可写"
            self.btn_apply_p.setToolTip(reason)
            self.btn_apply_all_ratio.setToolTip(reason)
            self.btn_all_core.setToolTip(reason)
            self.all_core_ratio.setToolTip(
                f"{channel} 不允许写 MSR 0x1AD，全核同频在 PawnIO 模式下不可用")
        if not support.get("write_ecore", False):
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self.btn_apply_e.setToolTip(
                f"{channel} 不允许写 MSR 0x650（E 核倍频），切到 Co-Volt WinRing0 后可写")
        self.ring_bin.setVisible(rb_ok)
        self.btn_apply_ring_bin.setVisible(rb_ok)
        self.ring_bin.setEnabled(rb_ok)

        # HWP / EPB / C1E / SpeedStep：按能力显示；老平台只保留能用的部分
        switches_ok = support.get("switches", False)
        self.hwp_card.setVisible(bool(hwp or epb or switches_ok))
        for widget in (self.epp_label, self.epp, self.keep_epp, self.keep_hwp,
                       self.hwp_min_label, self.hwp_min,
                       self.hwp_max_label, self.hwp_max, self.hwp_en,
                       self.hwp_lock, self.hwp_lock_target, self.hwp_lock_hint):
            widget.setVisible(hwp)
        self.epb_label.setVisible(epb)
        self.epb.setVisible(epb)
        self.btn_apply_epb.setVisible(epb)
        self.c1e.setVisible(switches_ok)
        self.speedstep.setVisible(switches_ok)
        self.btn_read_hwp.setVisible(bool(hwp or switches_ok))
        self.btn_apply_hwp.setVisible(bool(hwp or switches_ok))
        # 平台有 HWP，但当前通道读不到寄存器（PawnIO 的 IntelMSR 模块限制）时明确提示
        hwp_unreadable = bool(hwp and not support.get("hwp_readable", True))
        if hwp_unreadable:
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self._set_card_title(
                self.hwp_card,
                f"Speed Shift / HWP（{channel} 读不到 HWP 寄存器，切到 Co-Volt WinRing0 才能读写）")
        elif hwp:
            self._set_card_title(self.hwp_card, "Speed Shift / HWP 与 EPB")
        if not hwp:
            label = self.hwp_card.findChild(QLabel, "cardTitle")
            if label is not None:
                if epb and switches_ok:
                    text = "EPB / C1E / SpeedStep（本机无 Speed Shift / HWP）"
                elif epb:
                    text = "EPB（本机无 Speed Shift / HWP）"
                elif switches_ok:
                    text = "C1E / SpeedStep（本机无 Speed Shift / HWP）"
                else:
                    text = "Speed Shift / HWP"
                label.setText(text)

        # 状态开关卡（原「状态开关」页合并进来）：C1E/SpeedStep 已在上面 HWP 卡，不再重复
        arch = getattr(self.app, "cpu_arch", "")
        write_prochot = support.get("write_prochot", False)
        show_tj = arch != "amd"
        self.sw_card.setVisible(bool(switches_ok or write_prochot or show_tj))
        for widget in (self.turbo_disable, self.bd_prochot, self.cstate_label,
                       self.cstate, self.clock_mod, self.duty_label, self.duty):
            widget.setVisible(switches_ok)
        self.prochot_label.setVisible(write_prochot)
        self.prochot.setVisible(write_prochot)
        self.btn_read_switch.setVisible(bool(switches_ok or write_prochot))
        self.btn_apply_switch.setVisible(bool(switches_ok or write_prochot))
        # PawnIO 通道读不到这些开关寄存器：在卡片里写明不可用的原因
        is_pawnio = self.app.backend is not None and self.app.backend.name == "PawnIO"
        self.switch_readonly_note.setVisible(bool(is_pawnio and not switches_ok))
        if is_pawnio and not switches_ok:
            self.switch_readonly_note.setText(
                "PawnIO 通道读不到 0x1A0（EIST / SpeedStep）、0x1FC（C1E）、"
                "0x19A（Clock Modulation），0x1A2（PROCHOT 偏移）写入也被拒绝，"
                "温度墙只能查看——本卡在 PawnIO 模式下不可用。"
                "需要修改请在设置里把 MSR 通道切到 Co-Volt WinRing0。")
        self._update_tj_view()

        # IccMax：不支持 OC Mailbox 时整卡隐藏
        self.icc_card.setVisible(icc)
        for spin in (self.icc_p, self.icc_e, self.icc_r):
            spin.setEnabled(icc)
        for slider in (self.icc_p_slider, self.icc_e_slider, self.icc_r_slider):
            slider.setEnabled(icc)
        self.btn_apply_icc.setEnabled(icc)
        if not icc:
            self.vr_info.setText("VR: 当前通道不支持 IccMax")

        self.e_ratio.setEnabled(support.get("write_ecore", False))
        self.btn_apply_e.setEnabled(support.get("write_ecore", False))
        # E 核卡同样给出只读说明（与倍频卡同一句）
        self.ecore_readonly_note.setVisible(not support.get("write_ecore", False))
        if not support.get("write_ecore", False):
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self.ecore_readonly_note.setText(
                f"{channel} 通道不允许写倍频寄存器（0x1AD / 0x620 写入被拒绝、0x650 读不到），"
                "本卡只能查看；要改倍频请在设置里把 MSR 通道切到 Co-Volt WinRing0。")

        # 通道写不了倍频（典型是 PawnIO）：只读并说明原因
        channel = self.app.backend.name if self.app.backend is not None else "当前通道"
        ratio_writable = bool(support.get("write_ratio", False)
                              or support.get("write_ring", False))
        self.ratio_readonly_note.setVisible(not ratio_writable)
        if not ratio_writable:
            self.ratio_readonly_note.setText(
                f"{channel} 通道不允许写倍频寄存器（0x1AD / 0x620 写入被拒绝、0x650 读不到），"
                "本卡只能查看；要改倍频请在设置里把 MSR 通道切到 Co-Volt WinRing0。")

        # HWP 开关 / 能力变化后同步：EPP 输入是否可用、PERF_CTL 倍频框是否显示
        self._sync_hwp_controls()

    def _sync_hwp_controls(self):
        """HWP 关闭或本机不支持时，EPP / 最小 / 最大 失效；倍频改由 PERF_CTL 控制。"""
        hwp_cap = self.app.support.get("hwp", False)
        readable = self.app.support.get("hwp_readable", True)
        enabled = hwp_cap and self.hwp_en.isChecked()
        for widget in (self.epp, self.hwp_min, self.hwp_max,
                       self.keep_epp, self.keep_hwp, self.hwp_lock):
            widget.setEnabled(enabled and readable)
        self.hwp_en.setEnabled(hwp_cap and readable)
        for btn in (self.btn_apply_hwp, self.btn_read_hwp):
            btn.setEnabled(readable)
        # 通道读不到 0x770~0x774：整卡只读，并说明原因
        self.hwp_channel_note.setVisible(bool(hwp_cap and not readable))
        if hwp_cap and not readable:
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self.hwp_channel_note.setText(
                f"{channel} 通道读不到 HWP 寄存器（0x770~0x774），EPP / 最小-最大倍频 / 锁频 "
                "在这里只能查看；需要修改请把 MSR 通道切到 Co-Volt WinRing0。")
        self._sync_hwp_lock_view()
        self._sync_mult_box()

    @staticmethod
    def _ratio_to_hwp_level(ratio, highest, max_ratio):
        """把“倍频目标”换算成 HWP 性能级别（跨代通用）。

        HWP 性能级别与频率的比例因子各代不同：
          - 传统/非混合核、E 核：1 级别 = 100MHz（scaling 100000）
          - Alder/Raptor 混合核 P 核：约 127MHz（scaling 78741）
          - Meteor Lake P 核：约 125MHz（scaling 80000）
        用硬件自报的两个端点反推，避免写死任何代的值：
          highest 级别 ↔ max_ratio（单核最大倍频，单位 100MHz）
          => 目标倍频 ratio 对应级别 = ratio × highest / max_ratio
        缺任一参数时退化为“级别=倍频”（传统平台行为，安全）。
        """
        if not ratio or not highest or not max_ratio or max_ratio <= 0:
            return ratio
        return int(round(ratio * highest / max_ratio))

    @staticmethod
    def _hwp_level_to_ratio(level, highest, max_ratio):
        """_ratio_to_hwp_level 的逆运算：HWP 性能级别 → 倍频，用于界面显示。"""
        if not level or not highest or not max_ratio or max_ratio <= 0:
            return level
        return int(round(level * max_ratio / highest))

    def _lock_targets(self):
        """锁频目标：P 核取倍频表最后一档（全核睿频），E 核取 E 核倍频。

        先按各代 HWP 比例因子把倍频换算成性能级别，再按 HWP_CAPABILITY
        的 highest 夹一次，避免请求超过硬件能力。0 表示不控制该核类型。
        """
        p_val = 0
        if self.p_count > 0 and self.p_ratios:
            index = max(0, min(self.p_count, len(self.p_ratios)) - 1)
            p_val = self.p_ratios[index].value()
        e_val = self.e_ratio.value() if self.e_count > 0 else 0
        cap = self._hwp_cap or {}
        # 倍频 -> HWP 性能级别（用硬件自报端点反推 scaling）
        p_val = self._ratio_to_hwp_level(
            p_val, cap.get("p_highest"), cap.get("p_max_ratio"))
        e_val = self._ratio_to_hwp_level(
            e_val, cap.get("e_highest"), cap.get("e_max_ratio"))
        if cap.get("p_highest"):
            p_val = min(p_val, cap["p_highest"])
        if cap.get("e_highest"):
            e_val = min(e_val, cap["e_highest"])
        return max(0, min(255, int(p_val))), max(0, min(255, int(e_val)))

    def _on_hwp_lock_toggled(self, checked):
        """锁频开关联动：开=性能组合 + 电源计划最小状态 100%，关=恢复原状。

        锁频期间 EPP / HWP 最小 / 最大 / EPB 四个框置灰、不改 UI 值——
        这些值由锁频逻辑控制，改了也没意义。关闭时恢复可编辑，并自动
        跑一次“读取”(refresh_hwp) 从硬件拉回真实值，替代手动点击。
        SpeedStep 保持开启：关掉会让硬件退回传统 P-State，P 核反而掉到 3.7。
        """
        if checked:
            self._c1e_before_lock = self.c1e.isChecked()
            self._eist_before_lock = self.speedstep.isChecked()
            if self._min_state_before is None:
                self._min_state_before = powerplan.get_min_state()
            self.hwp_en.setChecked(True)
            self.keep_epp.setChecked(True)
            self.keep_hwp.setChecked(True)
            self.c1e.setChecked(False)
            self.speedstep.setChecked(True)
            # 不再改 EPP/EPB 的 UI 值，也不改 HWP 最小/最大——锁频时四个框置灰即可
        else:
            self.hwp_en.setChecked(True)
            self.keep_epp.setChecked(False)
            self.keep_hwp.setChecked(False)
            self.c1e.setChecked(True)
            self.speedstep.setChecked(True)
            if self._c1e_before_lock is not None:
                self.c1e.setChecked(self._c1e_before_lock)
            if self._eist_before_lock is not None:
                self.speedstep.setChecked(self._eist_before_lock)
            self.restore_power_plan()
        self._sync_hwp_lock_view()
        self._apply_lock_preset()

    def _apply_lock_preset(self):
        """锁频开关变化时立即生效（已连驱动时）。

        HWP 锁频：P / E 核分别写 min=max=desired，EPP=0；
        同时把 Windows“最小处理器状态”设为 100%，双保险防止 OS 把频率拉下来。
        """
        backend = self.app.backend
        if backend is None or not self.app.support.get("hwp", False):
            return
        sampler = self.app.sampler
        if self.hwp_lock.isChecked():
            p_val, e_val = self._lock_targets()
            if self._min_state_before is None:
                self._min_state_before = powerplan.get_min_state()
            plan_ok = powerplan.set_min_state(100)
            self._last_plan_check = time.monotonic()
            failed, _wrote = msr.write_hwp_lock(
                backend, p_val, e_val,
                getattr(sampler, "p_indices", []), getattr(sampler, "e_indices", []),
                epp=0)
            msr.write_hwp_pkg_request(backend, epp=0)
            if self.app.support.get("switches", False):
                msr.set_c1e(backend, False)
                msr.set_speedstep(backend, True)
            if self.app.support.get("epb", False):
                msr.set_epb(backend, 0)
            self._last_epp_apply = 0.0
            extra = "电源计划=100%" if plan_ok else "电源计划设置失败"
            self.app.set_status(
                f"HWP 锁频已开启：P {p_val}x / E {e_val}x（min=max 持续写入，{extra}）")
        else:
            self._last_plan_check = 0.0
            self._last_epp_apply = 0.0
            # 关键：关闭锁频时必须把 HWP_REQUEST 的 min/max/desired 放开，
            # 否则寄存器里 min=max 还锁着（例如校准写歪后的低频），关开关也没用。
            # hmin=0 + hmax=255(硬件自动钳到 capability 的 highest) + desired=0 = 交还硬件调频
            if backend is not None and self.app.support.get("hwp", False):
                msr.write_hwp_request(
                    backend, hmin=0, hmax=255, desired=0,
                    indices=getattr(sampler, "p_indices", []) + getattr(sampler, "e_indices", []))
                msr.write_hwp_pkg_request(backend, hmin=0, hmax=255, desired=0)
            self.restore_power_plan()
            # 关锁频后自动跑一次“读取”，从硬件拉回真实值——替代手动点读取。
            # 延迟等放开指令生效；期间若又重新开锁则放弃，避免覆盖新锁定值。
            self.app.set_status("HWP 锁频已关闭：HWP 请求已放开、电源计划已恢复，正在读取当前值")
            self._auto_read_tries = 0
            self._auto_read_prev = None
            self._auto_read_streak = 0
            QTimer.singleShot(600, self._auto_read_after_unlock)

    def _auto_read_after_unlock(self):
        """关锁频后自动读取硬件当前值（等同手动点“读取”按钮）。

        关锁后我们写入 hmin=0/hmax=255 交还硬件，硬件立刻回读到的是这个
        “放开值”（min 常被硬件记成 1），系统随后才按电源计划把 min 调到
        真实值（例如 27）。所以：
          1) min<=1 说明系统还没重新施加策略，直接跳过，绝不当稳定值采用；
          2) 读到非放开值后，再要求连续 2 次 min/max 一致才算稳定。
        最多 8 轮兜底，避免无限等待。
        """
        if self.hwp_lock.isChecked():
            return  # 期间又开锁了，放弃本次自动读取
        backend = self.app.backend
        hwp = msr.read_hwp(backend) if backend is not None else None
        self._auto_read_tries += 1
        # 放开值：min<=1 是刚写入 hmin=0 后被硬件记成的过渡态，不是稳定值
        is_release = bool(hwp and hwp.get("min", 255) <= 1)
        if hwp and self._auto_read_prev and not is_release:
            same = (hwp.get("min") == self._auto_read_prev.get("min") and
                    hwp.get("max") == self._auto_read_prev.get("max"))
        else:
            same = False
        # 连续一致计数；放开值或不一致都清零，避免残留计数误判
        self._auto_read_streak = (self._auto_read_streak + 1) if same else 0
        self._auto_read_prev = hwp
        if (not is_release and self._auto_read_streak >= 2) or self._auto_read_tries >= 8:
            self.refresh_hwp()  # 采用当前稳定值（完整刷新，等同点“读取”）
            return
        QTimer.singleShot(800, self._auto_read_after_unlock)

    def _sync_hwp_lock_view(self):
        """锁频开启时把四个输入框置灰（不改 UI 值）；关闭时恢复可编辑。

        锁频期间 EPP / HWP 最小 / 最大 / EPB 由锁频逻辑控制，界面显示
        的是锁频前的旧值但置灰不可改；关闭后由 _auto_read_after_unlock
        自动读取硬件真实值刷新，替代手动点“读取”。
        """
        hwp_cap = self.app.support.get("hwp", False)
        readable = self.app.support.get("hwp_readable", True)
        enabled = hwp_cap and self.hwp_en.isChecked()
        lock = enabled and self.hwp_lock.isChecked()
        self.hwp_lock_target.setVisible(lock)
        # 四个框统一随锁频置灰/恢复：锁频时不可编辑，关闭时可编辑
        four = [self.epp, self.hwp_min, self.hwp_max]
        if self.app.support.get("epb", False):
            four.append(self.epb)
        for spin in four:
            spin.setEnabled(enabled and readable and not lock)
        if not lock:
            self.hwp_lock_target.clear()
            return
        p_val, e_val = self._lock_targets()
        # 不再把 min/max 的 UI 值改成锁定 level——保持原值，只置灰
        cap = self._hwp_cap or {}
        parts = []
        if p_val:
            p_ratio = self._hwp_level_to_ratio(
                p_val, cap.get("p_highest"), cap.get("p_max_ratio"))
            parts.append(f"P核{p_ratio} X")
        if e_val:
            e_ratio = self._hwp_level_to_ratio(
                e_val, cap.get("e_highest"), cap.get("e_max_ratio"))
            parts.append(f"E核{e_ratio} X")
        # 显示倍频目标（全核睿频/ E 核倍频），不再把 HWP 性能级别误标成倍频
        self.hwp_lock_target.setText(
            "锁频目标：" + "/".join(parts) if parts
            else "锁频目标：无（倍频为 0）")

    def _sync_mult_box(self):
        """Multiplier（IA32_PERF_CTL）：只有老平台才显示。

        这里按“平台是否具备 HWP”判断，不看当前通道能不能读 0x774：
        PawnIO 读不到 HWP 寄存器时不应该冒出一个 PERF_CTL 倍频框。
        """
        gen = self.app.cpu_gen
        arch = getattr(self.app, "cpu_arch", "")
        legacy = (arch in ("nehalem", "sandybridge", "ivybridge", "haswell", "broadwell")
                  or (isinstance(gen, int) and 0 < gen <= 5))
        platform_hwp = msr.supports_hwp(gen, arch)
        show = False if arch == "amd" else (legacy or not platform_hwp)
        self.mult_box.setVisible(show)
        if show and self.app.backend is not None:
            current = msr.read_perf_ctl(self.app.backend)
            if current is not None:
                self.mult_spin.setValue(max(8, min(60, current)))

    def refresh_hwp(self):
        """只读 HWP / EPP / EPB。"""
        backend = self.app.backend
        if backend is None:
            return
        hwp = msr.read_hwp(backend)
        if hwp:
            self.epp.setValue(hwp["epp"])
            self.hwp_min.setValue(hwp["min"])
            self.hwp_max.setValue(hwp["max"])
            self.hwp_en.setChecked(hwp["enabled"])
        cap = {}
        sampler = self.app.sampler
        if sampler is not None:
            p_cpu = sampler.p_indices[0] if sampler.p_indices else 0
            info = msr.read_hwp_capability(backend, p_cpu)
            if info:
                cap["p_highest"] = info["highest"]
            if sampler.e_indices:
                info = msr.read_hwp_capability(backend, sampler.e_indices[0])
                if info:
                    cap["e_highest"] = info["highest"]
        # 记录硬件单核最大倍频，用于把“倍频目标”换算成 HWP 性能级别。
        # HWP 性能级别与频率的比例因子各代不同：传统平台 1 级别=100MHz，
        # 混合核 P 核约 127MHz（scaling 78741），Meteor Lake 约 125MHz（80000）。
        # 用硬件自报的 highest ↔ 最大倍频 两个端点反推，任何代都通用。
        defaults_p = getattr(self, "_default_p_ratios", None) or []
        if defaults_p:
            cap["p_max_ratio"] = defaults_p[0]
        default_e = getattr(self, "_default_e_ratio", None)
        if default_e:
            cap["e_max_ratio"] = default_e
        self._hwp_cap = cap
        self._sync_hwp_controls()
        epb = msr.read_epb(backend)
        if epb is not None:
            self.epb.setValue(epb)
        c1e = msr.read_c1e(backend)
        if c1e is not None:
            self.c1e.setChecked(c1e)
        speedstep = msr.read_speedstep(backend)
        if speedstep is not None:
            self.speedstep.setChecked(speedstep)
        self.app.set_status("已读取 HWP / EPP / EPB / C1E / SpeedStep")

    def apply_hwp(self):
        backend = self.app.backend
        if backend is None:
            return
        support = self.app.support
        hwp = None
        failed = []
        if support.get("hwp", False):
            epp = self.epp.value()
            locked = (None, None)
            locked_note = ""
            if self.hwp_lock.isChecked():
                p_val, e_val = self._lock_targets()
                locked = (p_val, e_val)
                self.keep_epp.setChecked(True)
                self.keep_hwp.setChecked(True)
                self.c1e.setChecked(False)
                self.speedstep.setChecked(True)
                # 锁频时不改 EPP/EPB 的 UI 值（四个框置灰，关闭后自动读取刷新）
                if self._min_state_before is None:
                    self._min_state_before = powerplan.get_min_state()
                # 双保险：HWP min=max=desired + 电源计划最小处理器状态 100%
                plan_ok = powerplan.set_min_state(100)
                self._last_plan_check = time.monotonic()
                failed, _wrote = msr.write_hwp_lock(
                    backend, p_val, e_val,
                    getattr(self.app.sampler, "p_indices", []),
                    getattr(self.app.sampler, "e_indices", []), epp=0)
                msr.write_hwp_pkg_request(backend, epp=0)
                if support.get("switches", False):
                    msr.set_c1e(backend, False)
                    msr.set_speedstep(backend, True)
                if support.get("epb", False):
                    msr.set_epb(backend, 0)
                    self.app.cfg.set("HWP", "epb", 0)
                got_p = msr.read_hwp_at(backend, self.app.sampler.p_indices[0]) \
                    if self.app.sampler.p_indices else None
                seg = ["电源计划=100%" if plan_ok else "电源计划设置失败"]
                if got_p:
                    seg.append(f"P 请求 {got_p['min']}-{got_p['max']}"
                               f"/EPP {got_p['epp']}")
                locked_note = "（" + "，".join(seg) + "）"
            else:
                hmin = self.hwp_min.value()
                hmax = self.hwp_max.value()
                if hmin > hmax:
                    # 最小不能大于最大，直接把最大抬到最小值并回显
                    hmax = hmin
                    self.hwp_max.setValue(hmax)
                failed = msr.write_hwp_request(backend, epp=epp, hmin=hmin, hmax=hmax,
                                               cpu_count=self.app.sampler.cpu_count)
            self._last_epp_apply = 0.0
            hwp = msr.read_hwp(backend)
            if hwp:
                self.app.cfg.set("HWP", "epp", hwp["epp"])
            self.app.cfg.set("HWP", "keep", self.keep_epp.isChecked())
            self.app.cfg.set("HWP", "lock", self.hwp_lock.isChecked())
            if hwp and hwp["enabled"] != self.hwp_en.isChecked():
                msr.set_hwp_enabled(backend, self.hwp_en.isChecked())
                self.app.cfg.set("HWP", "enabled", self.hwp_en.isChecked())
            self._sync_hwp_controls()
            if self.hwp_lock.isChecked():
                hwp = dict(hwp or {})
                hwp["locked"] = locked
        if support.get("switches", False):
            msr.set_c1e(backend, self.c1e.isChecked())
            msr.set_speedstep(backend, self.speedstep.isChecked())
            self.app.cfg.set("SW", "c1e", self.c1e.isChecked())
            self.app.cfg.set("SW", "speedstep", self.speedstep.isChecked())
        parts = []
        if hwp:
            if hwp.get("locked"):
                p_val, e_val = hwp["locked"]
                seg = []
                if p_val:
                    seg.append(f"P {p_val}x")
                if e_val:
                    seg.append(f"E {e_val}x")
                parts.append("HWP 锁频 " + " / ".join(seg) + locked_note
                             if seg else "HWP 锁频：倍频为 0")
                parts.append("HWP min=max 持续写入，电源计划最小状态=100%")
            else:
                parts.append(f"EPP={hwp['epp']}，HWP 范围 {hwp['min']}-{hwp['max']}")
        if support.get("switches", False) and not (hwp and hwp.get("locked")):
            parts.append(f"C1E={'开' if self.c1e.isChecked() else '关'}")
            parts.append(f"SpeedStep={'开' if self.speedstep.isChecked() else '关'}")
        if failed:
            cores = "、".join(str(c) for c in failed)
            self.app.set_status(f"HWP 写入失败的核心：{cores}（其余核心已生效）")
        elif parts:
            text = "已应用：" + "，".join(parts)
            if support.get("hwp", False) and not self.hwp_en.isChecked():
                text += " · HWP 已关闭，频率交回 OS 传统 P-State（SpeedStep）控制"
            self.app.set_status(text)
        else:
            self.app.set_status("当前平台没有可应用的 HWP / 开关设置")

    def keep_hwp_alive(self):
        """1 秒保持：锁频写 min=max=desired；非锁频按输入写范围/EPP。

        返回 (failed, mismatch)：写入失败的核心 + 回读与期望不一致的核心。
        """
        backend = self.app.backend
        sampler = self.app.sampler
        if backend is None or sampler is None:
            return [], []
        epp = self.epp.value() if self.keep_epp.isChecked() else None
        failed, mismatch = [], []
        if self.hwp_lock.isChecked():
            # 双保险：HWP 请求持续写 min=max=desired，同时确保电源计划=100%
            p_val, e_val = self._lock_targets()
            failed, _wrote = msr.write_hwp_lock(
                backend, p_val, e_val,
                getattr(sampler, "p_indices", []), getattr(sampler, "e_indices", []),
                epp=0)
            if not msr.write_hwp_pkg_request(backend, epp=0):
                failed.append("包级")
            now = time.monotonic()
            if now - self._last_plan_check >= 5.0:
                self._last_plan_check = now
                if powerplan.get_min_state() != 100 and not powerplan.set_min_state(100):
                    failed.append("电源计划")
            # 回读必然和写入不一致（Windows 20-100ms 就改回自己的值），
            # 这里不做 mismatch 判定，避免刷“核心无法写入”
            return failed, mismatch
        elif self.keep_hwp.isChecked():
            hmin, hmax = self.hwp_min.value(), self.hwp_max.value()
            failed += msr.write_hwp_request(backend, epp=epp, hmin=hmin, hmax=hmax,
                                            cpu_count=sampler.cpu_count)
            got = msr.read_hwp_at(backend, 0)
            if got and (got["min"] != hmin or got["max"] != hmax):
                mismatch.append({"cpu": 0, "want": f"{hmin}/{hmax}", "got": got})
        elif epp is not None:
            failed += msr.write_hwp_request(backend, epp=epp, cpu_count=sampler.cpu_count)
        return failed, mismatch

    def apply_epb(self):
        if not self.app.support.get("epb", False):
            self.app.set_status("当前通道不允许 EPB MSR（0x1B0）")
            return
        epb = self.epb.value()
        if msr.set_epb(self.app.backend, epb):
            self.app.cfg.set("HWP", "epb", epb)
            self.app.set_status(f"EPB 已设置为 {epb}")
        else:
            self.app.set_status("EPB 写入失败")

    def restore_power_plan(self):
        """退出时把“最小处理器状态”恢复成锁频前的值。"""
        if self._min_state_before is not None:
            powerplan.set_min_state(self._min_state_before)
            self._min_state_before = None
