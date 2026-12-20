"""每核频率/负载/温度、封装功耗与限制原因采集。"""
from __future__ import annotations

import ctypes
import time
from ctypes import wintypes
from dataclasses import dataclass, field
from typing import List

from . import msr
from .backend import MsrBackend, pin_cpu, restore_affinity

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
ntdll = ctypes.WinDLL("ntdll")

kernel32.GetLogicalProcessorInformationEx.argtypes = [
    wintypes.DWORD, wintypes.LPVOID, ctypes.POINTER(wintypes.DWORD)]
kernel32.GetLogicalProcessorInformationEx.restype = wintypes.BOOL

ntdll.NtQuerySystemInformation.argtypes = [
    ctypes.c_int, wintypes.LPVOID, wintypes.ULONG, ctypes.POINTER(wintypes.ULONG)]
ntdll.NtQuerySystemInformation.restype = ctypes.c_long


@dataclass
class CoreSample:
    cpu: int
    is_p: bool
    mhz: float = 0.0
    load: float = 0.0
    temp: int = 0
    c0: float = 0.0
    voltage_v: float = 0.0


@dataclass
class Sample:
    cores: List[CoreSample] = field(default_factory=list)
    pkg_power_w: float = 0.0
    pp0_power_w: float = -1.0
    pp1_power_w: float = -1.0
    voltage_v: float = 0.0
    bclk_mhz: float = 100.0
    ring_mhz: float = 0.0  # Ring / 缓存当前频率（MSR 0x621）
    pkg_temp_c: int = 0
    tjmax: int = 100
    limit_reasons: int = 0
    ring_limit_reasons: int = 0
    gfx_limit_reasons: int = 0
    limit_history: int = 0
    p_count: int = 0
    e_count: int = 0


class _ProcessorPerfInfo(ctypes.Structure):
    _fields_ = [
        ("IdleTime", ctypes.c_int64),
        ("KernelTime", ctypes.c_int64),
        ("UserTime", ctypes.c_int64),
        ("DpcTime", ctypes.c_int64),
        ("InterruptTime", ctypes.c_int64),
        ("InterruptCount", ctypes.c_uint32),
    ]


def _topology():
    """返回 (p_logical, e_logical, p_physical, e_physical)。

    只有存在两种 EfficiencyClass 时才按混合架构拆分；老平台全部视为 P 核。
    物理核心数按 RelationProcessorCore 条目计数（超线程不会重复计）。
    """
    length = wintypes.DWORD(0)
    kernel32.GetLogicalProcessorInformationEx(0, None, ctypes.byref(length))
    if length.value == 0:
        return None, None, 0, 0
    buf = ctypes.create_string_buffer(length.value)
    if not kernel32.GetLogicalProcessorInformationEx(0, buf, ctypes.byref(length)):
        return None, None, 0, 0
    entries = []
    off = 0
    total = length.value
    while off + 8 <= total:
        rel = ctypes.c_uint32.from_buffer(buf, off).value
        size = ctypes.c_uint32.from_buffer(buf, off + 4).value
        if size <= 0:
            break
        if rel == 0:  # RelationProcessorCore
            eff = ctypes.c_ubyte.from_buffer(buf, off + 9).value
            group_count = ctypes.c_ushort.from_buffer(buf, off + 30).value
            cpus = []
            for g in range(group_count):
                mask = ctypes.c_size_t.from_buffer(buf, off + 32 + g * 16).value
                for cpu in range(64):
                    if mask & (1 << cpu):
                        cpus.append(cpu)
            entries.append((eff, cpus))
        off += size
    if not entries:
        return None, None, 0, 0
    hybrid = len({eff for eff, _cpus in entries}) > 1
    p_indices, e_indices = [], []
    p_cores = e_cores = 0
    for eff, cpus in entries:
        if not hybrid or eff > 0:
            p_indices.extend(cpus)
            p_cores += 1
        else:
            e_indices.extend(cpus)
            e_cores += 1
    return p_indices, e_indices, p_cores, e_cores


