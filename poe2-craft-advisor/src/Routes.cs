namespace PoE2CraftAdvisor;

// ---------- v1.11 路線比較：最大機率 vs 成本，太貴唔推薦 ----------
// Lam: 加入褻瀆/重鑄等機制，目標最大機率得到想要詞綴；但要考慮成本，
// 其他機制成本太昂貴就唔好用，寫喺備注。
// 每步列候選路線（機制/圖示/單次成功率/預期成本/風險可逆性/成本備注），
// 標「最高成功率」同「最抵（每1%成功率成本最低）」；模式二選一。
// 成本守則（閾值）：
//  - 預期成本 > 成品價（instant buyout 最平）=>「太貴，唔建議用」
//  - 每1%成功率成本 > 最抵路線 5 倍（即貴好多倍但成功率提升唔成比例）
//    =>「太貴，唔建議用」
//  太貴路線唔做首選（最大機率模式都唔推天價路線），只列出加警告備注。
// 成功率全部用 v1.10 池計法（排除已有 family、前後綴池、ilvl、最低詞級）。

internal enum RouteMode { MaxChance, CostFirst }

internal sealed record RouteOption(
    string Id, string Name, string[] IconIds,
    double? SuccessPct,          // 單次成功率 %（null = 唔係攞目標詞/未模型化）
    double? AttemptCostChaos,    // 一次成本（null = 價未知未計）
    string Risk, string Detail, bool IsRestart = false, bool IsReferenceOnly = false)
{
    /// <summary>預期成本 = 一次成本 ÷ 成功率（重試到中嘅期望；一次性機制即一次成本）。</summary>
    public double? ExpectedCostChaos =>
        AttemptCostChaos is { } c && SuccessPct is { } p && p > 0 ? c / (p / 100.0) : null;
    /// <summary>每 1% 成功率成本（最抵指標，越低越抵）。</summary>
    public double? CostPerPercent =>
        AttemptCostChaos is { } c && SuccessPct is { } p && p > 0 ? c / p : null;
    public bool IsMaxChance { get; set; }
    public bool IsBestValue { get; set; }
    public bool TooExpensive { get; set; }
    public string CostNote { get; set; } = "";
}

internal sealed class RouteComparison
{
    public List<RouteOption> Routes = new();
    public RouteOption? Recommended;           // MaxChance: 真正最高機率（即使超標）；CostFirst: 排除太貴
    public RouteOption? BestValueAlternative;  // MaxChance 首選超標時，提供唔超標嘅最抵替代
    public string Summary = "";
}

internal static class RoutePlanner
{
    /// <summary>太貴閾值：每1%成本超過最抵路線呢個倍數就唔建議。</summary>
    public const double TooExpensiveMultiple = 5.0;

    /// <summary>
    /// Greater/Perfect 崇高石只適用於裝備（武器／防具／飾品）；
    /// 珠寶（jewel*）明文排除，唔靠 affixes.json ilvl=1 副作用；
    /// 日後若支援 Waystone（waystone*）／Tablet（tablet*）同樣明文排除。
    /// </summary>
    internal static bool AllowsTieredExalted(string classKey) =>
        !classKey.StartsWith("jewel", StringComparison.OrdinalIgnoreCase)
        && !classKey.StartsWith("waystone", StringComparison.OrdinalIgnoreCase)
        && !classKey.StartsWith("tablet", StringComparison.OrdinalIgnoreCase);

    // Essence 保底對照（已核實部分，poe2db/Mobalytics 1.0）：
    // Greater（魔法→稀有保底）/ Perfect（稀有移除一條再加特殊保底）。
    private static readonly Dictionary<string, (string Greater, string? Perfect, string PerfectNote)> EssenceMap = new()
    {
        ["PhysicalDamage"] = ("Greater Essence of Abrasion（保底 flat 物理）", null,
            "Perfect Abrasion 俾嘅係 Gain % Extra Physical，唔係 flat 物理，唔當同一目標"),
        ["IncreasedAttackSpeed"] = ("Greater Essence of Haste（保底攻速）", null,
            "Perfect Haste 俾 Onslaught 機會，唔係攻速"),
        ["IncreaseSocketedGemLevel"] = ("", "Perfect Essence of Battle（雙手武器 +3 Attack Skills）",
            "俾嘅係 +Attack Skills，唔係 +Melee Skills，係替代詞唔係同一條；Greater Battle 只保底命中"),
        ["IncreasedLife"] = ("Greater Essence of the Body（保底生命）", "Perfect Essence of the Body（保底生命）", ""),
        ["FireResistance"] = ("Greater Essence of Insulation（保底火抗）", "Perfect Essence of Insulation（保底火抗）", ""),
        ["ColdResistance"] = ("Greater Essence of Thawing（保底冰抗）", "Perfect Essence of Thawing（保底冰抗）", ""),
        ["LightningResistance"] = ("Greater Essence of Grounding（保底電抗）", "Perfect Essence of Grounding（保底電抗）", ""),
        ["ChaosResistance"] = ("Greater Essence of Ruin（保底混沌抗）", "Perfect Essence of Ruin（保底混沌抗）", ""),
    };

    private static double? Cost(params double[] parts) =>
        parts.All(x => x > 0) ? parts.Sum() : null;

    /// <summary>褻瀆三揀一命中率：3 個唔同 family 不放回抽，池 N 個 family
    /// （普通池 + 褻瀆專屬），命中 = 3/N。Echoes 重抽一組（可保留第一組）：
    /// 1-(1-3/N)^2（兩組獨立假設）。</summary>
    public static double DesecratedHitPct(int poolFamilies, bool echoes)
    {
        if (poolFamilies <= 0) return 0;
        double p = Math.Min(1.0, 3.0 / poolFamilies);
        return (echoes ? 1 - (1 - p) * (1 - p) : p) * 100.0;
    }

