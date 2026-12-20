# -*- coding: utf-8 -*-
"""CPUID 硬件级识别（CPU 名称被改/读不到时的兜底）。

Windows x64 上通过 VirtualAlloc 分配可执行内存，放入一小段机器码执行
`cpuid` 指令。family/model 到微架构的映射来自 Intel 官方 CPUID 列表
（intel/powertelemetry cpumodel 与 Intel 受影响处理器表）。
"""
from __future__ import annotations

import ctypes
from ctypes import wintypes

# family 6 的 model -> (arch_key, 显示名)
# 同一微架构的桌面/移动/HEDT 变体映射到同一个 arch key。
_FAM6_MODELS = {
    # Core 2 / Nehalem / Westmere
    0x0E: ("core2", "Core 2"), 0x0F: ("core2", "Core 2"),
    0x16: ("core2", "Core 2"), 0x17: ("core2", "Core 2"),
    0x1D: ("core2", "Core 2"),
    0x1E: ("nehalem", "Nehalem"), 0x1F: ("nehalem", "Nehalem"),
    0x2E: ("nehalem", "Nehalem"), 0x25: ("nehalem", "Westmere"),
    0x2C: ("nehalem", "Westmere"), 0x2F: ("nehalem", "Westmere"),
    # Sandy / Ivy
    0x2A: ("sandybridge", "Sandy Bridge"), 0x2D: ("sandybridge", "Sandy Bridge"),
    0x3A: ("ivybridge", "Ivy Bridge"), 0x3E: ("ivybridge", "Ivy Bridge"),
    # Haswell / Broadwell
    0x3C: ("haswell", "Haswell"), 0x3F: ("haswell", "Haswell"),
    0x45: ("haswell", "Haswell"), 0x46: ("haswell", "Haswell"),
    0x3D: ("broadwell", "Broadwell"), 0x4F: ("broadwell", "Broadwell"),
    0x47: ("broadwell", "Broadwell"), 0x56: ("broadwell", "Broadwell"),
    # Skylake 系（含 Kaby/Coffee/Comet）
    0x4E: ("skylake", "Skylake"), 0x5E: ("skylake", "Skylake"),
    0x55: ("skylakex", "Skylake-X"),
    0x8E: ("kabylake", "Kaby Lake"), 0x9E: ("kabylake", "Kaby Lake"),
    0xA5: ("cometlake", "Comet Lake"), 0xA6: ("cometlake", "Comet Lake"),
    0x66: ("skylake", "Cannon Lake"),
    # Ice / Tiger / Rocket Lake
    0x6A: ("icelake", "Ice Lake"), 0x6C: ("icelake", "Ice Lake"),
    0x7D: ("icelake", "Ice Lake"), 0x7E: ("icelake", "Ice Lake"),
    0x9D: ("icelake", "Ice Lake"),
    0x8C: ("tigerlake", "Tiger Lake"), 0x8D: ("tigerlake", "Tiger Lake"),
    0xA7: ("rocketlake", "Rocket Lake"),
    # 12/13/14 代
    0x97: ("alderlake", "Alder Lake"), 0x9A: ("alderlake", "Alder Lake"),
    0xB7: ("raptorlake", "Raptor Lake"), 0xBA: ("raptorlake", "Raptor Lake"),
    0xBF: ("raptorlake", "Raptor Lake"),
    # Core Ultra
    0xAC: ("meteorlake", "Meteor Lake"), 0xAA: ("meteorlake", "Meteor Lake"),
    0xC5: ("arrowlake", "Arrow Lake"), 0xC6: ("arrowlake", "Arrow Lake"),
    0xB5: ("arrowlake", "Arrow Lake"),
    0xBD: ("lunarlake", "Lunar Lake"),
    # Xeon Scalable / Sapphire Rapids
    0x8F: ("sapphirerapids", "Sapphire Rapids"),
    0xCF: ("sapphirerapids", "Sapphire Rapids"),
    0xAD: ("sapphirerapids", "Granite Rapids"),
    # Atom 衍生（低功耗，功能受限）
    0x1C: ("atom", "Atom"), 0x26: ("atom", "Atom"),
    0x36: ("atom", "Atom"), 0x27: ("atom", "Atom"),
    0x35: ("atom", "Atom"), 0x37: ("atom", "Atom"),
    0x4D: ("atom", "Atom"), 0x4A: ("atom", "Atom"),
    0x5A: ("atom", "Atom"), 0x4C: ("atom", "Atom"),
    0x75: ("atom", "Atom"), 0x5C: ("atom", "Atom"),
    0x5F: ("atom", "Atom"), 0x7A: ("jasperlake", "Jasper Lake"),
    0x86: ("atom", "Atom"), 0x96: ("atom", "Atom"),
    0x9C: ("jasperlake", "Jasper Lake"),
    0xBE: ("alderlaken", "Alder Lake-N"), 0xB6: ("atom", "Atom"),
    0xAF: ("atom", "Atom"),
}

