"""InpOutX64：端口 I/O 与物理内存访问（不提供 MSR 接口）。"""
from __future__ import annotations

import ctypes
import os
import time

from .backend import _resource, _sc


class InpOut:
    def __init__(self):
        self.dll = None
        self.dll_path = ""
        self.error = ""
        self._load()

    def _load(self):
        candidates = []
        try:
            candidates.append(_resource("InpOutx64.dll"))
        except Exception:
            pass
        candidates.extend([
            r"C:\Program Files\ThinkBook Toolkit\InpOutx64.dll",
            r"C:\Program Files\ThinkBook Toolkit\AmdPowerHelper\inpoutx64.dll",
            r"C:\Windows\System32\InpOutx64.dll",
        ])
        last = ""
        for path in candidates:
            if not path or not os.path.exists(path):
                continue
            try:
                dll = ctypes.WinDLL(path)
                dll.Inp32.argtypes = [ctypes.c_short]
                dll.Inp32.restype = ctypes.c_ubyte
                dll.Out32.argtypes = [ctypes.c_short, ctypes.c_ubyte]
                dll.Out32.restype = None
                dll.DlPortReadPortUshort.argtypes = [ctypes.c_ushort]
                dll.DlPortReadPortUshort.restype = ctypes.c_ushort
                dll.DlPortWritePortUshort.argtypes = [ctypes.c_ushort, ctypes.c_ushort]
                dll.DlPortWritePortUshort.restype = None
                dll.DlPortReadPortUlong.argtypes = [ctypes.c_ulong]
                dll.DlPortReadPortUlong.restype = ctypes.c_ulong
                dll.DlPortWritePortUlong.argtypes = [ctypes.c_ulong, ctypes.c_ulong]
                dll.DlPortWritePortUlong.restype = None
                dll.GetPhysLong.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32)]
                dll.GetPhysLong.restype = ctypes.c_bool
                dll.SetPhysLong.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
                dll.SetPhysLong.restype = ctypes.c_bool
                dll.MapPhysToLin.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.POINTER(ctypes.c_void_p)]
                dll.MapPhysToLin.restype = ctypes.c_void_p
                dll.UnmapPhysicalMemory.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
                dll.UnmapPhysicalMemory.restype = ctypes.c_bool
                dll.IsInpOutDriverOpen.argtypes = []
                dll.IsInpOutDriverOpen.restype = ctypes.c_int
                self.dll = dll
                self.dll_path = path
                break
            except Exception as exc:
                last = f"{path}: {exc}"
        if self.dll is None:
            self.error = last or "未找到 InpOutx64.dll"
            return
        if not self.is_open():
            _sc("start", "inpoutx64")
            time.sleep(0.4)
        if not self.is_open():
            self.error = "InpOutX64 驱动未运行（服务 inpoutx64 未安装或启动失败）"

    def is_open(self) -> bool:
        if self.dll is None:
            return False
        try:
            return bool(self.dll.IsInpOutDriverOpen())
        except Exception:
            return False

    def reload(self):
        self.error = ""
        self.dll = None
        self._load()

    # ---------- 端口 I/O ----------

    def read_port(self, port: int, width: int) -> int:
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        port = int(port) & 0xFFFF
        if width == 1:
            return int(self.dll.Inp32(port))
        if width == 2:
            return int(self.dll.DlPortReadPortUshort(port))
        return int(self.dll.DlPortReadPortUlong(port))

    def write_port(self, port: int, width: int, value: int):
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        port = int(port) & 0xFFFF
        if width == 1:
            self.dll.Out32(port, value & 0xFF)
        elif width == 2:
            self.dll.DlPortWritePortUshort(port, value & 0xFFFF)
        else:
            self.dll.DlPortWritePortUlong(port, value & 0xFFFFFFFF)

    # ---------- 物理内存 ----------

    def read_physical(self, address: int, length: int) -> bytes:
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        length = max(1, min(4096, int(length)))
        handle = ctypes.c_void_p()
        ptr = self.dll.MapPhysToLin(ctypes.c_void_p(int(address)), length, ctypes.byref(handle))
        if ptr:
            try:
                return ctypes.string_at(ptr, length)
            finally:
                try:
                    self.dll.UnmapPhysicalMemory(handle, ptr)
                except Exception:
                    pass
        # 映射失败时退回 4 字节读取
        if length >= 4:
            value = ctypes.c_uint32(0)
            if self.dll.GetPhysLong(ctypes.c_void_p(int(address)), ctypes.byref(value)):
                return bytes(value.value.to_bytes(4, "little"))
        raise RuntimeError("MapPhysToLin/GetPhysLong 读取失败（地址未对齐或被系统保护）")

    def read_physical_dword(self, address: int):
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        value = ctypes.c_uint32(0)
        if not self.dll.GetPhysLong(ctypes.c_void_p(int(address)), ctypes.byref(value)):
            raise RuntimeError("GetPhysLong 失败")
        return int(value.value)

    def write_physical_dword(self, address: int, value: int):
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        if not self.dll.SetPhysLong(ctypes.c_void_p(int(address)), int(value) & 0xFFFFFFFF):
            raise RuntimeError("SetPhysLong 失败")

    def write_physical(self, address: int, data: bytes):
        if not self.is_open():
            raise RuntimeError(self.error or "InpOutX64 驱动不可用")
        if not data:
            return
        handle = ctypes.c_void_p()
        ptr = self.dll.MapPhysToLin(ctypes.c_void_p(int(address)), len(data), ctypes.byref(handle))
        if not ptr:
            raise RuntimeError("MapPhysToLin 写入失败（地址未对齐或被系统保护）")
        try:
            ctypes.memmove(ptr, data, len(data))
        finally:
            try:
                self.dll.UnmapPhysicalMemory(handle, ptr)
            except Exception:
                pass

    def status_text(self) -> str:
        if self.dll is None:
            return self.error or "未找到 InpOutx64.dll"
        state = "驱动已打开" if self.is_open() else "驱动未打开"
        return f"{state} · {self.dll_path}"
