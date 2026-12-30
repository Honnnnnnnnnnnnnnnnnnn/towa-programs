using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PoE2CraftAdvisor;

// Optional --serve-ui <port> mode for headless Playwright verification against real CraftAppBridge + src/ui/
if (args.Length >= 1 && args[0] == "--serve-ui")
{
    int port = args.Length >= 2 && int.TryParse(args[1], out int parsedPort) && parsedPort > 0 ? parsedPort : 8765;
    static string FindUiDir()
    {
        var starts = new[] { Environment.CurrentDirectory, AppContext.BaseDirectory };
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                var c1 = Path.Combine(dir.FullName, "poe2-craft-advisor", "src", "ui");
                if (Directory.Exists(c1)) return Path.GetFullPath(c1);
                var c2 = Path.Combine(dir.FullName, "src", "ui");
                if (Directory.Exists(c2)) return Path.GetFullPath(c2);
                dir = dir.Parent;
            }
        }
        return Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "poe2-craft-advisor", "src", "ui"));
    }

    string uiDir = FindUiDir();
    var iconIdRe = new Regex(@"^[a-z0-9-]+$", RegexOptions.Compiled);
    var bridge = new CraftAppBridge();
    using var listener = new HttpListener();
    listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    listener.Start();
    Console.WriteLine($"SERVING http://127.0.0.1:{port}/ (uiDir={uiDir})");
    Console.Out.Flush();

    static async Task SendBytesAsync(HttpListenerResponse resp, int status, string contentType, byte[] data, string cacheControl = "no-store")
    {
        resp.StatusCode = status;
        resp.ContentType = contentType;
        resp.Headers["X-Content-Type-Options"] = "nosniff";
        resp.Headers["Cache-Control"] = cacheControl;
        resp.ContentLength64 = data.Length;
        await resp.OutputStream.WriteAsync(data);
        resp.Close();
    }

    while (listener.IsListening)
    {
        HttpListenerContext ctx;
        try { ctx = await listener.GetContextAsync(); }
        catch { break; }

        try
        {
            string rawPath = ctx.Request.Url?.AbsolutePath ?? "/";
            string method = ctx.Request.HttpMethod.ToUpperInvariant();

            if (rawPath == "/api/bridge")
            {
                if (method != "POST")
                {
                    await SendBytesAsync(ctx.Response, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method Not Allowed"));
                    continue;
                }
                using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = await sr.ReadToEndAsync();
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        await SendBytesAsync(ctx.Response, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Expected JSON object\"}"));
                        continue;
                    }
                }
                catch
                {
                    await SendBytesAsync(ctx.Response, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Invalid JSON\"}"));
                    continue;
                }
                var replies = await bridge.ProcessMessageAsync(body);
                string payload = "{\"messages\":[" + string.Join(",", replies) + "]}";
                await SendBytesAsync(ctx.Response, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload));
                continue;
            }

            if (method != "GET")
            {
                await SendBytesAsync(ctx.Response, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method Not Allowed"));
                continue;
            }

            if (rawPath is "/" or "/index.html" or "/app.css" or "/app.js")
            {
                string fileName = rawPath == "/" ? "index.html" : rawPath.TrimStart('/');
                string fullPath = Path.GetFullPath(Path.Combine(uiDir, fileName));
                if (!fullPath.StartsWith(uiDir, StringComparison.Ordinal) || !File.Exists(fullPath))
                {
                    await SendBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    continue;
                }
                string ct = fileName.EndsWith(".html") ? "text/html; charset=utf-8"
                    : fileName.EndsWith(".css") ? "text/css; charset=utf-8"
                    : "application/javascript; charset=utf-8";
                await SendBytesAsync(ctx.Response, 200, ct, await File.ReadAllBytesAsync(fullPath));
                continue;
            }

            if (rawPath.StartsWith("/icons/", StringComparison.Ordinal) && rawPath.EndsWith(".png", StringComparison.Ordinal))
            {
                string id = rawPath["/icons/".Length..^".png".Length];
                if (!iconIdRe.IsMatch(id))
                {
                    await SendBytesAsync(ctx.Response, 400, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad Request"));
                    continue;
                }
                var iconBytes = MaterialCatalog.IconBytes(id);
                if (iconBytes is null || iconBytes.Length == 0)
                {
                    await SendBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    continue;
                }
                await SendBytesAsync(ctx.Response, 200, "image/png", iconBytes, "public, max-age=86400");
                continue;
            }

            await SendBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
        }
        catch (Exception ex)
        {
            try { await SendBytesAsync(ctx.Response, 500, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(ex.Message)); }
            catch { }
        }
    }
    return 0;
}

int pass = 0, fail = 0;
void Check(string name, bool cond)
{
    if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
    else { fail++; Console.WriteLine($"FAIL {name}"); }
}

// 1. Parse rare with 1 prefix, 2 suffixes -> open 2P/1S (Lam example: two prefixes open)
string sample = """
Item Class: Body Armours
Rarity: Rare
Rage Sanctuary
Heroic Armour
--------
Quality: +20% (augmented)
Armour: 392 (augmented)
--------
Requirements:
Level: 62
--------
Item Level: 62
--------
{ Prefix Modifier "Stalwart" (Tier: 3) }
+78 to maximum Life
{ Suffix Modifier "of the Fox" (Tier: 2) }
+32% to Fire Resistance
{ Suffix Modifier "of the Penguin" (Tier: 4) }
+25% to Cold Resistance
""";
var item = ItemParser.Parse(sample);
Check("parse name", item.Name == "Rage Sanctuary");
Check("parse base", item.Base == "Heroic Armour");
Check("parse ilvl", item.ItemLevel == 62);
Check("prefix count 1", item.PrefixCount == 1);
Check("suffix count 2", item.SuffixCount == 2);
var (maxP, maxS) = item.SlotCaps();
Check("open prefix 2", maxP - item.PrefixCount == 2);
Check("open suffix 1", maxS - item.SuffixCount == 1);
Check("tier parsed", item.Mods[0].Tier == 3);
Check("has life", Catalog.ItemHas(item, Catalog.Targets[0]));
Check("has fire res", Catalog.ItemHas(item, Catalog.Targets.First(t => t.Name.Contains("火抗"))));
Check("no lightning res", !Catalog.ItemHas(item, Catalog.Targets.First(t => t.Name.Contains("電抗"))));

// 2. TC parse
string tc = """
物品類別: 胸甲
稀有度: 稀有
憤怒庇護所
英雄鎧甲
--------
物品等級: 62
--------
{ 前綴 Modifier (階級: 3) }
+78 最大生命
{ 後綴 Modifier (階級: 2) }
+32% 火焰抗性
""";
var tcItem = ItemParser.Parse(tc);
Check("tc prefix", tcItem.PrefixCount == 1);
Check("tc suffix", tcItem.SuffixCount == 1);
Check("tc tier", tcItem.Mods[0].Tier == 3);

// 3. Planner: rare, 2 open prefix, target life+armour prefix
var prices = new CurrencyPrices { Exalted = 10, OmenSinistral = 5, OmenDextral = 5, Annulment = 30, OmenWhittling = 20, Divine = 100 };
var targets = new List<(CraftTarget, double)>
{
    (CraftTarget.From(Catalog.Targets.First(t => t.Name.Contains("最大生命"))), 10),
    (CraftTarget.From(Catalog.Targets.First(t => t.Name.Contains("電抗"))), 10),
};
var plan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3 }, targets, prices);
Check("plan steps >=3", plan.Steps.Count >= 3);
Check("plan mentions Sinistral", plan.Steps.Any(s => s.Title.Contains("Sinistral")));
Check("plan mentions Dextral", plan.Steps.Any(s => s.Title.Contains("Dextral")));
// expected: each 1/0.1=10 attempts *15 =150, total 300
Check("expected cost 300", Math.Abs(plan.TotalExpectedChaos - 300) < 0.01);
Check("fail branches present", plan.Steps.All(s => s.FailBranch.Length > 0));

// 4. Full prefix -> annul step
var plan2 = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 5 },
    new List<(CraftTarget, double)> { (CraftTarget.From(Catalog.Targets[0]), 10) }, prices);
Check("annul step when full", plan2.Steps.Any(s => s.Title.Contains("騰位")));

// 5. Normal -> transmutation first
var plan3 = Planner.Build(new CraftState { Rarity = "Normal", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 0 }, targets, prices);
Check("normal starts transmutation", plan3.Steps[0].Title.Contains("Transmutation"));

// 6. Corrupted warning
var plan4 = Planner.Build(new CraftState { Rarity = "Rare", Corrupted = true }, targets, prices);
Check("corrupted warning", plan4.Warnings.Any(w => w.Contains("汙染")));

// 7. Simulation sanity: p=10%, per attempt 15 -> mean ~150
var (median, p90, mean) = Planner.SimulateCost(
    new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3 },
    new List<(CraftTarget, double)> { (CraftTarget.From(Catalog.Targets[0]), 10) }, prices);
Check("sim mean ~150", mean is > 130 and < 170);
Check("sim p90 > median", p90 > median);

// 8. Verdict warning triggers
Check("verdict warn", Planner.CompareVerdict(300, 200).Contains("唔好做"));
Check("verdict ok", Planner.CompareVerdict(100, 200).Contains("可以做"));
Check("verdict no price", Planner.CompareVerdict(100, null).Contains("未查到"));

// 9. Currency conversion
var p2 = new CurrencyPrices { DivineInChaos = 200, ExaltedInChaos = 2 };
Check("chaos convert", TradeChecker.ToChaos(new Listing("x", 15, "chaos", "", "", ""), p2) == 15);
Check("divine convert", TradeChecker.ToChaos(new Listing("x", 1, "divine", "", "", ""), p2) == 200);
Check("unknown currency null", TradeChecker.ToChaos(new Listing("x", 1, "mirror", "", "", ""), p2) is null);
Check("no rate null", TradeChecker.ToChaos(new Listing("x", 1, "divine", "", "", ""), new CurrencyPrices()) is null);

// 10. Lam's gloves (2026-12-28 screenshot, TC): accuracy prefix, +2 melee/AS/armour-applies suffixes
string gloves = """
物品類別: 手套
稀有度: 稀有
遺忘 護指套
泰坦長手套
--------
護甲值: 137
--------
需求: 等級 54, 67 力量
--------
{ 固有 Modifier }
+18% 閃電抗性
{ 前綴 Modifier (階級: 4) }
+218 命中值
{ 後綴 Modifier (階級: 1) }
全部近戰技能的等級 +2
{ 後綴 Modifier (階級: 1) }
增加 15% 攻擊速度
{ 後綴 Modifier (階級: 1) }
+43% 的護甲值也會套用至元素傷害
""";
var g = ItemParser.Parse(gloves);
Check("gloves name", g.Name == "遺忘 護指套");
Check("gloves base", g.Base == "泰坦長手套");
Check("gloves prefix 1 (accuracy)", g.PrefixCount == 1);
Check("gloves suffix 3 (full)", g.SuffixCount == 3);
var (gMaxP, gMaxS) = g.SlotCaps();
Check("gloves open prefix 2", gMaxP - g.PrefixCount == 2);
Check("gloves open suffix 0", gMaxS - g.SuffixCount == 0);
Check("gloves armour property not a mod", g.Mods.Count == 5);
Check("gloves has +melee", Catalog.ItemHas(g, Catalog.Targets.First(t => t.Name.Contains("+近戰"))));
Check("gloves has attack speed", Catalog.ItemHas(g, Catalog.Targets.First(t => t.Name.Contains("攻擊速度"))));
Check("gloves no life yet", !Catalog.ItemHas(g, Catalog.Targets[0]));
// TC keyword variants for prefix targets
var tcFlat = ItemParser.Parse("物品類別: 手套\n稀有度: 稀有\n測試\n泰坦長手套\n--------\n{ 前綴 Modifier (階級: 2) }\n附加 8 至 14 物理傷害至攻擊\n{ 前綴 Modifier (階級: 2) }\n增加 60% 護甲值\n");
Check("tc flat phys detected", Catalog.ItemHas(tcFlat, Catalog.Targets.First(t => t.Name.Contains("Flat 物理"))));
Check("tc %armour detected", Catalog.ItemHas(tcFlat, Catalog.Targets.First(t => t.Name.Contains("% 護甲"))));
// Plan for gloves: life + flat phys into 2 open prefixes; suffix full -> NO Sinistral needed (v1.5)
var gTargets = new List<(CraftTarget, double)>
{
    (CraftTarget.From(Catalog.Targets[0]), 14),
    (CraftTarget.From(Catalog.Targets.First(t => t.Name.Contains("Flat 物理"))), 12),
};
var gPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 0, TotalMods = 4 }, gTargets, prices);
Check("gloves plan no annul needed", !gPlan.Steps.Any(s => s.Title.Contains("騰位")));
Check("gloves plan no Sinistral (suffix full)", !gPlan.Steps.Any(s => s.Title.Contains("Sinistral")));


// --- GitHub 自動更新邏輯 ---
Check("update newer patch", UpdateLogic.IsNewer("1.2.1", "1.2.0"));
Check("update same not newer", !UpdateLogic.IsNewer("1.2.0", "1.2.0"));
Check("update older not newer", !UpdateLogic.IsNewer("1.1.9", "1.2.0"));
Check("update minor beats patch", UpdateLogic.IsNewer("1.3.0", "1.2.9"));
Check("update v prefix", UpdateLogic.IsNewer("v2.0", "1.9.9"));
Check("update short version", UpdateLogic.CompareVersions("1.2", "1.2.0") == 0);
var manifest = UpdateLogic.ParseManifest("{\"name\":\"x\",\"version\":\"9.9.9\",\"downloadUrl\":\"https://github.com/a/b/releases/download/x-v9.9.9/x.zip\",\"sha256\":\"" + new string('a', 64) + "\",\"notes\":\"n\",\"date\":\"2026-12-29\"}");
Check("manifest parse ok", manifest != null && manifest.Version == "9.9.9" && manifest.Sha256.Length == 64);
Check("manifest bad json null", UpdateLogic.ParseManifest("not json") == null);
Check("manifest non-github url rejected", UpdateLogic.ParseManifest("{\"version\":\"1.0\",\"downloadUrl\":\"https://evil.example/x.zip\"}") == null);
Check("manifest missing version rejected", UpdateLogic.ParseManifest("{\"downloadUrl\":\"https://github.com/a/b.zip\"}") == null);
var data = System.Text.Encoding.UTF8.GetBytes("hello update");
Check("sha256 verify ok", UpdateLogic.VerifySha256(data, UpdateLogic.Sha256Hex(data)));
Check("sha256 verify uppercase ok", UpdateLogic.VerifySha256(data, UpdateLogic.Sha256Hex(data).ToUpperInvariant()));
Check("sha256 tampered rejected", !UpdateLogic.VerifySha256(data, new string('0', 64)));
Check("sha256 empty rejected", !UpdateLogic.VerifySha256(data, ""));


// --- v1.3: affix db filtering by type + ilvl (Lam gloves, ilvl 82) ---
Check("affix db loaded", AffixDb.Classes.Count >= 30);
var gloves82 = ItemParser.Parse(gloves.Replace("需求: 等級 54, 67 力量", "需求: 等級 54, 67 力量\n--------\n物品等級: 82"));
Check("gloves ilvl parsed", gloves82.ItemLevel == 82);
Check("gloves req str", gloves82.ReqStr == 67);
Check("gloves class key", AffixDb.ClassKeyFor(gloves82) == "gloves_str");
var opts = AffixDb.OptionsFor("gloves_str", 82, gloves82);
Check("gloves options nonempty", opts.Count >= 20);
Check("options only prefix/suffix", opts.All(o => o.Family.Gen is "prefix" or "suffix"));
Check("best tier ilvl <= 82", opts.All(o => o.BestTier.Ilvl <= 82));
Check("life family present", opts.Any(o => o.Family.Family.Contains("Life")));
Check("prob from weights", opts.Any(o => o.ProbPct is > 0 and < 100));
var optsLow = AffixDb.OptionsFor("gloves_str", 20, null);
Check("low ilvl fewer tiers", optsLow.All(o => o.BestTier.Ilvl <= 20));
Check("low ilvl best tier worse or equal",
    optsLow.Where(o => opts.Any(x => x.Family.Family == o.Family.Family))
           .All(o => o.BestTier.Tier >= opts.First(x => x.Family.Family == o.Family.Family).BestTier.Tier));
Check("unknown class empty", AffixDb.OptionsFor("nope", 82, null).Count == 0);
// plan steps carry material ids for icons
Check("plan material ids exalted", gPlan.Steps.Any(s2 => s2.MaterialId == "exalted"));
// planner total includes base steps
var pBase = new CurrencyPrices { Transmutation = 1, Augmentation = 2, Regal = 3, Exalted = 10, OmenSinistral = 5 };
var planBase = Planner.Build(new CraftState { Rarity = "Normal", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 0 },
    new List<(CraftTarget, double)> { (CraftTarget.From(Catalog.Targets[0]), 100) }, pBase);
Check("total includes trans/aug/regal", Math.Abs(planBase.TotalExpectedChaos - (1 + 2 + 3 + 15)) < 0.01);
// material price aggregation (pure)
var chaosMap = MaterialPrices.ToChaosMap(new[] { ("exalted", 0.002714), ("omen-of-sinistral-exaltation", 0.06722), ("divine", 1.0) }, 19.43);
Check("material exalted chaos", Math.Abs(chaosMap["exalted"] - 0.002714 * 19.43) < 0.0001);
Check("material omen chaos", Math.Abs(chaosMap["omen-sinistral"] - 0.06722 * 19.43) < 0.001);
Check("material bad rate empty", MaterialPrices.ToChaosMap(new[] { ("exalted", 1.0) }, 0).Count == 0);

// --- v2.0: game icons embedded + catalog (34 -> 56 real PNGs) ---
Check("icon catalog 56 materials", MaterialCatalog.All.Length == 56);
Check("all icons embedded", MaterialCatalog.All.All(m => MaterialCatalog.HasIcon(m.Id)));
Check("all catalog items have metadata", MaterialCatalog.All.All(m => m.NameEn.Length > 0 && m.Category.Length > 0 && m.Mechanics.Length > 0));
Check("icon png signature", MaterialCatalog.IconBytes("exalted") is { Length: > 100 } b && b[0] == 0x89 && b[1] == (byte)'P');
Check("related ids exist", MaterialCatalog.All.All(m => m.Related.All(r => MaterialCatalog.Find(r) != null)));
Check("plan step materials have icons", gPlan.Steps.All(st => MaterialCatalog.HasIcon(st.MaterialId)));
Check("omen label", MaterialCatalog.Label("omen-sinistral").Contains("左旋"));
Check("unknown material no icon", !MaterialCatalog.HasIcon("nope"));


