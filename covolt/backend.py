"""MSR 读写后端：PawnIO（ACE 环境优先）与 WinRing0（回退）。"""
from __future__ import annotations

import ctypes
import os
import shutil
import subprocess
import sys
import time
from ctypes import wintypes

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value

kernel32.CreateFileW.argtypes = [
    wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
    wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE,
]
kernel32.CreateFileW.restype = wintypes.HANDLE
kernel32.DeviceIoControl.argtypes = [
    wintypes.HANDLE, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
    wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), wintypes.LPVOID,
]
kernel32.DeviceIoControl.restype = wintypes.BOOL
kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.CloseHandle.restype = wintypes.BOOL
kernel32.GetCurrentThread.restype = wintypes.HANDLE
kernel32.SetThreadAffinityMask.argtypes = [wintypes.HANDLE, ctypes.c_size_t]
kernel32.SetThreadAffinityMask.restype = ctypes.c_size_t


class MsrError(Exception):
    pass


class MsrBackend:
    name = "none"

    def read(self, msr: int):
        raise NotImplementedError

    def write(self, msr: int, value: int) -> bool:
        raise NotImplementedError

    def close(self):
        pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


class WinRing0Backend(MsrBackend):
    """由 Co-Volt 自己的 CoVoltWinRing0 服务提供，不再依赖 IntelUndervoltWinRing0。"""
    name = "Co-Volt WinRing0"
    SERVICE_NAME = "CoVoltWinRing0"
    IOCTL_READ_MSR = 0x9C402084
    IOCTL_WRITE_MSR = 0x9C402088
    DEVICE = r"\\.\WinRing0_1_2_0"

    class _WriteIn(ctypes.Structure):
        _pack_ = 1
        _fields_ = [("msr", ctypes.c_uint32), ("value", ctypes.c_uint64)]

    def __init__(self):
        self.note = ""
        self._service_error = ""
        # 始终先确保设备由 CoVoltWinRing0 持有，而不是旧的 WinRing0 服务
        self._prepare_service()
        if self._service_error:
            raise MsrError(f"CoVoltWinRing0 不可用：{self._service_error}")
        self.handle = None
        for _ in range(10):
            self.handle = self._open_device()
            if self.handle and self.handle != INVALID_HANDLE_VALUE:
                break
            time.sleep(0.3)
        if not self.handle or self.handle == INVALID_HANDLE_VALUE:
            err = ctypes.get_last_error()
            extra = self._service_error or "CoVoltWinRing0 服务已启动但设备仍无法打开"
            raise MsrError(
                f"打开 {self.DEVICE} 失败（Win32 错误 {err}）。{extra}")

    def _prepare_service(self):
        try:
            driver = _ensure_winring0_driver()
        except Exception as exc:
            self._service_error = str(exc)
            return
        code, out = _sc("query", self.SERVICE_NAME)
        if code == 0 and "RUNNING" in out.upper():
            self.note = "使用 CoVoltWinRing0 服务"
            return
        if code != 0:
            code, out = _sc("create", self.SERVICE_NAME, "type=", "kernel",
                            "start=", "demand", "binPath=", "\\??\\" + driver)
            if code not in (0, 1073):
                self._service_error = f"创建 CoVoltWinRing0 服务失败（{code}）：{out}"
                return
        code, out = _sc("start", self.SERVICE_NAME)
        if code in (0, 1056):
            self.note = "使用 CoVoltWinRing0 服务"
            return
        if code == 183:
            # 设备名已被旧 WinRing0 服务占用（常见是 IntelUndervoltWinRing0）
            stopped = False
            for service in ("IntelUndervoltWinRing0", "WinRing0_1_2_0", "WinRing0"):
                stop_code, _ = _sc("stop", service)
                if stop_code == 0:
                    stopped = True
                    time.sleep(0.5)
            if stopped:
                code, out = _sc("start", self.SERVICE_NAME)
                if code in (0, 1056):
                    self.note = "已接管 WinRing0 设备（CoVoltWinRing0），不再依赖 IntelUndervoltWinRing0"
                    return
        self._service_error = f"启动 CoVoltWinRing0 服务失败（{code}）：{out}"

    def _open_device(self):
        return kernel32.CreateFileW(self.DEVICE, 0xC0000000, 3, None, 3, 0, None)

    def read(self, msr: int):
        inbuf = ctypes.c_uint32(msr)
        outbuf = ctypes.c_uint64(0)
        returned = wintypes.DWORD(0)
        ok = kernel32.DeviceIoControl(
            self.handle, self.IOCTL_READ_MSR,
            ctypes.byref(inbuf), 4,
            ctypes.byref(outbuf), 8,
            ctypes.byref(returned), None)
        if not ok:
            return None
        return int(outbuf.value)

    def write(self, msr: int, value: int) -> bool:
        inbuf = self._WriteIn(msr, value & 0xFFFFFFFFFFFFFFFF)
        returned = wintypes.DWORD(0)
        return bool(kernel32.DeviceIoControl(
            self.handle, self.IOCTL_WRITE_MSR,
            ctypes.byref(inbuf), ctypes.sizeof(inbuf),
            None, 0, ctypes.byref(returned), None))

    def close(self):
        if self.handle and self.handle != INVALID_HANDLE_VALUE:
            kernel32.CloseHandle(self.handle)
            self.handle = None