    /// <summary>三合一重鑄：新裝嗰邊 k 條詞不放回抽，目標出現機率。</summary>
    public static double ReforgeBenchHitPct(int poolFamilies, int draws)
    {
        if (poolFamilies <= 0 || draws <= 0) return 0;
        double miss = 1;
        for (int i = 0; i < draws; i++)
            miss *= (double)(poolFamilies - 1 - i) / (poolFamilies - i);
        return (1 - miss) * 100.0;
    }

    public static RouteComparison Compare(CraftState s, CraftTarget target, double fallbackProbPct,
        CurrencyPrices prices, RouteMode mode, double? cheapestFinishedChaos = null)
    {
        var routes = new List<RouteOption>();
        bool isPrefix = target.Side == "Prefix";
        string sideTw = isPrefix ? "前綴" : "後綴";
        int open = isPrefix ? s.OpenPrefix : s.OpenSuffix;
        int otherOpen = isPrefix ? s.OpenSuffix : s.OpenPrefix;
        bool bothOpen = open > 0 && otherOpen > 0;
        string? family = s.ClassKey.Length > 0 ? AffixDb.ResolveTargetFamily(s.ClassKey, target) : null;
        bool hasPool = family is not null && s.ItemLevel is not null;

        double? PoolProb(bool lockSide, int floor = 0, IReadOnlyCollection<string>? only = null,
            IReadOnlyCollection<string>? present = null, int? maxTierOverride = -1)
        {
            if (!hasPool) return null;
            int? mt = maxTierOverride == -1 ? target.MinTier : maxTierOverride;
            return AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                present ?? s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, lockSide, floor, only, mt)?.ProbPct;
        }

        string rarity = ItemParser.NormalizeRarity(s.Rarity);
        if (s.Corrupted || rarity == "Unique")
            return new RouteComparison { Summary = "件裝已汙染／Unique，冇路線可用，買成品或換底材。" };

        bool hasWeakTarget = hasPool && target.MinTier is not null && s.PresentFamilies.Contains(family!);
        bool weakTargetFractured = hasWeakTarget && s.FracturedFamilies.Contains(family!);

        // ---- 崇高石路線（有空位先）----
        if (open > 0 && rarity == "Rare")
        {
            double omenCost = isPrefix ? prices.OmenSinistral : prices.OmenDextral;
            string omenId = isPrefix ? "omen-sinistral" : "omen-dextral";
            if (bothOpen)
            {
                routes.Add(new("exalt-omen", $"崇高石 + {(isPrefix ? "Sinistral" : "Dextral")} Omen 鎖{sideTw}",
                    new[] { "exalted", omenId }, PoolProb(true) ?? fallbackProbPct,
                    Cost(prices.Exalted, omenCost), "可逆性中：出垃圾填空位，救援貴",
                    "Omen 鎖邊，池最細，成功率最高嘅崇高用法。" + TierNote(s, family, target, 0)));
                routes.Add(new("exalt-plain", "崇高石（唔用 Omen）", new[] { "exalted" },
                    PoolProb(false) ?? fallbackProbPct, Cost(prices.Exalted),
                    "可逆性中：可能出錯邊填空位",
                    "兩邊合併一池抽，成功率低啲但慳 Omen 錢。" + TierNote(s, family, target, 0)));
                // 同類 Omen：池再收窄到同已有詞同 tag（1.0.0c 後 poe.ninja 無價無圖示，graceful 標註）
                if (hasPool)
                {
                    var homoPool = AffixDb.HomogenisingPool(s.ClassKey, target.Side, s.PresentFamilies);
                    var homoProb = homoPool.Contains(family!) ? PoolProb(true, 0, homoPool) : null;
                    if (homoProb is not null)
                    {
                        string homoNote = prices.OmenHomogenising > 0 ? "" : "（1.0.0c 後 poe.ninja 無報價，需手動填價）";
                        routes.Add(new("exalt-homogenising",
                            $"崇高石 + {(isPrefix ? "Sinistral" : "Dextral")} + Homogenising Omen（同類詞）",
                            new[] { "exalted", omenId, "omen-homogenising" }, homoProb,
                            Cost(prices.Exalted, omenCost, prices.OmenHomogenising),
                            "可逆性中；Omen 通常貴或已停售",
                            $"Homogenising 只出同已有詞同 tag 嘅詞，池收窄到 {homoPool.Count} 個 family（排除已有後再計）。{homoNote}"));
                    }
                }
            }
            else
            {
                routes.Add(new("exalt-plain", "崇高石（另一邊已滿，唔使 Omen）", new[] { "exalted" },
                    PoolProb(false) ?? fallbackProbPct, Cost(prices.Exalted),
                    "可逆性中：出垃圾填最後空位",
                    "另一邊滿咗，崇高只能加呢邊，食 Omen 係浪費。" + TierNote(s, family, target, 0)));
            }
            if (AllowsTieredExalted(s.ClassKey))
                foreach (var (label, floor, price, icon) in new[]
                {
                    ("Greater 崇高石（最低詞級 35）", 35, prices.GreaterExalted, "exalted-greater"),
                    ("Perfect 崇高石（最低詞級 50）", 50, prices.PerfectExalted, "exalted-perfect"),
                })
                {
                    if (s.ItemLevel is { } il && il < floor) continue;
                    var prob = PoolProb(bothOpen, floor);
                    if (prob is null) continue;
                    string[] icons = bothOpen ? new[] { icon, omenId } : new[] { icon };
                    routes.Add(new($"exalt-{floor}", label + (bothOpen ? " + 鎖邊 Omen" : ""),
                        icons, prob,
                        bothOpen ? Cost(price, omenCost) : Cost(price),
                        "可逆性中；貨幣貴啲",
                        $"最低詞綴等級 {floor} 過濾低階 Tier，池細咗、成功率升，兼避低 Tier 垃圾。" + TierNote(s, family, target, floor)));
                }
        }

