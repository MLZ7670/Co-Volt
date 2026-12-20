import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt.backend import WinRing0Backend, PawnIOBackend, is_ace_running

print("ACE:", is_ace_running())
try:
    w = WinRing0Backend()
    print("WinRing0: OK, TjMax raw =", hex(w.read(0x1A2) or 0))
    w.close()
except Exception as exc:
    print("WinRing0: FAIL ->", repr(exc))

try:
    p = PawnIOBackend()
    print("PawnIO: OK, version =", hex(p.version))
    p.close()
except Exception as exc:
    print("PawnIO: FAIL ->", repr(exc))
