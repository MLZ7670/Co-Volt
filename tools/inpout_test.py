import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt.inpout import InpOut

io = InpOut()
print("status:", io.status_text())
print("inp32(0x80) =", hex(io.read_port(0x80, 1)))
for address in (0x1000, 0xFED00000):
    try:
        data = io.read_physical(address, 16)
        print(f"physical 0x{address:X}:", data.hex())
    except Exception as exc:
        print(f"physical 0x{address:X} failed:", exc)
    try:
        print(f"dword 0x{address:X} =", hex(io.read_physical_dword(address)))
    except Exception as exc:
        print(f"dword 0x{address:X} failed:", exc)