        // ---- 褻瀆 Desecrated（稀有、一件一條、有空位或滿位移除）----
        if (rarity == "Rare" && s.DesecratedCount == 0 && hasPool)
        {
            var normal = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, true, maxTier: target.MinTier);
            if (normal is not null)
            {
                var excl = AffixDb.DesecratedExclusiveCounts(s.ClassKey);
                int exclCount = excl is null ? 0 : (isPrefix ? excl.Value.Prefix : excl.Value.Suffix);
                int poolN = normal.PoolFamilies + exclCount;
                string boneName = BoneName(s.ClassKey);
                string boneIcon = BoneIconId(s.ClassKey, "preserved");
                string necroIcon = isPrefix ? "omen-necromancy" : "omen-necromancy-dextral";
                double bonePrice = BonePrice(s.ClassKey, prices);
                double necroPrice = NecromancyPrice(isPrefix, prices);
                string necroSide = isPrefix ? "Sinistral" : "Dextral";
                string poolNote = excl is null
                    ? $"池 = 普通{sideTw}池 {normal.PoolFamilies} family + 褻瀆專屬（數目未核實，未計入，成功率係上限估計）"
                    : $"池 = 普通{sideTw}池 {normal.PoolFamilies} + 褻瀆專屬 {exclCount} = {poolN} family";
                string fullNote = open > 0 ? "" : "；呢邊已滿，落 Bone 會先隨機移除一條同邊詞（可能移除好詞）";

                var (condNorm, _, condNormNote) = TierConditionalProb(s.ClassKey, s.ItemLevel!.Value, family!, 0, target.MinTier);
                double singleTryNorm = Math.Min(1.0, 3.0 / Math.Max(1, poolN)) * condNorm;
                double baseHit = hasWeakTarget ? 0 : singleTryNorm * 100.0;
                double echoesHit = hasWeakTarget ? 0 : (1.0 - (1.0 - singleTryNorm) * (1.0 - singleTryNorm)) * 100.0;
                string weakBlockNote = hasWeakTarget ? "（目標詞族已喺裝上，未移除前唔會重覆揭露）" : "";
                string tierCondStr = condNormNote.Length > 0 ? $"；{condNormNote}" : "";

                routes.Add(new("desecrated", $"褻瀆 {boneName} + {necroSide} Necromancy 鎖{sideTw}（Well of Souls 三揀一）",
                    new[] { boneIcon, necroIcon }, baseHit,
                    Cost(bonePrice, necroPrice),
                    "一件只可一條褻瀆詞；唔啱要用 Omen of Light+無效石移除先可重試（貴）" + fullNote,
                    $"三個唔同 family 不放回抽，family 命中 = 3÷{poolN}{tierCondStr}{weakBlockNote}。{poolNote}。Ancient Bone（最低詞級 40）池再細啲但貴好多。"));

                if (s.ItemLevel!.Value <= 64 && !s.ClassKey.StartsWith("jewel"))
                {
                    string gnawedIcon = BoneIconId(s.ClassKey, "gnawed");
                    double gnawedPrice = GnawedBonePrice(s.ClassKey, prices);
                    routes.Add(new("desecrated-gnawed",
                        $"褻瀆 Gnawed 破碎骨（限 ilvl≤64）+ {necroSide} Necromancy 鎖{sideTw}（三揀一）",
                        new[] { gnawedIcon, necroIcon }, baseHit,
                        Cost(gnawedPrice, necroPrice),
                        "一件只可一條褻瀆詞；只限 ilvl≤64，唔啱要 Light+無效石重試" + fullNote,
                        $"平價破碎骨（Max ilvl 64），池同 Preserved 一樣（{poolN} family）{tierCondStr}{weakBlockNote}。{poolNote}。"));
                }

                if (!s.ClassKey.StartsWith("jewel"))
                {
                    var ancient = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                        s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, true, minModLevel: 40, maxTier: target.MinTier);
                    if (ancient is not null)
                    {
                        int ancientN = ancient.PoolFamilies + exclCount;
                        var (condAnc, _, condAncNote) = TierConditionalProb(s.ClassKey, s.ItemLevel!.Value, family!, 40, target.MinTier);
                        double ancHit = hasWeakTarget ? 0 : DesecratedHitPct(ancientN, false) * condAnc;
                        string ancTierStr = condAncNote.Length > 0 ? $"；{condAncNote}" : "";
                        string ancIcon = BoneIconId(s.ClassKey, "ancient");
                        routes.Add(new("desecrated-ancient",
                            $"褻瀆 Ancient Bone（最低詞級 40）+ {necroSide} Necromancy 鎖{sideTw}（三揀一）",
                            new[] { ancIcon, necroIcon }, ancHit,
                            Cost(AncientBonePrice(s.ClassKey, prices), necroPrice),
                            "一件只可一條褻瀆詞；Ancient Bone 通常貴好多，成本備注要睇" + fullNote,
                            $"最低詞綴等級 40 過濾普通池到 {ancient.PoolFamilies} family，總池 {ancientN}，family 命中 = 3÷{ancientN}{ancTierStr}{weakBlockNote}。"));
                    }
                }