class PawnIOBackend(MsrBackend):
    name = "PawnIO"

    def __init__(self):
        self.lib = None
        self.handle = ctypes.c_void_p()
        self.version = 0
        dll_path, bin_path = _ensure_pawnio_files()
        try:
            self.lib = ctypes.WinDLL(dll_path)
        except OSError as exc:
            raise MsrError(f"加载 pawnio.dll 失败：{exc}")

        lib = self.lib
        lib.pawnio_version.argtypes = [ctypes.POINTER(ctypes.c_uint32)]
        lib.pawnio_version.restype = ctypes.c_int32
        lib.pawnio_open.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
        lib.pawnio_open.restype = ctypes.c_int32
        lib.pawnio_load.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint8), ctypes.c_size_t]
        lib.pawnio_load.restype = ctypes.c_int32
        lib.pawnio_execute.argtypes = [
            ctypes.c_void_p, ctypes.c_char_p,
            ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
            ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
            ctypes.POINTER(ctypes.c_size_t),
        ]
        lib.pawnio_execute.restype = ctypes.c_int32
        lib.pawnio_close.argtypes = [ctypes.c_void_p]
        lib.pawnio_close.restype = ctypes.c_int32

        ver = ctypes.c_uint32(0)
        hr = lib.pawnio_version(ctypes.byref(ver))
        if hr != 0:
            raise MsrError(f"pawnio_version 失败 0x{hr & 0xFFFFFFFF:08X}")
        self.version = int(ver.value)

        hr = lib.pawnio_open(ctypes.byref(self.handle))
        if hr != 0:
            raise MsrError(f"pawnio_open 失败 0x{hr & 0xFFFFFFFF:08X}（需要管理员权限）")

        with open(bin_path, "rb") as fh:
            blob = fh.read()
        buf = (ctypes.c_uint8 * len(blob)).from_buffer_copy(blob)
        hr = lib.pawnio_load(self.handle, buf, len(blob))
        if hr != 0:
            raise MsrError(f"pawnio_load(IntelMSR.bin) 失败 0x{hr & 0xFFFFFFFF:08X}")

    def read(self, msr: int):
        if not self.handle:
            return None
        inbuf = (ctypes.c_uint64 * 1)(msr)
        outbuf = (ctypes.c_uint64 * 1)()
        ret = ctypes.c_size_t(0)
        hr = self.lib.pawnio_execute(
            self.handle, b"ioctl_read_msr",
            inbuf, 1, outbuf, 1, ctypes.byref(ret))
        if hr != 0:
            return None
        return int(outbuf[0])

    def write(self, msr: int, value: int) -> bool:
        if not self.handle:
            return False
        inbuf = (ctypes.c_uint64 * 2)(msr, value & 0xFFFFFFFFFFFFFFFF)
        outbuf = (ctypes.c_uint64 * 1)()
        ret = ctypes.c_size_t(0)
        hr = self.lib.pawnio_execute(
            self.handle, b"ioctl_write_msr",
            inbuf, 2, outbuf, 0, ctypes.byref(ret))
        return hr == 0

    def close(self):
        if self.handle:
            try:
                self.lib.pawnio_close(self.handle)
            except Exception:
                pass
            self.handle = ctypes.c_void_p()
        self.lib = None


