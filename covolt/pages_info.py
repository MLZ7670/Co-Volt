"""术语表、设备信息、设置页。"""
from __future__ import annotations

import copy
import os
import re
import sys

from PySide6.QtCore import Qt, QEvent
from PySide6.QtGui import QFont, QFontMetrics
from PySide6.QtWidgets import (
    QAbstractItemView, QAbstractSpinBox, QCheckBox, QComboBox, QFileDialog, QGridLayout, QHBoxLayout,
    QFrame, QHeaderView, QInputDialog, QLabel, QMessageBox, QScrollArea, QSizePolicy, QSpinBox,
    QTableWidget, QTableWidgetItem, QTextEdit, QVBoxLayout, QWidget,
)

from . import brand, msr, theme
from ._power_common import _JumpSlider
from .backend import remove_driver_service
from .config import Config, is_autostart_enabled, list_profiles, profile_path, set_autostart
from .widgets import Card, Switch, button

GLOSSARY = [
    ("MSR", "Model Specific Register", "CPU 模型专用寄存器，本工具的主要读写通道；经 WinRing0 或 PawnIO 访问。"),
    ("MMIO", "Memory-Mapped I/O", "映射到物理内存的寄存器（如 MCHBAR 0x59A0 功耗墙）；部分笔记本实际生效的是 MMIO 而非 MSR，需 InpOutX64 才能读写。"),
    ("WinRing0", "Co-Volt WinRing0", "本软件自带的内核驱动，MSR 访问功能最全；会被 ACE 等反作弊拦截，进游戏前请卸载。"),
    ("PawnIO", "PawnIO", "第三方签名驱动，兼容 Secure Boot / 内存完整性；但无法读 HWP、倍频等寄存器，相关按钮会置灰。"),
    ("InpOutX64", "InpOut Driver", "可选组件，提供端口 I/O 与物理内存读写；MMIO 与硬件访问页依赖它，与 MSR 通道无关。"),
    ("ACE", "Anti-Cheat Expert", "腾讯反作弊，会拦截 WinRing0/PawnIO；进游戏前用“停止并移除驱动”或“应用全部并卸载驱动”。"),
    ("PL1", "Power Limit 1 (Long)", "长时功耗墙，MSR 0x610 低 15 位；硬件功率单位由 0x606 的 power_unit 决定（默认 1/8W）。本软件设置单位：W（瓦），内部自动换算写入。"),
    ("PL2", "Power Limit 2 (Short)", "短时功耗墙，MSR 0x610 高 15 位，Tau 时间内可短时冲高。本软件设置单位：W（瓦）。"),
    ("PL4", "Power Limit 4 (Peak)", "峰值功耗墙，MSR 0x601 低 13 位，硬件单位 1/8W，上限约 1023.875W，0=关闭。本软件设置单位：W（瓦）。"),
    ("Tau", "Time Window", "PL1/PL2 的时间窗，由 MSR 0x610 的 7 位字段按 0x606 的 time_unit 解码；满值 0x7F 代表“无限制”。本软件设置单位：秒（s），3670016 秒代表无限制。"),
    ("TjMax", "Temperature Junction Max", "CPU 允许的最高核心温度，MSR 0x1A2 bits23:16；部分平台不可写时自动只读。本软件设置单位：°C（摄氏度）。"),
    ("PROCHOT", "Processor Hot", "过热降频信号；BD PROCHOT 为双向外部信号，可导致降频。"),
    ("EDP", "Electrical Design Point", "供电设计点限制（电流/供电能力），对应 EDP OTHER / EDP CURRENT。"),
    ("IccMax", "Maximum Current", "VR 最大电流上限，OC Mailbox 0x16/0x17，硬件单位 1/4A。本软件设置单位：A（安），滑块 0.25A 步进，范围 4~511.75A。"),
    ("TDC", "Thermal Design Current", "热设计电流限制，多由 BIOS/EC 管理；本软件不单独设置。"),
    ("FIVR", "Fully Integrated Voltage Regulator", "全集成电压调节器（4 代 Haswell 起）；电压偏移经 OC Mailbox(MSR 0x150) 控制，Core Ultra 起改为 DLVR。本软件设置单位：mV（毫伏），-1000~+1000mV，负降压正加压。"),
    ("DLVR", "Digital Linear Voltage Regulator", "数字线性稳压器，Core Ultra（Meteor Lake 起）取代 FIVR；电压偏移通道与传统平台不同。"),
    ("OC Mailbox", "Overclocking Mailbox", "MSR 0x150 的邮箱接口：命令 / 参数1 / 参数2 + 32 位数据；电压偏移、V/F Point、IccMax 都走它。"),
    ("V/F Point", "Voltage/Frequency Point", "电压-频率曲线锚点；本工具用 0x10/0x11 命令读写各点偏移，仅支持的平台可用（11 代以后多不支持）。本软件设置单位：mV（毫伏）。"),
    ("Ring / Uncore", "Ring Bus / Uncore", "环形总线与非核心部分；倍频限制在 MSR 0x620，bits15:8=最小、bits7:0=最大。本软件设置单位：倍频 x（如 8x~48x）。"),
    ("Ring Down Bin", "Ring to Core Ratio Offset", "开启后 Ring 频率始终低于核心频率（MSR 0x620 bit63，实验性）。"),
    ("SA", "System Agent", "系统代理，含内存控制器；电压域 domain 3（与 HWINFO/ThrottleStop 的 SA 偏移同源）。"),
    ("GT", "Graphics Technology", "核显；GT Slice=domain 1，GT Unslice=domain 4。"),
    ("HWP", "Hardware P-States", "硬件电源管理（Speed Shift，6 代 Skylake 起）；锁频目标按倍频换算成 HWP 性能级别写入。本软件设置单位：HWP 最小/最大为级别值 0~255，锁频目标按倍频 x 显示。"),
    ("EPP", "Energy Performance Preference", "0=性能优先，255=省电优先，写入 MSR 0x774。本软件设置单位：整数 0~255（无物理单位）。"),
    ("EPB", "Energy Performance Bias", "能效偏置 0-15，MSR 0x1B0；与 EPP 不同的另一套机制。本软件设置单位：整数 0~15（无物理单位）。"),
    ("C-State", "CPU Idle State", "空闲状态 C1/C3/C6/C10 等，限制越深越省电但唤醒越慢。"),
    ("C1E", "Enhanced C1 State", "增强型 C1，MSR 0x1FC bit1。"),
    ("EIST", "Enhanced Intel SpeedStep", "传统动态调频，MSR 0x1A0 bit16。"),
    ("Turbo", "Turbo Boost", "睿频；禁用对应 MSR 0x1A0 bit38。"),
    ("P/E Core", "Performance / Efficiency Core", "性能核/能效核（12 代起混合架构）；E 核倍频表在 MSR 0x650，P 核分档表在 0x1AD/0x1AE。本软件设置单位：倍频 x（如 52x、48x），按同时活跃核心数分档。"),
    ("BCLK", "Base Clock", "基频，一般 100MHz；倍频 × BCLK = 频率。本软件不直接设置 BCLK，仅作频率换算说明。"),
    ("VID", "Voltage ID", "CPU 请求电压，MSR 0x198 bits47:32，硬件单位 1/8192V。本软件显示单位：V（伏），只读展示。"),
    ("Microcode", "CPU Microcode", "CPU 微码版本，从 MSR 0x8B 高 32 位读取；受限时回退注册表。"),
]


