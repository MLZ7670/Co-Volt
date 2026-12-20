# -*- coding: utf-8 -*-
"""品牌/型号识别兼容性测试：覆盖全部主品牌、子品牌、logo 存在性、型号显示、边界情况。"""
import os
import sys

# 自动定位源码根：向上逐级找含 covolt/ 的目录（兼容工作区根和独立源码包两种布局）
_here = os.path.dirname(os.path.abspath(__file__))
ROOT = _here
for _ in range(4):
    if os.path.isdir(os.path.join(ROOT, "covolt")):
        break
    ROOT = os.path.dirname(ROOT)
sys.path.insert(0, ROOT)
from covolt import brand

# logo 资源目录：源码根/resources/logos
RES = os.path.join(ROOT, "resources")

ok_count = 0
fail_count = 0
fails = []


def check(label, cond, detail=""):
    global ok_count, fail_count
    if cond:
        ok_count += 1
    else:
        fail_count += 1
        fails.append(f"{label}: {detail}")


def logo_exists(rel):
    return bool(rel) and os.path.isfile(os.path.join(RES, rel))


# ========== 1. 全部主品牌识别 + logo 存在 ==========
MAIN_CASES = [
    ("LENOVO", "Lenovo"), ("联想", "Lenovo"), ("ASUS", "ASUS"),
    ("ASUSTeK COMPUTER INC.", "ASUS"), ("HP", "HP"), ("HEWLETT-PACKARD", "HP"),
    ("Dell Inc.", "Dell"), ("DELL", "Dell"), ("Acer", "Acer"),
    ("Micro-Star International", "MSI"), ("MSI", "MSI"),
    ("HUAWEI", "Huawei"), ("HONOR", "Honor"), ("Xiaomi", "Xiaomi"),
    ("REDMI", "Xiaomi"), ("Apple Inc.", "Apple"), ("SAMSUNG", "Samsung"),
    ("LG Electronics", "LG"), ("SONY", "Sony"), ("VAIO", "Sony"),
    ("TOSHIBA", "Toshiba"), ("Dynabook", "Toshiba"), ("FUJITSU", "Fujitsu"),
    ("Razer", "Razer"), ("MECHREVO", "Mechrevo"), ("Thunderobot", "Thunderobot"),
    ("Machenike", "Machenike"), ("COLORFUL", "Colorful"), ("七彩虹", "Colorful"),
    ("iGame", "Colorful"), ("Hasee", "Hasee"), ("Chuwi", "Chuwi"),
    ("Microsoft", "Microsoft"), ("System76", "System76"), ("TUXEDO", "TUXEDO"),
    ("Alienware", "Alienware"), ("Xuanpai", "Xuanpai"), ("玄派", "Xuanpai"),
    ("Terrans Force", "TerransForce"), ("未来人类", "TerransForce"),
    ("Firebat", "Firebat"), ("火影", "Firebat"), ("NEC", "NEC"),
    ("Panasonic", "Panasonic"), ("松下", "Panasonic"), ("GPD", "GPD"),
    ("Wooinc", "Wooinc"), ("吾空", "Wooinc"), ("XMG", "XMG"),
]
print("=== 1. 主品牌识别 + logo 存在性 ===")
for mfr, expected in MAIN_CASES:
    main, sub, series, logo = brand.detect(mfr, "", "", "", "", "", "", "")
    check(f"主品牌 {mfr}", main == expected, f"得到 {main}, 期望 {expected}")
    check(f"logo {mfr}", logo_exists(logo), f"路径 {logo}")

