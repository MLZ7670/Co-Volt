"""Intel MSR / OC Mailbox 具体操作（从 C# 版 Cpu.cs 移植）。"""
from __future__ import annotations

import math
import time
from dataclasses import dataclass

from .backend import MsrBackend, pin_cpu, restore_affinity

# MSR 地址
MSR_FIVR = 0x150
MSR_RAPL_UNIT = 0x606
MSR_PKG_POWER_LIMIT = 0x610
MSR_PKG_ENERGY = 0x611
MSR_PP0_ENERGY = 0x639
MSR_PP1_ENERGY = 0x641
MSR_PL4_CONTROL = 0x601
MSR_ECORE_RATIO = 0x650
MSR_PERF_STATUS = 0x198
MSR_THERM_STATUS = 0x19C
MSR_PKG_THERM_STATUS = 0x1B1
MSR_CLOCK_MOD = 0x19A
MSR_TEMP_TARGET = 0x1A2
MSR_TURBO_RATIO = 0x1AD
MSR_TURBO_RATIO_CORES = 0x1AE      # P 核倍频分组结束核数（ADL+ 的 TURBO_RATIO_LIMIT_CORES）
MSR_ECORE_RATIO_CORES = 0x651      # E 核倍频分组结束核数
MSR_MISC_ENABLE = 0x1A0
MSR_ENERGY_PERF_BIAS = 0x1B0
MSR_POWER_CTL = 0x1FC
MSR_APERF = 0xE8
MSR_MPERF = 0xE7
MSR_PKG_CST_CONFIG = 0xE2
MSR_RING_RATIO = 0x620
MSR_UNCORE_PERF_STATUS = 0x621   # bits[6:0] = 当前缓存(Ring)倍频
MSR_PERF_CTL = 0x199               # IA32_PERF_CTL：bits15:8 = 请求倍频（老平台/非 HWP）
MSR_HWP_ENABLE = 0x770
MSR_HWP_CAPABILITY = 0x771
MSR_HWP_REQUEST_PKG = 0x772
MSR_HWP_REQUEST = 0x774
MSR_LIMIT_REASONS = 0x64F          # CORE_PERF_LIMIT_REASONS（6 代及以上）
MSR_CORE_LIMIT_REASONS_HSW = 0x690 # CORE_PERF_LIMIT_REASONS（4-5 代 Haswell/Broadwell）
MSR_GFX_LIMIT_REASONS = 0x6B0      # GRAPHICS_PERF_LIMIT_REASONS（4 代及以上）
MSR_RING_LIMIT_REASONS = 0x6B1     # RING_PERF_LIMIT_REASONS（4 代及以上）

# 位定义来自 Intel IA/GT Performance Limit Reasons 手册：
# bits 0-14 = status（当前正在触发，只读），bits 16-30 = log（触发过，粘滞，写 0 清除）
LIMIT_STATUS_MASK = 0x7FFF
LIMIT_LOG_MASK = 0x7FFF0000


def _gen_number(generation) -> int:
    """machine.cpu_generation 对 Core Ultra / AMD 返回字符串，这里统一成整数。"""
    return generation if isinstance(generation, int) else 0


def _arch_key(generation=0, arch="") -> str:
    if arch:
        return arch
    gen = _gen_number(generation)
    if gen == 0:
        return "modern"
    if gen <= 1:
        return "nehalem"
    if gen <= 3:
        return "sandybridge"
    if gen <= 5:
        return "haswell"
    return "skylake"


_OLD_ARCH = {"nehalem", "sandybridge", "ivybridge"}
_HASWELL_ARCH = {"haswell", "broadwell"}
_ULTRA_ARCH = {"meteorlake", "arrowlake", "lunarlake"}
# Core 2 / Atom / NetBurst 平台没有 RAPL、限制原因寄存器等，整机只做只读展示
_UNSUPPORTED_ARCH = {"core2", "atom", "netburst"}
# 没有 FIVR 电压偏移通道（低功耗 Atom 衍生型号 / 老平台）
_NO_FIVR_ARCH = _OLD_ARCH | {"jasperlake", "alderlaken"} | _UNSUPPORTED_ARCH


def supports_fivr(generation=0, arch="") -> bool:
    """FIVR 电压域从 4 代 Haswell 开始；1-3 代、Atom 衍生型号没有可调的 CPU 电压偏移。"""
    key = _arch_key(generation, arch)
    return key not in _NO_FIVR_ARCH and key != "amd"


# HWP / Speed Shift 从 6 代 Skylake 开始；5 代及更早、Atom 衍生型号没有
_NO_HWP_ARCH = _OLD_ARCH | _HASWELL_ARCH | _UNSUPPORTED_ARCH | {"jasperlake", "alderlaken"}


def supports_hwp(generation=0, arch="") -> bool:
    """平台是否具备 HWP / Speed Shift。

    按代际判断，不依赖“当前驱动通道能否读 0x774”：PawnIO 的 IntelMSR 模块
    读不到 HWP 寄存器时，界面不应该退回传统倍频（PERF_CTL）模式。
    """
    key = _arch_key(generation, arch)
    if key == "amd" or key in _NO_HWP_ARCH:
        return False
    gen = _gen_number(generation)
    if gen:
        return gen >= 6
    # Core Ultra（Meteor / Arrow / Lunar Lake）没有整数代数，但都支持 HWP
    if key in _ULTRA_ARCH:
        return True
    return key == "modern" or key == "skylake"


def limit_msrs(generation=0, arch=""):
    """按微架构返回 (core, gfx, ring)；不支持的域返回 None。"""
    key = _arch_key(generation, arch)
    if key == "amd" or key in _UNSUPPORTED_ARCH:
        return None, None, None
    if key in _OLD_ARCH:
        return MSR_LIMIT_REASONS, None, None
    if key in _HASWELL_ARCH:
        return MSR_CORE_LIMIT_REASONS_HSW, MSR_GFX_LIMIT_REASONS, MSR_RING_LIMIT_REASONS
    return MSR_LIMIT_REASONS, MSR_GFX_LIMIT_REASONS, MSR_RING_LIMIT_REASONS


CORE_LIMIT_REASONS = {
    0: "PROCHOT",
    1: "温度墙",
    4: "可靠性限制",
    5: "平均温度墙",
    6: "VR 过热",
    7: "VR 电流墙",
    8: "EDP 其他",
    9: "DLVR 电流",
    10: "PL1",
    11: "PL2",
    12: "最大睿频",
    13: "多核衰减",
}