class GlossaryPage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.setObjectName("page")
        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        card = Card("专有名词 / 英文缩写说明")
        table = QTableWidget(len(GLOSSARY), 3)
        table.setHorizontalHeaderLabels(["缩写", "全称", "说明 / 解锁方式"])
        table.verticalHeader().setVisible(False)
        table.setEditTriggers(QAbstractItemView.NoEditTriggers)
        table.setSelectionMode(QAbstractItemView.NoSelection)
        table.setAlternatingRowColors(True)
        table.setFocusPolicy(Qt.NoFocus)
        table.setFont(theme.ui_font(9.5))
        table.horizontalHeader().setFixedHeight(28)
        table.horizontalHeader().setSectionResizeMode(0, QHeaderView.Fixed)
        table.horizontalHeader().setSectionResizeMode(1, QHeaderView.Fixed)
        table.horizontalHeader().setSectionResizeMode(2, QHeaderView.Stretch)
        table.setColumnWidth(0, 130)
        table.setColumnWidth(1, 280)
        for row, values in enumerate(GLOSSARY):
            for col, text in enumerate(values):
                item = QTableWidgetItem(text)
                if col == 2:
                    # 说明列文字长：自动换行 + 行高按内容自适应，不再被固定行高截断
                    item.setTextAlignment(Qt.AlignLeft | Qt.AlignVCenter | Qt.TextWordWrap)
                table.setItem(row, col, item)
        table.resizeRowsToContents()  # 动态分行：每行高度按换行后的内容计算
        card.body().addWidget(table, 1)
        root.addWidget(card, 1)


class MachinePage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")
        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        self.card = Card("硬件与固件")
        self.values = {}
        field_names = ("计算机名", "型号", "CPU", "显卡", "网卡", "内存", "主板", "BIOS", "微码", "系统")
        for idx, name in enumerate(field_names):
            # 字段之间加淡色分隔线，便于区分各行（首行上方不加）
            if idx > 0:
                sep = QFrame()
                sep.setFrameShape(QFrame.HLine)
                sep.setFrameShadow(QFrame.Plain)
                sep.setFixedHeight(1)
                sep.setStyleSheet(f"color:{theme.BORDER}; background:{theme.BORDER}; border:none;")
                self.card.body().addWidget(sep)
                self.card.body().addSpacing(5)
            row = QHBoxLayout()
            row.setContentsMargins(0, 1, 0, 1)
            row.setSpacing(10)
            label = QLabel(name)
            label.setObjectName("rowLabel")
            label.setFixedWidth(96)
            value = QLabel("--")
            # 点击查看完整内容（纯只读，不改布局/数据）：装事件过滤器 + 手型光标。
            value.setProperty("fieldName", name)
            value.installEventFilter(self)
            value.setCursor(Qt.PointingHandCursor)
            # 值左对齐，与标签形成固定的键值列：短值不孤岛、长值自然向右延伸。
            value.setAlignment(Qt.AlignLeft | Qt.AlignVCenter)
            value.setStyleSheet(f"color:{theme.BLUE_TEXT};")
            # value 占满 label 右侧全部可用宽度：width() 即真实可用宽度，省略按它计算才准确。
            value.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Preferred)
            value.setMinimumWidth(0)
            # 内存不自动折行：每条内存严格一行，过长按宽度省略、全文进 tooltip。
            # 之前开 wordWrap 导致"SK Hynix 16GB 5600MHz"与零件号被拆成两行、行高撑乱。
            if name == "内存":
                value.setFont(theme.ui_font(8.5))  # 略小字体，尽量一行显示完整零件号
            row.addWidget(label)
            row.addWidget(value)
            self.card.body().addLayout(row)
            self.values[name] = value
        self.card.body().addStretch(1)
        root.addWidget(self.card, 1)

    def eventFilter(self, obj, event):
        """点击值标签弹出只读全文框（纯展示，不改布局/数据/硬件）。

        只拦截本页 value 标签的左键释放；其余事件一律交给默认处理。
        全文取自 _set_value 存的 fullText property，与显示文本是否省略无关。
        """
        if event.type() == QEvent.Type.MouseButtonRelease and event.button() == Qt.LeftButton:
            name = obj.property("fieldName") if obj is not None else None
            if name and obj in self.values.values():
                full = obj.property("fullText") or obj.text()
                box = QMessageBox(self)
                box.setIcon(QMessageBox.Icon.Information)
                box.setWindowTitle(str(name))
                box.setText(str(full))
                box.setTextInteractionFlags(Qt.TextSelectableByMouse)
                box.exec()
                return True
        return super().eventFilter(obj, event)

    def _set_value(self, name, text):
        """设置字段值：窄屏时按可用宽度省略，全文放 tooltip，避免长文本撑乱排版。"""
        label = self.values[name]
        text = str(text) if text else "--"
        label.setProperty("fullText", text)  # 保存全文，resize 时重新省略
        label.setToolTip(text)
        if name == "内存":
            # 每条内存严格一行：逐条按宽度省略（全文在 tooltip），不自动折行。
            # 最多显示 4 条，其余进 tooltip 提示。
            lines = text.split("\n")
            more = ""
            if len(lines) > 4:
                more = f"…另 {len(lines) - 4} 条见提示"
                lines = lines[:4]
            fm = QFontMetrics(label.font())
            avail = max(80, label.width() if label.width() > 0 else 300)
            shown = [fm.elidedText(ln, Qt.ElideRight, avail) for ln in lines]
            if more:
                shown.append(more)
            label.setText("\n".join(shown))
            return
        fm = QFontMetrics(label.font())
        avail = max(80, label.width() if label.width() > 0 else 300)
        label.setText(fm.elidedText(text, Qt.ElideRight, avail))

    def resizeEvent(self, event):
        """窗口尺寸变化时按新宽度重新省略，避免低分辨率下文字挤成一团。"""
        super().resizeEvent(event)
        for name, label in self.values.items():
            full = label.property("fullText")
            if not full:
                continue
            if name == "内存":
                # 内存逐条重新省略（每条一行，不自动折行）
                self._set_value(name, str(full))
            else:
                fm = QFontMetrics(label.font())
                label.setText(fm.elidedText(str(full), Qt.ElideRight, max(80, label.width())))

    def update_machine(self, data):
        if not data:
            return
        self._set_value("计算机名", data.get("computer", "--"))
        # 型号：型号码去重 + OEM/注册表系列名
        _model = brand.display_full_model(
            data.get("model", ""), data.get("system_product", ""),
            data.get("oem_model", ""), data.get("system_family", ""),
            data.get("system_version", ""), data.get("system_sku", ""),
            data.get("manufacturer", ""))
        self._set_value("型号", _model or "--")
        self._set_value("CPU", f"{data.get('cpu', '')}  ({data.get('cores', '?')}C/{data.get('threads', '?')}T)")
        self._set_value("显卡", data.get("gpu", "--"))
        self._set_value("网卡", data.get("net", "--"))
        # 内存多条：分号分隔改成换行，一条一行
        _mem = data.get("mem_text", "--")
        self._set_value("内存", _mem.replace("; ", "\n") if _mem else "--")
        self._set_value("主板", data.get("board", "--"))
        bios = data.get("bios", "")
        date = _format_bios_date(data.get("bios_date", ""))
        self._set_value("BIOS", f"{bios}  {date}".strip())
        self._set_value("系统", data.get("os", "--"))
        mc = msr.read_microcode(self.app.backend) if self.app.backend else 0
        self._set_value("微码", f"0x{mc:X}" if mc else "--")