# ========== 2. 子品牌识别（带各来源线索） ==========
SUB_CASES = [
    ("LENOVO", "Legion Y540", "Legion 拯救者"),
    ("LENOVO", "ThinkBook 16p", "ThinkBook"),
    ("LENOVO", "ThinkPad X1", "ThinkPad"),
    ("LENOVO", "YOGA Slim 7", "Yoga"),
    ("LENOVO", "IdeaPad 5", "IdeaPad"),
    ("LENOVO", "小新 Pro 14", "小新"),
    ("LENOVO", "天骄", "天骄"),
    ("LENOVO", "慧天", "慧天"),
    ("ASUS", "ROG Strix G16", "ROG 玩家国度"),
    ("ASUS", "天选4", "天选"),
    ("ASUS", "TX Gaming A15 FA507", "天选"),       # TX Gaming 标识 → 天选 TX logo
    ("ASUS", "ASUS TX Gaming 2024", "天选"),        # 带制造商前缀的 TX Gaming
    ("ASUS", "TUF Gaming F15", "TUF Gaming"),
    ("ASUS", "TUF Gaming A15 FA507TX", "TUF Gaming"),  # 型号码含 TX 但非 TX Gaming，仍是 TUF
    ("ASUS", "Zenbook 14", "Zenbook"),
    ("HP", "OMEN Gaming", "OMEN 暗影精灵"),
    ("HP", "Victus 15", "光影精灵"),
    ("HP", "Pavilion 15", "Pavilion"),
    ("HP", "EliteBook 840", "EliteBook"),
    ("HP", "ProBook 450", "ProBook"),
    ("HP", "Spectre x360", "Spectre"),
    ("HP", "HyperX", "HyperX"),
    ("Dell", "Alienware m15", "Alienware 外星人"),
    ("Dell", "XPS 15", "XPS"),
    # 用户要求：戴尔除外星人/XPS 外一律回退主标
    ("Dell", "Inspiron 15", ""),
    ("Dell", "Latitude 7440", ""),
    ("Acer", "Predator Helios", "Predator 掠夺者"),
    # 用户要求：Nitro 暗影骑士回退宏碁主标
    ("Acer", "Nitro 5", ""),
    ("HUAWEI", "MateBook X Pro", "MateBook"),
    ("HONOR", "MagicBook 14", "MagicBook"),
    # 用户要求：荣耀猎人 HUNTER（大小写/拼音/中文全不区分）
    ("HONOR", "HUNTER V700", "荣耀猎人 HUNTER"),
    ("HONOR", "hunter", "荣耀猎人 HUNTER"),
    ("HONOR", "猎人", "荣耀猎人 HUNTER"),
    ("HONOR", "lieren", "荣耀猎人 HUNTER"),
    ("Xiaomi", "Redmi G", "Redmi 红米"),
    ("Apple", "MacBook Pro", "MacBook"),
    ("SAMSUNG", "Galaxy Book3", "Galaxy Book"),
    ("LG", "Gram 16", "Gram"),
    ("Microsoft", "Surface Laptop", "Surface"),
    ("Razer", "Blade 15", "Blade 灵刃"),
    ("SONY", "VAIO SX14", "VAIO"),
    ("Toshiba", "Dynabook", "Dynabook"),
    ("COLORFUL", "iGame M16 Origa", "iGame"),
]
print("\n=== 2. 子品牌识别 ===")
for mfr, model, expected_sub in SUB_CASES:
    main, sub, series, logo = brand.detect(mfr, model, "", "", "", "", "", "")
    check(f"子品牌 {mfr}/{model}", sub == expected_sub, f"得到 {sub!r}, 期望 {expected_sub!r}")
    check(f"子logo {model}", logo_exists(logo), f"路径 {logo}")

# ========== 3. 型号显示 + 制造商原样 + 括号短码 ==========
DISPLAY_CASES = [
    # (name, model, product, oem, family, version, sku, maker, 期望片段)
    ("ThinkBook 21N5", "21N5", "21N5", "ThinkBook 16P G5 IRX", "ThinkBook 16p G5 IRX", "ThinkBook 16P G5 IRX", "LENOVO_MT_21N5_BU_idea_FM_ThinkBook 16p G5 IRX", "LENOVO", "ThinkBook 16P G5 IRX (21N5)"),
    ("iGame 七彩虹", "iGame M16 Origa", "iGame M16 Origa", "", "iGame", "1.04", "A10A056000022", "COLORFUL", "COLORFUL iGame M16 Origa"),
    ("TUF 制造商不重复", "FX507ZM_FX507ZM(1.0)", "", "ASUS TUF Gaming F15", "TUF Gaming F15", "", "", "ASUSTeK COMPUTER INC.", "TUF Gaming F15"),
    ("Dell XPS", "XPS 15", "", "Dell XPS 15", "", "", "", "Dell Inc.", "Dell Inc. XPS 15"),
    ("HUAWEI 大小写", "MateBook X", "", "HUAWEI MateBook X", "", "", "", "HUAWEI", "HUAWEI MateBook X"),
    ("Colorful 大小写", "iGame M16", "", "iGame M16 Origa", "", "", "", "Colorful", "Colorful iGame M16 Origa"),
]
print("\n=== 3. 型号显示 + 制造商原样 ===")
for name, mo, prod, oem, fam, ver, sku, maker, expect in DISPLAY_CASES:
    out = brand.display_full_model(mo, prod, oem, fam, ver, sku, maker)
    check(f"型号显示 {name}", expect in out, f"得到 {out!r}, 期望含 {expect!r}")
    check(f"制造商原样 {name}", out.startswith(maker), f"得到 {out!r}, 应以 {maker!r} 开头")

# ========== 4. 制造商重复检测 ==========
print("\n=== 4. 制造商不重复 ===")
for name, mo, oem, maker in [
    ("TUF", "FX507ZM", "ASUS TUF Gaming F15", "ASUSTeK COMPUTER INC."),
    ("Dell", "XPS 15", "Dell XPS 15", "Dell Inc."),
    ("HUAWEI", "MateBook X", "HUAWEI MateBook X", "HUAWEI"),
    ("iGame", "iGame M16 Origa", "iGame M16 Origa", "COLORFUL"),
]:
    out = brand.display_full_model(mo, "", oem, "", "", "", maker)
    # 制造商首词不能在型号部分重复出现（TUF 的 ASUS 与 ASUSTeK 首词不算完整重复）
    tail = out[len(maker):].strip().upper()
    maker_first = maker.split()[0].upper()
    dup = tail.startswith(maker_first + " ")
    check(f"不重复 {name}", not dup, f"得到 {out!r}")