CORE_LIMIT_REASONS_HASWELL = {
    0: "PROCHOT",
    1: "温度墙",
    4: "核显驱动限制",
    5: "自主利用率限制",
    6: "VR 过热",
    8: "EDP 其他",
    9: "核心功耗限制",
    10: "PL1",
    11: "PL2",
    12: "最大睿频",
    13: "睿频切换",
}

CORE_LIMIT_REASONS_LEGACY = {
    0: "PROCHOT",
    1: "温度墙",
    2: "PL1",
    3: "PL2",
    9: "核心功耗限制",
    10: "VR 温度警告",
    11: "最大睿频",
    12: "EDP 限制",
    13: "睿频切换",
    14: "能效限制",
}

GFX_LIMIT_REASONS = {
    0: "PROCHOT",
    1: "温度墙",
    5: "平均温度墙",
    6: "VR 过热",
    7: "VR 电流墙",
    8: "EDP 其他",
    10: "PL1",
    11: "PL2",
    12: "能效偏低",
}

GFX_LIMIT_REASONS_MTL = {
    0: "PROCHOT",
    1: "温度墙",
    2: "内存功耗",
    3: "PECI 功耗",
    5: "平均温度墙",
    6: "VR 过热",
    7: "VR 电流墙",
    8: "EDP 其他",
    10: "PL1",
    11: "PL2",
    12: "能效偏低",
    13: "最大睿频",
    14: "最低功耗",
}

GFX_LIMIT_REASONS_HASWELL = {
    0: "PROCHOT",
    1: "温度墙",
    4: "核显驱动限制",
    5: "自主利用率限制",
    6: "VR 过热",
    8: "EDP 其他",
    9: "核显功耗限制",
    10: "PL1",
    11: "PL2",
}

RING_LIMIT_REASONS = {
    0: "PROCHOT",
    1: "温度墙",
    5: "平均温度墙",
    6: "VR 过热",
    7: "VR 电流墙",
    8: "EDP 其他",
    10: "PL1",
    11: "PL2",
}

RING_LIMIT_REASONS_HASWELL = {
    0: "PROCHOT",
    1: "温度墙",
    6: "VR 过热",
    8: "EDP 其他",
    10: "PL1",
    11: "PL2",
}


def limit_reason_table(domain: str = "core", generation=0, arch=""):
    key = _arch_key(generation, arch)
    if domain == "gfx":
        if key in _HASWELL_ARCH:
            return GFX_LIMIT_REASONS_HASWELL
        if key in _ULTRA_ARCH:
            return GFX_LIMIT_REASONS_MTL
        return GFX_LIMIT_REASONS
    if domain == "ring":
        return RING_LIMIT_REASONS_HASWELL if key in _HASWELL_ARCH else RING_LIMIT_REASONS
    if key in _HASWELL_ARCH:
        return CORE_LIMIT_REASONS_HASWELL
    if key in _OLD_ARCH:
        return CORE_LIMIT_REASONS_LEGACY
    return CORE_LIMIT_REASONS


def limit_status(value: int) -> int:
    """当前正在触发的位（status）。"""
    return (value or 0) & LIMIT_STATUS_MASK


def limit_log(value: int) -> int:
    """自上次清除以来触发过的位（log，对应 bits 16-30）。"""
    return ((value or 0) >> 16) & LIMIT_STATUS_MASK


def limit_reason_names(value: int, domain: str = "core", generation=0, arch=""):
    table = limit_reason_table(domain, generation, arch)
    names = [name for bit, name in table.items() if (value >> bit) & 1]
    known = 0
    for bit in table:
        known |= 1 << bit
    if value & ~known & LIMIT_STATUS_MASK:
        names.append("其他")
    return names


def limit_reason_text(value: int, max_items: int = 4, domain: str = "core",
                      generation=0, arch="") -> str:
    """把限制原因位图转成可读文本；未知位归为“其他”。"""
    names = limit_reason_names(value, domain, generation, arch)
    if not names:
        return "无"
    if len(names) > max_items:
        return " / ".join(names[:max_items]) + " 等"
    return " / ".join(names)


def read_gpu_limit_reasons(backend, generation=0, arch=""):
    """核显限制原因：Haswell 起读 MSR 0x6B0；1-3 代没有该寄存器。"""
    key = _arch_key(generation, arch)
    if backend is None or key == "amd" or key in _OLD_ARCH:
        return None
    raw = backend.read(MSR_GFX_LIMIT_REASONS)
    if raw is None or raw == 0xFFFFFFFF or (raw >> 32):
        return None
    return raw, "MSR 0x6B0"




# 电压域：0=P核 1=GT 2=Ring 3=SA 4=GT Unslice 5=E核
DOMAIN_NAMES = ["CPU 核心", "核显 GT", "缓存 Ring", "系统代理 SA", "GT Unslice", "E 核"]


@dataclass
class PowerLimit:
    pl1: float
    pl2: float
    tau1: float
    tau2: float
    en1: bool
    en2: bool
    locked: bool
    unit_fallback: bool = False  # MMIO 单位寄存器读无效时回退到 Intel 标准单位


@dataclass
class FivrDomainInfo:
    domain: int
    max_ratio: int
    volt_mode: int
    offset_mv: int
    valid: bool


@dataclass
class VfPoint:
    index: int
    ratio: int
    offset_mv: int


@dataclass
class Pl4Info:
    watts: float
    locked: bool
    supported: bool


def oc_mailbox(backend: MsrBackend, cmd: int, p1: int, p2: int, data: int):
    """发送 OC Mailbox 命令，返回 (ok, out_data, status)。

    PawnIO 每次 execute 的延迟比 WinRing0 高，超时后重发一次，避免读到空响应。
    """
    ifce = 0x80000000 | (cmd & 0xFF) | ((p1 & 0xFF) << 8) | ((p2 & 0xFF) << 16)
    value = ((ifce & 0xFFFFFFFF) << 32) | (data & 0xFFFFFFFF)
    for _attempt in range(2):
        if not backend.write(MSR_FIVR, value):
            return False, 0, 0xFF
        for _ in range(300):
            cur = backend.read(MSR_FIVR)
            if cur is None:
                break
            cur_ifce = (cur >> 32) & 0xFFFFFFFF
            if not (cur_ifce & 0x80000000):
                return True, cur & 0xFFFFFFFF, cur_ifce & 0xFF
            time.sleep(0.001)
    return False, 0, 0xFF


