namespace PoE2CraftAdvisor;

// ---------- v1.9 互動逐步實作（Lam：完成第一步填實際詞綴，左右同步更新） ----------
// 左欄「實作進度」同右邊流程圖共用同一個 CraftSession：
// 每確認一步實際結果 -> 更新裝備狀態（空位/已有詞/目標達成）->
// 右邊計劃即時用新狀態重算（已完成步打勾、當前步高亮、下一步材料/
// 成功率/失敗率/累計聯合/預期剩餘成本/失敗分支全部跟新狀態）。
// 改目標詞綴同樣即時重算（SyncTargets 保留已達成判定）。

/// <summary>裝備上現有嘅一條詞綴（實作進度用）。</summary>
internal sealed record SessionMod(string Side, string Text, int? Tier = null, string Family = "", bool IsDesecrated = false)
{
    public string Display => $"[{(IsDesecrated ? "褻瀆" : "")}{(Side == "Prefix" ? "前綴" : "後綴")}{(Tier is null ? "" : $" T{Tier}")}] {Text}";
}

/// <summary>一個目標詞綴同佢嘅達成狀態。</summary>
internal sealed class SessionTarget
{
    public CraftTarget Mod { get; }
    public double ProbPct { get; set; }
    public bool Done { get; set; }
    public string DoneByText { get; set; } = "";
    public SessionTarget(CraftTarget mod, double probPct) { Mod = mod; ProbPct = probPct; }
    public SessionTarget Clone() => new(Mod, ProbPct) { Done = Done, DoneByText = DoneByText };
}

/// <summary>一步實作記錄（右邊流程圖已完成卡 + 左欄記錄）。</summary>
internal sealed record SessionLogEntry(int StepNo, string Action, string ResultText, bool HitTarget, string Note);

internal sealed class CraftSession
{
    public string Rarity { get; private set; }
    public int OpenPrefix { get; private set; }
    public int OpenSuffix { get; private set; }
    public bool Corrupted { get; private set; }
    public List<SessionMod> PresentMods { get; private set; }
    public List<SessionTarget> Targets { get; private set; }
    public List<SessionLogEntry> Log { get; private set; } = new();
    // v1.10 pool probability context: which affix pool this item rolls from.
    public string ClassKey { get; private set; } = "";
    public int? ItemLevel { get; private set; }
    // v1.11 route state
    public int DesecratedCount { get; private set; }
    public bool HasFractured { get; private set; }
    public bool HasEssenceMod { get; private set; }

    private readonly Stack<Snapshot> _history = new();
    private Snapshot _initial;

    // v1.13 (0009 L8): Snapshot preserves ClassKey/ItemLevel/Desecrated/Fractured/Essence for Undo & Reset.
    private sealed record Snapshot(string Rarity, int OpenP, int OpenS, bool Corrupted,
        string ClassKey, int? ItemLevel, int DesecratedCount, bool HasFractured, bool HasEssenceMod,
        List<SessionMod> Mods, List<SessionTarget> Targets, List<SessionLogEntry> Log);

    public int TotalMods => PresentMods.Count;
    public int PrefixCount => PresentMods.Count(m => m.Side == "Prefix");
    public int SuffixCount => PresentMods.Count(m => m.Side == "Suffix");
    public int MaxPrefix => PrefixCount + OpenPrefix;
    public int MaxSuffix => SuffixCount + OpenSuffix;
    public bool CanUndo => _history.Count > 0;
    public bool AllTargetsDone => Targets.Count > 0 && Targets.All(t => t.Done);
    public List<SessionTarget> RemainingTargets => Targets.Where(t => !t.Done).ToList();

    public CraftSession(string rarity, int openPrefix, int openSuffix,
        IEnumerable<SessionMod>? presentMods = null,
        IEnumerable<(CraftTarget mod, double probPct)>? targets = null,
        bool corrupted = false, string classKey = "", int? itemLevel = null,
        int desecratedCount = 0, bool hasFractured = false, bool hasEssenceMod = false)
    {
        ClassKey = classKey; ItemLevel = itemLevel;
        Rarity = ItemParser.NormalizeRarity(rarity);
        OpenPrefix = Math.Max(0, openPrefix);
        OpenSuffix = Math.Max(0, openSuffix);
        Corrupted = corrupted;
        DesecratedCount = desecratedCount;
        HasFractured = hasFractured;
        HasEssenceMod = hasEssenceMod;
        PresentMods = presentMods?.ToList() ?? new();
        Targets = targets?.Select(t => new SessionTarget(t.mod, t.probPct)).ToList() ?? new();
        MarkDoneFromPresent();
        _initial = TakeSnapshot();
    }

