"""通过 PowerShell CIM 读取整机信息（后台线程调用）。"""
from __future__ import annotations

import json
import re
import subprocess
import winreg

CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)

_CODENAMES = {
    1: "Nehalem", 2: "Sandy Bridge", 3: "Ivy Bridge", 4: "Haswell", 5: "Broadwell",
    6: "Skylake", 7: "Kaby Lake", 8: "Coffee Lake", 9: "Coffee Lake Refresh",
    10: "Comet Lake", 11: "Tiger Lake", 12: "Alder Lake", 13: "Raptor Lake",
    14: "Raptor Lake Refresh",
}


# Xeon E3 / E5 / E7 的 "vN" 版本号 -> 微架构
_XEON_E3_VERSIONS = {
    1: ("sandybridge", "Sandy Bridge"), 2: ("ivybridge", "Ivy Bridge"),
    3: ("haswell", "Haswell"), 4: ("broadwell", "Broadwell"),
    5: ("skylake", "Skylake"), 6: ("skylake", "Skylake"),
}
_XEON_E57_VERSIONS = {
    1: ("sandybridge", "Sandy Bridge"), 2: ("ivybridge", "Ivy Bridge"),
    3: ("haswell", "Haswell"), 4: ("broadwell", "Broadwell"),
}
# 可扩展 Xeon（Bronze/Silver/Gold/Platinum xNNNN）：型号第二位数字 = 第几代
_XEON_SCALABLE = {
    1: ("skylakex", "Skylake-X"), 2: ("cascadelakex", "Cascade Lake-X"),
    3: ("icelake", "Ice Lake"),
}


def _xeon_arch(upper: str):
    """Xeon 系列（E3/E5/E7、E-21xx、W-、D-、Scalable、老 3/5/7 系列）。"""
    match = re.search(r"\bE3-\d{4}\s*V(\d)", upper)
    if match:
        return _XEON_E3_VERSIONS.get(int(match.group(1)), ("skylake", "Skylake"))
    if re.search(r"\bE3-\d{4}", upper):
        return "sandybridge", "Sandy Bridge"
    match = re.search(r"\bE[57]-\d{4}\s*V(\d)", upper)
    if match:
        return _XEON_E57_VERSIONS.get(int(match.group(1)), ("broadwell", "Broadwell"))
    if re.search(r"\bE[57]-\d{4}", upper):
        return "sandybridge", "Sandy Bridge"
    # Xeon E-2100/2200（Coffee Lake）/ E-2300（Rocket Lake）
    match = re.search(r"\bE-(\d{2})\d{2}[A-Z]{0,2}\b", upper)
    if match:
        return ("rocketlake", "Rocket Lake") if int(match.group(1)) >= 23 \
            else ("coffeelake", "Coffee Lake")
    # Xeon W-21xx / 22xx / 33xx / 24xx / 34xx
    match = re.search(r"\bW-(\d{2})\d{2}[A-Z]{0,2}\b", upper)
    if match:
        return {
            21: ("skylakex", "Skylake-X"),
            22: ("cascadelakex", "Cascade Lake-X"),
            33: ("icelake", "Ice Lake"),
            24: ("sapphirerapids", "Sapphire Rapids"),
            34: ("sapphirerapids", "Sapphire Rapids"),
        }.get(int(match.group(1)), ("sapphirerapids", "Sapphire Rapids"))
    # Xeon D-15xx（Broadwell-DE）/ D-21xx（Skylake-DE）/ D-27xx（Ice Lake-DE）
    match = re.search(r"\bD-(\d{2})\d{2}[A-Z]{0,2}\b", upper)
    if match:
        return {
            15: ("broadwell", "Broadwell"),
            21: ("skylake", "Skylake"),
            27: ("icelake", "Ice Lake"),
        }.get(int(match.group(1)), ("icelake", "Ice Lake"))
    # 可扩展 Xeon：Bronze 3204 / Silver 4314 / Gold 6248R / Platinum 8380
    match = re.search(r"(PLATINUM|GOLD|SILVER|BRONZE)\s+\d(\d)\d{2}", upper)
    if match:
        return _XEON_SCALABLE.get(int(match.group(2)), ("sapphirerapids", "Sapphire Rapids"))
    # 老 Xeon：E5620 / X5650 / X3470 等（Nehalem / Westmere）
    if re.search(r"\b[EXWL]?[357]\d{3}\b", upper):
        return "nehalem", "Nehalem"
    return "xeon", "Xeon"


