using System.Text.RegularExpressions;

namespace PoE2CraftAdvisor;

// ---------- Item parsing (Ctrl+Alt+C advanced copy, EN + TC best effort) ----------
internal sealed record ModLine(string Kind, string Header, string Text, int? Tier);

internal sealed class ItemInfo
{
    public string ItemClass = "";
    public string Rarity = "";
    public string Name = "";
    public string Base = "";
    public int? ItemLevel;
    public int ReqStr, ReqDex, ReqInt;
    public List<ModLine> Mods = new();
    public bool Corrupted;
    public int PrefixCount => Mods.Count(m => m.Kind == "Prefix");
    public int SuffixCount => Mods.Count(m => m.Kind == "Suffix");
    public int DesecratedCount => Mods.Count(m => m.Kind == "Desecrated");
    public int DesecratedPrefixCount => Mods.Count(m => m.Kind == "Desecrated"
        && (m.Header.Contains("Prefix") || m.Header.Contains("前綴")));
    public int DesecratedSuffixCount => Mods.Count(m => m.Kind == "Desecrated"
        && (m.Header.Contains("Suffix") || m.Header.Contains("後綴")));
    public bool HasFractured => Mods.Any(m => m.Header.Contains("Fractured") || m.Header.Contains("破裂")
        || m.Text.Contains("(fractured)", StringComparison.OrdinalIgnoreCase) || m.Text.Contains("(破裂)"));
    public bool HasEssenceMod => Mods.Any(m => m.Header.Contains("Essence") || m.Header.Contains("精髓")
        || m.Header.Contains("Crafted") || m.Header.Contains("工藝")
        || m.Text.Contains("(crafted)", StringComparison.OrdinalIgnoreCase));
    public bool HasSideInfo => Mods.Any(m => m.Kind is "Prefix" or "Suffix");
    public (int maxP, int maxS) SlotCaps() =>
        (ItemClass.Contains("Jewel") || ItemClass.Contains("珠寶")) && Rarity is "Rare" or "稀有" ? (2, 2)
        : Rarity switch
        {
            "Magic" or "魔法" => (1, 1),
            "Rare" or "稀有" => (3, 3),
            _ => (0, 0),
        };
}

internal static class ItemParser
{
    private static readonly Regex TierRe = new(@"\(Tier:\s*(\d+)\)|\(階級[:：]\s*(\d+)\)", RegexOptions.Compiled);

    /// <summary>v1.13 (0009 L2): 統一稀有度（EN/繁中）。「普通」白裝以前冇轉做 Normal，計劃會跳過蛻變/增幅/富豪。</summary>
    public static string NormalizeRarity(string rarity) => rarity.Trim() switch
    {
        "Normal" or "普通" => "Normal",
        "Magic" or "魔法" => "Magic",
        "Rare" or "稀有" => "Rare",
        "Unique" or "傳奇" or "獨特" => "Unique",
        "" => "Rare",
        var r => r,
    };

    /// <summary>v1.13 (0009 L7): 行尾內嵌標記（普通 Ctrl+C 冇 {header} 時用）。</summary>
    private static string? InlineKind(string line)
    {
        string l = line.ToLowerInvariant();
        if (l.EndsWith("(implicit)") || line.EndsWith("(固有)")) return "Implicit";
        if (l.EndsWith("(rune)") || line.EndsWith("(符文)")) return "Rune";
        if (l.EndsWith("(enchant)") || line.EndsWith("(附魔)")) return "Enchant";
        if (l.EndsWith("(desecrated)") || line.EndsWith("(褻瀆)")) return "Desecrated";
        return null;
    }

