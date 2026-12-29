using System.Text.RegularExpressions;

namespace PoE2ItemChecker;

internal sealed record ModLine(string Kind, string Header, string Text, int? Tier, double? RollPct);

internal sealed class ItemInfo
{
    public string ItemClass = "";
    public string Rarity = "";
    public string Name = "";
    public string Base = "";
    public int? ItemLevel;
    public int? Quality;
    public List<ModLine> Mods = new();
    public List<string> Properties = new();
    public double? PhysDps;
    public double? EleDps;
    public double? TotalDps;
    public double? CritChance;
    public double? Aps;
}

internal static class ItemParser
{
    private static readonly Regex TierRe = new(@"\(Tier:\s*(\d+)\)", RegexOptions.Compiled);
    private static readonly Regex RollRe = new(@"([+-]?\d+(?:\.\d+)?)\((\d+(?:\.\d+)?)[-–](\d+(?:\.\d+)?)\)", RegexOptions.Compiled);
    private static readonly Regex RangeRe = new(@"(\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    public static bool LooksLikeItem(string text) =>
        (text.Contains("Item Class:") && text.Contains("Rarity:"))
        || (text.Contains("物品類別") && text.Contains("稀有度"));

    public static ItemInfo Parse(string text)
    {
        var item = new ItemInfo();
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToList();
        string kind = "Explicit";
        string header = "";
        int? tier = null;
        var nameLines = new List<string>();
        bool pastHeader = false;

        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            if (line.StartsWith("Item Class:")) { item.ItemClass = line[11..].Trim(); continue; }
            if (line.StartsWith("Rarity:")) { item.Rarity = line[7..].Trim(); pastHeader = true; continue; }
            if (line.StartsWith("--------")) { if (nameLines.Count > 0 && item.Name.Length == 0) AssignName(item, nameLines); continue; }
            if (line.StartsWith("Item Level:"))
            {
                if (int.TryParse(Regex.Match(line, @"\d+").Value, out int il)) item.ItemLevel = il;
                continue;
            }
            if (line.StartsWith("Quality:"))
            {
                if (int.TryParse(Regex.Match(line, @"\d+").Value, out int q)) item.Quality = q;
                item.Properties.Add(line); continue;
            }
            if (line.StartsWith("{") && line.EndsWith("}"))
            {
                header = line.Trim('{', '}', ' ');
                kind = header.Contains("Implicit") ? "Implicit"
                     : header.Contains("Prefix") ? "Prefix"
                     : header.Contains("Suffix") ? "Suffix"
                     : header.Contains("Rune") ? "Rune"
                     : header.Contains("Enchant") ? "Enchant"
                     : header.Contains("Desecrated") ? "Desecrated"
                     : "Explicit";
                var m = TierRe.Match(header);
                tier = m.Success ? int.Parse(m.Groups[1].Value) : null;
                continue;
            }
            if (IsProperty(line)) { item.Properties.Add(line); ParseProperty(item, line); continue; }
            if (line.StartsWith("Requires:") || line.StartsWith("Sockets:") || line.StartsWith("Note:")
                || line.StartsWith("Corrupted") || line.StartsWith("Mirrored") || line.StartsWith("Unidentified"))
            { item.Properties.Add(line); continue; }

            if (item.Name.Length == 0 && pastHeader && nameLines.Count < 2
                && !line.Contains(':') && item.Mods.Count == 0 && item.Properties.Count == 0)
            { nameLines.Add(line); continue; }

            item.Mods.Add(new ModLine(kind, header, line, tier, RollPercent(line)));
            header = ""; tier = null; kind = "Explicit";
        }
        if (item.Name.Length == 0) AssignName(item, nameLines);

        if (item.PhysDps is not null || item.EleDps is not null)
            item.TotalDps = (item.PhysDps ?? 0) + (item.EleDps ?? 0);
        return item;
    }

