"""硬件访问页：InpOutX64 端口 I/O 与物理内存。"""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QFont
from PySide6.QtWidgets import (
    QAbstractSpinBox, QComboBox, QGridLayout, QHBoxLayout, QLabel, QLineEdit, QSpinBox, QTextEdit,
    QVBoxLayout, QWidget,
)

from . import theme
from .widgets import Card, button, tip_label


def _parse_hex(text: str, default=0) -> int:
    try:
        return int(text.strip(), 0)
    except (TypeError, ValueError):
        return default


class HardwarePage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        # 状态
        self.status_card = Card("InpOutX64 状态")
        grid = QGridLayout()
        grid.setHorizontalSpacing(12)
        grid.setVerticalSpacing(6)
        grid.setContentsMargins(0, 2, 0, 0)
        grid.addWidget(QLabel("DLL"), 0, 0)
        self.lbl_dll = QLabel("--")
        self.lbl_dll.setObjectName("muted")
        self.lbl_dll.setWordWrap(False)
        grid.addWidget(self.lbl_dll, 0, 1, 1, 5)
        grid.addWidget(QLabel("驱动"), 1, 0)
        self.lbl_driver = QLabel("--")
        grid.addWidget(self.lbl_driver, 1, 1, 1, 3)
        self.btn_reload = button("重新检测", secondary=True)
        self.btn_reload.clicked.connect(self.reload)
        grid.addWidget(self.btn_reload, 1, 4)
        self.lbl_service = QLabel("")
        self.lbl_service.setObjectName("muted")
        grid.addWidget(self.lbl_service, 2, 0, 1, 6)
        self.status_card.body().addLayout(grid)
        root.addWidget(self.status_card)

        # 端口 I/O
        port_card = Card("端口 I/O（Inp32 / Out32 / DlPortReadPort*）")
        pg = QGridLayout()
        pg.setHorizontalSpacing(10)
        pg.setVerticalSpacing(8)
        pg.setContentsMargins(0, 2, 0, 0)
        pg.addWidget(QLabel("端口 (hex)"), 0, 0)
        self.ed_port = QLineEdit("0x80")
        self.ed_port.setFixedWidth(118)
        self.ed_port.setToolTip('十六进制端口号，例如 0x80、0x2F；不确定时先用默认值只读。')
        pg.addWidget(self.ed_port, 0, 1)
        self.cmb_width = QComboBox()
        self.cmb_width.addItem("Byte (8 位)", 1)
        self.cmb_width.addItem("Word (16 位)", 2)
        self.cmb_width.addItem("DWord (32 位)", 4)
        self.cmb_width.setFixedWidth(150)
        self.cmb_width.setToolTip('端口读写宽度：Byte / Word / DWord，按设备规格选择。')
        pg.addWidget(self.cmb_width, 0, 2)
        self.btn_read_port = button("读取", secondary=True)
        self.btn_read_port.clicked.connect(self.read_port)
        pg.addWidget(self.btn_read_port, 0, 3)
        self.lbl_port_value = QLabel("--")
        self.lbl_port_value.setStyleSheet(f"color:{theme.ACCENT}; font-weight:700;")
        pg.addWidget(self.lbl_port_value, 0, 4)

        pg.addWidget(QLabel("写入值 (hex)"), 1, 0)
        self.ed_port_value = QLineEdit("0x00")
        self.ed_port_value.setFixedWidth(118)
        self.ed_port_value.setToolTip('要写入端口的十六进制值；写错地址可能导致死机或设备异常。')
        pg.addWidget(self.ed_port_value, 1, 1)
        self.btn_write_port = button("写入端口")
        self.btn_write_port.clicked.connect(self.write_port)
        pg.addWidget(self.btn_write_port, 1, 2)
        self.lbl_port_status = QLabel("")
        self.lbl_port_status.setObjectName("muted")
        pg.addWidget(self.lbl_port_status, 1, 3, 1, 2)
        pg.setColumnStretch(5, 1)
        port_card.body().addLayout(pg)
        port_card.body().addWidget(tip_label(
            "写端口会立即作用到硬件，错误地址可能导致死机或设备异常；不确定时只读。"))
        root.addWidget(port_card)

        # 物理内存
        phys_card = Card("物理内存（GetPhysLong / SetPhysLong / MapPhysToLin）")
        mg = QGridLayout()
        mg.setHorizontalSpacing(10)
        mg.setVerticalSpacing(8)
        mg.setContentsMargins(0, 2, 0, 0)
        mg.addWidget(QLabel("地址 (hex)"), 0, 0)
        self.ed_phys = QLineEdit("0x1000")
        self.ed_phys.setFixedWidth(150)
        self.ed_phys.setToolTip('物理内存起始地址（十六进制），例如 0x1000；高位地址可能不可访问。')
        mg.addWidget(self.ed_phys, 0, 1)
        mg.addWidget(QLabel("长度"), 0, 2)
        self.spin_len = QSpinBox()
        self.spin_len.setRange(4, 256)
        self.spin_len.setSingleStep(4)
        self.spin_len.setValue(64)
        self.spin_len.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        self.spin_len.setFixedWidth(98)
        self.spin_len.setToolTip('读取长度（字节），4-256，步进 4。')
        mg.addWidget(self.spin_len, 0, 3)
        self.btn_read_phys = button("读取范围", secondary=True)
        self.btn_read_phys.clicked.connect(self.read_physical)
        mg.addWidget(self.btn_read_phys, 0, 4)
        self.btn_read_dword = button("读取 DWord", secondary=True)
        self.btn_read_dword.clicked.connect(self.read_dword)
        mg.addWidget(self.btn_read_dword, 0, 5)
        mg.setColumnStretch(6, 1)
        phys_card.body().addLayout(mg)

        self.dump = QTextEdit()
        self.dump.setReadOnly(True)
        self.dump.setFont(QFont("Consolas", 9))
        self.dump.setFixedHeight(170)
        self.dump.setPlainText("物理内存内容会显示在这里。")
        phys_card.body().addWidget(self.dump)

        wg = QHBoxLayout()
        wg.setSpacing(8)
        wg.addWidget(QLabel("写 DWord 地址"))
        self.ed_waddr = QLineEdit("0x1000")
        self.ed_waddr.setFixedWidth(150)
        self.ed_waddr.setToolTip('写 DWord 的物理地址（十六进制），需要 4 字节对齐。')
        wg.addWidget(self.ed_waddr)
        wg.addWidget(QLabel("值"))
        self.ed_wvalue = QLineEdit("0x00000000")
        self.ed_wvalue.setFixedWidth(150)
        self.ed_wvalue.setToolTip('要写入的 32 位值（0x 开头的十六进制，正好 8 位）。')
        wg.addWidget(self.ed_wvalue)
        self.btn_write_phys = button("写入 DWord")
        self.btn_write_phys.clicked.connect(self.write_dword)
        wg.addWidget(self.btn_write_phys)
        wg.addStretch(1)
        phys_card.body().addLayout(wg)
        phys_card.body().addWidget(tip_label(
            "物理内存写入只支持 4 字节（SetPhysLong）。写错地址可能直接蓝屏，"
            "请确认 MMIO/寄存器手册后再操作。"))
        root.addWidget(phys_card)
        root.addStretch(1)

        self.refresh()

    # ---------- 状态 ----------

    def refresh(self):
        io = self.app.io
        if io is None:
            self.lbl_dll.setText("未启用（在设置中开启“启用 InpOutX64”）")
            self.lbl_driver.setText("未启用")
            self.lbl_driver.setStyleSheet(f"color:{theme.SUB};")
            self.lbl_service.setText("InpOutX64 是可选组件，默认关闭，不加载 DLL，也不访问端口/物理内存。")
            for widget in (self.btn_read_port, self.btn_write_port, self.btn_read_phys,
                           self.btn_read_dword, self.btn_write_phys):
                widget.setEnabled(False)
            return
        if io.dll_path:
            self.lbl_dll.setText(io.dll_path)
        else:
            self.lbl_dll.setText(io.error or "未找到 InpOutx64.dll")
        if io.is_open():
            self.lbl_driver.setText("驱动已打开")
            self.lbl_driver.setStyleSheet(f"color:{theme.GREEN};")
            self.lbl_service.setText(io.status_text())
        else:
            self.lbl_driver.setText("驱动不可用")
            self.lbl_driver.setStyleSheet(f"color:{theme.RED};")
            self.lbl_service.setText(io.error or "请确认 inpoutx64 服务已安装并启动")
        enabled = io.is_open()
        for widget in (self.btn_read_port, self.btn_write_port, self.btn_read_phys,
                       self.btn_read_dword, self.btn_write_phys):
            widget.setEnabled(enabled)

    def reload(self):
        if self.app.io is None:
            self.refresh()
            self.app.set_status("InpOutX64 未启用，请先在设置中开启")
            return
        self.app.io.reload()
        self.refresh()
        self.app.set_status("InpOutX64 已重新检测")

    # ---------- 端口 ----------

    def _io(self):
        if self.app.io is None:
            self.app.set_status("InpOutX64 未启用，请先在设置中开启")
            return None
        return self.app.io

    def read_port(self):
        io = self._io()
        if io is None:
            return
        port = _parse_hex(self.ed_port.text(), -1)
        if port < 0 or port > 0xFFFF:
            self.app.set_status("端口地址无效")
            return
        width = self.cmb_width.currentData()
        try:
            value = io.read_port(port, width)
            digits = {1: 2, 2: 4, 4: 8}[width]
            self.lbl_port_value.setText(f"0x{value:0{digits}X}")
            self.lbl_port_status.setText(f"读取端口 0x{port:04X} 成功")
        except Exception as exc:
            self.lbl_port_value.setText("--")
            self.lbl_port_status.setText(str(exc))
            self.app.set_status(f"端口读取失败: {exc}")

    def write_port(self):
        io = self._io()
        if io is None:
            return
        port = _parse_hex(self.ed_port.text(), -1)
        value = _parse_hex(self.ed_port_value.text(), -1)
        if port < 0 or port > 0xFFFF or value < 0:
            self.app.set_status("端口地址或写入值无效")
            return
        try:
            io.write_port(port, self.cmb_width.currentData(), value)
            self.lbl_port_status.setText(f"已向端口 0x{port:04X} 写入 0x{value:X}")
            self.app.set_status(f"端口 0x{port:04X} 写入完成")
        except Exception as exc:
            self.lbl_port_status.setText(str(exc))
            self.app.set_status(f"端口写入失败: {exc}")

    # ---------- 物理内存 ----------

    def read_physical(self):
        io = self._io()
        if io is None:
            return
        address = _parse_hex(self.ed_phys.text(), -1)
        if address < 0:
            self.app.set_status("物理地址无效")
            return
        try:
            data = io.read_physical(address, self.spin_len.value())
            lines = []
            for offset in range(0, len(data), 16):
                chunk = data[offset:offset + 16]
                hexpart = " ".join(f"{b:02X}" for b in chunk)
                ascii_part = "".join(chr(b) if 32 <= b < 127 else "." for b in chunk)
                lines.append(f"{address + offset:08X}  {hexpart:<47}  {ascii_part}")
            self.dump.setPlainText("\n".join(lines))
            self.app.set_status(f"已读取物理内存 0x{address:X}，{len(data)} 字节")
        except Exception as exc:
            self.dump.setPlainText(str(exc))
            self.app.set_status(f"物理内存读取失败: {exc}")

    def read_dword(self):
        io = self._io()
        if io is None:
            return
        address = _parse_hex(self.ed_phys.text(), -1)
        if address < 0:
            self.app.set_status("物理地址无效")
            return
        try:
            value = io.read_physical_dword(address)
            self.dump.setPlainText(f"{address:08X}  DWORD = 0x{value:08X}")
            self.app.set_status(f"GetPhysLong(0x{address:X}) = 0x{value:08X}")
        except Exception as exc:
            self.dump.setPlainText(str(exc))
            self.app.set_status(f"GetPhysLong 失败: {exc}")

    def write_dword(self):
        io = self._io()
        if io is None:
            return
        address = _parse_hex(self.ed_waddr.text(), -1)
        value = _parse_hex(self.ed_wvalue.text(), -1)
        if address < 0 or value < 0:
            self.app.set_status("物理地址或写入值无效")
            return
        try:
            io.write_physical_dword(address, value)
            self.app.set_status(f"已向物理地址 0x{address:X} 写入 0x{value:08X}")
        except Exception as exc:
            self.app.set_status(f"SetPhysLong 失败: {exc}")


