# -*- coding: utf-8 -*-
"""PowerPage 的 PowerMixin（从 pages_power.py 拆出，方法体逐字保留）。"""
from __future__ import annotations
import time
from PySide6.QtCore import QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen
from PySide6.QtWidgets import (
    QAbstractSpinBox, QComboBox, QDoubleSpinBox, QGridLayout, QHBoxLayout, QLabel,
    QMessageBox, QPushButton, QSlider, QSpinBox, QStackedWidget, QStyle, QVBoxLayout, QWidget,
)
from . import msr, powerplan, theme, widgets
from .widgets import Card, Switch, button
from ._power_common import (
    PLANE_RATIO_LABELS, PL1_MAX, PL4_MAX, ICC_MAX, _TrimSpin, _JumpSlider,
)

class PowerMixin:

    def _build_power_card(self):
        card = Card("功率限制")
        body = card.body()

        # —— MSR 分区（可调整）——
        msr_title = QLabel("MSR（0x610 / 0x601，可直接调整）")
        msr_title.setStyleSheet("font-weight:700;")
        body.addWidget(msr_title)

        grid = QGridLayout()
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(8)
        grid.setContentsMargins(0, 2, 0, 0)

        def name_label(text):
            """标签宽度统一，三行输入框自然对齐。"""
            label = QLabel(text)
            label.setFixedWidth(74)
            return label

        # PL1
        self.pl1 = self._trim_spin(0, 1e15, 150, 0.25, 2)
        self.pl1.setKeyboardTracking(False)
        self.pl1.valueChanged.connect(
            lambda v: self._clamp_power(self.pl1, v, self._pl_max, "PL1"))
        self.pl1.setToolTip("若 BIOS 已锁定 MSR 0x610 bit63，写入会被拒绝。")
        self.pl1_en = Switch("启用")
        self.pl1_en.setFixedWidth(86)
        self.tau1 = self._trim_spin(0, 3670016, 28, 0.25, 2)
        self.tau1.setToolTip("MSR 0x610 PL1 时间窗（Tau）：单位秒，按 MSR 时间单位换算。"
                             "填 3670016 秒（7 位字段满值 0x7F）代表“无限制”，与原厂控制台一致")
        grid.addWidget(name_label("PL1 (W)"), 0, 0)
        grid.addWidget(self.pl1, 0, 1)
        grid.addWidget(self.pl1_en, 0, 2)
        grid.addWidget(QLabel("时间 (s)"), 0, 3)
        grid.addWidget(self.tau1, 0, 4)

        self.btn_apply_pl1 = button("应用 PL1")
        self.btn_apply_pl1.clicked.connect(self.apply_pl1)
        grid.addWidget(self.btn_apply_pl1, 0, 5, Qt.AlignLeft)

        # PL2
        self.pl2 = self._trim_spin(0, 1e15, 170, 0.25, 2)
        self.pl2.setKeyboardTracking(False)
        self.pl2.valueChanged.connect(
            lambda v: self._clamp_power(self.pl2, v, self._pl_max, "PL2"))
        self.pl2_en = Switch("启用")
        self.pl2_en.setFixedWidth(86)
        self.tau2 = self._trim_spin(0, 3670016, 3, 0.25, 2)
        self.tau2.setToolTip("MSR 0x610 PL2 时间窗：单位秒，按 MSR 时间单位换算。"
                             "填 3670016 秒（7 位字段满值 0x7F）代表“无限制”，与原厂控制台一致")
        grid.addWidget(name_label("PL2 (W)"), 1, 0)
        grid.addWidget(self.pl2, 1, 1)
        grid.addWidget(self.pl2_en, 1, 2)
        grid.addWidget(QLabel("时间 (s)"), 1, 3)
        grid.addWidget(self.tau2, 1, 4)

        self.btn_apply_pl2 = button("应用 PL2")
        self.btn_apply_pl2.clicked.connect(self.apply_pl2)
        grid.addWidget(self.btn_apply_pl2, 1, 5, Qt.AlignLeft)

        # PL4
        self.pl4_label = name_label("PL4 (W)")
        self.pl4 = self._trim_spin(0, 1e15, 0, 0.25, 2)
        self.pl4.setKeyboardTracking(False)
        self.pl4.valueChanged.connect(
            lambda v: self._clamp_power(self.pl4, v, PL4_MAX, "PL4"))
        self.pl4_status = QLabel("PL4 状态: --")
        self.btn_apply_pl4 = button("应用 PL4")
        self.btn_apply_pl4.clicked.connect(self.apply_pl4)
        grid.addWidget(self.pl4_label, 2, 0)
        grid.addWidget(self.pl4, 2, 1)
        grid.addWidget(self.pl4_status, 2, 2, 1, 3)
        grid.addWidget(self.btn_apply_pl4, 2, 5, Qt.AlignLeft)

        # 开关与锁定状态
        self.no_pl = Switch("不控制 PL")
        self.no_pl.setToolTip("开启后跳过 PL1/PL2/PL4 写入（含开机自启），并锁定本页 PL 输入")
        self.no_pl.toggled.connect(self._no_pl_toggled)
        self.pl_lock_switch = Switch("锁定 PL（bit63）")
        self.pl_lock_switch.setToolTip("与 ThrottleStop 的 Lock 相同：写入 PL 时同时置位 MSR 0x610 bit63，"
                                       "置位后到下次重启前 BIOS / 系统都无法再修改。")
        self.pl_lock = QLabel("锁定状态: --")
        grid.addWidget(self.no_pl, 3, 0, 1, 2)
        grid.addWidget(self.pl_lock_switch, 3, 2, 1, 2)
        grid.addWidget(self.pl_lock, 3, 4, 1, 2)

        note = QLabel("0 = 关闭；超上限会自动改为硬件最大值；锁定后需重启才能再改")
        note.setObjectName("muted")
        note.setWordWrap(True)
        grid.addWidget(note, 4, 0, 1, 7)
        self.pl_hint = QLabel("")
        self.pl_hint.setStyleSheet(f"color:{theme.ORANGE}; font-weight:700; font-size:10pt;")
        self.pl_hint.setWordWrap(True)
        grid.addWidget(self.pl_hint, 5, 0, 1, 7)

        grid.setColumnStretch(6, 1)
        card.body().addLayout(grid)

        # 右下角：MSR 专用读取/应用
        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 0, 0, 0)
        btn_row.setSpacing(8)
        btn_row.addStretch(1)
        self.btn_read_power = button("读取 MSR", secondary=True)
        self.btn_read_power.setToolTip("从 MSR 0x610/0x601 重新读取 PL 值（仅刷新 MSR 区）")
        self.btn_read_power.clicked.connect(self.refresh_power)
        self.btn_apply_power = button("应用 MSR")
        self.btn_apply_power.setToolTip("把 MSR 区的 PL1/PL2/PL4 写入硬件")
        self.btn_apply_power.clicked.connect(lambda: self.apply_power_limit(False))
        btn_row.addWidget(self.btn_read_power)
        btn_row.addWidget(self.btn_apply_power)
        body.addLayout(btn_row)

        # —— MMIO 分区（只读对照）——
        mmio_head = QHBoxLayout()
        mmio_head.setContentsMargins(0, 0, 0, 0)
        mmio_head.setSpacing(8)
        mmio_title = QLabel("MMIO（MCHBAR 0x59A0；部分平台实际生效的是此值）")
        mmio_title.setStyleSheet("font-weight:700;")
        mmio_head.addWidget(mmio_title)
        mmio_head.addStretch(1)
        body.addLayout(mmio_head)
        mmio_note = QLabel("注：大多数平台是 MSR 与 MMIO 两者取其低值运行。")
        mmio_note.setObjectName("muted")
        mmio_note.setWordWrap(True)
        body.addWidget(mmio_note)
        self.mmio_status = QLabel("")
        self.mmio_status.setObjectName("muted")
        self.mmio_status.setWordWrap(True)

        # 实验性写入开关（默认关）+ 可编辑输入（默认隐藏）
        sw_row = QHBoxLayout()
        sw_row.setContentsMargins(0, 2, 0, 0)
        self.mmio_exp_switch = Switch("实验性：允许写入 MMIO（默认关闭）")
        self.mmio_exp_switch.setToolTip(
            "写入物理内存修改 MMIO 功耗限制。带 EC 的机器可能随后覆盖，不保证生效；"
            "需要 InpOutX64 驱动。仅供了解风险的高级用户使用。")
        # 从配置恢复实验开关（blockSignals 避免触发确认/询问）：
        # 用户第一次确认开启后，重启直接无感恢复，不再弹任何框。
        _mmio_exp_restored = bool(self.app.cfg.get_bool("UI", "mmio_exp", False))
        self.mmio_exp_switch.blockSignals(True)
        self.mmio_exp_switch.setChecked(_mmio_exp_restored)
        self.mmio_exp_switch.blockSignals(False)
        self.mmio_exp_switch.toggled.connect(self._on_mmio_exp_toggled)
        sw_row.addWidget(self.mmio_exp_switch)
        sw_row.addStretch(1)
        body.addLayout(sw_row)

        self.mmio_edit_row = QHBoxLayout()
        self.mmio_edit_row.setContentsMargins(0, 2, 0, 0)
        self.mmio_edit_row.setSpacing(6)
        self.mmio_pl1_spin = self._trim_spin(0, 1e15, 130, 0.25, 2)
        self.mmio_pl2_spin = self._trim_spin(0, 1e15, 170, 0.25, 2)
        self.mmio_pl1_spin.setKeyboardTracking(False)
        self.mmio_pl2_spin.setKeyboardTracking(False)
        self.mmio_pl1_spin.valueChanged.connect(
            lambda v: self._clamp_power(self.mmio_pl1_spin, v, self._mmio_pl_max, "MMIO PL1"))
        self.mmio_pl2_spin.valueChanged.connect(
            lambda v: self._clamp_power(self.mmio_pl2_spin, v, self._mmio_pl_max, "MMIO PL2"))
        self.mmio_tau1_spin = self._trim_spin(0, 3670016, 56, 0.25, 2)
        self.mmio_tau2_spin = self._trim_spin(0, 3670016, 56, 0.25, 2)
        self.mmio_tau1_spin.setToolTip("MMIO PL1 时间窗秒数；填 3670016（字段满值 0x7F）= 无限制")
        self.mmio_tau2_spin.setToolTip("MMIO PL2 时间窗秒数；填 3670016（字段满值 0x7F）= 无限制")
        self.mmio_edit_row.addWidget(QLabel("PL1"))
        self.mmio_edit_row.addWidget(self.mmio_pl1_spin)
        self.mmio_edit_row.addWidget(QLabel("PL2"))
        self.mmio_edit_row.addWidget(self.mmio_pl2_spin)
        self.mmio_edit_row.addWidget(QLabel("时间1"))
        self.mmio_edit_row.addWidget(self.mmio_tau1_spin)
        self.mmio_edit_row.addWidget(QLabel("时间2"))
        self.mmio_edit_row.addWidget(self.mmio_tau2_spin)
        self.mmio_edit_row.addStretch(1)

        # MMIO 分区右下角：读取/应用按钮（与 MSR 按钮相对 MSR 区的位置一致）
        mmio_btn_row = QHBoxLayout()
        mmio_btn_row.setContentsMargins(0, 0, 0, 0)
        mmio_btn_row.setSpacing(8)
        mmio_btn_row.addStretch(1)
        self.btn_read_mmio = button("读取 MMIO", secondary=True)
        self.btn_read_mmio.setToolTip("从 MCHBAR 0x59A0 重新读取 MMIO 功耗限制（仅刷新 MMIO 区）")
        self.btn_read_mmio.clicked.connect(self.refresh_mmio)
        self.btn_apply_mmio_top = button("应用 MMIO")
        self.btn_apply_mmio_top.setToolTip("把当前 MMIO 输入框的值写入硬件（需先开启实验性写入）")
        self.btn_apply_mmio_top.clicked.connect(self._apply_mmio)
        mmio_btn_row.addWidget(self.btn_read_mmio)
        mmio_btn_row.addWidget(self.btn_apply_mmio_top)

        # 编辑行与按钮常驻：关闭时 spin 置灰只读、按钮禁用，启用时变亮可编辑。
        # 控件始终存在，卡片高度恒定，切换开关不再引起布局突变（根治抽搐）。
        body.addLayout(self.mmio_edit_row)
        body.addLayout(mmio_btn_row)
        body.addWidget(self.mmio_status)

        # 应用初始状态：关闭→置灰只读+按钮禁用；恢复开启→可编辑
        self._set_mmio_edit_enabled(_mmio_exp_restored)
        if _mmio_exp_restored:
            self.mmio_status.setText("实验性写入已恢复（上次已授权）：启动后自动读取 MMIO 当前值")
        return card

    def refresh_mmio(self):
        """从 MCHBAR 读 MMIO RAPL 值（只读）。需要 InpOut 驱动。"""
        io = getattr(self.app, "io", None)
        if io is None or not io.is_open():
            # 未启用 InpOutX64：MMIO 根本读不到，读取按钮也置灰，避免点了没反应
            self.btn_read_mmio.setEnabled(False)
            self.mmio_status.setText("未启用 InpOutX64：无法读取 MMIO（设置页可开启）")
            return
        self.btn_read_mmio.setEnabled(True)
        pl = msr.read_mmio_power_limit(io, self.app.backend)
        if pl is None:
            self.mmio_status.setText("MMIO 读取失败（地址受保护或平台不支持）")
            return
        # MMIO 功率上限按统一单位解析计算（无效单位时回退 MSR 单位/标准值）
        try:
            unit_raw = io.read_physical_dword(msr.MCHBAR_BASE + msr.MMIO_RAPL_UNIT)
            pu, _tu, _fb = msr._mmio_units(unit_raw, self.app.backend)
            self._mmio_pl_max = msr.power_limit_max(pu)
        except Exception:
            pass
        # 把读到的当前值写进常驻输入框：关闭态置灰只读也显示读数，开启态可在此基础上改
        for spin, val, cap in (
                (self.mmio_pl1_spin, pl.pl1, self._mmio_pl_max),
                (self.mmio_pl2_spin, pl.pl2, self._mmio_pl_max),
                (self.mmio_tau1_spin, pl.tau1, None),
                (self.mmio_tau2_spin, pl.tau2, None)):
            spin.blockSignals(True)
            spin.setValue(max(spin.minimum(), min(cap if cap is not None else spin.maximum(), val)))
            spin.blockSignals(False)
        if pl.unit_fallback:
            # MMIO 单位寄存器无效：数值是用 MSR 单位推算的，明确告知不可靠
            self.mmio_status.setText(
                "⚠ MMIO 单位寄存器未获取到有效数据，以下读数由 MSR 单位推算，可能不可靠；"
                "请以 MSR 值为准。本机若由 EC/BIOS 管理功耗，实际生效的可能是 MMIO 值" +
                ("（已锁定）" if pl.locked else ""))
            self.mmio_status.setStyleSheet(f"color:{theme.ORANGE};")
        else:
            self.mmio_status.setStyleSheet("")
            self.mmio_status.setText("只读对照：本机若由 EC/BIOS 管理功耗，实际生效的可能是 MMIO 值" +
                                     ("（已锁定）" if pl.locked else ""))

    def _set_mmio_edit_enabled(self, enabled):
        """实验开关联动：开启→输入框可编辑、按钮可用；关闭→置灰只读、按钮禁用。

        输入框和按钮常驻不隐藏，只切换启用状态，卡片高度恒定，不会抽搐。
        """
        for spin in (self.mmio_pl1_spin, self.mmio_pl2_spin,
                     self.mmio_tau1_spin, self.mmio_tau2_spin):
            spin.setEnabled(enabled)
        # 读取 MMIO 需要 InpOutX64：未启用驱动时置灰（由 refresh_mmio 统一维护）
        io = getattr(self.app, "io", None)
        self.btn_read_mmio.setEnabled(io is not None and io.is_open())
        self.btn_apply_mmio_top.setEnabled(enabled)  # 仅开启时允许写入

    def _on_mmio_exp_toggled(self, checked):
        """实验开关：开启时二次确认，关闭时隐藏编辑行。"""
        if checked:
            box = QMessageBox(self)
            box.setIcon(QMessageBox.Icon.Warning)
            box.setWindowTitle("实验性功能")
            box.setText("确定启用 MMIO 写入吗？")
            box.setInformativeText(
                "• 直接写物理内存修改 MMIO 功耗限制，需要 InpOutX64 驱动。\n"
                "• 带 EC/BIOS 的机器可能随后把值改回，不保证生效。\n"
                "• 写入错误的值可能导致系统不稳定或无法启动。\n"
                "仅建议了解风险的高级用户使用；不确定请点“取消”。")
            box.setStandardButtons(QMessageBox.StandardButton.Ok | QMessageBox.StandardButton.Cancel)
            ok = box.button(QMessageBox.StandardButton.Ok)
            ok.setText("我已了解，启用")
            cancel = box.button(QMessageBox.StandardButton.Cancel)
            cancel.setText("取消")
            box.setDefaultButton(cancel)
            if box.exec() != QMessageBox.StandardButton.Ok:
                self.mmio_exp_switch.blockSignals(True)
                self.mmio_exp_switch.setChecked(False)
                self.mmio_exp_switch.blockSignals(False)
                return
        self._set_mmio_edit_enabled(checked)
        if checked:
            # 二次询问：MMIO 写入依赖 InpOutX64，若未启用则询问是否现在打开
            io = getattr(self.app, "io", None)
            if io is None or not io.is_open():
                box = QMessageBox(self)
                box.setIcon(QMessageBox.Icon.Question)
                box.setWindowTitle("打开 InpOutX64")
                box.setText("MMIO 读写需要 InpOutX64 驱动，是否现在打开？")
                box.setInformativeText(
                    "• 未打开则无法读取/写入 MMIO，编辑框无法预填当前值。\n"
                    "• InpOutX64 是未签名的内核驱动，可能被反作弊或安全软件拦截。\n"
                    "选“是”立即打开；选“否”可在设置页稍后手动开启。")
                box.setStandardButtons(QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No)
                yes = box.button(QMessageBox.StandardButton.Yes)
                yes.setText("是，打开驱动")
                no = box.button(QMessageBox.StandardButton.No)
                no.setText("否，稍后再说")
                box.setDefaultButton(yes)
                if box.exec() == QMessageBox.StandardButton.Yes:
                    self.app.set_inpout_enabled(True)
                    # 同步设置页开关显示（blockSignals 避免触发设置页的启用询问）
                    settings = getattr(self.app, "settings", None)
                    sw = getattr(settings, "inpout", None) if settings is not None else None
                    if sw is not None:
                        sw.blockSignals(True)
                        sw.setChecked(True)
                        sw.blockSignals(False)
            # 开启后立刻读一次当前值预填；状态文本由 refresh_mmio 统一设置，
            # 这里不再二次 setText（否则文本被覆盖两次、且残留上次的橙色样式）
            self.refresh_mmio()
            self.app.set_status("实验性写入已启用：编辑框已预填当前值，改完点“应用 MMIO”")
        else:
            self.app.set_status("实验性写入已关闭（MMIO 恢复只读）")
        # 持久化开关状态：下次启动无感恢复，不再弹确认/询问
        try:
            self.app.cfg.set("UI", "mmio_exp", bool(checked))
        except Exception:
            pass

    def _apply_mmio(self):
        """实验性：把编辑框的值写入 MMIO，回读校验并提示结果。"""
        io = getattr(self.app, "io", None)
        if io is None or not io.is_open():
            self.app.set_status("MMIO 写入失败：未启用 InpOutX64")
            return
        ok, msg = msr.write_mmio_power_limit(
            io, pl1=self.mmio_pl1_spin.value(), pl2=self.mmio_pl2_spin.value(),
            tau1=self.mmio_tau1_spin.value(), tau2=self.mmio_tau2_spin.value())
        self.app.set_status(f"MMIO 写入{'成功' if ok else '失败'}：{msg}")
        # 写后刷新显示（回读实际值，反映是否被 EC 覆盖）
        QTimer.singleShot(300, self.refresh_mmio)

    def _build_icc_card(self):
        card = Card("IccMax（OC Mailbox 0x16/0x17，滑块 0.25A 步进）")
        grid = QGridLayout()
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(6)
        grid.setContentsMargins(0, 2, 0, 0)

        def add_row(row, text):
            label = QLabel(text)
            grid.addWidget(label, row, 0)
            slider = _JumpSlider(Qt.Horizontal)
            slider.setRange(16, 2047)  # 4A..511.75A，0.25A/LSB
            slider.setFixedWidth(320)
            grid.addWidget(slider, row, 1)
            spin = self._trim_spin(4, 511.75, 400, 0.25, 2)
            spin.setFixedWidth(106)
            grid.addWidget(spin, row, 2)
            slider.valueChanged.connect(lambda v, s=spin: s.setValue(v / 4.0))
            spin.valueChanged.connect(lambda v, sl=slider: sl.setValue(int(round(v * 4))))
            return label, slider, spin

        self.icc_p_label, self.icc_p_slider, self.icc_p = add_row(0, "P 核")
        self.icc_e_label, self.icc_e_slider, self.icc_e = add_row(1, "E 核")
        self.icc_r_label, self.icc_r_slider, self.icc_r = add_row(2, "Ring")
        for slider in (self.icc_p_slider, self.icc_e_slider, self.icc_r_slider):
            slider.setValue(1600)
        grid.setColumnStretch(3, 1)
        self.vr_info = QLabel("VR: --")
        self.vr_info.setObjectName("muted")
        self.vr_info.setWordWrap(True)
        grid.addWidget(self.vr_info, 3, 0, 1, 3)
        note = QLabel("511.75A = 解锁上限（0x7FF）；主板 VR 限值更低时实际取较小者。")
        note.setObjectName("muted")
        note.setWordWrap(True)
        grid.addWidget(note, 4, 0, 1, 3)
        card.body().addLayout(grid)
        row = QHBoxLayout()
        row.setContentsMargins(0, 2, 0, 0)
        row.setSpacing(8)
        row.addStretch(1)
        self.btn_read_icc = button("读取", secondary=True)
        self.btn_read_icc.clicked.connect(self.refresh_icc)
        row.addWidget(self.btn_read_icc)
        self.btn_apply_icc = button("应用 IccMax")
        self.btn_apply_icc.clicked.connect(self.apply_icc)
        row.addWidget(self.btn_apply_icc)
        card.body().addLayout(row)
        return card

    def _clamp_power(self, spin, value, maximum, name):
        """输入框本身不设上限，超过硬件能力时自动改为最大值并提示。"""
        if value <= maximum:
            return
        spin.blockSignals(True)
        spin.setValue(maximum)
        spin.blockSignals(False)
        text = f"{name} 超过机器上限，已自动调整为 {maximum:g} W"
        self._show_pl_hint(text)
        self.app.set_status(text)

    def refresh_power(self):
        """只读 PL1/PL2/Tau 与 PL4。"""
        backend = self.app.backend
        if backend is None:
            return
        pl = msr.read_power_limit(backend)
        if pl:
            tmax = msr.time_window_max(backend)
            self._pl_max = msr.power_limit_max(msr._read_units(backend)[0])
            self.tau1.setMaximum(tmax)
            self.tau2.setMaximum(tmax)
            self.pl1.setValue(min(self._pl_max, max(1.0, pl.pl1)))
            self.pl2.setValue(min(self._pl_max, max(1.0, pl.pl2)))
            self.tau1.setValue(pl.tau1)
            self.tau2.setValue(pl.tau2)
            self.pl1_en.setChecked(pl.en1)
            self.pl2_en.setChecked(pl.en2)
            self.pl_lock.setText("锁定状态: 已锁定（bit63=1）" if pl.locked else "锁定状态: 未锁定")
            self.pl_lock.setStyleSheet(f"color:{theme.RED if pl.locked else theme.GREEN};")
            self.btn_apply_power.setEnabled(not pl.locked)
        pl4 = msr.read_pl4(backend)
        if pl4.supported:
            self.pl4.setValue(min(PL4_MAX, max(0.0, pl4.watts)))
            self.pl4_status.setText("PL4 状态: 已锁定（bit31）" if pl4.locked else "PL4 状态: 未锁定")
            self.pl4_status.setStyleSheet(f"color:{theme.RED if pl4.locked else theme.GREEN};")
        else:
            self.pl4_status.setText("PL4 状态: 不支持")
        self.app.set_status("已读取功耗墙与 PL4")

    def apply_power_limit(self, silent=False):
        if self.no_pl.isChecked():
            if not silent:
                self.app.set_status("已勾选“不控制 PL”，跳过 PL1/PL2 写入")
            return
        tau1_req = self.tau1.value()
        tau2_req = self.tau2.value()
        ok, error = msr.write_power_limit(
            self.app.backend, self.pl1.value(), self.pl2.value(),
            tau1_req, tau2_req,
            self.pl1_en.isChecked(), self.pl2_en.isChecked(),
            lock=self.pl_lock_switch.isChecked())
        if not ok:
            self.app.set_status(f"功耗墙写入失败: {error}")
            return
        pl = msr.read_power_limit(self.app.backend)
        if pl:
            # 回读并显示硬件真实值（部分机型会立刻改写 PL1 时间窗）
            self.pl1.setValue(min(self._pl_max, max(1.0, pl.pl1)))
            self.pl2.setValue(min(self._pl_max, max(1.0, pl.pl2)))
            self.tau1.setValue(pl.tau1)
            self.tau2.setValue(pl.tau2)
            if abs(pl.tau1 - tau1_req) > 0.5 or abs(pl.tau2 - tau2_req) > 0.5:
                self._show_pl_hint(
                    f"时间窗未能写入：请求 {tau1_req:g}/{tau2_req:g} s，"
                    f"回读 {pl.tau1:g}/{pl.tau2:g} s（被固件/BIOS 改写）")
            cfg = self.app.cfg
            cfg.set("PL", "pl1", round(pl.pl1, 1))
            cfg.set("PL", "pl2", round(pl.pl2, 1))
            cfg.set("PL", "tau1_sec", round(pl.tau1, 2))
            cfg.set("PL", "tau2_sec", round(pl.tau2, 2))
            cfg.set("PL", "en1", pl.en1)
            cfg.set("PL", "en2", pl.en2)
            self.app.overview.update_power()
        if not silent:
            self.app.set_status("功耗墙已应用（已锁定，重启前不可改）"
                                if self.pl_lock_switch.isChecked() else "功耗墙已应用")
        # 部分机型会在写入后 1 秒内由固件把时间窗改回，稍后再核对一次
        QTimer.singleShot(900, lambda: self._verify_time_window(tau1_req, tau2_req))

    def apply_pl1(self):
        self._apply_single_pl(1)

    def apply_pl2(self):
        self._apply_single_pl(2)

    def _apply_single_pl(self, which):
        """只应用 PL1 或 PL2（功率 / 时间窗 / 启用位），不动另一路。"""
        if self.no_pl.isChecked():
            self.app.set_status(f"已勾选“不控制 PL”，跳过 PL{which} 写入")
            return
        lock = self.pl_lock_switch.isChecked()
        if which == 1:
            watts, tau, enabled = self.pl1.value(), self.tau1.value(), self.pl1_en.isChecked()
            ok, error = msr.write_power_limit(
                self.app.backend, pl1=watts, tau1=tau, en1=enabled, lock=lock)
        else:
            watts, tau, enabled = self.pl2.value(), self.tau2.value(), self.pl2_en.isChecked()
            ok, error = msr.write_power_limit(
                self.app.backend, pl2=watts, tau2=tau, en2=enabled, lock=lock)
        if not ok:
            self.app.set_status(f"PL{which} 写入失败: {error}")
            return
        pl = msr.read_power_limit(self.app.backend)
        if pl:
            cfg = self.app.cfg
            if which == 1:
                self.pl1.setValue(min(self._pl_max, max(1.0, pl.pl1)))
                self.tau1.setValue(pl.tau1)
                self.pl1_en.setChecked(pl.en1)
                if abs(pl.tau1 - tau) > 0.5:
                    self._show_pl_hint(f"PL1 时间窗被固件改写：请求 {tau:g} s，实际 {pl.tau1:g} s")
                cfg.set("PL", "pl1", round(pl.pl1, 1))
                cfg.set("PL", "tau1_sec", round(pl.tau1, 2))
                cfg.set("PL", "en1", pl.en1)
            else:
                self.pl2.setValue(min(self._pl_max, max(1.0, pl.pl2)))
                self.tau2.setValue(pl.tau2)
                self.pl2_en.setChecked(pl.en2)
                if abs(pl.tau2 - tau) > 0.5:
                    self._show_pl_hint(f"PL2 时间窗被固件改写：请求 {tau:g} s，实际 {pl.tau2:g} s")
                cfg.set("PL", "pl2", round(pl.pl2, 1))
                cfg.set("PL", "tau2_sec", round(pl.tau2, 2))
                cfg.set("PL", "en2", pl.en2)
            self.app.overview.update_power()
        self.app.set_status(f"PL{which} 已应用：{watts:g} W / {tau:g} s")
        QTimer.singleShot(900, lambda: self._verify_time_window(
            tau if which == 1 else None, tau if which == 2 else None))

    def _verify_time_window(self, tau1_req=None, tau2_req=None):
        if self.app.backend is None:
            return
        pl = msr.read_power_limit(self.app.backend)
        if pl is None:
            return
        self.tau1.setValue(pl.tau1)
        self.tau2.setValue(pl.tau2)
        changed = []
        if tau1_req is not None and abs(pl.tau1 - tau1_req) > 0.5:
            changed.append(f"PL1 请求 {tau1_req:g} s → 实际 {pl.tau1:g} s")
        if tau2_req is not None and abs(pl.tau2 - tau2_req) > 0.5:
            changed.append(f"PL2 请求 {tau2_req:g} s → 实际 {pl.tau2:g} s")
        if changed:
            text = "时间窗被固件锁定：" + "；".join(changed)
            self._show_pl_hint(text)
            self.app.set_status(text)

    def apply_pl4(self):
        if self.no_pl.isChecked():
            self.app.set_status("已勾选“不控制 PL”，跳过 PL4 写入")
            return
        if not self.app.support.get("write_pl4", False):
            self.app.set_status("PL4 不可写（锁定或当前通道不允许 MSR 0x601）")
            return
        ok, error = msr.write_pl4(self.app.backend, self.pl4.value())
        if not ok:
            self.app.set_status(f"PL4 写入失败: {error}")
            return
        info = msr.read_pl4(self.app.backend)
        self.app.cfg.set("PL4", "w", round(info.watts, 1))
        self.pl4_status.setText("PL4 状态: 已锁定（bit31）" if info.locked else "PL4 状态: 未锁定")
        self.app.set_status(f"PL4 已应用: {info.watts:.1f} W")

    def refresh_icc(self):
        backend = self.app.backend
        if backend is None or not self.app.support.get("icc", False):
            return
        p = msr.read_iccmax(backend, 0)
        e = msr.read_iccmax(backend, 5)
        r = msr.read_iccmax(backend, 2)
        if p is not None:
            self.icc_p.setValue(p)
        if e is not None:
            self.icc_e.setValue(e)
        if r is not None:
            self.icc_r.setValue(r)
        topo = self.app.support.get("vr_topo", 0)
        self.vr_info.setText(
            f"VR 拓扑 0x{topo:X}  P={msr.vr_addr_for_domain(topo, 0)} "
            f"E={msr.vr_addr_for_domain(topo, 5)} Ring={msr.vr_addr_for_domain(topo, 2)}"
            + ("" if None not in (p, e, r) else "（部分域读取失败）"))
        self.app.set_status("已读取 IccMax")

    def apply_icc(self):
        if not self.app.support.get("icc", False):
            self.app.set_status("当前通道不支持 IccMax")
            return
        ok_count = fail = 0
        targets = [(0, self.icc_p)]
        if self.e_count > 0:
            targets.append((5, self.icc_e))
        targets.append((2, self.icc_r))
        for domain, spin in targets:
            ok, _ = msr.write_iccmax(self.app.backend, domain, spin.value())
            if ok:
                ok_count += 1
            else:
                fail += 1
        self.refresh_icc()
        self.app.cfg.set("ICC", "p", self.icc_p.value())
        self.app.cfg.set("ICC", "e", self.icc_e.value())
        self.app.cfg.set("ICC", "r", self.icc_r.value())
        self.app.set_status(f"IccMax 写入完成：成功 {ok_count}，失败 {fail}")

    def _no_pl_toggled(self, enabled):
        """开启“不控制 PL”后，PL1/PL2/Tau/PL4 全部锁定，只能通过该开关恢复。"""
        for widget in (self.pl1, self.pl2, self.tau1, self.tau2,
                       self.pl1_en, self.pl2_en,
                       self.btn_apply_pl1, self.btn_apply_pl2, self.btn_apply_power):
            widget.setEnabled(not enabled)
        pl4_ok = not enabled and self.app.support.get("write_pl4", True)
        self.pl4.setEnabled(pl4_ok)
        self.btn_apply_pl4.setEnabled(pl4_ok)
        self.app.cfg.set("PL", "nopl", enabled)
        self.app.set_status(
            "已开启“不控制 PL”：PL 设置已锁定，取消该开关后才能修改" if enabled
            else "已关闭“不控制 PL”：PL 设置可修改")