def _base_dir():
    if getattr(sys, "frozen", False) and hasattr(sys, "_MEIPASS"):
        return sys._MEIPASS
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _resource(name):
    candidates = [
        os.path.join(_base_dir(), "resources", name),
        os.path.join(_base_dir(), "res", name),
        os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])), "resources", name),
    ]
    for p in candidates:
        if os.path.exists(p):
            return p
    raise MsrError(f"缺少资源文件：{name}")


def _ensure_pawnio_files():
    """把驱动模块释放到 ProgramData\\Co-Volt\\bin（失败则 LocalAppData）。"""
    src_dll = _resource("pawnio.dll")
    src_bin = _resource("IntelMSR.bin")
    dirs = [
        os.path.join(os.environ.get("ProgramData", r"C:\ProgramData"), "Co-Volt", "bin"),
        os.path.join(os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "Co-Volt", "bin"),
    ]
    last_err = None
    for d in dirs:
        try:
            os.makedirs(d, exist_ok=True)
            dll = os.path.join(d, "pawnio.dll")
            binp = os.path.join(d, "IntelMSR.bin")
            for src, dst in ((src_dll, dll), (src_bin, binp)):
                if not os.path.exists(dst) or os.path.getsize(dst) != os.path.getsize(src):
                    shutil.copyfile(src, dst)
            return dll, binp
        except OSError as exc:
            last_err = exc
    raise MsrError(f"释放 PawnIO 文件失败：{last_err}")


# ACE 检测结果缓存。开机阶段 ACE 进程往往比本程序晚启动，
# 若命中“未运行”还缓存很久，界面会长时间显示错的状态。
# 策略：检测到“未运行”时只缓存很短时间、快速复核；检测到“运行中”后缓存较久。
_ace_cache = {"time": 0.0, "value": False}
_ACE_CACHE_HIT = 10.0    # 已运行：无需频繁枚举进程
_ACE_CACHE_MISS = 2.0    # 未运行：开机阶段快速复核，避免 ACE 启动后迟迟显示未运行
_ACE_PROCS = (
    "ace-tray.exe", "anticheatexpert.exe", "ace-boot.exe", "ace-guard",
    "aceguard", "sguard64.exe", "sguardsvc64.exe", "ace-base", "ace-game",
)


class _PROCESSENTRY32(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD),
        ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD),
        ("th32DefaultHeapID", ctypes.c_void_p),
        ("th32ModuleID", wintypes.DWORD),
        ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD),
        ("pcPriClassBase", ctypes.c_long),
        ("dwFlags", wintypes.DWORD),
        ("szExeFile", ctypes.c_char * 260),
    ]


def _ace_process_names() -> set:
    """用 Toolhelp32 快照直接枚举进程名（约 5ms），避免 tasklist 子进程开销
    （约 500ms，且会短暂卡住 GUI 线程）。失败时返回空集合。"""
    TH32CS_SNAPPROCESS = 0x00000002
    names = set()
    snap = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return names
    try:
        entry = _PROCESSENTRY32()
        entry.dwSize = ctypes.sizeof(_PROCESSENTRY32)
        ok = kernel32.Process32First(snap, ctypes.byref(entry))
        while ok:
            names.add(entry.szExeFile.decode("gbk", errors="replace").lower())
            ok = kernel32.Process32Next(snap, ctypes.byref(entry))
    finally:
        kernel32.CloseHandle(snap)
    return names


