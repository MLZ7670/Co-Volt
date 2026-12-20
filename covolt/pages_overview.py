"""概览页：Hero + 四张状态卡。"""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import QFrame, QGridLayout, QHBoxLayout, QLabel, QVBoxLayout, QWidget

from . import brand, machine, msr, theme
from .backend import is_ace_running
from .widgets import Card, HeroCard


class OverviewPage(QWidget):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.setObjectName("page")

        root = QVBoxLayout(self)
        root.setContentsMargins(16, 12, 16, 14)
        root.setSpacing(14)

        self.hero = HeroCard()
        self.hero.set_content("Co-Volt 调校面板", "正在读取设备信息…")
        root.addWidget(self.hero)

        cards = QHBoxLayout()
        cards.setContentsMargins(0, 0, 0, 0)
        cards.setSpacing(14)

        self.cpu_card = Card("CPU")
        self.v_load = self.cpu_card.add_value_row("利用率")
        self.v_p = self.cpu_card.add_value_row("性能核平均")
        self.e_name, self.v_e = self.cpu_card.add_value_row("能效核平均", return_name=True)
        self.v_max = self.cpu_card.add_value_row("最高频率")
        self.v_temp = self.cpu_card.add_value_row("封装温度")
        self.v_pkg = self.cpu_card.add_value_row("封装功耗")

        self.pl_card = Card("功耗限制")
        # 动态双区排版：左 MSR（可调整）、右 MMIO（只读对照，部分平台实际生效）
        power_grid = QGridLayout()
        power_grid.setHorizontalSpacing(16)
        power_grid.setVerticalSpacing(3)
        power_grid.setContentsMargins(0, 0, 0, 0)
        msr_title = QLabel("MSR")
        msr_title.setObjectName("muted")
        msr_title.setAlignment(Qt.AlignCenter)
        mmio_title = QLabel("MMIO")
        mmio_title.setObjectName("muted")
        mmio_title.setAlignment(Qt.AlignCenter)
        power_grid.addWidget(msr_title, 0, 0)
        power_grid.addWidget(mmio_title, 0, 2)
        # MSR 与 MMIO 两列之间的垂直分隔线（col1，贯穿所有行）
        vsep = QFrame()
        vsep.setFrameShape(QFrame.VLine)
        vsep.setFrameShadow(QFrame.Plain)
        vsep.setFixedWidth(2)
        vsep.setStyleSheet("color:#A8A8A8; background:#A8A8A8; border:none;")
        power_grid.addWidget(vsep, 0, 1, 7, 1)

        def _val_row(parent_layout, row, col, name):
            lab = QLabel(name)
            lab.setObjectName("rowLabel")
            val = QLabel("--")
            val.setObjectName("rowValue")
            val.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
            cell = QHBoxLayout()
            cell.setContentsMargins(0, 0, 0, 0)
            cell.setSpacing(6)
            cell.addWidget(lab)
            cell.addStretch(1)
            cell.addWidget(val)
            parent_layout.addLayout(cell, row, col)
            return val

        self.v_pl1 = _val_row(power_grid, 1, 0, "PL1")
        self.v_pl2 = _val_row(power_grid, 2, 0, "PL2")
        self.v_pl4 = _val_row(power_grid, 3, 0, "PL4")
        self.v_tau = _val_row(power_grid, 4, 0, "Tau")
        self.v_limit = _val_row(power_grid, 5, 0, "限制原因")
        self.v_lock = _val_row(power_grid, 6, 0, "锁定状态")
        # MMIO 对照（只读）
        self.v_m_pl1 = _val_row(power_grid, 1, 2, "PL1")
        self.v_m_pl2 = _val_row(power_grid, 2, 2, "PL2")
        self.v_m_tau = _val_row(power_grid, 3, 2, "时间")
        self.v_m_status = QLabel("")
        self.v_m_status.setObjectName("muted")
        self.v_m_status.setWordWrap(True)
        power_grid.addWidget(self.v_m_status, 5, 2, 2, 1)
        power_grid.setColumnStretch(0, 1)
        power_grid.setColumnStretch(1, 0)  # 中间列是分隔线，不占额外宽度
        power_grid.setColumnStretch(2, 1)
        self.pl_card.body().addLayout(power_grid)
        pl_note = QLabel("注：大多数平台是 MSR 与 MMIO 两者取其低值运行。")
        pl_note.setObjectName("muted")
        pl_note.setWordWrap(True)
        self.pl_card.body().addWidget(pl_note)

        self.uv_card = Card("电压偏移")
        self.v_uvp = self.uv_card.add_value_row("P 核")
        self.v_uvr = self.uv_card.add_value_row("Ring")
        self.v_uvsa = self.uv_card.add_value_row("SA 偏移")
        # 保存行标题标签，便于无 E 核的处理器整行隐藏（标题 + 数值一起隐藏）
        self.uv_e_name, self.v_uv_e = self.uv_card.add_value_row("E 核", return_name=True)
        self.v_vid = self.uv_card.add_value_row("核心 VID")
        self.v_tj = self.uv_card.add_value_row("TjMax")

        self.dev_card = Card("设备信息")
        dev_grid = QGridLayout()
        dev_grid.setHorizontalSpacing(28)
        dev_grid.setVerticalSpacing(3)
        dev_grid.setContentsMargins(0, 0, 0, 0)

        def _dev_row(row, col, name):
            lab = QLabel(name)
            lab.setObjectName("rowLabel")
            val = QLabel("--")
            val.setObjectName("rowValue")
            val.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
            cell = QHBoxLayout()
            cell.setContentsMargins(0, 0, 0, 0)
            cell.setSpacing(6)
            cell.addWidget(lab)
            cell.addStretch(1)
            cell.addWidget(val)
            dev_grid.addLayout(cell, row, col)
            return val

        self.v_model = _dev_row(0, 0, "型号")
        self.v_cpu = _dev_row(0, 1, "CPU")
        self.v_board = _dev_row(0, 2, "主板")
        self.v_bios = _dev_row(1, 0, "BIOS")
        self.v_mc = _dev_row(1, 1, "微码")
        self.v_mem = _dev_row(1, 2, "内存")
        for col in range(3):
            dev_grid.setColumnStretch(col, 1)
        self.dev_card.body().addLayout(dev_grid)
        self.dev_card.setFixedHeight(96)

        # 第一行只放三张卡，设备信息独占第二行整行
        for card in (self.cpu_card, self.pl_card, self.uv_card):
            card.setFixedHeight(208)
            cards.addWidget(card, 1)
        root.addLayout(cards)
        root.addWidget(self.dev_card)

        self.hw_card = Card("运行环境")
        hw_grid = QGridLayout()
        hw_grid.setHorizontalSpacing(28)
        hw_grid.setVerticalSpacing(4)
        hw_grid.setContentsMargins(0, 2, 0, 0)
        self.hw_ace = QLabel("ACE 反作弊: --")
        self.hw_ace.setObjectName("rowValue")
        hw_grid.addWidget(self.hw_ace, 0, 0)
        hw_grid.setColumnStretch(1, 1)
        self.hw_card.body().addLayout(hw_grid)
        root.addWidget(self.hw_card)
        root.addStretch(1)

    # ---------- 刷新 ----------

    def update_sample(self, s):
        max_all = 0.0
        sum_p = sum_e = 0.0
        n_p = n_e = 0
        load_sum = 0.0
        for core in s.cores:
            if core.mhz > max_all:
                max_all = core.mhz
            load_sum += core.load
            if core.is_p:
                sum_p += core.mhz
                n_p += 1
            else:
                sum_e += core.mhz
                n_e += 1

        self.v_load.setText(f"{(load_sum / len(s.cores)) if s.cores else 0:.1f} %")
        self.v_p.setText(f"{sum_p / n_p:.0f} MHz" if n_p else "--")
        self.v_e.setText(f"{sum_e / n_e:.0f} MHz" if n_e else "--")
        self.v_max.setText(f"{max_all:.0f} MHz" if max_all > 0 else "--")
        self.v_temp.setText(f"{s.pkg_temp_c} °C" if s.pkg_temp_c > 0 else "--")
        color = theme.RED if s.pkg_temp_c >= 90 else (theme.ORANGE if s.pkg_temp_c >= 80 else theme.GREEN)
        self.v_temp.setStyleSheet(f"color:{color};")
        self.v_pkg.setText(f"{s.pkg_power_w:.1f} W")
        status = msr.limit_status(s.limit_reasons)
        hist = msr.limit_log(s.limit_reasons)
        reason = msr.limit_reason_text(status, 2, generation=self.app.cpu_gen,
                                       arch=getattr(self.app, "cpu_arch", ""))
        self.v_limit.setText(reason)
        self.v_limit.setStyleSheet(
            f"color:{theme.GREEN if reason == '无' else theme.RED};")
        self.v_limit.setToolTip(
            "正在触发: " + msr.limit_reason_text(status, 99, generation=self.app.cpu_gen,
                                                arch=getattr(self.app, "cpu_arch", ""))
            + "\n触发过: " + msr.limit_reason_text(hist, 99, generation=self.app.cpu_gen,
                                                  arch=getattr(self.app, "cpu_arch", ""))
            + f"\n原始值: 0x{s.limit_reasons:X}"
            + "\n（红色只在 status 位有效时显示，历史位可在“限制原因窗口”清除）")

    def update_power(self):
        backend = self.app.backend
        if backend is None:
            return
        pl = msr.read_power_limit(backend)
        if pl:
            self.v_pl1.setText(f"{pl.pl1:.1f} W")
            self.v_pl2.setText(f"{pl.pl2:.1f} W")
            self.v_tau.setText(f"{pl.tau1:.2f} / {pl.tau2:.2f} s")
            self.v_lock.setText("已锁定（bit63）" if pl.locked else "未锁定")
            self.v_lock.setStyleSheet(f"color:{theme.RED if pl.locked else theme.GREEN};")
        pl4 = msr.read_pl4(backend)
        self.v_pl4.setText(f"{pl4.watts:.1f} W" if pl4.supported else "--")
        # MMIO 只读对照：需 InpOutX64
        io = getattr(self.app, "io", None)
        if io is None or not io.is_open():
            self.v_m_pl1.setText("--")
            self.v_m_pl2.setText("--")
            self.v_m_tau.setText("--")
            self.v_m_status.setText("开启 InpOutX64 后可读取 MMIO")
        else:
            mpl = msr.read_mmio_power_limit(io, self.app.backend)
            if mpl:
                self.v_m_pl1.setText(f"{mpl.pl1:.1f} W")
                self.v_m_pl2.setText(f"{mpl.pl2:.1f} W")
                tau = f"{mpl.tau1:.2f} / {mpl.tau2:.2f} s"
                self.v_m_tau.setText(tau)
                # 已删"部分平台实际生效的是此值"，仅保留锁定状态提示
                self.v_m_status.setText("已锁定" if mpl.locked else "")
            else:
                self.v_m_status.setText("MMIO 读取失败（地址受保护或不支持）")

    def set_ecore_visible(self, visible: bool):
        # CPU 卡：能效核平均频率行
        self.e_name.setVisible(visible)
        self.v_e.setVisible(visible)
        # 电压偏移卡：E 核电压偏移行（无 E 核的处理器整行隐藏）
        self.uv_e_name.setVisible(visible)
        self.v_uv_e.setVisible(visible)

    def set_fivr_visible(self, visible: bool):
        """1-3 代没有 FIVR，电压偏移卡片整张隐藏。"""
        self.uv_card.setVisible(visible)

    def update_hardware(self):
        self.hw_ace.setText("ACE 反作弊: 运行中（进游戏前请卸载驱动）"
                            if is_ace_running() else "ACE 反作弊: 未检测到")

    def update_voltage(self):
        backend = self.app.backend
        if backend is None:
            return
        p = msr.read_fivr(backend, 0)
        r = msr.read_fivr(backend, 2)
        sa = msr.read_fivr(backend, 3)
        e = msr.read_fivr(backend, 5)
        self._set_offset_label(self.v_uvp, p)
        self._set_offset_label(self.v_uvr, r)
        if sa is None:
            self.v_uvsa.setText("--")
        elif sa < 0:
            self.v_uvsa.setText(f"{sa} mV 降压")
            self.v_uvsa.setStyleSheet(f"color:{theme.ACCENT};")
        elif sa > 0:
            self.v_uvsa.setText(f"+{sa} mV 加压")
            self.v_uvsa.setStyleSheet(f"color:{theme.ORANGE};")
        else:
            self.v_uvsa.setText("0 mV")
            self.v_uvsa.setStyleSheet(f"color:{theme.TEXT};")
        self._set_offset_label(self.v_uv_e, e)
        self.v_vid.setText(f"{msr.read_voltage(backend):.3f} V")
        self.v_tj.setText(f"{msr.read_tjmax(backend)} °C")

    def _set_offset_label(self, label, value):
        label.setText(self._fmt(value))
        if value is None:
            label.setStyleSheet(f"color:{theme.TEXT};")
        elif value > 0:
            label.setStyleSheet(f"color:{theme.ORANGE};")
        elif value < 0:
            label.setStyleSheet(f"color:{theme.ACCENT};")
        else:
            label.setStyleSheet(f"color:{theme.TEXT};")

    def update_machine(self, data):
        if not data:
            return
        manufacturer = data.get("manufacturer", "")
        model = data.get("model", "")
        family = data.get("system_family", "")
        version = data.get("system_version", "")
        sku = data.get("system_sku", "")
        product = data.get("system_product", "")
        oem_model = data.get("oem_model", "")
        cpu = data.get("cpu", "")
        cpu_short = cpu.replace("(R)", "").replace("(TM)", "").replace("Intel ", "").replace("Core ", "").strip()
        board = data.get("board_product", "")
        bios = data.get("bios", "")
        mem = data.get("mem_total", "")

        # 型号显示：型号码去重（21N5），追加 OEM/注册表系列名（ThinkBook 16P G5 IRX）
        model_text = brand.display_full_model(
            model, product, oem_model, family, version, sku, manufacturer)
        self.v_model.setText(model_text or "--")
        self.v_cpu.setText(cpu_short or "--")
        self.v_board.setText(board or "--")
        self.v_bios.setText(bios or "--")
        self.v_mem.setText(f"{mem} GB" if mem else "--")
        generation, _codename = machine.cpu_generation(cpu)
        arch_key, arch_label = machine.cpu_arch(cpu)
        if arch_key == "amd":
            arch = "AMD"
        elif generation == "ultra":
            arch = f"Core Ultra · {arch_label}"
        elif isinstance(generation, int) and arch_label:
            arch = f"{generation} 代 {arch_label}"
        elif arch_label:
            # Xeon / Core 2 / Atom / 新 Core 3-7 等没有桌面代数，直接显示微架构
            arch = arch_label
        elif generation:
            arch = f"{generation} 代"
        else:
            arch = ""
        parts = [cpu] if cpu else []
        if arch:
            parts.append(arch)
        parts.append(f"{data.get('cores', '?')}C/{data.get('threads', '?')}T")
        # 品牌/子品牌识别 + logo（含注册表系列，分辨不出子品牌则只显示主品牌）
        _main, _sub, _series, _logo_rel = brand.detect(
            manufacturer, model, cpu, family, version, sku, product, oem_model)
        _logo_path = theme._resource(_logo_rel) if _logo_rel else ""
        _logo_name = _sub or _main
        # Hero 标题：制造商 + 系列名（去重，避免 ASUSTeK 后面又跟一个 ASUS）
        _hero_title = brand.hero_title(manufacturer, _series, model)
        self.hero.set_content(_hero_title, " · ".join(parts),
                              logo_path=_logo_path, logo_name=_logo_name)
        mc = msr.read_microcode(self.app.backend) if self.app.backend else 0
        self.v_mc.setText(f"0x{mc:X}" if mc else "--")

    @staticmethod
    def _fmt(value):
        if value is None:
            return "--"
        return f"+{value} mV" if value > 0 else f"{value} mV"