def decode_offset_mv(data: int) -> int:
    """11 位有符号电压偏移，1mV/LSB（与 HWiNFO / XTU 的显示口径一致）。

    以前按 1/1024V 折算，会比 HWiNFO 小 3mV（-113 显示成 -110），容易被当成读数错误。
    """
    enc = (data >> 21) & 0x7FF
    return enc if enc < 0x400 else enc - 0x800


def encode_offset(millivolts: int) -> int:
    """编码有符号偏移（-1000..+1000mV），1mV/LSB；0mV 编码为 0。"""
    value = max(-1000, min(1000, int(millivolts)))
    return value & 0x7FF


def read_fivr_data(backend: MsrBackend, plane: int):
    ok, data, status = oc_mailbox(backend, 0x10, plane, 0, 0)
    if not ok or status != 0:
        return None
    return data


def read_fivr(backend: MsrBackend, plane: int):
    data = read_fivr_data(backend, plane)
    return None if data is None else decode_offset_mv(data)


def read_fivr_info(backend: MsrBackend, domain: int):
    data = read_fivr_data(backend, domain)
    if data is None:
        return None
    return FivrDomainInfo(
        domain=domain,
        max_ratio=data & 0xFF,
        volt_mode=(data >> 20) & 1,
        offset_mv=decode_offset_mv(data),
        valid=True,
    )


def write_fivr(backend: MsrBackend, plane: int, millivolts: int):
    """写入偏移并回读校验；返回实际值，失败返回 None。"""
    cur = read_fivr_data(backend, plane)
    if cur is None:
        return None
    # 0xFFE00000 是常见默认值（-1mV），0 与 -1 视为同一档，避免抹掉 BIOS 默认值
    if cur == 0xFFE00000 and millivolts in (0, -1):
        return -1
    new_data = (cur & ~(0x7FF << 21)) | ((encode_offset(millivolts) & 0x7FF) << 21)
    time.sleep(0.002)
    ok, _, status = oc_mailbox(backend, 0x11, plane, 0, new_data)
    if not ok or status != 0:
        return None
    got = None
    for _ in range(4):
        time.sleep(0.003)
        got = read_fivr(backend, plane)
        if got is not None and abs(got - millivolts) <= 1:
            break
    return got


# ---------------- 功耗墙 ----------------

def _read_units(backend: MsrBackend):
    raw = backend.read(MSR_RAPL_UNIT)
    if raw is None:
        return 0.125, 1.0 / 1024.0
    power_unit = 2.0 ** (-(raw & 0xF))
    time_unit = 2.0 ** (-((raw >> 16) & 0xF))
    return power_unit, time_unit


def _decode_time_window(field, time_unit=None):
    """把 MSR 0x610 的 7 位时间窗字段换算成秒（Intel/linux 标准公式）。

    字段是 y/f 指数编码，不是线性计数：
        y = bits[4:0]（指数，5 位），f = bits[6:5]（分数，2 位）
        时间(秒) = 2^y × (1 + f/4) × time_unit
    time_unit 来自 MSR_RAPL_UNIT，典型 1/1024 秒。
    例如字段 0x6F(111): y=15,f=3 → 2^15×1.75×1/1024 = 56 秒。
    字段满值 0x7F(127): y=31,f=3 → 2^31×1.75×1/1024 = 3670016 秒，
    代表“无限制”（与原厂控制台一致，不再人为截断到 448s）。
    """
    field = int(field) & 0x7F
    y = field & 0x1F
    f = (field >> 5) & 0x3
    unit = time_unit if time_unit else 1.0 / 1024.0
    seconds = (2.0 ** y) * (1.0 + f / 4.0) * unit
    return round(seconds, 4)


def _encode_time_window(seconds, time_unit=None):
    """把秒数编码成 7 位时间窗字段（y/f 指数，linux intel_rapl 算法）。

    完整覆盖 7 位字段范围 0..0x7F；填 3670016s（或更大）会得到满值 0x7F
    即“无限制”。不再截断到 448s。
    """
    unit = time_unit if time_unit else 1.0 / 1024.0
    value = max(0.0, seconds) / unit
    if value <= 1.0:
        return 0
    y = min(0x1F, int(math.log2(value)))
    base = 2.0 ** y
    f = int(4.0 * (value - base) / base)
    f = max(0, min(0x3, f))
    return (y & 0x1F) | ((f & 0x3) << 5)


def time_window_max(backend: MsrBackend):
    """时间窗上限（秒）：7 位字段满值 0x7F 对应的秒数（time_unit=1/1024 时为 3670016s）。"""
    _power_unit, time_unit = _read_units(backend)
    unit = time_unit if time_unit and time_unit > 0 else 1.0 / 1024.0
    return round(_decode_time_window(0x7F, unit), 4)


def power_limit_max(power_unit):
    """功率上限（W）：15 位字段满值 0x7FFF × power_unit。

    power_unit 来自 MSR_RAPL_UNIT bits[3:0] = 2^-N，典型 0.125W → 4095.875W；
    不同机器可能不同（如 0.25W → 8191.75W，0.0625W → 2047.94W），
    因此上限按机器实际 power_unit 计算，不写死 4095.88。
    """
    pu = power_unit if power_unit and power_unit > 0 else 0.125
    return round(0x7FFF * pu, 2)


# MCHBAR 默认基址（现代 Intel 平台；BCLK 也用此基址读取）
MCHBAR_BASE = 0xFEDC0000
MMIO_RAPL_LIMIT = 0x59A0     # Package RAPL Limit (8 bytes)
MMIO_RAPL_UNIT = 0x5938      # Package Power SKU Unit (4 bytes)


def _mmio_units(unit_raw, backend=None):
    """解析 MMIO RAPL 单位，返回 (power_unit, time_unit, fallback)。

    单位字段 0xF 是 Intel 保留值——老平台（G510/Haswell）的 MMIO 单位
    寄存器地址无效会读到它。此时优先用 MSR 0x606 的单位（同 CPU 一致），
    否则回退 Intel 标准 1/8W、1/1024s。读写共用，保证一致。
    """
    pu_field = unit_raw & 0xF
    tu_field = (unit_raw >> 16) & 0xF
    fallback = (pu_field == 0xF or tu_field == 0xF)
    if fallback:
        try:
            if backend is not None:
                msr_pu, msr_tu = _read_units(backend)
                pu_field = max(0, min(15, round(-math.log2(msr_pu))))
                tu_field = max(0, min(15, round(-math.log2(msr_tu))))
            else:
                pu_field, tu_field = 3, 10
        except Exception:
            pu_field, tu_field = 3, 10
    return 2.0 ** -pu_field, 2.0 ** -tu_field, fallback


