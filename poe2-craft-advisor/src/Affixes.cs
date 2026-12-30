using System.Reflection;
using System.Text.Json;

namespace PoE2CraftAdvisor;

// ---------- Affix database (poe2db.tw, CC BY-NC-SA 3.0, retrieved 2026-12-29) ----------
// Embedded affixes.json: normal explicit prefix/suffix pools per item class,
// families with tiers (tier, ilvl gate, weight, EN/TC text, value ranges).
// weight == 1 means poe2db has NO weight data for that tier (unknown, not real).
internal sealed record AffixTier(int Tier, int Ilvl, double Weight, string NameEn, string NameTw, string TextEn, string TextTw);
internal sealed record AffixFamily(string Gen, string Family, List<AffixTier> Tiers, List<string>? Groups = null, List<string>? TagList = null)
{
    public string Side => Gen == "prefix" ? "Prefix" : "Suffix";
    /// <summary>Mod groups (affixes.json "families" array): an item cannot roll
    /// two mods sharing a group, so present groups are removed from the pool.
    /// In the current data every entry is a single group equal to Family.</summary>
    public List<string> ModGroups => Groups is { Count: > 0 } ? Groups : new() { Family };
    /// <summary>Modifier tags (poe2db): Omen of Homogenising only adds mods
    /// sharing a tag with an existing mod.</summary>
    public List<string> Tags => TagList ?? new();
}
internal sealed record AffixClass(string Key, string NameEn, string NameTw, bool WeightsAvailable, List<AffixFamily> Families);

internal sealed record AffixOption(
    AffixFamily Family, AffixTier BestTier, int ReachableTiers, double? ProbPct, bool AlreadyOnItem)
{
    public string DisplayText => BestTier.TextTw.Length > 0 ? BestTier.TextTw : BestTier.TextEn;
    public string TierLabel => $"T{BestTier.Tier}（ilvl {BestTier.Ilvl}+）";
}

internal static class AffixDb
{
    private static Dictionary<string, AffixClass>? _classes;
    public static IReadOnlyDictionary<string, AffixClass> Classes => _classes ??= Load();

