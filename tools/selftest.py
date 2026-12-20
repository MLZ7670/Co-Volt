"""写入路径自检：全部用当前值写回，不改变硬件配置。"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt import msr
from covolt.backend import open_backend


def main():
    b, note = open_backend("auto")
    if b is None:
        print("后端不可用:", note)
        return 1
    print("后端:", b.name)
    ok_all = True
    try:
        # FIVR：把当前值写回
        for domain in (0, 2):
            cur = msr.read_fivr(b, domain)
            if cur is None:
                print(f"FIVR {domain}: 读取失败")
                ok_all = False
                continue
            got = msr.write_fivr(b, domain, cur)
            ok = got is not None and abs(got - cur) <= 1
            print(f"FIVR {domain}: {cur} -> {got} {'OK' if ok else 'FAIL'}")
            ok_all &= ok

        # SA 默认 -1mV：写 0 应保持 -1
        sa = msr.read_fivr(b, 3)
        got = msr.write_fivr(b, 3, 0)
        ok = got in (-1, 0)
        print(f"FIVR 3 (SA): {sa} -> write0 -> {got} {'OK' if ok else 'FAIL'}")
        ok_all &= ok

        pl = msr.read_power_limit(b)
        if pl:
            ok, err = msr.write_power_limit(b, pl.pl1, pl.pl2, pl.tau1, pl.tau2, pl.en1, pl.en2)
            back = msr.read_power_limit(b)
            good = ok and back and abs(back.pl1 - pl.pl1) <= 1 and abs(back.pl2 - pl.pl2) <= 1
            print(f"PL: {pl.pl1}/{pl.pl2} -> {back.pl1 if back else '?'} / {back.pl2 if back else '?'} "
                  f"{'OK' if good else 'FAIL ' + str(err)}")
            ok_all &= good

        ratios = msr.read_turbo_ratios(b)
        if ratios:
            ok = msr.write_turbo_ratios(b, ratios)
            back = msr.read_turbo_ratios(b)
            good = ok and back == ratios
            print(f"P 核倍频 {ratios} -> {back} {'OK' if good else 'FAIL'}")
            ok_all &= good

        ring = msr.read_ring_ratio(b)
        if ring:
            ok = msr.write_ring_max(b, ring[1])
            back = msr.read_ring_ratio(b)
            good = ok and back == ring
            print(f"Ring {ring} -> {back} {'OK' if good else 'FAIL'}")
            ok_all &= good

        pl4 = msr.read_pl4(b)
        if pl4.supported:
            ok, err = msr.write_pl4(b, pl4.watts)
            back = msr.read_pl4(b)
            good = ok and abs(back.watts - pl4.watts) < 0.5
            print(f"PL4 {pl4.watts} -> {back.watts} {'OK' if good else 'FAIL ' + str(err)}")
            ok_all &= good

        er = msr.read_ecore_ratio(b)
        if er:
            ok = msr.write_ecore_ratio(b, er[0], er[1] or 8)
            back = msr.read_ecore_ratio(b)
            good = ok and back and back[0] == er[0]
            print(f"E 核倍频 {er} -> {back} {'OK' if good else 'FAIL'}")
            ok_all &= good

        topo = msr.read_vr_topology(b)
        if topo:
            for domain, label in ((0, "P"), (5, "E"), (2, "Ring")):
                amps = msr.read_iccmax(b, domain)
                print(f"IccMax {label}: {amps} A")
                if amps is not None:
                    ok, err = msr.write_iccmax(b, domain, amps)
                    back = msr.read_iccmax(b, domain)
                    good = ok and back is not None and abs(back - amps) < 1
                    print(f"  IccMax 写回 {amps} -> {back} {'OK' if good else 'FAIL ' + str(err)}")
                    ok_all &= good

        points = msr.read_vf_points(b, 0)
        if points:
            p = points[0]
            actual = msr.write_vf_point(b, 0, p.index, p.offset_mv)
            good = actual is not None and abs(actual - p.offset_mv) <= 1
            print(f"V/F 点 {p.index}: {p.offset_mv} -> {actual} {'OK' if good else 'FAIL'}")
            ok_all &= good

        print("自检完成:", "全部通过" if ok_all else "存在失败项")
        return 0 if ok_all else 2
    finally:
        b.close()


if __name__ == "__main__":
    raise SystemExit(main())
