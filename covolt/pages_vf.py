"""V/F Point 页。"""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QFont
from PySide6.QtWidgets import (
    QAbstractItemView, QComboBox, QHBoxLayout, QHeaderView, QLabel,
    QTableWidget, QTableWidgetItem, QVBoxLayout, QWidget,
)

from . import msr, theme
from .widgets import Card, button, tip_label


class VfPage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        self.note = QLabel("本机不支持 V/F Point（需要支持 OC Mailbox 0x10/0x11 的平台，"
                           "通常是 10 代及以上的 HX/K 处理器）")
        self.note.setObjectName("muted")
        self.note.setVisible(False)
        root.addWidget(self.note)

        head = QWidget()
        head_layout = QHBoxLayout(head)
        head_layout.setContentsMargins(0, 0, 0, 0)
        head_layout.setSpacing(8)
        self.btn_read = button("读取 V/F 点", secondary=True)
        self.btn_read.clicked.connect(self.refresh)
        self.btn_apply = button("应用全部偏移")
        self.btn_apply.clicked.connect(self.apply)
        self.btn_apply_save = button("应用并保存")
        self.btn_apply_save.clicked.connect(self.apply_and_save)
        self.btn_apply_save.setToolTip("写入硬件并保存到配置文件；下次启动将自动应用")
        head_layout.addWidget(self.btn_read)
        head_layout.addWidget(self.btn_apply)
        head_layout.addWidget(self.btn_apply_save)

        card = Card("V/F Point 电压偏移（OC Mailbox 0x10/0x11，实验性）", header_widget=head)
        self.card = card
        top = QHBoxLayout()
        top.setSpacing(8)
        top.addWidget(QLabel("电压域"))
        self.domain = QComboBox()
        self.domain.addItem("P 核 (domain 0)", 0)
        self.domain.addItem("Ring 缓存 (domain 2)", 2)
        self.domain.addItem("E 核 (domain 5)", 5)
        self.domain.currentIndexChanged.connect(self._on_domain_changed)
        top.addWidget(self.domain)
        top.addStretch(1)
        card.body().addLayout(top)

        self.table = QTableWidget(0, 4)
        self.table.setHorizontalHeaderLabels(["点", "倍频", "当前偏移 (mV)", "新偏移 (mV)"])
        self.table.verticalHeader().setVisible(False)
        self.table.setAlternatingRowColors(True)
        self.table.setShowGrid(True)
        self.table.setFocusPolicy(Qt.NoFocus)
        self.table.setFont(theme.ui_font(11))
        self.table.horizontalHeader().setSectionResizeMode(QHeaderView.Stretch)
        self.table.horizontalHeader().setFixedHeight(32)
        self.table.verticalHeader().setDefaultSectionSize(32)
        self.table.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.table.setEditTriggers(QAbstractItemView.DoubleClicked | QAbstractItemView.EditKeyPressed)
        self.table.setToolTip("双击最后两列的单元格可输入倍频 / 偏移（mV），"
                              "改完点“应用全部偏移”才写入。")
        for col in (0, 1, 2):
            self.table.horizontalHeaderItem(col).setTextAlignment(Qt.AlignLeft | Qt.AlignVCenter)
        card.body().addWidget(self.table, 1)

        self.info = QLabel("V/F: --")
        self.info.setStyleSheet(f"color:{theme.BLUE_TEXT}; font-size:10pt;")
        card.body().addWidget(self.info)
        root.addWidget(card, 1)
        root.addWidget(tip_label(
            "V/F 点是电压-频率曲线的锚点：只改偏移、不改倍频。单点失配会导致对应频率段不稳，"
            "建议一次只改一个点并做稳定性测试。\n"
            "OC Mailbox 的 V/F 点数按 CPU 型号不同，寄存器 0 保留，界面已从点 0 开始编号。"))

    def _domain(self):
        return self.domain.currentData() or 0

    def set_has_ecore(self, has_ecore: bool):
        """没有 E 核时从下拉框移除 E 核电压域。"""
        index = self.domain.findData(5)
        if has_ecore and index < 0:
            self.domain.addItem("E 核 (domain 5)", 5)
        elif not has_ecore and index >= 0:
            self.domain.removeItem(index)

    def refresh(self):
        backend = self.app.backend
        if backend is None:
            return
        domain = self._domain()
        points = msr.read_vf_points(backend, domain)
        self.table.setRowCount(len(points))
        for row, point in enumerate(points):
            values = [str(point.index), f"{point.ratio}x", str(point.offset_mv), str(point.offset_mv)]
            for col, text in enumerate(values):
                item = QTableWidgetItem(text)
                if col != 3:
                    item.setFlags(item.flags() & ~Qt.ItemIsEditable)
                if col == 2 and point.offset_mv < 0:
                    item.setForeground(Qt.GlobalColor.blue)
                self.table.setItem(row, col, item)
        self.info.setText(
            f"域 {domain} 未读到 V/F 点（可能不支持或当前通道不允许）" if not points
            else f"域 {domain} 共 {len(points)} 个 V/F 点")

    def apply(self, silent=False):
        if not self.app.support.get("vf", False):
            if not silent:
                self.app.set_status("当前通道/CPU 不支持 V/F Point")
            return
        domain = self._domain()
        ok = fail = 0
        for row in range(self.table.rowCount()):
            index_item = self.table.item(row, 0)
            target_item = self.table.item(row, 3)
            if index_item is None or target_item is None:
                continue
            try:
                index = int(index_item.text())
                target = int(target_item.text())
            except ValueError:
                fail += 1
                continue
            actual = msr.write_vf_point(self.app.backend, domain, index, target)
            if actual is not None and abs(actual - target) <= 1:
                ok += 1
            else:
                fail += 1
        self.refresh()
        if not silent:
            self.app.set_status(f"V/F 写入完成：成功 {ok}，失败 {fail}")

    def save_config(self):
        """把当前域各 V/F 点的“新偏移”写入配置（按域保存）。"""
        cfg = self.app.cfg
        pairs = []
        for row in range(self.table.rowCount()):
            idx_item = self.table.item(row, 0)
            target_item = self.table.item(row, 3)
            if idx_item is None or target_item is None:
                continue
            try:
                pairs.append(f"{int(idx_item.text())}:{int(target_item.text())}")
            except ValueError:
                continue
        cfg.set("VF", f"domain{self._domain()}", " ".join(pairs), defer=True)
        cfg.save()

    def _saved_offsets(self, domain):
        cfg = self.app.cfg
        values = {}
        for token in cfg.get("VF", f"domain{domain}", "").split():
            if ":" in token:
                k, _, v = token.partition(":")
                try:
                    values[int(k)] = int(v)
                except ValueError:
                    pass
        return values

    def _apply_saved_offsets(self):
        """把当前域已保存的偏移套到表格“新偏移”列（行需已由 refresh 填充）。"""
        values = self._saved_offsets(self._domain())
        for row in range(self.table.rowCount()):
            idx_item = self.table.item(row, 0)
            target_item = self.table.item(row, 3)
            if idx_item is None or target_item is None:
                continue
            try:
                index = int(idx_item.text())
            except ValueError:
                continue
            if index in values:
                target_item.setText(str(values[index]))

    def _on_domain_changed(self):
        self.refresh()
        self._apply_saved_offsets()

    def load_config(self):
        """从配置恢复当前域的 V/F 偏移到表格“新偏移”列。"""
        self._apply_saved_offsets()

    def apply_and_save(self):
        """一键：写入硬件 + 保存配置 + 打开启动自动应用。"""
        self.apply(silent=True)
        self.save_config()
        self.app.enable_auto_apply()
        self.app.set_status("V/F 偏移已应用并保存，下次启动将自动应用")

    def apply_support(self):
        supported = self.app.support.get("vf", False)
        self.card.setVisible(supported)
        self.note.setVisible(not supported)
        self.btn_apply.setEnabled(supported)
        self.btn_apply_save.setEnabled(supported)

