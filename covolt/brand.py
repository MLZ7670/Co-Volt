# -*- coding: utf-8 -*-
"""电脑品牌/子品牌识别 + logo 资源映射（适配精简后的图标库）。

数据来源：
  - WMI: Manufacturer / Model（machine.collect()）
  - 注册表: SystemFamily / SystemVersion / SystemSKU / SystemProductName
    （比 WMI 更具体，能从 21N5 这种型号码反推出 ThinkBook 16p G5 IRX）

策略：
  1. 主品牌从 Manufacturer 判定（宽松匹配）。
  2. 子品牌从 Model + 注册表 Family/Version/SKU 合并判定（严格匹配）。
  3. 匹配不到子品牌就只用主品牌 logo（用户要求）。
  4. 返回 (主品牌, 子品牌, 系列名, logo路径)。

logo 路径对应 resources/logos/ 下现有文件（精简后 65 个）。
"""
from __future__ import annotations

import re


def _norm(s) -> str:
    # 健壮性：WMI/注册表正常返回 str，但上游偶发 None/数字/bytes 时不应抛异常。
    # 非 str 一律转 str 再归一；bytes 解码容错，乱码退化为忽略。
    if s is None:
        return ""
    if not isinstance(s, str):
        try:
            s = s.decode("utf-8", "ignore") if isinstance(s, (bytes, bytearray)) else str(s)
        except Exception:
            s = ""
    return re.sub(r"[^A-Z0-9\u4e00-\u9fff]", "", s.upper())


# 主品牌: (匹配关键词, 显示名, 文件夹, 主logo文件名)
# 关键词同时支持：英文/英文缩写、中文、中文全拼（不区分大小写）。
# 全拼由 _norm().upper() 归一，故 LIANXIANG/lianxiang/LianXiang 等价；只加较长的全拼，
# 避免 "MI" 这类过短词误伤 MICROSOFT、AMI 等。
MAIN_BRANDS = [
    (("LENOVO", "联想", "LIANXIANG"), "Lenovo", "联想Lenovo", "Lenovo.png"),
    (("ASUS", "华硕", "ASUSTEK", "HUASHUO"), "ASUS", "华硕ASUS", "ASUS.png"),
    (("HP", "惠普", "HEWLETT", "COMPAQ", "HUIPU"), "HP", "惠普HP", "HP_Fries.png"),
    (("DELL", "戴尔", "DAIER"), "Dell", "戴尔DELL", "Dell.png"),
    (("ACER", "宏碁", "ACERINC", "HONGQI"), "Acer", "宏碁ACER", "Acer.png"),
    (("MSI", "MICROSTAR", "微星"), "MSI", "微星MSI", "MSI.png"),
    (("HUAWEI", "华为"), "Huawei", "华为Huawei", "Huawei.png"),
    (("HONOR", "荣耀", "RONGYAO"), "Honor", "荣耀Honor", "Honor.png"),
    # 注意：不要用 "MI" 这种过短关键词，会误伤 MICROSOFT(MI)、AMI 等
    (("XIAOMI", "小米", "REDMI", "红米"), "Xiaomi", "小米Xiaomi", "Xiaomi.png"),
    (("APPLE", "苹果", "PINGGUO"), "Apple", "苹果Apple", "Apple.png"),
    (("SAMSUNG", "三星", "SANXING"), "Samsung", "三星Samsung", "Samsung.png"),
    (("LG",), "LG", "LG", "LG.png"),
    (("SONY", "索尼", "VAIO", "SUONI"), "Sony", "索尼Sony", "Sony.png"),
    (("TOSHIBA", "东芝", "DYNABOOK", "DONGZHI"), "Toshiba", "东芝Toshiba", "Toshiba.png"),
    (("FUJITSU", "富士通"), "Fujitsu", "富士通Fujitsu", "Fujitsu.png"),
    # 注意顺序：雷神拼音 LEISHEN 含雷蛇拼音 LEISHE，长词必须放前面，
    # 否则 LEISHEN 会被雷蛇抢先命中（首命中即 break）。两词互不为子串，不会反向误伤。
    (("THUNDEROBOT", "雷神", "LEISHEN"), "Thunderobot", "雷神Thunderobot", "Thunderobot.png"),
    (("RAZER", "雷蛇", "LEISHE"), "Razer", "雷蛇Razer", "Razer.png"),
    (("MECHREVO", "机械革命", "JIXIEGEMING"), "Mechrevo", "机械革命Mechrevo", "Mechrevo.png"),
    (("MACHENIKE", "机械师", "JIXIESHI"), "Machenike", "机械师Machenike", "Machenike.png"),
    (("COLORFUL", "七彩虹", "IGAME", "QICAIHONG"), "Colorful", "七彩虹Colorful", "Colorful.png"),
    (("HASEE", "神舟", "SHENZHOU"), "Hasee", "神舟Hasee", "Hasee.png"),
    (("CHUWI", "驰为", "CHIWEI"), "Chuwi", "驰为Chuwi", "Chuwi.png"),
    (("MICROSOFT", "微软", "SURFACE", "WEIRUAN"), "Microsoft", "微软Microsoft", "Microsoft.png"),
    (("SYSTEM76",), "System76", "System76", "System76.png"),
    (("TUXEDO",), "TUXEDO", "TUXEDO", "TUXEDO.png"),
    (("ALIENWARE", "外星人"), "Alienware", "戴尔DELL", "Alienware.png"),
    (("XUANPAI", "玄派"), "Xuanpai", "玄派Xuanpai", "Xuanpai.png"),
    (("TERRANS", "未来人类", "TERRANSFORCE"), "TerransForce", "未来人类TerransForce", "TerransForce_Black.png"),
    (("FIREBAT", "火影"), "Firebat", "火影Firebat", "Firebat.png"),
    (("NEC",), "NEC", "NEC", "NEC.png"),
    (("PANASONIC", "松下"), "Panasonic", "松下Panasonic", "Panasonic.png"),
    (("GPD",), "GPD", "GPD", "GPD.png"),
    (("WOOINC", "吾空"), "Wooinc", "吾空Wooinc", "Wooinc.png"),
    (("XMG",), "XMG", "XMG", "XMG.png"),
]