    public static ItemInfo Parse(string text)
    {
        var item = new ItemInfo();
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToList();
        string kind = "Explicit", header = "";
        int? tier = null;
        bool pendingHeader = false;   // a {header} is waiting for its first stat line
        int continueIdx = -1;         // index of the header-tagged mod that further lines belong to
        bool inRequirements = false;
        var nameLines = new List<string>();
        bool pastHeader = false;

        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            if (line.StartsWith("Item Class:") || line.StartsWith("物品類別"))
            { item.ItemClass = line.Split(new[]{':','：'},2).Last().Trim(); continue; }
            if (line.StartsWith("Rarity:") || line.StartsWith("稀有度"))
            { item.Rarity = line.Split(new[]{':','：'},2).Last().Trim(); pastHeader = true; continue; }
            if (line.StartsWith("--------"))
            {
                if (nameLines.Count > 0 && item.Name.Length == 0) AssignName(item, nameLines);
                continueIdx = -1; inRequirements = false;
                continue;
            }
            if (line.StartsWith("Item Level:") || line.StartsWith("物品等級"))
            { if (int.TryParse(Regex.Match(line, @"\d+").Value, out int il)) item.ItemLevel = il; continue; }
            if (line is "Corrupted" or "已汙染" or "已污染") { item.Corrupted = true; continue; }
            if (line.StartsWith("{") && line.EndsWith("}"))
            {
                header = line.Trim('{', '}', ' ');
                kind = header.Contains("Implicit") || header.Contains("固有") ? "Implicit"
                     : header.Contains("Desecrated") || header.Contains("褻瀆") ? "Desecrated"
                     : header.Contains("Prefix") || header.Contains("前綴") ? "Prefix"
                     : header.Contains("Suffix") || header.Contains("後綴") ? "Suffix"
                     : header.Contains("Rune") || header.Contains("符文") ? "Rune"
                     : header.Contains("Enchant") || header.Contains("附魔") ? "Enchant"
                     : "Explicit";
                var m = TierRe.Match(header);
                tier = m.Success ? int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
                pendingHeader = true; continueIdx = -1;
                continue;
            }
            if (line.StartsWith("Requirements") || line.StartsWith("Requires") || line.StartsWith("需求"))
                inRequirements = true;
            if (inRequirements || IsRequirementLine(line)) CaptureRequirements(item, line);
            if (IsPropertyOrMeta(line)) continue;
            // Reminder text such as "(Fractured modifiers cannot be changed)" is not a modifier.
            if (line.StartsWith("(") && line.EndsWith(")")) continue;
            if (item.Name.Length == 0 && pastHeader && nameLines.Count < 2
                && !line.Contains(':') && !line.Contains('：') && item.Mods.Count == 0 && !pendingHeader)
            { nameLines.Add(line); continue; }
            if (!pendingHeader && continueIdx >= 0)
            {
                // Hybrid modifier: second stat line under the same {header} = same modifier.
                var prev = item.Mods[continueIdx];
                item.Mods[continueIdx] = prev with { Text = prev.Text + " / " + line };
                continue;
            }
            if (!pendingHeader && InlineKind(line) is { } ik) { kind = ik; }
            item.Mods.Add(new ModLine(kind, header, line, tier));
            continueIdx = pendingHeader ? item.Mods.Count - 1 : -1;
            pendingHeader = false;
            header = ""; tier = null; kind = "Explicit";
        }
        if (item.Name.Length == 0) AssignName(item, nameLines);
        return item;
    }

    private static bool IsRequirementLine(string line) =>
        line.StartsWith("Str:") || line.StartsWith("Dex:") || line.StartsWith("Int:")
        || line.StartsWith("Strength:") || line.StartsWith("Dexterity:") || line.StartsWith("Intelligence:")
        || line.StartsWith("力量:") || line.StartsWith("力量：") || line.StartsWith("敏捷:") || line.StartsWith("敏捷：")
        || line.StartsWith("智慧:") || line.StartsWith("智慧：");

    private static void CaptureRequirements(ItemInfo item, string line)
    {
        // EN: "Str: 67" / "67 Str" ; TC: "需求: 等級 54, 67 力量" / "力量: 67"
        // v1.13: only called for requirement lines, never for modifier lines.
        foreach (var (re, set) in new (string, Action<int>)[]
        {
            (@"(\d+)\s*(?:Str|Strength|力量)", v => item.ReqStr = v),
            (@"(?:Str|Strength|力量)[:：]\s*(\d+)", v => item.ReqStr = v),
            (@"(\d+)\s*(?:Dex|Dexterity|敏捷)", v => item.ReqDex = v),
            (@"(?:Dex|Dexterity|敏捷)[:：]\s*(\d+)", v => item.ReqDex = v),
            (@"(\d+)\s*(?:Int|Intelligence|智慧)", v => item.ReqInt = v),
            (@"(?:Int|Intelligence|智慧)[:：]\s*(\d+)", v => item.ReqInt = v),
        })
        {
            var m = Regex.Match(line, re);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int v)) set(v);
        }
    }

    private static void AssignName(ItemInfo item, List<string> nameLines)
    {
        if (nameLines.Count >= 2) { item.Name = nameLines[0]; item.Base = nameLines[1]; }
        else if (nameLines.Count == 1) { item.Name = nameLines[0]; item.Base = nameLines[0]; }
    }

    private static bool IsPropertyOrMeta(string line) =>
        line.StartsWith("Quality:") || line.StartsWith("品質")
        || line.StartsWith("Physical Damage:") || line.StartsWith("Elemental Damage:")
        || line.StartsWith("Chaos Damage:") || line.Contains("Critical") && line.Contains("Chance:")
        || line.StartsWith("Attacks per Second:") || line.StartsWith("Armour:")
        || line.StartsWith("Evasion Rating:") || line.StartsWith("Energy Shield:")
        || line.StartsWith("物理傷害:") || line.StartsWith("物理傷害：")
        || line.StartsWith("元素傷害:") || line.StartsWith("元素傷害：")
        || line.StartsWith("混沌傷害:") || line.StartsWith("混沌傷害：")
        || line.StartsWith("暴擊率:") || line.StartsWith("暴擊率：")
        || line.StartsWith("每秒攻擊次數:") || line.StartsWith("每秒攻擊次數：")
        || line.StartsWith("護甲值") || line.StartsWith("閃避值") || line.StartsWith("能量護盾")
        || line.StartsWith("格擋") || line.StartsWith("精神:") || line.StartsWith("精魂:") || line.StartsWith("精魂：")
        || line.StartsWith("Ward:") || line.StartsWith("Block chance:") || line.StartsWith("Spirit:")
        || line.StartsWith("Requires:") || line.StartsWith("Requirements:") || line.StartsWith("需求")
        || line.StartsWith("Level:") || line.StartsWith("等級:") || line.StartsWith("等級：")
        || line.StartsWith("Str:") || line.StartsWith("Dex:") || line.StartsWith("Int:")
        || line.StartsWith("Strength:") || line.StartsWith("Dexterity:") || line.StartsWith("Intelligence:")
        || line.StartsWith("力量:") || line.StartsWith("力量：")
        || line.StartsWith("敏捷:") || line.StartsWith("敏捷：")
        || line.StartsWith("智慧:") || line.StartsWith("智慧：")
        || line.StartsWith("Sockets:") || line.StartsWith("插槽")
        || line.StartsWith("Note:") || line.StartsWith("Mirrored") || line.StartsWith("Unidentified")
        || line.StartsWith("已鏡像") || line.StartsWith("未鑑定")
        || line.StartsWith("Waystone") || line.StartsWith("Map Level");
}

// ---------- Target mod catalog ----------
internal sealed record TargetMod(string Name, string Side, string[] Keywords, string TradeStatId, double DefaultProbPct, string Note);

internal static class Catalog
{
    // DefaultProbPct: rough editable estimate only, NOT verified weights. UI labels it as estimate.
    public static readonly TargetMod[] Targets =
    {
        new("最大生命 Maximum Life", "Prefix", new[]{"maximum Life","最大生命"}, "explicit.stat_3299347043", 8, "Essence of the Body 可保底（待核實等級）"),
        new("% 物理傷害 increased Physical Damage", "Prefix", new[]{"increased Physical Damage","物理傷害提高","增加物理傷害","%物理傷害","% 物理傷害","IPD"}, "", 6, "武器核心前綴"),
        new("Flat 物理傷害 Adds Physical Damage", "Prefix", new[]{"Physical Damage to Attacks","附加物理傷害","物理傷害至攻擊"}, "", 6, "武器核心前綴"),
        new("% 護甲 increased Armour", "Prefix", new[]{"increased Armour","護甲提高","% 護甲值"}, "", 8, ""),
        new("Flat 護甲/閃避/ES", "Prefix", new[]{"to Armour","to Evasion","to maximum Energy Shield"}, "", 8, ""),
        new("移動速度 Movement Speed", "Prefix", new[]{"Movement Speed","移動速度"}, "", 6, "鞋核心"),
        new("精魂／精神 Spirit", "Prefix", new[]{"to Spirit","精魂","精神"}, "", 6, "項鍊/胸甲"),
        new("火抗 Fire Resistance", "Suffix", new[]{"Fire Resistance","火焰抗性"}, "explicit.stat_3372524247", 8, ""),
        new("冰抗 Cold Resistance", "Suffix", new[]{"Cold Resistance","冰冷抗性"}, "explicit.stat_4220027924", 8, ""),
        new("電抗 Lightning Resistance", "Suffix", new[]{"Lightning Resistance","閃電抗性"}, "explicit.stat_1671376347", 8, ""),
        new("混沌抗 Chaos Resistance", "Suffix", new[]{"Chaos Resistance","混沌抗性"}, "", 4, "稀有後綴"),
        new("全元素抗 All Elemental Resistances", "Suffix", new[]{"all Elemental Resistances","所有元素抗性","全元素抗性"}, "", 3, "好貴，機率低"),
        new("攻擊速度 Attack Speed", "Suffix", new[]{"increased Attack Speed","攻擊速度"}, "explicit.stat_681332047", 6, ""),
        new("+近戰技能等級 Melee Skill Levels", "Suffix", new[]{"Level of all Melee Skills","近戰技能等級","近戰技能的等級"}, "explicit.stat_9187492", 4, "武器/項鍊/手套"),
        new("力量 Strength", "Suffix", new[]{"to Strength","力量"}, "", 8, ""),
        new("敏捷 Dexterity", "Suffix", new[]{"to Dexterity","敏捷"}, "", 8, ""),
        new("智慧 Intelligence", "Suffix", new[]{"to Intelligence","智慧"}, "", 8, ""),
        new("暴擊傷害 Critical Damage Bonus", "Suffix", new[]{"Critical Damage Bonus","暴擊傷害"}, "", 6, ""),
        new("生命偷取 Life Leech", "Suffix", new[]{"Leeched as Life","偷取生命","偷取"}, "", 5, ""),
    };

