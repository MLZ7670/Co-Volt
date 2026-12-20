"""主窗口与页面装配。"""
from __future__ import annotations

import os
import subprocess
import sys
import threading
import time
import winreg
from datetime import datetime

from PySide6.QtCore import QByteArray, QObject, QSize, Qt, QTimer, Signal
from PySide6.QtGui import QAction, QColor, QFont, QFontMetrics, QIcon, QPainter, QPixmap
from PySide6.QtWidgets import (
    QApplication, QButtonGroup, QHBoxLayout, QLabel, QMainWindow, QMenu, QMessageBox,
    QScrollArea, QStackedWidget, QSystemTrayIcon, QVBoxLayout, QWidget,
)

from . import machine, msr, theme
from .backend import _sc, open_backend, remove_driver_service
from .config import Config, profile_path, set_autostart
from .inpout import InpOut
from .limit_dialog import LimitReasonsDialog
from .pages_hardware import HardwarePage
from .pages_info import GlossaryPage, MachinePage, SettingsPage
from .pages_monitor import MonitorPage
from .pages_overview import OverviewPage
from .pages_power import PowerPage
from .pages_vf import VfPage
from .pages_voltage import VoltagePage
from .sampler import Sampler
from .widgets import (
    NavButton, RoundedMenu, harden_wheel_focus, install_wheel_guard, polish_combo_popups,
)

PAGE_TITLES = ["概览", "CPU 监测", "电压偏移", "功耗与散热", "V/F Point", "术语表",
               "设备信息", "硬件访问", "设置"]
PAGE_SUBS = [
    "设备状态与当前控制模式",
    "HWMonitor 风格 CPU 传感器：电压/温度/功耗/电流/频率的当前、最低、最高值与限流原因统计",
    "FIVR 六个电压域的偏移（降压/加压）、模式、PL4 / 缓存倍频 / EPP 实时读数",
    "功耗墙、PL4、倍频、Ring、HWP、状态开关与 IccMax",
    "按电压-频率锚点做精细偏移", "专有名词与英文缩写说明",
    "本机硬件、固件与系统信息", "InpOutX64 端口 I/O 与物理内存读写",
    "刷新、日志、托盘、自启与数据通道",
]
NAV_ICONS = ["overview", "chip", "volt", "power", "vf", "glossary", "device",
             "hardware", "settings"]


class _Bridge(QObject):
    machine_ready = Signal(dict)