def read_mmio_power_limit(io, backend=None):
    """从 MCHBAR MMIO 读 Package RAPL Limit（只读）。

    MMIO RAPL 与 MSR 0x610 布局相同（低 32 位 PL1，高 32 位 PL2）。
    部分笔记本（尤其带 EC 的）实际生效的是 MMIO 值而非 MSR，
    这里读出来供对照显示。需要 InpOut 驱动提供物理内存读取。

    backend 可选：当 MMIO 单位寄存器读到无效值（0xF 保留值，老平台常见，
    如 G510/Haswell）时，改用 MSR 0x606 的单位——同一颗 CPU 的 MSR/MMIO
    RAPL 单位一致，MSR 侧读数可靠。都没读到才回退到 Intel 标准单位。
    返回 PowerLimit；任何读取失败返回 None。
    """
    if io is None:
        return None
    try:
        unit_raw = io.read_physical_dword(MCHBAR_BASE + MMIO_RAPL_UNIT)
        lo = io.read_physical_dword(MCHBAR_BASE + MMIO_RAPL_LIMIT)
        hi = io.read_physical_dword(MCHBAR_BASE + MMIO_RAPL_LIMIT + 4)
    except Exception:
        return None
    pu, time_unit, fallback = _mmio_units(unit_raw, backend)
    raw = (hi << 32) | lo
    return PowerLimit(
        pl1=(raw & 0x7FFF) * pu,
        en1=bool((raw >> 15) & 1),
        tau1=_decode_time_window((raw >> 17) & 0x7F, time_unit),
        pl2=((raw >> 32) & 0x7FFF) * pu,
        en2=bool((raw >> 47) & 1),
        tau2=_decode_time_window((raw >> 49) & 0x7F, time_unit),
        locked=bool((raw >> 63) & 1),
        unit_fallback=fallback,
    )


def write_mmio_power_limit(io, pl1=None, pl2=None, tau1=None, tau2=None, backend=None):
    """实验性：写 MCHBAR MMIO Package RAPL Limit，写后回读校验。

    只替换传入的字段，其余位（clamp / lock / 保留位）保持原值，避免破坏
    固件设置。任一字段读写失败返回 (False, 原因)；成功返回 (True, 回读摘要)。
    注意：带 EC 的平台可能随后把值改回，本函数只保证“写入瞬间”正确。
    """
    if io is None:
        return False, "InpOut 未就绪"
    try:
        addr = MCHBAR_BASE + MMIO_RAPL_LIMIT
        unit_raw = io.read_physical_dword(MCHBAR_BASE + MMIO_RAPL_UNIT)
        lo = io.read_physical_dword(addr)
        hi = io.read_physical_dword(addr + 4)
        raw = (hi << 32) | lo
        pu, tu, _fallback = _mmio_units(unit_raw, backend)
        if (raw >> 63) & 1:
            return False, "MMIO 功耗限制已锁定（bit63），重启前无法修改"

        value = raw
        if pl1 is not None:
            v = max(1, min(0x7FFF, int(round(pl1 / pu))))
            value = (value & ~0x7FFF) | v
        if tau1 is not None:
            t = _encode_time_window(max(0.0, tau1), tu)
            value = (value & ~(0x7F << 17)) | (t << 17)
        if pl2 is not None:
            v = max(1, min(0x7FFF, int(round(pl2 / pu))))
            value = (value & ~(0x7FFF << 32)) | (v << 32)
        if tau2 is not None:
            t = _encode_time_window(max(0.0, tau2), tu)
            value = (value & ~(0x7F << 49)) | (t << 49)

        # 写回两个 dword（低位先写）
        io.write_physical_dword(addr, value & 0xFFFFFFFF)
        io.write_physical_dword(addr + 4, (value >> 32) & 0xFFFFFFFF)
        time.sleep(0.01)
        # 回读校验
        new_lo = io.read_physical_dword(addr)
        new_hi = io.read_physical_dword(addr + 4)
        back = (new_hi << 32) | new_lo
        if back != value:
            return False, f"回读不符：写入 0x{value:016X}，回读 0x{back:016X}（可能被 EC 覆盖或锁定）"
        return True, f"写入成功 0x{back:016X}"
    except Exception as exc:
        return False, f"写入失败：{exc}"


def read_power_limit(backend: MsrBackend):
    power_unit, time_unit = _read_units(backend)
    raw = backend.read(MSR_PKG_POWER_LIMIT)
    if raw is None:
        return None
    return PowerLimit(
        pl1=(raw & 0x7FFF) * power_unit,
        en1=bool((raw >> 15) & 1),
        tau1=_decode_time_window((raw >> 17) & 0x7F, time_unit),
        pl2=((raw >> 32) & 0x7FFF) * power_unit,
        en2=bool((raw >> 47) & 1),
        tau2=_decode_time_window((raw >> 49) & 0x7F, time_unit),
        locked=bool((raw >> 63) & 1),
    )


def write_power_limit(backend: MsrBackend, pl1=None, pl2=None, tau1=None, tau2=None,
                      en1=None, en2=None, lock=False):
    """写 MSR 0x610；传入 None 的字段保持寄存器原值（可只应用 PL1 或 PL2）。"""
    power_unit, time_unit = _read_units(backend)
    raw = backend.read(MSR_PKG_POWER_LIMIT)
    if raw is None:
        return False, "读取 MSR 0x610 失败"
    if (raw >> 63) & 1:
        return False, "功耗墙已被锁定（bit63=1），重启前无法修改"

    value = raw
    if pl1 is not None:
        v1 = max(1, min(0x7FFF, int(round(pl1 / power_unit))))
        value = (value & ~0x7FFF) | v1
    if en1 is not None:
        value = (value | (1 << 15)) if en1 else (value & ~(1 << 15))
    if tau1 is not None:
        t1 = _encode_time_window(max(0.0, tau1), time_unit)
        value = (value & ~(0x7F << 17)) | (t1 << 17)
    if pl2 is not None:
        v2 = max(1, min(0x7FFF, int(round(pl2 / power_unit))))
        value = (value & ~(0x7FFF << 32)) | (v2 << 32)
    if en2 is not None:
        value = (value | (1 << 47)) if en2 else (value & ~(1 << 47))
    if tau2 is not None:
        t2 = _encode_time_window(max(0.0, tau2), time_unit)
        value = (value & ~(0x7F << 49)) | (t2 << 49)
    if lock:
        value |= 1 << 63
    if not backend.write(MSR_PKG_POWER_LIMIT, value):
        return False, "写入 MSR 0x610 失败"
    return True, None


