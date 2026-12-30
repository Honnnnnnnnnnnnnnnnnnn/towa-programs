using System.Text;
using System.Text.Json;

namespace PoE2CraftAdvisor;

internal sealed record Listing(string Name, double Amount, string Currency, string Account, string CharName, string Whisper);

internal sealed class TradeResult
{
    public List<Listing> Listings = new();
    public int Total;
    public string SearchUrl = "";
    public string Error = "";
}

internal static class TradeChecker
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    static TradeChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2CraftAdvisor/2.0 (personal price check)");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    // Instant buyout only (status=securable) per Lam's standing rule.
    public static async Task<TradeResult> SearchFinishedAsync(
        string league, string baseType, List<string> statIds)
    {
        var result = new TradeResult();
        var filters = string.Join(",", statIds.Where(s => s.Length > 0)
            .Select(s => $"{{\"id\":{JsonSerializer.Serialize(s)},\"value\":{{\"min\":1}},\"disabled\":false}}"));
        string typePart = baseType.Length > 0 ? $"\"type\":{JsonSerializer.Serialize(baseType)}," : "";
        string query = "{\"query\":{\"status\":{\"option\":\"securable\"}," + typePart +
            "\"stats\":[{\"type\":\"and\",\"filters\":[" + filters + "]}]}," +
            "\"sort\":{\"price\":\"asc\"}}";
        string searchUrl = $"https://www.pathofexile.com/api/trade2/search/poe2/{Uri.EscapeDataString(league)}";
        try
        {
            using var content = new StringContent(query, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(searchUrl, content);
            if ((int)resp.StatusCode == 429)
            { result.Error = "被官方限流（429），停一停，隔陣再查。"; return result; }
            if (!resp.IsSuccessStatusCode)
            { result.Error = $"查詢失敗 HTTP {(int)resp.StatusCode}。底材名要用英文；詞綴篩選可能唔支援。"; return result; }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            string id = root.GetProperty("id").GetString() ?? "";
            result.SearchUrl = $"https://www.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}/{id}";
            var ids = root.GetProperty("result").EnumerateArray().Take(10)
                          .Select(e => e.GetString()).Where(s => s is not null).Cast<string>().ToList();
            result.Total = root.TryGetProperty("total", out var t) ? t.GetInt32() : ids.Count;
            if (ids.Count == 0) { result.Error = "官方交易冇符合嘅 instant buyout 成品上架。"; return result; }

            await Task.Delay(600); // be gentle with rate limits
            string fetchUrl = $"https://www.pathofexile.com/api/trade2/fetch/{string.Join(",", ids)}?query={id}&realm=poe2";
            using var fetchResp = await Http.GetAsync(fetchUrl);
            if ((int)fetchResp.StatusCode == 429)
            { result.Error = "讀取價格時被限流（429），隔陣再查。搜尋連結可以自己開。"; return result; }
            if (!fetchResp.IsSuccessStatusCode)
            { result.Error = $"讀取價格失敗 HTTP {(int)fetchResp.StatusCode}。"; return result; }

            using var fetchDoc = JsonDocument.Parse(await fetchResp.Content.ReadAsStringAsync());
            foreach (var entry in fetchDoc.RootElement.GetProperty("result").EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Null) continue;
                if (!entry.TryGetProperty("listing", out var listing)) continue;
                double amount = 0; string currency = "";
                if (listing.TryGetProperty("price", out var price) && price.ValueKind != JsonValueKind.Null)
                {
                    amount = price.TryGetProperty("amount", out var a) ? a.GetDouble() : 0;
                    currency = price.TryGetProperty("currency", out var c) ? c.GetString() ?? "" : "";
                }
                string account = "", charName = "", whisper = "";
                if (listing.TryGetProperty("account", out var acc))
                {
                    account = acc.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    charName = acc.TryGetProperty("lastCharacterName", out var cn) ? cn.GetString() ?? "" : "";
                }
                whisper = listing.TryGetProperty("whisper", out var w) ? w.GetString() ?? "" : "";
                string name = "";
                if (entry.TryGetProperty("item", out var item))
                {
                    string n = item.TryGetProperty("name", out var nn) ? nn.GetString() ?? "" : "";
                    string ty = item.TryGetProperty("typeLine", out var tt) ? tt.GetString() ?? "" : "";
                    name = (n + " " + ty).Trim();
                }
                result.Listings.Add(new Listing(name, amount, currency, account, charName, whisper));
            }
        }
        catch (Exception ex)
        {
            result.Error = $"查詢出錯：{ex.Message}";
        }
        return result;
    }

    public static double? ToChaos(Listing l, CurrencyPrices p) => l.Currency switch
    {
        "chaos" => l.Amount,
        "divine" => p.DivineInChaos > 0 ? l.Amount * p.DivineInChaos : null,
        "exalted" => p.ExaltedInChaos > 0 ? l.Amount * p.ExaltedInChaos : null,
        _ => null,
    };
}