def _entry_arch(upper: str):
    """Atom / Pentium / Celeron 等非酷睿型号；识别不了返回 unknown（由运行时探测决定）。"""
    if "ATOM" in upper:
        return "atom", "Atom"
    match = re.search(r"\bN(\d{2,4})\b", upper)
    if match:
        # N50/N95/N97/N100/N200/N305 = Alder Lake-N；N4xxx/N5xxx/N6xxx = Jasper Lake
        return ("alderlaken", "Alder Lake-N") if int(match.group(1)) <= 350 \
            else ("jasperlake", "Jasper Lake")
    if re.search(r"\bG[67]\d{3}\b", upper):
        # Pentium Gold G7xxx / Celeron G6xxx（Alder Lake 核心）
        return "alderlake", "Alder Lake"
    if "PENTIUM" in upper or "CELERON" in upper:
        # Pentium 4 / Pentium D 是 NetBurst，其余 E 系列等按 Core 2 平台处理
        if re.search(r"PENTIUM\(R\)\s*(4|D)\b", upper) or "PENTIUM 4" in upper \
                or "PENTIUM D" in upper:
            return "netburst", "NetBurst"
        return "core2", "Core 2"
    return "unknown", ""


def cpu_arch(name: str):
    """按微架构返回 (arch_key, 显示名)，比只看代数更准确。"""
    upper = (name or "").upper()
    if "AMD" in upper or "RYZEN" in upper:
        return "amd", "AMD"
    if "ULTRA" in upper:
        digits = re.search(r"ULTRA\s*\d\s*(\d{3})", upper)
        model = int(digits.group(1)) if digits else 0
        suffix = re.search(r"ULTRA\s*\d\s*\d{3}\s*([A-Z]+)", upper)
        suffix_text = suffix.group(1) if suffix else ""
        if suffix_text.startswith("V"):
            return "lunarlake", "Lunar Lake"
        if model >= 200:
            return "arrowlake", "Arrow Lake"
        return "meteorlake", "Meteor Lake"
    if "XEON" in upper:
        return _xeon_arch(upper)
    if "CORE(TM)2" in upper or "CORE 2" in upper or "CORE2" in upper:
        return "core2", "Core 2"
    # 新品牌命名（13/14 代起，无 i 前缀）：Core 5 120U / Core 7 150U / Core 7 240H
    # 型号 2xx = 14 代 Raptor Lake Refresh，1xx = 13 代 Raptor Lake
    new_brand = re.search(r"CORE(?:\(TM\))?\s*[3579]\s+(\d{3})[A-Z]", upper)
    if new_brand:
        model_num = int(new_brand.group(1))
        if model_num >= 200:
            return "raptorlake", "Raptor Lake Refresh"
        return "raptorlake", "Raptor Lake"
    match = re.search(r"I[3579]-(\d{3,5})([A-Z]*)", upper)
    if not match:
        return _entry_arch(upper)
    digits, suffix = match.group(1), match.group(2)
    if len(digits) >= 5:
        generation = int(digits[:2])
    elif len(digits) == 4:
        generation = int(digits[:2]) if digits[:2] in ("10", "11", "12", "13", "14") else int(digits[0])
    else:
        generation = 1
    # HEDT（X / XE 后缀）：7-9 代为 Skylake-X，10 代为 Cascade Lake-X，
    # 与桌面同代 MSR 布局不同（无 E 核、倍频为经典 8 档），必须在代数分支前判断
    if suffix in ("X", "XE") and 7 <= generation <= 10:
        if generation == 10:
            return "cascadelakex", "Cascade Lake-X"
        return "skylakex", "Skylake-X"
    # X79 / X99 HEDT：i7-4960X（Ivy Bridge-E）、58xx/59xxK（Haswell-E）、
    # 68xx/69xxK 与 6950X（Broadwell-E），桌面同代编号会落到错误的 MSR 表
    if suffix == "X" and generation == 4:
        return "ivybridge", "Ivy Bridge"
    if generation == 5 and digits[:2] in ("58", "59"):
        return "haswell", "Haswell"
    if generation == 6 and digits[:2] in ("68", "69"):
        return "broadwell", "Broadwell"
    if generation == 10:
        return ("icelake", "Ice Lake") if "G" in suffix else ("cometlake", "Comet Lake")
    if generation == 11:
        if "G" in suffix or "H" in suffix:
            return "tigerlake", "Tiger Lake"
        return "rocketlake", "Rocket Lake"
    table = {
        1: ("nehalem", "Nehalem"),
        2: ("sandybridge", "Sandy Bridge"),
        3: ("ivybridge", "Ivy Bridge"),
        4: ("haswell", "Haswell"),
        5: ("broadwell", "Broadwell"),
        6: ("skylake", "Skylake"),
        7: ("kabylake", "Kaby Lake"),
        8: ("coffeelake", "Coffee Lake"),
        9: ("coffeelake", "Coffee Lake Refresh"),
        12: ("alderlake", "Alder Lake"),
        13: ("raptorlake", "Raptor Lake"),
        14: ("raptorlake", "Raptor Lake Refresh"),
    }
    return table.get(generation, ("unknown", ""))