# 子品牌: (主品牌文件夹, 匹配关键词, 显示名, logo文件名)
# 只在本品牌内匹配，避免跨品牌误判
SUB_BRANDS = [
    # 联想（注意 ThinkBook 关键词要放在 THINK 系列前；小新/天骄/慧天为中文子品牌）
    ("联想Lenovo", ("LEGION", "拯救者"), "Legion 拯救者", "Legion.png"),
    ("联想Lenovo", ("THINKBOOK",), "ThinkBook", "ThinkBook.png"),
    ("联想Lenovo", ("THINKPAD",), "ThinkPad", "ThinkPad.png"),
    ("联想Lenovo", ("YOGA",), "Yoga", "Yoga.png"),
    ("联想Lenovo", ("IDEAPAD", "IDEA"), "IdeaPad", "IdeaPad.png"),
    ("联想Lenovo", ("小新", "XIAOXIN"), "小新", "Xiaoxin_CN.png"),
    ("联想Lenovo", ("天骄", "TIANJIAO"), "天骄", "Tianjiao_CN.png"),
    ("联想Lenovo", ("慧天", "HUITIAN"), "慧天", "Huitian_CN.png"),
    # 华硕
    ("华硕ASUS", ("ROG", "REPUBLICOFGAMERS", "玩家国度"), "ROG 玩家国度", "ROG_Eyes_Red.png"),
    # 天选系列部分机型在 WMI/注册表里标识为 "TX Gaming"（天选圆圈 7X 标志），
    # 而非 TUF Gaming。这类机器应显示天选 LOGO。本行在 TUF 行之前、首命中即 break：
    # 含 TXGAMING 的命中天选，纯 TUF Gaming 落到下一行显示 TUF LOGO，互不干扰。
    # 注意用完整词 TXGAMING 而非裸 TX，避免型号码（如 FA507TX）误伤成天选。
    ("华硕ASUS", ("天选", "TIANXUAN", "TXGAMING"), "天选", "天选Tianxuan.png"),
    ("华硕ASUS", ("TUF",), "TUF Gaming", "TUF_Gaming.png"),
    ("华硕ASUS", ("ZENBOOK",), "Zenbook", "Zenbook.png"),
    # 惠普
    ("惠普HP", ("OMEN", "暗影精灵"), "OMEN 暗影精灵", "OMEN.png"),
    ("惠普HP", ("VICTUS", "光影精灵"), "光影精灵", "Victus_Gaming.png"),
    ("惠普HP", ("PAVILION",), "Pavilion", "Pavilion.png"),
    ("惠普HP", ("ELITEBOOK",), "EliteBook", "EliteBook.png"),
    ("惠普HP", ("PROBOOK",), "ProBook", "ProBook.png"),
    ("惠普HP", ("SPECTRE",), "Spectre", "Spectre.png"),
    ("惠普HP", ("HYPERX",), "HyperX", "HyperX_Classic.png"),
    # 戴尔：只有外星人和 XPS 保留专属 logo，其余机型（含 Inspiron 灵越/游匣、Latitude）
    # 一律回退戴尔主标 Dell.png（用户要求摒弃 Inspiron 圆圈标与 Latitude 标）
    ("戴尔DELL", ("ALIENWARE", "外星人"), "Alienware 外星人", "Alienware.png"),
    ("戴尔DELL", ("XPS",), "XPS", "XPS.png"),
    # 宏碁：掠夺者保留专属 logo；Nitro 暗影骑士回退宏碁主标（用户要求）
    ("宏碁ACER", ("PREDATOR", "掠夺者"), "Predator 掠夺者", "Predator.png"),
    # 华为/荣耀/小米/苹果/三星/LG/微软/雷蛇/索尼/东芝
    ("华为Huawei", ("MATEBOOK",), "MateBook", "MateBook.png"),
    # 荣耀猎人（HUNTER / 猎人 / LIEREN）：大小写、拼音、中文均不区分。
    # _norm() 统一 .upper() 且保留中文，故英文大小写天然不敏感；
    # 中文"猎人"与拼音"LIEREN"一并纳入关键词，命中任一即显示猎人专属 logo。
    ("荣耀Honor", ("HUNTER", "猎人", "LIEREN"), "荣耀猎人 HUNTER", "Honor_Hunter.png"),
    ("荣耀Honor", ("MAGICBOOK",), "MagicBook", "MagicBook.png"),
    ("小米Xiaomi", ("REDMI", "红米"), "Redmi 红米", "Redmi.png"),
    ("苹果Apple", ("MACBOOK",), "MacBook", "MacBook.png"),
    ("三星Samsung", ("GALAXYBOOK", "GALAXY"), "Galaxy Book", "GalaxyBook.png"),
    ("LG", ("GRAM",), "Gram", "Gram.png"),
    ("微软Microsoft", ("SURFACE",), "Surface", "Surface.png"),
    ("雷蛇Razer", ("BLADE", "灵刃"), "Blade 灵刃", "Blade.png"),
    ("索尼Sony", ("VAIO",), "VAIO", "VAIO.png"),
    ("东芝Toshiba", ("DYNABOOK",), "Dynabook", "Dynabook.png"),
    # 七彩虹 iGame 系列
    ("七彩虹Colorful", ("IGAME",), "iGame", "iGame.png"),
]