class MainWindow(QMainWindow):
    def __init__(self, apply_on_start=False, start_minimized=False, page_index=0, profile=None):
        super().__init__()
        # 禁止滚轮直接改输入框/下拉框的值，避免翻页时误触
        app = QApplication.instance()
        if app is not None and getattr(app, "_covolt_wheel_guard", None) is None:
            app._covolt_wheel_guard = install_wheel_guard(app)
        self.setWindowTitle("Co-Volt - Intel MSR 调校面板" + (f" · {profile}" if profile else ""))
        avail = QApplication.primaryScreen().availableGeometry()
        self.resize(min(1180, max(960, avail.width() - 60)),
                    min(900, max(560, avail.height() - 80)))
        self.setMinimumSize(960, 560)

        self.profile_name = profile or ""
        self.cfg = Config(profile_path(profile)) if profile else Config()
        # 恢复上次退出时的窗口几何（位置/尺寸/最大化状态）。必须在 showEvent 之前，
        # 成功时让 showEvent 跳过强制居中，尊重用户上次的摆放。
        self._geometry_restored = self._restore_geometry()
        # 记录本次启动实际使用的通道设置，用于判断"重启以生效"按钮是否该显示
        self._running_backend = self.cfg.get("UI", "backend", "auto").lower()
        self.backend, self.backend_note = open_backend(
            self.cfg.get("UI", "backend", "auto"), self.cfg.get_bool("UI", "ace_safe", False))
        self.cpu_gen = 0
        self.has_ecores = None
        self.sampler = Sampler(self.backend) if self.backend else None
        self._bclk_mhz = None
        self._bclk_io = None
        self._bclk_retry_at = 0.0
        if self.sampler is not None:
            self.sampler.bclk_source = self._read_bclk
        self.io = InpOut() if self.cfg.get_bool("UI", "inpout", False) else None
        self.support = {}
        self._quitting = False
        self._window_placed = False
        self._tick_count = 0
        self._last_epp_apply = 0.0
        self._hwp_keep_warned = False
        self._hwp_bad_ticks = {}
        self._hwp_good_ticks = 0
        self._hwp_e_log = {}
        self.cpu_name = _cpu_name()
        # 名称识别失败（如 ProcessorNameString 被改）时用 CPUID 兜底
        _arch, _gen, _label, _src = machine.detect_arch(self.cpu_name)
        self.cpu_arch = _arch or ""
        if _gen is not None:
            self.cpu_gen = _gen
        if _src == "cpuid":
            _log(f"CPU arch detected via CPUID fallback: {self.cpu_arch} gen={self.cpu_gen}")
        self.mem_speed_mt = None
        self.mem_type = None
        self.p_count = self.sampler.p_cores if self.sampler else 0
        self.e_count = self.sampler.e_cores if self.sampler else 0
        self.has_igpu = None
        # 限制原因：status = 正在触发，history = 触发过（含硬件 log 位）
        self.limit_raw = {"core": 0, "gfx": 0, "ring": 0}
        self.limit_status = {"core": 0, "gfx": 0, "ring": 0}
        self.limit_history = {"core": 0, "gfx": 0, "ring": 0}
        self.limit_counts = {"core": {}, "gfx": {}, "ring": {}}
        self.limit_last = {"core": {}, "gfx": {}, "ring": {}}
        self.limit_gfx_available = False
        self.limit_gfx_source = ""

        self._build_ui()
        self._detect_support()
        self._refresh_all()
        # 必须最后加载配置：_refresh_all 会回读硬件值覆盖输入框
        self._load_config()
        self._apply_topology()

        self.timer = QTimer(self)
        self.timer.setInterval(max(500, min(5000, self.cfg.get_int("UI", "interval", 1000))))
        self.timer.timeout.connect(self._tick)
        self.timer.start()
        # 电压页 FIVR 表格定时器启动时也用同一间隔
        voltage = getattr(self, "voltage", None)
        if voltage is not None and hasattr(voltage, "set_table_interval"):
            voltage.set_table_interval(self.timer.interval())

        # 锁频需要比界面刷新快得多，单独 250ms 保持
        self.lock_timer = QTimer(self)
        self.lock_timer.setInterval(250)
        self.lock_timer.timeout.connect(self._keep_lock)
        self.lock_timer.start()

        self._bridge = _Bridge()
        self._bridge.machine_ready.connect(self._on_machine)
        threading.Thread(target=self._load_machine, daemon=True).start()

        self.setWindowIcon(_app_icon())
        self._build_tray()
        self._set_page(page_index if 0 <= page_index < 9 else 0)

        if apply_on_start or self.cfg.get_bool("UI", "auto_apply", False):
            QTimer.singleShot(200, self._apply_all_from_config)
        if start_minimized or self.cfg.get_bool("UI", "auto_min", False):
            QTimer.singleShot(500, self._maybe_minimize)

        self.set_status(self.backend_note or f"就绪 · {self.backend.name if self.backend else '未连接驱动'}")
        if self.backend is None and self.cfg.get("UI", "backend", "auto").lower() in ("winring0", "pawnio"):
            QTimer.singleShot(600, self._show_backend_warning)
        _log(f"start driver={self.backend.name if self.backend else 'none'} note={self.backend_note}")

    # ---------- UI ----------

    def _build_ui(self):
        central = QWidget()
        central.setObjectName("content")
        self.setCentralWidget(central)
        root = QHBoxLayout(central)
        root.setContentsMargins(0, 0, 0, 0)
        root.setSpacing(0)

        # 左侧导航
        sidebar = QWidget()
        sidebar.setObjectName("sidebar")
        sidebar.setAttribute(Qt.WA_StyledBackground, True)
        sidebar.setFixedWidth(200)
        side = QVBoxLayout(sidebar)
        side.setContentsMargins(10, 16, 10, 10)
        side.setSpacing(2)

        logo_row = QHBoxLayout()
        logo_row.setContentsMargins(6, 0, 0, 0)
        logo_row.setSpacing(10)
        logo = QLabel()
        logo.setObjectName("appLogo")
        logo.setAlignment(Qt.AlignCenter)
        logo_size = 40
        logo.setFixedSize(logo_size, logo_size)
        # 从 512px 矢量源按 2x 设备像素比缩放，高 DPI 下边缘锐利不发虚
        logo_pix = QPixmap(theme._resource("CoVolt.png"))
        if not logo_pix.isNull():
            hidpi = QPixmap(logo_pix.size() * 2)
            hidpi.setDevicePixelRatio(2.0)
            hidpi.fill(Qt.transparent)
            pn = QPainter(hidpi)
            pn.setRenderHint(QPainter.Antialiasing, True)
            pn.setRenderHint(QPainter.SmoothPixmapTransform, True)
            pn.drawPixmap(0, 0, logo_pix)
            pn.end()
            logo.setPixmap(hidpi.scaled(
                logo_size * 2, logo_size * 2, Qt.KeepAspectRatio,
                Qt.SmoothTransformation))
        logo_row.addWidget(logo)
        brand = QVBoxLayout()
        brand.setSpacing(0)
        brand_title = QLabel("Co-Volt")
        brand_title.setObjectName("brand")
        brand_sub = QLabel("MSR 调校中心")
        brand_sub.setObjectName("brandSub")
        brand.addWidget(brand_title)
        brand.addWidget(brand_sub)
        logo_row.addLayout(brand)
        logo_row.addStretch(1)
        side.addLayout(logo_row)
        side.addSpacing(18)

        self._nav_group = QButtonGroup(self)
        self._nav_group.setExclusive(True)
        self._nav_buttons = []
        for i, text in enumerate(PAGE_TITLES):
            btn = NavButton(NAV_ICONS[i], text)
            self._nav_group.addButton(btn, i)
            self._nav_buttons.append(btn)
            side.addWidget(btn)
        self._nav_group.idClicked.connect(self._set_page)
        side.addStretch(1)
        version = QLabel("v1.0  ·  联合开发")
        version.setObjectName("muted")
        side.addWidget(version)
        authors = QLabel("矿场疾风\nDeepSeek-4.1F-1017\nTencent Hunyuan-Hy4-flash")
        authors.setObjectName("muted")
        authors.setToolTip("联合开发：矿场疾风 / DeepSeek-4.1F-1017 / Tencent Hunyuan-Hy4-flash")
        side.addWidget(authors)
        root.addWidget(sidebar)

        # 右侧内容
        right = QWidget()
        right_layout = QVBoxLayout(right)
        right_layout.setContentsMargins(0, 0, 0, 0)
        right_layout.setSpacing(0)

        header = QWidget()
        header.setFixedHeight(70)
        self._header = header  # 供 _set_elided 用 header 几何算稳定可用宽度
        head = QHBoxLayout(header)
        head.setContentsMargins(24, 8, 24, 6)
        head.setSpacing(8)
        titles = QVBoxLayout()
        titles.setSpacing(0)
        self._header_titles = titles  # 左侧标题区宽度，计算右侧信息可用宽度时要扣除
        self.header_title = QLabel("概览")
        self.header_title.setObjectName("pageTitle")
        self.header_sub = QLabel(PAGE_SUBS[0])
        self.header_sub.setObjectName("pageSub")
        titles.addWidget(self.header_title)
        titles.addWidget(self.header_sub)
        head.addLayout(titles)
        head.addStretch(1)
        right_info = QVBoxLayout()
        right_info.setSpacing(0)
        self.cpu_label = QLabel("CPU: --")
        self.cpu_label.setObjectName("muted")
        self.cpu_label.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        self.driver_label = QLabel("驱动: --")
        self.driver_label.setObjectName("muted")
        self.driver_label.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        # 低分辨率下长 CPU 名/驱动信息不能把 header 撑宽（否则整窗出现横向滚动条）：
        # 允许收缩，文字按可用宽度省略，全文放 tooltip。
        for _lbl in (self.cpu_label, self.driver_label):
            _lbl.setMinimumWidth(0)
            from PySide6.QtWidgets import QSizePolicy
            _lbl.setSizePolicy(QSizePolicy.Policy.Maximum, QSizePolicy.Policy.Preferred)
        right_info.addWidget(self.cpu_label)
        right_info.addWidget(self.driver_label)
        head.addLayout(right_info)
        right_layout.addWidget(header)

        self.stack = QStackedWidget()
        self.overview = OverviewPage(self)
        self.monitor = MonitorPage(self)
        self.voltage = VoltagePage(self)
        self.power = PowerPage(self)
        self.vf = VfPage(self)
        self.glossary = GlossaryPage(self)
        self.machine_page = MachinePage(self)
        self.hardware = HardwarePage(self)
        self.settings = SettingsPage(self)
        for page in (self.overview, self.monitor, self.voltage, self.power,
                     self.vf, self.glossary, self.machine_page, self.hardware, self.settings):
            self.stack.addWidget(self._scrollable(page))
        self._ensure_button_tips()
        right_layout.addWidget(self.stack, 1)

        self.status = QLabel("就绪")
        self.status.setObjectName("status")
        self.status.setFixedHeight(28)
        self.status.setContentsMargins(24, 0, 24, 0)
        self.status.setAlignment(Qt.AlignLeft | Qt.AlignVCenter)
        right_layout.addWidget(self.status)
        root.addWidget(right, 1)

        self._set_elided(self.cpu_label, "CPU: " + self.cpu_name)
        self._update_driver_label()
        if self.backend is None:
            self.set_status("驱动初始化失败：" + self.backend_note)
        if self.backend_note:
            self.driver_label.setToolTip(self.backend_note)
        # 滚轮不允许把焦点给输入框/下拉框（否则会选中文本）
        harden_wheel_focus(self)
        # 下拉框弹出层改成无边框，交给 QSS 画圆角
        polish_combo_popups(self)

    def _io_state_text(self):
        if self.io is None:
            return "未启用"
        return "InpOutX64" if self.io.is_open() else "不可用"

    def _read_bclk(self):
        """从 MCHBAR 0x5F60 读实测外频（KHz，如 99800 → 99.8MHz）。

        使用已运行中的 InpOutX64 驱动做一次物理内存读取；驱动未运行则回退 100MHz。
        """
        if self._bclk_mhz is not None:
            return self._bclk_mhz
        if self.cfg.get_bool("UI", "ace_safe", False):
            return None
        io = self.io
        if io is None and self._bclk_io is None:
            now = time.time()
            if now < self._bclk_retry_at:
                return None
            self._bclk_retry_at = now + 60
            code, out = _sc("query", "inpoutx64")
            if code != 0 or "RUNNING" not in out.upper():
                return None
            self._bclk_io = InpOut()
            io = self._bclk_io
        if io is None or not io.is_open():
            return None
        try:
            khz = io.read_physical_dword(0xFEDC0000 + 0x5F60) & 0xFFFFFFFF
        except Exception:
            return None
        mhz = khz / 1000.0
        if 80.0 <= mhz <= 120.0:
            self._bclk_mhz = mhz
            return mhz
        return None

    def _set_elided(self, label, text):
        """设置文字：按 header 可用宽度省略，全文放 tooltip。

        可用宽度用 header 几何算（总宽 - 标题区 - 左右边距 - 间距），不取
        label.width()——label 是 Maximum 策略，宽度随文本收缩，用它当 avail
        会“越省略越窄”锁死：一旦截成 MSR: C...，窗口再变宽也恢复不回来。
        """
        label.setProperty("fullText", text)
        label.setToolTip(text)
        fm = QFontMetrics(label.font())
        header = getattr(self, "_header", None)
        titles = getattr(self, "_header_titles", None)
        avail = 0
        if header is not None and header.width() > 0:
            # head.setContentsMargins(24,8,24,6) + setSpacing(8)
            titles_w = titles.sizeHint().width() if titles is not None else 0
            avail = header.width() - 24 - 24 - 8 - titles_w
        if avail <= 0:
            avail = max(60, label.width() if label.width() > 0 else 300)
        label.setText(fm.elidedText(text, Qt.ElideRight, avail))

    def _update_driver_label(self):
        msr = self.backend.name if self.backend else "未连接"
        self._set_elided(self.driver_label, f"MSR: {msr}  ·  IO: {self._io_state_text()}")
        if self.backend is None:
            self.driver_label.setStyleSheet(f"color:{theme.RED};")
        else:
            self.driver_label.setStyleSheet("")

    def set_inpout_enabled(self, enabled: bool):
        """InpOutX64 是可选组件，默认不加载。"""
        self.cfg.set("UI", "inpout", bool(enabled))
        if enabled:
            if self.io is None:
                self.io = InpOut()
            else:
                self.io.reload()
        else:
            self.io = None
            # MMIO 读写依赖 InpOutX64：关闭驱动时同步关闭 MMIO 实验写入开关，
            # 否则开关仍显示开启、但读不到数据（状态栏提示"未启用"），状态不一致。
            mmio_sw = getattr(self.power, "mmio_exp_switch", None)
            if mmio_sw is not None and mmio_sw.isChecked():
                mmio_sw.blockSignals(True)
                mmio_sw.setChecked(False)
                mmio_sw.blockSignals(False)
                self.power._set_mmio_edit_enabled(False)
                # 同步持久化，避免下次启动又恢复成开启
                try:
                    self.cfg.set("UI", "mmio_exp", False)
                except Exception:
                    pass
        self._update_driver_label()
        self.hardware.refresh()
        self.power.refresh_mmio()
        self.set_status("InpOutX64 已启用" if enabled else "InpOutX64 已关闭")

    def set_ace_safe(self, enabled: bool):
        """ACE 兼容模式：不加载任何驱动，重启后生效。"""
        self.cfg.set("UI", "ace_safe", bool(enabled))
        self.set_status(
            "ACE 兼容模式已开启：重启 Co-Volt 后不加载驱动" if enabled
            else "ACE 兼容模式已关闭：重启 Co-Volt 后恢复驱动")

    @staticmethod
    def _scrollable(page):
        """页面放进滚动容器，小分辨率 / 高缩放时不会挤压重叠。

        只允许纵向滚动：页面内容应自适应窗口宽度（各字段已做省略），
        不允许出现横向滚动条——低分辨率下内容撑宽会裁掉右侧文字（如网卡）。
        """
        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QScrollArea.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        scroll.setStyleSheet(
            "QScrollArea{background:transparent;border:none;}"
            "QScrollArea > QWidget > QWidget{background:transparent;}")
        # 关键：让页面宽度完全由视口决定，忽略页面自身 sizeHint。
        # 否则内部 Card/表格的 sizeHint 会把 widget 撑宽、裁掉右侧内容。
        # 用 Ignored 策略（而非 setFixedWidth 锁死）——锁死会在启动早期
        # 视口未就绪时锁成错误宽度且无法恢复（最大化还原后才正常）。
        page.setMinimumWidth(0)
        from PySide6.QtWidgets import QSizePolicy
        page.setSizePolicy(QSizePolicy.Policy.Ignored, QSizePolicy.Policy.Preferred)
        scroll.setWidget(page)
        return scroll

    def _set_page(self, index):
        if index < 0 or index >= self.stack.count():
            return
        self.stack.setCurrentIndex(index)
        self.header_title.setText(PAGE_TITLES[index])
        self.header_sub.setText(PAGE_SUBS[index])
        btn = self._nav_group.button(index)
        if btn and not btn.isChecked():
            btn.setChecked(True)
        if index == 0:
            self.overview.update_hardware()  # 切回概览页立即刷新 ACE 状态
            self._tick()
            if self.backend is not None:
                self.overview.update_power()
                self.overview.update_voltage()
        elif index == 1:
            self._tick()
        elif index == 2:
            self.voltage.refresh()
        elif index == 3:
            self.power.refresh()
        elif index == 4:
            self.vf.refresh()
        elif index == 7:
            self.hardware.refresh()

    # ---------- 配置 / 支持性 ----------

    def _load_config(self):
        self.voltage.load_config()
        self.power.load_config()
        self.vf.load_config()
        self.settings.load_config()

    def _apply_topology(self):
        """按实际 P/E 核数量与有无核显调整界面。"""
        e_count = self.e_count if self.sampler else 0
        p_count = self.p_count if self.sampler else 0
        self.power.set_core_counts(max(1, p_count or 1), e_count)
        self.overview.set_ecore_visible(e_count > 0)
        self.voltage.set_domains(self.has_igpu is not False, e_count > 0)
        self.vf.set_has_ecore(e_count > 0)

    def _apply_generation_ui(self):
        """按代际/能力隐藏整个卡片或控件，而不是只置灰。"""
        self.power.apply_support()
        self.vf.apply_support()
        # 不支持 V/F Point 时连导航项一起隐藏（用户要求），并避免在隐藏页停留
        vf_supported = bool(self.support.get("vf", False))
        if 4 < len(self._nav_buttons):
            self._nav_buttons[4].setVisible(vf_supported)
        if not vf_supported and self.stack.currentIndex() == 4:
            self._set_page(0)
        fivr = self.support.get("fivr", msr.supports_fivr(self.cpu_gen, self.cpu_arch))
        self.voltage.set_fivr_supported(fivr)
        self.overview.set_fivr_visible(fivr)
        self.monitor.set_supported(getattr(self, "cpu_arch", "") != "amd")

    def _detect_support(self):
        b = self.backend
        s = self.support
        if b is None or getattr(self, "cpu_arch", "") == "amd":
            s.update({k: False for k in (
                "switches", "hwp", "hwp_readable", "epb", "write_ratio", "write_ring",
                "write_prochot", "write_pl4", "write_ecore", "icc", "vf", "tj_writable",
                "ringbin_writable", "read_pl", "read_pl4", "read_ratio", "read_ring",
                "limit_readable", "fivr")})
            s["vr_topo"] = 0
            s["ringbin_state"] = False
            s["tj_state"] = 100
            return

        s["switches"] = b.read(msr.MSR_POWER_CTL) is not None
        # HWP 能力按平台判断：PawnIO 模块读不到 0x774 不代表平台没有 HWP，
        # 否则界面会退回“Multiplier (PERF_CTL)”这一老平台控件
        s["hwp_readable"] = b.read(msr.MSR_HWP_REQUEST) is not None
        s["hwp"] = s["hwp_readable"] or msr.supports_hwp(
            self.cpu_gen, getattr(self, "cpu_arch", ""))
        s["epb"] = b.read(msr.MSR_ENERGY_PERF_BIAS) is not None
        s["read_pl"] = b.read(msr.MSR_PKG_POWER_LIMIT) is not None
        s["fivr"] = any(msr.read_fivr_info(b, i) is not None for i in range(6))
        s["read_ratio"] = b.read(msr.MSR_TURBO_RATIO) is not None
        # 限制原因寄存器（CORE_LIMIT_REASONS）：PawnIO 模块不放行 0x64F
        core_limit, _gfx_limit, _ring_limit = msr.limit_msrs(
            self.cpu_gen, getattr(self, "cpu_arch", ""))
        s["limit_readable"] = bool(core_limit) and b.read(core_limit) is not None
        s["read_ring"] = b.read(msr.MSR_RING_RATIO) is not None
        s["write_ratio"] = _probe_write(b, msr.MSR_TURBO_RATIO)
        s["write_ring"] = _probe_write(b, msr.MSR_RING_RATIO)
        s["write_prochot"] = _probe_write(b, msr.MSR_TEMP_TARGET)
        pl4 = msr.read_pl4(b)
        s["read_pl4"] = pl4.supported
        # 1-3 代没有公开的 PL4（MSR 0x601）语义，避免误写
        if getattr(self, "cpu_arch", "") in ("nehalem", "sandybridge", "ivybridge"):
            s["read_pl4"] = False
            pl4.supported = False
        s["write_pl4"] = pl4.supported and _probe_write(b, msr.MSR_PL4_CONTROL)
        s["write_ecore"] = _probe_write(b, msr.MSR_ECORE_RATIO)
        topo = msr.read_vr_topology(b)
        s["icc"] = topo is not None
        s["vr_topo"] = topo or 0
        s["vf"] = len(msr.read_vf_points(b, 0)) > 0
        s["tj_writable"], s["tj_state"] = msr.probe_tjmax_writable(b)
        s["ringbin_writable"], s["ringbin_state"] = msr.probe_ring_down_bin_writable(b)

        self._apply_generation_ui()
        _log("support " + repr(s))

    def _refresh_all(self):
        self.overview.update_hardware()
        if self.backend is None:
            return
        # PL 时间窗诊断：记录原始 MSR 值，便于核对解码是否正确
        try:
            raw_unit = self.backend.read(msr.MSR_RAPL_UNIT)
            raw_pl = self.backend.read(msr.MSR_PKG_POWER_LIMIT)
            if raw_unit is not None and raw_pl is not None:
                _pu, tu = msr._read_units(self.backend)
                _log(f"PL diag: RAPL_UNIT=0x{raw_unit:016X} time_unit={tu:.9f}s "
                     f"PKG_LIMIT=0x{raw_pl:016X} "
                     f"f1=0x{(raw_pl>>17)&0x7F:02X} f2=0x{(raw_pl>>49)&0x7F:02X} "
                     f"tau1={msr._decode_time_window((raw_pl>>17)&0x7F, tu)}s "
                     f"tau2={msr._decode_time_window((raw_pl>>49)&0x7F, tu)}s")
        except Exception:
            pass
        # MMIO RAPL 诊断（需 InpOut）
        try:
            io = self.io
            if io is not None and io.is_open():
                mpl = msr.read_mmio_power_limit(io, self.backend)
                if mpl:
                    _log(f"MMIO diag: PL1={mpl.pl1:.1f}W PL2={mpl.pl2:.1f}W "
                         f"tau1={mpl.tau1:.2f}s tau2={mpl.tau2:.2f}s locked={mpl.locked}")
                else:
                    _log("MMIO diag: read failed")
            else:
                _log("MMIO diag: InpOut not enabled")
        except Exception:
            pass
        self.overview.update_power()
        self.overview.update_voltage()
        self.power.refresh()
        self.vf.refresh()
        self.hardware.refresh()
        self.voltage.refresh()

    # ---------- 定时采样 ----------

    def _tick(self):
        if not self.sampler:
            return
        try:
            self._keep_hwp()
            # 概览页 / CPU 监测页不可见时停止整核采样，只读限制原因寄存器保持后台记录
            overview_visible = self.overview.isVisible() and not self.isMinimized()
            monitor_visible = self.monitor.isVisible() and not self.isMinimized()
            logging = self.settings.log.isChecked()
            if not overview_visible and not monitor_visible and not logging:
                self._track_limit_reasons()
                return
            sample = self.sampler.next()
            self._track_limit_reasons(sample)
            sample.limit_history = self.limit_history["core"]
            if self.has_ecores is None:
                self.has_ecores = self.e_count > 0
                self.overview.set_ecore_visible(self.has_ecores)
                self.power.set_ecore_visible(self.has_ecores)
            if overview_visible:
                self.overview.update_sample(sample)
            if monitor_visible:
                self.monitor.update_sample(sample)
                self.monitor.update_limits()
            self._tick_count += 1
            # ACE 状态单独高频刷新：开机阶段 ACE 进程可能晚于本程序启动，
            # 概览页若跟着 %8 的慢节奏刷新，会出现“设置页已显示运行中、概览页
            # 仍是未运行”的滞后。这里只更新一行文本（走 is_ace_running 缓存），
            # 不读 MSR，开销很小。
            if overview_visible:
                self.overview.update_hardware()  # 概览页刷新 ACE 状态（走缓存）
            if self._tick_count % 4 == 0 and overview_visible:
                self.overview.update_voltage()
                self.overview.update_power()
            if logging:
                self._write_log(sample)
        except Exception as exc:
            self.set_status(f"刷新失败: {exc}")

    def _keep_hwp(self, force=False):
        """持续保持 HWP：普通模式 1 秒；锁频模式由 250ms 定时器负责。"""
        if not self.support.get("hwp") or not self.power.hwp_en.isChecked():
            return
        # 通道读不到 HWP 寄存器（典型是 PawnIO 模块限制）：写了也验不了，直接跳过
        if not self.support.get("hwp_readable", True):
            return
        lock = self.power.hwp_lock.isChecked()
        if lock and not force:
            return
        if not (self.power.keep_epp.isChecked() or self.power.keep_hwp.isChecked()
                or lock):
            return
        if not force and time.time() - self._last_epp_apply < 1.0:
            return
        failed, mismatches = self.power.keep_hwp_alive()
        self._last_epp_apply = time.time()
        p_cores = set(self.sampler.p_indices if self.sampler else [])
        bad = {}
        for cpu in failed:
            bad[cpu] = "写入失败"
        e_overrides = []
        for item in mismatches:
            cpu = item["cpu"]
            if cpu == "包级" or cpu in p_cores:
                got = item["got"]
                bad[cpu] = (f"期望 {item['want']}，实际 "
                            f"{got['min']}/{got['max']}/{got['desired']}")
            else:
                e_overrides.append(cpu)
        # E 核被系统（Thread Director）持续改写属正常，只低频记日志，不刷状态栏
        now = time.time()
        for cpu in e_overrides:
            if now - self._hwp_e_log.get(cpu, 0) > 60:
                self._hwp_e_log[cpu] = now
                _log(f"hwp e-core override cpu={cpu}")
        for cpu in list(self._hwp_bad_ticks):
            if cpu not in bad:
                self._hwp_bad_ticks.pop(cpu, None)
        for cpu, why in bad.items():
            count = self._hwp_bad_ticks.get(cpu, (0, why))[0] + 1
            self._hwp_bad_ticks[cpu] = (count, why)
        persistent = {c: v for c, v in self._hwp_bad_ticks.items() if v[0] >= 3}
        if persistent and not self._hwp_keep_warned:
            self._hwp_keep_warned = True
            cores = sorted(persistent, key=str)[:8]
            detail = persistent[cores[0]][1]
            more = "" if len(persistent) <= 8 else f" 等 {len(persistent)} 个"
            self.set_status(f"HWP 保持失败：核心 {'、'.join(map(str, cores))}{more}"
                            f"（{detail}）")
            _log("hwp keep bad " + repr({c: v for c, v in persistent.items()}))
        elif not persistent:
            if self._hwp_keep_warned:
                self._hwp_good_ticks += 1
                if self._hwp_good_ticks >= 5:
                    self._hwp_keep_warned = False
                    self._hwp_good_ticks = 0
                    self.set_status("HWP 保持已恢复")
            else:
                self._hwp_good_ticks = 0

    def _keep_lock(self):
        """锁频专用 250ms 保持：Windows 改写很快，1 秒节拍压不住。"""
        if not (self.support.get("hwp") and self.power.hwp_en.isChecked()
                and self.power.hwp_lock.isChecked()):
            return
        self._keep_hwp(force=True)

    def _track_limit_reasons(self, sample=None):
        """status 位 = 正在触发；history = status + 硬件 log 位（触发过）。

        sample 为 None 时只读限制原因寄存器（页面不可见时的轻量模式）。
        """
        if self.backend is None:
            return
        core_msr, gfx_msr, ring_msr = msr.limit_msrs(self.cpu_gen, self.cpu_arch)
        for key, addr in (("core", core_msr), ("ring", ring_msr)):
            if not addr:
                continue
            if sample is not None:
                raw = sample.limit_reasons if key == "core" else sample.ring_limit_reasons
            else:
                raw = self.backend.read(addr)
                if raw is None:
                    continue
            self.limit_raw[key] = raw
            if raw >> 32:
                # 部分平台 0x64E 不是有效的限制原因寄存器
                self.limit_status[key] = 0
                self.limit_history[key] = 0
                continue
            prev = self.limit_status.get(key, 0)
            status = msr.limit_status(raw)
            self._count_limit_bits(key, prev, status)
            self.limit_status[key] = status
            self.limit_history[key] |= status | msr.limit_log(raw)
        if gfx_msr:
            self._update_gfx()

    def _update_gfx(self):
        if self.has_igpu is False:
            self.limit_gfx_available = False
            self.limit_gfx_source = ""
            self.limit_status["gfx"] = 0
            self.limit_history["gfx"] = 0
            return
        info = msr.read_gpu_limit_reasons(self.backend, self.cpu_gen, self.cpu_arch)
        if info is None:
            self.limit_gfx_available = False
            self.limit_gfx_source = ""
            self.limit_status["gfx"] = 0
            self.limit_history["gfx"] = 0
            return
        value, source = info
        self.limit_raw["gfx"] = value
        self.limit_gfx_available = True
        self.limit_gfx_source = source
        prev = self.limit_status.get("gfx", 0)
        status = msr.limit_status(value)
        self._count_limit_bits("gfx", prev, status)
        self.limit_status["gfx"] = status
        self.limit_history["gfx"] |= status | msr.limit_log(value)

    def _count_limit_bits(self, key, prev, status):
        """限制原因从“未触发”变为“触发”时累计次数和时间，供 CPU 监测页统计。"""
        new_bits = status & ~prev
        if not new_bits:
            return
        counts = self.limit_counts.setdefault(key, {})
        stamps = self.limit_last.setdefault(key, {})
        stamp = time.strftime("%H:%M:%S")
        for bit in range(15):
            if (new_bits >> bit) & 1:
                counts[bit] = counts.get(bit, 0) + 1
                stamps[bit] = stamp

    def reset_limit_counts(self):
        for domain in (self.limit_counts, self.limit_last):
            for key in domain:
                domain[key].clear()

    def reset_limit_history(self):
        """清除“触发过”记录：清空内存历史，并把硬件 log 位写 0 清除。"""
        for key in self.limit_history:
            self.limit_history[key] = 0
        if self.backend is None:
            return
        core_msr, gfx_msr, ring_msr = msr.limit_msrs(self.cpu_gen, self.cpu_arch)
        for addr in (core_msr, gfx_msr, ring_msr):
            if not addr:
                continue
            raw = self.backend.read(addr)
            if raw is None or raw >> 32:
                continue
            self.backend.write(addr, raw & ~msr.LIMIT_LOG_MASK)

    def _write_log(self, sample):
        try:
            if not sample.cores:
                return
            max_p = max((c.mhz for c in sample.cores if c.is_p), default=0)
            max_e = max((c.mhz for c in sample.cores if not c.is_p), default=0)
            pl = msr.read_power_limit(self.backend)
            path = os.path.join(os.path.dirname(self.cfg.path), f"Co-Volt-log-{datetime.now():%Y%m%d}.csv")
            new_file = not os.path.exists(path)
            with open(path, "a", encoding="utf-8") as fh:
                if new_file:
                    fh.write("time,pkg_w,volt_v,pkg_temp,pl1,pl2,maxP_mhz,maxE_mhz\n")
                fh.write(f"{datetime.now():%Y-%m-%d %H:%M:%S},{sample.pkg_power_w:.1f},"
                         f"{sample.voltage_v:.3f},{sample.pkg_temp_c},"
                         f"{pl.pl1 if pl else 0:.1f},{pl.pl2 if pl else 0:.1f},"
                         f"{max_p:.0f},{max_e:.0f}\n")
        except OSError:
            pass

    def set_interval(self, value):
        """统一刷新间隔：主采样定时器 + 电压页一览表格定时器都跟随。"""
        value = int(value)
        if hasattr(self, "timer"):
            self.timer.setInterval(value)
        # 电压页 FIVR 一览表格原本固定 1000ms，不跟随设置，导致改间隔后看起来"不生效"
        voltage = getattr(self, "voltage", None)
        if voltage is not None and hasattr(voltage, "set_table_interval"):
            voltage.set_table_interval(value)

    # ---------- 机器信息 ----------

    def _load_machine(self):
        data = machine.collect()
        try:
            self._bridge.machine_ready.emit(data)
        except RuntimeError:
            pass

    def _on_machine(self, data):
        if not data:
            return
        self.mem_speed_mt = data.get("mem_speed") or None
        self.mem_type = data.get("mem_type") or None
        self.overview.update_machine(data)
        self.machine_page.update_machine(data)
        cpu = data.get("cpu", "")
        if cpu:
            self.cpu_name = cpu
            self._set_elided(self.cpu_label, "CPU: " + cpu)
            # 名称识别失败时用 CPUID 兜底（避免改名后功能降级）
            self.cpu_arch, gen, _arch_label, _src = machine.detect_arch(cpu)
            self.cpu_gen = gen if gen is not None else 0
            if self.sampler:
                self.sampler.generation = self.cpu_gen
                self.sampler.arch = self.cpu_arch
            self._apply_generation_ui()
            gpu_text = (data.get("gpu") or "").lower()
            if gpu_text:
                self.has_igpu = "intel" in gpu_text and any(
                    key in gpu_text for key in ("graphics", "uhd", "iris"))
                self._apply_topology()

    # ---------- 动作 ----------

    def show_limit_reasons(self):
        dlg = LimitReasonsDialog(self, self.cpu_name, self)
        dlg.exec()

    def _show_backend_warning(self):
        QMessageBox.warning(self, "数据通道不可用", self.backend_note or "驱动未连接")

    def _apply_all_from_config(self, retry=True):
        if self.backend is None:
            _log("apply skipped: backend none")
            if retry:
                QTimer.singleShot(3000, lambda: self._apply_all_from_config(False))
            return
        try:
            self.voltage.apply(True)
            self.power.apply_all(True)
            self.vf.apply(True)
        except Exception as exc:
            _log(f"apply error: {exc}")
            self.set_status(f"自动应用失败: {exc}")
            return
        detail = ""
        try:
            pl = msr.read_power_limit(self.backend)
            uv = msr.read_fivr_info(self.backend, 0)
            if pl:
                detail = f"PL1={pl.pl1:.0f}W PL2={pl.pl2:.0f}W"
            if uv:
                detail += f" UV0={uv.offset_mv}mV"
        except Exception:
            pass
        nopl = self.power.no_pl.isChecked()
        _log(f"apply done nopl={nopl} {detail}")
        self.set_status("已按配置自动应用" + ("（PL 被“不控制 PL”跳过）" if nopl else ""))

    def autostart_args(self, profile: str) -> str:
        args = "--apply --minimized"
        if profile:
            args += f' --profile "{profile}"'
        return args

    def switch_profile(self, name: str):
        """立即切换配置文件并重新加载界面。"""
        self.profile_name = name or ""
        self.cfg = Config(profile_path(name)) if name else Config()
        self._detect_support()
        self._refresh_all()
        # _refresh_all 会回读硬件值，配置必须最后覆盖
        self._load_config()
        self.settings._reload_profile_lists()
        self.setWindowTitle("Co-Volt - Intel MSR 调校面板" + (f" · {name}" if name else ""))
        self.set_status(f"已加载配置文件: {name}" if name else "已加载默认配置")

    def apply_all_and_unload(self):
        """应用全部设置后立即卸载驱动：设置留在硬件寄存器里，ACE 看不到任何驱动。"""
        if self.backend is not None:
            self._apply_all_from_config()
            try:
                self.backend.close()
            except Exception:
                pass
            self.backend = None
            self.sampler = None
        ok, out = remove_driver_service()
        self._update_driver_label()
        if ok:
            self.set_status("已应用设置并卸载驱动：设置仍然生效，可安全启动游戏；玩完重启 Co-Volt 恢复读取")
        else:
            self.set_status(f"设置已应用，但卸载驱动失败：{out}")

    def stop_driver_and_quit(self):
        """停止并移除 Co-Volt 驱动后完全退出（任务栏右键 / 托盘菜单用）。"""
        if self.backend is not None:
            try:
                self.backend.close()
            except Exception:
                pass
            self.backend = None
            self.sampler = None
        ok, out = remove_driver_service()
        self._update_driver_label()
        if ok:
            self.set_status("已停止并移除 Co-Volt 驱动，正在退出")
        else:
            self.set_status(f"移除驱动失败，正在退出: {out}")
        self._quit()

    def handle_instance_command(self, command):
        """第二个实例转发过来的指令：重复启动的唤醒，或任务栏菜单的卸载动作。"""
        _log(f"external command: {command}")
        if command == "show":
            self._show_from_tray()
            return
        self._show_from_tray()
        if command == "stop-driver":
            self.stop_driver_and_quit()
        elif command == "apply-unload":
            self.apply_all_and_unload()
            self._quit()

    def _tray_toast(self, text):
        if self.cfg.get_bool("UI", "no_toast", False):
            return
        if self.tray.isVisible():
            self.tray.showMessage("Co-Volt", text, QSystemTrayIcon.Information, 1500)

    def _maybe_minimize(self):
        if self.settings.tray.isChecked() and self.tray.isVisible():
            self.hide()
            self._tray_toast("已最小化到托盘")

    def launch_command(self):
        if getattr(sys, "frozen", False):
            return f'"{sys.executable}"'
        exe = sys.executable
        pythonw = os.path.join(os.path.dirname(exe), "pythonw.exe")
        if os.path.exists(pythonw):
            exe = pythonw
        return f'"{exe}" "{os.path.abspath(sys.argv[0])}"'

    # ---------- 窗口几何持久化 ----------

    def _restore_geometry(self):
        """恢复上次退出时的窗口位置/尺寸/最大化状态。成功返回 True。

        几何与电压/功耗参数共用 self.cfg（同一 Config 实例），避免多实例各自
        持有 ConfigParser 时互相覆盖写盘。
        """
        try:
            raw = self.cfg.get("Window", "geometry", "")
            if not raw:
                return False
            ba = QByteArray.fromHex(raw.encode("ascii"))
            if ba.isEmpty() or not self.restoreGeometry(ba):
                return False
            # 配置可能来自分辨率更小的机器，恢复到当前屏幕后校验最小尺寸
            if self.width() < 960 or self.height() < 560:
                return False
            return True
        except Exception:
            return False

    def _save_geometry(self):
        """退出时保存窗口几何。"""
        try:
            hex_str = bytes(self.saveGeometry().toHex()).decode("ascii")
            self.cfg.set("Window", "geometry", hex_str)
        except Exception:
            pass

    # ---------- 托盘 / 关闭 ----------

    def showEvent(self, event):
        super().showEvent(event)
        # 只在首次显示时调整大小并居中；最小化恢复/最大化切换时不能再改几何，
        # 否则会把最大化状态顶掉或让窗口跳回屏幕中央
        if self._window_placed:
            return
        self._window_placed = True
        # 已从配置恢复上次的几何：尊重用户摆放的位置/尺寸，不再强制居中或改大小
        if getattr(self, "_geometry_restored", False):
            return
        screen = self.screen().availableGeometry()
        width = max(920, min(self.width(), screen.width() - 40))
        height = max(540, min(self.height(), screen.height() - 40))
        if width != self.width() or height != self.height():
            self.resize(width, height)
        geo = self.frameGeometry()
        geo.moveCenter(screen.center())
        self.move(geo.topLeft())

    def _build_tray(self):
        self.tray = QSystemTrayIcon(_app_icon(), self)
        self.tray.setToolTip("Co-Volt")
        menu = RoundedMenu(self)
        show_action = QAction("显示", self)
        show_action.triggered.connect(self._show_from_tray)
        quit_action = QAction("退出", self)
        quit_action.triggered.connect(self._quit)
        menu.addAction(show_action)
        menu.addSeparator()
        unload_action = QAction("停止并移除 Co-Volt 驱动", self)
        unload_action.triggered.connect(self.stop_driver_and_quit)
        menu.addAction(unload_action)
        apply_unload_action = QAction("应用全部并卸载驱动", self)
        apply_unload_action.triggered.connect(self._apply_and_unload)
        menu.addAction(apply_unload_action)
        menu.addSeparator()
        menu.addAction(quit_action)
        self.tray.setContextMenu(menu)
        self.tray.activated.connect(self._tray_activated)
        self.tray.show()

    def _tray_activated(self, reason):
        if reason in (QSystemTrayIcon.DoubleClick, QSystemTrayIcon.Trigger):
            self._show_from_tray()

    def _show_from_tray(self):
        # 保留最大化 / 正常状态，不要一律 showNormal
        if self.isMinimized():
            self.showNormal()
        else:
            self.show()
        self.raise_()
        self.activateWindow()

    def _apply_and_unload(self):
        self.apply_all_and_unload()
        self._quit()

    @staticmethod
    def _spawn_env():
        """给新进程用的干净环境：清掉 PyInstaller onefile 父进程遗留的变量。

        onefile 下子进程若继承 _PYI_APPLICATION_HOME_DIR / _PYI_ARCHIVE_FILE /
        _PYI_PARENT_PROCESS_LEVEL 等变量，会误认自己是同一 onefile 的子进程，
        复用父进程的 _MEI 临时目录；父进程退出删目录后，子进程找不到 Qt 插件，
        同时弹出"Failed to remove temporary directory"。清掉后新进程会重新解压
        到自己的独立临时目录，两个报错都消失。
        """
        env = os.environ.copy()
        for key in tuple(env):
            if key.startswith("_PYI_") or key == "_MEIPASS2":
                env.pop(key, None)
        return env

    def restart(self):
        """重启 Co-Volt：拉起一个新实例后退出当前进程（用于切换 MSR 通道）。"""
        try:
            if getattr(sys, "frozen", False):
                args = [sys.executable]
            else:
                args = [sys.executable, os.path.abspath(sys.argv[0])]
            # 先落盘配置，确保新实例读到刚切换的通道
            self.power.save_config()
            self.voltage.save_config()
            subprocess.Popen(args, cwd=os.getcwd(), env=self._spawn_env(),
                             creationflags=getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0))
        except Exception as exc:
            _log(f"restart failed: {exc}")
            self.set_status(f"重启失败: {exc}")
            return
        self._quitting = True
        # 不再恢复电源计划/卸载驱动：通道切换后新实例会重新加载驱动
        self.close()
        QApplication.quit()

    def _quit(self):
        self._quitting = True
        self.close()
        QApplication.quit()

    def closeEvent(self, event):
        if not self._quitting and self.settings.tray.isChecked() and self.tray.isVisible():
            event.ignore()
            self.hide()
            self._tray_toast("已最小化到托盘，右键托盘图标可退出")
            return
        self._shutdown()
        super().closeEvent(event)

    def _shutdown(self):
        # 退出时把锁频改过的电源计划恢复原值
        try:
            self.power.restore_power_plan()
        except Exception:
            pass
        # 退出前把界面上的所有参数落盘（当前通道写不了的项会自动跳过）
        try:
            self.voltage.save_config()
            self.power.save_config()
        except Exception:
            pass
        # 保存窗口几何（位置/尺寸/最大化状态），下次启动恢复
        self._save_geometry()
        if getattr(self, "timer", None):
            self.timer.stop()
        if getattr(self, "tray", None):
            self.tray.hide()
        if self.backend:
            self.backend.close()
            self.backend = None
        _log("exit")

    def resizeEvent(self, event):
        """窗口缩放时：重算 header 省略。

        页面宽度由 _scrollable 里的 Ignored sizePolicy 自动跟随视口，
        无需手动锁宽——避免启动早期视口未就绪锁成错误宽度的时序 bug。
        """
        super().resizeEvent(event)
        for lbl in (getattr(self, "cpu_label", None), getattr(self, "driver_label", None)):
            if lbl is None:
                continue
            full = lbl.property("fullText")
            if full:
                self._set_elided(lbl, str(full))

    def set_status(self, text):
        self.status.setText(f"[{time.strftime('%H:%M:%S')}] {text}")

    # 按钮悬浮说明：只给尚未设置 tooltip 的按钮补上，不覆盖已有的详细说明。
    # 按按钮文本匹配，同名按钮（如多个“读取”）共用同一句通用解释。
    _BUTTON_TIPS = {
        "限制原因窗口": "查看 CORE / 显卡 / Ring 各限制原因寄存器，可清除历史触发位",
        "刷新当前值": "从硬件重新读取当前电压偏移，刷新“当前”列（不改变目标值）",
        "应用偏移": "把各电压域的目标偏移写入硬件并回读校验，失败自动回滚",
        "全部归零": "把所有电压域的目标偏移设为 0 mV 并立即应用",
        "读取全部": "从硬件重新读取本页全部参数（功耗墙 / 倍频 / HWP / 开关 / IccMax）",
        "应用 PL1": "把 PL1 功耗墙与时间窗写入 MSR 0x610；BIOS 锁定时会被拒绝",
        "应用 PL2": "把 PL2 功耗墙与时间窗写入 MSR 0x610；BIOS 锁定时会被拒绝",
        "应用 PL4": "把 PL4 峰值功耗写入 MSR 0x601；不支持的平台会提示",
        "读取 PL": "从硬件重新读取 PL1 / PL2 / Tau 与 PL4",
        "应用功耗墙": "把 PL1、PL2、时间窗与启用状态一次性写入 MSR 0x610",
        "应用 P 核睿频": "把各核心数档位的 P 核倍频写入 MSR 0x1AD/0x1AE",
        "应用全核同频": "把全部 P 核档位统一设为“全核同频”输入框的值并写入",
        "应用 Ring 倍频": "把 Ring 最小/最大倍频写入 MSR 0x620",
        "读取倍频": "从硬件重新读取倍频表（P 核 / E 核 / Ring）",
        "恢复默认": "把倍频恢复为启动时读到的硬件默认值（需再点应用才写入）",
        "应用 Ring Bin": "设置 Ring Down Bin（降低 Ring 倍频以稳定缓存电压）",
        "读取": "从硬件重新读取当前值",
        "应用倍频": "把当前的倍频设置写入硬件并回读校验",
        "应用 EPB": "把能源性能偏置（EPB）写入 MSR 0x1B0",
        "应用": "把当前设置写入硬件并回读校验",
        "读取开关": "从硬件重新读取状态开关（C1E / SpeedStep / PROCHOT 等）",
        "应用开关": "把状态开关设置写入硬件",
        "应用 TjMax": "把温度墙 TjMax 写入 MSR 0x1A2；只读平台会自动标注",
        "应用 IccMax": "把各电压域 IccMax 电流限制写入 OC Mailbox",
        "读取 V/F 点": "从硬件重新读取当前电压域的 V/F 点偏移",
        "应用全部偏移": "把表格里所有 V/F 点的新偏移写入硬件并回读校验",
        "重新检测": "重新采集 CPU 拓扑、主板、BIOS 等硬件信息",
        "写入端口": "通过 InpOutX64 向指定 I/O 端口写入数据",
        "读取范围": "读取一段 I/O 端口范围的值",
        "读取 DWord": "读取指定 I/O 端口的 32 位数据",
        "写入 DWord": "向指定 I/O 端口写入 32 位数据",
        "加载": "加载选中的配置文件方案到界面（需再应用到硬件）",
        "保存为…": "把当前界面的所有参数保存为一个新的配置文件方案",
        "删除": "删除选中的配置文件方案（不可恢复）",
        "停止并移除 Co-Volt 驱动": "停止并删除 Co-Volt 内核驱动服务与驱动文件",
        "应用全部并卸载驱动": "先把全部设置写入硬件，再卸载驱动（进游戏前使用）",
    }

    def _ensure_button_tips(self):
        from PySide6.QtWidgets import QPushButton
        # 直接遍历各页面对象（构造期 self.findChildren 尚找不到 scroll area 里的按钮）
        pages = (self.overview, self.monitor, self.voltage, self.power, self.vf,
                 self.glossary, self.machine_page, self.hardware, self.settings)
        seen = set()
        for page in pages:
            for btn in page.findChildren(QPushButton):
                if id(btn) in seen or btn.toolTip().strip():
                    continue
                seen.add(id(btn))
                tip = self._BUTTON_TIPS.get(btn.text().strip())
                if tip:
                    btn.setToolTip(tip)

    def enable_auto_apply(self):
        """一键保存时打开“启动时自动应用”，保证下次启动直接套用已保存配置。"""
        if not self.cfg.get_bool("UI", "auto_apply", False):
            self.cfg.set("UI", "auto_apply", True)
        # 同步设置页开关显示（若已构建）
        try:
            self.settings.auto_apply.setChecked(True)
        except Exception:
            pass