// ---------- Auto material prices ----------
// Currency orbs/omens trade via in-game Currency Exchange, not merchant-tab
// instant buyout (official trade2 securable search returns 0 for orbs, verified
// 2026-12-29; exchange endpoint requires auth). poe.ninja exchange overview is
// built from GGG's public Currency Exchange data, so material prices come from
// there (5 GETs: Currency/Ritual/Essences/Abyss/Forgemarks), labelled with source + time in UI.
// Finished items still use official trade2 instant buyout (securable) above.
// v1.7: poe.ninja primaryValue is a single reference price built from GGG's
// Currency Exchange history (poe.ninja/docs/api, checked 2026-12-29); the feed
// has no buy/sell spread, so it is NOT an instant-buy price. UI labels it so.
internal sealed class MaterialPriceResult
{
    public Dictionary<string, double> ChaosByMaterial = new(); // material id -> chaos each
    public double DivineInChaos, ExaltedInChaos;
    public string Error = "";
    public DateTimeOffset FetchedAt;
}

internal static class MaterialPrices
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    static MaterialPrices()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2CraftAdvisor/2.0 (personal price check)");
    }

    // material id -> (poe.ninja category, poe.ninja line id)
    public static readonly (string Id, string Category, string NinjaId)[] Map =
    {
        ("transmutation", "Currency", "transmute"),
        ("augmentation", "Currency", "aug"),
        ("regal", "Currency", "regal"),
        ("exalted", "Currency", "exalted"),
        ("exalted-greater", "Currency", "greater-exalted-orb"),
        ("chaos", "Currency", "chaos"),
        ("annulment", "Currency", "annul"),
        ("divine", "Currency", "divine"),
        ("omen-sinistral", "Ritual", "omen-of-sinistral-exaltation"),
        ("omen-dextral", "Ritual", "omen-of-dextral-exaltation"),
        ("omen-whittling", "Ritual", "omen-of-whittling"),
        // Essence representative only: Greater Essence of the Body (labelled in UI).
        ("essence", "Essences", "greater-essence-of-the-body"),
        // Desecrated bones, Preserved tier (Abyss category, verified live 2026-12-29).
        ("bone-rib", "Abyss", "preserved-rib"),
        ("bone-jawbone", "Abyss", "preserved-jawbone"),
        ("bone-collarbone", "Abyss", "preserved-collarbone"),
        ("bone-cranium", "Abyss", "preserved-cranium"),
        // v1.12 live-verified Gnawed (ilvl<=64) & Ancient (minModLevel 40) bones
        ("bone-gnawed-rib", "Abyss", "gnawed-rib"),
        ("bone-gnawed-jawbone", "Abyss", "gnawed-jawbone"),
        ("bone-gnawed-collarbone", "Abyss", "gnawed-collarbone"),
        ("bone-ancient-rib", "Abyss", "ancient-rib"),
        ("bone-ancient-jawbone", "Abyss", "ancient-jawbone"),
        ("bone-ancient-collarbone", "Abyss", "ancient-collarbone"),
        // v1.11/v1.12 route materials (verified live on poe.ninja 2026-12-29)
        ("exalted-perfect", "Currency", "perfect-exalted-orb"),
        ("fracturing", "Currency", "fracturing-orb"),
        // Note: omen-of-homogenising-exaltation removed in 1.0.0c; kept graceful (stays 0/未計 if absent)
        ("omen-homogenising", "Ritual", "omen-of-homogenising-exaltation"),
        ("omen-necromancy", "Ritual", "omen-of-sinistral-necromancy"),
        ("omen-necromancy-dextral", "Ritual", "omen-of-dextral-necromancy"),
        ("omen-echoes", "Ritual", "omen-of-abyssal-echoes"),
        ("omen-light", "Ritual", "omen-of-light"),
        ("omen-sinistral-erasure", "Ritual", "omen-of-sinistral-erasure"),
        ("omen-dextral-erasure", "Ritual", "omen-of-dextral-erasure"),
        ("omen-sinistral-crystallisation", "Ritual", "omen-of-sinistral-crystallisation"),
        ("omen-dextral-crystallisation", "Ritual", "omen-of-dextral-crystallisation"),
        ("essence-perfect", "Essences", "perfect-essence-of-the-body"),
        // v1.12 live-verified Forgemarks (poe.ninja type=Forgemarks, 2026-12-29)
        ("forgemark-crimson-iron", "Forgemarks", "crimson-iron"),
        ("forgemark-scarlet-hide", "Forgemarks", "scarlet-hide"),
        ("forgemark-vermilion-gold", "Forgemarks", "vermilion-gold"),
        ("forgemark-sanguine-iron", "Forgemarks", "sanguine-iron"),
        ("forgemark-incurable-hide", "Forgemarks", "incurable-hide"),
        ("forgemark-auric-gold", "Forgemarks", "auric-gold"),
        ("forgemark-sovereign-iron", "Forgemarks", "sovereign-iron"),
        ("forgemark-undying-hide", "Forgemarks", "undying-hide"),
        ("forgemark-eternal-gold", "Forgemarks", "eternal-gold"),
        // v1.13.1 live-verified 2026-12-30 on poe.ninja Forgemarks (Rare Jewel sole Forgemark, any ilvl)
        ("forgemark-raw-bloodstone", "Forgemarks", "raw-bloodstone"),
    };

    /// <summary>Shown next to auto-fetched prices: source + what the number is/isn't.</summary>
    public const string PriceSourceNote =
        "來源：poe.ninja Currency Exchange 彙總參考價（單一參考價，唔係即時買入價；" +
        "數據冇買賣差價 spread，即時買入通常貴啲，Currency Exchange Gold fee 亦未計；" +
        "poe.ninja PoE2 數據約每小時更新）。格仔可手動覆寫。";

    /// <summary>Pure aggregation: poe.ninja primaryValue is in divine; convert with chaos-per-divine rate.</summary>
    public static Dictionary<string, double> ToChaosMap(
        IEnumerable<(string ninjaId, double primaryValueDivine)> lines, double chaosPerDivine)
    {
        var map = new Dictionary<string, double>();
        if (chaosPerDivine <= 0) return map;
        // v1.13 (0009 L14): tolerate duplicate ninjaIds across categories without throwing ArgumentException.
        var byId = new Dictionary<string, double>();
        foreach (var (ninjaId, val) in lines)
            if (ninjaId.Length > 0 && val > 0) byId[ninjaId] = val;
        foreach (var (id, _, ninjaId) in Map)
            if (byId.TryGetValue(ninjaId, out var v) && v > 0)
                map[id] = v * chaosPerDivine;
        return map;
    }

    public static async Task<MaterialPriceResult> FetchAsync(string league)
    {
        var result = new MaterialPriceResult { FetchedAt = DateTimeOffset.Now };
        var allLines = new List<(string, double)>();
        double chaosPerDivine = 0;
        try
        {
            foreach (string category in new[] { "Currency", "Ritual", "Essences", "Abyss", "Forgemarks" })
            {
                string url = "https://poe.ninja/poe2/api/economy/exchange/current/overview" +
                    $"?league={Uri.EscapeDataString(league)}&type={category}";
                using var resp = await Http.GetAsync(url);
                if ((int)resp.StatusCode == 429)
                { result.Error = "材料價查詢被限流（429），停一停，隔陣再查；手動填價照用。"; return result; }
                if (!resp.IsSuccessStatusCode)
                { result.Error = $"材料價查詢失敗 HTTP {(int)resp.StatusCode}（{category}）；手動填價照用。"; return result; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                if (root.TryGetProperty("core", out var core) &&
                    core.TryGetProperty("rates", out var rates) &&
                    rates.TryGetProperty("chaos", out var cr))
                    chaosPerDivine = cr.GetDouble();
                if (root.TryGetProperty("lines", out var lines))
                    foreach (var line in lines.EnumerateArray())
                    {
                        string id = line.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                        double v = line.TryGetProperty("primaryValue", out var pv) ? pv.GetDouble() : 0;
                        if (id.Length > 0 && v > 0) allLines.Add((id, v));
                    }
                await Task.Delay(400);
            }
        }
        catch (Exception ex)
        {
            result.Error = $"材料價查詢出錯：{ex.Message}；手動填價照用。";
            return result;
        }
        if (chaosPerDivine <= 0)
        { result.Error = "材料價數據唔完整（冇 chaos 匯率）；手動填價照用。"; return result; }
        result.ChaosByMaterial = ToChaosMap(allLines, chaosPerDivine);
        result.DivineInChaos = chaosPerDivine;
        if (result.ChaosByMaterial.TryGetValue("exalted", out var exVal)) result.ExaltedInChaos = exVal;
        if (result.ChaosByMaterial.Count == 0)
            result.Error = "查唔到材料價（聯盟名可能唔啱）；手動填價照用。";
        return result;
    }
}