    /// <summary>v1.12 (F1): 只計明確詞綴（Prefix/Suffix/Explicit/Desecrated），排除底材自帶 Implicit、Rune、Enchant。</summary>
    public static bool ItemHas(ItemInfo item, TargetMod t) =>
        item.Mods.Any(m => m.Kind is "Prefix" or "Suffix" or "Explicit" or "Desecrated"
            && t.Keywords.Any(k => m.Text.Contains(k, StringComparison.OrdinalIgnoreCase)));

    /// <summary>v1.12 (F4): 已核實嘅官方 trade2 explicit stat ID（只收錄已核實條目，唔估／唔寫假 ID）。</summary>
    public static string TradeStatIdForFamily(string family, string displayText = "") => family switch
    {
        "IncreasedLife" => "explicit.stat_3299347043",
        "FireResistance" => "explicit.stat_3372524247",
        "ColdResistance" => "explicit.stat_4220027924",
        "LightningResistance" => "explicit.stat_1671376347",
        "IncreasedAttackSpeed" => "explicit.stat_681332047",
        // 項鍊 IncreaseSocketedGemLevel 有多種技能類型，只喺明確係近戰技能時先對應 Melee stat ID
        "IncreaseSocketedGemLevel" when displayText.Contains("Melee", StringComparison.OrdinalIgnoreCase)
            || displayText.Contains("近戰", StringComparison.Ordinal) => "explicit.stat_9187492",
        _ => "",
    };

    /// <summary>v1.12 (F4): 整理送去官方 trade2 嘅篩選條件，明列實際送出詞同漏篩詞。</summary>
    public static TradeFilterReport BuildTradeFilters(ItemInfo? item, IEnumerable<CraftTarget> selectedTargets)
    {
        var statIds = new List<string>();
        var included = new List<string>();
        var missing = new List<string>();
        void AddStat(string id, string label)
        {
            if (!statIds.Contains(id))
            {
                statIds.Add(id);
                included.Add(label);
            }
        }
        foreach (var t in selectedTargets)
        {
            string id = t.TradeStatId.Length > 0 ? t.TradeStatId : TradeStatIdForFamily(t.Family, t.Name);
            if (id.Length > 0) AddStat(id, t.Name);
            else if (!missing.Contains(t.Name)) missing.Add(t.Name);
        }
        if (item is not null)
            foreach (var t in Targets)
                if (t.TradeStatId.Length > 0 && ItemHas(item, t))
                    AddStat(t.TradeStatId, $"{t.Name}（已有）");
        return new TradeFilterReport(statIds, included, missing);
    }
}

internal sealed record TradeFilterReport(List<string> StatIds, List<string> IncludedNames, List<string> MissingNames)
{
    public bool HasMissing => MissingNames.Count > 0;
}

// ---------- Craft planner ----------
internal sealed class CraftState
{
    public string Rarity = "Rare"; // Normal / Magic / Rare
    public int OpenPrefix;
    public int OpenSuffix;
    public int TotalMods;
    public bool Corrupted;
    // v1.10 pool probability: item class key + ilvl + families already on the
    // item (excluded from the pool, denominator renormalised). Empty/ null =
    // no pool data, planner falls back to the user-editable estimate.
    public string ClassKey = "";
    public int? ItemLevel;
    public List<string> PresentFamilies = new();
    // v1.11 route planning state
    public int DesecratedCount;   // one desecrated mod per item
    public bool HasFractured;     // fractured item cannot be Forgemarked/fractured again
    public bool HasEssenceMod;    // one essence (crafted) mod per item
    public int PrefixMods, SuffixMods; // present counts per side (chaos/fracture odds)
}

internal sealed class CurrencyPrices // all in chaos equivalent, user-editable; 0 = unknown (未計, never substituted)
{
    public double Transmutation, Augmentation, Regal, Exalted, Chaos, Annulment, Divine;
    public double OmenSinistral, OmenDextral, OmenWhittling;
    // Essence: Greater Essence of the Body price as the labelled representative only;
    // other kinds/tiers differ and must be checked separately (v1.7 cost honesty).
    public double Essence;
    // Desecrated bones, Preserved tier (v1.12: added Preserved Cranium for jewels, Gnawed ilvl<=64 & Ancient per-slot).
    public double BoneRib, BoneJawbone, BoneCollarbone, BoneCranium;
    public double BoneGnawedRib, BoneGnawedJawbone, BoneGnawedCollarbone;
    public double BoneAncientRib, BoneAncientJawbone, BoneAncientCollarbone;
    // v1.11/v1.12 route materials (0 = unknown, cost shown 未計, never invented)
    public double GreaterExalted, PerfectExalted;
    public double OmenHomogenising, OmenNecromancy, OmenNecromancyDextral, OmenEchoes, OmenLight, OmenErasure, OmenErasureDextral;
    public double BoneAncient, PerfectEssence, Fracturing, ForgemarkGreater, ForgemarkPerfect;
    // v1.12 live-verified Forgemarks per slot (poe.ninja Forgemarks category):
    // ilvl<=64 cheap: Crimson Iron / Scarlet Hide / Vermilion Gold
    // Greater (35+): Sanguine Iron / Incurable Hide / Auric Gold
    // Perfect (50+): Sovereign Iron / Undying Hide / Eternal Gold
    public double ForgemarkCrimsonIron, ForgemarkScarletHide, ForgemarkVermilionGold;
    public double ForgemarkSanguineIron, ForgemarkIncurableHide, ForgemarkAuricGold;
    public double ForgemarkSovereignIron, ForgemarkUndyingHide, ForgemarkEternalGold;
    // v1.13.1 (0009 L11, Nene 覆核修正＋雙重核實): 稀有珠寶專用 Forgemark（無 ilvl 上限，無 Greater/Perfect 檔）
    public double ForgemarkRawBloodstone;
    public double BaseItem; // one extra same-base item for 3-to-1 reforging
    public double DivineInChaos, ExaltedInChaos; // for converting listing prices
}