def _smt_representatives():
    """返回 {逻辑核号: 所在物理核的代表逻辑核号}。

    同一物理核的超线程(SMT)兄弟共享温度/电压/P-State，只需读其中一个，
    另一个复用结果即可；负载仍按逻辑核分别计算。代表取该物理核最小逻辑核号。
    识别失败时返回空字典，调用方退回逐逻辑核读取（行为与旧版一致）。
    """
    mapping = {}
    try:
        length = wintypes.DWORD(0)
        kernel32.GetLogicalProcessorInformationEx(0, None, ctypes.byref(length))
        if length.value == 0:
            return mapping
        buf = ctypes.create_string_buffer(length.value)
        if not kernel32.GetLogicalProcessorInformationEx(0, buf, ctypes.byref(length)):
            return mapping
        off, total = 0, length.value
        while off + 8 <= total:
            rel = ctypes.c_uint32.from_buffer(buf, off).value
            size = ctypes.c_uint32.from_buffer(buf, off + 4).value
            if size <= 0:
                break
            if rel == 0:  # RelationProcessorCore
                group_count = ctypes.c_ushort.from_buffer(buf, off + 30).value
                cpus = []
                for g in range(group_count):
                    mask = ctypes.c_size_t.from_buffer(buf, off + 32 + g * 16).value
                    for cpu in range(64):
                        if mask & (1 << cpu):
                            cpus.append(cpu)
                if cpus:
                    rep = min(cpus)
                    for cpu in cpus:
                        mapping[cpu] = rep
            off += size
    except Exception:
        return {}
    return mapping