# x64 CPUID stub: push rbx; mov rax,rcx; mov rcx,rdx; cpuid;
# mov [r8],eax; mov [r8+4],ebx; mov [r8+8],ecx; mov [r8+12],edx; pop rbx; ret
_CPUID_CODE = bytes.fromhex("534889c84889d10fa241890041895804418948084189500c5bc3")
_FN = None


def _get_cpuid_fn():
    global _FN
    if _FN is not None:
        return _FN
    if ctypes.sizeof(ctypes.c_void_p) != 8:  # 仅支持 x64
        return None
    try:
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.VirtualAlloc.argtypes = [wintypes.LPVOID, ctypes.c_size_t,
                                          wintypes.DWORD, wintypes.DWORD]
        kernel32.VirtualAlloc.restype = wintypes.LPVOID
        addr = kernel32.VirtualAlloc(None, 64, 0x1000 | 0x2000, 0x40)
        if not addr:
            return None
        ctypes.memmove(addr, _CPUID_CODE, len(_CPUID_CODE))
        proto = ctypes.WINFUNCTYPE(None, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p)
        _FN = proto(addr)
        return _FN
    except Exception:
        return None


def cpuid(leaf, subleaf=0):
    """返回 CPUID 的 [eax, ebx, ecx, edx]；失败返回 None。"""
    fn = _get_cpuid_fn()
    if fn is None:
        return None
    try:
        regs = (ctypes.c_uint32 * 4)()
        fn(leaf, subleaf, ctypes.cast(regs, ctypes.c_void_p))
        return [regs[i] for i in range(4)]
    except Exception:
        return None


def cpu_signature():
    """返回 (vendor, family, model, stepping)；失败返回 None。"""
    leaf0 = cpuid(0)
    if leaf0 is None:
        return None
    # CPUID leaf0: EBX="Genu", EDX="ineI", ECX="ntel" -> GenuineIntel
    vendor = "".join(leaf0[i].to_bytes(4, "little").decode("ascii", "replace")
                     for i in (1, 3, 2))
    leaf1 = cpuid(1)
    if leaf1 is None:
        return None
    eax = leaf1[0]
    stepping = eax & 0xF
    model = (eax >> 4) & 0xF
    family = (eax >> 8) & 0xF
    ext_model = (eax >> 16) & 0xF
    ext_family = (eax >> 20) & 0xFF
    full_family = family + ext_family if family == 0xF else family
    full_model = model + (ext_model << 4) if family in (0x6, 0xF) else model
    return vendor, full_family, full_model, stepping


def arch_by_cpuid():
    """用 CPUID 判定微架构，返回 (arch_key, 显示名)；无法判定返回 (None, None)。"""
    sig = cpu_signature()
    if sig is None:
        return None, None
    vendor, family, model, _step = sig
    if "AuthenticAMD" in vendor or "AMD" in vendor:
        return "amd", "AMD"
    if "GenuineIntel" not in vendor and "Intel" not in vendor:
        return None, None
    if family == 6:
        return _FAM6_MODELS.get(model, (None, None))
    return None, None


def generation_by_arch(arch_key):
    """从 arch key 反推桌面代数（供 cpu_gen 使用）；无桌面代数返回 None。"""
    mapping = {
        "nehalem": 1, "sandybridge": 2, "ivybridge": 3,
        "haswell": 4, "broadwell": 5, "skylake": 6, "kabylake": 7,
        "coffeelake": 8, "cometlake": 10, "icelake": 10,
        "tigerlake": 11, "rocketlake": 11,
        "alderlake": 12, "raptorlake": 13,
    }
    return mapping.get(arch_key)