    /// <summary>由解析好嘅裝備建立 session（貼上更新後裝備同步都用呢個狀態）。</summary>
    public static CraftSession FromItem(ItemInfo item,
        IEnumerable<(CraftTarget mod, double probPct)>? targets = null)
    {
        var (maxP, maxS) = item.SlotCaps();
        string classKey = AffixDb.ClassKeyFor(item) ?? "";
        // v1.13 (0009 L4): 包含已揭露嘅褻瀆前綴/後綴，避免 MaxPrefix/TotalMods 漏計同 Fracturing 雙扣。
        var mods = new List<SessionMod>();
        foreach (var m in item.Mods)
        {
            if (m.Kind is "Prefix" or "Suffix")
            {
                string fam = AffixDb.MatchFamily(classKey, m.Kind, m.Text) ?? "";
                mods.Add(new SessionMod(m.Kind, m.Text, m.Tier, fam, false));
            }
            else if (m.Kind == "Desecrated")
            {
                string? side = (m.Header.Contains("Prefix") || m.Header.Contains("前綴")) ? "Prefix"
                    : (m.Header.Contains("Suffix") || m.Header.Contains("後綴")) ? "Suffix" : null;
                if (side is not null)
                {
                    string fam = AffixDb.MatchFamily(classKey, side, m.Text) ?? "";
                    mods.Add(new SessionMod(side, m.Text, m.Tier, fam, true));
                }
            }
        }
        int openP = item.HasSideInfo ? Math.Max(0, maxP - item.PrefixCount - item.DesecratedPrefixCount) : 0;
        int openS = item.HasSideInfo ? Math.Max(0, maxS - item.SuffixCount - item.DesecratedSuffixCount) : 0;
        string rarity = ItemParser.NormalizeRarity(item.Rarity);
        return new CraftSession(rarity, openP, openS, mods, targets, item.Corrupted,
            classKey, item.ItemLevel, item.DesecratedCount, item.HasFractured, item.HasEssenceMod);
    }

    /// <summary>Families already on the item: explicit family from the dropdown,
    /// otherwise recognised from the rolled text. These leave the pool, so a
    /// junk roll still raises the next step's success rate (v1.10).</summary>
    public List<string> PresentFamilies()
    {
        var result = new List<string>();
        foreach (var m in PresentMods)
        {
            string? fam = m.Family.Length > 0 ? m.Family
                : ClassKey.Length > 0 ? AffixDb.MatchFamily(ClassKey, m.Side, m.Text) : null;
            if (fam is not null && !result.Contains(fam)) result.Add(fam);
        }
        return result;
    }

    public CraftState ToCraftState() => new()
    {
        Rarity = Rarity,
        OpenPrefix = OpenPrefix,
        OpenSuffix = OpenSuffix,
        TotalMods = TotalMods,
        Corrupted = Corrupted,
        ClassKey = ClassKey,
        ItemLevel = ItemLevel,
        PresentFamilies = PresentFamilies(),
        DesecratedCount = DesecratedCount,
        HasFractured = HasFractured,
        HasEssenceMod = HasEssenceMod,
        PrefixMods = PrefixCount, SuffixMods = SuffixCount,
    };

    /// <summary>按目前狀態重算計劃：只計未達成目標，空位/Omen/成功率全部跟新狀態。</summary>
    public PlanResult CurrentPlan(CurrencyPrices prices) =>
        Planner.Build(ToCraftState(), RemainingTargets.Select(t => (t.Mod, t.ProbPct)).ToList(), prices);

    /// <summary>右邊流程圖當前步 = 計劃第一個非可選步（冇就 null，即做完/冇目標）。</summary>
    public PlanStep? CurrentStep(CurrencyPrices prices) =>
        CurrentPlan(prices).Steps.FirstOrDefault(s => !s.Optional);

    /// <summary>改目標詞綴（勾選/機率）即時同步：保留已達成，新增目標即刻對現有詞判定。</summary>
    public void SyncTargets(IEnumerable<(CraftTarget mod, double probPct)> targets)
    {
        var next = new List<SessionTarget>();
        foreach (var (mod, prob) in targets)
        {
            var existing = Targets.FirstOrDefault(t => SameTarget(t.Mod, mod));
            if (existing is not null) { existing.ProbPct = prob; next.Add(existing); }
            else next.Add(new SessionTarget(mod, prob));
        }
        Targets = next;
        MarkDoneFromPresent();
    }

