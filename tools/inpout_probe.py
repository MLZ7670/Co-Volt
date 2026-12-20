"""检查 inpoutX64 驱动的 DLL 导出、端口 IO 与 MSR 能力。"""
import ctypes
import os
import struct
import sys

DLL = r"C:\Program Files\ThinkBook Toolkit\InpOutx64.dll"


def pe_exports(path):
    data = open(path, "rb").read()
    if data[:2] != b"MZ":
        return []
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        return []
    coff = pe + 4
    num_sections = struct.unpack_from("<H", data, coff + 2)[0]
    opt_size = struct.unpack_from("<H", data, coff + 16)[0]
    opt = coff + 20
    magic = struct.unpack_from("<H", data, opt)[0]
    dd = opt + (112 if magic == 0x20B else 96)
    exp_rva, exp_size = struct.unpack_from("<II", data, dd)
    sec = opt + opt_size
    sections = []
    for i in range(num_sections):
        off = sec + i * 40
        va = struct.unpack_from("<I", data, off + 12)[0]
        raw_size = struct.unpack_from("<I", data, off + 16)[0]
        raw_ptr = struct.unpack_from("<I", data, off + 20)[0]
        sections.append((va, raw_size, raw_ptr))

    def rva_to_off(rva):
        for va, size, ptr in sections:
            if va <= rva < va + size:
                return ptr + (rva - va)
        return None

    off = rva_to_off(exp_rva)
    if off is None:
        return []
    n_names = struct.unpack_from("<I", data, off + 24)[0]
    names_rva = struct.unpack_from("<I", data, off + 32)[0]
    names_off = rva_to_off(names_rva)
    result = []
    for i in range(n_names):
        name_rva = struct.unpack_from("<I", data, names_off + i * 4)[0]
        name_off = rva_to_off(name_rva)
        end = data.index(b"\0", name_off)
        result.append(data[name_off:end].decode("ascii", "replace"))
    return result


def main():
    print("DLL:", DLL, "exists=", os.path.exists(DLL))
    if not os.path.exists(DLL):
        return 1
    names = pe_exports(DLL)
    print("exports:", ", ".join(names))
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.LoadLibraryW.restype = ctypes.c_void_p
    h = kernel32.LoadLibraryW(DLL)
    if not h:
        print("LoadLibrary failed", ctypes.get_last_error())
        return 1
    print("LoadLibrary OK")
    kernel32.GetProcAddress.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
    kernel32.GetProcAddress.restype = ctypes.c_void_p
    for candidate in ("IsInpOutDriverOpen", "Inp32", "Out32", "Inp32Ex", "Out32Ex",
                      "GetPhysLong", "SetPhysLong", "MapPhysToLinear", "UnmapPhysicalMemory",
                      "ReadMsr", "WriteMsr", "GetMsr", "SetMsr", "Rdmsr", "Wrmsr"):
        addr = kernel32.GetProcAddress(h, candidate.encode())
        print(f"  {candidate}: {'YES' if addr else 'no'}")

    # 实际调用：驱动是否打开、能否读一个安全端口（0x80 诊断端口）
    try:
        fn = kernel32.GetProcAddress(h, b"IsInpOutDriverOpen")
        if fn:
            proto = ctypes.CFUNCTYPE(ctypes.c_int)
            is_open = proto(fn)
            print("IsInpOutDriverOpen:", is_open())
        fn = kernel32.GetProcAddress(h, b"Inp32")
        if fn:
            proto = ctypes.CFUNCTYPE(ctypes.c_ubyte, ctypes.c_short)
            inp = proto(fn)
            print("Inp32(0x80) =", hex(inp(0x80)))
    except Exception as exc:
        print("call failed:", repr(exc))
    kernel32.FreeLibrary(ctypes.c_void_p(h))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