// --- v1.5: Omen only when BOTH sides open (Lam bug report) ---
var pfx = CraftTarget.From(Catalog.Targets.First(x => x.Name.Contains("% 物理")));
var sfx = CraftTarget.From(Catalog.Targets.First(x => x.Name.Contains("+近戰")));
// Greatsword demo: 2 prefix targets fill prefixes (openP2/openS1), then suffix target -> no Dextral
var demoPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3 },
    new List<(CraftTarget, double)> { (pfx, 6), (pfx, 6), (sfx, 4) },
    new CurrencyPrices { Exalted = 0.05, OmenSinistral = 1.30, OmenDextral = 0.73 });
Check("demo first prefixes use Sinistral", demoPlan.Steps.Count(s3 => s3.MaterialId == "omen-sinistral") == 2);
Check("demo suffix no Dextral (prefix full)", !demoPlan.Steps.Any(s3 => s3.MaterialId == "omen-dextral" || s3.Title.Contains("Dextral")));
Check("demo suffix plain exalted", demoPlan.Steps.Any(s3 => s3.MaterialId == "exalted" && s3.Title.Contains("唔使 Omen")));
// expected: 2*(1/0.06*1.35) + 25*0.05 = 45 + 1.25 = 46.25 (old buggy: +25*0.78=64.5)
Check("demo expected cost 46.25", Math.Abs(demoPlan.TotalExpectedChaos - 46.25) < 0.01);
// suffix full -> prefix target no Sinistral
var sufFull = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 10) }, prices);
Check("suffix full no Sinistral", !sufFull.Steps.Any(s3 => s3.Title.Contains("Sinistral")));
Check("suffix full cost exalted only", Math.Abs(sufFull.TotalExpectedChaos - 100) < 0.01);
// prefix full -> suffix target no Dextral
var preFull = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 5 },
    new List<(CraftTarget, double)> { (sfx, 10) }, prices);
Check("prefix full no Dextral", !preFull.Steps.Any(s3 => s3.Title.Contains("Dextral")));
Check("prefix full cost exalted only", Math.Abs(preFull.TotalExpectedChaos - 100) < 0.01);
// both sides open -> Omen needed
var bothOpen = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 2, TotalMods = 2 },
    new List<(CraftTarget, double)> { (pfx, 10), (sfx, 10) }, prices);
Check("both open uses Sinistral", bothOpen.Steps.Any(s3 => s3.MaterialId == "omen-sinistral"));
Check("both open uses Dextral", bothOpen.Steps.Any(s3 => s3.MaterialId == "omen-dextral"));
// simulation: suffix full -> per attempt exalted only, mean ~100 not 150
var (_, _, meanNoOmen) = Planner.SimulateCost(
    new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 0, TotalMods = 4 },
    new List<(CraftTarget, double)> { (CraftTarget.From(Catalog.Targets[0]), 10) }, prices);
Check("sim no omen mean ~100", meanNoOmen is > 85 and < 115);

// v1.6 audit fixes (Mobalytics part1 + poe2wiki cross-check)
var uniq = Planner.Build(new CraftState { Rarity = "Unique", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 6 },
    new List<(CraftTarget, double)> { (pfx, 10) }, prices);
Check("unique blocked no steps", uniq.Steps.Count == 0 && uniq.Warnings.Any(w => w.Contains("Unique")));
var norm = Planner.Build(new CraftState { Rarity = "Normal", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 0 },
    new List<(CraftTarget, double)> { (pfx, 10) }, prices);
Check("transmutation no reroll advice", norm.Steps[0].Detail.Contains("唔可以重洗") && !norm.Steps[0].FailBranch.Contains("再用蛻變石"));
Check("transmutation floors 44/70", norm.Steps[0].Detail.Contains("44/70"));
var magicFull = Planner.Build(new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 2 },
    new List<(CraftTarget, double)> { (pfx, 10) }, prices);
Check("magic 2 mods no augmentation step", !magicFull.Steps.Any(s3 => s3.MaterialId == "augmentation"));
var magicOne = Planner.Build(new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 1 },
    new List<(CraftTarget, double)> { (pfx, 10) }, prices);
Check("magic 1 mod has augmentation", magicOne.Steps.Any(s3 => s3.MaterialId == "augmentation"));
Check("essence single-mod limit noted", magicOne.Steps.Any(s3 => s3.Detail.Contains("只可以有一條 Essence")));
Check("divine tier cap noted", magicOne.Steps.Any(s3 => s3.Detail.Contains("唔會升 Tier")));
Check("exalt cost lower-bound noted", magicOne.Steps.Any(s3 => s3.Detail.Contains("預期成本係下限")));

// --- v1.7: cost honesty (Essence/Bone pricing, lower-bound labels, price source) ---
// Essence alternative priced from Essence price, total still counts Regal path
var pEss = new CurrencyPrices { Augmentation = 1, Regal = 3, Essence = 7, Exalted = 10 };
var essPlan = Planner.Build(new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 1 },
    new List<(CraftTarget, double)> { (pfx, 100) }, pEss);
var regalStep = essPlan.Steps.First(s3 => s3.MaterialId == "regal");
Check("essence cost from essence price", regalStep.Detail.Contains("Essence 價約 7"));
Check("essence representative labelled", regalStep.Detail.Contains("Greater Essence of the Body"));
Check("total counts regal not essence", Math.Abs(essPlan.TotalExpectedChaos - (1 + 3 + 10)) < 0.01);
// Essence price unknown -> 未計, never Regal price in disguise
var pNoEss = new CurrencyPrices { Augmentation = 1, Regal = 3, Essence = 0, Exalted = 10 };
var noEssPlan = Planner.Build(new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 1 },
    new List<(CraftTarget, double)> { (pfx, 100) }, pNoEss);
Check("essence unknown marked uncounted", noEssPlan.Steps.First(s3 => s3.MaterialId == "regal").Detail.Contains("Essence 價未計"));
Check("essence unknown not regal price", noEssPlan.Steps.First(s3 => s3.MaterialId == "regal").Detail.Contains("唔好當 Regal 價"));
// Bone prices in desecrated step (Preserved, per type), optional -> excluded from total
var pBone = new CurrencyPrices { Exalted = 10, BoneRib = 2, BoneJawbone = 4, BoneCollarbone = 6 };
var bonePlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 100) }, pBone);
var boneStep = bonePlan.Steps.First(s3 => s3.MaterialId == "desecrated");
Check("bone step cost is rib price", Math.Abs(boneStep.ExpectedCostChaos - 2) < 0.01);
Check("bone prices per type listed", boneStep.Detail.Contains("肋骨 Rib（防具）約 2") && boneStep.Detail.Contains("顎骨 Jawbone（武器）約 4") && boneStep.Detail.Contains("鎖骨 Collarbone（飾物）約 6"));
Check("bone optional excluded from total", Math.Abs(bonePlan.TotalExpectedChaos - 10) < 0.01 && boneStep.Detail.Contains("未計入總預期成本"));
// Bone price unknown -> 未計, step cost 0 (not silently free)
var noBonePlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 100) }, new CurrencyPrices { Exalted = 10 });
var noBoneStep = noBonePlan.Steps.First(s3 => s3.MaterialId == "desecrated");
Check("bone unknown marked uncounted", noBoneStep.Detail.Contains("Bone 成本未計") && noBoneStep.ExpectedCostChaos == 0);
// Lower-bound disclaimer covers rescue + Gold fee + spread; verdict carries it
Check("disclaimer lower bound", Planner.CostDisclaimer.Contains("下限估計"));
Check("disclaimer rescue uncounted", Planner.CostDisclaimer.Contains("滿位救援") && Planner.CostDisclaimer.Contains("重做底材"));
Check("disclaimer gold fee uncounted", Planner.CostDisclaimer.Contains("Gold fee"));
Check("disclaimer spread uncounted", Planner.CostDisclaimer.Contains("spread"));
Check("verdict warn lower bound", Planner.CompareVerdict(300, 200).Contains("下限估計") && Planner.CompareVerdict(300, 200).Contains("Gold fee"));
Check("verdict ok lower bound", Planner.CompareVerdict(100, 200).Contains("下限估計"));
// Material price map: bones from Abyss preserved-*, essence still greater body
var boneMap = MaterialPrices.ToChaosMap(new[] { ("preserved-rib", 0.1), ("preserved-jawbone", 0.2), ("preserved-collarbone", 0.3), ("greater-essence-of-the-body", 0.05) }, 20);
Check("bone rib chaos map", Math.Abs(boneMap["bone-rib"] - 2) < 0.0001);
Check("bone jawbone chaos map", Math.Abs(boneMap["bone-jawbone"] - 4) < 0.0001);
Check("bone collarbone chaos map", Math.Abs(boneMap["bone-collarbone"] - 6) < 0.0001);
Check("essence chaos map", Math.Abs(boneMap["essence"] - 1) < 0.0001);
Check("bone map abyss category", MaterialPrices.Map.Where(m => m.Id.StartsWith("bone-")).All(m => m.Category == "Abyss"));
// Price source note: poe.ninja single reference price, not instant buy, spread/Gold excluded
Check("price source poe.ninja", MaterialPrices.PriceSourceNote.Contains("poe.ninja"));
Check("price source not instant buy", MaterialPrices.PriceSourceNote.Contains("唔係即時買入價"));
Check("price source spread gold noted", MaterialPrices.PriceSourceNote.Contains("spread") && MaterialPrices.PriceSourceNote.Contains("Gold fee"));


// --- v1.8: failure branches as structured icon cards (Lam: 失敗分支做埋圖) ---
var pFail = new CurrencyPrices { Transmutation = 0.01, Augmentation = 0.01, Regal = 0.05, Exalted = 0.05,
    OmenSinistral = 1.30, OmenDextral = 0.73, Annulment = 7.6, Chaos = 1, OmenWhittling = 110, Divine = 19.16, Essence = 0.1, BoneRib = 0.1 };
var failPlan = Planner.Build(new CraftState { Rarity = "Normal", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 0 },
    new List<(CraftTarget, double)> { (pfx, 6), (pfx, 6), (sfx, 4) }, pFail);
Check("every step has fail options", failPlan.Steps.All(st => st.FailOptions.Count >= 2));
Check("fail option icons exist", failPlan.Steps.SelectMany(st => st.FailOptions)
    .All(fo => fo.MaterialIds.All(mid => MaterialCatalog.HasIcon(mid))));
Check("fail option glyph or icons", failPlan.Steps.SelectMany(st => st.FailOptions)
    .All(fo => fo.MaterialIds.Length > 0 || fo.Glyph.Length > 0));
Check("transmutation fail restart", failPlan.Steps[0].FailOptions.Any(fo => fo.Kind == FailKind.Restart));
Check("transmutation fail danger rescue", failPlan.Steps[0].FailOptions.Any(fo => fo.Kind == FailKind.Danger && fo.Symbol == "✗"));
var exaltStep = failPlan.Steps.First(st => st.MaterialId == "omen-sinistral");
Check("exalt fail prob 94", exaltStep.FailProbPct is 94);
Check("exalt fail retry icons", exaltStep.FailOptions.Any(fo => fo.Kind == FailKind.Retry
    && fo.MaterialIds.Contains("exalted") && fo.MaterialIds.Contains("omen-sinistral")));
Check("exalt fail rescue annul omen side", exaltStep.FailOptions.Any(fo => fo.Kind == FailKind.Rescue
    && fo.MaterialIds.Contains("omen-sinistral-annulment")));
Check("exalt fail danger chaos whittling", exaltStep.FailOptions.Any(fo => fo.Kind == FailKind.Danger
    && fo.MaterialIds.Contains("chaos") && fo.MaterialIds.Contains("omen-whittling")
    && fo.CostChaos is > 100));
Check("exalt fail stoploss glyph", exaltStep.FailOptions.Any(fo => fo.Kind == FailKind.StopLoss && fo.Glyph == "賣"));
var suffixStep = failPlan.Steps.First(st => st.Title.Contains("+近戰") && st.MaterialId == "exalted");
Check("suffix fail rescue dextral annul", suffixStep.FailOptions.Any(fo => fo.Kind == FailKind.Rescue
    && fo.MaterialIds.Contains("omen-dextral-annulment")));
Check("suffix fail prob 96", suffixStep.FailProbPct is 96);
Check("desecrated fail options", failPlan.Steps.First(st => st.MaterialId == "desecrated")
    .FailOptions.Any(fo => fo.MaterialIds.Contains("omen-light")));
Check("divine fail accept", failPlan.Steps.First(st => st.MaterialId == "divine")
    .FailOptions.Any(fo => fo.Kind == FailKind.Accept));
Check("fail kinds labelled", Enum.GetValues<FailKind>().All(k =>
    new FailOption(k, "t", "d", Array.Empty<string>()).KindLabel.Length > 0
    && new FailOption(k, "t", "d", Array.Empty<string>()).Symbol.Length > 0));
// annul騰位 step fail prob + danger re-annul
var annulPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 10) }, pFail);
var annulStep = annulPlan.Steps.First(st => st.MaterialId == "annulment");
Check("annul fail prob 80", annulStep.FailProbPct is 80);
Check("annul fail danger re-annul", annulStep.FailOptions.Any(fo => fo.Kind == FailKind.Danger));
// unknown prices -> fail cost null (未計), never invented
var noPricePlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 10) }, new CurrencyPrices());
Check("fail cost unknown null", noPricePlan.Steps.First(st => st.MaterialId == "exalted")
    .FailOptions.All(fo => fo.CostChaos is null));


// --- v1.8b: success rates (single / cumulative joint / overall) ---
// Greatsword demo: 6% x 6% x 4% joint = 0.0144%
var ratePlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3 },
    new List<(CraftTarget, double)> { (pfx, 6), (pfx, 6), (sfx, 4) }, pFail);
var rateSteps = ratePlan.Steps.Where(st => st.CumulativeSuccessPct is not null).ToList();
Check("cumulative step1 6%", Math.Abs(rateSteps[0].CumulativeSuccessPct!.Value - 6) < 1e-9);
Check("cumulative step2 0.36%", Math.Abs(rateSteps[1].CumulativeSuccessPct!.Value - 0.36) < 1e-9);
Check("cumulative step3 0.0144%", Math.Abs(rateSteps[2].CumulativeSuccessPct!.Value - 0.0144) < 1e-9);
Check("overall joint 0.0144%", ratePlan.OverallSuccessPct is { } ov && Math.Abs(ov - 0.0144) < 1e-9);
Check("overall note source labelled", ratePlan.OverallSuccessNote.Contains("poe2db") && ratePlan.OverallSuccessNote.Contains("估計值"));
Check("format pct tiny", Planner.FormatPct(0.0144) == "0.0144%");
Check("format pct normal", Planner.FormatPct(94) == "94%");
Check("format pct mid", Planner.FormatPct(0.36) == "0.36%");
// annul騰位 counts into joint: annul 20% then exalt 10% -> 2%
Check("annul joint 2%", annulPlan.OverallSuccessPct is { } aov && Math.Abs(aov - 2) < 1e-9);
// no modelled targets -> overall null
var noTargetPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 4 },
    new List<(CraftTarget, double)>(), pFail);
Check("no targets overall null", noTargetPlan.OverallSuccessPct is null);
// single target overall = its prob
var singlePlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 25) }, pFail);
Check("single overall 25%", singlePlan.OverallSuccessPct is 25);

// --- v1.9: 互動逐步實作（左右同步）Greatsword 逐步模擬 ---
// 起點：稀有 Greatsword，前綴空2後綴空1，目標 +%物攻6% / flat物攻6% / +melee4%
var flatPfx = CraftTarget.From(Catalog.Targets.First(x => x.Name.Contains("Flat 物理")));
var sess = new CraftSession("Rare", 2, 1,
    new[] { new SessionMod("Prefix", "+218 命中值", 4), new SessionMod("Suffix", "+30% 火焰抗性", 3), new SessionMod("Suffix", "+25 力量", 2) },
    new[] { (pfx, 6.0), (flatPfx, 6.0), (sfx, 4.0) });
var sessPrices = new CurrencyPrices { Exalted = 0.05, OmenSinistral = 1.30, OmenDextral = 0.73, Annulment = 7.6 };
var plan0 = sess.CurrentPlan(sessPrices);
Check("v19 initial overall 0.0144%", plan0.OverallSuccessPct is { } o0 && Math.Abs(o0 - 0.0144) < 1e-9);
Check("v19 initial current step sinistral", sess.CurrentStep(sessPrices)?.MaterialId == "omen-sinistral");
// 第一步出目標前綴 +%物攻
Check("v19 step1 apply ok", sess.ApplyResult("Prefix", "物理傷害提高 160%", 2, "", "崇高+左旋") is null);
Check("v19 step1 target done", sess.Targets[0].Done && !sess.Targets[1].Done);
Check("v19 step1 open prefix 1", sess.OpenPrefix == 1 && sess.PrefixCount == 2);
var plan1 = sess.CurrentPlan(sessPrices);
Check("v19 step1 remaining overall 0.24%", plan1.OverallSuccessPct is { } o1 && Math.Abs(o1 - 0.24) < 1e-9);
Check("v19 step1 next still flat sinistral", sess.CurrentStep(sessPrices)?.Title.Contains("Flat 物理") == true
    && sess.CurrentStep(sessPrices)?.MaterialId == "omen-sinistral");
Check("v19 step1 log hit", sess.Log.Count == 1 && sess.Log[0].HitTarget);
// 第二步出垃圾詞填滿前綴 -> flat 目標要先騰位（annul），成功率跟住變
Check("v19 step2 junk apply ok", sess.ApplyResult("Prefix", "+40 最大魔力", 3, "", "崇高+左旋") is null);
Check("v19 step2 prefix full", sess.OpenPrefix == 0 && sess.PrefixCount == 3);
Check("v19 step2 flat not done", !sess.Targets[1].Done && sess.Log[1].HitTarget == false);
var plan2b = sess.CurrentPlan(sessPrices);
Check("v19 step2 plan annul first", sess.CurrentStep(sessPrices)?.MaterialId == "annulment");
Check("v19 step2 overall annul joint", plan2b.OverallSuccessPct is { } o2 && o2 < 0.24 && o2 > 0);
// 填唔入滿咗嘅邊：拒絕，狀態唔變
int logBefore = sess.Log.Count;
Check("v19 full side rejected", sess.ApplyResult("Prefix", "物理傷害提高 100%") is not null
    && sess.Log.Count == logBefore && sess.PrefixCount == 3);
