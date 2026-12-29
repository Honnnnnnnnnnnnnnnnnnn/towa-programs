using System.Reflection;
using System.Text.Json;

namespace PoE2CraftAdvisor;

// ---------- Affix database (poe2db.tw, CC BY-NC-SA 3.0, retrieved 2026-12-29) ----------
// Embedded affixes.json: normal explicit prefix/suffix pools per item class,
// families with tiers (tier, ilvl gate, weight, EN/TC text, value ranges).
// weight == 1 means poe2db has NO weight data for that tier (unknown, not real).
internal sealed record AffixTier(int Tier, int Ilvl, double Weight, string NameEn, string NameTw, string TextEn, string TextTw);
internal sealed record AffixFamily(string Gen, string Family, List<AffixTier> Tiers)
{
    public string Side => Gen == "prefix" ? "Prefix" : "Suffix";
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
                        if (tiers.Count > 0)
                            families.Add(new AffixFamily(FS("gen"), FS("family"), tiers));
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
    /// best reachable tier, probability from poe2db weights when available
    /// (family tier weights / total side weights at ilvl, excluding families
    /// already on the item). ProbPct null = no weight data, estimate needed.
    /// </summary>
    public static List<AffixOption> OptionsFor(string classKey, int ilvl, ItemInfo? item)
    {
        var options = new List<AffixOption>();
        if (!Classes.TryGetValue(classKey, out var cls)) return options;
        var onItem = new HashSet<string>();
        if (item is not null)
            foreach (var fam in cls.Families)
                if (item.Mods.Any(m => ModMatchesFamily(m.Text, fam)))
                    onItem.Add(fam.Family);

        foreach (string gen in new[] { "prefix", "suffix" })
        {
            var sideFams = cls.Families.Where(f => f.Gen == gen).ToList();
            double totalWeight = sideFams
                .Where(f => !onItem.Contains(f.Family))
                .SelectMany(f => f.Tiers.Where(t => t.Ilvl <= ilvl && t.Weight > 1))
                .Sum(t => t.Weight);
            foreach (var fam in sideFams)
            {
                var reachable = fam.Tiers.Where(t => t.Ilvl <= ilvl).OrderBy(t => t.Tier).ToList();
                if (reachable.Count == 0) continue;
                double famWeight = reachable.Where(t => t.Weight > 1).Sum(t => t.Weight);
                double? prob = cls.WeightsAvailable && totalWeight > 0 && famWeight > 0
                    ? famWeight / totalWeight * 100.0 : null;
                options.Add(new AffixOption(fam, reachable[0], reachable.Count, prob, onItem.Contains(fam.Family)));
            }
        }
        return options;
    }

    // Rough match: strip numbers/ranges from mod text and tier text, compare core words.
    internal static bool ModMatchesFamily(string modText, AffixFamily fam)
    {
        string core = CoreText(modText);
        if (core.Length < 3) return false;
        return fam.Tiers.Any(t => CoreText(t.TextTw) == core || CoreText(t.TextEn) == core);
    }

    internal static string CoreText(string s)
    {
        var chars = s.Where(ch => !char.IsDigit(ch) && ch is not ('(' or ')' or '—' or '-' or '+' or '%' or '.' or ' ' or '至')).ToArray();
        return new string(chars).ToLowerInvariant();
    }
}
