using PoE2CraftAdvisor;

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

// --- v1.4: game icons embedded + catalog ---
Check("icon catalog 34 materials", MaterialCatalog.All.Length == 34);
Check("all icons embedded", MaterialCatalog.All.All(m => MaterialCatalog.HasIcon(m.Id)));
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

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