def cpu_generation(name: str):
    """从 CPU 名称解析代数：返回 (代际, 代号)；AMD/Core Ultra 返回字符串标记。

    非酷睿 i 系列（Xeon / Core 2 / Atom / Pentium / Celeron / 新 Core 3-7）
    没有桌面代数，返回 (None, None)，界面直接用 cpu_arch 的微架构名。
    """
    upper = (name or "").upper()
    if "AMD" in upper or "RYZEN" in upper:
        return "amd", "AMD"
    if "ULTRA" in upper:
        return "ultra", "Core Ultra"
    # 新品牌命名：Core 5 120U / Core 7 240H（无 i 前缀）
    # 型号 2xx = 14 代 RPL Refresh，1xx = 13 代 RPL
    new_brand = re.search(r"CORE(?:\(TM\))?\s*[3579]\s+(\d{3})[A-Z]", upper)
    if new_brand:
        gen = 14 if int(new_brand.group(1)) >= 200 else 13
        return gen, _CODENAMES.get(gen)
    match = re.search(r"I[3579]-(\d{3,5})", upper)
    if not match:
        return None, None
    digits = match.group(1)
    if len(digits) >= 5:
        generation = int(digits[:2])
    elif len(digits) == 4:
        generation = int(digits[:2]) if digits[:2] in ("10", "11", "12", "13", "14") else int(digits[0])
    else:
        generation = 1
    return generation, _CODENAMES.get(generation)

_PS = r"""
$ErrorActionPreference = 'SilentlyContinue'
$cs  = Get-CimInstance Win32_ComputerSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$bb  = Get-CimInstance Win32_BaseBoard | Select-Object -First 1
$bios= Get-CimInstance Win32_BIOS
$os  = Get-CimInstance Win32_OperatingSystem
$gpu = (Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name }) -join ' + '
$netAdapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object {
    $_.InterfaceDescription -notmatch 'Bluetooth|Virtual|VMware|VirtualBox|Hyper-V|TAP|Loopback|WSL|VPN|Wi-Fi Direct|WAN Miniport|Kernel Debug'
})
if ($netAdapters.Count -gt 0) {
    $net = (($netAdapters | ForEach-Object { $_.InterfaceDescription } | Sort-Object -Unique) -join ' / ')
} else {
    $net = (Get-CimInstance Win32_NetworkAdapter -Filter "PhysicalAdapter=True" | Where-Object {
        $_.PNPDeviceID -notmatch '^(ROOT|SWD)\\' -and
        $_.Name -notmatch 'Virtual|VMware|VirtualBox|Hyper-V|TAP|Loopback|WSL|VPN|Bluetooth|Wi-Fi Direct|WAN Miniport|Kernel Debug'
    } | ForEach-Object { $_.Name }) -join ' / '
}
$mem = Get-CimInstance Win32_PhysicalMemory
$memText = (($mem | ForEach-Object { "$($_.Manufacturer) $([math]::Round($_.Capacity/1GB))GB $($_.Speed)MHz $($_.PartNumber)" }) -join '; ')
$memTotal = [math]::Round((($mem | Measure-Object -Property Capacity -Sum).Sum)/1GB)
$memSpeed = ($mem | Select-Object -First 1).Speed
$memType = ($mem | Select-Object -First 1).SMBIOSMemoryType
[pscustomobject]@{
  computer = $env:COMPUTERNAME
  manufacturer = $cs.Manufacturer
  model = $cs.Model
  cpu = $cpu.Name
  cores = $cpu.NumberOfCores
  threads = $cpu.NumberOfLogicalProcessors
  gpu = $gpu
  net = $net
  mem_text = $memText
  mem_total = $memTotal
  mem_speed = $memSpeed
  mem_type = $memType
  board = "$($bb.Manufacturer) $($bb.Product)".Trim()
  board_product = $bb.Product
  bios = $bios.SMBIOSBIOSVersion
  bios_date = $bios.ReleaseDate
  os = "$($os.Caption) $($os.Version) Build $($os.BuildNumber)"
} | ConvertTo-Json -Compress
"""


