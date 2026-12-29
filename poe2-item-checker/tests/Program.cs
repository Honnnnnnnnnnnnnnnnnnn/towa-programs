using PoE2ItemChecker;

int pass = 0, fail = 0;
void Check(string name, bool cond, string detail = "")
{
    if (cond) { pass++; Console.WriteLine($"PASS {name} {detail}"); }
    else { fail++; Console.WriteLine($"FAIL {name} {detail}"); }
}

const string Preset = "萬兵之主·剔骨 (Master at Arms)";
Check("preset exists", BuildWeights.Presets.ContainsKey(Preset));
Check("old lightning preset gone", !BuildWeights.Presets.Keys.Any(k => k.Contains("閃電近戰")));

// 權重對照（v2.5 剔骨：火抗差19、混沌28、冰/電已滿75）
double Mult(string mod) => BuildWeights.Multiplier(Preset, "", mod);
Check("melee level 1.9", Mult("+2 to Level of all Melee Skills") == 1.9);
Check("physical 1.85", Mult("165% increased Physical Damage") == 1.85);
Check("max life 1.8", Mult("+78 to maximum Life") == 1.8);
Check("attack speed 1.75", Mult("15% increased Attack Speed") == 1.75);
Check("fire res 1.75", Mult("+32% to Fire Resistance") == 1.75, $"={Mult("+32% to Fire Resistance")}");
Check("chaos res 1.75", Mult("+27% to Chaos Resistance") == 1.75);
Check("armour 1.5", Mult("43% increased Armour") == 1.5);
Check("crit damage 1.5", Mult("+28% to Critical Damage Bonus") == 1.5);
Check("all ele res 1.5", Mult("+12% to all Elemental Resistances") == 1.5);
Check("leech 1.45", Mult("5% of Physical Damage Leeched as Life") == 1.45);
Check("movement 1.45", Mult("30% increased Movement Speed") == 1.45);
Check("fire res > lightning res", Mult("+32% to Fire Resistance") > Mult("+32% to Lightning Resistance"),
    $"{Mult("+32% to Fire Resistance")} > {Mult("+32% to Lightning Resistance")}");
Check("chaos res > cold res", Mult("+27% to Chaos Resistance") > Mult("+27% to Cold Resistance"));
Check("physical > lightning dmg", Mult("165% increased Physical Damage") > Mult("Adds 12 to 240 Lightning Damage"),
    $"{Mult("165% increased Physical Damage")} > {Mult("Adds 12 to 240 Lightning Damage")}");
Check("cold res low 0.7", Mult("+32% to Cold Resistance") == 0.7);
Check("lightning res low 0.7", Mult("+32% to Lightning Resistance") == 0.7);
Check("elemental dmg low 0.6", Mult("30% increased Elemental Damage") == 0.6);
Check("mana low 0.3", Mult("+60 to maximum Mana") == 0.3);
Check("accuracy low 0.4", Mult("+300 to Accuracy Rating") == 0.4);
Check("rarity low 0.5", Mult("20% increased Rarity of Items found") == 0.5);
Check("break armour not armour", Mult("Break Armour on Hit") == 0.6);
// 繁中權重
Check("TC fire res 1.75", Mult("+32% 火焰抗性") == 1.75);
Check("TC chaos res 1.75", Mult("+27% 混沌抗性") == 1.75);
Check("TC lightning res 0.7", Mult("+18% 閃電抗性") == 0.7);
Check("TC physical 1.85", Mult("165% 物理傷害") == 1.85);
Check("TC melee level 1.9", Mult("+2 近戰技能等級") == 1.9);

// Lam 手套範例（英文）：+2近戰/15%攻速/43%護甲/固有18%電抗 + 生命/火抗/混沌抗
string gloves = """
Item Class: Gloves
Rarity: Rare
Doom Grip
Expert Leatherscale Gloves
--------
Armour: 214 (augmented)
--------
Item Level: 82
--------
{ Implicit Modifier — Elemental, Lightning, Resistance }
+18(15-20)% to Lightning Resistance
{ Prefix Modifier "of the Boxer" (Tier: 1) — Attack, Melee }
+2 to Level of all Melee Skills
{ Prefix Modifier "Stalwart" (Tier: 2) — Armour }
43(40-49)% increased Armour
{ Prefix Modifier "Healthy" (Tier: 2) — Life }
+78(70-84) to maximum Life
{ Suffix Modifier "of the Storm" (Tier: 2) — Attack, Speed }
15(14-16)% increased Attack Speed
{ Suffix Modifier "of the Fox" (Tier: 2) — Elemental, Fire, Resistance }
+32(31-35)% to Fire Resistance
{ Suffix Modifier "of Bameth" (Tier: 2) — Chaos, Resistance }
+27(24-28)% to Chaos Resistance
""";
var g = ItemParser.Parse(TcNormalizer.Normalize(gloves));
Check("gloves name", g.Name == "Doom Grip");
Check("gloves mods 7 (1 implicit + 6 explicit)", g.Mods.Count == 7, $"={g.Mods.Count}");
Check("gloves prefix 3 suffix 3",
    g.Mods.Count(m => m.Kind == "Prefix") == 3 && g.Mods.Count(m => m.Kind == "Suffix") == 3);