def _probe_write(backend, addr):
    value = backend.read(addr)
    return value is not None and backend.write(addr, value)


def _cpu_name():
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                            r"HARDWARE\DESCRIPTION\System\CentralProcessor\0") as key:
            return str(winreg.QueryValueEx(key, "ProcessorNameString")[0]).strip()
    except OSError:
        return "Intel CPU"


def _app_icon():
    """应用图标：使用 resources/CoVolt.ico（多尺寸），缺失时回退到自绘。"""
    ico = theme._resource("CoVolt.ico")
    if os.path.exists(ico):
        icon = QIcon(ico)
        if not icon.isNull():
            return icon
    pix = QPixmap(theme._resource("CoVolt.png"))
    if not pix.isNull():
        return QIcon(pix)
    pix = QPixmap(64, 64)
    pix.fill(Qt.transparent)
    p = QPainter(pix)
    p.setRenderHint(QPainter.Antialiasing, True)
    p.setBrush(QColor(theme.ACCENT))
    p.setPen(Qt.NoPen)
    p.drawRoundedRect(2, 2, 60, 60, 12, 12)
    p.setPen(Qt.white)
    p.setFont(theme.ui_font(20, QFont.Weight.Bold))
    p.drawText(pix.rect(), Qt.AlignCenter, "CV")
    p.end()
    return QIcon(pix)


def _log(text):
    try:
        path = os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])), "Co-Volt-startup.log")
        with open(path, "a", encoding="utf-8") as fh:
            fh.write(f"{datetime.now():%H:%M:%S.%f} {text}\n")
    except OSError:
        pass