    private static void AssignName(ItemInfo item, List<string> nameLines)
    {
        if (nameLines.Count >= 2) { item.Name = nameLines[0]; item.Base = nameLines[1]; }
        else if (nameLines.Count == 1) { item.Name = nameLines[0]; item.Base = nameLines[0]; }
    }

    private static bool IsProperty(string line) =>
        line.StartsWith("Physical Damage:") || line.StartsWith("Elemental Damage:")
        || line.StartsWith("Chaos Damage:") || line.StartsWith("Critical Hit Chance:")
        || line.StartsWith("Critical Strike Chance:") || line.StartsWith("Attacks per Second:")
        || line.StartsWith("Armour:") || line.StartsWith("Evasion Rating:")
        || line.StartsWith("Energy Shield:") || line.StartsWith("Ward:")
        || line.StartsWith("Block chance:") || line.StartsWith("Spirit:");

    private static void ParseProperty(ItemInfo item, string line)
    {
        double aps = item.Aps ?? 0;
        if (line.StartsWith("Attacks per Second:"))
        {
            if (double.TryParse(Regex.Match(line, @"[\d.]+").Value, out double a)) item.Aps = a;
            return;
        }
        if (line.Contains("Critical") && line.Contains("Chance:"))
        {
            if (double.TryParse(Regex.Match(line, @"[\d.]+").Value, out double c)) item.CritChance = c;
            return;
        }
        bool phys = line.StartsWith("Physical Damage:");
        bool ele = line.StartsWith("Elemental Damage:") || line.StartsWith("Chaos Damage:");
        if ((phys || ele) && aps > 0)
        {
            double dps = 0;
            foreach (Match m in RangeRe.Matches(line))
            {
                double lo = double.Parse(m.Groups[1].Value), hi = double.Parse(m.Groups[2].Value);
                dps += (lo + hi) / 2.0 * aps;
            }
            if (phys) item.PhysDps = dps; else item.EleDps = (item.EleDps ?? 0) + dps;
        }
        else if (phys || ele)
        {
            // APS line may come after damage lines; store raw and recompute later is skipped,
            // PoE2 copy order puts damage before APS, so stash ranges.
            item.Properties.Add("RAWDMG:" + line);
        }
    }

    public static void RecomputeDps(ItemInfo item)
    {
        if (item.Aps is null) return;
        foreach (var p in item.Properties.Where(p => p.StartsWith("RAWDMG:")).ToList())
        {
            string line = p[7..];
            double dps = 0;
            foreach (Match m in RangeRe.Matches(line))
                dps += (double.Parse(m.Groups[1].Value) + double.Parse(m.Groups[2].Value)) / 2.0 * item.Aps.Value;
            if (line.StartsWith("Physical")) item.PhysDps = dps;
            else item.EleDps = (item.EleDps ?? 0) + dps;
        }
        item.Properties.RemoveAll(p => p.StartsWith("RAWDMG:"));
        if (item.PhysDps is not null || item.EleDps is not null)
            item.TotalDps = (item.PhysDps ?? 0) + (item.EleDps ?? 0);
    }

    private static double? RollPercent(string line)
    {
        var matches = RollRe.Matches(line);
        if (matches.Count == 0) return null;
        double sum = 0; int n = 0;
        foreach (Match m in matches)
        {
            double v = double.Parse(m.Groups[1].Value);
            double lo = double.Parse(m.Groups[2].Value);
            double hi = double.Parse(m.Groups[3].Value);
            if (hi <= lo) continue;
            sum += Math.Clamp((v - lo) / (hi - lo), 0, 1) * 100;
            n++;
        }
        return n == 0 ? null : sum / n;
    }
}