# ========== 5. 边界情况 ==========
print("\n=== 5. 边界情况 ===")
edge = [
    ("全空", {}, "", ""),
    ("无制造商", {"model": "iGame M16 Origa"}, "Colorful", "iGame M16 Origa"),
    ("只有系列名", {"family": "ThinkBook 16p G5 IRX", "manufacturer": "LENOVO"}, "LENOVO", "ThinkBook 16p G5 IRX"),
    ("SKU编码干扰", {"model": "FX507ZM", "sku": "ASUSTEK_MT_FX507ZM_BU_tuf_FM_TUF Gaming F15", "manufacturer": "ASUSTeK COMPUTER INC."}, "ASUSTeK COMPUTER INC.", "FX507ZM"),
    ("版本号不当型号码", {"model": "iGame M16 Origa", "version": "1.04", "manufacturer": "COLORFUL"}, "COLORFUL", "iGame M16 Origa"),
]
for name, d, maker, must_contain in edge:
    out = brand.display_full_model(d.get("model", ""), d.get("product", ""), d.get("oem_model", ""),
                                   d.get("family", ""), d.get("version", ""), d.get("sku", ""),
                                   d.get("manufacturer", "") or maker)
    if name == "全空":
        check(f"边界 {name}", out == "", f"得到 {out!r}")
    else:
        check(f"边界 {name}", must_contain in out, f"得到 {out!r}, 期望含 {must_contain!r}")

# ========== 6. 跨品牌误伤检测（短关键词陷阱） ==========
print("\n=== 6. 跨品牌误伤检测 ===")
MIS_MATCH_CASES = [
    ("Microsoft", "Microsoft"),
    ("MICROSOFT CORPORATION", "Microsoft"),
    ("AMI BIOS", ""),  # 不应误判为小米/Microsoft
    ("微小软件", ""),
    ("ASUS", "ASUS"),
    ("LENOVO", "Lenovo"),
    ("MSI", "MSI"),
    ("NEC", "NEC"),
    ("LG", "LG"),
    ("GPD", "GPD"),
    ("XMG", "XMG"),
]
for mfr, expected in MIS_MATCH_CASES:
    main, sub, series, logo = brand.detect(mfr, "", "", "", "", "", "", "")
    check(f"误伤 {mfr}", main == expected, f"得到 {main!r}, 期望 {expected!r}")

# ========== 7. 冗余折叠（重复代号 + 版本号） ==========
print("\n=== 7. 冗余折叠 ===")
FOLD_CASES = [
    ("ASUS TUF Gaming F15 FX507ZM_FX507ZM (1.0)", "ASUS TUF Gaming F15 FX507ZM"),
    ("ROG Strix G16 G614JV_G614JV (1.0)", "ROG Strix G16 G614JV"),
    ("FX507ZM_FX507ZM(1.0)", "FX507ZM"),
    ("IdeaPad 5 15AMN7_15AMN7", "IdeaPad 5 15AMN7"),
    ("ThinkBook 16P G5 IRX", "ThinkBook 16P G5 IRX"),
    ("iGame M16 Origa", "iGame M16 Origa"),
    ("Legion Y540-15IRH", "Legion Y540-15IRH"),
    ("Victus 15-fa0031tx", "Victus 15-fa0031tx"),
    ("MacBookPro18,3", "MacBookPro18,3"),
    ("LENOVO_MT_21N5_BU_idea_FM_ThinkBook 16p G5 IRX", "LENOVO_MT_21N5_BU_idea_FM_ThinkBook 16p G5 IRX"),
]
for src, expect in FOLD_CASES:
    got = brand._fold_model_text(src)
    check(f"折叠 {src[:28]}", got == expect, f"得到 {got!r}, 期望 {expect!r}")

# 折叠后 TUF 整机显示无重复代号/版本号/双 ASUS
tuf = brand.display_full_model("FX507ZM_FX507ZM(1.0)", "", "ASUS TUF Gaming F15 FX507ZM_FX507ZM (1.0)",
                               "TUF Gaming F15", "", "", "ASUSTeK COMPUTER INC.")
check("TUF 折叠后无重复代号", "FX507ZM_FX507ZM" not in tuf and "(1.0)" not in tuf, f"得到 {tuf!r}")
check("TUF 折叠后无双ASUS", not tuf[len("ASUSTeK COMPUTER INC."):].strip().upper().startswith("ASUS "), f"得到 {tuf!r}")

# ========== 汇总 ==========
print("\n" + "=" * 50)
print(f"通过: {ok_count}  失败: {fail_count}")
if fails:
    print("\n失败项:")
    for f in fails:
        print("  ✗", f)
else:
    print("全部通过 ✓")
sys.exit(1 if fail_count else 0)