class SettingsPage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")
        self._loading = False

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QScrollArea.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        scroll.setStyleSheet("QScrollArea{background:transparent;border:none;}")
        container = QWidget()
        container.setObjectName("settingsContainer")
        # 只让容器本身透明；不能写成 "background:transparent;"，否则会级联到所有子控件，
        # 把主按钮的蓝色背景也刷没（变成白字白底、看不见）
        container.setStyleSheet("QWidget#settingsContainer { background: transparent; }")
        root = QVBoxLayout(container)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(10)

        card_prof = Card("配置文件（不同调校方案）")
        gridp = QGridLayout()
        gridp.setHorizontalSpacing(10)
        gridp.setVerticalSpacing(8)
        gridp.setContentsMargins(0, 2, 0, 0)
        gridp.addWidget(QLabel("当前配置"), 0, 0)
        self.profile_combo = QComboBox()
        self.profile_combo.setMinimumWidth(200)
        self.profile_combo.setToolTip("当前使用的配置方案：默认写入 Co-Volt.ini，"
                                      "其它方案存放在程序目录 profiles\\ 下。")
        gridp.addWidget(self.profile_combo, 0, 1)
        self.btn_profile_load = button("加载", secondary=True)
        self.btn_profile_load.setProperty("compact", True)
        self.btn_profile_load.clicked.connect(self._load_profile)
        gridp.addWidget(self.btn_profile_load, 0, 2)
        self.btn_profile_save = button("保存为…", secondary=True)
        self.btn_profile_save.setProperty("compact", True)
        self.btn_profile_save.clicked.connect(self._save_profile)
        gridp.addWidget(self.btn_profile_save, 0, 3)
        self.btn_profile_delete = button("删除", secondary=True)
        self.btn_profile_delete.setProperty("compact", True)
        self.btn_profile_delete.clicked.connect(self._delete_profile)
        gridp.addWidget(self.btn_profile_delete, 0, 4)
        gridp.setColumnStretch(5, 1)

        gridp.addWidget(QLabel("自启加载"), 1, 0)
        self.autostart_profile = QComboBox()
        self.autostart_profile.setMinimumWidth(200)
        self.autostart_profile.setToolTip("开机自启（--apply）时加载哪套配置；"
                                          "不选则使用默认 Co-Volt.ini。")
        self.autostart_profile.currentIndexChanged.connect(self._autostart_profile_changed)
        gridp.addWidget(self.autostart_profile, 1, 1)
        prof_hint = QLabel("开机自启时按所选配置应用；不选则用默认 Co-Volt.ini")
        prof_hint.setObjectName("muted")
        gridp.addWidget(prof_hint, 1, 2, 1, 4)
        card_prof.body().addLayout(gridp)
        root.addWidget(card_prof)

        card = Card("常规")
        grid = QGridLayout()
        grid.setHorizontalSpacing(12)
        grid.setVerticalSpacing(8)
        grid.setContentsMargins(0, 2, 0, 0)
        grid.addWidget(QLabel("刷新间隔 (ms)"), 0, 0)
        self.interval = QSpinBox()
        self.interval.setRange(500, 5000)
        self.interval.setSingleStep(100)
        self.interval.setValue(1000)
        self.interval.setButtonSymbols(QAbstractSpinBox.UpDownArrows)
        self.interval.setFixedWidth(110)
        self.interval.setToolTip("界面刷新与采样间隔（毫秒），范围 500-5000；"
                                 "越小越流畅，但读 MSR 的次数更多。")
        self.interval.valueChanged.connect(self._interval_changed)
        grid.addWidget(self.interval, 0, 1)

        grid.addWidget(QLabel("MSR 通道（修改后需重启生效）"), 0, 2)
        self.backend_combo = QComboBox()
        self.backend_combo.addItem("自动（优先 Co-Volt WinRing0）", "auto")
        self.backend_combo.addItem("Co-Volt WinRing0（功能最全）", "winring0")
        self.backend_combo.addItem("PawnIO（兼容 ACE）", "pawnio")
        self.backend_combo.setFixedWidth(285)
        self.backend_combo.setToolTip("MSR 访问通道：自动先试 Co-Volt WinRing0，失败回退 PawnIO；"
                                      "Win11 开了内存完整性时建议用 PawnIO。")
        self.backend_combo.currentIndexChanged.connect(self._backend_changed)
        grid.addWidget(self.backend_combo, 0, 3)
        self.btn_restart = button("重启以生效", secondary=True)
        self.btn_restart.setToolTip("MSR 通道已更改，点击重启 Co-Volt 使新通道生效")
        self.btn_restart.clicked.connect(lambda: self.app.restart())
        self.btn_restart.setVisible(False)
        # 固定宽度占位：按钮显示/隐藏时整行列宽不变，避免下拉框被挤窄、界面跳动
        self.restart_holder = QWidget()
        holder_lay = QHBoxLayout(self.restart_holder)
        holder_lay.setContentsMargins(0, 0, 0, 0)
        holder_lay.addWidget(self.btn_restart)
        # 宽高都固定：按钮隐藏时不收缩，避免第一行高度变化带动下面所有行位移
        _btn_hint = self.btn_restart.sizeHint()
        self.restart_holder.setFixedSize(_btn_hint.width() + 2, _btn_hint.height() + 2)
        grid.addWidget(self.restart_holder, 0, 4)
        grid.setColumnStretch(5, 1)

        self.log = Switch("写入 CSV 日志（程序目录）")
        self.tray = Switch("最小化到托盘")
        self.no_toast = Switch("关闭最小化通知（托盘气泡）")
        self.risk_tip = Switch("启动时显示风险提示（首次启动强制显示）")
        self.autostart = Switch("开机自启（计划任务，最高权限，登录时带 --apply 启动）")
        self.inpout = Switch("启用 InpOutX64（端口 / 物理内存，可选）")
        self.ace_safe = Switch("ACE 兼容模式（不加载驱动，玩三角洲等前开启）")
        self.auto_apply = Switch("启动时自动应用已保存设置（无需 --apply）")
        self.auto_min = Switch("启动时自动最小化到托盘")
        rows = [
            (self.log, "写入 CSV 日志（程序目录）"),
            (self.tray, "最小化到托盘"),
            (self.no_toast, "关闭最小化通知（托盘气泡）"),
            (self.risk_tip, "启动时显示风险提示（首次启动强制显示）"),
            (self.autostart, "开机自启（计划任务，最高权限，登录时带 --apply 启动）"),
            (self.inpout, "启用 InpOutX64（端口 / 物理内存，可选）"),
            (self.ace_safe, "ACE 兼容模式（不加载驱动，玩三角洲等前开启）"),
            (self.auto_apply, "启动时自动应用已保存设置（无需 --apply）"),
            (self.auto_min, "启动时自动最小化到托盘"),
        ]
        for i, (widget, _) in enumerate(rows, start=1):
            grid.addWidget(widget, i, 0, 1, 4, Qt.AlignLeft)
        info_row = len(rows) + 1
        self.log.toggled.connect(lambda v: self.app.cfg.set("UI", "log", v))
        self.tray.toggled.connect(lambda v: self.app.cfg.set("UI", "tray", v))
        self.no_toast.toggled.connect(lambda v: self.app.cfg.set("UI", "no_toast", v))
        # 必须用 app.cfg：退出时 save_config() 会用 app.cfg 整个 cp 写盘，
        # 若这里用临时 Config() 写，会被退出保存覆盖回旧值，导致关掉又弹。
        self.risk_tip.toggled.connect(lambda v: self.app.cfg.set("UI", "risk_tip", v))
        self.autostart.toggled.connect(self._autostart_changed)
        self.inpout.toggled.connect(self._inpout_changed)
        self.ace_safe.toggled.connect(self._ace_safe_changed)
        self.auto_apply.toggled.connect(lambda v: self.app.cfg.set("UI", "auto_apply", v))
        self.auto_min.toggled.connect(lambda v: self.app.cfg.set("UI", "auto_min", v))
        self.ini_label = QLabel("配置文件: --")
        self.ini_label.setObjectName("muted")
        grid.addWidget(self.ini_label, info_row, 0, 1, 4)
        self.btn_unload_driver = button("停止并移除 Co-Volt 驱动", secondary=True)
        self.btn_unload_driver.setProperty("compact", True)
        self.btn_unload_driver.clicked.connect(self._unload_driver)
        self.btn_apply_unload = button("应用全部并卸载驱动")
        self.btn_apply_unload.setProperty("compact", True)
        self.btn_apply_unload.clicked.connect(self._apply_and_unload)
        # 蓝色主按钮：一键把当前界面所有参数写回主配置文件
        self.btn_save_settings = button("保存设置")
        self.btn_save_settings.setProperty("compact", True)
        self.btn_save_settings.setToolTip("把当前界面的全部参数（功耗墙 / 倍频 / HWP / 电压 / 外观 / 设置开关）写入配置文件")
        self.btn_save_settings.clicked.connect(self._save_settings)
        # 三个按钮独立成一行，全部左对齐依次排列，末尾 stretch 吸收剩余宽度。
        # 之前放在 grid 的 col4 并 AlignRight：窄窗口时 col4 被挤出视口，按钮丢失。
        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 2, 0, 0)
        btn_row.setSpacing(8)
        btn_row.addWidget(self.btn_unload_driver)
        btn_row.addWidget(self.btn_apply_unload)
        btn_row.addWidget(self.btn_save_settings)
        btn_row.addStretch(1)
        card.body().addLayout(grid)
        card.body().addLayout(btn_row)
        root.addWidget(card)

        # —— 外观（Win11 风格：背景图 + 半透明）——
        card_ui = Card("外观")
        # 逐行 QHBoxLayout：控件固定宽度、末尾 stretch 吸收剩余。
        # 不用 QGridLayout + setColumnStretch——那会把列撑到吃满剩余宽度，
        # 窄窗口时按钮被挤出视口（水平滚动条关闭）而“丢失”。
        ui_root = QVBoxLayout()
        ui_root.setSpacing(8)
        ui_root.setContentsMargins(0, 2, 0, 0)

        def ui_row():
            row = QHBoxLayout()
            row.setContentsMargins(0, 0, 0, 0)
            row.setSpacing(12)
            ui_root.addLayout(row)
            return row

        def ui_label(text):
            lab = QLabel(text)
            lab.setFixedWidth(76)
            return lab

        # 背景图片行
        row_bg = ui_row()
        row_bg.addWidget(ui_label("背景图片"))
        self.bg_path = QLabel("")
        self.bg_path.setObjectName("muted")
        # 不换行、可收缩：路径过长时用 tooltip 显示全文，避免撑高行高
        self.bg_path.setWordWrap(False)
        self.bg_path.setMaximumWidth(300)  # 路径文本最多占 300px，超出由 tooltip 显示
        self.bg_path.setMinimumWidth(120)
        row_bg.addWidget(self.bg_path)  # 固定上限，不随窗口拉长
        self.btn_bg_pick = button("选择图片", secondary=True)
        self.btn_bg_pick.setToolTip("选择一张图片作为界面背景；留空则用纯色背景。"
                                    "支持 PNG/JPG/BMP，建议 1920×1080 以上。")
        self.btn_bg_pick.clicked.connect(self._pick_background)
        self.btn_bg_pick.setFixedWidth(96)
        row_bg.addWidget(self.btn_bg_pick)
        self.btn_bg_builtin = button("内置背景", secondary=True)
        self.btn_bg_builtin.setToolTip("使用程序内置的 Win11 风格渐变背景图")
        self.btn_bg_builtin.clicked.connect(self._use_builtin_background)
        self.btn_bg_builtin.setFixedWidth(96)
        row_bg.addWidget(self.btn_bg_builtin)
        self.btn_bg_clear = button("清除", secondary=True)
        self.btn_bg_clear.setToolTip("清除背景图，恢复纯色背景")
        self.btn_bg_clear.clicked.connect(self._clear_background)
        self.btn_bg_clear.setFixedWidth(72)
        row_bg.addWidget(self.btn_bg_clear)
        row_bg.addStretch(1)  # 剩余空间留在按钮右侧，按钮位置不随窗口漂移

        # 卡片透明度行
        row_card = ui_row()
        row_card.addWidget(ui_label("卡片透明度"))
        self.card_op_slider = _JumpSlider(Qt.Horizontal)
        self.card_op_slider.setRange(30, 100)
        self.card_op_slider.setSingleStep(5)
        self.card_op_slider.setValue(100)
        self.card_op_slider.setFixedWidth(240)
        self.card_op_slider.setToolTip("卡片不透明度：100=完全不透明，越小越透出背景图和窗口底色")
        self.card_op_spin = QSpinBox()
        self.card_op_spin.setRange(30, 100)
        self.card_op_spin.setSingleStep(5)
        self.card_op_spin.setValue(100)
        self.card_op_spin.setSuffix("%")
        self.card_op_spin.setFixedWidth(72)
        self.card_op_spin.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        self.card_op_spin.setKeyboardTracking(False)  # 输入完整数值后回车/失焦再提交
        self.card_op_spin.setToolTip("直接输入卡片不透明度（30-100），与滑块双向联动")
        self.card_op_slider.valueChanged.connect(
            lambda v: self.card_op_spin.setValue(v) if self.card_op_spin.value() != v else None)
        self.card_op_spin.valueChanged.connect(
            lambda v: self.card_op_slider.setValue(v) if self.card_op_slider.value() != v else None)
        row_card.addWidget(self.card_op_slider)
        row_card.addWidget(self.card_op_spin)
        row_card.addStretch(1)

        # 侧边栏透明度行
        row_side = ui_row()
        row_side.addWidget(ui_label("侧边栏透明度"))
        self.side_op_slider = _JumpSlider(Qt.Horizontal)
        self.side_op_slider.setRange(30, 100)
        self.side_op_slider.setSingleStep(5)
        self.side_op_slider.setValue(100)
        self.side_op_slider.setFixedWidth(240)
        self.side_op_spin = QSpinBox()
        self.side_op_spin.setRange(30, 100)
        self.side_op_spin.setSingleStep(5)
        self.side_op_spin.setValue(100)
        self.side_op_spin.setSuffix("%")
        self.side_op_spin.setFixedWidth(72)
        self.side_op_spin.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        self.side_op_spin.setKeyboardTracking(False)
        self.side_op_spin.setToolTip("直接输入侧边栏不透明度（30-100），与滑块双向联动")
        self.side_op_slider.valueChanged.connect(
            lambda v: self.side_op_spin.setValue(v) if self.side_op_spin.value() != v else None)
        self.side_op_spin.valueChanged.connect(
            lambda v: self.side_op_slider.setValue(v) if self.side_op_slider.value() != v else None)
        row_side.addWidget(self.side_op_slider)
        row_side.addWidget(self.side_op_spin)
        row_side.addStretch(1)

        # 应用外观按钮行
        row_apply = ui_row()
        self.btn_ui_apply = button("应用外观", secondary=True)
        self.btn_ui_apply.setToolTip("立即应用背景图与透明度设置（无需重启）")
        self.btn_ui_apply.clicked.connect(self._apply_appearance)
        row_apply.addWidget(self.btn_ui_apply)
        row_apply.addStretch(1)

        card_ui.body().addLayout(ui_root)
        root.addWidget(card_ui)

        card2 = Card("说明")
        self.notes = QTextEdit()
        self.notes.setReadOnly(True)
        self.notes.setFixedHeight(240)
        self.notes.setPlainText(
            "InpOutX64 是可选组件，默认不加载；开启后才启用端口 I/O 与物理内存页面（与 MSR 通道无关）。\n"
            "配置自动保存：退出程序时把功耗页、电压页的当前值自动写回 Co-Volt.ini，设置页开关改动即写。\n"
            "更新说明：更新 / 换版本时只需把旧目录的 Co-Volt.ini 与 profiles\\ 文件夹复制到新版 exe 同级目录，\n"
            "所有调校参数和方案原样保留，无需重新设置。\n"
            "通道受限时（如 PawnIO）读取与保存都会跳过写不进去的项（倍频 / Ring / E 核倍频 / HWP / C1E / EPB /\n"
            "PROCHOT / TjMax），不会用默认值覆盖你在 WinRing0 下调好的参数；切回 WinRing0 启动即可原样读回。\n"
            "开机自启使用计划任务（最高权限），登录即启动且不弹 UAC；若被安全软件拦截，请在任务计划程序里允许。\n"
            "ACE 反作弊（三角洲等）会拦截 WinRing0/PawnIO：进游戏前请点“停止并移除 Co-Volt 驱动”或“应用全部并卸载驱动”，\n"
            "两个按钮执行完都会卸载驱动并直接完全退出 Co-Volt（托盘图标一并消失），游戏结束后重新打开即可。\n\n"
            "【两个驱动通道各自支持的功能】\n"
            "· Co-Volt WinRing0（自带，首次运行自动释放并创建 CoVoltWinRing0 服务）\n"
            "  支持：FIVR 6 域电压偏移读写、PL1/PL2/Tau、PL4、P/E 核倍频、Ring 倍频与最小/最大、IccMax、\n"
            "        V/F Point、C1E / SpeedStep / PROCHOT 偏移 / Clock Modulation、HWP（EPP、min/max、锁频）、\n"
            "        每核频率/温度/负载、封装功耗与温度、限制原因窗口、微码读取（MSR 0x8B）\n"
            "  限制：驱动常驻；Win11 开启“内存完整性（内核隔离）”时可能加载失败，也更容易被反作弊识别\n"
            "· PawnIO（需先运行 PawnIO_setup.exe 安装官方驱动）\n"
            "  支持：上面除“微码读取”以外的全部功能；微码读不到时自动回退到注册表查询，界面上不报错\n"
            "  限制：不提供端口 I/O 与物理内存读写（这两项由可选组件 InpOutX64 提供）；\n"
            "        部分模块版本拒绝访问倍频（0x1AD/0x650/0x620）与 HWP（0x770~0x774），此时 HWP 卡片会标注\n"
            "        “读不到 HWP 寄存器”、倍频按钮置灰并给出悬浮提示，改倍频请切回 WinRing0；\n"
            "        每次调用延迟高于 WinRing0，读数会自动重试一次；同样会被 ACE 等反作弊拦截\n"
            "  优点：驱动由 PawnIO 官方签名，兼容 Secure Boot / 内存完整性，被系统拦截的概率更低\n\n"
            "已验证功能：FIVR 6 个电压域偏移（支持降压 / 加压 -1000..+1000mV，读-改-写，读数与 HWiNFO 同口径）、\n"
            "PL1/PL2/Tau、PL4、P/E 核倍频、Ring 倍频与最小/最大、PROCHOT 偏移、温度墙 TjMax（写入无效时自动只读）、\n"
            "V/F Point、IccMax、微码显示、每核频率/温度/负载、封装功耗/温度、核心电压、限制原因窗口（CORE/GPU/RING）。\n\n"
            "风险提示：所有写入都会回读校验，但不保证在极端参数下稳定；V/F Point 与 IccMax 属高阶参数，\n"
            "建议一次只改一项并做稳定性测试。\n\n"
            "联合开发：矿场疾风　｜　DeepSeek-4.1F-1017　｜　Tencent Hunyuan-Hy4-flash\n"
            "作者联系方式：QQ 1137079393")
        card2.body().addWidget(self.notes)
        root.addWidget(card2)

        root.addStretch(1)
        scroll.setWidget(container)
        outer.addWidget(scroll)
        self._reload_profile_lists()

    # ---------- 配置文件 ----------

    def _reload_profile_lists(self):
        profiles = list_profiles()
        current = self.app.profile_name
        self.profile_combo.blockSignals(True)
        self.profile_combo.clear()
        self.profile_combo.addItem("默认（Co-Volt.ini）", "")
        for name in profiles:
            self.profile_combo.addItem(name, name)
        index = self.profile_combo.findData(current)
        self.profile_combo.setCurrentIndex(0 if index < 0 else index)
        self.profile_combo.blockSignals(False)

        auto_profile = Config().get("UI", "autostart_profile", "")
        self.autostart_profile.blockSignals(True)
        self.autostart_profile.clear()
        self.autostart_profile.addItem("默认（Co-Volt.ini）", "")
        for name in profiles:
            self.autostart_profile.addItem(name, name)
        index = self.autostart_profile.findData(auto_profile)
        self.autostart_profile.setCurrentIndex(0 if index < 0 else index)
        self.autostart_profile.blockSignals(False)

    def _load_profile(self):
        name = self.profile_combo.currentData() or ""
        self.app.switch_profile(name)
        self._reload_profile_lists()

    def _save_settings(self):
        """保存设置：把当前界面全部参数一次性写回主配置文件 Co-Volt.ini。

        设置页开关是 toggled 即写（已在 app.cfg），外观参数在“应用外观”时写；
        这里补齐把功耗/电压等界面当前值也落盘，并统一 save() 一次，确保全量生效。
        """
        try:
            cfg = self.app.cfg
            # 外观参数：与 _apply_appearance 保持一致，确保未点“应用外观”也能存
            bg = self.bg_path.text()
            if bg.startswith("（"):  # 占位提示文本
                bg = ""
            cfg.set("UI", "bg_image", bg, defer=True)
            cfg.set("UI", "card_opacity", self.card_op_spin.value(), defer=True)
            cfg.set("UI", "sidebar_opacity", self.side_op_spin.value(), defer=True)
            # 功耗页 / 电压页界面当前值
            self.app.voltage.save_config()
            self.app.power.save_config()
            # 一次性落盘（save_config 内部用 defer，这里统一写）
            cfg.save()
            self.app.set_status("设置已保存：全部参数已写入配置文件")
        except Exception as exc:
            self.app.set_status(f"保存设置失败: {exc}")

    def _save_profile(self):
        name, ok = QInputDialog.getText(self, "保存配置文件", "配置名称（如 gaming / battery）：")
        name = (name or "").strip()
        if not ok or not name:
            return
        if any(ch in name for ch in '\\/:*?"<>|'):
            self.app.set_status("配置名称包含非法字符")
            return
        path = profile_path(name)
        if os.path.exists(path):
            if QMessageBox.question(self, "覆盖配置", f"配置 {name} 已存在，是否覆盖？") != QMessageBox.Yes:
                return
        # 先把界面上的当前值同步进“即将保存的配置副本”，不污染当前正在用的配置
        saved = Config(path)
        saved.cp = copy.deepcopy(self.app.cfg.cp)
        current = self.app.cfg
        self.app.cfg = saved
        try:
            self.app.voltage.save_config()
            self.app.power.save_config()
            with open(path, "w", encoding="utf-8") as fh:
                saved.cp.write(fh)
        except OSError as exc:
            self.app.set_status(f"保存配置失败: {exc}")
            return
        finally:
            self.app.cfg = current
        self._reload_profile_lists()
        index = self.profile_combo.findData(name)
        if index >= 0:
            self.profile_combo.setCurrentIndex(index)
        self.app.set_status(f"已保存配置: {name}")

    def _delete_profile(self):
        name = self.profile_combo.currentData() or ""
        if not name:
            return
        if QMessageBox.question(self, "删除配置", f"删除配置 {name}？") != QMessageBox.Yes:
            return
        try:
            os.remove(profile_path(name))
        except OSError as exc:
            self.app.set_status(f"删除失败: {exc}")
            return
        if self.app.profile_name == name:
            self.app.switch_profile("")
        # 若被删除的配置正是自启加载项，同步清空并重建任务
        if Config().get("UI", "autostart_profile", "") == name:
            Config().set("UI", "autostart_profile", "")
            if is_autostart_enabled():
                try:
                    set_autostart(True, self.app.launch_command(), self.app.autostart_args(""))
                except Exception:
                    pass
        self._reload_profile_lists()
        self.app.set_status(f"已删除配置: {name}")

    def _autostart_profile_changed(self, *_):
        if self._loading:
            return
        name = self.autostart_profile.currentData() or ""
        Config().set("UI", "autostart_profile", name)
        if not is_autostart_enabled():
            return
        try:
            set_autostart(True, self.app.launch_command(), self.app.autostart_args(name))
            self.app.set_status(f"自启配置已切换为: {name or '默认'}")
        except Exception as exc:
            self.app.set_status(f"更新自启任务失败: {exc}")

    def load_config(self):
        self._loading = True
        cfg = self.app.cfg
        self.interval.setValue(max(500, min(5000, cfg.get_int("UI", "interval", 1000))))
        self.log.setChecked(cfg.get_bool("UI", "log", False))
        self.tray.setChecked(cfg.get_bool("UI", "tray", True))
        self.no_toast.setChecked(cfg.get_bool("UI", "no_toast", False))
        self.risk_tip.setChecked(cfg.get_bool("UI", "risk_tip", True))
        self.autostart.setChecked(is_autostart_enabled())
        index = self.backend_combo.findData(cfg.get("UI", "backend", "auto"))
        self.backend_combo.setCurrentIndex(index if index >= 0 else 0)
        self.btn_restart.setVisible(False)  # 加载配置不算“刚修改”，重置提示
        self.inpout.setChecked(cfg.get_bool("UI", "inpout", False))
        self.ace_safe.setChecked(cfg.get_bool("UI", "ace_safe", False))
        self.auto_apply.setChecked(cfg.get_bool("UI", "auto_apply", False))
        self.auto_min.setChecked(cfg.get_bool("UI", "auto_min", False))
        # 外观设置
        _bg = cfg.get("UI", "bg_image", "")
        self._set_bg_path(_bg or "（未设置，使用纯色背景）")
        self.card_op_spin.setValue(cfg.get_int("UI", "card_opacity", 100))
        self.side_op_spin.setValue(cfg.get_int("UI", "sidebar_opacity", 100))
        self.ini_label.setText(f"配置文件: {cfg.path}")
        self._loading = False

    def _pick_background(self):
        path, _ = QFileDialog.getOpenFileName(
            self, "选择背景图片", "", "图片文件 (*.png *.jpg *.jpeg *.bmp);;所有文件 (*)")
        if path:
            self._set_bg_path(path)
            self.app.set_status(f"已选择背景图：{path}（点“应用外观”生效）")

    def _use_builtin_background(self):
        path = theme._resource("background.png")
        if not os.path.isfile(path):
            QMessageBox.warning(self, "内置背景缺失", "程序内置背景图不存在，请手动选择图片。")
            return
        # 打包后路径含临时目录，每次启动会变；用特殊标记保存，运行时解析
        self._set_bg_path("@builtin")
        self.app.set_status("已选择内置背景图（点“应用外观”生效）")

    def _set_bg_path(self, text):
        """设置背景路径文本：不换行显示，全文放 tooltip 防止长路径被省略。"""
        self.bg_path.setText(text)
        self.bg_path.setToolTip(text)

    def _clear_background(self):
        self._set_bg_path("")
        self.app.cfg.set("UI", "bg_image", "")
        self.app.setStyleSheet(theme.build_qss("",
                                               self.card_op_spin.value(),
                                               self.side_op_spin.value()))
        self.app.set_status("已清除背景图，恢复纯色背景")

    def _apply_appearance(self):
        bg = self.bg_path.text()
        if bg.startswith("（"):  # 占位提示文本
            bg = ""
        real_bg = theme.resolve_background(bg)
        if real_bg and not os.path.isfile(real_bg):
            QMessageBox.warning(self, "背景图不存在", f"找不到图片文件：\n{real_bg}")
            return
        cfg = self.app.cfg
        cfg.set("UI", "bg_image", bg)  # 存标记或用户路径，不存打包临时路径
        cfg.set("UI", "card_opacity", self.card_op_spin.value())
        cfg.set("UI", "sidebar_opacity", self.side_op_spin.value())
        self.app.setStyleSheet(theme.build_qss(
            real_bg, self.card_op_spin.value(), self.side_op_spin.value()))
        self.app.set_status("外观已应用（背景图与透明度即时生效）")

    def _interval_changed(self, value):
        self.app.set_interval(value)
        self.app.cfg.set("UI", "interval", value)

    def _autostart_changed(self, enabled):
        if self._loading:
            return
        try:
            profile = self.autostart_profile.currentData() or ""
            set_autostart(enabled, self.app.launch_command(), self.app.autostart_args(profile))
            self.app.cfg.set("UI", "autostart", enabled)
            self.app.set_status("已创建开机自启计划任务（登录时静默启动）" if enabled
                                else "已删除开机自启计划任务")
        except Exception as exc:
            self.app.set_status(f"设置自启失败: {exc}")
            self.autostart.blockSignals(True)
            self.autostart.setChecked(not enabled)
            self.autostart.blockSignals(False)

    def _backend_changed(self, index):
        if self._loading:
            return
        value = self.backend_combo.currentData() or "auto"
        self.app.cfg.set("UI", "backend", value)
        # 只有选择与当前正在运行的通道不同时，才提示重启；选回原通道则取消提示
        running = getattr(self.app, "_running_backend", "auto")
        if value == running:
            self.btn_restart.setVisible(False)
            self.app.set_status("MSR 通道与当前运行一致，无需重启")
        else:
            self.btn_restart.setVisible(True)
            self.app.set_status("MSR 通道已保存，点“重启以生效”或重启 Co-Volt 后生效")

    def _inpout_consumers(self):
        """返回当前正在占用 InpOutX64 的功能（关闭驱动会使其失效）。

        只有持续依赖驱动、且当前处于启用状态的功能才算"正在占用"：
        MMIO 实验写入开关是唯一这样的持续状态。硬件访问页是按需即时操作，
        关驱动时不会持续占用，因此不列入。
        """
        consumers = []
        app = self.app
        power = getattr(app, "power", None)
        mmio_sw = getattr(power, "mmio_exp_switch", None)
        if mmio_sw is not None and mmio_sw.isChecked():
            consumers.append("功耗与散热 → MMIO 功耗限制读取 / 写入（实验性写入已开启）")
        return consumers

    def _inpout_changed(self, enabled):
        if self._loading:
            return
        if enabled:
            box = QMessageBox(self)
            box.setIcon(QMessageBox.Icon.Question)
            box.setWindowTitle("启用 InpOutX64")
            box.setText("确定启用 InpOutX64 驱动吗？")
            box.setInformativeText(
                "• InpOutX64 是未签名的内核驱动，提供端口 I/O 与物理内存读写（MMIO 需要它）。\n"
                "• 可能被反作弊软件拦截，或与支持“内存完整性”的系统冲突。\n"
                "仅在你了解风险时启用；不确定请点“取消”。")
            box.setStandardButtons(QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No)
            yes = box.button(QMessageBox.StandardButton.Yes)
            yes.setText("确认启用")
            no = box.button(QMessageBox.StandardButton.No)
            no.setText("取消")
            box.setDefaultButton(no)
            if box.exec() != QMessageBox.StandardButton.Yes:
                # 取消：回滚开关（blockSignals 避免再次触发本方法）
                self.inpout.blockSignals(True)
                self.inpout.setChecked(False)
                self.inpout.blockSignals(False)
                self.app.set_status("已取消启用 InpOutX64")
                return
        else:
            # 关闭驱动前：检测是否有本软件功能正在占用 InpOutX64，弹框告知将失效的功能
            occupied = self._inpout_consumers()
            if occupied:
                box = QMessageBox(self)
                box.setIcon(QMessageBox.Icon.Warning)
                box.setWindowTitle("关闭 InpOutX64")
                box.setText("关闭 InpOutX64 后，以下功能将失效：")
                box.setInformativeText("\n".join(f"• {item}" for item in occupied) +
                                       "\n\n确定仍要关闭吗？")
                box.setStandardButtons(QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No)
                yes = box.button(QMessageBox.StandardButton.Yes)
                yes.setText("仍要关闭")
                no = box.button(QMessageBox.StandardButton.No)
                no.setText("取消")
                box.setDefaultButton(no)
                if box.exec() != QMessageBox.StandardButton.Yes:
                    # 取消：回滚开关
                    self.inpout.blockSignals(True)
                    self.inpout.setChecked(True)
                    self.inpout.blockSignals(False)
                    self.app.set_status("已取消关闭 InpOutX64")
                    return
        self.app.set_inpout_enabled(enabled)

    def _ace_safe_changed(self, enabled):
        if self._loading:
            return
        self.app.set_ace_safe(enabled)

    def _unload_driver(self):
        app = self.app
        if app.backend is not None:
            try:
                app.backend.close()
            except Exception:
                pass
            app.backend = None
            app.sampler = None
        ok, out = remove_driver_service()
        app._update_driver_label()
        if ok:
            app.set_status("已停止并移除 Co-Volt 驱动，正在退出")
        else:
            app.set_status(f"移除驱动失败，正在退出: {out}")
        app._quit()

    def _apply_and_unload(self):
        self.app.apply_all_and_unload()
        self.app._quit()


def _format_bios_date(value):
    if not value:
        return ""
    match = re.search(r"(\d{10,13})", value)
    if not match:
        return value
    import datetime
    stamp = int(match.group(1))
    if stamp > 10**12:
        stamp //= 1000
    try:
        return datetime.datetime.fromtimestamp(stamp).strftime("%Y-%m-%d")
    except (ValueError, OSError):
        return ""


