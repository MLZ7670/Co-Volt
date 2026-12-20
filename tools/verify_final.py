"""最终验收：后端、TjMax、网卡过滤、正偏移写入（需管理员）。"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt import machine, msr
from covolt.backend import open_backend


def main():
    b, note = open_backend("auto")
    print("backend:", b.name if b else None, "|", note)
    if b is None:
        return 1
    try:
        raw_tj = msr.read_tjmax_raw(b)
        print(f"TjMax: {msr.read_tjmax(b)} C  raw={raw_tj if raw_tj is None else hex(raw_tj)}"
              f"  PROCHOT offset={msr.read_prochot_offset(b)}")
        print("net:", machine.collect().get("net"))
        cur = msr.read_fivr(b, 5)
        print("E-core current:", cur)
        got = msr.write_fivr(b, 5, 3)
        print("write +3mV ->", got)
        back = msr.write_fivr(b, 5, cur if cur is not None else 0)
        print("restore ->", back, "final:", msr.read_fivr(b, 5))
    finally:
        b.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