class Sampler:
    def __init__(self, backend: MsrBackend, generation: int = 0):
        self.backend = backend
        self.generation = generation
        self.arch = ""
        self.cpu_count = 24
        try:
            self.cpu_count = len(os_cpu_list())
        except Exception:
            pass
        p, e, p_cores, e_cores = _topology()
        if p is None:
            p = list(range(self.cpu_count))
            e = []
            p_cores = self.cpu_count
            e_cores = 0
        self.p_indices = sorted(p)
        self.e_indices = sorted(e)
        self.p_count = len(self.p_indices)
        self.e_count = len(self.e_indices)
        self.p_cores = p_cores or self.p_count
        self.e_cores = e_cores
        # 物理核 -> 代表逻辑核：温度/频率按物理核共享，SMT 兄弟复用读数
        self._smt_rep = _smt_representatives()

        self._last_aperf = [0] * self.cpu_count
        self._last_mperf = [0] * self.cpu_count
        self._last_idle = [0] * self.cpu_count
        self._last_total = [0] * self.cpu_count
        self._last_tick = 0.0
        self._last_energy = 0
        self._last_energy_tick = 0.0
        self._last_pp0 = 0
        self._last_pp0_tick = 0.0
        self._last_pp1 = 0
        self._last_pp1_tick = 0.0
        self._initialized = False
        # 外频（BCLK）由外部提供（MCHBAR 0x5F60），默认 100MHz
        self.bclk_mhz = 100.0
        self.bclk_source = None
        self._bclk_external = None

    def next(self) -> Sample:
        s = Sample()
        s.tjmax = msr.read_tjmax(self.backend)
        s.p_count = self.p_count
        s.e_count = self.e_count
        if self.bclk_source is not None and self._bclk_external is None:
            try:
                value = self.bclk_source()
            except Exception:
                value = None
            if value:
                self._bclk_external = value
                self.bclk_mhz = value
        s.bclk_mhz = self.bclk_mhz
        # Ring / 缓存当前频率：0x621 读当前倍频 × BCLK，读不到保持 0
        uncore_ratio = msr.read_uncore_ratio(self.backend)
        if uncore_ratio:
            s.ring_mhz = uncore_ratio * self.bclk_mhz

        count = self.cpu_count
        size = ctypes.sizeof(_ProcessorPerfInfo)
        buf = ctypes.create_string_buffer(size * count)
        ret_len = wintypes.ULONG(0)
        status = ntdll.NtQuerySystemInformation(8, buf, size * count, ctypes.byref(ret_len))
        have_times = status == 0

        now = time.perf_counter()
        elapsed = now - self._last_tick if self._initialized and self._last_tick else 0.0

        p_set = set(self.p_indices)
        # 温度(THERM_STATUS)与频率/电压(PERF_STATUS)是物理核级的，同一物理核的
        # SMT 兄弟共享；只对代表逻辑核读取一次，兄弟复用。MPERF 是每逻辑核独立
        # 计数（用于各核 c0），必须每核都读，不能复用。
        core_shared = {}  # rep -> (therm, pstatus)
        smt_rep = getattr(self, "_smt_rep", {})
        for i in range(count):
            cs = CoreSample(cpu=i, is_p=i in p_set)
            rep = smt_rep.get(i, i)
            old = pin_cpu(i)
            try:
                mperf = self.backend.read(msr.MSR_MPERF)
                if rep == i:
                    therm = self.backend.read(msr.MSR_THERM_STATUS)
                    pstatus = self.backend.read(msr.MSR_PERF_STATUS)
                    core_shared[rep] = (therm, pstatus)
                elif rep in core_shared:
                    therm, pstatus = core_shared[rep]
                else:
                    # 兜底：代表核尚未采到（理论上不会发生，rep 取最小逻辑核号）
                    therm = self.backend.read(msr.MSR_THERM_STATUS)
                    pstatus = self.backend.read(msr.MSR_PERF_STATUS)
            finally:
                restore_affinity(old)

            if therm is not None:
                readout = (therm >> 16) & 0x7F
                temp = s.tjmax - readout
                cs.temp = temp if 0 <= temp <= 120 else 0
            cs.voltage_v = msr.decode_voltage(pstatus)
            # 频率用当前 P-State 倍频 × 100MHz 估算，和 HWMonitor/CPU-Z 一致；
            # APERF/MPERF 在深度 C-State 会停止计数，算出来只有几 MHz，不能用
            if pstatus is not None:
                ratio = (pstatus >> 8) & 0xFF
                if 0 < ratio < 90:
                    cs.mhz = ratio * self.bclk_mhz

            if self._initialized and mperf is not None and elapsed > 0.05:
                dm = (mperf - self._last_mperf[i]) & 0xFFFFFFFFFFFFFFFF
                if dm > 0xFFFFFFFF:
                    dm &= 0xFFFFFFFF
                c0 = dm / elapsed / 1e6 / 10.0
                cs.c0 = max(0.0, min(100.0, c0))
            self._last_mperf[i] = mperf or 0

            if have_times:
                info = _ProcessorPerfInfo.from_buffer(buf, i * size)
                total = info.KernelTime + info.UserTime
                if self._initialized:
                    didle = info.IdleTime - self._last_idle[i]
                    dtotal = total - self._last_total[i]
                    if dtotal > 0:
                        cs.load = max(0.0, min(100.0, 100.0 * (dtotal - didle) / dtotal))
                self._last_idle[i] = info.IdleTime
                self._last_total[i] = total
            s.cores.append(cs)

        pkg_therm = self.backend.read(msr.MSR_PKG_THERM_STATUS)
        if pkg_therm is not None:
            s.pkg_temp_c = s.tjmax - ((pkg_therm >> 16) & 0x7F)
        s.voltage_v = msr.read_voltage(self.backend)

        energy_unit = 1.0 / 16384.0
        units = self.backend.read(msr.MSR_RAPL_UNIT)
        if units is not None:
            energy_unit = 2.0 ** (-((units >> 8) & 0x1F))

        energy = self.backend.read(msr.MSR_PKG_ENERGY)
        if energy is not None:
            if self._initialized and self._last_energy_tick:
                dt = now - self._last_energy_tick
                delta = (energy - self._last_energy) & 0xFFFFFFFF
                if dt > 0:
                    s.pkg_power_w = delta * energy_unit / dt
            self._last_energy = energy
            self._last_energy_tick = now

        pp0 = self.backend.read(msr.MSR_PP0_ENERGY)
        if pp0 is not None:
            if self._initialized and self._last_pp0_tick:
                dt = now - self._last_pp0_tick
                delta = (pp0 - self._last_pp0) & 0xFFFFFFFF
                if dt > 0:
                    s.pp0_power_w = delta * energy_unit / dt
            self._last_pp0 = pp0
            self._last_pp0_tick = now

        pp1 = self.backend.read(msr.MSR_PP1_ENERGY)
        if pp1 is not None:
            if self._initialized and self._last_pp1_tick:
                dt = now - self._last_pp1_tick
                delta = (pp1 - self._last_pp1) & 0xFFFFFFFF
                if dt > 0:
                    s.pp1_power_w = delta * energy_unit / dt
            self._last_pp1 = pp1
            self._last_pp1_tick = now

        core_msr, gfx_msr, ring_msr = msr.limit_msrs(self.generation, self.arch)
        s.limit_reasons = (self.backend.read(core_msr) or 0) if core_msr else 0
        s.gfx_limit_reasons = (self.backend.read(gfx_msr) or 0) if gfx_msr else 0
        s.ring_limit_reasons = (self.backend.read(ring_msr) or 0) if ring_msr else 0

        self._last_tick = now
        self._initialized = True
        return s


def os_cpu_list():
    import os
    return list(range(os.cpu_count() or 0))