    private static bool SameTarget(CraftTarget a, CraftTarget b) =>
        (a.Family.Length > 0 && a.Family == b.Family) || (a.Name == b.Name && a.Side == b.Side);

    /// <summary>實際出嘅詞係咪某個目標：family 相同 / alias 命中 / 關鍵詞命中 / 核心文字相同。</summary>
    public static bool MatchesTarget(SessionMod mod, CraftTarget target)
    {
        if (mod.Side != target.Side) return false;
        if (target.Family.Length > 0 && mod.Family.Length > 0)
            return target.Family == mod.Family;
        if (target.Family.Length > 0 && AffixDb.AliasMatches(mod.Text, target.Family))
            return true;
        if (mod.Family.Length > 0 && AffixDb.AliasMatches(target.Name, mod.Family))
            return true;
        if (target.Keywords is { Length: > 0 } kw &&
            kw.Any(k => mod.Text.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return true;
        string coreMod = AffixDb.CoreText(mod.Text);
        string coreTarget = AffixDb.CoreText(target.Name);
        return coreMod.Length >= 3 && coreTarget.Length >= 3 &&
               (coreMod == coreTarget || coreTarget.Contains(coreMod) || coreMod.Contains(coreTarget));
    }

    private static readonly System.Text.RegularExpressions.Regex SingleParenRangeRe =
        new(@"\([^()]+\)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>v1.12.1: 判斷輸入係咪只得數值（例如 "150"、"+150%"、"20"、"12-24"），冇詞名。</summary>
    public static bool IsBareNumericValue(string text)
    {
        string s = text.Trim();
        if (s.Length == 0) return false;
        bool hasDigit = false;
        foreach (char ch in s)
        {
            if (char.IsDigit(ch)) { hasDigit = true; continue; }
            if (ch is '+' or '-' or '—' or '–' or '~' or '%' or '.' or ' ' or '至' or '到') continue;
            return false;
        }
        return hasDigit;
    }

    /// <summary>
    /// v1.12.1: 結合詞名同實測數值，確保「已有詞綴」顯示詞名＋數值，唔會只剩 "[前綴] 150"。
    /// 若詞名得一個範圍佔位（例「增加(170—179)%物理傷害」），直接代換做「增加150%物理傷害」；否則拼「詞名（數值）」。
    /// </summary>
    public static string FormatAffixWithValue(string affixName, string valueText)
    {
        string name = affixName.Trim();
        string val = valueText.Trim();
        if (name.Length == 0) return val;
        if (val.Length == 0) return name;
        var matches = SingleParenRangeRe.Matches(name);
        if (matches.Count == 1 && !val.Contains(' '))
        {
            var m = matches[0];
            string cleanVal = val.TrimStart('+');
            bool nameHasPctAfter = m.Index + m.Length < name.Length && name[m.Index + m.Length] == '%';
            if (nameHasPctAfter && cleanVal.EndsWith('%')) cleanVal = cleanVal.TrimEnd('%');
            return name[..m.Index] + cleanVal + name[(m.Index + m.Length)..];
        }
        return $"{name}（{val}）";
    }

    /// <summary>
    /// v1.12.1: 統一解析實作進度三種入詞方式（(a) 繁中打字、(b) 下拉揀詞、(c) 只打數值）：
    /// - 下拉＋空值 → 用下拉詞名與 family；
    /// - 下拉＋純數值（例 "150"）→ 詞名＋數值合併，保留下拉 family；
    /// - 冇揀下拉＋純數值 → 若同邊有未達成目標，承接當前未達成目標嘅詞名＋family（唔再跌成 "[前綴] 150"）；
    /// - 打字入詞（帶詞名）→ 保留原文並用 AffixDb.MatchFamily 反推 family。
    /// </summary>
    public static (string Side, string Text, string Family) ResolveActualInput(
        CraftSession session, string selectedSide,
        string? optionSide, string? optionText, string? optionFamily,
        string rawValueText)
    {
        string side = selectedSide == "Suffix" ? "Suffix" : "Prefix";
        string val = rawValueText.Trim();
        string optSide = optionSide == "Suffix" ? "Suffix" : (optionSide == "Prefix" ? "Prefix" : "");
        string optText = (optionText ?? "").Trim();
        string optFam = (optionFamily ?? "").Trim();

        if (val.Length == 0)
        {
            if (optText.Length == 0) return (side, "", "");
            string useSide = optSide.Length > 0 ? optSide : side;
            string fam = optFam.Length > 0 ? optFam : (AffixDb.MatchFamily(session.ClassKey, useSide, optText) ?? "");
            return (useSide, optText, fam);
        }

        if (IsBareNumericValue(val))
        {
            // 有揀下拉（且同邊，或者未特別改邊）→ 合併下拉詞名＋數值
            if (optText.Length > 0 && (optSide.Length == 0 || optSide == side))
            {
                string useSide = optSide.Length > 0 ? optSide : side;
                string fam = optFam.Length > 0 ? optFam : (AffixDb.MatchFamily(session.ClassKey, useSide, optText) ?? "");
                return (useSide, FormatAffixWithValue(optText, val), fam);
            }
            // 冇揀下拉只打數值 → 若同邊有未達成目標，承接當前目標詞名＋family
            var curTarget = session.RemainingTargets.FirstOrDefault(t => t.Mod.Side == side);
            if (curTarget is not null)
            {
                string fam = curTarget.Mod.Family.Length > 0
                    ? curTarget.Mod.Family
                    : (AffixDb.MatchFamily(session.ClassKey, side, curTarget.Mod.Name) ?? "");
                return (side, FormatAffixWithValue(curTarget.Mod.Name, val), fam);
            }
            return (side, $"未指定詞綴（{val}）", "");
        }

        // 打字入詞（帶詞名）：優先用輸入文字本身反推 family，避免誤套唔相關嘅下拉 family
        string matchedFam = AffixDb.MatchFamily(session.ClassKey, side, val) ?? "";
        if (matchedFam.Length == 0 && optFam.Length > 0 && optSide == side && AffixDb.AliasMatches(val, optFam))
            matchedFam = optFam;
        return (side, val, matchedFam);
    }

    private void MarkDoneFromPresent()
    {
        foreach (var t in Targets.Where(t => !t.Done))
        {
            var hit = PresentMods.FirstOrDefault(m => MatchesTarget(m, t.Mod));
            if (hit is not null) { t.Done = true; t.DoneByText = hit.Text; }
        }
    }

    /// <summary>
    /// 確認一步實際結果：填上實際出嘅詞綴。
    /// 稀有度自動推進：Normal+1詞→Magic（1前1後）；Magic 滿2詞後再加→Rare（3前3後，
    /// 即富豪石/Essence 嗰步）；Rare 直接填空位。邊邊冇空位就拒絕（回傳錯誤訊息，狀態唔變）。
    /// 成功回傳 null。
    /// </summary>
    public string? ApplyResult(string side, string text, int? tier = null, string family = "", string action = "")
    {
        text = text.Trim();
        if (text.Length == 0) return "未填實際出嘅詞綴：揀下拉或者打字先。";
        if (Corrupted) return "件裝已汙染，唔可以再加詞綴。";
        if (Rarity is "Unique") return "Unique 唔可以跟呢個流程加詞綴。";

        // 先計新稀有度同空位，確認合法先改狀態（失敗唔留半截）
        string newRarity = Rarity;
        int openP = OpenPrefix, openS = OpenSuffix;
        int countP = PrefixCount + (side == "Prefix" ? 1 : 0);
        int countS = SuffixCount + (side == "Suffix" ? 1 : 0);
        if (Rarity == "Normal")
        {
            newRarity = "Magic";
            openP = 1 - countP; openS = 1 - countS;
        }
        else if (Rarity == "Magic" && TotalMods >= 2)
        {
            // 富豪石/Essence：魔法→稀有，空位變 3/3（珠寶 2/2）減現有
            int rareCap = ClassKey.StartsWith("jewel") ? 2 : 3;
            newRarity = "Rare";
            openP = rareCap - countP; openS = rareCap - countS;
        }
        else
        {
            if (side == "Prefix") openP--; else openS--;
        }
        if (openP < 0 || openS < 0)
            return $"{(side == "Prefix" ? "前綴" : "後綴")}已經滿咗，呢條詞填唔入——係咪揀錯邊？或者要先騰位（無效石）再填。";

        // v1.12.1: 若呼叫端未傳 family，自動按文字反推 family，確保目標判定同詞綴池排除一致
        string resolvedFamily = family.Trim();
        if (resolvedFamily.Length == 0)
            resolvedFamily = AffixDb.MatchFamily(ClassKey, side, text) ?? "";

        _history.Push(TakeSnapshot());
        Rarity = newRarity; OpenPrefix = openP; OpenSuffix = openS;
        var mod = new SessionMod(side, text, tier, resolvedFamily);
        PresentMods.Add(mod);
        var hit = Targets.FirstOrDefault(t => !t.Done && MatchesTarget(mod, t.Mod));
        if (hit is not null) { hit.Done = true; hit.DoneByText = text; }
        Log.Add(new SessionLogEntry(Log.Count + 1,
            action.Length > 0 ? action : "落材料",
            mod.Display,
            hit is not null,
            hit is not null ? $"✓ 中目標「{hit.Mod.Name}」" : "✗ 唔係目標詞（填咗一個空位）"));
        return null;
    }

    /// <summary>貼上更新後裝備文字同步：成個狀態以解析結果為準（可復原）。</summary>
    public string? ApplyParsedItem(ItemInfo item)
    {
        if (!item.HasSideInfo)
            return "貼上嘅文字冇前綴/後綴標記（要用 Ctrl+Alt+C 進階複製），同步唔到，狀態冇變。";
        _history.Push(TakeSnapshot());
        var fresh = FromItem(item, Targets.Select(t => (t.Mod, t.ProbPct)));
        Rarity = fresh.Rarity; OpenPrefix = fresh.OpenPrefix; OpenSuffix = fresh.OpenSuffix;
        Corrupted = fresh.Corrupted; PresentMods = fresh.PresentMods; Targets = fresh.Targets;
        ClassKey = fresh.ClassKey; ItemLevel = fresh.ItemLevel;
        DesecratedCount = fresh.DesecratedCount;
        HasFractured = fresh.HasFractured; HasEssenceMod = fresh.HasEssenceMod;
        // 已達成判定以新裝備為準：之前中咗但新裝冇咗嘅目標要還原未達成
        foreach (var t in Targets)
        {
            var hit = PresentMods.FirstOrDefault(m => MatchesTarget(m, t.Mod));
            t.Done = hit is not null;
            t.DoneByText = hit?.Text ?? "";
        }
        Log.Add(new SessionLogEntry(Log.Count + 1, "貼上更新後裝備同步",
            $"前綴 {PrefixCount}/{MaxPrefix}、後綴 {SuffixCount}/{MaxSuffix}",
            Targets.Any(t => t.Done), "狀態以貼上裝備為準"));
        return null;
    }

    /// <summary>復原一步（確認錯咗/填錯）。冇歷史回傳 false。</summary>
    public bool Undo()
    {
        if (_history.Count == 0) return false;
        Restore(_history.Pop());
        return true;
    }

    /// <summary>重置返開始實作嗰陣嘅狀態（目標勾選保留開始嗰陣嘅清單）。</summary>
    public void Reset()
    {
        _history.Clear();
        Restore(_initial);
    }

    /// <summary>左欄狀態摘要（同右邊流程圖同一來源，永遠一致）。</summary>
    public string StatusSummary()
    {
        string rarityTw = Rarity switch
        {
            "Normal" => "白裝", "Magic" => "魔法", "Rare" => "稀有", "Unique" => "Unique", var r => r,
        };
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"目前狀態：{rarityTw}｜前綴 {PrefixCount}/{MaxPrefix}（空 {OpenPrefix}）｜後綴 {SuffixCount}/{MaxSuffix}（空 {OpenSuffix}）");
        if (PresentMods.Count > 0)
        {
            sb.AppendLine("已有詞綴：");
            foreach (var m in PresentMods) sb.AppendLine("  " + m.Display);
        }
        if (Targets.Count > 0)
        {
            sb.AppendLine("目標進度：");
            foreach (var t in Targets)
                sb.AppendLine(t.Done ? $"  ✓ {t.Mod.Name}（已達成）" : $"  ○ {t.Mod.Name}（未達成）");
        }
        else sb.AppendLine("目標進度：未揀目標詞綴（喺③勾選）。");
        return sb.ToString().TrimEnd();
    }

    private Snapshot TakeSnapshot() => new(Rarity, OpenPrefix, OpenSuffix, Corrupted,
        ClassKey, ItemLevel, DesecratedCount, HasFractured, HasEssenceMod,
        PresentMods.ToList(), Targets.Select(t => t.Clone()).ToList(), Log.ToList());

    private void Restore(Snapshot s)
    {
        Rarity = s.Rarity; OpenPrefix = s.OpenP; OpenSuffix = s.OpenS;
        Corrupted = s.Corrupted;
        ClassKey = s.ClassKey; ItemLevel = s.ItemLevel;
        DesecratedCount = s.DesecratedCount; HasFractured = s.HasFractured; HasEssenceMod = s.HasEssenceMod;
        PresentMods = s.Mods.ToList();
        Targets = s.Targets.Select(t => t.Clone()).ToList(); Log = s.Log.ToList();
    }
}