// 復原一步 -> 返去垃圾詞之前
Check("v19 undo ok", sess.Undo() && sess.OpenPrefix == 1 && sess.Log.Count == 1);
Check("v19 undo plan back to flat", sess.CurrentStep(sessPrices)?.MaterialId == "omen-sinistral");
// 改做第二步出 flat 目標 -> 前綴滿，+melee 唔使右旋
Check("v19 step2b flat ok", sess.ApplyResult("Prefix", "附加 40 至 70 物理傷害至攻擊", 1, "", "崇高+左旋") is null);
Check("v19 step2b flat done", sess.Targets[1].Done);
Check("v19 suffix no dextral omen", sess.CurrentStep(sessPrices)?.MaterialId == "exalted"
    && sess.CurrentStep(sessPrices)?.Title.Contains("唔使 Omen") == true);
Check("v19 remaining overall 4%", sess.CurrentPlan(sessPrices).OverallSuccessPct is 4);
// 第三步 +melee 達成 -> 全部完成
Check("v19 step3 melee ok", sess.ApplyResult("Suffix", "全部近戰技能的等級 +4", 2, "", "崇高石") is null);
Check("v19 all targets done", sess.AllTargetsDone && sess.RemainingTargets.Count == 0);
Check("v19 done no current step", sess.CurrentStep(sessPrices) is null);
Check("v19 done overall null", sess.CurrentPlan(sessPrices).OverallSuccessPct is null);
Check("v19 status summary done marks", sess.StatusSummary().Contains("✓") && sess.StatusSummary().Contains("前綴 3/3"));
// 重置 -> 返起點
sess.Reset();
Check("v19 reset state", sess.OpenPrefix == 2 && sess.OpenSuffix == 1 && sess.Log.Count == 0
    && sess.Targets.All(t => !t.Done) && !sess.CanUndo);
// 改目標即時同步：加新目標、改機率，保留已達成
sess.ApplyResult("Prefix", "物理傷害提高 160%", 2);
sess.SyncTargets(new[] { (pfx, 6.0), (flatPfx, 12.0), (sfx, 4.0) });
Check("v19 sync keeps done + new prob", sess.Targets[0].Done && sess.Targets[1].ProbPct == 12);
Check("v19 sync overall recomputed", sess.CurrentPlan(sessPrices).OverallSuccessPct is { } o3 && Math.Abs(o3 - 0.48) < 1e-9);
// 稀有度推進：白->魔法->(增幅)->富豪->稀有
var sess2 = new CraftSession("Normal", 0, 0, null, new[] { (pfx, 6.0) });
Check("v19 normal apply -> magic", sess2.ApplyResult("Prefix", "物理傷害提高 100%", 3) is null
    && sess2.Rarity == "Magic" && sess2.OpenPrefix == 0 && sess2.OpenSuffix == 1);
Check("v19 magic augment stays magic", sess2.ApplyResult("Suffix", "+20% 火焰抗性", 4) is null
    && sess2.Rarity == "Magic" && sess2.OpenSuffix == 0);
Check("v19 magic regal -> rare opens", sess2.ApplyResult("Suffix", "全部近戰技能的等級 +3", 3) is null
    && sess2.Rarity == "Rare" && sess2.OpenPrefix == 2 && sess2.OpenSuffix == 1);
// 貼上更新後裝備同步（解析文字為準，可復原）
var sess3 = new CraftSession("Rare", 2, 1, null, new[] { (pfx, 6.0), (sfx, 4.0) });
string updatedItem = """
物品類別: 雙手劍
稀有度: 稀有
測試大劍
巨劍
--------
物品等級: 80
--------
{ 前綴 Modifier (階級: 2) }
物理傷害提高 160%
{ 前綴 Modifier (階級: 4) }
+218 命中值
{ 後綴 Modifier (階級: 3) }
+30% 火焰抗性
{ 後綴 Modifier (階級: 2) }
+25 力量
""";
Check("v19 paste sync ok", sess3.ApplyParsedItem(ItemParser.Parse(updatedItem)) is null);
Check("v19 paste sync state", sess3.PrefixCount == 2 && sess3.OpenPrefix == 1 && sess3.OpenSuffix == 1);
Check("v19 paste sync target done", sess3.Targets[0].Done && !sess3.Targets[1].Done);
Check("v19 paste sync undo", sess3.Undo() && sess3.PrefixCount == 0 && !sess3.Targets[0].Done);
Check("v19 paste no side info rejected", sess3.ApplyParsedItem(ItemParser.Parse("稀有度: 稀有\n無標記裝")) is not null);
// family 判定（poe2db 下拉揀詞）
var famTarget = new CraftTarget("+(90—109) 最大生命", "Prefix", "", "", "IncreasedLife");
var sess4 = new CraftSession("Rare", 1, 0, null, new[] { (famTarget, 8.0) });
sess4.ApplyResult("Prefix", "+95 最大生命", 2, "IncreasedLife");
Check("v19 family match done", sess4.Targets[0].Done);
var sess5 = new CraftSession("Rare", 1, 0, null, new[] { (famTarget, 8.0) });
sess5.ApplyResult("Prefix", "+95 最大魔力", 2, "IncreasedMana");
Check("v19 family mismatch not done", !sess5.Targets[0].Done);
// FromItem 建立 session
var sess6 = CraftSession.FromItem(gloves82, new[] { (CraftTarget.From(Catalog.Targets[0]), 14.0) });
Check("v19 from item gloves state", sess6.OpenPrefix == 2 && sess6.OpenSuffix == 0 && sess6.PrefixCount == 1);

// --- v1.10: 成功率按真詞綴池計（Lam：詞綴唔會重覆、前後綴池分開）---
// Greatsword ilvl80：前綴池 8 family、後綴池 19 family（poe2db 冇權重，等 family 估計）
var gsPfx = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent",
    Array.Empty<string>(), 2, 1, lockToTargetSide: true);
Check("v110 sword prefix pool 8", gsPfx is { PoolFamilies: 8, Denominator: 8, Numerator: 1 });
Check("v110 sword %phys 1/8", gsPfx is not null && Math.Abs(gsPfx.ProbPct - 12.5) < 1e-9);
Check("v110 sword equal-family labelled", gsPfx is not null && !gsPfx.WeightsAvailable
    && gsPfx.Detail.Contains("等機率") && gsPfx.BestTierProbPct is null);
Check("v110 sword best tier T2 ilvl80", gsPfx?.BestTierLabel.Contains("T2") == true);
// 已有命中前綴 -> 排除，池 7，成功率升
var gsExcl = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent",
    new[] { "IncreasedAccuracy" }, 2, 1, lockToTargetSide: true);
Check("v110 exclusion shrinks pool", gsExcl is { PoolFamilies: 7 } && Math.Abs(gsExcl.ProbPct - 100.0 / 7) < 1e-9);
Check("v110 exclusion listed", gsExcl is not null && gsExcl.ExcludedFamilies.Contains("IncreasedAccuracy"));
// 目標已喺件裝 -> 0%（唔會重覆出）
var gsDup = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent",
    new[] { "LocalPhysicalDamagePercent" }, 2, 1, lockToTargetSide: true);
Check("v110 duplicate target 0%", gsDup is { ProbPct: 0 });
// 冇 Omen 兩邊開 -> 合併池 27 family（唔係五五開揀邊）
var gsCombined = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent",
    Array.Empty<string>(), 2, 1, lockToTargetSide: false);
Check("v110 no-omen combined pool 27", gsCombined is { PoolFamilies: 27 }
    && Math.Abs(gsCombined.ProbPct - 100.0 / 27) < 1e-9);
// 後綴池分開：+melee 1/19；前綴滿唔影響後綴池
var gsSfx = AffixDb.PoolProbability("two_hand_swords", 80, "IncreaseSocketedGemLevel",
    Array.Empty<string>(), 0, 1, lockToTargetSide: false);
Check("v110 suffix pool 19 separate", gsSfx is { PoolFamilies: 19 }
    && Math.Abs(gsSfx.ProbPct - 100.0 / 19) < 1e-9);
// ilvl 過濾：ilvl 17 +melee 最低 Tier ilvl18 -> roll 唔到；ilvl 80 最高 T2（T1 要 81）
Check("v110 ilvl gate blocks family",
    AffixDb.PoolProbability("two_hand_swords", 17, "IncreaseSocketedGemLevel",
        Array.Empty<string>(), 0, 1, false) is null);
Check("v110 ilvl81 unlocks T1",
    AffixDb.PoolProbability("two_hand_swords", 81, "IncreaseSocketedGemLevel",
        Array.Empty<string>(), 0, 1, false)?.BestTierLabel.Contains("T1") == true);
// 最低詞綴等級過濾（Greater 35 / Perfect 50）：權重池分母同分子都縮
var gloveLife = AffixDb.PoolProbability("gloves_str", 82, "IncreasedLife",
    new[] { "IncreasedAccuracy" }, 2, 0, lockToTargetSide: false);
Check("v110 weighted pool denominator", gloveLife is { Denominator: 57500, Numerator: 9000, WeightsAvailable: true });
Check("v110 weighted life prob", gloveLife is not null && Math.Abs(gloveLife.ProbPct - 9000.0 / 57500 * 100) < 1e-9);
Check("v110 weighted best tier prob", gloveLife?.BestTierProbPct is { } bt && Math.Abs(bt - 1000.0 / 57500 * 100) < 1e-9);
var gloveLifePerfect = AffixDb.PoolProbability("gloves_str", 82, "IncreasedLife",
    new[] { "IncreasedAccuracy" }, 2, 0, lockToTargetSide: false, minModLevel: 50);
Check("v110 perfect floor filters tiers", gloveLifePerfect is { Denominator: 17000, Numerator: 2000 }
    && Math.Abs(gloveLifePerfect.ProbPct - 2000.0 / 17000 * 100) < 1e-9);
Check("v110 floor detail noted", gloveLifePerfect?.Detail.Contains("最低詞綴等級 50") == true);
// 認詞：實際出嘅文字 -> family（排除用）
Check("v110 match accuracy text", AffixDb.MatchFamily("two_hand_swords", "Prefix", "+218 命中值") == "IncreasedAccuracy");
Check("v110 match strength text", AffixDb.MatchFamily("two_hand_swords", "Suffix", "+25 力量") == "Strength");
Check("v110 match %phys text", AffixDb.MatchFamily("two_hand_swords", "Prefix", "物理傷害提高 160%") == "LocalPhysicalDamagePercent");
Check("v110 hybrid not plain %phys", AffixDb.MatchFamily("two_hand_swords", "Prefix", "增加 70% 物理傷害 / +160 命中值")
    == "LocalIncreasedPhysicalDamagePercentAndAccuracyRating");
Check("v110 resolve catalog target", AffixDb.ResolveTargetFamily("two_hand_swords", pfx) == "LocalPhysicalDamagePercent"
    && AffixDb.ResolveTargetFamily("two_hand_swords", flatPfx) == "PhysicalDamage"
    && AffixDb.ResolveTargetFamily("two_hand_swords", sfx) == "IncreaseSocketedGemLevel");
// Greatsword 計劃三步重算：起點已有命中前綴+力量後綴（火抗唔喺雙手劍池，認唔到唔排除）
// 步1 %phys：前綴池 8-1=7 -> 14.29%；步2 flat：再排除 %phys -> 6 -> 16.67%；
// 步3 +melee：後綴池 19-1(力量)=18 -> 5.56%；聯合 = 1/7*1/6*1/18
var gsState = new CraftState
{
    Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3,
    ClassKey = "two_hand_swords", ItemLevel = 80,
    PresentFamilies = new() { "IncreasedAccuracy", "Strength" },
};
var gsPlan = Planner.Build(gsState,
    new List<(CraftTarget, double)> { (pfx, 6), (flatPfx, 6), (sfx, 4) }, sessPrices);
var gsSteps = gsPlan.Steps.Where(st => st.CumulativeSuccessPct is not null).ToList();
Check("v110 plan step1 1/7", Math.Abs(gsSteps[0].ProbPct!.Value - 100.0 / 7) < 1e-9);
Check("v110 plan step2 1/6 pool shrinks", Math.Abs(gsSteps[1].ProbPct!.Value - 100.0 / 6) < 1e-9);
Check("v110 plan step3 1/18 suffix", Math.Abs(gsSteps[2].ProbPct!.Value - 100.0 / 18) < 1e-9);
Check("v110 plan fail = 100-success", Math.Abs(gsSteps[0].FailProbPct!.Value - (100 - 100.0 / 7)) < 1e-9);
Check("v110 plan joint product", gsPlan.OverallSuccessPct is { } gsOv
    && Math.Abs(gsOv - 100.0 / 7 / 6 / 18) < 1e-9);
Check("v110 plan prob detail formula", gsSteps[0].ProbDetail.Contains("1 ÷ 池總")
    && gsSteps[0].ProbDetail.Contains("IncreasedAccuracy"));
Check("v110 plan prob short", gsSteps[0].ProbShort.Contains("1÷7"));
Check("v110 plan greater/perfect alt rates", gsSteps[0].ProbDetail.Contains("Greater 崇高石")
    && gsSteps[0].ProbDetail.Contains("Perfect 崇高石"));
// 互動：填垃圾詞 -> 嗰個 family 退出池，下一步成功率升
var gsSess = new CraftSession("Rare", 2, 1,
    new[] { new SessionMod("Prefix", "+218 命中值", 4), new SessionMod("Suffix", "+25 力量", 2) },
    new[] { (pfx, 6.0), (flatPfx, 6.0), (sfx, 4.0) },
    classKey: "two_hand_swords", itemLevel: 80);
Check("v110 session present families", gsSess.PresentFamilies().Contains("IncreasedAccuracy")
    && gsSess.PresentFamilies().Contains("Strength"));
double gsBefore = gsSess.CurrentPlan(sessPrices).Steps.First(st => st.ProbPct is not null).ProbPct!.Value;
Check("v110 session step1 pool prob", Math.Abs(gsBefore - 100.0 / 7) < 1e-9);
// 出垃圾前綴（冰冷傷害 family）填一位：%phys 池 8-2=6 -> 16.67%（升咗），但要先騰位
gsSess.ApplyResult("Prefix", "附加 80 至 120 冰冷傷害", 2, "ColdDamage", "崇高+左旋");
var gsAfterPlan = gsSess.CurrentPlan(sessPrices);
var gsAfterStep = gsAfterPlan.Steps.First(st => st.Title.Contains("% 物理") && st.MaterialId != "annulment");
Check("v110 junk roll raises next rate", Math.Abs(gsAfterStep.ProbPct!.Value - 100.0 / 6) < 1e-9
    && gsAfterStep.ProbDetail.Contains("ColdDamage"));
// 中目標後下一步池再縮：復原垃圾，改出 %phys，flat 池 8-2=6
gsSess.Undo();
gsSess.ApplyResult("Prefix", "物理傷害提高 160%", 2, "LocalPhysicalDamagePercent", "崇高+左旋");
var gsFlatStep = gsSess.CurrentPlan(sessPrices).Steps.First(st => st.ProbPct is not null);
Check("v110 hit shrinks next pool", Math.Abs(gsFlatStep.ProbPct!.Value - 100.0 / 6) < 1e-9);
// 模擬用池機率：平均成本遠低過舊 6% 假設（每步 ~7/6/18 次 vs 16.7/16.7/25 次）
var (_, _, gsMean) = Planner.SimulateCost(gsState,
    new List<(CraftTarget, double)> { (pfx, 6), (flatPfx, 6), (sfx, 4) }, sessPrices);
double gsExpectedMean = 7 * 1.35 + 6 * 1.35 + 18 * 0.05;
Check("v110 sim mean pool-based", Math.Abs(gsMean - gsExpectedMean) / gsExpectedMean < 0.08);
// 冇池數據 -> 手填估計後備，講明
var noPoolPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 0, TotalMods = 5 },
    new List<(CraftTarget, double)> { (pfx, 6) }, sessPrices);
Check("v110 fallback labelled", noPoolPlan.Steps.First(st => st.ProbPct is not null)
    .ProbDetail.Contains("手填估計"));
// OptionsFor 機率都係池計（雙手劍唔再係 null/5%）
var swordOpts = AffixDb.OptionsFor("two_hand_swords", 80, null);
Check("v110 options pool prob sword", swordOpts.All(o => o.ProbPct is not null)
    && Math.Abs(swordOpts.First(o => o.Family.Family == "LocalPhysicalDamagePercent").ProbPct!.Value - 12.5) < 1e-9
    && Math.Abs(swordOpts.First(o => o.Family.Family == "IncreaseSocketedGemLevel").ProbPct!.Value - 100.0 / 19) < 1e-9);


// --- v1.11: 路線比較（褻瀆/重鑄/Essence/同類Omen + 成本守則）---
// 褻瀆三揀一公式：池16 -> 3/16=18.75%；Echoes 1-(1-3/16)^2=33.98%
Check("v111 desecrated 3/N", Math.Abs(RoutePlanner.DesecratedHitPct(16, false) - 18.75) < 1e-9);
Check("v111 desecrated echoes", Math.Abs(RoutePlanner.DesecratedHitPct(16, true)
    - (1 - Math.Pow(1 - 3.0 / 16, 2)) * 100) < 1e-9);
// 三合一：池8抽3 -> 1-(7/8)(6/7)(5/6)=37.5%
Check("v111 reforge bench hit", Math.Abs(RoutePlanner.ReforgeBenchHitPct(8, 3) - 37.5) < 1e-9);