# ---------------- 倍频 ----------------

def read_perf_ctl(backend: MsrBackend):
    """IA32_PERF_CTL bits15:8 = 请求倍频（TS 的 Multiplier）。"""
    raw = backend.read(MSR_PERF_CTL)
    if raw is None:
        return None
    return (raw >> 8) & 0xFF


def set_perf_ctl(backend: MsrBackend, ratio: int) -> bool:
    raw = backend.read(MSR_PERF_CTL)
    if raw is None:
        return False
    value = (raw & ~0xFF00) | ((max(8, min(60, int(ratio))) & 0xFF) << 8)
    return backend.write(MSR_PERF_CTL, value)


def _ratio_bytes(raw):
    return [(raw >> (i * 8)) & 0xFF for i in range(8)]


def _read_ratio_table(backend, ratio_msr, cores_msr=None, max_cores=16):
    """读取倍频：先按“分组”展开（ADL+ 的 0x1AD/0x1AE、0x650/0x651），否则按 1-8 核逐项。"""
    raw = backend.read(ratio_msr)
    if raw is None:
        return None
    ratios = _ratio_bytes(raw)
    cores_raw = backend.read(cores_msr) if cores_msr else None
    if cores_raw is not None:
        ends = _ratio_bytes(cores_raw)
        if any(ends):
            values = []
            prev = 0
            for ratio, end in zip(ratios, ends):
                if end <= prev:
                    continue
                count = min(end - prev, max_cores - len(values))
                if count <= 0:
                    break
                values.extend([ratio] * count)
                prev = end
                if len(values) >= max_cores:
                    break
            if values:
                return values
    return ratios


def _write_ratio_table(backend, ratio_msr, cores_msr, ratios, max_groups=8):
    """写入倍频：≤8 核按逐核分组，>8 核时把相同倍频压缩成区间。"""
    values = [max(8, min(85, int(r))) for r in ratios[:16]]
    if not values:
        return False
    raw = backend.read(ratio_msr)
    if raw is None:
        return False
    count = len(values)
    if count <= max_groups:
        ratio_bytes = values + [0] * (8 - count)
        end_bytes = list(range(1, count + 1)) + [0] * (8 - count)
    else:
        groups = []
        for ratio in values:
            if groups and groups[-1][0] == ratio:
                groups[-1][1] += 1
            else:
                groups.append([ratio, 1])
        if len(groups) > max_groups:
            merged = groups[:max_groups - 1]
            merged.append([groups[max_groups - 1][0],
                           sum(g[1] for g in groups[max_groups - 1:])])
            groups = merged
        ratio_bytes = [g[0] for g in groups] + [0] * (8 - len(groups))
        end_bytes = []
        total = 0
        for _ratio, n in groups:
            total += n
            end_bytes.append(total)
        end_bytes += [0] * (8 - len(end_bytes))
    ratio_value = sum((b & 0xFF) << (i * 8) for i, b in enumerate(ratio_bytes))
    cores_raw = backend.read(cores_msr) if cores_msr else None
    if cores_raw is not None and (any(_ratio_bytes(cores_raw)) or count > max_groups):
        cores_value = sum((b & 0xFF) << (i * 8) for i, b in enumerate(end_bytes))
        if not backend.write(ratio_msr, ratio_value):
            return False
        return backend.write(cores_msr, cores_value)
    return backend.write(ratio_msr, ratio_value)


GROUP_RATIO_ARCH = {"alderlake", "raptorlake", "meteorlake", "arrowlake", "lunarlake"}


def _read_ratio_classic(backend: MsrBackend):
    """10 代及更早：0x1AD 存 1-4 核倍频，0x1AE 存 5-8 核倍频。"""
    low = backend.read(MSR_TURBO_RATIO)
    if low is None:
        return None
    values = [(low >> (i * 8)) & 0xFF for i in range(4)]
    high = backend.read(MSR_TURBO_RATIO_CORES)
    if high is not None:
        values += [(high >> (i * 8)) & 0xFF for i in range(4)]
    values = [v for v in values if v]
    return values or None


def _write_ratio_classic(backend: MsrBackend, ratios):
    values = [max(8, min(85, int(r))) for r in ratios[:8]]
    if not values:
        return False
    low = backend.read(MSR_TURBO_RATIO)
    if low is None:
        return False
    low_value = low & ~0xFFFFFFFF
    for i, ratio in enumerate(values[:4]):
        low_value |= ratio << (i * 8)
    if not backend.write(MSR_TURBO_RATIO, low_value):
        return False
    if len(values) > 4:
        high = backend.read(MSR_TURBO_RATIO_CORES)
        if high is None:
            return False
        high_value = high & ~0xFFFFFFFF
        for i, ratio in enumerate(values[4:8]):
            high_value |= ratio << (i * 8)
        return backend.write(MSR_TURBO_RATIO_CORES, high_value)
    return True


def read_turbo_ratios(backend: MsrBackend, arch: str = ""):
    """P 核倍频：12 代起按分组（0x1AD/0x1AE），更早平台 0x1AD=1-4 核、0x1AE=5-8 核。"""
    if arch in GROUP_RATIO_ARCH:
        return _read_ratio_table(backend, MSR_TURBO_RATIO, MSR_TURBO_RATIO_CORES, 16)
    return _read_ratio_classic(backend)


def write_turbo_ratios(backend: MsrBackend, ratios, arch: str = ""):
    if arch in GROUP_RATIO_ARCH:
        return _write_ratio_table(backend, MSR_TURBO_RATIO, MSR_TURBO_RATIO_CORES, ratios)
    return _write_ratio_classic(backend, ratios)


def read_ring_ratio(backend: MsrBackend):
    raw = backend.read(MSR_RING_RATIO)
    if raw is None:
        return None
    return (raw >> 8) & 0xFF, raw & 0xFF  # min, max