Check("gloves implicit lightning res", g.Mods[0].Kind == "Implicit" && g.Mods[0].Text.Contains("Lightning Resistance"));
var (gScore, gGrade, _) = Scorer.Score(g, Preset);
Console.WriteLine($"INFO gloves score {gScore:0.0} grade {gGrade}");
Check("gloves score >= 72 (A or above)", gScore >= 72, $"={gScore:0.0}");

// 對照：同一對手套，火抗/混沌抗換成已滿嘅冰抗/電抗（同 Tier 同 roll）→ 分數要明顯低啲
string glovesCapped = gloves
    .Replace("+32(31-35)% to Fire Resistance", "+32(31-35)% to Cold Resistance")
    .Replace("+27(24-28)% to Chaos Resistance", "+27(24-28)% to Lightning Resistance");
var (cScore, cGrade, _) = Scorer.Score(ItemParser.Parse(TcNormalizer.Normalize(glovesCapped)), Preset);
Console.WriteLine($"INFO capped-res variant score {cScore:0.0} grade {cGrade}");
Check("fire/chaos gloves beat capped-res variant", gScore > cScore, $"{gScore:0.0} > {cScore:0.0}");

// 對照：物理武器 vs 閃電武器（同 Tier 同 roll，其餘相同）
string physWeapon = """
Item Class: Two Hand Swords
Rarity: Rare
Doom Edge
Expert Greatsword
--------
Physical Damage: 180-320 (augmented)
Critical Hit Chance: 5.00%
Attacks per Second: 1.40 (augmented)
--------
Item Level: 82
--------
{ Prefix Modifier "Merciless" (Tier: 1) — Damage, Physical, Attack }
165(155-169)% increased Physical Damage
{ Suffix Modifier "of the Storm" (Tier: 1) — Attack, Speed }
21(20-22)% increased Attack Speed
{ Suffix Modifier "of Destruction" (Tier: 2) — Critical }
+28(25-31)% to Critical Damage Bonus
""";
string lightWeapon = physWeapon.Replace(
    "165(155-169)% increased Physical Damage",
    "165(155-169)% increased Lightning Damage");
var pw = ItemParser.Parse(TcNormalizer.Normalize(physWeapon));
ItemParser.RecomputeDps(pw);
var (pScore, pGrade, _) = Scorer.Score(pw, Preset);
var (lScore, lGrade, _) = Scorer.Score(ItemParser.Parse(TcNormalizer.Normalize(lightWeapon)), Preset);
Console.WriteLine($"INFO phys weapon {pScore:0.0} ({pGrade}) vs lightning {lScore:0.0} ({lGrade}), physDps {pw.PhysDps:0}");
Check("physical weapon beats lightning weapon", pScore > lScore, $"{pScore:0.0} > {lScore:0.0}");
Check("phys dps computed", pw.PhysDps is > 300, $"={pw.PhysDps:0}");

// 繁中手套解析 + 評分（同英文版同數據，分數應接近）
string glovesTc = """
物品類別: 手套
稀有度: 稀有
末日之握
專家皮鱗手套
--------
物品等級: 82
--------
{ 固有詞綴 }
+18(15-20)% 閃電抗性
{ 前綴詞綴 (階級: 1) }
+2 近戰技能等級
{ 前綴詞綴 (階級: 2) }
43(40-49)% 護甲
{ 前綴詞綴 (階級: 2) }
+78(70-84) 最大生命
{ 後綴詞綴 (階級: 2) }
15(14-16)% 攻擊速度
{ 後綴詞綴 (階級: 2) }
+32(31-35)% 火焰抗性
{ 後綴詞綴 (階級: 2) }
+27(24-28)% 混沌抗性
""";
Check("TC looks like item", ItemParser.LooksLikeItem(glovesTc));
var gt = ItemParser.Parse(TcNormalizer.Normalize(glovesTc));
Check("TC gloves mods 7", gt.Mods.Count == 7, $"={gt.Mods.Count}");
Check("TC rarity Rare", gt.Rarity == "Rare");
var (tScore, tGrade, _) = Scorer.Score(gt, Preset);
Console.WriteLine($"INFO TC gloves score {tScore:0.0} grade {tGrade}");
Check("TC gloves score close to EN", Math.Abs(tScore - gScore) < 1.0, $"{tScore:0.0} vs {gScore:0.0}");

// 空狀態
var (eScore, eGrade, _) = Scorer.Score(new ItemInfo(), Preset);
Check("empty item grade -", eGrade == "-" && eScore == 0);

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

Console.WriteLine($"RESULT pass={pass} fail={fail}");
return fail == 0 ? 0 : 1;