// Greatsword 下一步 %phys 路線（示範價：崇高0.05/左旋1.30 已知舊價，其餘標示範假設價）
var routePrices = new CurrencyPrices
{
    Exalted = 0.05, OmenSinistral = 1.30, OmenDextral = 0.73, Annulment = 7.6,
    GreaterExalted = 0.5, PerfectExalted = 2, OmenHomogenising = 20,
    BoneJawbone = 0.1, OmenNecromancy = 1, OmenEchoes = 5,
    ForgemarkGreater = 1, ForgemarkPerfect = 10, BaseItem = 1,
    Essence = 0.2, PerfectEssence = 30, Fracturing = 50, Chaos = 1, OmenErasure = 2,
};
var gsRouteState = new CraftState
{
    Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3,
    ClassKey = "two_hand_swords", ItemLevel = 80,
    PresentFamilies = new() { "IncreasedAccuracy", "Strength" },
    PrefixMods = 1, SuffixMods = 2,
};
var cmpMax = RoutePlanner.Compare(gsRouteState, pfx, 6, routePrices, RouteMode.MaxChance, cheapestFinishedChaos: 9);
RouteOption R(RouteComparison c, string id) => c.Routes.First(r => r.Id == id);
Check("v111 exalt+omen 1/7", Math.Abs(R(cmpMax, "exalt-omen").SuccessPct!.Value - 100.0 / 7) < 1e-9);
Check("v111 exalt plain combined pool", R(cmpMax, "exalt-plain").SuccessPct < R(cmpMax, "exalt-omen").SuccessPct);
Check("v111 homogenising narrows pool", R(cmpMax, "exalt-homogenising").SuccessPct > R(cmpMax, "exalt-omen").SuccessPct);
Check("v111 desecrated pool 7+9=16", Math.Abs(R(cmpMax, "desecrated").SuccessPct!.Value - 18.75) < 1e-9);
Check("v111 desecrated echoes highest non-restart", R(cmpMax, "desecrated-echoes").SuccessPct
    == cmpMax.Routes.Where(r => r.SuccessPct is not null && !r.IsRestart).Max(r => r.SuccessPct));
Check("v111 reforge bench restart not recommended", R(cmpMax, "reforge-bench").IsRestart
    && !ReferenceEquals(cmpMax.Recommended, R(cmpMax, "reforge-bench")));
// 成本守則：Homogenising 示範價20 -> 每1%成本遠超最抵5倍 -> 太貴唔推薦
Check("v111 homogenising too expensive", R(cmpMax, "exalt-homogenising").TooExpensive
    && R(cmpMax, "exalt-homogenising").CostNote.Contains("太貴，唔建議用"));
// Echoes 預期成本 (0.1+1+5)/33.98% = 17.9c > 成品9c -> 標記太貴；
// v2.0 Round 2 A1 拍板：MaxChance 仍推真正最高成功率（desecrated-echoes），同時警告超標並提供 BestValueAlternative（唔超標最抵路線，如 exalt-plain）！
Check("v111 echoes too expensive vs finished", R(cmpMax, "desecrated-echoes").TooExpensive
    && R(cmpMax, "desecrated-echoes").CostNote.Contains("貴過成品價"));
Check("v20 max mode picks true max with warning and alt", cmpMax.Recommended is not null
    && cmpMax.Recommended.Id == "desecrated-echoes"
    && cmpMax.Recommended.TooExpensive
    && cmpMax.Summary.Contains("警告")
    && cmpMax.BestValueAlternative is not null
    && !cmpMax.BestValueAlternative.TooExpensive
    && cmpMax.BestValueAlternative.IsBestValue);
// 成本優先：排除太貴路線，揀最抵（唔超標）
var cmpCost = RoutePlanner.Compare(gsRouteState, pfx, 6, routePrices, RouteMode.CostFirst, cheapestFinishedChaos: 9);
Check("v111 cost mode different pick", cmpCost.Recommended is not null
    && !cmpCost.Recommended.TooExpensive
    && cmpCost.Recommended.Id != cmpMax.Recommended!.Id
    && cmpCost.Recommended.IsBestValue);
Check("v111 every route has cost note", cmpMax.Routes.All(r => r.CostNote.Contains("備注")));
// 全部太貴：MaxChance 仍回最高機率並警告買成品；CostFirst 回 null 建議買成品
var allExpMax = RoutePlanner.Rank(new List<RouteOption>
{
    new("a", "A", Array.Empty<string>(), 10, 100, "", ""),
    new("b", "B", Array.Empty<string>(), 20, 1000, "", ""),
}, RouteMode.MaxChance, cheapestFinishedChaos: 50);
Check("v20 all too expensive max mode warns buy finished", allExpMax.Recommended?.Id == "b"
    && allExpMax.Recommended.TooExpensive
    && allExpMax.BestValueAlternative is null
    && allExpMax.Summary.Contains("買成品"));
var allExpCost = RoutePlanner.Rank(new List<RouteOption>
{
    new("a", "A", Array.Empty<string>(), 10, 100, "", ""),
    new("b", "B", Array.Empty<string>(), 20, 1000, "", ""),
}, RouteMode.CostFirst, cheapestFinishedChaos: 50);
Check("v20 all too expensive cost mode no pick", allExpCost.Recommended is null
    && allExpCost.Summary.Contains("買成品"));
// Essence 保底100%：魔法裝 flat 物理 Greater Abrasion
var magicState = new CraftState
{
    Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 2,
    ClassKey = "two_hand_swords", ItemLevel = 80,
    PresentFamilies = new() { "LocalPhysicalDamagePercent", "Strength" },
    PrefixMods = 1, SuffixMods = 1,
};
var cmpEss = RoutePlanner.Compare(magicState, flatPfx, 6, routePrices, RouteMode.MaxChance);
Check("v111 essence guaranteed 100", R(cmpEss, "essence-greater").SuccessPct == 100
    && cmpEss.Recommended?.Id == "essence-greater");
// Perfect Battle 係替代詞（+Attack 唔係 +Melee）要講明
var cmpMelee = RoutePlanner.Compare(gsRouteState, sfx, 4, routePrices, RouteMode.MaxChance, 9);
Check("v111 perfect battle labelled substitute", R(cmpMelee, "essence-perfect").Detail.Contains("替代詞"));
// Fracturing：4條可破裂先出現，鎖中指定 1/4；3條唔出現
var fracState = new CraftState
{
    Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 4,
    ClassKey = "two_hand_swords", ItemLevel = 80,
    PresentFamilies = new() { "IncreasedAccuracy", "Strength" }, PrefixMods = 2, SuffixMods = 2,
};
var cmpFrac = RoutePlanner.Compare(fracState, pfx, 6, routePrices, RouteMode.MaxChance, 9);
Check("v111 fracturing route 1/4", R(cmpFrac, "fracturing").Risk.Contains("25%"));
Check("v111 fracturing absent at 3 mods", cmpMax.Routes.All(r => r.Id != "fracturing"));
// Forgemark 重鑄：換走命中前綴，池回到8（命中回池）-> Greater floor35 過濾後計
Check("v111 forgemark route exists", cmpMax.Routes.Any(r => r.Id == "forgemark-35")
    && R(cmpMax, "forgemark-35").Risk.Contains("一次性"));
// 已有褻瀆詞 -> 褻瀆路線消失；已破裂 -> Forgemark 消失
var desState = new CraftState
{
    Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3, DesecratedCount = 1,
    HasFractured = true, ClassKey = "two_hand_swords", ItemLevel = 80,
    PresentFamilies = new() { "IncreasedAccuracy", "Strength" }, PrefixMods = 1, SuffixMods = 2,
};
var cmpDes = RoutePlanner.Compare(desState, pfx, 6, routePrices, RouteMode.MaxChance, 9);
Check("v111 desecrated once only", cmpDes.Routes.All(r => !r.Id.StartsWith("desecrated")));
Check("v111 fractured blocks forgemark", cmpDes.Routes.All(r => !r.Id.StartsWith("forgemark")));
// 互動同步：填一步後路線重算（中 %phys 後下一步 flat，褻瀆池變 6+9=15）
var routeSess = new CraftSession("Rare", 2, 1,
    new[] { new SessionMod("Prefix", "+218 命中值", 4), new SessionMod("Suffix", "+25 力量", 2) },
    new[] { (pfx, 6.0), (flatPfx, 6.0) }, classKey: "two_hand_swords", itemLevel: 80);
routeSess.ApplyResult("Prefix", "物理傷害提高 160%", 2, "LocalPhysicalDamagePercent", "褻瀆三揀一");
var nextTarget = routeSess.RemainingTargets[0];
var cmpNext = RoutePlanner.Compare(routeSess.ToCraftState(), nextTarget.Mod, nextTarget.ProbPct,
    routePrices, RouteMode.MaxChance, 9);
Check("v111 routes recalc after step", Math.Abs(R(cmpNext, "desecrated").SuccessPct!.Value - 20.0) < 1e-9);
// Vaal 危險唔入排名
Check("v111 vaal danger unranked", R(cmpMax, "vaal").SuccessPct is null
    && R(cmpMax, "vaal").Risk.Contains("不可逆"));

// ---------- v1.12: P0 (F1/F4/F5) + P1 (E/B) ----------
// F1: Catalog.ItemHas 排除 Implicit / Rune / Enchant，只計明確詞綴
var topazRing = ItemParser.Parse("""
Item Class: Rings
Rarity: Rare
Storm Band
Topaz Ring
--------
Item Level: 80
--------
{ Implicit Modifier }
+28% to Lightning Resistance
--------
{ Rune Modifier }
+12% to Fire Resistance
--------
{ Suffix Modifier "of the Kiln" (Tier: 2) }
+38% to Cold Resistance
""");
var lightTarget = Catalog.Targets.First(t => t.Name.Contains("Lightning"));
var fireTarget = Catalog.Targets.First(t => t.Name.Contains("Fire"));
var coldTarget = Catalog.Targets.First(t => t.Name.Contains("Cold"));
Check("v112 ItemHas excludes Implicit", !Catalog.ItemHas(topazRing, lightTarget));
Check("v112 ItemHas excludes Rune", !Catalog.ItemHas(topazRing, fireTarget));
Check("v112 ItemHas matches Suffix", Catalog.ItemHas(topazRing, coldTarget));

// F4: Family -> TradeStatId 接入（只映射已核實，唔估假 ID；項鍊法術技能唔誤映射近戰 ID）
Check("v112 statId FireResistance", Catalog.TradeStatIdForFamily("FireResistance") == "explicit.stat_3372524247");
Check("v112 statId IncreasedLife", Catalog.TradeStatIdForFamily("IncreasedLife") == "explicit.stat_3299347043");
Check("v112 statId Melee skill", Catalog.TradeStatIdForFamily("IncreaseSocketedGemLevel", "+2 to Level of all Melee Skills") == "explicit.stat_9187492");
Check("v112 statId Spell skill not melee", Catalog.TradeStatIdForFamily("IncreaseSocketedGemLevel", "+2 to Level of all Spell Skills") == "");
Check("v112 statId unverified empty", Catalog.TradeStatIdForFamily("ChaosResistance") == "");
var v112Targets = new[]
{
    new CraftTarget("火焰抗性", "Suffix", Catalog.TradeStatIdForFamily("FireResistance"), "", "FireResistance"),
    new CraftTarget("混沌抗性", "Suffix", Catalog.TradeStatIdForFamily("ChaosResistance"), "", "ChaosResistance"),
};
var flt = Catalog.BuildTradeFilters(topazRing, v112Targets);
Check("v112 filter includes target fire + existing cold", flt.StatIds.Contains("explicit.stat_3372524247")
    && flt.StatIds.Contains("explicit.stat_4220027924"));
Check("v112 filter excludes implicit lightning", !flt.StatIds.Contains("explicit.stat_1671376347"));
Check("v112 filter reports missing chaos", flt.HasMissing && flt.MissingNames.Contains("混沌抗性"));

// F1: MaterialPrices.ToChaosMap 含 Forgemarks / Cranium / Gnawed / Ancient / Dextral Omen
var v112Ninja = MaterialPrices.ToChaosMap(new[]
{
    ("crimson-iron", 0.00337),
    ("scarlet-hide", 0.00441),
    ("vermilion-gold", 0.01856),
    ("sanguine-iron", 0.9431),
    ("incurable-hide", 0.3842),
    ("auric-gold", 1.87),
    ("sovereign-iron", 6.64),
    ("undying-hide", 6.97),
    ("eternal-gold", 6.54),
    ("preserved-cranium", 0.3299),
    ("gnawed-jawbone", 0.0188),
    ("ancient-rib", 2.59),
    ("omen-of-dextral-necromancy", 0.2728),
    ("omen-of-dextral-erasure", 6.8),
}, chaosPerDivine: 16.46);
Check("v112 map crimson-iron", v112Ninja.ContainsKey("forgemark-crimson-iron") && v112Ninja["forgemark-crimson-iron"] > 0.05);
Check("v112 map sanguine-iron", v112Ninja.ContainsKey("forgemark-sanguine-iron") && v112Ninja["forgemark-sanguine-iron"] > 15);
Check("v112 map incurable-hide", v112Ninja.ContainsKey("forgemark-incurable-hide") && v112Ninja["forgemark-incurable-hide"] > 6);
Check("v112 map auric-gold", v112Ninja.ContainsKey("forgemark-auric-gold") && v112Ninja["forgemark-auric-gold"] > 30);
Check("v112 map preserved-cranium", v112Ninja.ContainsKey("bone-cranium") && v112Ninja["bone-cranium"] > 5);
Check("v112 map gnawed-jawbone", v112Ninja.ContainsKey("bone-gnawed-jawbone"));
Check("v112 map ancient-rib", v112Ninja.ContainsKey("bone-ancient-rib") && v112Ninja["bone-ancient-rib"] > 40);
Check("v112 map dextral necromancy", v112Ninja.ContainsKey("omen-necromancy-dextral"));
// v2.0.0 key alignment (bridge_contract §4 #4): omen-erasure-dextral -> omen-dextral-erasure
Check("v20 map dextral erasure aligned", v112Ninja.ContainsKey("omen-dextral-erasure"));

// F1: 部位對應（珠寶用 Cranium 唔跌 Rib；腰帶 Bone=Collarbone、Forgemark=Hide 分開對應）
var slotPrices = new CurrencyPrices
{
    BoneRib = 0.25, BoneJawbone = 0.15, BoneCollarbone = 1.45, BoneCranium = 5.43,
    ForgemarkCrimsonIron = 0.055, ForgemarkScarletHide = 0.073, ForgemarkVermilionGold = 0.31,
    ForgemarkSanguineIron = 15.5, ForgemarkIncurableHide = 6.3, ForgemarkAuricGold = 30.8,
    OmenNecromancy = 5.5, OmenNecromancyDextral = 4.5,
    OmenErasure = 120, OmenErasureDextral = 110,
};
Check("v112 jewel BonePrice uses Cranium", Math.Abs(RoutePlanner.BonePrice("jewel_ruby", slotPrices) - 5.43) < 1e-9);
Check("v112 belt BonePrice uses Collarbone", Math.Abs(RoutePlanner.BonePrice("belts", slotPrices) - 1.45) < 1e-9);
var beltFm = RoutePlanner.ForgemarkTierInfo("belts", slotPrices);
Check("v112 belt Forgemark uses Hide not Gold", beltFm.CheapName == "Scarlet Hide" && Math.Abs(beltFm.GreaterPrice - 6.3) < 1e-9);
var ringFm = RoutePlanner.ForgemarkTierInfo("rings", slotPrices);
Check("v112 ring Forgemark uses Gold", ringFm.CheapName == "Vermilion Gold" && Math.Abs(ringFm.GreaterPrice - 30.8) < 1e-9);
Check("v112 suffix uses Dextral Necromancy", Math.Abs(RoutePlanner.NecromancyPrice(false, slotPrices) - 4.5) < 1e-9);
Check("v112 prefix uses Sinistral Necromancy", Math.Abs(RoutePlanner.NecromancyPrice(true, slotPrices) - 5.5) < 1e-9);
Check("v112 suffix uses Dextral Erasure", Math.Abs(RoutePlanner.ErasurePrice(false, slotPrices) - 110) < 1e-9);

// P1-E: 每步快取成品價停手檢查
var cpNoPrice = Planner.EvaluateStepCheckpoint(5, 10, null, null);
Check("v112 checkpoint no price", !cpNoPrice.HasFinishedPrice && !cpNoPrice.ShouldStop);
var cpOk = Planner.EvaluateStepCheckpoint(2, 6, 15, new DateTimeOffset(2026, 12, 29, 23, 45, 0, TimeSpan.FromHours(8)));
Check("v112 checkpoint ok with timestamp", cpOk.HasFinishedPrice && !cpOk.ShouldStop && cpOk.Summary.Contains("23:45"));
var cpStopStep = Planner.EvaluateStepCheckpoint(18, 25, 15, new DateTimeOffset(2026, 12, 29, 23, 45, 0, TimeSpan.FromHours(8)));
Check("v112 checkpoint stop when step > finished", cpStopStep.ShouldStop && cpStopStep.Summary.Contains("■ 停手"));
var cpStopCum = Planner.EvaluateStepCheckpoint(4, 20, 15, new DateTimeOffset(2026, 12, 29, 23, 45, 0, TimeSpan.FromHours(8)));
Check("v112 checkpoint stop when remaining > finished", cpStopCum.ShouldStop && cpStopCum.Summary.Contains("剩餘累計"));

// P1-B: ilvl>64 策略警告 + 鎖 ilvl≤64 失去嘅高 Tier（65–82）+ ilvl≤64 路線顯示平檔 Forgemark
var ringLosses = AffixDb.HighTiersLostAtIlvl64("rings", 82, new[] { "FireResistance", "ChaosResistance" });
Check("v112 ring ilvl82 loses Fire+Chaos high tiers", ringLosses.Count == 2 && ringLosses.Any(x => x.Family == "FireResistance" && x.BestAtItemIlvl > 64));
Check("v112 ring ilvl64 no high tier loss", AffixDb.HighTiersLostAtIlvl64("rings", 64).Count == 0);
var warn82 = AffixDb.Ilvl64StrategyWarning("rings", 82, slotPrices, new[] { "FireResistance" });
Check("v112 ilvl82 warning shows price jump + lost tier", warn82 is not null
    && warn82.Contains("Vermilion Gold") && warn82.Contains("Auric Gold") && warn82.Contains("鎖64"));
var note64 = AffixDb.Ilvl64StrategyWarning("rings", 64, slotPrices);
Check("v112 ilvl64 positive note", note64 is not null && note64.Contains("≤ 64"));
var state64 = new CraftState
{
    Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 4,
    ClassKey = "rings", ItemLevel = 64,
    PresentFamilies = new() { "IncreasedLife", "ColdResistance" }, PrefixMods = 2, SuffixMods = 2,
};
var cmp64 = RoutePlanner.Compare(state64, new CraftTarget("火焰抗性", "Suffix", "", "", "FireResistance"), 8, slotPrices, RouteMode.CostFirst, 20);
Check("v112 ilvl64 includes cheap forgemark", cmp64.Routes.Any(r => r.Id == "forgemark-cheap" && r.Name.Contains("Vermilion Gold")));
var state80 = new CraftState
{
    Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 4,
    ClassKey = "rings", ItemLevel = 80,
    PresentFamilies = new() { "IncreasedLife", "ColdResistance" }, PrefixMods = 2, SuffixMods = 2,
};
var cmp80 = RoutePlanner.Compare(state80, new CraftTarget("火焰抗性", "Suffix", "", "", "FireResistance"), 8, slotPrices, RouteMode.CostFirst, 20);
Check("v112 ilvl80 excludes cheap forgemark", cmp80.Routes.All(r => r.Id != "forgemark-cheap"));