def read_registry_system():
    """从注册表读取 SMBIOS 系统信息（比 WMI 更具体，含子品牌/系列）。

    返回 dict：system_family / system_version / system_sku / system_product /
    system_manufacturer / baseboard_product 等；读不到返回空 dict。
    """
    keys = {
        "system_family": "SystemFamily",
        "system_version": "SystemVersion",
        "system_sku": "SystemSKU",
        "system_product": "SystemProductName",
        "system_manufacturer": "SystemManufacturer",
        "baseboard_product": "BaseBoardProduct",
        "baseboard_manufacturer": "BaseBoardManufacturer",
        "bios_version": "BIOSVersion",
    }
    result = {}
    try:
        k = winreg.OpenKey(
            winreg.HKEY_LOCAL_MACHINE,
            r"HARDWARE\DESCRIPTION\System\BIOS")
        for field, name in keys.items():
            try:
                value, _ = winreg.QueryValueEx(k, name)
                if isinstance(value, str) and value.strip():
                    result[field] = value.strip()
            except OSError:
                pass
        winreg.CloseKey(k)
    except Exception:
        pass
    return result


def read_oem_info():
    """读取 OEM 型号（HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\OEMInformation）。

    OEM 的 Model 通常是人类可读的完整型号（如 ThinkBook 16P G5 IRX），
    比 BIOS 的 SystemFamily 更直接，优先级更高。只取真正需要的 Model。
    """
    keys = {
        "oem_model": "Model",
    }
    result = {}
    try:
        k = winreg.OpenKey(
            winreg.HKEY_LOCAL_MACHINE,
            r"SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation")
        for field, name in keys.items():
            try:
                value, _ = winreg.QueryValueEx(k, name)
                if isinstance(value, str) and value.strip():
                    result[field] = value.strip()
            except OSError:
                pass
        winreg.CloseKey(k)
    except Exception:
        pass
    return result


def collect():
    data = {}
    try:
        proc = subprocess.run(
            ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", _PS],
            capture_output=True, timeout=20, creationflags=CREATE_NO_WINDOW)
        raw = proc.stdout or b""
        try:
            out = raw.decode("utf-8").strip()
        except UnicodeDecodeError:
            out = raw.decode("gbk", errors="replace").strip()
        if out:
            data = json.loads(out)
    except Exception:
        pass
    # 合并注册表系统信息（WMI 没有的字段补上，已有的不覆盖）
    try:
        reg = read_registry_system()
        for k, v in reg.items():
            if not data.get(k):
                data[k] = v
    except Exception:
        pass
    # 合并 OEM 信息（Model 等人类可读型号）
    try:
        oem = read_oem_info()
        for k, v in oem.items():
            if not data.get(k):
                data[k] = v
    except Exception:
        pass
    return data


def detect_arch(name: str):
    """统一识别：先按 CPU 名称正则，失败则用 CPUID 硬件信息兜底。

    返回 (arch_key, generation, label, source)：
      - arch_key: 微架构标识（alderlake/raptorlake/... 或 amd/unknown）
      - generation: 桌面代数 int，无桌面代数（Xeon/Atom/Core Ultra）为 None
      - label: 显示名
      - source: 'name'（名称识别）或 'cpuid'（CPUID 兜底）或 'unknown'
    CPU 名称被改/读不到时，名称正则会得到 unknown，此时用 CPUID 的
    family/model 直接判定微架构，避免功能降级。
    """
    arch_key, label = cpu_arch(name)
    gen, _codename = cpu_generation(name)
    gen_num = gen if isinstance(gen, int) else None
    if arch_key and arch_key != "unknown":
        return arch_key, gen_num, label, "name"
    # 名称识别失败 -> CPUID 兜底
    try:
        from . import cpuid
        cp_arch, cp_label = cpuid.arch_by_cpuid()
        if cp_arch and cp_arch != "unknown":
            if gen_num is None:
                gen_num = cpuid.generation_by_arch(cp_arch)
            return cp_arch, gen_num, cp_label or label, "cpuid"
    except Exception:
        pass
    return arch_key or "unknown", gen_num, label, "unknown"

