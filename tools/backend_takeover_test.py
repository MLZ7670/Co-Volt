import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt.backend import open_backend, WinRing0Backend

lines = []
try:
    b, note = open_backend("winring0")
    lines.append(f"backend={b.name if b else None}")
    lines.append(f"note={note}")
    if b:
        lines.append(f"tjmax_raw=0x{b.read(0x1A2) or 0:X}")
        lines.append(f"backend_note={getattr(b, 'note', '')}")
        b.close()
except Exception as exc:
    lines.append(f"exception={exc!r}")

path = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "takeover_test.txt")
with open(path, "w", encoding="utf-8") as fh:
    fh.write("\n".join(lines))
print("\n".join(lines))