def detect(manufacturer="", model="", cpu="", family="", version="", sku="", product="", oem_model=""):
    """返回 (主品牌名, 子品牌名或"", 系列名或"", logo相对路径或"")。

    - 主品牌：Manufacturer（读不到时用 model/family 兜底）
    - 子品牌：model + 注册表 family/version/sku + OEM Model + cpu 合并匹配
    - 系列名：优先 OEM Model（最可读），其次 SystemFamily，再 SystemVersion，再 model
    """
    m = _norm(manufacturer)
    md = _norm(model)
    # 合并所有可能的子品牌线索
    clues = _norm(" ".join(str(x) for x in (model, family, version, sku, cpu, product, oem_model) if x))

    main = None
    for keys, name, folder, logo in MAIN_BRANDS:
        if any(k in m for k in keys):
            main = (name, folder, logo)
            break
    if not main:
        for keys, name, folder, logo in MAIN_BRANDS:
            if any(k in md or k in clues for k in keys):
                main = (name, folder, logo)
                break
    if not main:
        return "", "", "", ""

    main_name, folder, main_logo = main

    sub_name = ""
    logo_file = main_logo
    for sub_folder, keys, name, logo in SUB_BRANDS:
        if sub_folder != folder:
            continue
        if any(k in clues for k in keys):
            sub_name = name
            logo_file = logo
            break

    # 系列名：综合所有来源，按可读性挑最完整的型号（如 iGame M16 Origa / ThinkBook 16P G5 IRX），
    # 不用固定顺序（否则 SystemFamily="iGame" 会截断掉 "M16 Origa"）
    series = _best_series(model=model, product=product, oem_model=oem_model,
                          family=family, version=version, sku=sku)
    series = _fold_model_text(series)  # Hero 标题也折叠；clues 用原始值，识别不受影响

    return main_name, sub_name, series, f"logos/{folder}/{logo_file}"


