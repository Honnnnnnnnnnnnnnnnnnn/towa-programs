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
    string Risk, string Detail, bool IsRestart = false)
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
    public RouteOption? Recommended;   // 按模式揀（太貴唔入選）
    public string Summary = "";
}

internal static class RoutePlanner
{
    /// <summary>太貴閾值：每1%成本超過最抵路線呢個倍數就唔建議。</summary>
    public const double TooExpensiveMultiple = 5.0;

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
            IReadOnlyCollection<string>? present = null)
        {
            if (!hasPool) return null;
            return AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                present ?? s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, lockSide, floor, only)?.ProbPct;
        }

        string rarity = ItemParser.NormalizeRarity(s.Rarity);
        if (s.Corrupted || rarity == "Unique")
            return new RouteComparison { Summary = "件裝已汙染／Unique，冇路線可用，買成品或換底材。" };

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
                    "Omen 鎖邊，池最細，成功率最高嘅崇高用法。"));
                routes.Add(new("exalt-plain", "崇高石（唔用 Omen）", new[] { "exalted" },
                    PoolProb(false) ?? fallbackProbPct, Cost(prices.Exalted),
                    "可逆性中：可能出錯邊填空位",
                    "兩邊合併一池抽，成功率低啲但慳 Omen 錢。"));
                // 同類 Omen：池再收窄到同已有詞同 tag
                if (hasPool)
                {
                    var homoPool = AffixDb.HomogenisingPool(s.ClassKey, target.Side, s.PresentFamilies);
                    var homoProb = homoPool.Contains(family!) ? PoolProb(true, 0, homoPool) : null;
                    if (homoProb is not null)
                        routes.Add(new("exalt-homogenising",
                            $"崇高石 + {(isPrefix ? "Sinistral" : "Dextral")} + Homogenising Omen（同類詞）",
                            new[] { "exalted", omenId }, homoProb,
                            Cost(prices.Exalted, omenCost, prices.OmenHomogenising),
                            "可逆性中；Omen 通常貴",
                            $"Homogenising 只出同已有詞同 tag 嘅詞，池收窄到 {homoPool.Count} 個 family（排除已有後再計）。"));
                }
            }
            else
            {
                routes.Add(new("exalt-plain", $"崇高石（另一邊已滿，唔使 Omen）", new[] { "exalted" },
                    PoolProb(false) ?? fallbackProbPct, Cost(prices.Exalted),
                    "可逆性中：出垃圾填最後空位",
                    "另一邊滿咗，崇高只能加呢邊，食 Omen 係浪費。"));
            }
            foreach (var (label, floor, price, icon) in new[]
            {
                ("Greater 崇高石（最低詞級 35）", 35, prices.GreaterExalted, "exalted-greater"),
                ("Perfect 崇高石（最低詞級 50）", 50, prices.PerfectExalted, "exalted-perfect"),
            })
            {
                if (s.ItemLevel is { } il && il < floor) continue;
                var prob = PoolProb(bothOpen, floor);
                if (prob is null) continue;
                routes.Add(new($"exalt-{floor}", label + (bothOpen ? " + 鎖邊 Omen" : ""),
                    new[] { icon }, prob,
                    bothOpen ? Cost(price, omenCost) : Cost(price),
                    "可逆性中；貨幣貴啲",
                    $"最低詞綴等級 {floor} 過濾低階 Tier，池細咗、成功率升，兼避低 Tier 垃圾。"));
            }
        }

        // ---- 褻瀆 Desecrated（稀有、一件一條、有空位或滿位移除）----
        if (rarity == "Rare" && s.DesecratedCount == 0 && hasPool)
        {
            var normal = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, true);
            if (normal is not null)
            {
                var excl = AffixDb.DesecratedExclusiveCounts(s.ClassKey);
                int exclCount = excl is null ? 0 : (isPrefix ? excl.Value.Prefix : excl.Value.Suffix);
                int poolN = normal.PoolFamilies + exclCount;
                string boneName = BoneName(s.ClassKey);
                double bonePrice = BonePrice(s.ClassKey, prices);
                double necroPrice = NecromancyPrice(isPrefix, prices);
                string necroSide = isPrefix ? "Sinistral" : "Dextral";
                string poolNote = excl is null
                    ? $"池 = 普通{sideTw}池 {normal.PoolFamilies} family + 褻瀆專屬（數目未核實，未計入，成功率係上限估計）"
                    : $"池 = 普通{sideTw}池 {normal.PoolFamilies} + 褻瀆專屬 {exclCount} = {poolN} family";
                string fullNote = open > 0 ? "" : "；呢邊已滿，落 Bone 會先隨機移除一條同邊詞（可能移除好詞）";
                routes.Add(new("desecrated", $"褻瀆 {boneName} + {necroSide} Necromancy 鎖{sideTw}（Well of Souls 三揀一）",
                    new[] { "desecrated" }, DesecratedHitPct(poolN, false),
                    Cost(bonePrice, necroPrice),
                    "一件只可一條褻瀆詞；唔啱要用 Omen of Light+無效石移除先可重試（貴）" + fullNote,
                    $"三個唔同 family 不放回抽，命中 = 3÷{poolN}。{poolNote}。Ancient Bone（最低詞級 40）池再細啲但貴好多。"));
                var ancient = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                    s.PresentFamilies, s.OpenPrefix, s.OpenSuffix, true, minModLevel: 40);
                if (ancient is not null)
                {
                    int ancientN = ancient.PoolFamilies + exclCount;
                    routes.Add(new("desecrated-ancient",
                        $"褻瀆 Ancient Bone（最低詞級 40）+ {necroSide} Necromancy 鎖{sideTw}（三揀一）",
                        new[] { "desecrated" }, DesecratedHitPct(ancientN, false),
                        Cost(AncientBonePrice(s.ClassKey, prices), necroPrice),
                        "一件只可一條褻瀆詞；Ancient Bone 通常貴好多，成本備注要睇" + fullNote,
                        $"最低詞綴等級 40 過濾普通池到 {ancient.PoolFamilies} family，總池 {ancientN}，命中 = 3÷{ancientN}。"));
                }
                routes.Add(new("desecrated-echoes", $"褻瀆 {boneName} + {necroSide} Necromancy + Abyssal Echoes（重抽一組三揀一）",
                    new[] { "desecrated" }, DesecratedHitPct(poolN, true),
                    Cost(bonePrice, necroPrice, prices.OmenEchoes),
                    "同上；Echoes 令命中率近乎翻倍但 Omen 價要計" + fullNote,
                    $"兩組三揀一（可保留第一組），命中 = 1-(1-3÷{poolN})²。{poolNote}。"));
            }
        }

        // ---- Essence 保底 ----
        if (family is not null && EssenceMap.TryGetValue(family, out var ess) && !s.HasEssenceMod)
        {
            if (rarity == "Magic" && ess.Greater.Length > 0)
                routes.Add(new("essence-greater", ess.Greater, new[] { "essence-greater" },
                    100, Cost(prices.Essence), "保底必中；用咗一件唯一 Essence 位",
                    "魔法→稀有同時保底目標詞，成功率 100%。一件只可一條 Essence 詞。"));
            if (rarity == "Rare" && ess.Perfect is not null)
                routes.Add(new("essence-perfect", ess.Perfect, new[] { "essence-perfect" },
                    100, Cost(prices.PerfectEssence),
                    "保底必中但隨機移除一條現有詞（配 Crystallisation Omen 指定移除邊）；用咗 Essence 位",
                    "稀有裝移除一條再加保底詞。" + ess.PerfectNote));
            else if (rarity == "Rare" && ess.Perfect is null && ess.PerfectNote.Length > 0)
                routes.Add(new("essence-perfect-na", "Perfect Essence（唔啱呢個目標）", new[] { "essence-perfect" },
                    null, null, "唔建議", ess.PerfectNote + "，所以唔列入成功率比較。"));
        }

        // ---- 重鑄標記 Forgemark（聯盟 Reforging Bench，換走一條垃圾詞）----
        if (rarity == "Rare" && !s.HasFractured && hasPool)
        {
            // 假設換走同邊一條非目標垃圾詞：佢嘅 family 回到池，其他已有詞排除
            var presentSide = s.PresentFamilies
                .Where(f => AffixDb.FamilyOf(s.ClassKey, f)?.Side == target.Side && f != family).ToList();
            if (presentSide.Count > 0)
            {
                var presentAfter = s.PresentFamilies.Except(new[] { presentSide[0] }).ToList();
                if (s.ClassKey.StartsWith("jewel"))
                {
                    // v1.13.1 (0009 L11, Nene 覆核修正＋雙重核實): 稀有珠寶專用 Raw Bloodstone
                    //（任何 ilvl 適用、冇 Greater/Perfect 檔、結果變 Fractured 鎖死）。
                    var jewelProb = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                        presentAfter, 1, 1, true, 0)?.ProbPct;
                    if (jewelProb is not null)
                        routes.Add(new("forgemark-raw-bloodstone", "Forgemark 重鑄（Raw Bloodstone，珠寶專用）",
                            new[] { "fracturing" }, jewelProb, Cost(prices.ForgemarkRawBloodstone),
                            "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；珠寶冇 Greater/Perfect 檔（目前只計單換 1 條）",
                            $"稀有珠寶專用 Raw Bloodstone（無 ilvl 上限，無最低詞級過濾）：標記一條{sideTw}垃圾詞換隨機新詞並鎖死。"));
                }
                else
                {
                    var (cheapName, cheapPrice, greaterName, greaterPrice, perfectName, perfectPrice) =
                        ForgemarkTierInfo(s.ClassKey, prices);
                    // v1.12 (P1-B): ilvl <= 64 先可以用平檔 Forgemark（Crimson Iron / Scarlet Hide / Vermilion Gold）
                    if (s.ItemLevel!.Value <= 64)
                    {
                        var cheapProb = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                            presentAfter, 1, 1, true, 0)?.ProbPct;
                        if (cheapProb is not null)
                            routes.Add(new("forgemark-cheap", $"平檔 Forgemark 重鑄（{cheapName}，限 ilvl≤64）",
                                new[] { "fracturing" }, cheapProb, Cost(cheapPrice),
                                "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；目前只計單換 1 條",
                                $"ilvl≤64 可用平檔 {cheapName}（比 Greater 平 80–280 倍），無最低詞級過濾。"));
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
                            presentAfter, 1, 1, true, floor)?.ProbPct;
                        if (prob is null) continue;
                        routes.Add(new(id, label, new[] { "fracturing" }, prob,
                            Cost(price),
                            "一次性：一件只可重鑄一次，結果詞變 Fractured 鎖死；揀邊條換由你定，唔會傷其他詞（目前只計單換 1 條）",
                            $"聯盟 Reforging Bench（Varric）：標記一條{sideTw}垃圾詞換隨機新詞並鎖死。{ilvlJumpNote}"));
                    }
                }
            }
        }

        // ---- 混沌石（滿位換詞）----
        if (rarity == "Rare" && open <= 0 && s.TotalMods > 0)
        {
            int sideMods = isPrefix ? s.PrefixMods : s.SuffixMods;
            var poolProb = PoolProb(true) ?? fallbackProbPct;
            double removeOk = sideMods > 0 ? Math.Max(0, sideMods - 1) / (double)sideMods : 0;
            routes.Add(new("chaos-erasure", $"混沌石 + {(isPrefix ? "Sinistral" : "Dextral")} Erasure（移除{sideTw}再加）",
                new[] { "chaos" }, removeOk * poolProb,
                Cost(prices.Chaos, ErasurePrice(isPrefix, prices)),
                "隨機移除同邊一條，可能移除好詞；可重複但每次都賭",
                $"成功率估計 = 移除到垃圾詞（{Math.Max(0, sideMods - 1)}/{sideMods}）× 加到目標（池計 {Planner.FormatPct(poolProb)}）。Whittling 版移除最低詞級嗰條，垃圾詞係最低先 deterministic，唔好亂用。"));
        }

        // ---- 三合一重鑄 Forgemaster's Bench ----
        if (rarity is "Rare" or "Magic" && hasPool)
        {
            var normal = AffixDb.PoolProbability(s.ClassKey, s.ItemLevel!.Value, family!,
                Array.Empty<string>(), 1, 1, true);
            if (normal is not null)
            {
                int draws = rarity == "Rare" ? 3 : 1;
                routes.Add(new("reforge-bench", "三合一重鑄 Forgemaster's Bench（3 件同底材同稀有度）",
                    new[] { "regal" }, ReforgeBenchHitPct(normal.PoolFamilies, draws),
                    prices.BaseItem > 0 ? prices.BaseItem * 2 : null,
                    "三件全毀換一件全新隨機裝，現有好詞唔保留；ilvl = 三件最低",
                    $"新裝{sideTw}最多 {draws} 條不放回抽，目標出現率估計（實際詞數隨機，係上限）。成本 = 另外 2 件同底材價。備注：呢條係毀裝重做路線，同保留現裝嘅路線唔同性質，唔做首選，只作對照。", IsRestart: true));
            }
        }

        // ---- 破裂鎖詞（保護路線，唔係攞新詞）----
        int fracturable = s.TotalMods - s.DesecratedCount;
        if (rarity == "Rare" && !s.HasFractured && fracturable >= 4)
            routes.Add(new("fracturing", "Fracturing Orb 鎖一條現有好詞（保護路線）",
                new[] { "fracturing" }, null, Cost(prices.Fracturing),
                $"隨機鎖 {fracturable} 條可破裂詞入面一條（鎖中指定嗰條 {Planner.FormatPct(100.0 / fracturable)}），鎖錯冇得救；褻瀆詞唔計唔鎖得",
                "唔係攞目標詞，係鎖住已有核心詞先再洗其他位。鎖咗之後唔可以再 Forgemark。"));

        // ---- Vaal：危險，唔推薦 ----
        routes.Add(new("vaal", "Vaal Orb 腐化（✗ 唔建議）", new[] { "divine" },
            null, null, "腐化不可逆，結果隨機（無變化/洗詞/enchant/socket），官方機率未公佈",
            "唔係攞目標詞嘅可靠方法，主力裝唔好賭；要賭用備用品。"));

        return Rank(routes, mode, cheapestFinishedChaos);
    }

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

    /// <summary>排名 + 成本守則 + 模式推薦。太貴唔做首選。</summary>
    public static RouteComparison Rank(List<RouteOption> routes, RouteMode mode,
        double? cheapestFinishedChaos = null)
    {
        var scored = routes.Where(r => r.SuccessPct is > 0).ToList();
        // v1.13 (0009 L13): 毀裝重做路線（IsRestart）唔計入保留現裝路線嘅最抵基準，
        // 避免平底材令所有保留現裝路線全部被標太貴而無首選。
        var priced = scored.Where(r => !r.IsRestart && r.CostPerPercent is not null).ToList();
        double? bestCpp = priced.Count > 0 ? priced.Min(r => r.CostPerPercent!.Value) : null;

        foreach (var r in routes)
        {
            if (r.SuccessPct is null)
            { r.CostNote = "備注：唔係攞目標詞／機率未模型化，唔入排名。"; continue; }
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

        // 重做路線（毀裝）唔同保留現裝比較，唔做首選/最高/最抵標籤
        var eligible = scored.Where(r => !r.TooExpensive && !r.IsRestart).ToList();
        var maxChance = eligible.OrderByDescending(r => r.SuccessPct).FirstOrDefault();
        var bestValue = eligible.Where(r => r.CostPerPercent is not null)
            .OrderBy(r => r.CostPerPercent).FirstOrDefault();
        if (maxChance is not null) maxChance.IsMaxChance = true;
        if (bestValue is not null) bestValue.IsBestValue = true;

        var cmp = new RouteComparison { Routes = routes };
        cmp.Recommended = mode == RouteMode.MaxChance ? maxChance : (bestValue ?? maxChance);
        cmp.Summary = cmp.Recommended is null
            ? "冇可推薦路線：全部太貴／冇成功率模型，建議買成品（instant buyout）或換底材。"
            : mode == RouteMode.MaxChance
                ? $"最大機率模式首選：{cmp.Recommended.Name}（{Planner.FormatPct(cmp.Recommended.SuccessPct!.Value)}）。" +
                  (cmp.Recommended.CostNote.Contains("太貴") ? "⚠ 成本警告見備注。" : "太貴路線已排除，唔會推天價。")
                : $"成本優先首選：{cmp.Recommended.Name}（每1%成功率成本最低）。";
        // 排序：推薦在前，其餘按成功率降序，太貴/無模型沉底
        cmp.Routes = routes
            .OrderByDescending(r => ReferenceEquals(r, cmp.Recommended))
            .ThenBy(r => r.TooExpensive)
            .ThenByDescending(r => r.SuccessPct ?? -1)
            .ToList();
        return cmp;
    }
}