internal sealed record CraftTarget(string Name, string Side, string TradeStatId, string Note,
    string Family = "", string[]? Keywords = null)
{
    public static CraftTarget From(TargetMod t) => new(t.Name, t.Side, t.TradeStatId, t.Note, "", t.Keywords);
}

// MaterialId: transmutation/augmentation/regal/exalted/chaos/annulment/divine/
// omen-sinistral/omen-dextral/omen-whittling/essence/desecrated/fracturing ("" = none)
internal sealed record PlanStep(string Title, string Detail, double? ProbPct, double ExpectedCostChaos, string FailBranch,
    string MaterialId = "", bool Optional = false, double ExpectedAttempts = 1)
{
    // v1.8: structured failure options so the flow diagram can draw each
    // failure branch as its own icon card (Lam: 失敗分支都要做埋圖顯示).
    public List<FailOption> FailOptions { get; init; } = new();
    /// <summary>Chance this step does NOT give the wanted result (null = not modelled).</summary>
    public double? FailProbPct { get; init; }
    /// <summary>v1.8: joint chance that every modelled target step up to and including
    /// this one hits on a single try each (product of step probabilities).
    /// Null for unmodelled base/optional steps.</summary>
    public double? CumulativeSuccessPct { get; init; }
    /// <summary>v1.10: how ProbPct was calculated (pool size, exclusions, formula).</summary>
    public string ProbDetail { get; init; } = "";
    /// <summary>v1.10: one-line pool formula for the flow card.</summary>
    public string ProbShort { get; init; } = "";
}

/// <summary>How a failure branch should be presented (colour + symbol + label, never colour alone).</summary>
internal enum FailKind
{
    Retry,    // 繼續試（仲有空位）
    Restart,  // 換底材重做
    Rescue,   // 救援（無效石指定邊等）
    Danger,   // 唔好做（紅色 ✗）
    StopLoss, // 止蝕賣走／買成品
    Accept,   // 接受結果停手
}

/// <param name="MaterialIds">Game-icon ids for the branch card; empty = glyph-only card.</param>
/// <param name="Glyph">Text symbol shown when there is no material icon (e.g. 賣／換）.</param>
/// <param name="CostChaos">Per-use cost in chaos equivalent; null = uncounted/unknown.</param>
internal sealed record FailOption(FailKind Kind, string Title, string Detail,
    string[] MaterialIds, string Glyph = "", double? CostChaos = null)
{
    public string Symbol => Kind switch
    {
        FailKind.Retry => "↻",
        FailKind.Restart => "⟲",
        FailKind.Rescue => "⚒",
        FailKind.Danger => "✗",
        FailKind.StopLoss => "■",
        FailKind.Accept => "✓",
        _ => "•",
    };
    public string KindLabel => Kind switch
    {
        FailKind.Retry => "繼續試",
        FailKind.Restart => "換底材重做",
        FailKind.Rescue => "救援",
        FailKind.Danger => "唔好做",
        FailKind.StopLoss => "止蝕",
        FailKind.Accept => "接受停手",
        _ => "",
    };
}

internal sealed class PlanResult
{
    public List<PlanStep> Steps = new();
    public double TotalExpectedChaos;
    public List<string> Warnings = new();
    /// <summary>v1.8: whole-plan one-pass success chance % = product of every
    /// modelled target step probability (each tried once). Null if none modelled.
    /// NOT the chance after repeated attempts — expected attempts/cost cover that.</summary>
    public double? OverallSuccessPct { get; set; }
    public string OverallSuccessNote =
        "整體成功率 = 每個目標步試一次全部中嘅聯合機率（各步按當時詞綴池計嘅機率相乘；" +
        "每中一條，嗰個 family 就退出個池，下一步分母跟住縮）；" +
        "唔係重試到中嘅機率——重試睇平均次數同預期成本。" +
        "機率由該裝備類型前綴/後綴池計：poe2db 有權重用權重，冇權重（雙手劍／珠寶）假設每個 family 等機率，係估計值，唔係官方權重。";
}

internal static class Planner
{
    // v1.7: every expected-cost / percentile figure is a lower bound. The model
    // retries each target in-place, so full-slot rescue (annul/chaos/restart),
    // Currency Exchange Gold fees, optional steps and buy/sell spread are NOT in.
    public const string CostDisclaimer =
        "下限估計：未計滿位救援（無效石 Annulment／混沌石 Chaos／重做底材）、" +
        "Currency Exchange 嘅 Gold fee、可選步驟（褻瀆 Bone／神聖石 Divine）同材料買賣差價（spread）；實際通常更高。";

    /// <summary>Percent with enough decimals for tiny joint probabilities (0.0144%).</summary>
    public static string FormatPct(double pct) => pct switch
    {
        >= 10 => $"{pct:0.#}%",
        >= 1 => $"{pct:0.##}%",
        >= 0.01 => $"{pct:0.####}%",
        _ => $"{pct:0.######}%",
    };

    private static string PriceOrUncounted(double chaos, string label) =>
        chaos > 0 ? $"{label}約 {chaos:0.###} chaos" : $"{label}未計（查唔到價／未填）";

