"""Windows 电源计划：处理器相关设置（锁频靠 OS 自己顶频率，而不是拼 MSR）。"""
from __future__ import annotations

import re
import subprocess

CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
_SUB = "SUB_PROCESSOR"
# 最小 / 最大处理器状态、性能取向（EPP）、核心停泊下限
PROCTHROTTLEMIN = "PROCTHROTTLEMIN"
PROCTHROTTLEMAX = "PROCTHROTTLEMAX"
PERFEPP = "PERFEPP"
CPMINCORES = "0cc5b647-c1df-4637-891a-dec35c318583"


def _run(*args):
    try:
        return subprocess.run(["powercfg", *args], capture_output=True, timeout=8,
                              creationflags=CREATE_NO_WINDOW)
    except Exception:
        return None


def _decode(raw: bytes) -> str:
    for enc in ("utf-8", "gbk"):
        try:
            return raw.decode(enc)
        except UnicodeDecodeError:
            continue
    return raw.decode("gbk", errors="ignore")


def get_value(guid: str):
    """读取交流电源下某子项的百分比值；读不到返回 None。"""
    proc = _run("/query", "SCHEME_CURRENT", _SUB, guid)
    if proc is None or not proc.stdout:
        return None
    text = _decode(proc.stdout)
    match = re.search(r"交流电源设置索引[:：]\s*0x([0-9A-Fa-f]+)", text)
    if not match:
        match = re.search(r"0x([0-9A-Fa-f]{2,})", text)
    return int(match.group(1), 16) if match else None


def set_value(guid: str, percent: int) -> bool:
    """设置交流电源下某子项的百分比值，并立即生效。"""
    value = str(max(0, min(100, int(percent))))
    p1 = _run("/setacvalueindex", "SCHEME_CURRENT", _SUB, guid, value)
    if not (p1 and p1.returncode == 0):
        return False
    p2 = _run("/setactive", "SCHEME_CURRENT")
    return bool(p2 and p2.returncode == 0)


def get_min_state():
    """当前交流电源的“最小处理器状态”百分比；读不到返回 None。"""
    return get_value(PROCTHROTTLEMIN)


def set_min_state(percent: int) -> bool:
    """设置交流电源的最小处理器状态（0-100）。"""
    return set_value(PROCTHROTTLEMIN, percent)