    private static Dictionary<string, AffixClass> Load()
    {
        var result = new Dictionary<string, AffixClass>();
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("affixes.json", StringComparison.OrdinalIgnoreCase));
            if (resName is null) return result;
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is null) return result;
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("classes", out var classes)) return result;
            foreach (var cls in classes.EnumerateObject())
            {
                var v = cls.Value;
                string S(string k) => v.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                bool weights = v.TryGetProperty("weights_available", out var w) && w.ValueKind == JsonValueKind.True;
                var families = new List<AffixFamily>();
                if (v.TryGetProperty("families", out var fams))
                    foreach (var f in fams.EnumerateArray())
                    {
                        string FS(string k) => f.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                        var tiers = new List<AffixTier>();
                        if (f.TryGetProperty("tiers", out var ts))
                            foreach (var t in ts.EnumerateArray())
                            {
                                string TS(string k) => t.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                                int TI(string k) => t.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
                                double TW() => t.TryGetProperty("weight", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 1;
                                tiers.Add(new AffixTier(TI("tier"), TI("ilvl"), TW(), TS("name_en"), TS("name_tw"), TS("text_en"), TS("text_tw")));
                            }
                        var groups = new List<string>();
                        if (f.TryGetProperty("families", out var gs))
                            foreach (var g in gs.EnumerateArray())
                                if (g.ValueKind == JsonValueKind.String && g.GetString() is { Length: > 0 } gv)
                                    groups.Add(gv);
                        var tags = new List<string>();
                        if (f.TryGetProperty("tags", out var tg))
                            foreach (var g in tg.EnumerateArray())
                                if (g.ValueKind == JsonValueKind.String && g.GetString() is { Length: > 0 } tv)
                                    tags.Add(tv);
                        if (tiers.Count > 0)
                            families.Add(new AffixFamily(FS("gen"), FS("family"), tiers, groups, tags));
                    }
                result[cls.Name] = new AffixClass(cls.Name, S("name_en"), S("name_tw"), weights, families);
            }
        }
        catch { /* data file missing/corrupt: caller falls back to legacy catalog */ }
        return result;
    }

    /// <summary>Map parsed item (class EN/TC + attribute requirements + base) to a data class key.</summary>
    public static string? ClassKeyFor(ItemInfo item)
    {
        string c = item.ItemClass.Trim();
        string attr = AttrSuffix(item);
        string? slot = c switch
        {
            "Gloves" or "手套" => "gloves",
            "Helmets" or "頭部" or "頭盔" => "helmets",
            "Boots" or "鞋子" or "靴子" => "boots",
            "Body Armours" or "胸甲" or "身體護甲" => "body_armours",
            "Belts" or "腰帶" => "belts",
            "Rings" or "戒指" => "rings",
            "Amulets" or "項鍊" or "項鏈" => "amulets",
            "Two Hand Swords" or "雙手劍" => "two_hand_swords",
            _ => null,
        };
        if (slot is null)
        {
            // Jewels: base name decides colour
            string b = item.Base + item.Name;
            if (b.Contains("Ruby") || b.Contains("紅寶石")) return "jewel_ruby";
            if (b.Contains("Sapphire") || b.Contains("藍寶石")) return "jewel_sapphire";
            if (b.Contains("Emerald") || b.Contains("翡翠") || b.Contains("綠寶石")) return "jewel_emerald";
            if (c.Contains("Jewel") || c.Contains("珠寶")) return null;
            return null;
        }
        if (slot is "belts" or "rings" or "amulets" or "two_hand_swords") return slot;
        // Armour slots split by attribute variant; unknown attributes -> str variant is
        // wrong to assume, so return null and let UI say variant unknown.
        if (attr.Length == 0) return null;
        string key = $"{slot}_{attr}";
        return Classes.ContainsKey(key) ? key : null;
    }

    private static string AttrSuffix(ItemInfo item)
    {
        bool s = item.ReqStr > 0, d = item.ReqDex > 0, i = item.ReqInt > 0;
        return (s, d, i) switch
        {
            (true, false, false) => "str",
            (false, true, false) => "dex",
            (false, false, true) => "int",
            (true, true, false) => "str_dex",
            (true, false, true) => "str_int",
            (false, true, true) => "dex_int",
            (true, true, true) => "str_dex_int",
            _ => "",
        };
    }

    /// <summary>
    /// Affixes that can roll on this class at this ilvl: one option per family,
    /// best reachable tier. ProbPct is the side-pool probability (as if the side
    /// were locked by an Omen / the other side full), computed by PoolProbability
    /// with families already on the item excluded and the pool renormalised.
    /// Null only when the family cannot roll at this ilvl at all.
    /// </summary>
    public static List<AffixOption> OptionsFor(string classKey, int ilvl, ItemInfo? item)
    {
        var options = new List<AffixOption>();
        if (!Classes.TryGetValue(classKey, out var cls)) return options;
        var present = item is null ? new List<string>() : FamiliesOnItem(classKey, item);
        var onItem = present.ToHashSet();
        foreach (var fam in cls.Families)
        {
            var reachable = fam.Tiers.Where(t => t.Ilvl <= ilvl).OrderBy(t => t.Tier).ToList();
            if (reachable.Count == 0) continue;
            var calc = PoolProbability(classKey, ilvl, fam.Family, present,
                openPrefix: 1, openSuffix: 1, lockToTargetSide: true);
            options.Add(new AffixOption(fam, reachable[0], reachable.Count,
                calc?.ProbPct, onItem.Contains(fam.Family)));
        }
        return options;
    }

    // Rough match: strip numbers/ranges from mod text and tier text, compare core words.
    internal static bool ModMatchesFamily(string modText, AffixFamily fam)
    {
        string core = CoreText(modText);
        if (core.Length < 3) return false;
        if (fam.Tiers.Any(t => CoreText(t.TextTw) == core || CoreText(t.TextEn) == core))
            return true;
        // Actual rolled text differs from range text (e.g. "+25 力量" vs
        // "+(31—33)點力量", "物理傷害提高 160%" vs "增加(155—169)%物理傷害"):
        // fall back to family aliases, hybrid families need their second stat.
        return AliasMatches(modText, fam.Family);
    }

    private static bool Has(string text, params string[] keys) =>
        keys.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));

    /// <summary>Keyword aliases for common families, used to recognise rolled
    /// mod text and generic catalog targets. Hybrid families require both stats
    /// so e.g. %phys+accuracy is not mistaken for plain %phys.</summary>
    internal static bool AliasMatches(string text, string family) => family switch
    {
        "LocalPhysicalDamagePercent" =>
            (Has(text, "物理傷害提高", "increased Physical Damage", "%物理傷害", "% 物理傷害", "ipd")
                || (Has(text, "物理傷害") && Has(text, "增加", "%", "提高")))
            && !Has(text, "命中", "Accuracy", "附加", "Adds", "全域", "Global", "減免", "Reduction", "偷取", "Leech"),
        "LocalIncreasedPhysicalDamagePercentAndAccuracyRating" =>
            Has(text, "物理傷害", "Physical Damage") && Has(text, "命中", "Accuracy"),
        "PhysicalDamage" =>
            Has(text, "附加", "Adds") && Has(text, "物理傷害", "Physical Damage"),
        "IncreaseSocketedGemLevel" =>
            Has(text, "近戰技能", "Melee Skill") && Has(text, "等級", "Level"),
        "IncreasedAccuracy" =>
            Has(text, "命中值", "Accuracy Rating") && !Has(text, "物理傷害", "Physical Damage", "照亮", "Light Radius"),
        "Strength" => Has(text, "點力量", "to Strength") || CoreText(text) == "力量",
        "Dexterity" => Has(text, "點敏捷", "to Dexterity") || CoreText(text) == "敏捷",
        "Intelligence" => Has(text, "點智慧", "to Intelligence") || CoreText(text) == "智慧",
        "IncreasedLife" => Has(text, "最大生命", "maximum Life")
            && !Has(text, "護甲", "閃避", "能量護盾", "Armour", "Evasion", "Energy Shield"),
        "IncreasedMana" => Has(text, "最大魔力", "maximum Mana")
            && !Has(text, "護甲", "閃避", "能量護盾", "Armour", "Evasion", "Energy Shield"),
        "BaseSpirit" => Has(text, "精魂", "精神", "to Spirit"),
        "FireResistance" => Has(text, "火焰抗性", "Fire Resistance"),
        "ColdResistance" => Has(text, "冰冷抗性", "Cold Resistance"),
        "LightningResistance" => Has(text, "閃電抗性", "Lightning Resistance"),
        "ChaosResistance" => Has(text, "混沌抗性", "Chaos Resistance"),
        "AllResistances" => Has(text, "全元素抗性", "所有元素抗性", "all Elemental Resistances")
            && !Has(text, "召喚物", "Minion"),
        "IncreasedAttackSpeed" => Has(text, "攻擊速度", "Attack Speed")
            && !Has(text, "召喚物", "Minion"),
        "IncreasedCastSpeed" => Has(text, "施法速度", "Cast Speed")
            && !Has(text, "召喚物", "Minion", "印記", "Mark"),
        "LifeLeech" => Has(text, "偷取生命", "Leeched as Life", "as Life")
            && !Has(text, "魔力", "Mana"),
        "MovementSpeed" => Has(text, "移動速度", "Movement Speed"),
        _ => false,
    };

    private static readonly (string Side, string Family)[] KnownAliasFamilies =
    {
        ("Prefix", "LocalIncreasedPhysicalDamagePercentAndAccuracyRating"),
        ("Prefix", "LocalPhysicalDamagePercent"),
        ("Prefix", "PhysicalDamage"),
        ("Prefix", "IncreasedLife"),
        ("Prefix", "IncreasedMana"),
        ("Prefix", "BaseSpirit"),
        ("Prefix", "MovementSpeed"),
        ("Suffix", "IncreaseSocketedGemLevel"),
        ("Suffix", "IncreasedAccuracy"),
        ("Suffix", "Strength"),
        ("Suffix", "Dexterity"),
        ("Suffix", "Intelligence"),
        ("Suffix", "AllResistances"),
        ("Suffix", "FireResistance"),
        ("Suffix", "ColdResistance"),
        ("Suffix", "LightningResistance"),
        ("Suffix", "ChaosResistance"),
        ("Suffix", "IncreasedAttackSpeed"),
        ("Suffix", "IncreasedCastSpeed"),
        ("Suffix", "LifeLeech"),
    };

    /// <summary>v1.12.1: 手動模式無 ClassKey 時，按同邊常見 alias 反推 family。</summary>
    public static string? MatchKnownFamily(string side, string modText) =>
        KnownAliasFamilies.FirstOrDefault(x => x.Side == side && AliasMatches(modText, x.Family)).Family;

    /// <summary>Which family (in this class) a rolled mod text belongs to, if recognisable.</summary>
    public static string? MatchFamily(string classKey, string side, string modText)
    {
        if (Classes.TryGetValue(classKey, out var cls))
        {
            var sideFams = cls.Families.Where(f => f.Side == side).ToList();
            // Exact core match first (unambiguous), alias second.
            string core = CoreText(modText);
            var exact = sideFams.FirstOrDefault(f =>
                f.Tiers.Any(t => CoreText(t.TextTw) == core || CoreText(t.TextEn) == core));
            if (exact is not null) return exact.Family;
            var aliased = sideFams.FirstOrDefault(f => AliasMatches(modText, f.Family))?.Family;
            if (aliased is not null) return aliased;
        }
        return MatchKnownFamily(side, modText);
    }

    /// <summary>Families already on a parsed item (recognisable ones only, incl. Desecrated Prefix/Suffix).</summary>
    public static List<string> FamiliesOnItem(string classKey, ItemInfo item)
    {
        var result = new List<string>();
        foreach (var m in item.Mods)
        {
            string? side = m.Kind is "Prefix" or "Suffix" ? m.Kind
                : m.Kind == "Desecrated" && (m.Header.Contains("Prefix") || m.Header.Contains("前綴")) ? "Prefix"
                : m.Kind == "Desecrated" && (m.Header.Contains("Suffix") || m.Header.Contains("後綴")) ? "Suffix"
                : null;
            if (side is null) continue;
            string? fam = MatchFamily(classKey, side, m.Text);
            if (fam is not null && !result.Contains(fam)) result.Add(fam);
        }
        return result;
    }

    /// <summary>Resolve a craft target to a family in this class: explicit family
    /// first, then alias match on its name/keywords. Null = cannot pool-calculate.</summary>
    public static string? ResolveTargetFamily(string classKey, CraftTarget target)
    {
        if (!Classes.TryGetValue(classKey, out var cls)) return null;
        if (target.Family.Length > 0 && cls.Families.Any(f => f.Family == target.Family))
            return target.Family;
        string text = target.Name + " " + string.Join(" ", target.Keywords ?? Array.Empty<string>());
        return cls.Families.Where(f => f.Side == target.Side)
            .FirstOrDefault(f => AliasMatches(text, f.Family))?.Family;
    }

    internal static string CoreText(string s)
    {
        var chars = s.Where(ch => !char.IsDigit(ch) && ch is not ('(' or ')' or '—' or '-' or '+' or '%' or '.' or ' ' or '至')).ToArray();
        return new string(chars).ToLowerInvariant();
    }

    // ---------- v1.10: success probability from the real affix pool ----------
    // Lam's correction: mods never repeat on one item, and each item class has
    // its own prefix/suffix pools. So the chance of rolling a target family is
    //   target weight / total weight of everything that can still roll,
    // where the pool is filtered by: item class (+variant), ilvl tier gates,
    // open sides (full side contributes nothing; an Omen locks to one side;
    // with NO Omen and both sides open, prefixes+suffixes form ONE combined
    // weighted pool — the side is not chosen 50/50 first), currency minimum
    // modifier level (Greater/Perfect), and mod groups already on the item
    // (excluded, denominator renormalised — junk rolls shrink the pool too).
    // Weights: poe2db weights where available; where poe2db has none
    // (two-hand swords, jewels, str/dex/int body armours) every family in the
    // pool is assumed equally likely (1 family = 1 unit) and labelled estimate.
    // That assumption cannot see tier-count differences inside a family, so
    // best-tier chance is only shown when real weights exist.

    /// <param name="ProbPct">Chance the next added mod is the target family (any tier).</param>
    /// <param name="BestTierProbPct">Chance it is also the best reachable tier (weights only).</param>
    /// <param name="Detail">Human-readable calculation breakdown for the UI.</param>
    internal sealed record PoolCalc(double ProbPct, double? BestTierProbPct, string BestTierLabel,
        double Numerator, double Denominator, string Unit, int PoolFamilies,
        List<string> ExcludedFamilies, bool WeightsAvailable, string Detail,
        int? MaxTier = null, bool IsTierFiltered = false);

    /// <summary>Family record lookup (tags/side) for route planning.</summary>
    public static AffixFamily? FamilyOf(string classKey, string family) =>
        Classes.TryGetValue(classKey, out var cls)
            ? cls.Families.FirstOrDefault(f => f.Family == family) : null;

    /// <summary>All tiers of a family ordered from best (T1) to worst.</summary>
    public static List<AffixTier> TiersFor(string classKey, string family) =>
        FamilyOf(classKey, family)?.Tiers.OrderBy(t => t.Tier).ToList() ?? new();

    /// <summary>Best tier reachable at the given item level (null if family cannot roll).</summary>
    public static AffixTier? BestReachableTier(string classKey, int ilvl, string family) =>
        TiersFor(classKey, family).FirstOrDefault(t => t.Ilvl <= ilvl);

    /// <summary>Whether the given tier (or better) is reachable at this item level.</summary>
    public static bool IsTierReachable(string classKey, int ilvl, string family, int tier) =>
        tier >= 1 && BestReachableTier(classKey, ilvl, family) is { } best && best.Tier <= tier;

    /// <summary>Families on one side sharing any tag with the present mods
    /// (Omen of Homogenising pool restriction).</summary>
    public static List<string> HomogenisingPool(string classKey, string side,
        IReadOnlyCollection<string> presentFamilies)
    {
        if (!Classes.TryGetValue(classKey, out var cls)) return new();
        var tags = presentFamilies
            .Select(f => FamilyOf(classKey, f)).Where(f => f is not null)
            .SelectMany(f => f!.Tags).ToHashSet();
        if (tags.Count == 0) return new();
        return cls.Families.Where(f => f.Side == side && f.Tags.Any(tags.Contains))
            .Select(f => f.Family).ToList();
    }

    /// <summary>Desecrated-exclusive (Amanamu/Kurgal/Ulaman) family counts per
    /// side, where verified. Only two-hand swords verified so far (9 prefix /
    /// 8 suffix, poe2way 1.0.1 data checked 2026-12-29); other classes return
    /// null and the route model labels its rate an upper bound.</summary>
    public static (int Prefix, int Suffix)? DesecratedExclusiveCounts(string classKey) =>
        classKey == "two_hand_swords" ? (9, 8) : null;

    /// <summary>
    /// Probability that one added modifier (Exalted/Regal/Augment/Transmutation
    /// style roll) is <paramref name="targetFamily"/>.
    /// <paramref name="lockToTargetSide"/> = Omen of Sinistral/Dextral Exaltation
    /// active. Without it, every open side joins one combined pool.
    /// <paramref name="minModLevel"/> = currency floor (Greater Exalted 35,
    /// Perfect Exalted 50, Greater Transmutation/Augmentation 44, Perfect 70;
    /// 0 = normal currency). Tiers below the floor cannot roll; a family whose
    /// tiers are all below the floor (or above ilvl) leaves the pool entirely.
    /// <paramref name="maxTier"/> = optional target tier ceiling (e.g. 2 means T2+).
    /// When the family can roll at this ilvl but NO tier &lt;= maxTier is reachable,
    /// returns a 0% PoolCalc (never null) so callers do not fall back to a fake rate.
    /// Returns null only when the target family is not in this class / cannot roll at all.
    /// </summary>
    public static PoolCalc? PoolProbability(string classKey, int ilvl, string targetFamily,
        IReadOnlyCollection<string> presentFamilies, int openPrefix, int openSuffix,
        bool lockToTargetSide, int minModLevel = 0,
        IReadOnlyCollection<string>? onlyFamilies = null, int? maxTier = null)
    {
        if (!Classes.TryGetValue(classKey, out var cls)) return null;
        var target = cls.Families.FirstOrDefault(f => f.Family == targetFamily);
        if (target is null) return null;

        // Mod groups already present block every family sharing a group.
        var blockedGroups = new HashSet<string>();
        foreach (string pf in presentFamilies)
        {
            var fam = cls.Families.FirstOrDefault(f => f.Family == pf);
            if (fam is not null) foreach (string g in fam.ModGroups) blockedGroups.Add(g);
            else blockedGroups.Add(pf);
        }

        bool targetIsPrefix = target.Side == "Prefix";
        // Which sides can the added mod land on?
        bool poolPrefix, poolSuffix;
        string sideNote;
        if (lockToTargetSide)
        {
            poolPrefix = targetIsPrefix; poolSuffix = !targetIsPrefix;
            sideNote = $"Omen 鎖定只出{(targetIsPrefix ? "前綴" : "後綴")}池";
        }
        else if (openPrefix > 0 && openSuffix > 0)
        {
            poolPrefix = poolSuffix = true;
            sideNote = "冇 Omen、兩邊都有空位：前綴+後綴合併一個池按權重抽（唔係先五五開揀邊）";
        }
        else
        {
            poolPrefix = openPrefix > 0; poolSuffix = openSuffix > 0;
            sideNote = poolPrefix ? "後綴已滿，只能出前綴池" : "前綴已滿，只能出後綴池";
        }
        if ((targetIsPrefix && !poolPrefix) || (!targetIsPrefix && !poolSuffix))
            return null; // target side cannot receive a mod right now

        List<AffixTier> Eligible(AffixFamily f) => f.Tiers
            .Where(t => t.Ilvl <= ilvl && t.Ilvl >= minModLevel)
            .OrderBy(t => t.Tier).ToList();

        var targetAllTiers = Eligible(target);
        if (targetAllTiers.Count == 0) return null; // ilvl / floor gate: cannot roll at all
        var wantedTiers = maxTier is { } mt
            ? targetAllTiers.Where(t => t.Tier <= mt).ToList()
            : targetAllTiers;
        bool targetBlocked = target.ModGroups.Any(blockedGroups.Contains);
        string tierReqText = maxTier is { } rmt ? (rmt <= 1 ? "T1" : $"T{rmt}+") : "任何 Tier";

        var pool = new List<(AffixFamily Fam, List<AffixTier> Tiers)>();
        var excluded = new List<string>();
        foreach (var fam in cls.Families)
        {
            if (fam.Gen == "prefix" && !poolPrefix) continue;
            if (fam.Gen == "suffix" && !poolSuffix) continue;
            if (onlyFamilies is not null && !onlyFamilies.Contains(fam.Family)) continue;
            var tiers = Eligible(fam);
            if (tiers.Count == 0) continue; // ilvl/floor gate removes whole family
            if (fam.ModGroups.Any(blockedGroups.Contains))
            {
                if (fam.Family != targetFamily) excluded.Add(fam.Family);
                continue;
            }
            pool.Add((fam, tiers));
        }

        string bestLabel = $"T{targetAllTiers[0].Tier}（ilvl {targetAllTiers[0].Ilvl}+）";
        // v2.0: requested tier unreachable at current ilvl/floor -> return honest 0% PoolCalc (NOT null).
        if (maxTier is { } unreachMt && wantedTiers.Count == 0)
        {
            int? reqIlvl = target.Tiers.Where(t => t.Tier <= unreachMt).Select(t => (int?)t.Ilvl).Min();
            double denomUnreach = cls.WeightsAvailable
                ? pool.Sum(x => x.Tiers.Where(t => t.Weight > 1).Sum(t => t.Weight))
                : pool.Count;
            string reason = reqIlvl is { } ri
                ? (ilvl < ri
                    ? $"要求 {tierReqText} 需要底材 ilvl {ri}+，目前底材 ilvl {ilvl} 唔夠（最高只出到 {bestLabel}）"
                    : $"要求 {tierReqText} 唔喺最低詞級 {minModLevel} 範圍內")
                : $"呢條詞並無 {tierReqText}";
            string unreachDetail = $"池計算：{cls.NameTw} ilvl {ilvl}，{sideNote}；{reason}，目標成功率 0%。";
            return new PoolCalc(0, null, bestLabel, 0, Math.Max(0, denomUnreach),
                cls.WeightsAvailable ? "權重" : "family（無權重類別等階估計值）",
                pool.Count, excluded, cls.WeightsAvailable, unreachDetail, unreachMt, true);
        }

        bool weighted = cls.WeightsAvailable;
        double numerator, denominator;
        double? bestTierProb = null;
        string unit;
        bool usedTierRatioEstimate = false;
        if (weighted)
        {
            denominator = pool.Sum(x => x.Tiers.Where(t => t.Weight > 1).Sum(t => t.Weight));
            bool targetHasWeight = targetAllTiers.Any(t => t.Weight > 1);
            if (targetBlocked)
            {
                numerator = 0;
                unit = "權重";
            }
            else if (!targetHasWeight && pool.Count > 0)
            {
                // v1.13 (0009 L5) + v2.0 tier ratio: individual family missing poe2db weight.
                weighted = false;
                usedTierRatioEstimate = maxTier is not null;
                unit = usedTierRatioEstimate
                    ? "family（呢條詞缺權重，改等階估計值）"
                    : "family（呢條詞缺權重，改等機率估計）";
                denominator = pool.Count;
                numerator = maxTier is not null ? (double)wantedTiers.Count / targetAllTiers.Count : 1.0;
            }
            else
            {
                numerator = wantedTiers.Where(t => t.Weight > 1).Sum(t => t.Weight);
                unit = "權重";
                if (!targetBlocked && numerator <= 0 && wantedTiers.Count > 0 && pool.Count > 0)
                {
                    weighted = false;
                    usedTierRatioEstimate = maxTier is not null;
                    unit = "family（要求 Tier 缺權重，改等階估計值）";
                    denominator = pool.Count;
                    numerator = (double)wantedTiers.Count / targetAllTiers.Count;
                }
                else if (denominator > 0 && targetAllTiers[0].Weight > 1)
                {
                    bestTierProb = targetAllTiers[0].Weight / denominator * 100.0;
                }
            }
        }
        else
        {
            denominator = pool.Count;
            if (maxTier is not null)
            {
                usedTierRatioEstimate = true;
                unit = "family（無權重類別等階估計值）";
                numerator = targetBlocked ? 0 : (double)wantedTiers.Count / targetAllTiers.Count;
            }
            else
            {
                unit = "family（等權重假設）";
                numerator = targetBlocked ? 0 : 1;
            }
        }
        if (denominator <= 0) return null;
        double prob = numerator / denominator * 100.0;
        string tierFilterNote = maxTier is not null
            ? $"；要求 {tierReqText}（可出 {wantedTiers.Count}/{targetAllTiers.Count} 階）"
            : "";
        string detail =
            $"池計算：{cls.NameTw} ilvl {ilvl}，{sideNote}；" +
            $"池入面 {pool.Count} 個 family" +
            (excluded.Count > 0 ? $"，已排除已有詞綴 {excluded.Count} 個 family（{string.Join("、", excluded)}，同 group 唔會重覆出）" : "，未有已有詞綴要排除") +
            (minModLevel > 0 ? $"；最低詞綴等級 {minModLevel} 過濾低階 Tier" : "") +
            tierFilterNote +
            $"。公式：目標{unit} {numerator:0.###} ÷ 池總{unit} {denominator:0.#} = {prob:0.##}%" +
            (weighted
                ? (bestTierProb is { } btp
                    ? $"（poe2db 權重）；其中最高 {bestLabel} 佔 {btp:0.##}%"
                    : $"（poe2db 權重；最高 {bestLabel} 權重缺資料）")
                : (usedTierRatioEstimate
                    ? $"（無權重類別等階估計值：按可出階數比例 {wantedTiers.Count}/{targetAllTiers.Count} 估算，唔係官方權重）"
                    : $"（poe2db 冇呢條詞／呢類權重，假設每個 family 等機率，係估計值；family 內 Tier 分佈未知，最高 {bestLabel} 機率分唔到）")) +
            (targetBlocked ? "。⚠ 目標 family 已經喺件裝上面，唔會再出，成功率 0%" : "") + "。";
        return new PoolCalc(prob, bestTierProb, bestLabel, numerator, denominator, unit,
            pool.Count, excluded, weighted, detail, maxTier, maxTier is not null);
    }

    /// <summary>v1.12 (P1-B): 記錄如果鎖 ilvl≤64 會失去嘅高 Tier（ilvl 65–82）。</summary>
    internal sealed record HighTierLoss(
        string Family, string Side, string DisplayText,
        int BestAtItemTier, int BestAtItemIlvl,
        int? BestAt64Tier, int? BestAt64Ilvl);

    /// <summary>
    /// v1.12 (P1-B): 比較 itemIlvl 同 ilvl 64 嘅最高可達 Tier。
    /// 若 focusFamilies 有指定，優先／只列嗰啲目標詞；否則列該類型所有受影響詞（按最高 ilvl 降序）。
    /// </summary>
    public static List<HighTierLoss> HighTiersLostAtIlvl64(
        string classKey, int itemIlvl, IEnumerable<string>? focusFamilies = null)
    {
        var losses = new List<HighTierLoss>();
        if (itemIlvl <= 64 || !Classes.TryGetValue(classKey, out var cls)) return losses;
        var focus = focusFamilies?.Where(f => f.Length > 0).ToHashSet();
        bool filterFocus = focus is { Count: > 0 };
        foreach (var fam in cls.Families)
        {
            if (filterFocus && !focus!.Contains(fam.Family)) continue;
            var atItem = fam.Tiers.Where(t => t.Ilvl <= itemIlvl).OrderBy(t => t.Tier).FirstOrDefault();
            if (atItem is null || atItem.Ilvl <= 64) continue;
            var at64 = fam.Tiers.Where(t => t.Ilvl <= 64).OrderBy(t => t.Tier).FirstOrDefault();
            string text = atItem.TextTw.Length > 0 ? atItem.TextTw : atItem.TextEn;
            losses.Add(new HighTierLoss(
                fam.Family, fam.Side, text,
                atItem.Tier, atItem.Ilvl,
                at64?.Tier, at64?.Ilvl));
        }
        return losses.OrderByDescending(x => x.BestAtItemIlvl).ThenBy(x => x.BestAtItemTier).ToList();
    }

    /// <summary>
    /// v1.12 (P1-B): ilvl > 64 策略警告（重鑄／骨檔次跳升 + 鎖 ilvl≤64 會失去邊啲高 Tier 65–82）。
    /// 腰帶 Forgemark 歸 Hide、Bone 歸 Collarbone（Nene 核實，分開對應唔共用）。
    /// </summary>
    public static string? Ilvl64StrategyWarning(
        string classKey, int? itemIlvl, CurrencyPrices prices, IEnumerable<string>? focusFamilies = null)
    {
        if (itemIlvl is not { } ilvl || ilvl <= 0) return null;
        if (classKey.StartsWith("jewel"))
        {
            string rbPrice = prices.ForgemarkRawBloodstone > 0
                ? $"（現價約 {prices.ForgemarkRawBloodstone:0.#}c）" : "";
            string lowIlvlNote = "";
            if (Classes.TryGetValue(classKey, out var jcls))
            {
                int lostTiers = jcls.Families.Sum(f => f.Tiers.Count(t => t.Ilvl > ilvl));
                int lostFams = jcls.Families.Count(f => f.Tiers.Any(t => t.Ilvl > ilvl));
                if (lostTiers > 0)
                    lowIlvlNote = $"｜⚠ 低 ilvl 提醒：底材 ilvl {ilvl} 偏低，有 {lostFams} 個 family 共 {lostTiers} 條更高 Tier（ilvl > {ilvl}）暫時滾唔到。";
            }
            return $"✓ 珠寶（ilvl {ilvl}）：重鑄專用 Raw Bloodstone{rbPrice}（任何 ilvl 適用，冇 Greater/Perfect 檔次跳升）；褻瀆用 Preserved Cranium（無上限）。{lowIlvlNote}";
        }
        if (ilvl <= 64)
            return $"✓ ilvl {ilvl} ≤ 64：可用平檔重鑄（Crimson Iron／Scarlet Hide／Vermilion Gold）同破碎骨 Gnawed（Max ilvl 64），但 ilvl 65–82 高 Tier 詞綴滾唔到。";

        var (cheapName, cheapPrice, greaterName, greaterPrice, _, _) = RoutePlanner.ForgemarkTierInfo(classKey, prices);
        string priceJump = (cheapPrice > 0 && greaterPrice > 0)
            ? $"（{cheapName} 約 {cheapPrice:0.##}c → {greaterName} 約 {greaterPrice:0.#}c，貴 {greaterPrice / cheapPrice:0.#} 倍）"
            : $"（平檔 {cheapName} 限 ilvl≤64，ilvl 65+ 要用 {greaterName}，成本大跳升）";

        var losses = HighTiersLostAtIlvl64(classKey, ilvl, focusFamilies);
        if (losses.Count == 0 && focusFamilies is not null && focusFamilies.Any())
            losses = HighTiersLostAtIlvl64(classKey, ilvl, null);

        string tierNote;
        if (losses.Count > 0)
        {
            var top = losses.Take(6).Select(l =>
                l.BestAt64Tier is { } t64
                    ? $"{l.DisplayText}（T{l.BestAtItemTier} ilvl {l.BestAtItemIlvl} → 鎖64最高 T{t64}）"
                    : $"{l.DisplayText}（T{l.BestAtItemTier} ilvl {l.BestAtItemIlvl} → 鎖64滾唔到）");
            tierNote = $"｜若改買 ilvl≤64 底子會失去 {losses.Count} 條高 Tier（ilvl 65–82）：{string.Join("；", top)}" +
                (losses.Count > 6 ? "…" : "") + "。";
        }
        else
        {
            tierNote = "｜呢類／已選目標喺 ilvl 65–82 未見額外高 Tier 損失（留意其他詞綴或底材需求）。";
        }

        return $"⚠ ilvl {ilvl} > 64：平檔重鑄同破碎骨 Gnawed（Max ilvl 64）用唔到，重鑄被迫升 Greater/Perfect 檔{priceJump}；褻瀆需用 Preserved（無上限）或 Ancient（最低詞級40）{tierNote}";
    }
}
