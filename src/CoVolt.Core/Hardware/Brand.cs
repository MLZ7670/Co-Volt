using System.Text.RegularExpressions;

namespace CoVolt.Core.Hardware;

/// <summary>电脑品牌 / 子品牌识别 + logo 资源映射（brand.py 移植）。</summary>
public static class Brand
{
    private static string Norm(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var chars = s.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || (c >= 0x4e00 && c <= 0x9fff));
        return new string(chars.ToArray());
    }

    private static readonly (string[] Keys, string Name, string Folder, string Logo)[] MainBrands =
    {
        (new[] { "LENOVO", "联想", "LIANXIANG" }, "Lenovo", "联想Lenovo", "Lenovo.png"),
        (new[] { "ASUS", "华硕", "ASUSTEK", "HUASHUO" }, "ASUS", "华硕ASUS", "ASUS.png"),
        (new[] { "HP", "惠普", "HEWLETT", "COMPAQ", "HUIPU" }, "HP", "惠普HP", "HP_Fries.png"),
        (new[] { "DELL", "戴尔", "DAIER" }, "Dell", "戴尔DELL", "Dell.png"),
        (new[] { "ACER", "宏碁", "ACERINC", "HONGQI" }, "Acer", "宏碁ACER", "Acer.png"),
        (new[] { "MSI", "MICROSTAR", "微星" }, "MSI", "微星MSI", "MSI.png"),
        (new[] { "HUAWEI", "华为" }, "Huawei", "华为Huawei", "Huawei.png"),
        (new[] { "HONOR", "荣耀", "RONGYAO" }, "Honor", "荣耀Honor", "Honor.png"),
        (new[] { "XIAOMI", "小米", "REDMI", "红米" }, "Xiaomi", "小米Xiaomi", "Xiaomi.png"),
        (new[] { "APPLE", "苹果", "PINGGUO" }, "Apple", "苹果Apple", "Apple.png"),
        (new[] { "SAMSUNG", "三星", "SANXING" }, "Samsung", "三星Samsung", "Samsung.png"),
        (new[] { "LG" }, "LG", "LG", "LG.png"),
        (new[] { "SONY", "索尼", "VAIO", "SUONI" }, "Sony", "索尼Sony", "Sony.png"),
        (new[] { "TOSHIBA", "东芝", "DYNABOOK", "DONGZHI" }, "Toshiba", "东芝Toshiba", "Toshiba.png"),
        (new[] { "FUJITSU", "富士通" }, "Fujitsu", "富士通Fujitsu", "Fujitsu.png"),
        (new[] { "THUNDEROBOT", "雷神", "LEISHEN" }, "Thunderobot", "雷神Thunderobot", "Thunderobot.png"),
        (new[] { "RAZER", "雷蛇", "LEISHE" }, "Razer", "雷蛇Razer", "Razer.png"),
        (new[] { "MECHREVO", "机械革命", "JIXIEGEMING" }, "Mechrevo", "机械革命Mechrevo", "Mechrevo.png"),
        (new[] { "MACHENIKE", "机械师", "JIXIESHI" }, "Machenike", "机械师Machenike", "Machenike.png"),
        (new[] { "COLORFUL", "七彩虹", "IGAME", "QICAIHONG" }, "Colorful", "七彩虹Colorful", "Colorful.png"),
        (new[] { "HASEE", "神舟", "SHENZHOU" }, "Hasee", "神舟Hasee", "Hasee.png"),
        (new[] { "CHUWI", "驰为", "CHIWEI" }, "Chuwi", "驰为Chuwi", "Chuwi.png"),
        (new[] { "MICROSOFT", "微软", "SURFACE", "WEIRUAN" }, "Microsoft", "微软Microsoft", "Microsoft.png"),
        (new[] { "SYSTEM76" }, "System76", "System76", "System76.png"),
        (new[] { "TUXEDO" }, "TUXEDO", "TUXEDO", "TUXEDO.png"),
        (new[] { "ALIENWARE", "外星人" }, "Alienware", "戴尔DELL", "Alienware.png"),
        (new[] { "XUANPAI", "玄派" }, "Xuanpai", "玄派Xuanpai", "Xuanpai.png"),
        (new[] { "TERRANS", "未来人类", "TERRANSFORCE" }, "TerransForce", "未来人类TerransForce", "TerransForce_Black.png"),
        (new[] { "FIREBAT", "火影" }, "Firebat", "火影Firebat", "Firebat.png"),
        (new[] { "NEC" }, "NEC", "NEC", "NEC.png"),
        (new[] { "PANASONIC", "松下" }, "Panasonic", "松下Panasonic", "Panasonic.png"),
        (new[] { "GPD" }, "GPD", "GPD", "GPD.png"),
        (new[] { "WOOINC", "吾空" }, "Wooinc", "吾空Wooinc", "Wooinc.png"),
        (new[] { "XMG" }, "XMG", "XMG", "XMG.png"),
    };

    private static readonly (string Folder, string[] Keys, string Name, string Logo)[] SubBrands =
    {
        ("联想Lenovo", new[] { "LEGION", "拯救者" }, "Legion 拯救者", "Legion.png"),
        ("联想Lenovo", new[] { "THINKBOOK" }, "ThinkBook", "ThinkBook.png"),
        ("联想Lenovo", new[] { "THINKPAD" }, "ThinkPad", "ThinkPad.png"),
        ("联想Lenovo", new[] { "YOGA" }, "Yoga", "Yoga.png"),
        ("联想Lenovo", new[] { "IDEAPAD", "IDEA" }, "IdeaPad", "IdeaPad.png"),
        ("联想Lenovo", new[] { "小新", "XIAOXIN" }, "小新", "Xiaoxin_CN.png"),
        ("联想Lenovo", new[] { "天骄", "TIANJIAO" }, "天骄", "Tianjiao_CN.png"),
        ("联想Lenovo", new[] { "慧天", "HUITIAN" }, "慧天", "Huitian_CN.png"),
        ("华硕ASUS", new[] { "ROG", "REPUBLICOFGAMERS", "玩家国度" }, "ROG 玩家国度", "ROG_Eyes_Red.png"),
        ("华硕ASUS", new[] { "天选", "TIANXUAN", "TXGAMING" }, "天选", "天选Tianxuan.png"),
        ("华硕ASUS", new[] { "TUF" }, "TUF Gaming", "TUF_Gaming.png"),
        ("华硕ASUS", new[] { "ZENBOOK" }, "Zenbook", "Zenbook.png"),
        ("惠普HP", new[] { "OMEN", "暗影精灵" }, "OMEN 暗影精灵", "OMEN.png"),
        ("惠普HP", new[] { "VICTUS", "光影精灵" }, "光影精灵", "Victus_Gaming.png"),
        ("惠普HP", new[] { "PAVILION" }, "Pavilion", "Pavilion.png"),
        ("惠普HP", new[] { "ELITEBOOK" }, "EliteBook", "EliteBook.png"),
        ("惠普HP", new[] { "PROBOOK" }, "ProBook", "ProBook.png"),
        ("惠普HP", new[] { "SPECTRE" }, "Spectre", "Spectre.png"),
        ("惠普HP", new[] { "HYPERX" }, "HyperX", "HyperX_Classic.png"),
        ("戴尔DELL", new[] { "ALIENWARE", "外星人" }, "Alienware 外星人", "Alienware.png"),
        ("戴尔DELL", new[] { "XPS" }, "XPS", "XPS.png"),
        ("宏碁ACER", new[] { "PREDATOR", "掠夺者" }, "Predator 掠夺者", "Predator.png"),
        ("华为Huawei", new[] { "MATEBOOK" }, "MateBook", "MateBook.png"),
        ("荣耀Honor", new[] { "HUNTER", "猎人", "LIEREN" }, "荣耀猎人 HUNTER", "Honor_Hunter.png"),
        ("荣耀Honor", new[] { "MAGICBOOK" }, "MagicBook", "MagicBook.png"),
        ("小米Xiaomi", new[] { "REDMI", "红米" }, "Redmi 红米", "Redmi.png"),
        ("苹果Apple", new[] { "MACBOOK" }, "MacBook", "MacBook.png"),
        ("三星Samsung", new[] { "GALAXYBOOK", "GALAXY" }, "Galaxy Book", "GalaxyBook.png"),
        ("LG", new[] { "GRAM" }, "Gram", "Gram.png"),
        ("微软Microsoft", new[] { "SURFACE" }, "Surface", "Surface.png"),
        ("雷蛇Razer", new[] { "BLADE", "灵刃" }, "Blade 灵刃", "Blade.png"),
        ("索尼Sony", new[] { "VAIO" }, "VAIO", "VAIO.png"),
        ("东芝Toshiba", new[] { "DYNABOOK" }, "Dynabook", "Dynabook.png"),
        ("七彩虹Colorful", new[] { "IGAME" }, "iGame", "iGame.png"),
    };

    /// <summary>返回 (主品牌, 子品牌, 系列名, logo 相对路径)。</summary>
    public static (string Main, string Sub, string Series, string LogoRel) Detect(string manufacturer = "",
        string model = "", string cpu = "", string family = "", string version = "", string sku = "",
        string product = "", string oemModel = "")
    {
        string m = Norm(manufacturer);
        string md = Norm(model);
        string clues = Norm(string.Join(" ", new[] { model, family, version, sku, cpu, product, oemModel }
            .Where(x => !string.IsNullOrEmpty(x))));

        (string Name, string Folder, string Logo)? main = null;
        foreach (var b in MainBrands)
            if (b.Keys.Any(k => m.Contains(k))) { main = (b.Name, b.Folder, b.Logo); break; }
        if (main is null)
            foreach (var b in MainBrands)
                if (b.Keys.Any(k => md.Contains(k) || clues.Contains(k))) { main = (b.Name, b.Folder, b.Logo); break; }
        if (main is null) return ("", "", "", "");

        string subName = "";
        string logoFile = main.Value.Logo;
        foreach (var s in SubBrands)
        {
            if (s.Folder != main.Value.Folder) continue;
            if (s.Keys.Any(k => clues.Contains(k))) { subName = s.Name; logoFile = s.Logo; break; }
        }
        string series = FoldModelText(BestSeries(model, product, oemModel, family, version, sku));
        return (main.Value.Name, subName, series, $"logos/{main.Value.Folder}/{logoFile}");
    }

    public static string FoldModelText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = Regex.Replace(text.Trim(), @"\s*\(\d+(?:\.\d+)*\)\s*$", "").Trim();
        return string.Join(" ", s.Split(' ').Select(tok =>
        {
            var m = Regex.Match(tok, @"^([A-Za-z0-9]+)_\1$");
            return m.Success ? m.Groups[1].Value : tok;
        }));
    }

    private static string BestSeries(string model, string product, string oemModel, string family, string version, string sku)
    {
        var candidates = new[] { oemModel, family, version, model, product, sku };
        string best = "";
        int bestScore = int.MinValue;
        foreach (var c in candidates)
        {
            var text = (c ?? "").Trim();
            if (text.Length == 0) continue;
            int score = Readability(text);
            if (score > bestScore) { bestScore = score; best = text; }
        }
        return best;
    }

    private static int Readability(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        string s = text.Trim();
        string upper = s.ToUpperInvariant();
        if (upper.Contains("_MT_") || upper.Contains("_BU_") || upper.Contains("_FM_")) return 0;
        int score = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 3;
        foreach (var kw in new[]
                 {
                     "THINKBOOK", "THINKPAD", "LEGION", "YOGA", "IDEAPAD", "ROG", "TUF", "TXGAMING", "OMEN", "VICTUS",
                     "PAVILION", "ALIENWARE", "XPS", "INSPIRON", "LATITUDE", "PREDATOR", "NITRO", "MATEBOOK",
                     "MAGICBOOK", "MACBOOK", "GALAXY", "SURFACE", "BLADE", "VAIO", "DYNABOOK", "IGAME", "ORIGA",
                     "小新", "天骄", "慧天",
                 })
            if (upper.Contains(kw)) score += 12;
        if (s.Length <= 8 && !s.Contains(' ')) score += 1;
        if (s.Length > 60) score -= 10;
        return score;
    }

    public static string DisplayFullModel(string model = "", string product = "", string oemModel = "",
        string family = "", string version = "", string sku = "", string manufacturer = "")
    {
        var candidates = new (string Src, string Text)[]
        {
            ("oem", oemModel), ("family", family), ("version", version), ("model", model), ("product", product), ("sku", sku),
        };
        string? best = null;
        int bestScore = int.MinValue;
        foreach (var (_, t) in candidates)
        {
            var text = (t ?? "").Trim();
            if (text.Length == 0) continue;
            int sc = Readability(text);
            if (sc > bestScore) { bestScore = sc; best = text; }
        }
        if (best is null) return "";
        best = FoldModelText(best);

        string maker = (manufacturer ?? "").Trim();
        if (maker.Length > 0)
        {
            var parts = best.Split(' ', 2);
            string first = parts[0].ToUpperInvariant();
            string makerU = maker.ToUpperInvariant();
            string makerFirst = makerU.Split(' ')[0];
            bool isBrand = first == makerU || first == makerFirst ||
                           (first.Length >= 4 && makerFirst.Length >= 4 && (first.Contains(makerFirst) || makerFirst.Contains(first)));
            if (isBrand) best = parts.Length > 1 ? parts[1] : "";
            best = (maker + " " + best).Trim();
        }

        string code = "";
        foreach (var (_, t) in candidates)
        {
            var text = (t ?? "").Trim();
            if (text.Length == 0 || text.Length > 8 || text.Contains(' ') || !text.Any(char.IsLetter)) continue;
            if (text.ToUpperInvariant() != best.ToUpperInvariant() && !best.ToUpperInvariant().Contains(text.ToUpperInvariant()))
            {
                code = text; break;
            }
        }
        if (code.Length > 0 && Readability(best) > 5) best = $"{best} ({code})";
        return best;
    }

    public static string HeroTitle(string manufacturer = "", string series = "", string fallbackModel = "")
    {
        string maker = (manufacturer ?? "").Trim();
        string ser = (series ?? "").Trim();
        string fallback = (fallbackModel ?? "").Trim();
        if (maker.Length > 0 && ser.Length > 0)
        {
            var parts = ser.Split(' ', 2);
            string first = parts[0].ToUpperInvariant();
            string makerFirst = maker.ToUpperInvariant().Split(' ')[0];
            bool isBrand = first == maker.ToUpperInvariant() || first == makerFirst ||
                           (first.Length >= 4 && makerFirst.Length >= 4 && (first.Contains(makerFirst) || makerFirst.Contains(first)));
            if (isBrand) ser = parts.Length > 1 ? parts[1] : "";
        }
        string title = string.Join(" ", new[] { maker, ser }.Where(x => x.Length > 0));
        if (title.Length > 0) return title;
        string alt = (maker + " " + fallback).Trim();
        return alt.Length > 0 ? alt : "Co-Volt 调校面板";
    }
}