    public static PlanResult Build(CraftState s, List<(CraftTarget mod, double probPct)> targets, CurrencyPrices p)
    {
        var r = new PlanResult();
        if (s.Corrupted)
        {
            r.Warnings.Add("件裝已汙染（Corrupted）：一般貨幣唔可以再改詞綴，唔好再投資，直接買成品或換底材。");
            return r;
        }
        string rarity = ItemParser.NormalizeRarity(s.Rarity);
        if (rarity == "Unique")
        {
            r.Warnings.Add("件裝係 Unique（傳奇）：大部分做裝貨幣唔可以改佢嘅詞綴，唔好跟呢個計劃落貨幣。想改數值先查該 Unique 容許邊啲貨幣。");
            return r;
        }
        var missing = targets.ToList();
        // v1.10: families on the item (plus each target as the plan assumes it
        // hits) are excluded from later pools — mods never repeat.
        var presentFamilies = s.PresentFamilies.ToList();
        int rareCap = s.ClassKey.StartsWith("jewel") ? 2 : 3;
        int openP = s.OpenPrefix, openS = s.OpenSuffix;

        if (rarity == "Normal")
        {
            r.Steps.Add(new("第 1 步：蛻變石 Transmutation Orb",
                "白色底材 → 魔法裝，隨機加 1 條詞綴（前綴或後綴）。Greater/Perfect 蛻變石最低詞綴等級 44/70，件裝 ilvl 要夠先用得。注意 PoE2 冇改造石/重鑄石，魔法裝唔可以重洗：出唔到目標詞就換新底材，唔好心軟。另一條路係點金石 Alchemy：白/魔法→稀有 4 詞（2 前 2 後，原有詞唔保留），快但唔受控，做目標詞唔建議。",
                null, p.Transmutation,
                "出唔到目標：換新底材重新蛻變（蛻變石只可以用喺白裝，唔可以重洗魔法裝），呢個階段成本最低，唔好用貴貨幣救。", "transmutation")
            {
                FailOptions =
                {
                    new(FailKind.Restart, "換新底材重新蛻變", "蛻變石只可以用喺白裝，魔法裝冇得重洗；呢個階段成本最低，換底材最抵。",
                        new[] { "transmutation" }, CostChaos: p.Transmutation > 0 ? p.Transmutation : null),
                    new(FailKind.Danger, "唔好用貴貨幣救魔法裝", "無效石／混沌石救一件魔法裝，成本貴過換底材好多倍。",
                        new[] { "annulment", "chaos" }),
                },
            });
            r.TotalExpectedChaos += p.Transmutation;
            rarity = "Magic"; openP = Math.Max(0, openP); openS = Math.Max(0, openS);
        }
        if (rarity == "Magic")
        {
            if (s.TotalMods < 2)
            {
                r.Steps.Add(new("下一步：增幅石 Augmentation Orb",
                    "魔法裝未滿 2 詞，加多 1 條詞綴（邊邊有空位出邊邊，唔使 Omen）。Greater/Perfect 增幅石最低詞綴等級 44/70，ilvl 要夠先用得。",
                    null, p.Augmentation,
                    "出錯詞：PoE2 冇得重洗魔法裝，換底材重做，唔好用無效石救魔法裝（無效石貴過底材）。", "augmentation")
                {
                    FailOptions =
                    {
                        new(FailKind.Restart, "換底材重做", "PoE2 冇改造石／重鑄石，魔法裝出錯詞冇得重洗，換底材由蛻變重新嚟過。",
                            new[] { "transmutation", "augmentation" },
                            CostChaos: p.Transmutation + p.Augmentation > 0 ? p.Transmutation + p.Augmentation : null),
                        new(FailKind.Danger, "唔好用無效石救", "無效石貴過底材，用嚟救魔法裝唔化算。",
                            new[] { "annulment" }, CostChaos: p.Annulment > 0 ? p.Annulment : null),
                    },
                });
                r.TotalExpectedChaos += p.Augmentation;
            }
            // v1.7: total counts the Regal path only. The Essence alternative is
            // priced from the Essence price itself, never dressed up as Regal.
            string essenceCost = p.Essence > 0
                ? $"成本分開計：總預期成本計嘅係 Regal 路（{PriceOrUncounted(p.Regal, "富豪石")}）；改用 Essence 保底，呢步成本係 Essence 價約 {p.Essence:0.###} chaos（以 Greater Essence of the Body 價代表，唔同種類／階級價唔同，用之前查返對應嗰種），同 Regal 嘅差額要自己喺總數加減。"
                : $"成本分開計：總預期成本計嘅係 Regal 路（{PriceOrUncounted(p.Regal, "富豪石")}）；Essence 價未計（查唔到／未填），改用 Essence 保底要另加對應 Essence 嘅價，唔好當 Regal 價。";
            r.Steps.Add(new("下一步：富豪石 Regal Orb（或 Essence 保底）",
                "魔法 → 稀有，隨機加 1 條詞綴（Greater/Perfect 富豪石最低詞綴等級 35/50）。Lesser/普通/Greater Essence 同樣係魔法→稀有但保證出指定詞綴（視乎種類/部位），想要嘅詞有對應 Essence 就優先考慮；Perfect/Corrupted Essence 係對稀有裝隨機移除一條再加特殊保證詞，配 Omen of Sinistral/Dextral Crystallisation 可指定只移除前綴/後綴。注意一件裝同時只可以有一條 Essence 詞。" + essenceCost,
                null, p.Regal,
                "Regal 出垃圾詞：仲有空位就繼續 Exalt 補；冇空位就考慮無效石/混沌石，或者賣走止蝕重做。", "regal")
            {
                FailOptions =
                {
                    new(FailKind.Retry, "仲有空位：繼續 Exalt 補", "垃圾詞唔阻礙目標就照跟計劃落崇高石，唔使即刻救。",
                        new[] { "exalted" }, CostChaos: p.Exalted > 0 ? p.Exalted : null),
                    new(FailKind.Rescue, "冇空位：無效石騰位", "隨機移除一條，可能移除錯；配左旋／右旋廢止之兆指定移除邊邊。",
                        new[] { "annulment", "omen-sinistral-annulment", "omen-dextral-annulment" },
                        CostChaos: p.Annulment > 0 ? p.Annulment : null),
                    new(FailKind.StopLoss, "賣走止蝕重做", "救嘅成本接近重做就賣走換底材，唔好沉成本。",
                        Array.Empty<string>(), Glyph: "賣"),
                },
            });
            r.TotalExpectedChaos += p.Regal;
            rarity = "Rare";
            // v1.13 (0009 L1): Magic (1P/1S) 升 Rare 後上限變 3P/3S（珠寶 2P/2S），
            // 唔再保留 Magic 嘅 0 空位而誤出無效石騰位步。
            openP = Math.Max(openP, rareCap - 1);
            openS = Math.Max(openS, rareCap - 1);
        }

        double cumulative = 1.0; bool anyModelled = false;
        foreach (var (mod, fallbackProb) in missing)
        {
            bool isPrefix = mod.Side == "Prefix";
            int open = isPrefix ? openP : openS;
            string omenName = isPrefix ? "Omen of Sinistral Exaltation（只出前綴）" : "Omen of Dextral Exaltation（只出後綴）";
            double omenCost = isPrefix ? p.OmenSinistral : p.OmenDextral;
            if (open <= 0)
            {
                int inferredMods = Math.Max(0, rareCap - openP) + Math.Max(0, rareCap - openS);
                int effectiveMods = Math.Max(s.TotalMods, Math.Max(1, inferredMods));
                double annulProb = 100.0 / effectiveMods;
                r.Steps.Add(new($"目標「{mod.Name}」：{(isPrefix ? "前綴" : "後綴")}已滿，要先騰位",
                    $"用無效石 Annulment Orb 隨機移除 1 條詞綴，移除到唔想要嗰條嘅機率約 {annulProb:0.#}%（{effectiveMods} 條入面中 1 條）。想指定移除邊邊：配 Omen of Sinistral/Dextral Annulment 只移除前綴/後綴。破裂（Fractured）詞唔會被移除；褻瀆詞要用 Omen of Light 先指定到。另一招係混沌石 + Omen of Whittling：移除最低詞綴等級嗰條再加新詞。",
                    annulProb, p.Annulment,
                    "Annul 移除錯目標詞：件裝價值大跌，停手評估——賣走止蝕通常好過再 Annul 賭。或者混沌石隨機移除一條再加一條新詞（唔係全洗）。", "annulment")
                {
                    FailProbPct = 100 - annulProb,
                    CumulativeSuccessPct = (cumulative *= Math.Clamp(annulProb, 0.1, 100) / 100.0) * 100,
                    FailOptions =
                    {
                        new(FailKind.StopLoss, "移除錯目標詞：停手止蝕", "件裝價值大跌，賣走通常好過再賭；先對比成品價再決定。",
                            Array.Empty<string>(), Glyph: "賣"),
                        new(FailKind.Danger, "唔好再 Annul 賭", "再移除一次又係隨機，好大機會再傷核心詞，成本疊加。",
                            new[] { "annulment" }, CostChaos: p.Annulment > 0 ? p.Annulment : null),
                        new(FailKind.Rescue, "混沌石隨機換一條", "隨機移除一條再加新詞（唔係全洗）；配削切之兆移除最低等級詞。",
                            new[] { "chaos", "omen-whittling" }, CostChaos: p.Chaos > 0 ? p.Chaos : null),
                    },
                });
                r.TotalExpectedChaos += p.Annulment;
                if (isPrefix) openP++; else openS++;
            }
            // Omen 只喺兩邊都有空位先需要：另一邊已滿時，崇高石只能加呢邊，
            // 食 Omen 指定邊係完全浪費（v1.5 修，Lam 捉到嘅 bug）。
            int otherOpen = isPrefix ? openS : openP;
            bool needOmen = otherOpen > 0;
            // v1.10: pool-calculated probability replaces the fixed estimate
            // whenever class/ilvl/family data allows; each assumed hit then
            // leaves the pool for the next target.
            var (prob, probDetail, probShort, targetFamily) = EffectiveProb(
                s, mod, fallbackProb, presentFamilies, openP, openS, needOmen);
            if (targetFamily is not null && !presentFamilies.Contains(targetFamily))
                presentFamilies.Add(targetFamily);
            double pHit = Math.Clamp(prob, 0.1, 100) / 100.0;
            double expectedAttempts = 1.0 / pHit;
            double perAttempt = p.Exalted + (needOmen ? omenCost : 0);
            double expected = expectedAttempts * perAttempt;
            string sideTw = isPrefix ? "前綴" : "後綴";
            string otherTw = isPrefix ? "後綴" : "前綴";
            r.Steps.Add(new(
                needOmen
                    ? $"目標「{mod.Name}」：崇高石 Exalted Orb + {omenName}"
                    : $"目標「{mod.Name}」：崇高石 Exalted Orb（唔使 Omen）",
                (needOmen
                    ? $"兩邊都有空位，先食 Omen 鎖定只出{sideTw}，再用崇高石加詞。"
                    : $"{otherTw}已滿，崇高石只能加{sideTw}，唔使食 Omen，買咗係浪費。") +
                $"Greater/Perfect 崇高石最低詞綴等級 35/50（件裝 ilvl 低過門檻用唔到），想避低階垃圾詞可考慮，貴啲；普通崇高石可以出任何 ilvl 容許嘅低階詞。單次成功率 {FormatPct(prob)}，平均要試 {expectedAttempts:0.#} 次，每次成本約 {perAttempt:0.#} chaos 等值，預期成本約 {expected:0.#} chaos。{probDetail}" +
                (mod.Note.Length > 0 ? $" 備註：{mod.Note}。" : "") + " 累計到呢步（每個目標步試一次全部中）聯合機率見流程卡。 注意：崇高石失敗嗰次都會填滿一個空位，唔可以無限原地重試；預期成本係下限，未計滿位後無效/混沌救援成本，實際通常更高。",
                prob, expected,
                "出唔到想要：(1) 仲有空位→繼續 Exalt；(2) 滿位出垃圾→無效石移除（隨機，可能移除錯；配 Sinistral/Dextral Annulment 指定邊邊）；(3) 混沌石隨機移除一條再加新詞（配 Whittling 移除最低等級詞、配 Sinistral/Dextral Erasure 指定移除邊邊）；(4) 賣走止蝕買成品。每救一次成本都加，救之前對比成品價。",
                needOmen ? (isPrefix ? "omen-sinistral" : "omen-dextral") : "exalted", false, expectedAttempts)
            {
                FailProbPct = 100 - prob,
                ProbDetail = probDetail,
                ProbShort = probShort,
                CumulativeSuccessPct = (cumulative *= Math.Clamp(prob, 0.1, 100) / 100.0) * 100,
                FailOptions =
                {
                    new(FailKind.Retry, "仲有空位：繼續 Exalt", $"每次成功率 {FormatPct(prob)}（出垃圾詞嗰次，嗰個 family 會退出個池，下一次成功率會升少少；但空位同時少一個），空位用晒就要救援或止蝕。",
                        needOmen ? new[] { "exalted", isPrefix ? "omen-sinistral" : "omen-dextral" } : new[] { "exalted" },
                        CostChaos: perAttempt > 0 ? perAttempt : null),
                    new(FailKind.Rescue, "滿位出垃圾：無效石指定邊救援",
                        $"配{(isPrefix ? "左旋" : "右旋")}廢止之兆只移除{sideTw}，但移除邊條仍然隨機，可能移除錯好詞。",
                        new[] { "annulment", isPrefix ? "omen-sinistral-annulment" : "omen-dextral-annulment" },
                        CostChaos: p.Annulment > 0 ? p.Annulment : null),
                    new(FailKind.Danger, "唔好亂用混沌石＋削切之兆",
                        "削切移除最低詞綴等級嗰條，好多核心詞（例如 +近戰技能）等級唔高，好易中招令件裝價值大跌。",
                        new[] { "chaos", "omen-whittling" },
                        CostChaos: p.Chaos + p.OmenWhittling > 0 ? p.Chaos + p.OmenWhittling : null),
                    new(FailKind.StopLoss, "賣走止蝕買成品", "救援成本加埋貴過成品就停，賣走止蝕直接買。",
                        Array.Empty<string>(), Glyph: "賣"),
                },
            });
            r.TotalExpectedChaos += expected;
            if (isPrefix) openP--; else openS--;
        }

        // v1.13 (0009 L3): step cost uses slot-specific BonePrice when ClassKey is known (falls back to BoneRib).
        double stepBoneCost = s.ClassKey.Length > 0 ? RoutePlanner.BonePrice(s.ClassKey, p) : p.BoneRib;
        string boneCost = (p.BoneRib > 0 || p.BoneJawbone > 0 || p.BoneCollarbone > 0 || p.BoneCranium > 0)
            ? $"Bone 成本（Preserved 階，Ancient/Altered 階貴好多未計）：{PriceOrUncounted(p.BoneRib, "肋骨 Rib（防具）")}、{PriceOrUncounted(p.BoneJawbone, "顎骨 Jawbone（武器）")}、{PriceOrUncounted(p.BoneCollarbone, "鎖骨 Collarbone（飾物）")}（腰帶同用鎖骨）、{PriceOrUncounted(p.BoneCranium, "頭骨 Cranium（珠寶）")}。可選步驟，未計入總預期成本，揀啱類型嗰種再自己加。"
            : "Bone 成本未計（查唔到 Bone 價／未填）：做褻瀆要另加對應 Bone（武器 Jawbone、防具 Rib、飾物/腰帶 Collarbone、珠寶 Cranium）嘅價，唔係免費。可選步驟，未計入總預期成本。";
        r.Steps.Add(new("進階選項：褻瀆 Desecrated / 破裂 Fracturing（可選）",
            "Bone（武器 Jawbone、防具 Rib、飾物/腰帶 Collarbone、珠寶 Cranium）可加一條褻瀆詞，喺 Well of Souls 三揀一 reveal；一件裝只可有一條褻瀆詞，滿詞時會先隨機移除一條。Fracturing Orb 可鎖定一條詞（1.0 規則：稀有裝至少 4 條可破裂詞，褻瀆詞唔計），鎖啱核心詞之後再洗其他詞就安全好多，但鎖錯就冇得救，貴嘢先考慮。" + boneCost,
            null, stepBoneCost,
            "褻瀆 reveal 三個都唔啱：揀最唔差嗰個，或者 Omen of Light + 無效石只移除褻瀆詞再試。", "desecrated", true)
        {
            FailOptions =
            {
                new(FailKind.Accept, "三個都唔啱：揀最唔差嗰個", "唔想再投資就接受，褻瀆詞一件只可一條。",
                    new[] { "desecrated" }),
                new(FailKind.Rescue, "光明之兆＋無效石重試", "只移除褻瀆詞再入 Well of Souls 三揀一，成本再加一粒 Bone。",
                    new[] { "omen-light", "annulment" }, CostChaos: p.Annulment > 0 ? p.Annulment : null),
                new(FailKind.Danger, "唔好亂破裂鎖錯詞", "Fracturing 鎖錯就冇得救，貴嘢先考慮，鎖之前確認核心詞。",
                    new[] { "fracturing" }),
            },
        });
        r.Steps.Add(new("收尾：神聖石 Divine Orb（可選）",
            "只重 roll 現有詞綴數值，唔加唔減詞，亦唔會升 Tier——數值上限就係嗰條詞 Tier 嘅範圍，低 Tier 詞 Divine 幾多次都變唔到高 Tier。詞啱 Tier 啱、只係數值差先用。",
            null, p.Divine,
            "Roll 到更差：可以再 Divine，但每次都係錢；唔好無限追完美 roll。", "divine", true)
        {
            FailOptions =
            {
                new(FailKind.Retry, "Roll 差咗：再 Divine", "只重 roll 數值，唔升 Tier；每次都係錢，定個上限先好追。",
                    new[] { "divine" }, CostChaos: p.Divine > 0 ? p.Divine : null),
                new(FailKind.Accept, "接受停手", "數值夠用就停，唔好無限追完美 roll。",
                    Array.Empty<string>(), Glyph: "停"),
            },
        });
        if (missing.Count == 0)
            r.Warnings.Add("冇揀目標詞綴，或者件裝已經有齊目標詞——唔使再做裝，考慮 Divine 執數值或直接用。");
        anyModelled = r.Steps.Any(st => st.CumulativeSuccessPct is not null);
        if (anyModelled) r.OverallSuccessPct = cumulative * 100;
        return r;
    }

