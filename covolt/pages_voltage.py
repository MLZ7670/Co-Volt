"""电压偏移页。"""
from __future__ import annotations

from PySide6.QtCore import Qt, QTimer
from PySide6.QtGui import QColor, QFont
from PySide6.QtWidgets import (
    QAbstractItemView, QAbstractSpinBox, QGridLayout, QHBoxLayout, QHeaderView, QLabel, QSpinBox,
    QTableWidget, QTableWidgetItem, QVBoxLayout, QWidget,
)

from . import msr, theme
from .widgets import Card, button, tip_label

DOMAIN_NAMES = [
    "CPU 核心 (domain 0)", "核显 GT (domain 1)", "缓存 Ring (domain 2)",
    "系统代理 SA (domain 3)", "GT Unslice (domain 4)", "E 核 (domain 5)",
]
NOTES = [
    "P 核电压，主要降压/加压对象（不稳先回调它）",
    "核显电压，独显机型一般可不动",
    "缓存/环形总线，通常与核心相同",
    "系统代理 SA，含内存控制器；HWINFO/TS 的 SA 偏移就是这一域",
    "GT Unslice（核显非切片），一般保持 0",
    "E 核电压，混合架构可单独调",
]
TABLE_NAMES = ["CPU Core", "Intel GPU", "CPU Cache", "System Agent (SA)", "GT Unslice", "E-Core"]
MEMORY_TYPES = {20: "DDR", 21: "DDR2", 22: "DDR2", 24: "DDR3", 26: "DDR4",
                27: "LPDDR", 28: "LPDDR2", 29: "LPDDR3", 30: "LPDDR4", 34: "DDR5", 35: "LPDDR5"}


