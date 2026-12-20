"""非 UI 自检：验证 Python 后端与 MSR 读取是否正常。"""
import sys
import os

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt.backend import open_backend
from covolt import msr


def main():
    backend, note = open_backend("auto")
    if backend is None:
        print("后端不可用:", note)
        return 1
    print("后端:", backend.name, note)
    try:
        print("TjMax:", msr.read_tjmax(backend))
        pl = msr.read_power_limit(backend)
        print("PL:", pl)
        print("P 核倍频:", msr.read_turbo_ratios(backend))
        print("Ring min/max:", msr.read_ring_ratio(backend))
        print("E 核倍频:", msr.read_ecore_ratio(backend))
        print("HWP:", msr.read_hwp(backend))
        print("PL4:", msr.read_pl4(backend))
        print("微码:", hex(msr.read_microcode(backend)))
        print("VID:", msr.read_voltage(backend))
        topo = msr.read_vr_topology(backend)
        print("VR 拓扑:", None if topo is None else hex(topo))
        for i in range(6):
            info = msr.read_fivr_info(backend, i)
            print(f"FIVR {i} ({msr.DOMAIN_NAMES[i]}):", info)
        print("EPB:", msr.read_epb(backend))
        print("C-State:", msr.read_cstate_limit(backend))
        print("PROCHOT 偏移:", msr.read_prochot_offset(backend))
        print("Ring Down Bin:", msr.read_ring_down_bin(backend))
    finally:
        backend.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