    /// <summary>
    /// v1.10: probability for one target step. With class + ilvl + resolvable
    /// family, compute from the real pool (present families excluded, Omen
    /// locks the side; no Omen + both sides open = combined pool). Otherwise
    /// fall back to the editable estimate and say so.
    /// </summary>
    internal static (double ProbPct, string Detail, string Short, string? Family) EffectiveProb(
        CraftState s, CraftTarget mod, double fallbackProbPct,
        IReadOnlyCollection<string> presentFamilies, int openP, int openS, bool lockSide)
    {
        if (s.ClassKey.Length > 0 && s.ItemLevel is { } ilvl)
        {
            string? family = AffixDb.ResolveTargetFamily(s.ClassKey, mod);
            if (family is not null)
            {
                var calc = AffixDb.PoolProbability(s.ClassKey, ilvl, family,
                    presentFamilies, openP, openS, lockSide);
                if (calc is not null)
                {
                    string extra = "";
                    // Greater/Perfect floors change the pool; show their rates too.
                    foreach (var (label, floor) in new[] { ("Greater 崇高石（最低詞綴等級 35）", 35), ("Perfect 崇高石（最低詞綴等級 50）", 50) })
                    {
                        if (ilvl < floor) continue;
                        var alt = AffixDb.PoolProbability(s.ClassKey, ilvl, family,
                            presentFamilies, openP, openS, lockSide, floor);
                        if (alt is not null)
                            extra += $"改用{label}：{FormatPct(alt.ProbPct)}（池 {alt.PoolFamilies} 個 family）。";
                    }
                    string shortLine = calc.WeightsAvailable
                        ? $"池：{calc.Numerator:0.#}÷{calc.Denominator:0.#} 權重（{calc.PoolFamilies} family，排除 {calc.ExcludedFamilies.Count}）"
                        : $"池：{calc.Numerator:0.#}÷{calc.Denominator:0.#} family 等機率估計（排除 {calc.ExcludedFamilies.Count}）";
                    return (calc.ProbPct, calc.Detail + extra, shortLine, family);
                }
            }
        }
        return (fallbackProbPct,
            "（冇呢件裝嘅詞綴池數據／認唔到目標 family，用左邊手填估計機率，唔係池計算。）",
            "手填估計（冇池數據）", null);
    }

