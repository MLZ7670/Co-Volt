import ctypes
import os
import sys
from ctypes import wintypes

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt import msr

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
INVALID = ctypes.c_void_p(-1).value
IOCTL_READ = 0x9C402084
IOCTL_WRITE = 0x9C402088

kernel32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                                 wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
kernel32.CreateFileW.restype = wintypes.HANDLE
kernel32.DeviceIoControl.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                                     wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                                     wintypes.LPVOID]
kernel32.DeviceIoControl.restype = wintypes.BOOL


class WriteIn(ctypes.Structure):
    _pack_ = 1
    _fields_ = [("msr", ctypes.c_uint32), ("value", ctypes.c_uint64)]


class RawBackend:
    name = "RawWinRing0"

    def __init__(self):
        self.h = kernel32.CreateFileW(r"\\.\WinRing0_1_2_0", 0xC0000000, 3, None, 3, 0, None)
        if not self.h or self.h == INVALID:
            raise RuntimeError(f"open failed {ctypes.get_last_error()}")

    def read(self, addr):
        inbuf = ctypes.c_uint32(addr)
        out = ctypes.c_uint64(0)
        ret = wintypes.DWORD(0)
        ok = kernel32.DeviceIoControl(self.h, IOCTL_READ, ctypes.byref(inbuf), 4,
                                      ctypes.byref(out), 8, ctypes.byref(ret), None)
        return int(out.value) if ok else None

    def write(self, addr, value):
        inbuf = WriteIn(addr, value)
        ret = wintypes.DWORD(0)
        return bool(kernel32.DeviceIoControl(self.h, IOCTL_WRITE, ctypes.byref(inbuf),
                                             ctypes.sizeof(inbuf), None, 0, ctypes.byref(ret), None))


def main():
    b = RawBackend()
    print("before E-core:", msr.read_fivr(b, 5))
    got = msr.write_fivr(b, 5, 1)
    print("write +1 ->", got)
    print("readback:", msr.read_fivr(b, 5))
    restored = msr.write_fivr(b, 5, 0)
    print("restore 0 ->", restored, "final:", msr.read_fivr(b, 5))


if __name__ == "__main__":
    main()