// ---------- v1.12.1: 實作進度 %IPD 判定 + 已有詞綴保留詞名＋數值（三種入詞方式回歸） ----------
var ipdAffixTarget = new CraftTarget("增加(170—179)%物理傷害", "Prefix", "", "", "LocalPhysicalDamagePercent");
var ipdLegacyTarget = CraftTarget.From(Catalog.Targets.First(t => t.Name.Contains("increased Physical Damage")));
var aspdAffixTarget = new CraftTarget("(14—16)% 攻擊速度", "Suffix", "", "", "IncreasedAttackSpeed");

// (a) 繁中打字入詞：增加150%物理傷害 / 物理傷害提高 150% / 150% 物理傷害 / %物理傷害 150
foreach (var (label, tcInput) in new[]
{
    ("tc 增加150%物理傷害", "增加150%物理傷害"),
    ("tc 物理傷害提高 150%", "物理傷害提高 150%"),
    ("tc 150% 物理傷害", "150% 物理傷害"),
    ("tc %物理傷害 150", "%物理傷害 150"),
})
{
    var sA = new CraftSession("Rare", 2, 1, targets: new[] { (ipdAffixTarget, 12.5) }, classKey: "two_hand_swords", itemLevel: 80);
    var (sd, txt, fm) = CraftSession.ResolveActualInput(sA, "Prefix", null, null, null, tcInput);
    Check($"v1121 (a) {label} apply ok", sA.ApplyResult(sd, txt, null, fm) is null);
    Check($"v1121 (a) {label} target done", sA.Targets[0].Done && sA.Log[^1].HitTarget);
    Check($"v1121 (a) {label} display has name+value", sA.PresentMods[^1].Display.Contains("物理傷害") && sA.PresentMods[^1].Display.Contains("150"));
}
// (a) legacy Catalog target 亦應命中繁中「增加150%物理傷害」
{
    var sALeg = new CraftSession("Rare", 2, 1, targets: new[] { (ipdLegacyTarget, 6.0) });
    var (sd, txt, fm) = CraftSession.ResolveActualInput(sALeg, "Prefix", null, null, null, "增加150%物理傷害");
    Check("v1121 (a) legacy target matches 增加150%物理傷害", sALeg.ApplyResult(sd, txt, null, fm) is null && sALeg.Targets[0].Done);
}
// (a) 負向保護：複合 %物理+命中 / 扁平 附加物理傷害 唔可以誤判中純 %IPD
{
    var sNeg = new CraftSession("Rare", 3, 1, targets: new[] { (ipdAffixTarget, 12.5) }, classKey: "two_hand_swords", itemLevel: 80);
    var (sd1, txt1, fm1) = CraftSession.ResolveActualInput(sNeg, "Prefix", null, null, null, "增加 75% 物理傷害 / +180 命中值");
    sNeg.ApplyResult(sd1, txt1, null, fm1);
    Check("v1121 (a) hybrid phys+acc does not hit plain %IPD", !sNeg.Targets[0].Done);
    var (sd2, txt2, fm2) = CraftSession.ResolveActualInput(sNeg, "Prefix", null, null, null, "附加 30 至 50 物理傷害");
    sNeg.ApplyResult(sd2, txt2, null, fm2);
    Check("v1121 (a) flat phys does not hit plain %IPD", !sNeg.Targets[0].Done);
}

// (b) 下拉選單揀詞（純揀選空值 ＋ 下拉揀選再填數值 150 / 20）
{
    // b1: AffixDb 下拉純揀選（空值）
    var sB1 = new CraftSession("Rare", 2, 1, targets: new[] { (ipdAffixTarget, 12.5) }, classKey: "two_hand_swords", itemLevel: 80);
    var (sd, txt, fm) = CraftSession.ResolveActualInput(sB1, "Prefix", "Prefix", "增加(170—179)%物理傷害", "LocalPhysicalDamagePercent", "");
    Check("v1121 (b1) dropdown empty value hits %IPD", sB1.ApplyResult(sd, txt, null, fm) is null && sB1.Targets[0].Done);
    Check("v1121 (b1) dropdown display has name", sB1.PresentMods[^1].Display.Contains("物理傷害"));

    // b2: AffixDb 下拉 + 填數值 "150" & 後綴填 "20"（Lam 實報場景）
    var sB2 = new CraftSession("Rare", 2, 2, targets: new[] { (ipdAffixTarget, 12.5), (aspdAffixTarget, 6.0) }, classKey: "two_hand_swords", itemLevel: 80);
    var (sdP, txtP, fmP) = CraftSession.ResolveActualInput(sB2, "Prefix", "Prefix", "增加(170—179)%物理傷害", "LocalPhysicalDamagePercent", "150");
    Check("v1121 (b2) dropdown+150 apply & hit", sB2.ApplyResult(sdP, txtP, null, fmP) is null && sB2.Targets[0].Done);
    Check("v1121 (b2) dropdown+150 display not bare [前綴] 150", sB2.PresentMods[^1].Display == "[前綴] 增加150%物理傷害");

    var (sdS, txtS, fmS) = CraftSession.ResolveActualInput(sB2, "Suffix", "Suffix", "(14—16)% 攻擊速度", "IncreasedAttackSpeed", "20");
    Check("v1121 (b2) suffix dropdown+20 apply & hit", sB2.ApplyResult(sdS, txtS, null, fmS) is null && sB2.Targets[1].Done);
    Check("v1121 (b2) suffix dropdown+20 display not bare [後綴] 20", sB2.PresentMods[^1].Display == "[後綴] 20% 攻擊速度");

    // b3: legacy Catalog 下拉（Family=""）+ 填數值 "150"
    var sB3 = new CraftSession("Rare", 2, 1, targets: new[] { (ipdLegacyTarget, 6.0) });
    var (sdL, txtL, fmL) = CraftSession.ResolveActualInput(sB3, "Prefix", "Prefix", ipdLegacyTarget.Name, "", "150");
    Check("v1121 (b3) legacy dropdown+150 hits %IPD", sB3.ApplyResult(sdL, txtL, null, fmL) is null && sB3.Targets[0].Done);
    Check("v1121 (b3) legacy dropdown+150 has name+value", sB3.PresentMods[^1].Display.Contains("物理傷害") && sB3.PresentMods[^1].Display.Contains("150"));
}

// (c) 只打數值（冇揀下拉直接打 "150"／"20"）
{
    var sC = new CraftSession("Rare", 2, 2, targets: new[] { (ipdAffixTarget, 12.5), (aspdAffixTarget, 6.0) }, classKey: "two_hand_swords", itemLevel: 80);
    var (sdP, txtP, fmP) = CraftSession.ResolveActualInput(sC, "Prefix", null, null, null, "150");
    Check("v1121 (c) bare 150 infers %IPD & marks done", sC.ApplyResult(sdP, txtP, null, fmP) is null && sC.Targets[0].Done);
    Check("v1121 (c) bare 150 display has name+value", sC.PresentMods[^1].Display == "[前綴] 增加150%物理傷害");

    var (sdS, txtS, fmS) = CraftSession.ResolveActualInput(sC, "Suffix", null, null, null, "20");
    Check("v1121 (c) bare 20 infers suffix target & marks done", sC.ApplyResult(sdS, txtS, null, fmS) is null && sC.Targets[1].Done);
    Check("v1121 (c) bare 20 display has name+value", sC.PresentMods[^1].Display == "[後綴] 20% 攻擊速度");

    // 冇剩餘目標時只打數值亦唔會顯示純 "[前綴] 99"
    var (sdNone, txtNone, fmNone) = CraftSession.ResolveActualInput(sC, "Prefix", null, null, null, "99");
    Check("v1121 (c) bare 99 without target has label", txtNone != "99" && txtNone.Contains("99") && fmNone == "");
}

// ---------- v1.13.0 (任務 0009)：全面程式碼與邏輯檢核修復回歸 ----------
{
    // L1: Normal / Magic 2-mod 升 Rare 擴展空位，唔再誤出無效石騰位步
    var pL1 = new CurrencyPrices { Transmutation = 0.05, Augmentation = 0.05, Regal = 0.5, Exalted = 1, OmenSinistral = 2, OmenDextral = 2, Annulment = 10 };
    var tLife = CraftTarget.From(Catalog.Targets[0]);
    var tFire = CraftTarget.From(Catalog.Targets.First(t => t.Name.Contains("火抗")));
    var magic2Plan = Planner.Build(
        new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 2 },
        new List<(CraftTarget, double)> { (tLife, 10), (tFire, 10) }, pL1);
    Check("v113 L1 magic 2-mod->rare no bogus annul", !magic2Plan.Steps.Any(st => st.MaterialId == "annulment"));
    Check("v113 L1 magic 2-mod->rare has regal + 2 exalts", magic2Plan.Steps.Any(st => st.MaterialId == "regal")
        && magic2Plan.Steps.Count(st => st.MaterialId is "omen-sinistral" or "omen-dextral" or "exalted") == 2);
    var norm0Plan = Planner.Build(
        new CraftState { Rarity = "Normal", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 0 },
        new List<(CraftTarget, double)> { (tLife, 10) }, pL1);
    Check("v113 L1 normal 0-mod->rare no bogus annul", !norm0Plan.Steps.Any(st => st.MaterialId == "annulment"));
    var (_, _, simMagicMean) = Planner.SimulateCost(
        new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 2 },
        new List<(CraftTarget, double)> { (tLife, 100) }, pL1, trials: 1000);
    // Regal(0.5) + 1*(Exalt 1 + Sinistral 2) = 3.5 (no bogus Annulment 10)
    Check("v113 L1 simulate magic->rare matches build (no annul)", Math.Abs(simMagicMean - 3.5) < 0.05);

    // L2: 繁中白裝「普通」正規化 + 滿位 TotalMods=0 時 Annul 機率唔會係 0%
    Check("v113 L2 normalize TC 普通 -> Normal", ItemParser.NormalizeRarity("普通") == "Normal");
    var tcNormalItem = ItemParser.Parse("物品類別: 胸甲\n稀有度: 普通\n英雄鎧甲\n--------\n物品等級: 62\n");
    var tcNormalSess = CraftSession.FromItem(tcNormalItem, new[] { (tLife, 10.0) });
    Check("v113 L2 TC normal session starts transmutation",
        tcNormalSess.Rarity == "Normal" && tcNormalSess.CurrentPlan(pL1).Steps[0].MaterialId == "transmutation");
    var fullZeroPlan = Planner.Build(
        new CraftState { Rarity = "Rare", OpenPrefix = 0, OpenSuffix = 0, TotalMods = 0 },
        new List<(CraftTarget, double)> { (tLife, 10) }, pL1);
    var annulStepL2 = fullZeroPlan.Steps.FirstOrDefault(st => st.MaterialId == "annulment");
    Check("v113 L2 full rare TotalMods=0 annul prob > 0", annulStepL2 is not null && annulStepL2.ProbPct is > 10 and < 25);

    // L3: 褻瀆可選步驟成本依部位對應（武器用顎骨、飾物用鎖骨、珠寶用頭骨）
    var pBoneSlot = new CurrencyPrices { BoneRib = 1, BoneJawbone = 4, BoneCollarbone = 6, BoneCranium = 9 };
    var swPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "two_hand_swords" }, new(), pBoneSlot);
    var ringPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "rings" }, new(), pBoneSlot);
    var jwlPlan = Planner.Build(new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "jewel_ruby" }, new(), pBoneSlot);
    Check("v113 L3 weapon desecrated step uses jawbone", swPlan.Steps.First(st => st.MaterialId == "desecrated").ExpectedCostChaos == 4);
    Check("v113 L3 ring desecrated step uses collarbone", ringPlan.Steps.First(st => st.MaterialId == "desecrated").ExpectedCostChaos == 6);
    Check("v113 L3 jewel desecrated step uses cranium", jwlPlan.Steps.First(st => st.MaterialId == "desecrated").ExpectedCostChaos == 9);

    // L4: 褻瀆前綴/後綴納入 SessionMod & FamiliesOnItem，唔再令 MaxPrefix 錯計同 Fracturing 雙扣
    string desecItemText = """
Item Class: Rings
Rarity: Rare
Test Band
Ruby Ring
--------
Item Level: 75
--------
{ Prefix Modifier "Vigorous" (Tier: 2) }
+70 to maximum Life
{ Prefix Modifier "Flaming" (Tier: 3) }
Adds 10 to 20 Fire Damage to Attacks
{ Desecrated Prefix Modifier (Tier: 1) }
+45 to maximum Mana
{ Suffix Modifier "of the Drake" (Tier: 2) }
+35% to Fire Resistance
{ Suffix Modifier "of the Walrus" (Tier: 3) }
+30% to Cold Resistance
""";
    var desecItem = ItemParser.Parse(desecItemText);
    var desecSess = CraftSession.FromItem(desecItem);
    Check("v113 L4 desecrated prefix counted in MaxPrefix=3", desecSess.PrefixCount == 3 && desecSess.OpenPrefix == 0 && desecSess.MaxPrefix == 3);
    Check("v113 L4 desecrated prefix TotalMods=5", desecSess.TotalMods == 5 && desecSess.DesecratedCount == 1);
    Check("v113 L4 desecrated display tag", desecSess.PresentMods.Any(m => m.IsDesecrated && m.Display.StartsWith("[褻瀆前綴")));
    Check("v113 L4 desecrated family excluded by FamiliesOnItem", AffixDb.FamiliesOnItem("rings", desecItem).Contains("IncreasedMana"));
    // 5 mods total - 1 desecrated = 4 fracturable -> Fracturing route MUST appear (previously 4-1=3 double-subtracted!)
    var desecRoutes = RoutePlanner.Compare(desecSess.ToCraftState(), tFire, 8, new CurrencyPrices { Fracturing = 50 }, RouteMode.MaxChance);
    Check("v113 L4 fracturing not double-subtracted (5 mods incl 1 desecrated -> 4 fracturable)",
        desecRoutes.Routes.Any(r => r.Id == "fracturing"));

    // L5: 有權重類別內個別 weight==1 缺權重 family 改回退等機率估計，唔再報假 0%
    var castSpeedCalc = AffixDb.PoolProbability("rings", 80, "IncreasedCastSpeed", Array.Empty<string>(), 1, 1, true);
    Check("v113 L5 ring cast speed fallback > 0% (not fake 0%)",
        castSpeedCalc is not null && castSpeedCalc.ProbPct > 1.0 && !castSpeedCalc.WeightsAvailable);
    var gloveCritCalc = AffixDb.PoolProbability("gloves_str", 80, "CriticalStrikeChanceIncrease", Array.Empty<string>(), 1, 1, true);
    Check("v113 L5 glove crit chance fallback > 0% (not fake 0%)",
        gloveCritCalc is not null && gloveCritCalc.ProbPct > 1.0 && !gloveCritCalc.WeightsAvailable);

    // L6: 複合護甲+生命唔誤認做純最大生命；精魂/全元素抗/偷取生命/施法速度 alias 可認出
    Check("v113 L6 hybrid armour+life not plain IncreasedLife",
        !AffixDb.AliasMatches("增加 40% 護甲值 / +45 最大生命", "IncreasedLife"));
    Check("v113 L6 TC 精魂 matches BaseSpirit", AffixDb.MatchKnownFamily("Prefix", "+55 精魂") == "BaseSpirit");
    Check("v113 L6 TC 全元素抗性 matches AllResistances", AffixDb.MatchKnownFamily("Suffix", "+15% 全元素抗性") == "AllResistances");
    Check("v113 L6 minion all res not player AllResistances", !AffixDb.AliasMatches("召喚物 +8% 全部元素抗性", "AllResistances"));

    // L7: Parser 複合詞合併 1 條、TC 力量詞唔覆蓋需求、TC 武器屬性略過、提醒文字略過、內嵌 (implicit)/(fractured) 辨識
    string hybridAndTcText = """
物品類別: 頭盔
稀有度: 稀有
風暴之冠
敏捷頭盔
--------
品質: +20%
閃避值: 250
--------
需求:
等級: 60
敏捷: 67
--------
物品等級: 75
--------
{ 前綴 Modifier (階級: 2) }
增加 40% 閃避值
+45 最大生命
{ 後綴 Modifier (階級: 3) }
+25 力量
(破裂詞綴無法被改變)
""";
    var hybridItem = ItemParser.Parse(hybridAndTcText);
    Check("v113 L7 hybrid mod merged into 1 mod", hybridItem.Mods.Count == 2 && hybridItem.PrefixCount == 1 && hybridItem.SuffixCount == 1);
    Check("v113 L7 TC +25 力量 mod does not pollute ReqStr", hybridItem.ReqStr == 0 && hybridItem.ReqDex == 67);
    Check("v113 L7 helmet resolves to helmets_dex (not str_dex)", AffixDb.ClassKeyFor(hybridItem) == "helmets_dex");
    string tcWeaponText = """
物品類別: 雙手劍
稀有度: 稀有
破曉巨劍
巨劍
--------
物理傷害: 120-210
暴擊率: 5.00%
每秒攻擊次數: 1.35
--------
物品等級: 78
--------
+20% 火焰抗性 (implicit)
+30 力量 (fractured)
""";
    var tcWep = ItemParser.Parse(tcWeaponText);
    Check("v113 L7 TC weapon properties skipped", tcWep.Mods.Count == 2);
    Check("v113 L7 inline (implicit) classified as Implicit", tcWep.Mods[0].Kind == "Implicit");
    Check("v113 L7 inline (fractured) sets HasFractured", tcWep.HasFractured);

    // L8: CraftSession Undo & Reset 完整還原 ClassKey/ItemLevel/Desecrated/Fractured/Essence
    var snapSess = CraftSession.FromItem(desecItem);
    var otherItem = ItemParser.Parse(tcWeaponText);
    // give otherItem a side header so ApplyParsedItem accepts it
    var otherItem2 = ItemParser.Parse("Item Class: Two Hand Swords\nRarity: Rare\nTest\nGreat Sword\n--------\nItem Level: 82\n--------\n{ Prefix Modifier \"Cruel\" (Tier: 1) }\n150% increased Physical Damage\n");
    Check("v113 L8 apply new item changes ClassKey/ilvl",
        snapSess.ApplyParsedItem(otherItem2) is null && snapSess.ClassKey == "two_hand_swords" && snapSess.ItemLevel == 82 && snapSess.DesecratedCount == 0);
    Check("v113 L8 Undo restores ClassKey/ilvl/DesecratedCount",
        snapSess.Undo() && snapSess.ClassKey == "rings" && snapSess.ItemLevel == 75 && snapSess.DesecratedCount == 1);
    snapSess.ApplyParsedItem(otherItem2);
    snapSess.Reset();
    Check("v113 L8 Reset restores initial ClassKey/ilvl/DesecratedCount",
        snapSess.ClassKey == "rings" && snapSess.ItemLevel == 75 && snapSess.DesecratedCount == 1);

    // L9: Magic 珠寶升 Rare 上限 2P/2S（唔係 3P/3S）
    var jwlSess = new CraftSession("Magic", 0, 0,
        new[] { new SessionMod("Prefix", "p1"), new SessionMod("Suffix", "s1") },
        classKey: "jewel_ruby", itemLevel: 75);
    Check("v113 L9 jewel magic->rare caps at 2P/2S",
        jwlSess.ApplyResult("Prefix", "p2") is null && jwlSess.Rarity == "Rare" && jwlSess.MaxPrefix == 2 && jwlSess.MaxSuffix == 2 && jwlSess.OpenPrefix == 0 && jwlSess.OpenSuffix == 1);

    // L11 (v1.13.1 Nene 覆核修正＋雙重核實): 稀有珠寶用專用 Forgemark Raw Bloodstone（任何 ilvl、冇 Greater/Perfect 檔）
    var jwlPrefixFams = AffixDb.Classes["jewel_ruby"].Families.Where(f => f.Side == "Prefix").Take(2).ToList();
    var jwlState = new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "jewel_ruby", ItemLevel = 75, PresentFamilies = new() { jwlPrefixFams[0].Family } };
    var jwlTargetFam = jwlPrefixFams[1];
    var jwlPrices = new CurrencyPrices { Exalted = 1, ForgemarkRawBloodstone = 6.8, ForgemarkScarletHide = 0.06, ForgemarkIncurableHide = 5.2 };
    var jwlRoutes = RoutePlanner.Compare(jwlState, new CraftTarget(jwlTargetFam.Tiers[0].TextEn, "Prefix", "", "", jwlTargetFam.Family), 5, jwlPrices, RouteMode.MaxChance);
    var jwlRbRoute = jwlRoutes.Routes.FirstOrDefault(r => r.Id == "forgemark-raw-bloodstone");
    Check("v1131 L11 jewel Forgemark uses Raw Bloodstone",
        jwlRbRoute is not null && jwlRbRoute.Name.Contains("Raw Bloodstone")
        && jwlRbRoute.AttemptCostChaos is > 6.7 and < 6.9
        && jwlRbRoute.SuccessPct is > 0);
    Check("v1131 L11 jewel has no cheap/Greater/Perfect Forgemark grades",
        !jwlRoutes.Routes.Any(r => r.Id is "forgemark-cheap" or "forgemark-35" or "forgemark-50"));
    var rbMap = MaterialPrices.ToChaosMap(new[] { ("raw-bloodstone", 0.4776) }, 14.25);
    Check("v1131 L11 MaterialPrices maps raw-bloodstone",
        rbMap.TryGetValue("forgemark-raw-bloodstone", out var rbC) && Math.Abs(rbC - 0.4776 * 14.25) < 0.01);
    var jwlIlvlNote = AffixDb.Ilvl64StrategyWarning("jewel_ruby", 75, jwlPrices);
    Check("v1131 L11 jewel ilvl>64 warning notes Raw Bloodstone (no tier jump)",
        jwlIlvlNote is not null && jwlIlvlNote.Contains("Raw Bloodstone") && !jwlIlvlNote.Contains("被迫升"));

    // L13: Rank 排除 IsRestart（三合一）唔當最抵基準，平底材唔會令保留現裝路線全標太貴
    var rKeep = new RouteOption("exalt-omen", "崇高+Omen", new[] { "exalted" }, 10, 5, "中", "保留現裝");
    var rRestart = new RouteOption("reforge-bench", "三合一", new[] { "regal" }, 25, 0.2, "毀裝", "重做", IsRestart: true);
    var rankCmp = RoutePlanner.Rank(new List<RouteOption> { rKeep, rRestart }, RouteMode.CostFirst);
    Check("v113 L13 cheap IsRestart does not mark keep-item TooExpensive", !rKeep.TooExpensive && ReferenceEquals(rankCmp.Recommended, rKeep));

    // L14: MaterialPrices.ToChaosMap 重覆 ninjaId 唔拋 ArgumentException
    var dupMap = MaterialPrices.ToChaosMap(new[] { ("exalted", 0.01), ("exalted", 0.02), ("chaos", 0.05) }, 20);
    Check("v113 L14 duplicate ninjaId does not throw", dupMap.TryGetValue("exalted", out var exC) && Math.Abs(exC - 0.4) < 0.001);
}