    // Monte Carlo: attempts to hit all targets sequentially, cost percentiles.
    // 空位逐步模擬：每完成一個目標填一格；Omen 只喺當時另一邊仲有空位先計成本。
    // v1.7 honesty: retries are modelled in-place with no full-slot rescue branch
    // (annul/chaos/restart) and no Gold fee, so median/mean/p90 are LOWER BOUNDS;
    // UI must label them with CostDisclaimer. A rescue branch needs annul-removal
    // assumptions we cannot verify, so we label instead of inventing parameters.
    public static (double median, double p90, double mean) SimulateCost(
        CraftState s, List<(CraftTarget mod, double probPct)> targets, CurrencyPrices p, int trials = 20000, int seed = 42)
    {
        var rng = new Random(seed);
        var costs = new double[trials];
        string rarity = ItemParser.NormalizeRarity(s.Rarity);
        double baseCost = rarity switch
        {
            "Normal" => p.Transmutation + p.Augmentation + p.Regal,
            "Magic" => (s.TotalMods < 2 ? p.Augmentation : 0) + p.Regal,
            _ => 0,
        };
        // v1.13 (0009 L1): keep SimulateCost slot expansion identical to Build().
        int rareCap = s.ClassKey.StartsWith("jewel") ? 2 : 3;
        int startOpenP = rarity is "Normal" or "Magic" ? Math.Max(s.OpenPrefix, rareCap - 1) : s.OpenPrefix;
        int startOpenS = rarity is "Normal" or "Magic" ? Math.Max(s.OpenSuffix, rareCap - 1) : s.OpenSuffix;
        // v1.10: per-target probabilities follow the shrinking pool (each hit
        // family leaves), same sequence the plan uses.
        var seqProbs = new List<double>();
        {
            var present = s.PresentFamilies.ToList();
            int oP = startOpenP, oS = startOpenS;
            foreach (var (mod, prob) in targets)
            {
                bool isP = mod.Side == "Prefix";
                if ((isP ? oP : oS) <= 0) { if (isP) oP++; else oS++; }
                bool omen = (isP ? oS : oP) > 0;
                var (eff, _, _, fam) = EffectiveProb(s, mod, prob, present, oP, oS, omen);
                seqProbs.Add(eff);
                if (fam is not null && !present.Contains(fam)) present.Add(fam);
                if (isP) oP--; else oS--;
            }
        }
        for (int t = 0; t < trials; t++)
        {
            double cost = baseCost;
            int openP = startOpenP, openS = startOpenS;
            int ti = 0;
            foreach (var (mod, _) in targets)
            {
                double prob = seqProbs[ti++];
                bool isPrefix = mod.Side == "Prefix";
                if ((isPrefix ? openP : openS) <= 0)
                {
                    cost += p.Annulment; // 騰位
                    if (isPrefix) openP++; else openS++;
                }
                bool needOmen = (isPrefix ? openS : openP) > 0;
                double per = p.Exalted + (needOmen ? (isPrefix ? p.OmenSinistral : p.OmenDextral) : 0);
                double ph = Math.Clamp(prob, 0.1, 100) / 100.0;
                int attempts = 1;
                while (rng.NextDouble() > ph && attempts < 10000) attempts++;
                cost += attempts * per;
                if (isPrefix) openP--; else openS--;
            }
            costs[t] = cost;
        }
        Array.Sort(costs);
        return (costs[trials / 2], costs[(int)(trials * 0.9)], costs.Average());
    }