internal static class Scorer
{
    public static (double Score, string Grade, string Advice) Score(ItemInfo item, string preset = "通用", string customKeywords = "")
    {
        var explicitMods = item.Mods.Where(m => m.Kind is "Prefix" or "Suffix" or "Explicit" or "Desecrated").ToList();
        if (explicitMods.Count == 0)
            return (0, "-", "冇詞綴資料。用 Ctrl+Alt+C 複製可以連 Tier 一齊睇。");

        double total = 0, weight = 0;
        foreach (var m in explicitMods)
        {
            double tierScore = m.Tier switch
            {
                1 => 100, 2 => 82, 3 => 64, 4 => 46, 5 => 30, 6 => 18,
                _ => 55 // unknown tier: neutral
            };
            double roll = m.RollPct ?? 50;
            double w = BuildWeights.Multiplier(preset, customKeywords, m.Text + " " + m.Header);
            total += (tierScore * 0.65 + roll * 0.35) * w;
            // v2.5：分母最少計 1，低權重（唔啱 build/已滿抗）詞綴真係拉低分。
            // 舊版分母跟 w 縮細，換走有用詞綴做無用詞綴反而可能高分。
            weight += Math.Max(w, 1.0);
        }
        double score = total / weight;

        // Bonus: high item level can roll top tiers; quality.
        if (item.ItemLevel >= 82) score += 3;
        else if (item.ItemLevel >= 75) score += 1.5;
        if (item.Quality >= 20) score += 2;

        score = Math.Clamp(score, 0, 100);
        string grade = score >= 85 ? "S" : score >= 72 ? "A" : score >= 58 ? "B" : score >= 42 ? "C" : "D";
        int prefixes = explicitMods.Count(m => m.Kind == "Prefix");
        int suffixes = explicitMods.Count(m => m.Kind == "Suffix");
        int openP = Math.Max(0, 3 - prefixes), openS = Math.Max(0, 3 - suffixes);
        string advice = grade switch
        {
            "S" => "極品詞綴組合，值得留／高價賣，唔好亂洗。",
            "A" => $"好裝。仲有 {openP} 前綴 {openS} 後綴空位，可以考慮做裝補詞。",
            "B" => $"中上。空位 {openP} 前 {openS} 後；啱 build 先留，唔啱就賣。",
            "C" => "普通。開荒過渡可用， endgame 唔值得投資通貨。",
            _ => "詞綴偏弱，建議分解／賣 NPC，除非底材稀有。"
        };
        return (score, grade, advice);
    }
}

internal static class TcNormalizer
{
    private static readonly (string Tc, string En)[] Map =
    {
        ("物品類別:", "Item Class:"), ("物品类别:", "Item Class:"),
        ("稀有度:", "Rarity:"), ("物品等級:", "Item Level:"), ("物品等级:", "Item Level:"),
        ("品質:", "Quality:"), ("品质:", "Quality:"),
        ("物理傷害:", "Physical Damage:"), ("物理伤害:", "Physical Damage:"),
        ("元素傷害:", "Elemental Damage:"), ("元素伤害:", "Elemental Damage:"),
        ("混沌傷害:", "Chaos Damage:"),
        ("暴擊率:", "Critical Hit Chance:"), ("暴擊機率:", "Critical Hit Chance:"),
        ("暴击率:", "Critical Hit Chance:"),
        ("每秒攻擊次數:", "Attacks per Second:"), ("每秒攻击次数:", "Attacks per Second:"),
        ("護甲:", "Armour:"), ("护甲:", "Armour:"),
        ("閃避值:", "Evasion Rating:"), ("閃避:", "Evasion Rating:"),
        ("能量護盾:", "Energy Shield:"), ("能量护盾:", "Energy Shield:"),
        ("格擋機率:", "Block chance:"), ("格挡机率:", "Block chance:"),
        ("精魂:", "Spirit:"), ("需求:", "Requires:"), ("插槽:", "Sockets:"),
        ("前綴詞綴", "Prefix Modifier"), ("後綴詞綴", "Suffix Modifier"),
        ("前綴", "Prefix"), ("後綴", "Suffix"),
        ("固有詞綴", "Implicit Modifier"), ("固定詞綴", "Implicit Modifier"),
        ("固有", "Implicit"), ("符文", "Rune"), ("附魔", "Enchant"), ("褻瀆", "Desecrated"),
        ("階級:", "Tier:"), ("階級：", "Tier:"), ("等级:", "Tier:"),
        ("已腐化", "Corrupted"), ("已鏡像", "Mirrored"), ("未鑑定", "Unidentified"),
    };

