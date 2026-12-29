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
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2CraftAdvisor/1.0 (personal price check)");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    // Instant buyout only (status=securable) per Lam's standing rule.
    public static async Task<TradeResult> SearchFinishedAsync(
        string league, string baseType, List<string> statIds)
    {
        var result = new TradeResult();
        var filters = string.Join(",", statIds.Where(s => s.Length > 0)
            .Select(s => $"{{\"id\":\"{s}\",\"value\":{{\"min\":1}},\"disabled\":false}}"));
        string typePart = baseType.Length > 0 ? $"\"type\":\"{Escape(baseType)}\"," : "";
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

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