                string echoesFormula = target.MinTier is not null
                    ? $"1-(1-(3÷{poolN})×pTier)²"
                    : $"1-(1-3÷{poolN})²";
                routes.Add(new("desecrated-echoes", $"褻瀆 {boneName} + {necroSide} Necromancy + Abyssal Echoes（重抽一組三揀一）",
                    new[] { boneIcon, necroIcon, "omen-echoes" }, echoesHit,
                    Cost(bonePrice, necroPrice, prices.OmenEchoes),
                    "同上；Echoes 令命中率近乎翻倍但 Omen 價要計" + fullNote,
                    $"兩組獨立三揀一（可保留第一組），命中 = {echoesFormula}{tierCondStr}{weakBlockNote}。{poolNote}。"));
            }
        }

        // ---- Essence 保底（若指定 MinTier，誠實標為固定階參考，唔當 100% 達標）----
        if (family is not null && EssenceMap.TryGetValue(family, out var ess) && !s.HasEssenceMod)
        {
            bool hasTierReq = target.MinTier is not null;
            if (rarity == "Magic" && ess.Greater.Length > 0)
            {
                if (hasTierReq)
                    routes.Add(new("essence-greater", ess.Greater, new[] { "essence-greater" },
                        null, Cost(prices.Essence), "固定階數保底；唔保證達目標 Tier",
                        $"固定階數保底參考（唔保證達目標 Tier {target.TierRequirementLabel}），所以唔列入成功率排名。一件只可一條 Essence 詞。",
                        IsReferenceOnly: true));
                else
                    routes.Add(new("essence-greater", ess.Greater, new[] { "essence-greater" },
                        100, Cost(prices.Essence), "保底必中；用咗一件唯一 Essence 位",
                        "魔法→稀有同時保底目標詞，成功率 100%。一件只可一條 Essence 詞。"));
            }
            if (rarity == "Rare" && ess.Perfect is not null)
            {
                if (hasTierReq)
                    routes.Add(new("essence-perfect", ess.Perfect, new[] { "essence-perfect" },
                        null, Cost(prices.PerfectEssence), "固定階數保底；唔保證達目標 Tier",
                        $"固定階數保底參考（唔保證達目標 Tier {target.TierRequirementLabel}），所以唔列入成功率排名。{ess.PerfectNote}",
                        IsReferenceOnly: true));
                else
                    routes.Add(new("essence-perfect", ess.Perfect, new[] { "essence-perfect" },
                        100, Cost(prices.PerfectEssence),
                        "保底必中但隨機移除一條現有詞（配 Crystallisation Omen 指定移除邊）；用咗 Essence 位",
                        "稀有裝移除一條再加保底詞。" + ess.PerfectNote));
            }
            else if (rarity == "Rare" && ess.Perfect is null && ess.PerfectNote.Length > 0)
                routes.Add(new("essence-perfect-na", "Perfect Essence（唔啱呢個目標）", new[] { "essence-perfect" },
                    null, null, "唔建議", ess.PerfectNote + "，所以唔列入成功率比較。", IsReferenceOnly: true));
        }

        // ---- 重鑄標記 Forgemark（聯盟 Reforging Bench，換走垃圾詞或弱階目標詞）----
        if (rarity == "Rare" && !s.HasFractured && hasPool)
        {
            List<string>? presentAfter = null;
            string replaceNote = "";
            if (hasWeakTarget && !weakTargetFractured)
            {
                presentAfter = s.PresentFamilies.Except(new[] { family! }).ToList();
                replaceNote = $"優先替換現有弱階目標詞（{target.Name} 未達 {target.TierRequirementLabel}），將該 family 放回池再重鑄升階並鎖死。";
            }
            else
            {
                var presentSide = s.PresentFamilies
                    .Where(f => AffixDb.FamilyOf(s.ClassKey, f)?.Side == target.Side && f != family).ToList();
                if (presentSide.Count > 0)
                {
                    presentAfter = s.PresentFamilies.Except(new[] { presentSide[0] }).ToList();
                    replaceNote = $"標記一條{sideTw}垃圾詞換隨機新詞並鎖死。";
                }
            }

            if (presentAfter is not null)
            {
                if (s.ClassKey.StartsWith("jewel"))
                {
                    // v1.13.1 (0009 L11): 稀有珠寶專用 Raw Bloodstone（任何 ilvl、無 Greater/Perfect 檔）
                    var jewelProb = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                        presentAfter, 1, 1, true, 0, maxTier: target.MinTier)?.ProbPct;
                    if (jewelProb is not null)
                        routes.Add(new("forgemark-raw-bloodstone", "Forgemark 重鑄（Raw Bloodstone，珠寶專用）",
                            ForgemarkIconIds(s.ClassKey, 0), jewelProb, Cost(prices.ForgemarkRawBloodstone),
                            "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；珠寶冇 Greater/Perfect 檔（目前只計單換 1 條）",
                            $"稀有珠寶專用 Raw Bloodstone（無 ilvl 上限，無最低詞級過濾）：{replaceNote}"));
                }
                else
                {
                    var (cheapName, cheapPrice, greaterName, greaterPrice, perfectName, perfectPrice) =
                        ForgemarkTierInfo(s.ClassKey, prices);
                    if (s.ItemLevel!.Value <= 64)
                    {
                        var cheapProb = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                            presentAfter, 1, 1, true, 0, maxTier: target.MinTier)?.ProbPct;
                        if (cheapProb is not null)
                            routes.Add(new("forgemark-cheap", $"平檔 Forgemark 重鑄（{cheapName}，限 ilvl≤64）",
                                ForgemarkIconIds(s.ClassKey, 0), cheapProb, Cost(cheapPrice),
                                "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；目前只計單換 1 條",
                                $"ilvl≤64 可用平檔 {cheapName}（比 Greater 平 80–280 倍），無最低詞級過濾。{replaceNote}"));
                    }
                    string ilvlJumpNote = s.ItemLevel!.Value > 64
                        ? $"（ilvl {s.ItemLevel} > 64，平檔 {cheapName} 用唔到，被迫用貴檔）"
                        : "";
                    foreach (var (id, label, floor, price) in new[]
                    {
                        ("forgemark-35", $"Greater Forgemark 重鑄（{greaterName}，最低詞級 35）", 35, greaterPrice),
                        ("forgemark-50", $"Perfect Forgemark 重鑄（{perfectName}，最低詞級 50）", 50, perfectPrice),
                    })
                    {
                        var prob = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                            presentAfter, 1, 1, true, floor, maxTier: target.MinTier)?.ProbPct;
                        if (prob is null) continue;
                        routes.Add(new(id, label, ForgemarkIconIds(s.ClassKey, floor), prob,
                            Cost(price),
                            "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；揀邊條換由你定，唔會傷其他詞（目前只計單換 1 條）",
                            $"聯盟 Reforging Bench（Varric）：{replaceNote}{ilvlJumpNote}"));
                    }
                }
            }
        }

        // ---- 混沌石（滿位換詞，或有弱階目標詞可嘗試替換重滾）----
        if (rarity == "Rare" && (open <= 0 || hasWeakTarget) && s.TotalMods > 0)
        {
            int sideMods = isPrefix ? s.PrefixMods : s.SuffixMods;
            int fracOnSide = isPrefix ? s.FracturedPrefixMods : s.FracturedSuffixMods;
            if (fracOnSide == 0 && s.FracturedFamilies.Count > 0 && s.ClassKey.Length > 0)
                fracOnSide = s.FracturedFamilies.Count(f => AffixDb.FamilyOf(s.ClassKey, f)?.Side == target.Side);
            int removableSideMods = Math.Max(0, sideMods - fracOnSide);
            string fracExclNote = fracOnSide > 0 ? $"（已排除同邊 {fracOnSide} 條破裂詞，不可被混沌移除）" : "";
            string erasureIcon = isPrefix ? "omen-sinistral-erasure" : "omen-dextral-erasure";
            if (hasWeakTarget)
            {
                if (weakTargetFractured)
                {
                    routes.Add(new("chaos-erasure", $"混沌石 + {(isPrefix ? "Sinistral" : "Dextral")} Erasure（弱階詞已破裂）",
                        new[] { "chaos", erasureIcon }, 0,
                        Cost(prices.Chaos, ErasurePrice(isPrefix, prices)),
                        "弱階目標詞已破裂鎖死，混沌石無法移除",
                        "現有弱階目標詞已被 Fractured 鎖定，無法透過混沌石＋Erasure 替換升階。"));
                }
                else
                {
                    var presentAfter = s.PresentFamilies.Except(new[] { family! }).ToList();
                    var poolProb = PoolProb(true, present: presentAfter) ?? 0;
                    double removeOk = removableSideMods > 0 ? 1.0 / removableSideMods : 0;
                    routes.Add(new("chaos-erasure", $"混沌石 + {(isPrefix ? "Sinistral" : "Dextral")} Erasure（替換弱階目標詞）",
                        new[] { "chaos", erasureIcon }, removeOk * poolProb,
                        Cost(prices.Chaos, ErasurePrice(isPrefix, prices)),
                        "隨機移除同邊一條（必須中弱階目標詞），可能移除好詞",
                        $"成功率估計 = 移除到弱階目標詞（1/{Math.Max(1, removableSideMods)}）× 重滾達目標 {target.TierRequirementLabel}（池計 {Planner.FormatPct(poolProb)}）{fracExclNote}。"));
                }
            }
            else if (open <= 0)
            {
                var poolProb = PoolProb(true) ?? fallbackProbPct;
                double removeOk = removableSideMods > 0 ? Math.Max(0, removableSideMods - 1) / (double)removableSideMods : 0;
                routes.Add(new("chaos-erasure", $"混沌石 + {(isPrefix ? "Sinistral" : "Dextral")} Erasure（移除{sideTw}再加）",
                    new[] { "chaos", erasureIcon }, removeOk * poolProb,
                    Cost(prices.Chaos, ErasurePrice(isPrefix, prices)),
                    "隨機移除同邊一條，可能移除好詞；可重複但每次都賭",
                    $"成功率估計 = 移除到垃圾詞（{Math.Max(0, removableSideMods - 1)}/{removableSideMods}）× 加到目標（池計 {Planner.FormatPct(poolProb)}）{fracExclNote}。Whittling 版移除最低詞級嗰條，垃圾詞係最低先 deterministic，唔好亂用。"));
            }
        }

        // ---- 三合一重鑄 Forgemaster's Bench ----
        if (rarity is "Rare" or "Magic" && hasPool)
        {
            var normal = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                Array.Empty<string>(), 1, 1, true, maxTier: target.MinTier);
            if (normal is not null)
            {
                int draws = rarity == "Rare" ? 3 : 1;
                var (condReforge, _, condReforgeNote) = TierConditionalProb(s.ClassKey, s.ItemLevel!.Value, family!, 0, target.MinTier);
                double hit = ReforgeBenchHitPct(normal.PoolFamilies, draws) * condReforge;
                routes.Add(new("reforge-bench", "三合一重鑄 Forgemaster's Bench（3 件同底材同稀有度）",
                    new[] { "regal" }, hit,
                    prices.BaseItem > 0 ? prices.BaseItem * 2 : null,
                    "三件全毀換一件全新隨機裝，現有好詞唔保留；ilvl = 三件最低",
                    $"新裝{sideTw}最多 {draws} 條不放回抽，目標出現率估計（實際詞數隨機，係上限）" +
                    (condReforgeNote.Length > 0 ? $"；{condReforgeNote}" : "") +
                    "。成本 = 另外 2 件同底材價。備注：呢條係毀裝重做路線，同保留現裝嘅路線唔同性質，唔做首選，只作對照。",
                    IsRestart: true));
            }
        }

        // ---- 破裂鎖詞（保護路線，唔係攞新詞）----
        int fracturable = s.TotalMods - s.DesecratedCount;
        if (rarity == "Rare" && !s.HasFractured && fracturable >= 4)
            routes.Add(new("fracturing", "Fracturing Orb 鎖一條現有好詞（保護路線）",
                new[] { "fracturing" }, null, Cost(prices.Fracturing),
                $"隨機鎖 {fracturable} 條可破裂詞入面一條（鎖中指定嗰條 {Planner.FormatPct(100.0 / fracturable)}），鎖錯冇得救；褻瀆詞唔計唔鎖得",
                "唔係攞目標詞，係鎖住已有核心詞先再洗其他位。鎖咗之後唔可以再 Forgemark。",
                IsReferenceOnly: true));

        // ---- Vaal：危險，唔推薦 ----
        routes.Add(new("vaal", "Vaal Orb 腐化（✗ 唔建議）", new[] { "divine" },
            null, null, "腐化不可逆，結果隨機（無變化/洗詞/enchant/socket），官方機率未公佈",
            "唔係攞目標詞嘅可靠方法，主力裝唔好賭；要賭用備用品。",
            IsReferenceOnly: true));

        return Rank(routes, mode, cheapestFinishedChaos);
    }

    private static string TierNote(CraftState s, string? family, CraftTarget target, int floor)
    {
        if (target.MinTier is null || family is null || s.ItemLevel is not { } ilvl) return "";
        var calc = AffixDb.PoolProbability(s.ClassKey, ilvl, family, s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, true, floor, null, target.MinTier);
        return calc is not null && !calc.WeightsAvailable ? $"（無權重類別等階估計值；目標 {target.TierRequirementLabel}）" : $"（目標 {target.TierRequirementLabel}）";
    }

    internal static (double Ratio, bool Weighted, string Note) TierConditionalProb(
        string classKey, int ilvl, string family, int minModLevel, int? maxTier)
    {
        if (maxTier is not { } mt) return (1.0, false, "");
        if (!AffixDb.Classes.TryGetValue(classKey, out var cls)) return (1.0, false, "");
        var fam = cls.Families.FirstOrDefault(f => f.Family == family);
        if (fam is null) return (1.0, false, "");
        var allTiers = fam.Tiers.Where(t => t.Ilvl <= ilvl && t.Ilvl >= minModLevel).OrderBy(t => t.Tier).ToList();
        if (allTiers.Count == 0) return (0.0, false, $"底材 ilvl {ilvl} / 最低詞級 {minModLevel} 無法出此詞");
        var wanted = allTiers.Where(t => t.Tier <= mt).ToList();
        string req = mt <= 1 ? "T1" : $"T{mt}+";
        if (wanted.Count == 0) return (0.0, false, $"底材 ilvl {ilvl} 無法出 {req}（條件機率 0%）");
        if (cls.WeightsAvailable && allTiers.Any(t => t.Weight > 1))
        {
            double totalW = allTiers.Where(t => t.Weight > 1).Sum(t => t.Weight);
            double wantW = wanted.Where(t => t.Weight > 1).Sum(t => t.Weight);
            if (totalW > 0 && wantW > 0)
                return (wantW / totalW, true, $"Tier 條件機率 {wantW:0.#}÷{totalW:0.#}（poe2db 權重）= {wantW / totalW * 100:0.##}%");
        }
        double ratio = (double)wanted.Count / allTiers.Count;
        return (ratio, false, $"Tier 條件機率 {wanted.Count}÷{allTiers.Count}（無權重等階估計）= {ratio * 100:0.##}%");
    }

    internal static string BoneIconId(string classKey, string tier = "preserved") => classKey switch
    {
        "two_hand_swords" => tier switch { "gnawed" => "bone-gnawed-jawbone", "ancient" => "bone-ancient-jawbone", _ => "bone-jawbone" },
        "belts" or "rings" or "amulets" => tier switch { "gnawed" => "bone-gnawed-collarbone", "ancient" => "bone-ancient-collarbone", _ => "bone-collarbone" },
        _ when classKey.StartsWith("jewel") => "bone-cranium",
        _ => tier switch { "gnawed" => "bone-gnawed-rib", "ancient" => "bone-ancient-rib", _ => "bone-rib" },
    };

    internal static string[] ForgemarkIconIds(string classKey, int floor) => classKey switch
    {
        _ when classKey.StartsWith("jewel") => new[] { "forgemark-raw-bloodstone" },
        "two_hand_swords" => new[] { floor switch { >= 50 => "forgemark-sovereign-iron", >= 35 => "forgemark-sanguine-iron", _ => "forgemark-crimson-iron" } },
        "rings" or "amulets" => new[] { floor switch { >= 50 => "forgemark-eternal-gold", >= 35 => "forgemark-auric-gold", _ => "forgemark-vermilion-gold" } },
        _ => new[] { floor switch { >= 50 => "forgemark-undying-hide", >= 35 => "forgemark-incurable-hide", _ => "forgemark-scarlet-hide" } },
    };

    private static string BoneName(string classKey) => classKey switch
    {
        "two_hand_swords" => "Preserved Jawbone（顎骨）",
        "belts" or "rings" or "amulets" => "Preserved Collarbone（鎖骨）",
        _ when classKey.StartsWith("jewel") => "Preserved Cranium（頭骨）",
        _ => "Preserved Rib（肋骨）",
    };

    /// <summary>v1.12 (F1): Bone 部位對應（腰帶歸 Collarbone；珠寶歸 Cranium 唔再跌落 Rib）。</summary>
    internal static double BonePrice(string classKey, CurrencyPrices p) => classKey switch
    {
        "two_hand_swords" => p.BoneJawbone,
        "belts" or "rings" or "amulets" => p.BoneCollarbone,
        _ when classKey.StartsWith("jewel") => p.BoneCranium,
        _ => p.BoneRib,
    };

    internal static double GnawedBonePrice(string classKey, CurrencyPrices p) => classKey switch
    {
        "two_hand_swords" => p.BoneGnawedJawbone,
        "belts" or "rings" or "amulets" => p.BoneGnawedCollarbone,
        _ when classKey.StartsWith("jewel") => 0,
        _ => p.BoneGnawedRib,
    };

    internal static double AncientBonePrice(string classKey, CurrencyPrices p)
    {
        double slot = classKey switch
        {
            "two_hand_swords" => p.BoneAncientJawbone,
            "belts" or "rings" or "amulets" => p.BoneAncientCollarbone,
            _ when classKey.StartsWith("jewel") => 0,
            _ => p.BoneAncientRib,
        };
        return slot > 0 ? slot : p.BoneAncient;
    }

    internal static double NecromancyPrice(bool isPrefix, CurrencyPrices p) =>
        !isPrefix && p.OmenNecromancyDextral > 0 ? p.OmenNecromancyDextral : p.OmenNecromancy;

    internal static double ErasurePrice(bool isPrefix, CurrencyPrices p) =>
        !isPrefix && p.OmenErasureDextral > 0 ? p.OmenErasureDextral : p.OmenErasure;

    /// <summary>
    /// v1.12 (F1+B): Forgemark 部位對應（腰帶歸 Hide，同 Bone 嘅 Collarbone 分開！）。
    /// 平檔 Max ilvl 64：Crimson Iron／Scarlet Hide／Vermilion Gold；
    /// Greater（35+）：Sanguine Iron／Incurable Hide／Auric Gold；
    /// Perfect（50+）：Sovereign Iron／Undying Hide／Eternal Gold。
    /// </summary>
    internal static (string CheapName, double CheapPrice, string GreaterName, double GreaterPrice, string PerfectName, double PerfectPrice)
        ForgemarkTierInfo(string classKey, CurrencyPrices p) => classKey switch
    {
        "two_hand_swords" => (
            "Crimson Iron", p.ForgemarkCrimsonIron,
            "Sanguine Iron", p.ForgemarkSanguineIron > 0 ? p.ForgemarkSanguineIron : p.ForgemarkGreater,
            "Sovereign Iron", p.ForgemarkSovereignIron > 0 ? p.ForgemarkSovereignIron : p.ForgemarkPerfect),
        "rings" or "amulets" => (
            "Vermilion Gold", p.ForgemarkVermilionGold,
            "Auric Gold", p.ForgemarkAuricGold > 0 ? p.ForgemarkAuricGold : p.ForgemarkGreater,
            "Eternal Gold", p.ForgemarkEternalGold > 0 ? p.ForgemarkEternalGold : p.ForgemarkPerfect),
        // 防具＋腰帶（belts 用 Hide，唔好同 Bone 嘅 Collarbone 共用！）
        _ => (
            "Scarlet Hide", p.ForgemarkScarletHide,
            "Incurable Hide", p.ForgemarkIncurableHide > 0 ? p.ForgemarkIncurableHide : p.ForgemarkGreater,
            "Undying Hide", p.ForgemarkUndyingHide > 0 ? p.ForgemarkUndyingHide : p.ForgemarkPerfect),
    };

    /// <summary>
    /// v2.0 排名 + 成本守則 + 模式推薦（Round 2 A1 拍板）：
    /// - MaxChance：從 !IsRestart && !IsReferenceOnly 且 SuccessPct > 0 揀真正最高成功率作 Recommended（即使 TooExpensive==true），
    ///   若超標則另填 BestValueAlternative 指向唔超標入面最抵路線；
    /// - CostFirst：維持排除 TooExpensive，全超標則 Recommended = null（建議買成品）；
    /// - IsReferenceOnly：唔計入 bestCpp 基準、唔攞標籤、排序沉底。
    /// </summary>
    public static RouteComparison Rank(List<RouteOption> routes, RouteMode mode,
        double? cheapestFinishedChaos = null)
    {
        var scored = routes.Where(r => !r.IsReferenceOnly && r.SuccessPct is > 0).ToList();
        // v1.13 (0009 L13): 毀裝重做路線（IsRestart）與參考路線（IsReferenceOnly）唔計入保留現裝路線嘅最抵基準
        var priced = scored.Where(r => !r.IsRestart && r.CostPerPercent is not null).ToList();
        double? bestCpp = priced.Count > 0 ? priced.Min(r => r.CostPerPercent!.Value) : null;

        foreach (var r in routes)
        {
            if (r.IsReferenceOnly)
            {
                r.CostNote = r.Id.StartsWith("essence", StringComparison.Ordinal) && r.Id != "essence-perfect-na"
                    ? "備注：固定階數保底參考（唔保證達目標 Tier），唔入排名。"
                    : "備注：保護／參考路線（唔係攞目標詞），唔入排名。";
                continue;
            }
            if (r.SuccessPct is null)
            { r.CostNote = "備注：唔係攞目標詞／機率未模型化，唔入排名。"; continue; }
            if (r.SuccessPct <= 0)
            { r.CostNote = "備注：目前狀態／底材 ilvl 唔可能命中目標（0%）。"; continue; }
            if (r.AttemptCostChaos is null)
            { r.CostNote = "備注：材料價未知（未填／查唔到），成本未計，唔可以當平；填價先判斷抵唔抵。"; continue; }
            var notes = new List<string>();
            if (cheapestFinishedChaos is { } fin && r.ExpectedCostChaos is { } exp && exp > fin)
            {
                r.TooExpensive = true;
                notes.Add($"太貴，唔建議用：預期成本約 {exp:0.#} chaos，貴過成品價 {fin:0.#} chaos（{exp / fin:0.#} 倍），直接買成品抵啲");
            }
            if (!r.IsRestart && bestCpp is { } b && r.CostPerPercent is { } cpp && cpp > b * TooExpensiveMultiple)
            {
                r.TooExpensive = true;
                notes.Add($"太貴，唔建議用：每1%成功率成本係最抵路線 {cpp / b:0.#} 倍（閾值 {TooExpensiveMultiple:0} 倍），成功率提升唔成比例");
            }
            if (!r.TooExpensive)
                notes.Add(!r.IsRestart && bestCpp is { } bb && r.CostPerPercent is { } c2
                    ? $"成本備注：每1%成功率約 {c2:0.###} chaos（最抵路線 {bb:0.###}），預期成本約 {r.ExpectedCostChaos:0.#} chaos，成本合理範圍"
                    : $"成本備注：預期成本約 {r.ExpectedCostChaos:0.#} chaos");
            r.CostNote = "備注：" + string.Join("；", notes) + "。";
        }

        // 重做路線（毀裝）與參考路線唔攞最高/最抵標籤
        var nonRestartScored = scored.Where(r => !r.IsRestart).ToList();
        var affordable = nonRestartScored.Where(r => !r.TooExpensive).ToList();
        var maxChanceAll = nonRestartScored
            .OrderByDescending(r => r.SuccessPct)
            .ThenBy(r => r.CostPerPercent ?? double.MaxValue)
            .FirstOrDefault();
        var bestValueAffordable = affordable.Where(r => r.CostPerPercent is not null)
            .OrderBy(r => r.CostPerPercent).FirstOrDefault();
        var bestValueAny = nonRestartScored.Where(r => r.CostPerPercent is not null)
            .OrderBy(r => r.CostPerPercent).FirstOrDefault();

        if (maxChanceAll is not null) maxChanceAll.IsMaxChance = true;
        if ((bestValueAffordable ?? bestValueAny) is { } bv) bv.IsBestValue = true;

        var cmp = new RouteComparison { Routes = routes };
        if (mode == RouteMode.MaxChance)
        {
            cmp.Recommended = maxChanceAll;
            if (cmp.Recommended is { TooExpensive: true })
            {
                cmp.BestValueAlternative = bestValueAffordable;
                cmp.Summary = cmp.BestValueAlternative is { } alt
                    ? $"最大機率模式首選：{cmp.Recommended.Name}（{Planner.FormatPct(cmp.Recommended.SuccessPct!.Value)}）。⚠ 警告：成本超標（見備注）；唔超標最抵替代：{alt.Name}（{Planner.FormatPct(alt.SuccessPct!.Value)}）。"
                    : $"最大機率模式首選：{cmp.Recommended.Name}（{Planner.FormatPct(cmp.Recommended.SuccessPct!.Value)}）。⚠ 警告：全部路線均超標，建議買成品（instant buyout）或換底材。";
            }
            else if (cmp.Recommended is not null)
            {
                cmp.Summary = $"最大機率模式首選：{cmp.Recommended.Name}（{Planner.FormatPct(cmp.Recommended.SuccessPct!.Value)}）。";
            }
            else
            {
                cmp.Summary = "冇可推薦路線：目前狀態／底材 ilvl 冇可命中嘅路線，建議買成品（instant buyout）或換底材。";
            }
        }
        else
        {
            cmp.Recommended = bestValueAffordable;
            cmp.Summary = cmp.Recommended is null
                ? "冇可推薦路線：全部已定價路線均超標（或未填價／冇成功率模型），建議買成品（instant buyout）或先填價比較。"
                : $"成本優先首選：{cmp.Recommended.Name}（每1%成功率成本最低）。";
        }

        // 排序：推薦在前 → 平價替代 → 保留現裝合理路線 → 太貴路線 → 毀裝重做 → 參考路線
        cmp.Routes = routes
            .OrderByDescending(r => ReferenceEquals(r, cmp.Recommended))
            .ThenByDescending(r => cmp.BestValueAlternative is not null && ReferenceEquals(r, cmp.BestValueAlternative))
            .ThenBy(r => r.IsReferenceOnly)
            .ThenBy(r => r.IsRestart)
            .ThenBy(r => r.TooExpensive)
            .ThenByDescending(r => r.SuccessPct ?? -1)
            .ToList();
        return cmp;
    }
}