def read_uncore_ratio(backend: MsrBackend):
    """当前缓存(Ring)倍频（MSR 0x621 bits[6:0]，随负载实时变化）；读不到返回 None。"""
    raw = backend.read(MSR_UNCORE_PERF_STATUS)
    if raw is None:
        return None
    current = raw & 0x7F
    return current if 1 <= current <= 85 else None


def write_ring_max(backend: MsrBackend, maximum: int):
    raw = backend.read(MSR_RING_RATIO)
    if raw is None:
        return False
    maximum = max(8, min(60, int(maximum)))
    value = (raw & ~0xFF) | maximum
    return backend.write(MSR_RING_RATIO, value)


def write_ring_ratio(backend: MsrBackend, minimum: int, maximum: int):
    """同时写 Ring 最小/最大倍频（0x620 bits15:8 / 7:0）。"""
    raw = backend.read(MSR_RING_RATIO)
    if raw is None:
        return False
    minimum = max(8, min(60, int(minimum)))
    maximum = max(8, min(60, int(maximum)))
    if minimum > maximum:
        minimum = maximum
    value = (raw & ~0xFFFF) | (minimum << 8) | maximum
    return backend.write(MSR_RING_RATIO, value)


# ---------------- HWP / Speed Shift ----------------

def read_hwp(backend: MsrBackend):
    enable = backend.read(MSR_HWP_ENABLE)
    raw = backend.read(MSR_HWP_REQUEST)
    if raw is None:
        return None
    return {
        "enabled": bool(enable is not None and (enable & 1)),
        "epp": (raw >> 24) & 0xFF,
        "min": raw & 0xFF,
        "max": (raw >> 8) & 0xFF,
        "desired": (raw >> 16) & 0xFF,
    }


def write_hwp_request(backend: MsrBackend, epp=None, hmin=None, hmax=None,
                      desired=None, cpu_count: int = 0, indices=None):
    """写 IA32_HWP_REQUEST：EPP / 最小 / 最大 / 期望性能级别。

    - indices 指定要写的逻辑核（P/E 分开锁频时用），不传则写 0..cpu_count-1
    - 每个逻辑核单独写，写前 pin 到该核，否则只会落在当前核上
    - 返回写入失败的核心编号列表（空列表表示全部成功）
    """
    cores = list(indices) if indices is not None else range(max(1, int(cpu_count or 1)))
    failed = []
    for cpu in cores:
        old = pin_cpu(cpu)
        try:
            raw = backend.read(MSR_HWP_REQUEST)
            if raw is None:
                failed.append(cpu)
                continue
            value = raw
            if epp is not None:
                value = (value & ~(0xFF << 24)) | ((max(0, min(255, int(epp)))) << 24)
            if desired is not None:
                value = (value & ~(0xFF << 16)) | ((max(0, min(255, int(desired)))) << 16)
            if hmax is not None:
                value = (value & ~(0xFF << 8)) | ((max(0, min(255, int(hmax)))) << 8)
            if hmin is not None:
                value = (value & ~0xFF) | max(0, min(255, int(hmin)))
            if not backend.write(MSR_HWP_REQUEST, value):
                failed.append(cpu)
        finally:
            restore_affinity(old)
    return failed


def read_hwp_at(backend: MsrBackend, cpu: int):
    """读取指定逻辑核的 HWP 请求（min/max/desired/epp）；失败返回 None。"""
    old = pin_cpu(cpu)
    try:
        raw = backend.read(MSR_HWP_REQUEST)
    finally:
        restore_affinity(old)
    if raw is None:
        return None
    return {
        "min": raw & 0xFF,
        "max": (raw >> 8) & 0xFF,
        "desired": (raw >> 16) & 0xFF,
        "epp": (raw >> 24) & 0xFF,
    }


def read_hwp_capability(backend: MsrBackend, cpu: int = 0):
    """读 IA32_HWP_CAPABILITY：highest/guaranteed/efficient/lowest 性能级别。"""
    old = pin_cpu(cpu)
    try:
        raw = backend.read(MSR_HWP_CAPABILITY)
    finally:
        restore_affinity(old)
    if raw is None:
        return None
    return {
        "highest": raw & 0xFF,
        "guaranteed": (raw >> 8) & 0xFF,
        "efficient": (raw >> 16) & 0xFF,
        "lowest": (raw >> 24) & 0xFF,
    }


def read_hwp_pkg_request(backend: MsrBackend):
    """读包级 HWP 请求（0x772），Windows 很少改写它，适合做真正的锁频约束。"""
    raw = backend.read(MSR_HWP_REQUEST_PKG)
    if raw is None:
        return None
    return {
        "min": raw & 0xFF,
        "max": (raw >> 8) & 0xFF,
        "desired": (raw >> 16) & 0xFF,
        "epp": (raw >> 24) & 0xFF,
    }


def write_hwp_pkg_request(backend: MsrBackend, hmin=None, hmax=None,
                          desired=None, epp=None):
    """写包级 HWP 请求（0x772），未给出的字段保持原值。"""
    raw = backend.read(MSR_HWP_REQUEST_PKG)
    if raw is None:
        return False
    value = raw
    if epp is not None:
        value = (value & ~(0xFF << 24)) | ((max(0, min(255, int(epp)))) << 24)
    if desired is not None:
        value = (value & ~(0xFF << 16)) | ((max(0, min(255, int(desired)))) << 16)
    if hmax is not None:
        value = (value & ~(0xFF << 8)) | ((max(0, min(255, int(hmax)))) << 8)
    if hmin is not None:
        value = (value & ~0xFF) | max(0, min(255, int(hmin)))
    return backend.write(MSR_HWP_REQUEST_PKG, value)


def write_hwp_lock(backend: MsrBackend, p_value, e_value, p_indices, e_indices, epp=None):
    """HWP 锁频：把 P / E 核的 min、max、desired 全部写成目标倍频。

    value 为 0 表示不控制该类核心；EPP 若给出会一起写入。
    返回 (failed, wrote_any)。
    """
    failed = []
    wrote = False
    for indices, value in ((p_indices, p_value), (e_indices, e_value)):
        if not value or not indices:
            continue
        wrote = True
        failed += write_hwp_request(backend, epp=epp, hmin=value, hmax=value,
                                    desired=value, indices=indices)
    return failed, wrote


def write_epp(backend: MsrBackend, epp: int, cpu_count: int):
    """只写 EPP（其它位保持原值）；返回是否全部核心成功。"""
    return not write_hwp_request(backend, epp=epp, cpu_count=cpu_count)


