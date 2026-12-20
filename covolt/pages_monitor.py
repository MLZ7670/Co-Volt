"""CPU 监测页：HWMonitor 风格传感器表格（当前 / 最低 / 最高）。"""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QColor, QFont
from PySide6.QtWidgets import (
    QAbstractItemView, QHBoxLayout, QHeaderView, QLabel, QTableWidget, QTableWidgetItem,
    QVBoxLayout, QWidget,
)

from . import msr, theme
from .widgets import Card, button

SENSOR_COLS = ["传感器", "当前值", "最低", "最高"]
LIMIT_COLS = ["域", "原因", "次数", "最近触发", "当前"]
DYNAMIC_KEYS = ("vid", "temp_pkg", "temp_p", "temp_e", "pwr_pkg", "pwr_ia", "pwr_gt",
                "bclk_cpu", "bclk_soc")
ROW_HEIGHT = 22


class MonitorPage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")
        self._row_of = {}
        self._stats = {}
        self._clock_rows = []
        self._ticks = 0
        self._limit_key = None
        self._limit_rows = []

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        self.note = QLabel("当前平台不支持 Intel MSR 传感器（APERF/MPERF、0x198、0x19C 等）；"
                           "下方表格保留显示，无法读取的项目显示“--”。")
        self.note.setObjectName("muted")
        self.note.setWordWrap(True)
        self.note.setVisible(False)
        root.addWidget(self.note)

        self.btn_reset_core = button("清零最低/最高", secondary=True)
        self.btn_reset_core.setToolTip("把动态传感器的“最低/最高”从当前时刻重新统计")
        self.btn_reset_core.clicked.connect(self.clear_minmax)
        self.sensor_card = Card("CPU 传感器（当前 / 最低 / 最高）",
                                header_widget=self.btn_reset_core)
        self.table = QTableWidget(0, len(SENSOR_COLS))
        self._setup_table(self.table, SENSOR_COLS, 10.0, ROW_HEIGHT)
        self.table.setVerticalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        header = self.table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.Stretch)
        for col in (1, 2, 3):
            header.setSectionResizeMode(col, QHeaderView.Fixed)
            self.table.setColumnWidth(col, 96)
        self._build_sensors()
        self.sensor_card.body().addWidget(self.table)
        root.addWidget(self.sensor_card)

        actions = QWidget()
        act_row = QHBoxLayout(actions)
        act_row.setContentsMargins(0, 0, 0, 0)
        act_row.setSpacing(8)
        self.btn_limit_dialog = button("限制原因窗口", secondary=True)
        self.btn_limit_dialog.clicked.connect(self.app.show_limit_reasons)
        act_row.addWidget(self.btn_limit_dialog)
        self.btn_reset_limits = button("清零统计", secondary=True)
        self.btn_reset_limits.setToolTip("把限流原因的触发次数和最近触发时间清零")
        self.btn_reset_limits.clicked.connect(self.clear_limit_stats)
        act_row.addWidget(self.btn_reset_limits)
        self.limit_card = Card("限流原因统计（触发次数 / 最近触发）", header_widget=actions)
        # 当前通道读不到 0x64F 时置顶说明（PawnIO 的 IntelMSR 模块不放行）
        self.limit_note = QLabel(
            "当前通道读不到限制原因寄存器（MSR 0x64F）：PawnIO 模式不支持此功能，"
            "表格里的统计不会更新。需要看限制原因请在设置里把 MSR 通道切到 Co-Volt WinRing0。")
        self.limit_note.setObjectName("muted")
        self.limit_note.setWordWrap(True)
        self.limit_note.setVisible(False)
        self.limit_card.body().addWidget(self.limit_note)
        self.limit_table = QTableWidget(0, len(LIMIT_COLS))
        self._setup_table(self.limit_table, LIMIT_COLS, 9.5)
        self.limit_table.setFixedHeight(180)
        self.limit_card.body().addWidget(self.limit_table)
        root.addWidget(self.limit_card)
        root.addStretch(1)

    # ---------- 传感器表格 ----------

    def _build_sensors(self):
        voltages = self._group("Voltages（电压偏移）")
        for i, name in enumerate(("IA Offset", "GT Offset", "LLC/Ring Offset",
                                  "System Agent Offset", "L2 E-Core Offset")):
            self._add_row(voltages, f"uv{i}", name)
        self._add_row(voltages, "vid", "VID (Max)")

        temps = self._group("Temperatures（温度）")
        self._add_row(temps, "temp_pkg", "Package")
        self._add_row(temps, "temp_p", "P-Cores (Max)")
        self._add_row(temps, "temp_e", "E-Cores (Max)")

        powers = self._group("Powers（功耗）")
        self._add_row(powers, "pwr_pkg", "Package")
        self._add_row(powers, "pwr_ia", "IA Cores")
        self._add_row(powers, "pwr_gt", "GT")
        self._add_row(powers, "pl1", "MSR PL1 (W)")
        self._add_row(powers, "pl2", "MSR PL2 (W)")
        self._add_row(powers, "pl4", "MSR PL4 (W)")
        self._add_row(powers, "msr_tau", "MSR Tau (s)")
        self._add_row(powers, "m_pl1", "MMIO PL1 (W)")
        self._add_row(powers, "m_pl2", "MMIO PL2 (W)")
        self._add_row(powers, "m_tau", "MMIO Tau (s)")

        currents = self._group("Currents（电流上限）")
        self._add_row(currents, "icc_p", "IccMax P")
        self._add_row(currents, "icc_e", "IccMax E")
        self._add_row(currents, "icc_r", "IccMax Ring")

        self._clock_group_row = self._group("Clocks（频率）")
        self.table.item(self._clock_group_row, 0).setToolTip(
            "当前 P-State 倍频 × 实测外频（BCLK），与 HWMonitor / CPU-Z 一致")
        self._fit_table()

    def _group(self, title):
        row = self.table.rowCount()
        self.table.insertRow(row)
        self.table.setSpan(row, 0, 1, len(SENSOR_COLS))
        item = QTableWidgetItem(title)
        font = item.font()
        font.setBold(True)
        item.setFont(font)
        item.setFlags(Qt.ItemIsEnabled)
        self.table.setItem(row, 0, item)
        return row

    def _add_row(self, group_row, key, label):
        row = self.table.rowCount()
        self.table.insertRow(row)
        self.table.setItem(row, 0, QTableWidgetItem("    " + label))
        for col in (1, 2, 3):
            item = QTableWidgetItem("--")
            item.setTextAlignment(Qt.AlignRight | Qt.AlignVCenter)
            self.table.setItem(row, col, item)
        self._row_of[key] = row
        return row

    def _fit_table(self):
        rows = self.table.rowCount()
        self.table.setFixedHeight(26 + rows * ROW_HEIGHT + 2)

    def _ensure_clock_rows(self, sample):
        if self._clock_rows:
            return
        for core in sample.cores:
            key = f"clk{core.cpu}"
            label = f"{'P' if core.is_p else 'E'}-Core #{core.cpu}"
            self._add_row(self._clock_group_row, key, label)
            self._clock_rows.append((key, core.cpu))
        self._add_row(self._clock_group_row, "ring_mhz", "缓存/Ring 频率")
        self._add_row(self._clock_group_row, "bclk_cpu", "CPU BCLK")
        self._add_row(self._clock_group_row, "bclk_soc", "SOC BCLK")
        self._fit_table()

    # ---------- 采样刷新 ----------

    def update_sample(self, s):
        if not s.cores:
            return
        self._ensure_clock_rows(s)
        self._ticks += 1
        if self._ticks % 10 == 1:
            self._update_static()

        vid = max((c.voltage_v for c in s.cores if c.voltage_v > 0), default=0.0)
        if vid > 0:
            self._update_dynamic("vid", vid, lambda v: f"{v:.3f} V")
        if s.pkg_temp_c > 0:
            self._update_dynamic("temp_pkg", s.pkg_temp_c, lambda v: f"{v:.0f} °C")
        p_temps = [c.temp for c in s.cores if c.is_p and c.temp > 0]
        e_temps = [c.temp for c in s.cores if not c.is_p and c.temp > 0]
        if p_temps:
            self._update_dynamic("temp_p", max(p_temps), lambda v: f"{v:.0f} °C")
        if e_temps:
            self._update_dynamic("temp_e", max(e_temps), lambda v: f"{v:.0f} °C")
        if s.pkg_power_w > 0:
            self._update_dynamic("pwr_pkg", s.pkg_power_w, lambda v: f"{v:.2f} W")
        if s.pp0_power_w >= 0:
            self._update_dynamic("pwr_ia", s.pp0_power_w, lambda v: f"{v:.2f} W")
        if s.pp1_power_w >= 0:
            self._update_dynamic("pwr_gt", s.pp1_power_w, lambda v: f"{v:.2f} W")
        for key, idx in self._clock_rows:
            if idx >= len(s.cores):
                continue
            mhz = s.cores[idx].mhz
            if 0 < mhz < 6000:
                self._update_dynamic(key, mhz, lambda v: f"{v:.1f} MHz")
        if s.ring_mhz > 0:
            self._update_dynamic("ring_mhz", s.ring_mhz, lambda v: f"{v:.1f} MHz")
        for key in ("bclk_cpu", "bclk_soc"):
            self._update_dynamic(key, s.bclk_mhz, lambda v: f"{v:.1f} MHz")

        self.update_limits()

    def _update_dynamic(self, key, value, fmt):
        stat = self._stats.get(key)
        if stat is None:
            stat = [value, value]
            self._stats[key] = stat
        else:
            if value < stat[0]:
                stat[0] = value
            if value > stat[1]:
                stat[1] = value
        row = self._row_of[key]
        self.table.item(row, 1).setText(fmt(value))
        self.table.item(row, 2).setText(fmt(stat[0]))
        self.table.item(row, 3).setText(fmt(stat[1]))

    def _set_static(self, key, text):
        row = self._row_of.get(key)
        if row is None:
            return
        for col in (1, 2, 3):
            self.table.item(row, col).setText(text)

    def _update_static(self):
        backend = self.app.backend
        if backend is None:
            return
        for i in range(6):
            value = msr.read_fivr(backend, i)
            self._set_static(f"uv{i}",
                             "--" if value is None else f"{value / 1000:+.3f} V")
        pl = msr.read_power_limit(backend)
        if pl:
            self._set_static("pl1", f"{pl.pl1:.2f} W")
            self._set_static("pl2", f"{pl.pl2:.2f} W")
            self._set_static("msr_tau", f"{pl.tau1:.2f} / {pl.tau2:.2f}")
        pl4 = msr.read_pl4(backend)
        self._set_static("pl4", f"{pl4.watts:.2f} W" if pl4.supported else "--")
        # MMIO 对照（部分平台实际生效的是 MMIO 值）：需 InpOut 驱动
        io = getattr(self.app, "io", None)
        if io is None or not io.is_open():
            for key in ("m_pl1", "m_pl2", "m_tau"):
                self._set_static(key, "--")
        else:
            mpl = msr.read_mmio_power_limit(io, backend)
            if mpl:
                self._set_static("m_pl1", f"{mpl.pl1:.2f} W")
                self._set_static("m_pl2", f"{mpl.pl2:.2f} W")
                self._set_static("m_tau", f"{mpl.tau1:.2f} / {mpl.tau2:.2f}")
            else:
                for key in ("m_pl1", "m_pl2", "m_tau"):
                    self._set_static(key, "--")
        for key, domain in (("icc_p", 0), ("icc_e", 5), ("icc_r", 2)):
            value = msr.read_iccmax(backend, domain)
            self._set_static(key, "--" if value is None else f"{value:.2f} A")

    def clear_minmax(self):
        self._stats.clear()
        for key in DYNAMIC_KEYS:
            row = self._row_of.get(key)
            if row is not None:
                self.table.item(row, 2).setText("--")
                self.table.item(row, 3).setText("--")
        for key, _idx in self._clock_rows:
            row = self._row_of[key]
            self.table.item(row, 2).setText("--")
            self.table.item(row, 3).setText("--")
        self.app.set_status("已清零最低/最高值，将从下一采样重新统计")

    # ---------- 支持性 ----------

    def set_supported(self, supported: bool):
        """不支持的平台（如 AMD）也保留表格只读展示，读不到的值显示 --。"""
        self.note.setVisible(not supported)
        # 卡片始终可见：AMD 等平台虽读不到 Intel MSR，仍展示表格结构与 "--"，
        # 便于用户了解有哪些监测项；仅靠 note 说明原因。
        self.sensor_card.setVisible(True)
        self.limit_card.setVisible(True)
        self._sync_limit_note()

    def _sync_limit_note(self):
        """通道读不到 0x64F 时（PawnIO），在限制原因卡片上写明不支持。"""
        readable = self.app.support.get("limit_readable", True)
        self.limit_note.setVisible(not readable)
        if not readable:
            channel = self.app.backend.name if self.app.backend is not None else "当前通道"
            self.limit_note.setText(
                f"当前通道（{channel}）读不到限制原因寄存器（MSR 0x64F）："
                "PawnIO 模式不支持此功能，下面的统计不会更新。"
                "需要查看限制原因请在设置里把 MSR 通道切到 Co-Volt WinRing0。")

    def showEvent(self, event):
        super().showEvent(event)
        self._sync_limit_note()
        self._update_static()
        self._update_limit_values()

    # ---------- 限流统计 ----------

    def _domain_rows(self):
        app = self.app
        core_msr, gfx_msr, ring_msr = msr.limit_msrs(app.cpu_gen, app.cpu_arch)
        domains = []
        if core_msr:
            domains.append(("core", "核心"))
        if ring_msr:
            domains.append(("ring", "缓存"))
        if gfx_msr and getattr(app, "limit_gfx_available", False):
            domains.append(("gfx", "核显"))
        rows = []
        for key, label in domains:
            table = msr.limit_reason_table(key, app.cpu_gen, app.cpu_arch)
            for bit in sorted(table):
                rows.append((key, bit, label, table[bit]))
        return rows

    def _ensure_limit_rows(self):
        rows = self._domain_rows()
        key = tuple((k, b) for k, b, _l, _r in rows)
        if key == self._limit_key:
            return
        self._limit_key = key
        self._limit_rows = rows
        self.limit_table.setRowCount(len(rows))
        for r, (_k, _b, label, reason) in enumerate(rows):
            self.limit_table.setItem(r, 0, QTableWidgetItem(label))
            self.limit_table.setItem(r, 1, QTableWidgetItem(reason))
            for c in range(2, len(LIMIT_COLS)):
                self.limit_table.setItem(r, c, QTableWidgetItem(""))

    def _update_limit_values(self):
        self._ensure_limit_rows()
        app = self.app
        for r, (key, bit, _label, _reason) in enumerate(self._limit_rows):
            count = app.limit_counts.get(key, {}).get(bit, 0)
            last = app.limit_last.get(key, {}).get(bit, "--")
            active = bool((app.limit_status.get(key, 0) >> bit) & 1)
            self.limit_table.item(r, 2).setText(str(count) if count else "")
            self.limit_table.item(r, 3).setText(last)
            item = self.limit_table.item(r, 4)
            item.setText("触发中" if active else "")
            item.setForeground(QColor(theme.RED) if active else QColor(theme.TEXT))

    def update_limits(self):
        self._update_limit_values()

    def clear_limit_stats(self):
        self.app.reset_limit_counts()
        self._update_limit_values()
        self.app.set_status("已清零限流原因统计")

    @staticmethod
    def _setup_table(table, cols, font_size, row_height=20):
        table.setHorizontalHeaderLabels(cols)
        table.verticalHeader().setVisible(False)
        table.setEditTriggers(QAbstractItemView.NoEditTriggers)
        table.setSelectionMode(QAbstractItemView.NoSelection)
        table.setAlternatingRowColors(True)
        table.setShowGrid(True)
        table.setFocusPolicy(Qt.NoFocus)
        table.setFont(theme.ui_font(font_size))
        table.horizontalHeader().setSectionResizeMode(QHeaderView.Stretch)
        table.horizontalHeader().setFixedHeight(28)
        table.verticalHeader().setDefaultSectionSize(row_height)
        table.setWordWrap(False)