    public static string Normalize(string text)
    {
        string t = text.Replace('：', ':');
        foreach (var (tc, en) in Map) t = t.Replace(tc, en);
        // Rarity values on the Rarity line
        t = Regex.Replace(t, @"Rarity:\s*稀有", "Rarity: Rare");
        t = Regex.Replace(t, @"Rarity:\s*魔法", "Rarity: Magic");
        t = Regex.Replace(t, @"Rarity:\s*傳奇", "Rarity: Unique");
        t = Regex.Replace(t, @"Rarity:\s*普通", "Rarity: Normal");
        t = Regex.Replace(t, @"Rarity:\s*通貨", "Rarity: Currency");
        return t;
    }
}

internal static class BuildWeights
{
    public static readonly Dictionary<string, (string[] Keywords, double Mult)[]> Presets = new()
    {
        ["通用"] = Array.Empty<(string[], double)>(),
        // v2.5：Lam 已由閃電近戰 Charged Slash 轉剔骨 Eviscerate
        // （Frenzy-Charge 物理 Strike，唔係 bleed-main，Engage loop），
        // Lv91、昇華 8/8。權重按 Lam 2026-12-28/29 現面板缺口訂：
        // Life 2,327、護甲 8,036、火抗 56（差 19 滿）、冰/電抗已滿 75、
        // 混沌抗 28 偏低、Spirit 90/136 有餘量。
        ["萬兵之主·剔骨 (Master at Arms)"] = new[]
        {
            // 高：主輸出（技能等級/物理/攻速）+ 最大缺口（生命/火抗/混沌抗）
            (new[] { "Level of all Melee", "Level of all Attack", "近戰技能等級", "攻擊技能等級" }, 1.9),
            (new[] { "Physical Damage", "物理傷害", "物理伤害" }, 1.85),
            (new[] { "maximum Life", "最大生命" }, 1.8),
            (new[] { "Attack Speed", "攻擊速度", "攻击速度" }, 1.75),
            (new[] { "Fire Resistance", "火焰抗性" }, 1.75),   // 56，差 19 滿
            (new[] { "Chaos Resistance", "混沌抗性" }, 1.75),  // 28 偏低
            // 中高：護甲、暴傷、續航、移速、全元素抗（同時補火抗）
            (new[] { "Armour", "護甲", "护甲" }, 1.5),
            (new[] { "Critical Damage", "暴擊傷害", "暴击伤害" }, 1.5),
            (new[] { "all Elemental Resistances", "所有元素抗性", "全元素抗性" }, 1.5),
            (new[] { "Damage Leeched as Life", "Leech", "偷取生命", "偷取" }, 1.45),
            (new[] { "Life Regeneration", "生命回復", "生命再生" }, 1.45),
            (new[] { "Movement Speed", "移動速度", "移动速度" }, 1.45),
            // 中：近戰泛稱、暴擊泛稱、通用抗性、屬性、精魂（有餘量）
            (new[] { "Melee", "近戰", "近战" }, 1.4),
            (new[] { "Critical", "暴擊", "暴击" }, 1.3),
            (new[] { "Resistance", "抗性" }, 1.2),
            (new[] { "Strength", "力量" }, 1.15),
            (new[] { "Dexterity", "敏捷" }, 1.15),
            (new[] { "Spirit", "精魂" }, 1.15),
            (new[] { "Evasion", "閃避", "闪避" }, 1.1),
            // 低：已滿抗、唔啱剔骨嘅元素傷、過剩/無關詞綴（<1 拉低佔比）
            (new[] { "Cold Resistance", "冰冷抗性" }, 0.7),       // 已滿 75
            (new[] { "Lightning Resistance", "閃電抗性", "闪电抗性" }, 0.7), // 已滿 75
            (new[] { "Lightning Damage", "閃電傷害", "闪电伤害" }, 0.6),
            (new[] { "Elemental Damage", "元素傷害", "元素伤害" }, 0.6),
            (new[] { "Fire Damage", "火焰傷害" }, 0.6),
            (new[] { "Cold Damage", "冰冷傷害" }, 0.6),
            (new[] { "Warcry", "戰吼", "战吼" }, 0.6),
            (new[] { "Block", "格擋", "格挡" }, 0.6),
            (new[] { "Break Armour", "破甲", "破壞護甲", "击碎护甲" }, 0.6),
            (new[] { "Stun Threshold", "暈眩門檻" }, 0.7),
            (new[] { "Damage to Attackers", "對攻擊者" }, 0.5), // 荊棘，唔係武器物理傷
            (new[] { "Rarity of Items", "物品稀有度" }, 0.5),
            (new[] { "Accuracy", "命中" }, 0.4),
            (new[] { "Mana", "魔力" }, 0.3),
            (new[] { "Light Radius", "光照範圍", "照亮範圍" }, 0.1),
        },
        ["物理攻擊"] = new[]
        {
            (new[] { "Physical Damage", "物理傷害", "物理伤害" }, 1.6),
            (new[] { "Attack Speed", "攻擊速度", "攻击速度" }, 1.4),
            (new[] { "Critical", "暴擊", "暴击" }, 1.3),
            (new[] { "Accuracy", "命中" }, 1.2),
            (new[] { "Life", "生命" }, 1.15),
            (new[] { "Resistance", "抗性" }, 1.1),
        },
        ["元素法術"] = new[]
        {
            (new[] { "Spell Damage", "法術傷害", "法术伤害" }, 1.6),
            (new[] { "Cast Speed", "施放速度" }, 1.4),
            (new[] { "Level of all", "寶石等級", "宝石等级" }, 1.8),
            (new[] { "Critical", "暴擊" }, 1.3),
            (new[] { "Energy Shield", "能量護盾" }, 1.2),
            (new[] { "Mana", "魔力" }, 1.15),
        },
        ["召喚"] = new[]
        {
            (new[] { "Minion", "召喚物", "召唤物" }, 1.7),
            (new[] { "Spirit", "精魂" }, 1.5),
            (new[] { "Level of all", "寶石等級" }, 1.6),
            (new[] { "Life", "生命" }, 1.15),
            (new[] { "Resistance", "抗性" }, 1.1),
        },
        ["坦克生存"] = new[]
        {
            (new[] { "Life", "生命" }, 1.6),
            (new[] { "Armour", "護甲" }, 1.4),
            (new[] { "Evasion", "閃避" }, 1.3),
            (new[] { "Energy Shield", "能量護盾" }, 1.3),
            (new[] { "Resistance", "抗性" }, 1.35),
            (new[] { "Block", "格擋" }, 1.3),
            (new[] { "Movement Speed", "移動速度" }, 1.25),
        },
    };

    public static double Multiplier(string preset, string customKeywords, string modText)
    {
        // 最長關鍵詞勝出（最具體）：例如 "Lightning Resistance" 要贏過
        // 通用 "Resistance"，"Break Armour" 要贏過 "Armour"。
        // 權重可以 <1（過剩/唔啱 build 嘅詞綴拉低佔比），舊版用 Math.Max
        // 令低權重永遠壓唔到 1.0 以下，v2.4 修正。
        double mult = 1.0;
        int bestLen = -1;
        if (Presets.TryGetValue(preset, out var rules))
            foreach (var (keywords, m) in rules)
                foreach (var k in keywords)
                    if (k.Length > bestLen && modText.Contains(k, StringComparison.OrdinalIgnoreCase))
                    { mult = m; bestLen = k.Length; }
        foreach (var kw in customKeywords.Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (modText.Contains(kw, StringComparison.OrdinalIgnoreCase))
                mult = Math.Max(mult, 1.5);
        return mult;
    }
}