def set_hwp_enabled(backend: MsrBackend, enabled: bool):
    raw = backend.read(MSR_HWP_ENABLE)
    if raw is None:
        return False
    value = raw | 1 if enabled else raw & ~1
    return backend.write(MSR_HWP_ENABLE, value)


# ---------------- 开关 ----------------

def get_bit(backend: MsrBackend, msr: int, bit: int):
    raw = backend.read(msr)
    return None if raw is None else bool((raw >> bit) & 1)


def set_bit(backend: MsrBackend, msr: int, bit: int, value: bool):
    raw = backend.read(msr)
    if raw is None:
        return False
    new = (raw | (1 << bit)) if value else (raw & ~(1 << bit))
    return backend.write(msr, new)


def read_turbo_disabled(backend): return get_bit(backend, MSR_MISC_ENABLE, 38)
def set_turbo_disabled(backend, value): return set_bit(backend, MSR_MISC_ENABLE, 38, value)
def read_bd_prochot(backend): return get_bit(backend, MSR_POWER_CTL, 0)
def set_bd_prochot(backend, value): return set_bit(backend, MSR_POWER_CTL, 0, value)
def read_c1e(backend): return get_bit(backend, MSR_POWER_CTL, 1)
def set_c1e(backend, value): return set_bit(backend, MSR_POWER_CTL, 1, value)
def read_speedstep(backend): return get_bit(backend, MSR_MISC_ENABLE, 16)
def set_speedstep(backend, value): return set_bit(backend, MSR_MISC_ENABLE, 16, value)


def read_cstate_limit(backend: MsrBackend):
    raw = backend.read(MSR_PKG_CST_CONFIG)
    return None if raw is None else raw & 0xF


def set_cstate_limit(backend: MsrBackend, limit: int):
    raw = backend.read(MSR_PKG_CST_CONFIG)
    if raw is None:
        return False
    value = (raw & ~0xF) | max(0, min(8, int(limit)))
    return backend.write(MSR_PKG_CST_CONFIG, value)


def read_clock_mod(backend: MsrBackend):
    raw = backend.read(MSR_CLOCK_MOD)
    if raw is None:
        return None
    return bool((raw >> 4) & 1), raw & 0xF


def set_clock_mod(backend: MsrBackend, enabled: bool, duty: int):
    raw = backend.read(MSR_CLOCK_MOD)
    if raw is None:
        return False
    value = (raw & ~0x1F) | max(0, min(15, int(duty)))
    if enabled:
        value |= 1 << 4
    return backend.write(MSR_CLOCK_MOD, value)


def read_epb(backend: MsrBackend):
    raw = backend.read(MSR_ENERGY_PERF_BIAS)
    return None if raw is None else raw & 0xF


def set_epb(backend: MsrBackend, epb: int):
    raw = backend.read(MSR_ENERGY_PERF_BIAS)
    if raw is None:
        return False
    value = (raw & ~0xF) | max(0, min(15, int(epb)))
    return backend.write(MSR_ENERGY_PERF_BIAS, value)


# ---------------- 硬件常量缓存 ----------------
# 微码与 TEMP_TARGET(TjMax/PROCHOT 偏移)是开机后基本不变的硬件属性，但一次刷新里
# 概览页、设置页、采样器会重复读多次。这里缓存原始值，按 backend 身份区分
# （切换通道自动失效），写入相关 MSR 后显式失效。
_hw_cache = {"microcode": (None, None), "temp": (None, None)}


def _invalidate_temp_cache():
    _hw_cache["temp"] = (None, None)


def _cached_temp_raw(backend: MsrBackend):
    key = id(backend)
    cached_key, raw = _hw_cache["temp"]
    if cached_key == key:
        return raw
    raw = backend.read(MSR_TEMP_TARGET)
    _hw_cache["temp"] = (key, raw)
    return raw


def read_prochot_offset(backend: MsrBackend):
    raw = _cached_temp_raw(backend)
    return None if raw is None else (raw >> 24) & 0x3F


def set_prochot_offset(backend: MsrBackend, offset: int):
    raw = backend.read(MSR_TEMP_TARGET)
    if raw is None:
        return False
    value = (raw & ~(0x3F << 24)) | (max(0, min(63, int(offset))) << 24)
    ok = backend.write(MSR_TEMP_TARGET, value)
    if ok:
        _invalidate_temp_cache()
    return ok


# ---------------- 基础读取 ----------------

def read_tjmax(backend: MsrBackend):
    raw = _cached_temp_raw(backend)
    if raw is None:
        return 100
    value = (raw >> 16) & 0xFF
    return value if 0 < value < 120 else 100


def read_tjmax_raw(backend: MsrBackend):
    return _cached_temp_raw(backend)


def decode_voltage(raw):
    """IA32_PERF_STATUS bits[47:32] 为当前核心电压（1/8192 V）。"""
    if raw is None:
        return 0.0
    return ((raw >> 32) & 0xFFFF) / 8192.0


def read_voltage(backend: MsrBackend):
    return decode_voltage(backend.read(MSR_PERF_STATUS))


# ---------------- V/F Point ----------------

def read_vf_points(backend: MsrBackend, domain: int):
    points = []
    for index in range(12):
        ok, data, status = oc_mailbox(backend, 0x10, domain, index + 1, 0)
        if not ok or status != 0:
            break
        points.append(VfPoint(index, data & 0xFF, decode_offset_mv(data)))
    return points


def write_vf_point(backend: MsrBackend, domain: int, index: int, millivolts: int):
    enc = encode_offset(millivolts) & 0x7FF
    time.sleep(0.002)
    ok, _, status = oc_mailbox(backend, 0x11, domain, index + 1, enc << 21)
    if not ok or status != 0:
        return None
    actual = None
    for _ in range(4):
        time.sleep(0.003)
        for point in read_vf_points(backend, domain):
            if point.index == index:
                actual = point.offset_mv
        if actual is not None and abs(actual - millivolts) <= 1:
            break
    return actual


# ---------------- IccMax ----------------

def read_vr_topology(backend: MsrBackend):
    ok, topo, status = oc_mailbox(backend, 0x04, 0, 0, 0)
    return topo if ok and status == 0 else None


def vr_addr_for_domain(topology: int, domain: int):
    if domain in (0, 2, 5):
        return (topology & 0xF00) >> 8
    if domain in (1, 3):
        return (topology & 0x1E000) >> 13
    return -1