def is_ace_running() -> bool:
    now = time.time()
    ttl = _ACE_CACHE_HIT if _ace_cache["value"] else _ACE_CACHE_MISS
    if now - _ace_cache["time"] < ttl:
        return _ace_cache["value"]
    value = False
    try:
        names = _ace_process_names()
        if names:
            value = any(n in names for n in _ACE_PROCS)
        else:
            # 快照不可用时退回 tasklist（仅异常情况走到这里，不会频繁执行）
            proc = subprocess.run(
                ["tasklist", "/FO", "CSV", "/NH"], capture_output=True, timeout=3,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            text = (proc.stdout or b"").decode("gbk", errors="replace").lower()
            value = any(n in text for n in _ACE_PROCS)
    except Exception:
        value = False
    _ace_cache.update(time=now, value=value)
    return value


def remove_driver_service():
    """停止并删除 CoVoltWinRing0 服务与驱动文件。"""
    code, out = _sc("delete", WinRing0Backend.SERVICE_NAME)
    removed = False
    for base in (os.environ.get("ProgramData", r"C:\ProgramData"),
                 os.environ.get("LOCALAPPDATA", os.path.expanduser("~"))):
        path = os.path.join(base, "Co-Volt", "driver", "CoVoltWinRing0.sys")
        try:
            if os.path.exists(path):
                os.remove(path)
                removed = True
        except OSError:
            pass
    tail = "；驱动文件已删除" if removed else "；驱动文件删除失败（可能仍被占用）"
    return code == 0, (out + tail)


def _ensure_winring0_driver():
    """释放 Co-Volt 自己的 WinRing0 驱动文件（不依赖 IntelUndervolt 安装）。"""
    src = _resource("WinRing0x64.sys")
    dirs = [
        os.path.join(os.environ.get("ProgramData", r"C:\ProgramData"), "Co-Volt", "driver"),
        os.path.join(os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "Co-Volt", "driver"),
    ]
    last_err = None
    for d in dirs:
        try:
            os.makedirs(d, exist_ok=True)
            dst = os.path.join(d, "CoVoltWinRing0.sys")
            if not os.path.exists(dst) or os.path.getsize(dst) != os.path.getsize(src):
                shutil.copyfile(src, dst)
            return dst
        except OSError as exc:
            last_err = exc
    raise MsrError(f"释放 WinRing0 驱动失败：{last_err}")


def _sc(*args):
    """执行 sc.exe，返回 (returncode, 文本输出)。"""
    try:
        sc = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "System32", "sc.exe")
        proc = subprocess.run(
            [sc] + list(args), capture_output=True, timeout=10,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        raw = proc.stdout or b""
        try:
            text = raw.decode("gbk", errors="replace").strip()
        except Exception:
            text = raw.decode("utf-8", errors="replace").strip()
        return proc.returncode, text
    except Exception as exc:
        return -1, str(exc)


def open_backend(prefer: str = "auto", ace_safe: bool = False):
    """返回 (backend, note)。

    ace_safe 为设置页手动开启的“ACE 兼容模式”，开启后不加载任何驱动。
    强制模式只使用指定通道，失败时不再静默回退。
    auto：优先 Co-Volt 自己的 WinRing0（功能最全），失败回退 PawnIO。
    """
    prefer = (prefer or "auto").lower()

    if ace_safe:
        return None, "ACE 兼容模式已开启：未加载任何驱动（设置里关闭后重启即可恢复）"

    if prefer == "winring0":
        try:
            backend = WinRing0Backend()
            return backend, backend.note
        except Exception as exc:
            return None, (f"强制 Co-Volt WinRing0 失败：{exc}\n"
                          "请在设置中改回“自动”，或确认 WinRing0 驱动/服务可用。")
    if prefer == "pawnio":
        try:
            return PawnIOBackend(), ""
        except Exception as exc:
            return None, f"强制 PawnIO 失败：{exc}"

    order = [WinRing0Backend, PawnIOBackend]
    errors = []
    for index, cls in enumerate(order):
        try:
            backend = cls()
            note = getattr(backend, "note", "")
            if index > 0:
                extra = f"Co-Volt WinRing0 不可用，已回退 PawnIO（功能受限）"
                note = (note + "；" if note else "") + extra
            return backend, note
        except Exception as exc:
            errors.append(f"{cls.name}: {exc}")
    return None, "；".join(errors)


def pin_cpu(cpu: int):
    handle = kernel32.GetCurrentThread()
    old = kernel32.SetThreadAffinityMask(handle, ctypes.c_size_t(1 << cpu))
    return old


def restore_affinity(old):
    if old:
        kernel32.SetThreadAffinityMask(kernel32.GetCurrentThread(), ctypes.c_size_t(old))