class VoltagePage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")
        self._current = [None] * 6
        self._spins = []
        self._cur_labels = []
        self._rows = []
        self._domain_visible = [True] * 6

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        self.fivr_note = QLabel(
            "本代 CPU 没有 FIVR 电压偏移（4 代 Haswell 起才支持）。"
            "可用的设置只有功耗墙、倍频、状态开关等。")
        self.fivr_note.setObjectName("muted")
        self.fivr_note.setAlignment(Qt.AlignLeft | Qt.AlignTop)
        self.fivr_note.setVisible(False)
        root.addWidget(self.fivr_note)

        card = Card("FIVR 电压偏移（支持降压 / 加压，单位 mV）")
        grid = QGridLayout()
        grid.setContentsMargins(0, 2, 0, 0)
        grid.setHorizontalSpacing(12)
        grid.setVerticalSpacing(7)
        headers = ["电压域", "当前", "目标", "单位", "说明"]
        for col, text in enumerate(headers):
            lab = QLabel(text)
            lab.setObjectName("rowLabel")
            grid.addWidget(lab, 0, col)
        grid.setColumnStretch(4, 1)
        for i in range(6):
            lab = QLabel(DOMAIN_NAMES[i])
            cur = QLabel("-- mV")
            cur.setStyleSheet(f"color:{theme.BLUE_TEXT};")
            spin = QSpinBox()
            spin.setRange(-1000, 1000)
            spin.setSingleStep(1)
            spin.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
            spin.setFixedWidth(100)
            spin.setToolTip(f"{DOMAIN_NAMES[i]} 目标偏移（mV）：负值降压、正值加压，"
                            "范围 -1000~+1000；写入后会自动回读校验。")
            unit = QLabel("mV")
            unit.setObjectName("muted")
            note = QLabel(NOTES[i])
            note.setObjectName("muted")
            note.setWordWrap(False)
            grid.addWidget(lab, i + 1, 0)
            grid.addWidget(cur, i + 1, 1)
            grid.addWidget(spin, i + 1, 2)
            grid.addWidget(unit, i + 1, 3)
            grid.addWidget(note, i + 1, 4)
            self._spins.append(spin)
            self._cur_labels.append(cur)
            self._rows.append((lab, cur, spin, unit, note))
        card.body().addLayout(grid)

        row = QHBoxLayout()
        row.setSpacing(8)
        btn_refresh = button("刷新当前值", secondary=True)
        btn_refresh.clicked.connect(self.refresh)
        btn_apply = button("应用偏移")
        btn_apply.clicked.connect(lambda: self.apply(False))
        btn_apply_save = button("应用并保存")
        btn_apply_save.clicked.connect(self.apply_and_save)
        btn_apply_save.setToolTip("写入硬件并保存到配置文件；下次启动将自动应用")
        btn_zero = button("全部归零", secondary=True)
        btn_zero.clicked.connect(self.zero)
        row.addStretch(1)
        row.addWidget(btn_refresh)
        row.addWidget(btn_apply)
        row.addWidget(btn_apply_save)
        row.addWidget(btn_zero)
        card.body().addLayout(row)
        card.body().addWidget(tip_label(
            "正值为加压,负值为降压,范围±1000mV(±1V)。写入后会立即回读校验;若回读不一致会自动恢复原值。"
            "注意:电压偏移可能造成处理器不稳定,偏移超过±100mV就已非常激进,±1V会直接蓝屏或死机,"
            "请以5~10mV为步长调整,调整完成后请自行测试稳定性。"))
        root.addWidget(card)
        self.fivr_card = card

        table_card = Card("FIVR 电压一览（偏移 / 模式 / PL4 / 缓存倍频 / EPP）")
        self.table = QTableWidget(0, 4)
        self.table.setHorizontalHeaderLabels(["名称", "模式", "当前值", "最大倍频"])
        self.table.verticalHeader().setVisible(False)
        self.table.setEditTriggers(QAbstractItemView.NoEditTriggers)
        self.table.setSelectionMode(QAbstractItemView.NoSelection)
        self.table.setAlternatingRowColors(True)
        self.table.setShowGrid(True)
        self.table.setFocusPolicy(Qt.NoFocus)
        self.table.setFont(theme.ui_font(9.5))
        self.table.horizontalHeader().setSectionResizeMode(QHeaderView.Stretch)
        self.table.horizontalHeader().setFixedHeight(28)
        self.table.verticalHeader().setDefaultSectionSize(24)
        self.table.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        table_card.body().addWidget(self.table, 1)
        root.addWidget(table_card, 1)
        self.table_card = table_card

        self._table_timer = QTimer(self)
        self._table_timer.setInterval(1000)
        self._table_timer.timeout.connect(self.refresh_table)
        # 不在构造时启动：只在页面可见期间读取，隐藏时完全停表

    def set_table_interval(self, ms):
        """跟随全局刷新间隔设置（FIVR 一览表格）。"""
        self._table_timer.setInterval(max(500, min(5000, int(ms))))

    def showEvent(self, event):
        super().showEvent(event)
        self.refresh_table()
        self._table_timer.start()

    def hideEvent(self, event):
        self._table_timer.stop()
        super().hideEvent(event)

    def set_fivr_supported(self, supported: bool):
        """1-3 代没有 FIVR：隐藏整页电压偏移，只显示说明。"""
        self.fivr_card.setVisible(supported)
        self.table_card.setVisible(supported)
        self.fivr_note.setVisible(not supported)

    def set_domains(self, has_gt: bool, has_e: bool):
        """没有核显时隐藏 GT / GT Unslice，没有 E 核时隐藏 E 核。"""
        self._domain_visible[1] = bool(has_gt)
        self._domain_visible[4] = bool(has_gt)
        self._domain_visible[5] = bool(has_e)
        for i, widgets in enumerate(self._rows):
            for widget in widgets:
                widget.setVisible(self._domain_visible[i])
        if self.app.backend is not None and self.isVisible():
            self._fill_table()

    def refresh_table(self):
        """电压一览表格：定时器只在页面可见期间运行（showEvent/hideEvent 控制）。"""
        if self.app.backend is None:
            return
        # 不再检查 table_card.isVisible()：它在 showEvent 阶段可能尚未完成布局而为 False，
        # 导致定时器每次都被跳过（手动点刷新走了另一条无检查的路径所以能更新）。
        self._fill_table()

    # ---------- 读取/写入 ----------

    def refresh(self):
        backend = self.app.backend
        if backend is None:
            return
        for i in range(6):
            if not self._domain_visible[i]:
                continue
            info = msr.read_fivr_info(backend, i)
            self._current[i] = info.offset_mv if info else None
            if info is None:
                self._cur_labels[i].setText("读取失败")
            else:
                text = f"{info.offset_mv} mV"
                self._cur_labels[i].setText(text)
                self._cur_labels[i].setStyleSheet(
                    f"color:{theme.ACCENT if info.offset_mv < 0 else (theme.ORANGE if info.offset_mv > 0 else theme.BLUE_TEXT)};")
                if -1000 <= info.offset_mv <= 1000:
                    self._spins[i].blockSignals(True)
                    self._spins[i].setValue(info.offset_mv)
                    self._spins[i].blockSignals(False)
        self._fill_table()
        self.app.set_status("已读取当前电压偏移（SA 使用 domain 3，与 HWINFO/TS 一致）")

    def _fill_table(self):
        backend = self.app.backend
        rows = []
        for i in range(6):
            if not self._domain_visible[i]:
                continue
            info = msr.read_fivr_info(backend, i)
            if info is None:
                rows.append((TABLE_NAMES[i], "--", "--", "--", None))
                continue
            mode = "Override" if info.volt_mode else "Adaptive"
            if info.offset_mv > 0:
                off = f"+{info.offset_mv} mV（加压）"
            elif info.offset_mv < 0:
                off = f"{info.offset_mv} mV（降压）"
            else:
                off = "0 mV"
            ratio = f"{info.max_ratio}x" if info.max_ratio > 0 else "--"
            rows.append((TABLE_NAMES[i], mode, off, ratio, info.offset_mv))
        pl4 = msr.read_pl4(backend)
        rows.append(("PL4", "--", f"{pl4.watts:.1f} W" if pl4.supported else "--", "--", None))
        rows.append(("核心电压 (VID)", "--", f"{msr.read_voltage(backend):.3f} V", "--", None))
        current_ring = msr.read_uncore_ratio(backend)
        ring = msr.read_ring_ratio(backend)
        rows.append(("缓存倍频 (Ring)", "--",
                     f"{current_ring}x" if current_ring else "--",
                     f"{ring[1]}x" if ring else "--", None))
        mt = getattr(self.app, "mem_speed_mt", None)
        if mt:
            kind = MEMORY_TYPES.get(getattr(self.app, "mem_type", None), "")
            mem_text = f"{mt / 2:.0f} MHz" + (f"（{kind}-{mt}）" if kind else "")
        else:
            mem_text = "--"
        rows.append(("Memory DDR", "--", mem_text, "--", None))
        hwp = msr.read_hwp(backend)
        rows.append(("Speed Shift EPP", "--", str(hwp["epp"]) if hwp else "--", "--", None))

        self.table.setRowCount(len(rows))
        for r, (name, mode, off, ratio, offset) in enumerate(rows):
            for c, text in enumerate((name, mode, off, ratio)):
                item = QTableWidgetItem(text)
                if c == 2 and offset is not None:
                    if offset > 0:
                        item.setForeground(QColor(theme.ORANGE))
                    elif offset < 0:
                        item.setForeground(QColor(theme.ACCENT))
                self.table.setItem(r, c, item)

    def apply(self, silent=False):
        backend = self.app.backend
        if backend is None:
            return
        failures = 0
        for i in range(6):
            if not self._domain_visible[i]:
                continue
            target = self._spins[i].value()
            old = self._current[i]
            actual = msr.write_fivr(backend, i, target)
            if actual is None:
                failures += 1
                self.app.set_status(f"电压域 {i} 写入失败")
                continue
            if abs(actual - target) > 1:
                failures += 1
                if old is not None:
                    msr.write_fivr(backend, i, old)
                self._cur_labels[i].setText(f"{old} mV（已回滚）" if old is not None else "写入失败")
            else:
                self._current[i] = actual
                self.app.cfg.set("UV", f"plane{i}", actual)
        self.refresh()
        if not silent:
            self.app.set_status("电压偏移已应用并校验通过" if failures == 0
                                else f"有 {failures} 个电压域失败，详见状态")

    def zero(self):
        for i, spin in enumerate(self._spins):
            if self._domain_visible[i]:
                spin.setValue(0)
        self.apply(False)

    def apply_and_save(self):
        """一键：写入硬件 + 保存配置 + 打开启动自动应用。"""
        self.apply(silent=True)
        self.save_config()
        self.app.enable_auto_apply()
        self.app.set_status("电压偏移已应用并保存，下次启动将自动应用")

    def save_config(self):
        cfg = self.app.cfg
        for i, spin in enumerate(self._spins):
            cfg.set("UV", f"plane{i}", spin.value(), defer=True)
        cfg.save()  # 批量写盘

    def load_config(self):
        cfg = self.app.cfg
        for i, spin in enumerate(self._spins):
            value = cfg.get_int("UV", f"plane{i}", 0)
            spin.setValue(max(-1000, min(1000, value)))