// ---------- v2.0.0: Tier-aware engine + Dynamic Planner + Interactive Session + Bridge ----------
{
    // 1. Trade.cs 5 aligned canonical keys + 2 crystallisation omens
    var v20Map = MaterialPrices.ToChaosMap(new[]
    {
        ("greater-exalted-orb", 0.1),
        ("perfect-exalted-orb", 0.5),
        ("perfect-essence-of-the-body", 1.2),
        ("omen-of-sinistral-erasure", 2.0),
        ("omen-of-dextral-erasure", 1.8),
        ("omen-of-sinistral-crystallisation", 0.4),
        ("omen-of-dextral-crystallisation", 0.3),
    }, 20);
    Check("v20 aligned key exalted-greater", v20Map.ContainsKey("exalted-greater") && Math.Abs(v20Map["exalted-greater"] - 2.0) < 1e-6);
    Check("v20 aligned key exalted-perfect", v20Map.ContainsKey("exalted-perfect") && Math.Abs(v20Map["exalted-perfect"] - 10.0) < 1e-6);
    Check("v20 aligned key essence-perfect", v20Map.ContainsKey("essence-perfect") && Math.Abs(v20Map["essence-perfect"] - 24.0) < 1e-6);
    Check("v20 aligned key omen-sinistral-erasure", v20Map.ContainsKey("omen-sinistral-erasure") && Math.Abs(v20Map["omen-sinistral-erasure"] - 40.0) < 1e-6);
    Check("v20 aligned key omen-dextral-erasure", v20Map.ContainsKey("omen-dextral-erasure") && Math.Abs(v20Map["omen-dextral-erasure"] - 36.0) < 1e-6);
    Check("v20 crystallisation omens mapped", v20Map.ContainsKey("omen-sinistral-crystallisation") && v20Map.ContainsKey("omen-dextral-crystallisation"));

    // 2. Affixes.cs tier helpers & Tier-aware PoolProbability
    Check("v20 TiersFor ordered ascending", AffixDb.TiersFor("gloves_str", "FireResistance").First().Tier == 1);
    Check("v20 BestReachableTier ilvl 75 FireRes = T2", AffixDb.BestReachableTier("gloves_str", 75, "FireResistance")?.Tier == 2);
    Check("v20 IsTierReachable T1 false at ilvl 75", !AffixDb.IsTierReachable("gloves_str", 75, "FireResistance", 1));
    Check("v20 IsTierReachable T2 true at ilvl 75", AffixDb.IsTierReachable("gloves_str", 75, "FireResistance", 2));
    Check("v20 IsTierReachable T1 true at ilvl 82", AffixDb.IsTierReachable("gloves_str", 82, "FireResistance", 1));

    var frAny = AffixDb.PoolProbability("gloves_str", 82, "FireResistance", Array.Empty<string>(), 1, 1, true, maxTier: null);
    var frT2 = AffixDb.PoolProbability("gloves_str", 82, "FireResistance", Array.Empty<string>(), 1, 1, true, maxTier: 2);
    var frT1 = AffixDb.PoolProbability("gloves_str", 82, "FireResistance", Array.Empty<string>(), 1, 1, true, maxTier: 1);
    Check("v20 weighted FireRes Any > T2+ > T1", frAny is not null && frT2 is not null && frT1 is not null
        && frAny.ProbPct > frT2.ProbPct && frT2.ProbPct > frT1.ProbPct && frT1.IsTierFiltered && frT1.MaxTier == 1);
    var frT1Low = AffixDb.PoolProbability("gloves_str", 75, "FireResistance", Array.Empty<string>(), 1, 1, true, maxTier: 1);
    Check("v20 unreachable tier returns 0% PoolCalc (not null)", frT1Low is not null && frT1Low.ProbPct == 0 && frT1Low.Numerator == 0 && frT1Low.Detail.Contains("82"));

    // Unweighted class (two_hand_swords): Perfect > Greater > Plain when maxTier set
    var ipdPlain = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent", Array.Empty<string>(), 1, 1, true, minModLevel: 0, maxTier: 2);
    var ipdGreater = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent", Array.Empty<string>(), 1, 1, true, minModLevel: 35, maxTier: 2);
    var ipdPerfect = AffixDb.PoolProbability("two_hand_swords", 80, "LocalPhysicalDamagePercent", Array.Empty<string>(), 1, 1, true, minModLevel: 50, maxTier: 2);
    Check("v20 unweighted 2H IPD T2+ Perfect > Greater > Plain",
        ipdPlain is not null && ipdGreater is not null && ipdPerfect is not null
        && ipdPerfect.ProbPct > ipdGreater.ProbPct && ipdGreater.ProbPct > ipdPlain.ProbPct
        && !ipdPlain.WeightsAvailable && ipdPlain.Detail.Contains("等階估計"));

    // Missing-weight family inside weighted class (rings IncreasedCastSpeed)
    var csT2 = AffixDb.PoolProbability("rings", 80, "IncreasedCastSpeed", Array.Empty<string>(), 1, 1, true, maxTier: 2);
    var csAny = AffixDb.PoolProbability("rings", 80, "IncreasedCastSpeed", Array.Empty<string>(), 1, 1, true, maxTier: null);
    Check("v20 missing-weight family tier ratio estimate", csT2 is not null && csAny is not null
        && !csT2.WeightsAvailable && csT2.ProbPct > 0 && csT2.ProbPct < csAny.ProbPct);

    // Unreachable T1 route does NOT fall back to fallbackProbPct
    var lowGloveState = new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "gloves_str", ItemLevel = 75 };
    var frT1Target = new CraftTarget("火焰抗性", "Suffix", "", "", "FireResistance", MinTier: 1);
    var cmpUnreach = RoutePlanner.Compare(lowGloveState, frT1Target, 15.0, routePrices, RouteMode.MaxChance);
    Check("v20 unreachable T1 routes are 0% not fallback",
        cmpUnreach.Routes.Where(r => r.Id.StartsWith("exalt") || r.Id.StartsWith("desecrated")).All(r => r.SuccessPct == 0)
        && cmpUnreach.Recommended is null);

    // 3. Desecrated tier conditional probability (Ancient 40+ vs Preserved 0+)
    var (condPres, _, _) = RoutePlanner.TierConditionalProb("gloves_str", 82, "FireResistance", 0, 2);
    var (condAnc, _, _) = RoutePlanner.TierConditionalProb("gloves_str", 82, "FireResistance", 40, 2);
    Check("v20 desecrated Ancient tier conditional > Preserved", condAnc > condPres && condPres > 0 && condAnc <= 1);
    var (condUnreach, _, _) = RoutePlanner.TierConditionalProb("gloves_str", 75, "FireResistance", 0, 1);
    Check("v20 desecrated unreachable tier conditional = 0", condUnreach == 0);
    var gloveState82 = new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "gloves_str", ItemLevel = 82 };
    var frT2Target = new CraftTarget("火焰抗性", "Suffix", "", "", "FireResistance", MinTier: 2);
    var cmpFrT2 = RoutePlanner.Compare(gloveState82, frT2Target, 8, new CurrencyPrices { Exalted = 1, OmenDextral = 2, BoneRib = 1, BoneAncientRib = 10, OmenNecromancyDextral = 2 }, RouteMode.MaxChance);
    Check("v20 desecrated ancient > preserved with tier req",
        cmpFrT2.Routes.First(r => r.Id == "desecrated-ancient").SuccessPct > cmpFrT2.Routes.First(r => r.Id == "desecrated").SuccessPct);

    // 4. Essence honest handling with MinTier
    var magicLifeState = new CraftState { Rarity = "Magic", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 2, ClassKey = "gloves_str", ItemLevel = 82 };
    var lifeAny = new CraftTarget("最大生命", "Prefix", "", "", "IncreasedLife", MinTier: null);
    var lifeT1 = new CraftTarget("最大生命", "Prefix", "", "", "IncreasedLife", MinTier: 1);
    var cmpEssAny = RoutePlanner.Compare(magicLifeState, lifeAny, 10, routePrices, RouteMode.MaxChance);
    var cmpEssT1 = RoutePlanner.Compare(magicLifeState, lifeT1, 10, routePrices, RouteMode.MaxChance);
    var essAnyOpt = cmpEssAny.Routes.First(r => r.Id == "essence-greater");
    var essT1Opt = cmpEssT1.Routes.First(r => r.Id == "essence-greater");
    Check("v20 essence any tier is 100% ranked", essAnyOpt.SuccessPct == 100 && !essAnyOpt.IsReferenceOnly);
    Check("v20 essence specific tier is reference-only null%", essT1Opt.IsReferenceOnly && essT1Opt.SuccessPct is null && !essT1Opt.IsMaxChance && !essT1Opt.IsBestValue);
    Check("v20 fracturing & vaal are reference-only", cmpMax.Routes.First(r => r.Id == "vaal").IsReferenceOnly);

    // 5. Strict tier matching + partial match + dynamic threshold + weak-tier replacement
    var tierSess = new CraftSession("Rare", 1, 1,
        new[] { new SessionMod("Suffix", "+18% to Fire Resistance", 5, "FireResistance"), new SessionMod("Prefix", "+50 to maximum Life", 4, "IncreasedLife") },
        new[] { (frT2Target, 5.0) }, classKey: "gloves_str", itemLevel: 82);
    Check("v20 T5 < T2+ is partial not done", !tierSess.Targets[0].Done && tierSess.Targets[0].PartialMatchTier == 5 && tierSess.Targets[0].PartialMatchText.Contains("Fire"));
    Check("v20 lower MinTier to T5+ marks done", tierSess.SetTargetTier(frT2Target, 5) && tierSess.Targets[0].Done && tierSess.Targets[0].PartialMatchTier is null);
    Check("v20 raise MinTier back to T2+ marks partial again", tierSess.SetTargetTier(frT2Target, 2) && !tierSess.Targets[0].Done && tierSess.Targets[0].PartialMatchTier == 5);
    Check("v20 null-tier mod against T2+ is partial", !CraftSession.MatchesTarget(new SessionMod("Suffix", "+30% to Fire Resistance", null, "FireResistance"), frT2Target));

    var weakRoutes = RoutePlanner.Compare(tierSess.ToCraftState(), frT2Target, 5, slotPrices, RouteMode.MaxChance);
    var weakFm = weakRoutes.Routes.FirstOrDefault(r => r.Id == "forgemark-35");
    Check("v20 weak-tier allows Forgemark replacement", weakFm is not null && weakFm.SuccessPct is > 0 && weakFm.Detail.Contains("弱階目標詞"));
    var weakChaos = weakRoutes.Routes.FirstOrDefault(r => r.Id == "chaos-erasure");
    Check("v20 weak-tier allows Chaos+Erasure even with open slots", weakChaos is not null && weakChaos.SuccessPct is > 0);
    // Fractured weak-tier blocks Forgemark and gives Chaos+Erasure 0%
    Check("v20 toggle fractured weak target", tierSess.ToggleFractured(0) is null && tierSess.HasFractured);
    var fracWeakRoutes = RoutePlanner.Compare(tierSess.ToCraftState(), frT2Target, 5, slotPrices, RouteMode.MaxChance);
    Check("v20 fractured weak target blocks Forgemark", fracWeakRoutes.Routes.All(r => !r.Id.StartsWith("forgemark")));
    Check("v20 fractured weak target chaos 0%", fracWeakRoutes.Routes.First(r => r.Id == "chaos-erasure").SuccessPct == 0);
    Check("v20 fractured mod cannot be removed", tierSess.RemoveMod(0) is not null);
    Check("v20 fractured mod cannot be replaced", tierSess.ReplaceMod(0, "+40% to Fire Resistance", 1) is not null);
    Check("v20 cannot fracture second mod", tierSess.ToggleFractured(1) is not null);
    Check("v20 undo toggle fractured", tierSess.Undo() && !tierSess.HasFractured);

    // 6. Interactive editing + Undo/Reset preserving all flags and item metadata
    string fullMetaItemText = """
Item Class: Gloves
Rarity: Rare
Iron Grip
Titan Gauntlets
--------
Requirements:
Str: 67
--------
Item Level: 82
--------
{ Implicit Modifier }
+12% to Lightning Resistance
--------
{ Rune Modifier }
+10% to Cold Resistance
--------
{ Prefix Modifier "Stalwart" (Tier: 3) }
+70 to maximum Life
{ Prefix Modifier "Essence" (Tier: 2) }
+100 to Armour (essence)
{ Suffix Modifier "of the Kiln" (Tier: 5) }
+18% to Fire Resistance
{ Desecrated Suffix Modifier (Tier: 3) }
+25 to Strength
""";
    var metaItem = ItemParser.Parse(fullMetaItemText);
    var metaSess = CraftSession.FromItem(metaItem, new[] { (frT2Target, 5.0) });
    Check("v20 FromItem preserves meta/implicit/rune/essence",
        metaSess.ItemName == "Iron Grip" && metaSess.ImplicitMods.Count == 1 && metaSess.RuneMods.Count == 1
        && metaSess.HasEssenceMod && metaSess.DesecratedCount == 1);
    Check("v20 desecrated mod cannot be fractured", metaSess.ToggleFractured(3) is not null);
    Check("v20 UpdateMod upgrades T5->T1 marks done", metaSess.UpdateMod(2, "+46% to Fire Resistance", 1, "FireResistance") is null && metaSess.Targets[0].Done);
    Check("v20 Undo UpdateMod restores partial", metaSess.Undo() && !metaSess.Targets[0].Done && metaSess.Targets[0].PartialMatchTier == 5);
    Check("v20 ReplaceMod marks fractured & hits target", metaSess.ReplaceMod(2, "+44% to Fire Resistance", 1, "FireResistance", markFractured: true) is null && metaSess.HasFractured && metaSess.Targets[0].Done);
    Check("v20 RemoveMod essence clears HasEssenceMod", metaSess.RemoveMod(1) is null && !metaSess.HasEssenceMod && metaSess.OpenPrefix == 2);
    Check("v20 Reset restores full initial metadata and flags",
        TestResetHelper(metaSess) && metaSess.ItemName == "Iron Grip" && metaSess.ImplicitMods.Count == 1
        && metaSess.HasEssenceMod && !metaSess.HasFractured && metaSess.DesecratedCount == 1 && metaSess.OpenPrefix == 1);
    Check("v20 ApplyResult supports isDesecrated & isEssence",
        TestApplyFlags());

    // 7. Dynamic Planner + routeOverrides + SimulateDynamicCost + single-use advancement
    var dynPrices = new CurrencyPrices
    {
        Exalted = 1, GreaterExalted = 3, PerfectExalted = 12, OmenSinistral = 2, OmenDextral = 2,
        BoneJawbone = 2, BoneAncientJawbone = 15, OmenNecromancy = 3, OmenNecromancyDextral = 3, OmenEchoes = 8,
        ForgemarkSanguineIron = 20, ForgemarkSovereignIron = 80, Divine = 50,
    };
    var dynState = new CraftState
    {
        Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 1, TotalMods = 3,
        ClassKey = "two_hand_swords", ItemLevel = 80,
        PresentFamilies = new() { "IncreasedAccuracy", "Strength" },
        PrefixMods = 1, SuffixMods = 2,
    };
    var dynTargets = new List<(CraftTarget, double)> { (pfx, 10), (flatPfx, 10) };
    var dynPlan = Planner.BuildDynamic(dynState, dynTargets, dynPrices, RouteMode.MaxChance);
    Check("v20 BuildDynamic step0 picks desecrated-echoes with real icons",
        dynPlan.Steps[0].SelectedRouteId == "desecrated-echoes"
        && dynPlan.Steps[0].MaterialIds.Contains("bone-jawbone")
        && dynPlan.Steps[0].MaterialIds.Contains("omen-necromancy")
        && dynPlan.Steps[0].MaterialIds.Contains("omen-echoes"));
    Check("v20 BuildDynamic advances DesecratedCount so step1 has no desecrated",
        dynPlan.Steps[1].RouteOptions.All(r => !r.Id.StartsWith("desecrated")));
    Check("v20 BuildDynamic step0 Forgemark uses Sanguine Iron icon",
        dynPlan.Steps[0].RouteOptions.First(r => r.Id == "forgemark-35").IconIds.Contains("forgemark-sanguine-iron"));
    var dynPlanOv = Planner.BuildDynamic(dynState, dynTargets, dynPrices, RouteMode.MaxChance,
        routeOverrides: new Dictionary<int, string> { [0] = "exalt-plain" });
    Check("v20 routeOverrides changes step0 route and expected cost",
        dynPlanOv.Steps[0].SelectedRouteId == "exalt-plain"
        && Math.Abs(dynPlanOv.Steps[0].AttemptCostChaos!.Value - 1.0) < 1e-9
        && dynPlanOv.TotalExpectedChaos != dynPlan.TotalExpectedChaos);
    var (_, _, simDynDefault) = Planner.SimulateDynamicCost(dynState, dynTargets, dynPrices, RouteMode.MaxChance, trials: 4000, seed: 7);
    var (_, _, simDynPlain) = Planner.SimulateDynamicCost(dynState, dynTargets, dynPrices, RouteMode.MaxChance,
        routeOverrides: new Dictionary<int, string> { [0] = "exalt-plain" }, trials: 4000, seed: 7);
    Check("v20 SimulateDynamicCost responds to routeOverrides", Math.Abs(simDynDefault - simDynPlain) > 1.0);
    // Forgemark override advances HasFractured so step1 has no Forgemark
    var dynFmOv = Planner.BuildDynamic(dynState, dynTargets, dynPrices, RouteMode.MaxChance,
        routeOverrides: new Dictionary<int, string> { [0] = "forgemark-35" });
    Check("v20 Forgemark override advances HasFractured for step1",
        dynFmOv.Steps[1].RouteOptions.All(r => !r.Id.StartsWith("forgemark")));

    // 8. CraftAppBridge JSON contract & security tests
    string? clipStore = null;
    string? openedUrl = null;
    string? copiedText = null;
    var bridge = new CraftAppBridge(new BridgeServices
    {
        ReadClipboard = () => clipStore,
        WriteClipboard = t => copiedText = t,
        OpenExternalUrl = u => openedUrl = u,
        SearchFinishedAsync = (_, _, _) => Task.FromResult(new TradeResult
        {
            Total = 2, SearchUrl = "https://www.pathofexile.com/trade2/search/poe2/Test/abc",
            Listings = new() { new Listing("Test Sword", 10, "chaos", "acc", "ch", "hi") }
        }),
    });

    static JsonElement FirstState(List<string> msgs)
    {
        foreach (var m in msgs)
        {
            using var d = JsonDocument.Parse(m);
            if (d.RootElement.GetProperty("type").GetString() == "state")
                return d.RootElement.GetProperty("state").Clone();
        }
        throw new InvalidOperationException("No state message");
    }
    static bool HasToastWarn(List<string> msgs)
    {
        foreach (var m in msgs)
        {
            using var d = JsonDocument.Parse(m);
            if (d.RootElement.GetProperty("type").GetString() == "toast" && d.RootElement.GetProperty("warn").GetBoolean())
                return true;
        }
        return false;
    }

    var initSt = FirstState(bridge.ProcessMessageJson("{\"type\":\"init\",\"reqId\":\"r1\"}"));
    Check("v20 bridge 47 unique canonical price keys",
        CraftAppBridge.CanonicalPriceKeys.Count == 47 && CraftAppBridge.CanonicalPriceKeys.Distinct().Count() == 47
        && initSt.GetProperty("prices").GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray()).Count() == 47);
    Check("v20 bridge materials has 56+1 (incl homogenising hasIcon=false)",
        initSt.GetProperty("materials").EnumerateObject().Count() == 57
        && initSt.GetProperty("materials").GetProperty("omen-homogenising").GetProperty("hasIcon").GetBoolean() == false
        && initSt.GetProperty("materials").GetProperty("forgemark-raw-bloodstone").GetProperty("hasIcon").GetBoolean() == true);

    // 0009 small item #2: jewel price slot independent from hide price
    bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"forgemark-scarlet-hide\",\"value\":5}");
    var priceSt = FirstState(bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"forgemark-raw-bloodstone\",\"value\":0}"));
    var fmItems = priceSt.GetProperty("prices").GetProperty("groups").EnumerateArray()
        .First(g => g.GetProperty("id").GetString() == "forgemark" || g.GetProperty("id").GetString() == "forgemarks")
        .GetProperty("items").EnumerateArray().ToList();
    Check("v20 jewel price slot not filled by Hide",
        fmItems.First(x => x.GetProperty("key").GetString() == "forgemark-raw-bloodstone").GetProperty("value").ValueKind == JsonValueKind.Null);

    // setPrice rejects negative / NaN / invalid key
    Check("v20 bridge setPrice rejects negative", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":-5}")));
    Check("v20 bridge setPrice rejects invalid key", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"bogus\",\"value\":5}")));

    // openUrl strict whitelist
    Check("v20 openUrl blocks javascript:", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"javascript:alert(1)\"}")) && openedUrl is null);
    Check("v20 openUrl blocks file://", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"file:///etc/passwd\"}")) && openedUrl is null);
    Check("v20 openUrl blocks evil subdomain spoof", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"https://www.pathofexile.com.evil.com/\"}")) && openedUrl is null);
    Check("v20 openUrl blocks http github", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"http://github.com/a/b\"}")) && openedUrl is null);
    Check("v20 openUrl allows official poe trade", !HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"https://www.pathofexile.com/trade2/search/poe2\"}")) && openedUrl == "https://www.pathofexile.com/trade2/search/poe2");

    // parseItem + checkFinished + F5 clear cache on new parseItem
    var parsePayload = JsonSerializer.Serialize(new { type = "parseItem", text = fullMetaItemText });
    var parsedSt = FirstState(bridge.ProcessMessageJson(parsePayload));
    Check("v20 bridge parseItem uses fam: targetId",
        parsedSt.GetProperty("availableAffixes").EnumerateArray().All(a => a.GetProperty("id").GetString()!.StartsWith("fam:")));
    Check("v20 bridge toggleTarget + setTargetTier",
        FirstState(bridge.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:FireResistance\",\"checked\":true}"))
            .GetProperty("targets").GetArrayLength() == 1
        && FirstState(bridge.ProcessMessageJson("{\"type\":\"setTargetTier\",\"id\":\"fam:FireResistance\",\"minTier\":2}"))
            .GetProperty("targets")[0].GetProperty("partialMatchTier").GetInt32() == 5);
    var tradeSt = FirstState(bridge.ProcessMessageJson("{\"type\":\"checkFinished\"}"));
    Check("v20 bridge checkFinished sets cheapestChaos", tradeSt.GetProperty("trade").GetProperty("cheapestChaos").GetDouble() == 10);
    var reParsedSt = FirstState(bridge.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = sample })));
    Check("v20 bridge parseItem clears finished cache (F5)", reParsedSt.GetProperty("trade").GetProperty("cheapestChaos").ValueKind == JsonValueKind.Null);

    // Bridge interactive mod edits, route override, undo, reset, clipboard prompt, copyText
    bridge.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:ColdResistance\",\"checked\":true}");
    bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":2}");
    bridge.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"omen-dextral\",\"value\":3}");
    Check("v20 bridge addMod works", !HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"addMod\",\"side\":\"Prefix\",\"text\":\"+150% increased Physical Damage\"}")));
    Check("v20 bridge updateMod works", FirstState(bridge.ProcessMessageJson("{\"type\":\"updateMod\",\"index\":0,\"text\":\"+85 to maximum Life\",\"tier\":2}"))
        .GetProperty("item").GetProperty("mods")[0].GetProperty("tier").GetInt32() == 2);
    Check("v20 bridge toggleFractured works", FirstState(bridge.ProcessMessageJson("{\"type\":\"toggleFractured\",\"index\":0}"))
        .GetProperty("item").GetProperty("hasFractured").GetBoolean());
    Check("v20 bridge removeMod rejects fractured", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"removeMod\",\"index\":0}")));
    Check("v20 bridge replaceMod rejects fractured", HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"replaceMod\",\"index\":0,\"text\":\"+100 Life\"}")));
    Check("v20 bridge undo works", !FirstState(bridge.ProcessMessageJson("{\"type\":\"undo\"}")).GetProperty("item").GetProperty("hasFractured").GetBoolean());
    Check("v20 bridge reset works", FirstState(bridge.ProcessMessageJson("{\"type\":\"reset\"}")).GetProperty("log").GetArrayLength() == 0);
    bridge.ProcessMessageJson("{\"type\":\"toggleClipboardWatch\",\"enabled\":true}");
    clipStore = sample;
    Check("v20 bridge dismissClipboardPrompt ok", !HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"dismissClipboardPrompt\"}")));
    Check("v20 bridge copyText works", !HasToastWarn(bridge.ProcessMessageJson("{\"type\":\"copyText\",\"text\":\"hello\"}")) && copiedText == "hello");
    var manualFallback = FirstState(bridge.ProcessMessageJson("{\"type\":\"setManualState\",\"rarity\":\"Rare\",\"openPrefix\":2,\"openSuffix\":1,\"totalMods\":3,\"itemLevel\":null,\"classKey\":\"\"}"));
    Check("v20 bridge manual fallback uses cat: targetId",
        manualFallback.GetProperty("availableAffixes").EnumerateArray().All(a => a.GetProperty("id").GetString()!.StartsWith("cat:")));

    // Bridge selectRoute, runSimulation, fetchPrices failure preservation, syncItem, setManualState guard
    var bridge2 = new CraftAppBridge(new BridgeServices
    {
        FetchPricesAsync = _ => Task.FromResult(new MaterialPriceResult { Error = "HTTP 429" }),
        ReadClipboard = () => sample,
    });
    bridge2.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":7}");
    var fetchFailMsgs = bridge2.ProcessMessageJson("{\"type\":\"fetchPrices\"}");
    var afterFailSt = FirstState(fetchFailMsgs);
    var exPriceVal = afterFailSt.GetProperty("prices").GetProperty("groups").EnumerateArray()
        .First(g => g.GetProperty("id").GetString() == "currency")
        .GetProperty("items").EnumerateArray()
        .First(i => i.GetProperty("key").GetString() == "exalted")
        .GetProperty("value").GetDouble();
    Check("v20 bridge fetchPrices failure preserves manual price", HasToastWarn(fetchFailMsgs) && exPriceVal == 7);
    Check("v20 bridge syncItem rejects text without side info",
        HasToastWarn(bridge2.ProcessMessageJson("{\"type\":\"syncItem\",\"text\":\"Rarity: Rare\\nNo side info\"}")));
    bridge2.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = fullMetaItemText }));
    bridge2.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:LightningResistance\",\"checked\":true}");
    bridge2.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":2}");
    bridge2.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"omen-dextral\",\"value\":3}");
    bridge2.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"bone-rib\",\"value\":1}");
    bridge2.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"omen-necromancy-dextral\",\"value\":2}");
    var selSt = FirstState(bridge2.ProcessMessageJson("{\"type\":\"selectRoute\",\"stepIndex\":0,\"routeId\":\"exalt-plain\"}"));
    Check("v20 bridge selectRoute overrides step0 and activeRoutes",
        selSt.GetProperty("plan").GetProperty("steps")[0].GetProperty("selectedRouteId").GetString() == "exalt-plain"
        && selSt.GetProperty("activeRoutes").GetProperty("recommendedId").GetString() == "exalt-plain");
    Check("v20 bridge selectRoute rejects reference-only vaal",
        HasToastWarn(bridge2.ProcessMessageJson("{\"type\":\"selectRoute\",\"stepIndex\":0,\"routeId\":\"vaal\"}")));
    var simSt = FirstState(bridge2.ProcessMessageJson("{\"type\":\"runSimulation\"}"));
    Check("v20 bridge runSimulation populates simulation",
        simSt.GetProperty("simulation").ValueKind == JsonValueKind.Object
        && simSt.GetProperty("simulation").GetProperty("p90").GetDouble() >= simSt.GetProperty("simulation").GetProperty("median").GetDouble());
    bridge2.ProcessMessageJson("{\"type\":\"addMod\",\"side\":\"Prefix\",\"text\":\"+50 to maximum Mana\"}");
    Check("v20 bridge setManualState blocked while log > 0",
        HasToastWarn(bridge2.ProcessMessageJson("{\"type\":\"setManualState\",\"rarity\":\"Rare\",\"openPrefix\":2,\"openSuffix\":1,\"totalMods\":3}")));
    Check("v20 bridge clipboardItemDetected helper works",
        bridge2.ProcessMessageJson("{\"type\":\"toggleClipboardWatch\",\"enabled\":true}").Count > 0
        && bridge2.TryDetectClipboardItem(sample)?.Contains("clipboardItemDetected") == true
        && bridge2.TryDetectClipboardItem(sample) is null); // deduped

    // 0009 small item #1: jewel ilvl warning returns cleanly with Raw Bloodstone
    var jwlWarn = AffixDb.Ilvl64StrategyWarning("jewel_ruby", 40, slotPrices);
    Check("v20 jewel ilvl warning mentions Raw Bloodstone & Cranium",
        jwlWarn is not null && jwlWarn.Contains("Raw Bloodstone") && jwlWarn.Contains("Cranium"));

    // All non-homogenising icon IDs used in RoutePlanner/Planner exist in MaterialCatalog
    var jwlPfxs = AffixDb.Classes["jewel_ruby"].Families.Where(f => f.Side == "Prefix").Take(2).ToList();
    var jwlCmpV20 = RoutePlanner.Compare(
        new CraftState { Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, ClassKey = "jewel_ruby", ItemLevel = 75, PresentFamilies = new() { jwlPfxs[0].Family } },
        new CraftTarget(jwlPfxs[1].Tiers[0].TextEn, "Prefix", "", "", jwlPfxs[1].Family),
        5, new CurrencyPrices { Exalted = 1, ForgemarkRawBloodstone = 6 }, RouteMode.MaxChance);
    var allRouteIcons = cmpMax.Routes.Concat(cmpFrT2.Routes).Concat(jwlCmpV20.Routes)
        .SelectMany(r => r.IconIds).Distinct().ToList();
    Check("v20 all route icons exist in MaterialCatalog (except omen-homogenising badge)",
        allRouteIcons.All(id => id == "omen-homogenising" || MaterialCatalog.HasIcon(id)));
    var dynAllIcons = dynPlan.Steps.SelectMany(st => st.MaterialIds).Concat(dynPlan.Steps.SelectMany(st => st.FailOptions).SelectMany(fo => fo.MaterialIds)).Distinct().ToList();
    Check("v20 all dynamic plan step/fail icons exist in MaterialCatalog (except omen-homogenising badge)",
        dynAllIcons.All(id => id == "omen-homogenising" || MaterialCatalog.HasIcon(id)));
    Check("v20 jewel Raw Bloodstone uses real forgemark-raw-bloodstone icon",
        jwlCmpV20.Routes.First(r => r.Id == "forgemark-raw-bloodstone").IconIds.Contains("forgemark-raw-bloodstone"));

    // ---------- O Independent Review + E2E Regression Tests ----------
    // High #3: Reset & Undo restore real pool probPct (never stuck at 0%)
    {
        var b3 = new CraftAppBridge();
        string swordItem = """
Item Class: Two Hand Swords
Rarity: Rare
Test Blade
Reaver Sword
--------
Item Level: 82
--------
{ Prefix Modifier "Heavy" (Tier: 3) }
+218 to Accuracy Rating
{ Suffix Modifier "of the Brute" (Tier: 3) }
+25 to Strength
""";
        var s0 = FirstState(b3.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = swordItem })));
        var s1 = FirstState(b3.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:LocalPhysicalDamagePercent\",\"checked\":true}"));
        double origProb = s1.GetProperty("targets")[0].GetProperty("probPct").GetDouble();
        var sAdd = FirstState(b3.ProcessMessageJson("{\"type\":\"addMod\",\"side\":\"Prefix\",\"text\":\"+150% increased Physical Damage\",\"tier\":2,\"family\":\"LocalPhysicalDamagePercent\"}"));
        double afterHitProb = sAdd.GetProperty("targets")[0].GetProperty("probPct").GetDouble();
        var sUndo = FirstState(b3.ProcessMessageJson("{\"type\":\"undo\"}"));
        double afterUndoProb = sUndo.GetProperty("targets")[0].GetProperty("probPct").GetDouble();
        b3.ProcessMessageJson("{\"type\":\"addMod\",\"side\":\"Prefix\",\"text\":\"+150% increased Physical Damage\",\"tier\":2,\"family\":\"LocalPhysicalDamagePercent\"}");
        var sReset = FirstState(b3.ProcessMessageJson("{\"type\":\"reset\"}"));
        double afterResetProb = sReset.GetProperty("targets")[0].GetProperty("probPct").GetDouble();
        Check("O#3 Undo & Reset restore original target probPct (not 0%)",
            origProb > 10 && afterHitProb == 0
            && Math.Abs(afterUndoProb - origProb) < 1e-6
            && Math.Abs(afterResetProb - origProb) < 1e-6);

        // Medium #8: meta.stateVersion strictly monotonic
        long v0 = s0.GetProperty("meta").GetProperty("stateVersion").GetInt64();
        long v1 = s1.GetProperty("meta").GetProperty("stateVersion").GetInt64();
        long vAdd = sAdd.GetProperty("meta").GetProperty("stateVersion").GetInt64();
        long vUndo = sUndo.GetProperty("meta").GetProperty("stateVersion").GetInt64();
        long vReset = sReset.GetProperty("meta").GetProperty("stateVersion").GetInt64();
        Check("O#8 meta.stateVersion strictly monotonic", v0 < v1 && v1 < vAdd && vAdd < vUndo && vUndo < vReset);
    }

    // Medium #4: Magic ilvl 82 two-hand sword PhysicalDamage T2+ -> consistent summary + essence-greater reference
    {
        var b4 = new CraftAppBridge();
        string magicSword = """
Item Class: Two Hand Swords
Rarity: Magic
Keen Reaver Sword
--------
Item Level: 82
--------
{ Suffix Modifier "of the Brute" (Tier: 3) }
+25 to Strength
""";
        b4.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = magicSword }));
        b4.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:PhysicalDamage\",\"checked\":true}");
        b4.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":1}");
        b4.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"omen-sinistral\",\"value\":2}");
        b4.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"essence\",\"value\":5}");
        var st4 = FirstState(b4.ProcessMessageJson("{\"type\":\"setTargetTier\",\"id\":\"fam:PhysicalDamage\",\"minTier\":2}"));
        var ar = st4.GetProperty("activeRoutes");
        string arSummary = ar.GetProperty("summary").GetString() ?? "";
        string arRecId = ar.GetProperty("recommendedId").GetString() ?? "";
        var arRoutes = ar.GetProperty("routes").EnumerateArray().ToList();
        var recRoute = arRoutes.FirstOrDefault(r => r.GetProperty("id").GetString() == arRecId);
        var essRoute = arRoutes.FirstOrDefault(r => r.GetProperty("id").GetString() == "essence-greater");
        Check("O#4 Magic T2+ activeRoutes summary matches recommended route and includes essence-greater ref",
            recRoute.ValueKind == JsonValueKind.Object
            && arSummary.Contains(recRoute.GetProperty("name").GetString()!)
            && essRoute.ValueKind == JsonValueKind.Object
            && essRoute.GetProperty("isReferenceOnly").GetBoolean());
    }

    // Medium #5: PlanStepDto.targetId points precisely to the remaining target (Suffix) when Prefix target is already Done
    {
        var b5 = new CraftAppBridge();
        string itemWithLife = """
Item Class: Gloves
Rarity: Rare
Test Gloves
Titan Gauntlets
--------
Requirements:
Str: 67
--------
Item Level: 82
--------
{ Prefix Modifier "Stalwart" (Tier: 2) }
+85 to maximum Life
""";
        b5.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = itemWithLife }));
        b5.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:IncreasedLife\",\"checked\":true}");
        var st5 = FirstState(b5.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:FireResistance\",\"checked\":true}"));
        var step0 = st5.GetProperty("plan").GetProperty("steps").EnumerateArray()
            .First(s => !s.GetProperty("optional").GetBoolean() && s.GetProperty("targetIndex").ValueKind == JsonValueKind.Number);
        Check("O#5 PlanStepDto.targetId matches remaining suffix target",
            step0.GetProperty("targetIndex").GetInt32() == 0
            && step0.GetProperty("targetId").GetString() == "fam:FireResistance"
            && st5.GetProperty("targets")[0].GetProperty("done").GetBoolean());
    }

    // Medium #6: CostFirst returns Recommended == null when all priced routes are TooExpensive even if an unpriced route exists
    {
        var cmpAllPricedExp = RoutePlanner.Rank(new List<RouteOption>
        {
            new("a", "Priced A", new[] { "exalted" }, 10, 100, "", ""),
            new("b", "Priced B", new[] { "exalted" }, 20, 500, "", ""),
            new("u", "Unpriced U", new[] { "chaos" }, 15, null, "", ""),
        }, RouteMode.CostFirst, cheapestFinishedChaos: 50);
        Check("O#6 CostFirst does not pick unpriced route when all priced routes exceed cap",
            cmpAllPricedExp.Recommended is null && cmpAllPricedExp.Summary.Contains("買成品"));
    }

    // Medium #7: openUrl blocks UserInfo and non-default port
    {
        string? opened = null;
        var b7 = new CraftAppBridge(new BridgeServices { OpenExternalUrl = u => opened = u });
        Check("O#7 openUrl blocks user:pass@github.com",
            HasToastWarn(b7.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"https://user:pass@github.com/a/b\"}")) && opened is null);
        Check("O#7 openUrl blocks non-default port :8443",
            HasToastWarn(b7.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"https://github.com:8443/a/b\"}")) && opened is null);
        Check("O#7 openUrl allows clean https default port",
            !HasToastWarn(b7.ProcessMessageJson("{\"type\":\"openUrl\",\"url\":\"https://github.com/a/b\"}")) && opened == "https://github.com/a/b");
    }

    // Low #10: Ring ilvl 75 FireResistance T1 unreachable 0% step has expectedCostChaos == null
    {
        var b10 = new CraftAppBridge();
        string ring75 = """
Item Class: Rings
Rarity: Rare
Low Ring
Iron Ring
--------
Item Level: 75
--------
{ Prefix Modifier "Stalwart" (Tier: 2) }
+55 to maximum Life
""";
        b10.ProcessMessageJson(JsonSerializer.Serialize(new { type = "parseItem", text = ring75 }));
        b10.ProcessMessageJson("{\"type\":\"toggleTarget\",\"id\":\"fam:FireResistance\",\"checked\":true}");
        b10.ProcessMessageJson("{\"type\":\"setPrice\",\"key\":\"exalted\",\"value\":2}");
        var st10 = FirstState(b10.ProcessMessageJson("{\"type\":\"setTargetTier\",\"id\":\"fam:FireResistance\",\"minTier\":1}"));
        var step0 = st10.GetProperty("plan").GetProperty("steps").EnumerateArray()
            .First(s => !s.GetProperty("optional").GetBoolean() && s.GetProperty("targetIndex").ValueKind == JsonValueKind.Number);
        Check("O#10 unreachable 0% step expectedCostChaos is null",
            step0.GetProperty("expectedCostChaos").ValueKind == JsonValueKind.Null);
    }

    // Low #17: chaos-erasure deducts fractured mod on same side; exalt-homogenising has omen-homogenising icon;
    //          desecrated-echoes uses 1-(1-p*pTier)^2; reforge-bench resets slot counts
    {
        var fracSideState = new CraftState
        {
            Rarity = "Rare", OpenPrefix = 0, OpenSuffix = 1, TotalMods = 5,
            ClassKey = "gloves_str", ItemLevel = 82,
            PrefixMods = 3, SuffixMods = 2,
            HasFractured = true, FracturedPrefixMods = 1,
            PresentFamilies = new() { "IncreasedAccuracy", "IncreasedArmour", "IncreasedMana" },
            FracturedFamilies = new() { "IncreasedAccuracy" },
        };
        var lifeTgt = new CraftTarget("最大生命", "Prefix", "", "", "IncreasedLife");
        var fracCmp = RoutePlanner.Compare(fracSideState, lifeTgt, 10, new CurrencyPrices { Chaos = 1, OmenErasure = 5 }, RouteMode.MaxChance);
        var ce = fracCmp.Routes.First(r => r.Id == "chaos-erasure");
        var poolProbLife = AffixDb.PoolProbability("gloves_str", 82, "IncreasedLife", fracSideState.PresentFamilies, 0, 1, true)!.ProbPct;
        // 3 prefix mods - 1 fractured = 2 removable -> removeOk = (2-1)/2 = 0.5 (not 2/3)
        Check("O#17 chaos-erasure deducts fractured mod on same side",
            ce.SuccessPct is { } cep && Math.Abs(cep - 0.5 * poolProbLife) < 1e-6 && ce.Detail.Contains("破裂詞"));

        Check("O#17 exalt-homogenising includes omen-homogenising icon ID",
            R(cmpMax, "exalt-homogenising").IconIds.Contains("omen-homogenising"));

        var (condP, _, _) = RoutePlanner.TierConditionalProb("gloves_str", 82, "FireResistance", 0, 2);
        var normalFrPool = AffixDb.PoolProbability("gloves_str", 82, "FireResistance", Array.Empty<string>(), 1, 1, true, maxTier: 2)!.PoolFamilies;
        double expectedEcho = (1.0 - Math.Pow(1.0 - (3.0 / normalFrPool) * condP, 2)) * 100.0;
        var actualEcho = cmpFrT2.Routes.First(r => r.Id == "desecrated-echoes").SuccessPct!.Value;
        Check("O#17 desecrated-echoes uses 1-(1-(3/N)*pTier)^2",
            Math.Abs(actualEcho - expectedEcho) < 1e-6);

        var rbPlan = Planner.BuildDynamic(dynState, dynTargets, dynPrices, RouteMode.MaxChance,
            routeOverrides: new Dictionary<int, string> { [0] = "reforge-bench" });
        // After reforge-bench on step 0 (prefix target), item resets to fresh 1P/0S (2 open P, 3 open S), so step 1 has both sides open -> exalt-omen exists!
        Check("O#17 reforge-bench resets slot counts for step1",
            rbPlan.Steps[1].RouteOptions.Any(r => r.Id == "exalt-omen")
            && rbPlan.Steps[1].RouteOptions.Any(r => r.Id.StartsWith("desecrated")));
    }

    // 任務 0010 覆核跟進 #1: 珠寶／Waystone／Tablet 明文排除 Greater/Perfect 崇高（唔靠 affixes.json ilvl=1 副作用）
    {
        foreach (var blocked in new[] { "jewel_ruby", "jewel_sapphire", "jewel_emerald", "jewel", "waystone", "waystones", "Waystone", "tablet", "tablets", "Tablet" })
            Check($"0010-f1 AllowsTieredExalted false for {blocked}", !RoutePlanner.AllowsTieredExalted(blocked));
        foreach (var allowed in new[] { "two_hand_swords", "rings", "amulets", "gloves_str", "belts", "body_armours_int" })
            Check($"0010-f1 AllowsTieredExalted true for {allowed}", RoutePlanner.AllowsTieredExalted(allowed));

        var jwlState82 = new CraftState
        {
            Rarity = "Rare", OpenPrefix = 1, OpenSuffix = 1, TotalMods = 2,
            ClassKey = "jewel_ruby", ItemLevel = 82, PrefixMods = 1, SuffixMods = 1,
            PresentFamilies = new() { "IncreasedArmour", "FireResistance" },
        };
        var aoeTgt = new CraftTarget("範圍效果", "Prefix", "", "", "AreaOfEffect");
        var jwlPrices = new CurrencyPrices { Exalted = 0.05, GreaterExalted = 2, PerfectExalted = 80, OmenSinistral = 1.3, ForgemarkRawBloodstone = 8 };
        var jwlCmp = RoutePlanner.Compare(jwlState82, aoeTgt, 5, jwlPrices, RouteMode.MaxChance);
        Check("0010-f1 jewel ilvl82 has plain/omen exalt but NO exalt-35/exalt-50",
            jwlCmp.Routes.Any(r => r.Id == "exalt-plain")
            && jwlCmp.Routes.Any(r => r.Id == "exalt-omen")
            && jwlCmp.Routes.All(r => r.Id is not ("exalt-35" or "exalt-50")));

        var (_, jwlEffDetail, _, _) = Planner.EffectiveProb(jwlState82, aoeTgt, 5, jwlState82.PresentFamilies, 1, 1, true);
        Check("0010-f1 EffectiveProb jewel ilvl82 omits Greater/Perfect Exalted",
            !jwlEffDetail.Contains("Greater 崇高石") && !jwlEffDetail.Contains("Perfect 崇高石"));

        foreach (var futureClass in new[] { "waystone", "tablet" })
        {
            var fcState = new CraftState { Rarity = "Rare", OpenPrefix = 2, OpenSuffix = 2, TotalMods = 2, ClassKey = futureClass, ItemLevel = 82, PrefixMods = 1, SuffixMods = 1 };
            var fcCmp = RoutePlanner.Compare(fcState, aoeTgt, 5, jwlPrices, RouteMode.MaxChance);
            Check($"0010-f1 future class {futureClass} excludes exalt-35/exalt-50",
                fcCmp.Routes.Any(r => r.Id == "exalt-plain")
                && fcCmp.Routes.All(r => r.Id is not ("exalt-35" or "exalt-50")));
        }

        Check("0010-f1 Icons.cs exalted-greater/perfect note exclusion",
            MaterialCatalog.Find("exalted-greater")!.Mechanics.Contains("珠寶")
            && MaterialCatalog.Find("exalted-greater")!.Mechanics.Contains("Waystone")
            && MaterialCatalog.Find("exalted-perfect")!.Mechanics.Contains("Tablet"));
    }

    // ---------- 0010-v201: WebView2 black-screen fix host options & recovery limiter ----------
    {
        Check("0010-v201 default browser args disable GPU & GPU compositing",
            WebViewHostOptions.BuildBrowserArguments(null, _ => null) == "--disable-gpu --disable-gpu-compositing");
        Check("0010-v201 default user data subfolder is WebView2",
            WebViewHostOptions.UserDataSubfolder(null, _ => null) == "WebView2");
        Check("0010-v201 --gpu flag returns null browser args",
            WebViewHostOptions.BuildBrowserArguments(new[] { "--gpu" }, _ => null) is null);
        Check("0010-v201 --gpu flag uses separate WebView2-gpu subfolder",
            WebViewHostOptions.UserDataSubfolder(new[] { "--GPU" }, _ => null) == "WebView2-gpu");
        Check("0010-v201 env var POE2_ADVISOR_USE_GPU=1 enables GPU rendering",
            WebViewHostOptions.UseGpuRendering(Array.Empty<string>(), k => k == WebViewHostOptions.UseGpuEnvVar ? "1" : null));
        Check("0010-v201 env var POE2_ADVISOR_USE_GPU=true enables GPU rendering",
            WebViewHostOptions.UseGpuRendering(Array.Empty<string>(), k => k == WebViewHostOptions.UseGpuEnvVar ? " true " : null));
        Check("0010-v201 env var POE2_ADVISOR_USE_GPU=0 stays in software mode",
            !WebViewHostOptions.UseGpuRendering(Array.Empty<string>(), k => k == WebViewHostOptions.UseGpuEnvVar ? "0" : null));

        var fakeNow = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        var limiter = new WebViewRecoveryLimiter(maxAttempts: 3, window: TimeSpan.FromSeconds(60), utcNow: () => fakeNow);
        bool a1 = limiter.TryAcquire();
        bool a2 = limiter.TryAcquire();
        bool a3 = limiter.TryAcquire();
        bool a4 = limiter.TryAcquire();
        fakeNow = fakeNow.AddSeconds(61);
        bool a5 = limiter.TryAcquire();
        Check("0010-v201 WebViewRecoveryLimiter allows 3 attempts, blocks 4th in 60s, recovers after window",
            a1 && a2 && a3 && !a4 && a5 && limiter.RecentCount == 1);

        var sz4k = WebViewHostOptions.ComputeInitialWindowSize(3840, 2112, 144);
        Check("0010-v201 ComputeInitialWindowSize 4K 144 DPI scales cleanly inside work area",
            sz4k.Width == 2040 && sz4k.Height == 1260);
        var sz1080 = WebViewHostOptions.ComputeInitialWindowSize(1920, 1040, 96);
        Check("0010-v201 ComputeInitialWindowSize 1080p 96 DPI fits work area",
            sz1080.Width == 1360 && sz1080.Height == 840);
        var szSmall = WebViewHostOptions.ComputeInitialWindowSize(1000, 640, 96);
        Check("0010-v201 ComputeInitialWindowSize clamps safely on small screen",
            szSmall.Width == 960 && szSmall.Height == 600);
        var szEmpty = WebViewHostOptions.ComputeInitialWindowSize(0, 0, 96);
        Check("0010-v201 ComputeInitialWindowSize empty work area falls back to 1600x960",
            szEmpty.Width == 1600 && szEmpty.Height == 960);

        Check("0010-v201 ShouldSyncWebViewBounds false when minimized or zero size",
            !WebViewHostOptions.ShouldSyncWebViewBounds(true, 1200, 800)
            && !WebViewHostOptions.ShouldSyncWebViewBounds(false, 0, 800)
            && !WebViewHostOptions.ShouldSyncWebViewBounds(false, 1200, 0)
            && WebViewHostOptions.ShouldSyncWebViewBounds(false, 1200, 800));

        Check("0010-v201 UpdateLogic.CurrentVersion is 2.0.1 and newer than 2.0.0",
            UpdateLogic.CurrentVersion == "2.0.1" && UpdateLogic.IsNewer("2.0.1", "2.0.0"));
    }
}

static bool TestResetHelper(CraftSession s) { s.Reset(); return true; }
static bool TestApplyFlags()
{
    var s = new CraftSession("Rare", 2, 2);
    if (s.ApplyResult("Prefix", "+50 最大生命", 3, "IncreasedLife", "褻瀆", isDesecrated: true) is not null) return false;
    if (s.DesecratedCount != 1) return false;
    if (s.ApplyResult("Prefix", "+40 最大魔力", 3, "IncreasedMana", "褻瀆2", isDesecrated: true) is null) return false; // duplicate rejected
    if (s.ApplyResult("Suffix", "+30% 火抗", 2, "FireResistance", "精髓", isEssence: true) is not null) return false;
    if (!s.HasEssenceMod) return false;
    if (s.ApplyResult("Suffix", "+20% 冰抗", 3, "ColdResistance", "精髓2", isEssence: true) is null) return false; // duplicate rejected
    return true;
}

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
