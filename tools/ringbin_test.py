r"""Ring Down Bin 探测：读 / 写 MSR 0x620 bit63 并回读校验，结束后恢复原值。

用法（管理员 PowerShell）：
    & "D:\Python\python.exe" "d:\Trae CN\OutPut\temp_20261213_04\CoVoltPy\tools\ringbin_test.py"
或直接双击同目录的 run_ringbin_test.ps1（会自动请求管理员）。
"""
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from covolt.backend import open_backend

MSR_RING = 0x620


def describe(raw: int) -> str:
    return (f"raw=0x{raw:016X}  min={((raw >> 8) & 0xFF)}x  max={(raw & 0xFF)}x  "
            f"bit63={(raw >> 63) & 1}（{'开启' if (raw >> 63) & 1 else '关闭'}）")


def main() -> int:
    backend, note = open_backend("auto")
    if backend is None:
        print("后端不可用:", note)
        print("请以管理员身份运行本脚本。")
        return 1
    print("后端:", backend.name, "|", note)
    try:
        raw = backend.read(MSR_RING)
        if raw is None:
            print("MSR 0x620 读取失败")
            return 2
        print("原始:", describe(raw))

        current = (raw >> 63) & 1
        target = 1 - current
        new_raw = (raw | (1 << 63)) if target else (raw & ~(1 << 63))
        print(f"\n尝试把 bit63 从 {current} 写成 {target} ...")
        ok = backend.write(MSR_RING, new_raw)
        print("写入调用:", "成功" if ok else "失败")
        time.sleep(0.05)
        after = backend.read(MSR_RING)
        print("回读:", "--" if after is None else describe(after))

        if after is None or ((after >> 63) & 1) != target:
            print("\n结论：本机 bit63 不可写（被 BIOS / 微码锁定），Ring Down Bin 无法用 MSR 控制。")
        else:
            print("\n结论：bit63 可写，写入后回读一致。")

        print("\n恢复原值 ...")
        backend.write(MSR_RING, raw)
        time.sleep(0.05)
        final = backend.read(MSR_RING)
        print("恢复后:", "--" if final is None else describe(final))
        print("与原值一致:", final == raw)
    finally:
        backend.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