def display_model(model="", product=""):
    """返回型号文本（WMI Model 与注册表 SystemProductName 相同则只取其一）。

    - model == product（常见于 21N5）→ 只显示一个
    - 否则显示 "model / product"（不同才并列）
    """
    model = (str(model) if model is not None else "").strip()
    product = (str(product) if product is not None else "").strip()
    if not model:
        return product
    if not product or model.upper() == product.upper():
        return model
    return f"{model} / {product}"


def _fold_model_text(text):
    """折叠型号文本里的冗余写法，只影响显示，不参与品牌识别。

    只处理两种确定模式，绝不模糊匹配：
      1) 结尾版本号 (1.0) / (2.1.3) —— 纯数字+点号才去掉
      2) 某个词是 XXX_XXX 且两边完全相同 —— 折叠成 XXX
    例：
      "ASUS TUF Gaming F15 FX507ZM_FX507ZM (1.0)" -> "ASUS TUF Gaming F15 FX507ZM"
      "ROG Strix G16 G614JV_G614JV (1.0)"        -> "ROG Strix G16 G614JV"
    连字符写法（Y540-15IRH / 15-fa0031tx）、SKU 编码、普通型号一律不动。
    """
    if not text:
        return ""
    s = str(text).strip()
    # 1) 去掉结尾纯数字/点号的版本号括号（含紧贴写法 FX507ZM(1.0)）
    s = re.sub(r"\s*\(\d+(?:\.\d+)*\)\s*$", "", s).strip()
    # 2) 逐词折叠：只有 XXX_XXX 两段完全相同才折叠
    def _fold_token(tok):
        m = re.fullmatch(r"([A-Za-z0-9]+)_\1", tok)
        return m.group(1) if m else tok
    return " ".join(_fold_token(t) for t in s.split(" "))


def _best_series(model="", product="", oem_model="", family="", version="", sku=""):
    """从各来源里按可读性评分挑出最完整的型号文本（不带制造商前缀）。

    不再用固定优先级——固定顺序会让 SystemFamily="iGame" 这类短系列名
    抢在完整的 WMI Model="iGame M16 Origa" 前面，导致型号被截断。
    """
    candidates = (oem_model, family, version, model, product, sku)
    scored = []
    for text in candidates:
        text = (str(text) if text is not None else "").strip()
        if not text:
            continue
        scored.append((_readability(text), text))
    if not scored:
        return ""
    scored.sort(key=lambda x: -x[0])
    return scored[0][1]


def _readability(text):
    """给型号文本打分：越高越像人类可读的完整型号。"""
    if not text:
        return -1
    s = str(text).strip()
    if not s:
        return -1
    # SKU 编码（含 _MT_/_BU_ 等）最差
    if "_MT_" in s.upper() or "_BU_" in s.upper() or "_FM_" in s.upper():
        return 0
    score = 0
    # 含空格分词（ThinkBook 16P G5 IRX）说明是完整型号
    score += len(s.split()) * 3
    # 含已知系列关键词
    upper = s.upper()
    for kw in ("THINKBOOK", "THINKPAD", "LEGION", "YOGA", "IDEAPAD", "ROG", "TUF", "TXGAMING",
               "OMEN", "VICTUS", "PAVILION", "ALIENWARE", "XPS", "INSPIRON", "LATITUDE",
               "PREDATOR", "NITRO", "MATEBOOK", "MAGICBOOK", "MACBOOK", "GALAXY",
               "SURFACE", "BLADE", "VAIO", "DYNABOOK", "IGAME", "ORIGA", "小新", "天骄", "慧天"):
        if kw in upper:
            score += 12
    # 纯型号码（短、无空格，如 21N5）分数低
    if len(s) <= 8 and " " not in s:
        score += 1
    # 太长可能是描述文本
    if len(s) > 60:
        score -= 10
    return score