def read_iccmax(backend: MsrBackend, domain: int):
    topo = read_vr_topology(backend)
    if topo is None:
        return None
    vr = vr_addr_for_domain(topo, domain)
    if vr < 0:
        return None
    ok, data, status = oc_mailbox(backend, 0x16, vr, 0, 0)
    if not ok or status != 0:
        return None
    return (data & 0x7FF) / 4.0


def write_iccmax(backend: MsrBackend, domain: int, amps: float):
    topo = read_vr_topology(backend)
    if topo is None:
        return False, "读取 VR 拓扑失败"
    vr = vr_addr_for_domain(topo, domain)
    if vr < 0:
        return False, "该电压域不支持 IccMax"
    raw = max(4, min(0x7FF, int(round(amps * 4))))
    data = raw | (0x80000000 if raw == 0x7FF else 0)
    ok, _, status = oc_mailbox(backend, 0x17, vr, 0, data)
    if not ok or status != 0:
        return False, f"写入 IccMax 失败（status={status}）"
    return True, None


# ---------------- PL4 ----------------

def read_pl4(backend: MsrBackend):
    value = backend.read(MSR_PL4_CONTROL)
    if value is None:
        return Pl4Info(0.0, False, False)
    return Pl4Info((value & 0x1FFF) / 8.0, bool((value >> 31) & 1), True)


def write_pl4(backend: MsrBackend, watts: float):
    value = backend.read(MSR_PL4_CONTROL)
    if value is None:
        return False, "读取 MSR 0x601 失败"
    if (value >> 31) & 1:
        return False, "PL4 已被锁定（bit31）"
    raw = max(0, min(0x1FFF, int(round(watts * 8))))
    new = (value & ~0x1FFF) | raw
    if not backend.write(MSR_PL4_CONTROL, new):
        return False, "写入 PL4 失败"
    return True, None


# ---------------- E 核倍频 ----------------

def read_ecore_ratio(backend: MsrBackend):
    """E 核只有一个睿频组：返回 (倍频, 该组覆盖的 E 核数)。"""
    raw = backend.read(MSR_ECORE_RATIO)
    if raw is None:
        return None
    cores = None
    cores_raw = backend.read(MSR_ECORE_RATIO_CORES)
    if cores_raw is not None:
        cores = cores_raw & 0xFF
    return raw & 0xFF, cores


def write_ecore_ratio(backend: MsrBackend, ratio, cores):
    """写 E 核倍频：group0 覆盖全部 E 核（与 TS 的 Turbo Groups 一致）。"""
    ratio = max(8, min(85, int(ratio)))
    cores_raw = backend.read(MSR_ECORE_RATIO_CORES)
    if cores_raw is None:
        if backend.read(MSR_ECORE_RATIO) is None:
            return False
        return backend.write(MSR_ECORE_RATIO, ratio)
    if not backend.write(MSR_ECORE_RATIO, ratio):
        return False
    return backend.write(MSR_ECORE_RATIO_CORES, max(1, min(0xFF, int(cores))))


# ---------------- 微码 / TjMax / Ring Down Bin ----------------

def read_microcode(backend: MsrBackend):
    key = id(backend)
    cached_key, cached = _hw_cache["microcode"]
    if cached_key == key and cached is not None:
        return cached
    value = backend.read(0x8B)
    result = None
    if value:
        result = (value >> 32) & 0xFFFFFFFF
    if result is None and value == 0:
        backend.write(0x8B, 0)
        time.sleep(0.001)
        value = backend.read(0x8B)
        if value:
            result = (value >> 32) & 0xFFFFFFFF
    # PawnIO 模块可能不允许 0x8B，回退到注册表里的 Update Revision
    if result is None:
        result = _microcode_registry()
    _hw_cache["microcode"] = (key, result)
    return result


def _microcode_registry():
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                            r"HARDWARE\DESCRIPTION\System\CentralProcessor\0") as key:
            raw = winreg.QueryValueEx(key, "Update Revision")[0]
        if isinstance(raw, (bytes, bytearray)) and len(raw) >= 4:
            return int.from_bytes(raw[:4], "little")
    except OSError:
        pass
    return 0


def read_ring_down_bin(backend: MsrBackend):
    value = backend.read(MSR_RING_RATIO)
    return None if value is None else bool((value >> 63) & 1)


def set_ring_down_bin(backend: MsrBackend, enabled: bool):
    value = backend.read(MSR_RING_RATIO)
    if value is None:
        return False
    new = (value | (1 << 63)) if enabled else (value & ~(1 << 63))
    return backend.write(MSR_RING_RATIO, new)


def probe_ring_down_bin_writable(backend: MsrBackend):
    value = backend.read(MSR_RING_RATIO)
    if value is None:
        return False, False
    cur = bool((value >> 63) & 1)
    new = (value & ~(1 << 63)) if cur else (value | (1 << 63))
    if not backend.write(MSR_RING_RATIO, new):
        return False, cur
    time.sleep(0.002)
    after = backend.read(MSR_RING_RATIO)
    ok = after is not None and bool((after >> 63) & 1) == (not cur)
    backend.write(MSR_RING_RATIO, value)
    time.sleep(0.002)
    return ok, cur


def set_tjmax(backend: MsrBackend, tjmax: int):
    value = backend.read(MSR_TEMP_TARGET)
    if value is None:
        return False, 0
    target = max(50, min(110, int(tjmax)))
    new = (value & ~(0xFF << 16)) | (target << 16)
    if not backend.write(MSR_TEMP_TARGET, new):
        return False, 0
    _invalidate_temp_cache()
    time.sleep(0.002)
    after = backend.read(MSR_TEMP_TARGET)
    actual = 0 if after is None else (after >> 16) & 0xFF
    return actual == target, actual


def probe_tjmax_writable(backend: MsrBackend):
    tjmax = read_tjmax(backend)
    value = backend.read(MSR_TEMP_TARGET)
    if value is None or (value >> 31) & 1:
        return False, tjmax
    test = tjmax - 1 if tjmax > 60 else tjmax + 1
    new = (value & ~(0xFF << 16)) | (test << 16)
    if not backend.write(MSR_TEMP_TARGET, new):
        return False, tjmax
    time.sleep(0.002)
    after = backend.read(MSR_TEMP_TARGET)
    ok = after is not None and ((after >> 16) & 0xFF) == test
    backend.write(MSR_TEMP_TARGET, value)
    _invalidate_temp_cache()
    time.sleep(0.002)
    return ok, tjmax