    public static string CompareVerdict(double expectedChaos, double? cheapestFinishedChaos)
    {
        if (cheapestFinishedChaos is null) return "未查到成品價，暫時冇得對比。";
        if (expectedChaos <= 0) return "貨幣價格未填，填咗先計到預期成本。";
        return expectedChaos > cheapestFinishedChaos.Value
            ? $"⚠ 唔好做，直接買！預期做裝成本約 {expectedChaos:0.#} chaos（下限估計，未計滿位救援同 Gold fee，實際通常更高），貴過市場成品最低 {cheapestFinishedChaos.Value:0.#} chaos。"
            : $"可以做：預期成本約 {expectedChaos:0.#} chaos（下限估計，未計滿位救援同 Gold fee，實際通常更高），平過成品最低 {cheapestFinishedChaos.Value:0.#} chaos（但記住係期望值，運氣差可以貴好多）。";
    }

    /// <summary>
    /// v1.12 (P1-E): 用快取成品價做每步停手檢查（唔每步打官方 API 避 429）。
    /// 比較下一步預期成本＋由呢步起剩餘累計預期成本 vs 成品最平價，超價標 ■停手。
    /// </summary>
    public static StepCheckpoint EvaluateStepCheckpoint(
        double stepExpectedChaos, double remainingCumulativeChaos,
        double? cheapestFinishedChaos, DateTimeOffset? checkedAt)
    {
        if (cheapestFinishedChaos is not { } fin || fin <= 0)
            return new StepCheckpoint(false, false, "未查成品價（先撳「查成品價並對比」啟用每步停手檢查）");
        string ts = checkedAt is { } t ? $"{t:HH:mm} 查價" : "快取價";
        if (stepExpectedChaos <= 0 && remainingCumulativeChaos <= 0)
            return new StepCheckpoint(false, true, $"✓ 成品最平約 {fin:0.#} chaos（{ts}；材料價未填）");
        bool stop = stepExpectedChaos > fin || remainingCumulativeChaos > fin;
        if (stop)
        {
            string reason = stepExpectedChaos > fin
                ? $"呢步約 {stepExpectedChaos:0.#}c 已貴過成品 {fin:0.#}c"
                : $"剩餘累計約 {remainingCumulativeChaos:0.#}c 貴過成品 {fin:0.#}c";
            return new StepCheckpoint(true, true, $"■ 停手：{reason}（{ts}，直接買成品更抵）");
        }
        return new StepCheckpoint(false, true,
            $"✓ 可繼續：呢步約 {stepExpectedChaos:0.#}c｜剩餘約 {remainingCumulativeChaos:0.#}c ≤ 成品 {fin:0.#}c（{ts}）");
    }
}

internal sealed record StepCheckpoint(bool ShouldStop, bool HasFinishedPrice, string Summary);