def display_full_model(model="", product="", oem_model="", family="", version="", sku="", manufacturer=""):
    """综合所有来源，挑最可读的型号展示（带制造商前缀）。

    来源优先级按可读性评分：OEM Model / SystemFamily / SystemVersion 通常最高，
    WMI Model 与 SystemProductName 多为型号码（21N5），最低。
    型号前加制造商（如 LENOVO ThinkBook 16P G5 IRX），若型号已含制造商则不重复。
    """
    candidates = [
        ("oem", oem_model),
        ("family", family),
        ("version", version),
        ("model", model),
        ("product", product),
        ("sku", sku),
    ]
    # 按可读性评分排序，取分数最高的作为展示型号
    scored = []
    for _src, text in candidates:
        text = (str(text) if text is not None else "").strip()
        if not text:
            continue
        scored.append((_readability(text), _src, text))
    scored.sort(key=lambda x: -x[0])

    if not scored:
        return ""

    best = _fold_model_text(scored[0][2])  # 折叠冗余代号/版本号，仅影响显示

    # 制造商前缀：严格使用来源字段原值（含大小写），不自行改写。
    # 只剥掉"确实是制造商"的前缀（如 ASUSTeK COMPUTER INC. 型号写成 ASUS TUF... 的 ASUS）。
    # 注意：iGame/Legion/TUF 这类子品牌是型号的一部分，绝不作为制造商词剥掉。
    maker = (str(manufacturer) if manufacturer is not None else "").strip()
    if maker:
        parts = best.split(" ", 1)
        if parts:
            first = parts[0].upper()
            maker_u = maker.upper()
            maker_first = maker_u.split(" ", 1)[0]
            # 仅当型号首词就是制造商整体/首词，或与该制造商首词互相包含时才剥
            # （ASUS ↔ ASUSTeK、DELL ↔ Dell Inc.）。brand_words 通用表已移除，
            # 因为它会把 iGame/Legion 等子品牌误判成制造商而剥掉型号前半段。
            is_brand = (first == maker_u or first == maker_first or
                        (len(first) >= 4 and len(maker_first) >= 4 and
                         (first in maker_first or maker_first in first)))
            if is_brand:
                best = parts[1] if len(parts) > 1 else ""
        best = f"{maker} {best}".strip()

    # 短型号码（如 21N5）补充在括号里，仅当它确实与可读型号不同、
    # 且不是可读型号的子串（避免 "iGame M16 Origa" 被补成 "... (iGame)"）。
    code = ""
    for _src, text in candidates:
        text = (str(text) if text is not None else "").strip()
        # 短型号码必须含字母（排除 "1.04" 这类纯数字/点号的版本号），
        # 且长度短、无空格
        if not text or len(text) > 8 or " " in text or not any(c.isalpha() for c in text):
            continue
        if text.upper() != best.upper() and text.upper() not in best.upper():
            code = text
            break
    if code and _readability(best) > 5:
        best = f"{best} ({code})"
    return best


def hero_title(manufacturer="", series="", fallback_model=""):
    """生成 Hero 标题：制造商 + 系列名，制造商与系列首词重复时只留一份。

    与 display_full_model 的去重规则一致（ASUS↔ASUSTeK 互相包含也算重复），
    保证 Hero 标题和型号行不会出现两个 ASUS。
    """
    maker = (str(manufacturer) if manufacturer is not None else "").strip()
    ser = (str(series) if series is not None else "").strip()
    fallback_model = (str(fallback_model) if fallback_model is not None else "").strip()
    if maker and ser:
        first = ser.split(" ", 1)[0].upper()
        maker_first = maker.upper().split(" ", 1)[0]
        is_brand = (first == maker.upper() or first == maker_first or
                    (len(first) >= 4 and len(maker_first) >= 4 and
                     (first in maker_first or maker_first in first)))
        if is_brand:
            ser = ser.split(" ", 1)[1] if " " in ser else ""
    title = " ".join(x for x in (maker, ser) if x).strip()
    return title or f"{maker} {fallback_model}".strip() or "Co-Volt 调校面板"


def logo_path(**kwargs):
    """只返回 logo 资源相对路径。"""
    return detect(**kwargs)[3]
