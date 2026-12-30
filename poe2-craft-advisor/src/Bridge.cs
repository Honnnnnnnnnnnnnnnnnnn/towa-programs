using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoE2CraftAdvisor;

// ---------- v2.0.0 純 net8.0 JSON Bridge（WebView2 Host 與 --serve-ui 測試 server 共用） ----------

internal sealed class BridgeServices
{
    public Func<string?> ReadClipboard { get; init; } = () => null;
    public Action<string> WriteClipboard { get; init; } = _ => { };
    public Action<string> OpenExternalUrl { get; init; } = _ => { };
    public Func<string, Task<MaterialPriceResult>> FetchPricesAsync { get; init; } = MaterialPrices.FetchAsync;
    public Func<string, string, List<string>, Task<TradeResult>> SearchFinishedAsync { get; init; } = TradeChecker.SearchFinishedAsync;
    public Func<Task<UpdateManifest?>> CheckUpdateAsync { get; init; } = () => Task.FromResult<UpdateManifest?>(null);
    public Func<UpdateManifest, Action<string>, Task<string?>> DownloadUpdateAsync { get; init; } = (_, _) => Task.FromResult<string?>(null);
    public Action<string> ApplyUpdate { get; init; } = _ => { };
}

internal sealed class CraftAppBridge
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "www.pathofexile.com",
        "pathofexile.com",
        "github.com",
        "developer.microsoft.com",
    };

    private readonly BridgeServices _services;
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private readonly SemaphoreSlim _tradeGate = new(1, 1);
    private readonly SemaphoreSlim _simGate = new(1, 1);
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private readonly object _stateLock = new();
    private long _stateVersion;

    private CraftSession _session;
    private ItemInfo? _item;
    private readonly CurrencyPrices _prices = new();
    private readonly List<TargetEntry> _selectedTargets = new();
    private readonly Dictionary<int, string> _routeOverrides = new();

    private string _league = "Conquerors of Wraeclast";
    private RouteMode _mode = RouteMode.MaxChance;
    private string _baseType = "";
    private bool _clipboardWatch;
    private string _statusText = "就緒：貼上 PoE2 裝備進階複製文字（Ctrl+Alt+C），或直接喺左邊揀手動設定。";
    private bool _statusWarn;
    private BannerDto? _banner;

    private string _priceSourceNote = "材料價：未自動查（可手動覆寫或撳「自動查材料價」）";
    private DateTimeOffset? _pricesFetchedAt;

    private bool _tradeLoading;
    private DateTimeOffset? _cheapestFinishedAt;
    private double? _cheapestFinished;
    private TradeResult? _tradeResult;
    private TradeFilterReport? _lastFilterReport;

    private SimulationDto? _simulation;

    private string _updateStatus = "idle";
    private UpdateManifest? _pendingUpdate;
    private string? _stagedBat;
    private string _updateMessage = "";

    private string _lastDetectedClipboard = "";
    private string _lastParsedItemText = "";

    private sealed class TargetEntry
    {
        public string Id { get; init; } = "";
        public CraftTarget Target { get; set; } = null!;
        public double ProbPct { get; set; }
        public double? ManualProbOverride { get; set; }
        public bool HasPoolProb { get; set; }
        public string TradeStatId => Target.TradeStatId.Length > 0
            ? Target.TradeStatId
            : Catalog.TradeStatIdForFamily(Target.Family, Target.Name);
    }

    private sealed record PriceFieldDef(
        string Key, string GroupId, string MaterialId, string Label, string NameEn,
        Func<CurrencyPrices, double> Getter, Action<CurrencyPrices, double> Setter);

    private static readonly PriceFieldDef[] PriceFields =
    {
        // Group 1: currency (9)
        new("transmutation", "currency", "transmutation", "蛻變石", "Orb of Transmutation", p => p.Transmutation, (p, v) => p.Transmutation = v),
        new("augmentation", "currency", "augmentation", "增幅石", "Orb of Augmentation", p => p.Augmentation, (p, v) => p.Augmentation = v),
        new("regal", "currency", "regal", "富豪石", "Regal Orb", p => p.Regal, (p, v) => p.Regal = v),
        new("exalted", "currency", "exalted", "崇高石", "Exalted Orb", p => p.Exalted, (p, v) => p.Exalted = v),
        new("exalted-greater", "currency", "exalted-greater", "高階崇高石", "Greater Exalted Orb", p => p.GreaterExalted, (p, v) => p.GreaterExalted = v),
        new("exalted-perfect", "currency", "exalted-perfect", "完美崇高石", "Perfect Exalted Orb", p => p.PerfectExalted, (p, v) => p.PerfectExalted = v),
        new("chaos", "currency", "chaos", "混沌石", "Chaos Orb", p => p.Chaos, (p, v) => p.Chaos = v),
        new("annulment", "currency", "annulment", "無效石", "Orb of Annulment", p => p.Annulment, (p, v) => p.Annulment = v),
        new("divine", "currency", "divine", "神聖石", "Divine Orb", p => p.Divine, (p, v) => p.Divine = v),

        // Group 2: omens (12)
        new("omen-sinistral", "omens", "omen-sinistral", "左旋提升之兆", "Omen of Sinistral Exaltation", p => p.OmenSinistral, (p, v) => p.OmenSinistral = v),
        new("omen-dextral", "omens", "omen-dextral", "右旋提升之兆", "Omen of Dextral Exaltation", p => p.OmenDextral, (p, v) => p.OmenDextral = v),
        new("omen-whittling", "omens", "omen-whittling", "削切之兆", "Omen of Whittling", p => p.OmenWhittling, (p, v) => p.OmenWhittling = v),
        new("omen-sinistral-erasure", "omens", "omen-sinistral-erasure", "左旋抺除之兆", "Omen of Sinistral Erasure", p => p.OmenErasure, (p, v) => p.OmenErasure = v),
        new("omen-dextral-erasure", "omens", "omen-dextral-erasure", "右旋抺除之兆", "Omen of Dextral Erasure", p => p.OmenErasureDextral, (p, v) => p.OmenErasureDextral = v),
        new("omen-light", "omens", "omen-light", "光明之兆", "Omen of Light", p => p.OmenLight, (p, v) => p.OmenLight = v),
        new("omen-necromancy", "omens", "omen-necromancy", "左旋死靈之兆", "Omen of Sinistral Necromancy", p => p.OmenNecromancy, (p, v) => p.OmenNecromancy = v),
        new("omen-necromancy-dextral", "omens", "omen-necromancy-dextral", "右旋死靈之兆", "Omen of Dextral Necromancy", p => p.OmenNecromancyDextral, (p, v) => p.OmenNecromancyDextral = v),
        new("omen-echoes", "omens", "omen-echoes", "深淵迴響之兆", "Omen of Abyssal Echoes", p => p.OmenEchoes, (p, v) => p.OmenEchoes = v),
        new("omen-sinistral-crystallisation", "omens", "omen-sinistral-crystallisation", "左旋結晶之兆", "Omen of Sinistral Crystallisation", p => p.OmenCrystallisationSinistral, (p, v) => p.OmenCrystallisationSinistral = v),
        new("omen-dextral-crystallisation", "omens", "omen-dextral-crystallisation", "右旋結晶之兆", "Omen of Dextral Crystallisation", p => p.OmenCrystallisationDextral, (p, v) => p.OmenCrystallisationDextral = v),
        new("omen-homogenising", "omens", "omen-homogenising", "同類提升之兆（1.0.0c 後無價）", "Omen of Homogenising Exaltation", p => p.OmenHomogenising, (p, v) => p.OmenHomogenising = v),

        // Group 3: essences (2)
        new("essence", "essences", "essence", "精髓（Greater Body 代表）", "Greater Essence of the Body (Rep.)", p => p.Essence, (p, v) => p.Essence = v),
        new("essence-perfect", "essences", "essence-perfect", "完美精髓（Perfect Body 代表）", "Perfect Essence of the Body (Rep.)", p => p.PerfectEssence, (p, v) => p.PerfectEssence = v),

        // Group 4: bones (10)
        new("bone-rib", "bones", "bone-rib", "保存良好的肋骨（防具）", "Preserved Rib", p => p.BoneRib, (p, v) => p.BoneRib = v),
        new("bone-jawbone", "bones", "bone-jawbone", "保存良好的顎骨（武器）", "Preserved Jawbone", p => p.BoneJawbone, (p, v) => p.BoneJawbone = v),
        new("bone-collarbone", "bones", "bone-collarbone", "保存良好的鎖骨（飾物／腰帶）", "Preserved Collarbone", p => p.BoneCollarbone, (p, v) => p.BoneCollarbone = v),
        new("bone-cranium", "bones", "bone-cranium", "保存良好的顱骨（珠寶）", "Preserved Cranium", p => p.BoneCranium, (p, v) => p.BoneCranium = v),
        new("bone-gnawed-rib", "bones", "bone-gnawed-rib", "被啃食的肋骨（ilvl≤64 防具）", "Gnawed Rib", p => p.BoneGnawedRib, (p, v) => p.BoneGnawedRib = v),
        new("bone-gnawed-jawbone", "bones", "bone-gnawed-jawbone", "被啃食的顎骨（ilvl≤64 武器）", "Gnawed Jawbone", p => p.BoneGnawedJawbone, (p, v) => p.BoneGnawedJawbone = v),
        new("bone-gnawed-collarbone", "bones", "bone-gnawed-collarbone", "被啃食的鎖骨（ilvl≤64 飾物／腰帶）", "Gnawed Collarbone", p => p.BoneGnawedCollarbone, (p, v) => p.BoneGnawedCollarbone = v),
        new("bone-ancient-rib", "bones", "bone-ancient-rib", "遠古肋骨（最低詞級40 防具）", "Ancient Rib", p => p.BoneAncientRib, (p, v) => p.BoneAncientRib = v),
        new("bone-ancient-jawbone", "bones", "bone-ancient-jawbone", "遠古顎骨（最低詞級40 武器）", "Ancient Jawbone", p => p.BoneAncientJawbone, (p, v) => p.BoneAncientJawbone = v),
        new("bone-ancient-collarbone", "bones", "bone-ancient-collarbone", "遠古鎖骨（最低詞級40 飾物／腰帶）", "Ancient Collarbone", p => p.BoneAncientCollarbone, (p, v) => p.BoneAncientCollarbone = v),

        // Group 5: forgemarks (10, strictly independent — never cross-filled!)
        new("forgemark-crimson-iron", "forgemarks", "forgemark-crimson-iron", "赤紅鐵（武器 ilvl≤64）", "Crimson Iron", p => p.ForgemarkCrimsonIron, (p, v) => p.ForgemarkCrimsonIron = v),
        new("forgemark-sanguine-iron", "forgemarks", "forgemark-sanguine-iron", "血紅鐵（武器 Greater 35+）", "Sanguine Iron", p => p.ForgemarkSanguineIron, (p, v) => p.ForgemarkSanguineIron = v),
        new("forgemark-sovereign-iron", "forgemarks", "forgemark-sovereign-iron", "君主鐵（武器 Perfect 50+）", "Sovereign Iron", p => p.ForgemarkSovereignIron, (p, v) => p.ForgemarkSovereignIron = v),
        new("forgemark-scarlet-hide", "forgemarks", "forgemark-scarlet-hide", "緋紅皮（防具／腰帶 ilvl≤64）", "Scarlet Hide", p => p.ForgemarkScarletHide, (p, v) => p.ForgemarkScarletHide = v),
        new("forgemark-incurable-hide", "forgemarks", "forgemark-incurable-hide", "不治之皮（防具／腰帶 Greater 35+）", "Incurable Hide", p => p.ForgemarkIncurableHide, (p, v) => p.ForgemarkIncurableHide = v),
        new("forgemark-undying-hide", "forgemarks", "forgemark-undying-hide", "不朽之皮（防具／腰帶 Perfect 50+）", "Undying Hide", p => p.ForgemarkUndyingHide, (p, v) => p.ForgemarkUndyingHide = v),
        new("forgemark-vermilion-gold", "forgemarks", "forgemark-vermilion-gold", "朱紅金（戒指／項鍊 ilvl≤64）", "Vermilion Gold", p => p.ForgemarkVermilionGold, (p, v) => p.ForgemarkVermilionGold = v),
        new("forgemark-auric-gold", "forgemarks", "forgemark-auric-gold", "赤金（戒指／項鍊 Greater 35+）", "Auric Gold", p => p.ForgemarkAuricGold, (p, v) => p.ForgemarkAuricGold = v),
        new("forgemark-eternal-gold", "forgemarks", "forgemark-eternal-gold", "永恆金（戒指／項鍊 Perfect 50+）", "Eternal Gold", p => p.ForgemarkEternalGold, (p, v) => p.ForgemarkEternalGold = v),
        new("forgemark-raw-bloodstone", "forgemarks", "forgemark-raw-bloodstone", "原始血石（珠寶專用，任何 ilvl）", "Raw Bloodstone", p => p.ForgemarkRawBloodstone, (p, v) => p.ForgemarkRawBloodstone = v),

        // Group 6: special (4)
        new("fracturing", "special", "fracturing", "破裂石", "Fracturing Orb", p => p.Fracturing, (p, v) => p.Fracturing = v),
        new("base-item", "special", "", "同底材一件價（三合一用）", "Base Item Price", p => p.BaseItem, (p, v) => p.BaseItem = v),
        new("divine-in-chaos", "special", "divine", "匯率：1 Divine = ? Chaos", "Divine in Chaos", p => p.DivineInChaos, (p, v) => p.DivineInChaos = v),
        new("exalted-in-chaos", "special", "exalted", "匯率：1 Exalted = ? Chaos", "Exalted in Chaos", p => p.ExaltedInChaos, (p, v) => p.ExaltedInChaos = v),
    };

    private static readonly Dictionary<string, PriceFieldDef> PriceFieldByKey =
        PriceFields.ToDictionary(f => f.Key, StringComparer.Ordinal);

    private static readonly (string Id, string Label)[] PriceGroups =
    {
        ("currency", "基礎貨幣"),
        ("omens", "兆象 Omen"),
        ("essences", "精髓 Essence"),
        ("bones", "褻瀆骸骨"),
        ("forgemarks", "重鑄 Forgemark"),
        ("special", "鎖詞／底材／匯率"),
    };

    public static IReadOnlyList<string> CanonicalPriceKeys => PriceFields.Select(f => f.Key).ToList();

    public CraftAppBridge(BridgeServices? services = null)
    {
        _services = services ?? new BridgeServices();
        _session = new CraftSession("Rare", 2, 1);
    }

    public static bool IsAllowedUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!uri.IsDefaultPort) return false;
        return AllowedHosts.Contains(uri.Host);
    }

    public static bool LooksLikePoE2Item(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        bool hasClass = text.Contains("Item Class:", StringComparison.Ordinal) || text.Contains("物品類別", StringComparison.Ordinal);
        bool hasRarity = text.Contains("Rarity:", StringComparison.Ordinal) || text.Contains("稀有度", StringComparison.Ordinal);
        return hasClass && hasRarity;
    }

    /// <summary>偵測剪貼簿係咪疑似新嘅 PoE2 裝備文字，係就回傳 clipboardItemDetected JSON，否則 null。</summary>
    public string? TryDetectClipboardItem(string? clipText)
    {
        if (!_clipboardWatch || string.IsNullOrWhiteSpace(clipText)) return null;
        string trimmed = clipText.Trim();
        if (!LooksLikePoE2Item(trimmed)) return null;
        if (trimmed == _lastDetectedClipboard || trimmed == _lastParsedItemText) return null;

        _lastDetectedClipboard = trimmed;
        var parsed = ItemParser.Parse(trimmed);
        string previewName = string.IsNullOrWhiteSpace(parsed.Name) ? (parsed.Base.Length > 0 ? parsed.Base : "未命名裝備") : parsed.Name;
        var msg = new
        {
            type = "clipboardItemDetected",
            previewName,
            previewRarity = ItemParser.NormalizeRarity(parsed.Rarity),
            previewIlvl = parsed.ItemLevel,
            rawText = trimmed,
        };
        return JsonSerializer.Serialize(msg, JsonOpts);
    }

    public List<string> ProcessMessageJson(string json) =>
        ProcessMessageAsync(json).GetAwaiter().GetResult();

    public async Task<List<string>> ProcessMessageAsync(string json)
    {
        var messages = new List<string>();
        string? reqId = null;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
        }
        catch
        {
            messages.Add(ToastJson("請求 JSON 格式無效。", warn: true));
            messages.Add(StateJson(null));
            return messages;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            messages.Add(ToastJson("請求必須係 JSON 物件。", warn: true));
            messages.Add(StateJson(null));
            return messages;
        }

        reqId = GetString(root, "reqId");
        string type = GetString(root, "type") ?? "";

        try
        {
            switch (type)
            {
                case "init":
                    messages.Add(StateJson(reqId));
                    break;

                case "parseItem":
                    HandleParseItem(GetString(root, "text") ?? "", messages, reqId);
                    break;

                case "pasteFromClipboard":
                {
                    string? clip = SafeReadClipboard();
                    if (string.IsNullOrWhiteSpace(clip))
                    {
                        messages.Add(ToastJson("剪貼簿係空或者冇純文字，請喺遊戲內對住裝備撳 Ctrl+Alt+C。", warn: true));
                        messages.Add(StateJson(reqId));
                    }
                    else
                    {
                        HandleParseItem(clip, messages, reqId);
                    }
                    break;
                }

                case "syncItem":
                    HandleSyncItem(GetString(root, "text") ?? "", messages, reqId);
                    break;

                case "syncFromClipboard":
                {
                    string? clip = SafeReadClipboard();
                    if (string.IsNullOrWhiteSpace(clip))
                    {
                        messages.Add(ToastJson("剪貼簿係空或者冇純文字，同步唔到。", warn: true));
                        messages.Add(StateJson(reqId));
                    }
                    else
                    {
                        HandleSyncItem(clip, messages, reqId);
                    }
                    break;
                }

                case "dismissClipboardPrompt":
                {
                    string? clip = SafeReadClipboard();
                    if (!string.IsNullOrWhiteSpace(clip)) _lastDetectedClipboard = clip.Trim();
                    messages.Add(StateJson(reqId));
                    break;
                }

                case "toggleClipboardWatch":
                    _clipboardWatch = GetBool(root, "enabled") ?? false;
                    messages.Add(ToastJson(_clipboardWatch ? "已開啟剪貼簿自動偵測。" : "已關閉剪貼簿自動偵測。", warn: false));
                    messages.Add(StateJson(reqId));
                    break;

                case "setMode":
                {
                    string? m = GetString(root, "mode");
                    if (m == "MaxChance") { _mode = RouteMode.MaxChance; SetStatus("已切換為「最大機率優先」模式。", false); }
                    else if (m == "CostFirst") { _mode = RouteMode.CostFirst; SetStatus("已切換為「成本優先（最抵）」模式。", false); }
                    else messages.Add(ToastJson($"無效模式：{m}", warn: true));
                    messages.Add(StateJson(reqId));
                    break;
                }

                case "setLeague":
                {
                    string league = (GetString(root, "league") ?? "").Trim();
                    if (league.Length > 0) _league = league;
                    SetStatus($"聯盟已設定為「{_league}」（撳「自動查材料價」或「查成品價」先會聯網查詢）。", false);
                    messages.Add(StateJson(reqId));
                    break;
                }

                case "setBaseType":
                    _baseType = (GetString(root, "baseType") ?? "").Trim();
                    SetStatus(_baseType.Length > 0 ? $"成品搜尋底材已設為「{_baseType}」。" : "已清空成品搜尋底材。", false);
                    messages.Add(StateJson(reqId));
                    break;

                case "setManualState":
                    HandleSetManualState(root, messages, reqId);
                    break;

                case "toggleTarget":
                    HandleToggleTarget(root, messages, reqId);
                    break;

                case "setTargetTier":
                    HandleSetTargetTier(root, messages, reqId);
                    break;

                case "setTargetProb":
                    HandleSetTargetProb(root, messages, reqId);
                    break;

                case "addMod":
                    HandleAddMod(root, messages, reqId);
                    break;

                case "updateMod":
                    HandleUpdateMod(root, messages, reqId);
                    break;

                case "removeMod":
                    HandleRemoveMod(root, messages, reqId);
                    break;

                case "toggleFractured":
                    HandleToggleFractured(root, messages, reqId);
                    break;

                case "replaceMod":
                    HandleReplaceMod(root, messages, reqId);
                    break;

                case "undo":
                    if (_session.Undo())
                    {
                        _routeOverrides.Clear();
                        _simulation = null;
                        RefreshAndSyncTargets();
                        SetStatus("已復原一步。", false);
                    }
                    else
                    {
                        messages.Add(ToastJson("已經係最早狀態，冇得再復原。", warn: true));
                    }
                    messages.Add(StateJson(reqId));
                    break;

                case "reset":
                    _session.Reset();
                    _routeOverrides.Clear();
                    _simulation = null;
                    RefreshAndSyncTargets();
                    SetStatus("已重置實作進度，保留目前目標詞綴。", false);
                    messages.Add(ToastJson("已重置進度。", warn: false));
                    messages.Add(StateJson(reqId));
                    break;

                case "selectRoute":
                    HandleSelectRoute(root, messages, reqId);
                    break;

                case "setPrice":
                    HandleSetPrice(root, messages, reqId);
                    break;

                case "fetchPrices":
                    await HandleFetchPricesAsync(messages, reqId).ConfigureAwait(false);
                    break;

                case "checkFinished":
                    await HandleCheckFinishedAsync(messages, reqId).ConfigureAwait(false);
                    break;

                case "runSimulation":
                    await HandleRunSimulationAsync(messages, reqId).ConfigureAwait(false);
                    break;

                case "openUrl":
                {
                    string? url = GetString(root, "url");
                    if (!IsAllowedUrl(url))
                    {
                        messages.Add(ToastJson("已阻擋非白名單連結。", warn: true));
                    }
                    else
                    {
                        try
                        {
                            _services.OpenExternalUrl(url!.Trim());
                            messages.Add(ToastJson("已於系統瀏覽器開啟連結。", warn: false));
                        }
                        catch (Exception ex)
                        {
                            messages.Add(ToastJson($"無法開啟連結：{ex.Message}", warn: true));
                        }
                    }
                    break;
                }

                case "copyText":
                {
                    string text = GetString(root, "text") ?? "";
                    try
                    {
                        _services.WriteClipboard(text);
                        messages.Add(ToastJson("已複製。", warn: false));
                    }
                    catch (Exception ex)
                    {
                        messages.Add(ToastJson($"複製失敗：{ex.Message}", warn: true));
                    }
                    break;
                }

                case "checkUpdate":
                    await HandleCheckUpdateAsync(messages, reqId).ConfigureAwait(false);
                    break;

                case "downloadUpdate":
                    await HandleDownloadUpdateAsync(messages, reqId).ConfigureAwait(false);
                    break;

                case "applyUpdate":
                    if (_stagedBat is not null)
                    {
                        try
                        {
                            _services.ApplyUpdate(_stagedBat);
                            messages.Add(ToastJson("正在套用更新並重新啟動…", warn: false));
                        }
                        catch (Exception ex)
                        {
                            messages.Add(ToastJson($"套用更新失敗：{ex.Message}", warn: true));
                        }
                    }
                    else
                    {
                        messages.Add(ToastJson("未有已下載核對嘅更新包，請先檢查並下載更新。", warn: true));
                    }
                    break;

                default:
                    messages.Add(ToastJson($"未知請求類型：{type}", warn: true));
                    messages.Add(StateJson(reqId));
                    break;
            }
        }
        catch (Exception ex)
        {
            SetStatus($"處理「{type}」出錯：{ex.Message}", true);
            messages.Add(ToastJson($"處理失敗：{ex.Message}", warn: true));
            messages.Add(StateJson(reqId));
        }

        return messages;
    }

    private void ClearFinishedCache()
    {
        _cheapestFinished = null;
        _cheapestFinishedAt = null;
        _tradeResult = null;
        _lastFilterReport = null;
        _tradeLoading = false;
    }

    private void HandleParseItem(string text, List<string> messages, string? reqId)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            SetStatus("裝備文字係空，請貼上 Ctrl+Alt+C 進階複製內容。", true);
            messages.Add(ToastJson("裝備文字唔可以空白。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        string trimmed = text.Trim();
        _lastParsedItemText = trimmed;
        _lastDetectedClipboard = trimmed;
        var parsed = ItemParser.Parse(trimmed);
        _item = parsed;
        _baseType = parsed.Base;
        // F5 + contract §2.1: 換新裝必清舊成品價快取、舊路線覆寫與舊模擬
        ClearFinishedCache();
        _routeOverrides.Clear();
        _selectedTargets.Clear();
        _simulation = null;
        _session = CraftSession.FromItem(parsed);
        RefreshAndSyncTargets();

        string name = parsed.Name.Length > 0 ? parsed.Name : parsed.Base;
        string classNote = _session.ClassKey.Length > 0 && _session.ItemLevel is { } ilvl
            ? $"（已載入 {_session.ClassKey} ilvl {ilvl} 詞綴池）"
            : "（未識別完整類型／ilvl，改用通用目標表）";

        if (!parsed.HasSideInfo && parsed.Mods.Count > 0)
        {
            _banner = new BannerDto("貼上文字冇前綴／後綴標記，建議遊戲內用 Ctrl+Alt+C 進階複製，或喺手動設定填返空位。", "warning");
        }
        else if (parsed.Corrupted)
        {
            _banner = new BannerDto("件裝已汙染（Corrupted）：唔建議再投資做裝。", "error");
        }
        else if (ItemParser.NormalizeRarity(parsed.Rarity) == "Unique")
        {
            _banner = new BannerDto("件裝係傳奇（Unique）：一般做裝貨幣唔適用。", "warning");
        }
        else
        {
            _banner = null;
        }

        SetStatus($"已解析：{name}{classNote}｜前綴 {_session.PrefixCount}/{_session.MaxPrefix}、後綴 {_session.SuffixCount}/{_session.MaxSuffix}", false);
        messages.Add(ToastJson($"已解析裝備：{name}", warn: false));
        messages.Add(StateJson(reqId));
    }

    private void HandleSyncItem(string text, List<string> messages, string? reqId)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            messages.Add(ToastJson("同步文字唔可以空白。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        var parsed = ItemParser.Parse(text.Trim());
        string oldBase = _item?.Base ?? _baseType;
        string oldClass = _session.ClassKey;
        string? err = _session.ApplyParsedItem(parsed);
        if (err is not null)
        {
            SetStatus(err, true);
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        _item = parsed;
        _lastParsedItemText = text.Trim();
        _lastDetectedClipboard = text.Trim();
        _baseType = parsed.Base;
        _simulation = null;
        if (!string.Equals(oldBase, parsed.Base, StringComparison.OrdinalIgnoreCase) || oldClass != _session.ClassKey)
            ClearFinishedCache();

        RefreshAndSyncTargets();
        SetStatus("已同步更新後裝備狀態，計劃與路線已重算。", false);
        messages.Add(ToastJson("已同步更新後裝備。", warn: false));
        messages.Add(StateJson(reqId));
    }

    private void HandleSetManualState(JsonElement root, List<string> messages, string? reqId)
    {
        if (_session.Log.Count > 0)
        {
            string msg = "實作進行中，請先重置進度或直接加減詞綴";
            SetStatus(msg, true);
            messages.Add(ToastJson(msg, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        string rarity = ItemParser.NormalizeRarity(GetString(root, "rarity") ?? _session.Rarity);
        if (rarity is not ("Normal" or "Magic" or "Rare"))
        {
            messages.Add(ToastJson("手動模式稀有度只支援 Normal / Magic / Rare。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        string? reqClassKey = root.TryGetProperty("classKey", out _) ? (GetString(root, "classKey") ?? "").Trim() : null;
        string classKey = reqClassKey is not null ? reqClassKey : _session.ClassKey;
        int? itemLevel = _session.ItemLevel;
        if (root.TryGetProperty("itemLevel", out var ilEl))
        {
            if (ilEl.ValueKind == JsonValueKind.Number && ilEl.TryGetInt32(out int il) && il > 0) itemLevel = il;
            else itemLevel = null;
        }

        int cap = classKey.StartsWith("jewel") && rarity == "Rare" ? 2 : 3;
        int openP = Math.Clamp(GetInt(root, "openPrefix") ?? _session.OpenPrefix, 0, cap);
        int openS = Math.Clamp(GetInt(root, "openSuffix") ?? _session.OpenSuffix, 0, cap);
        _ = Math.Clamp(GetInt(root, "totalMods") ?? _session.TotalMods, 0, 6);

        bool modeChanged = (classKey != _session.ClassKey) || ((itemLevel is not null) != (_session.ItemLevel is not null));
        _item = null;
        _routeOverrides.Clear();
        _simulation = null;
        if (modeChanged) _selectedTargets.Clear();

        _session = new CraftSession(rarity, openP, openS, targets: BuildTargetTuples(),
            classKey: classKey, itemLevel: itemLevel);
        RefreshAndSyncTargets();
        SetStatus($"已更新手動狀態：{RarityTw(rarity)}｜空前 {openP} / 空後 {openS}" +
            (itemLevel is { } iv ? $"｜ilvl {iv}" : ""), false);
        messages.Add(StateJson(reqId));
    }

    private void HandleToggleTarget(JsonElement root, List<string> messages, string? reqId)
    {
        string id = GetString(root, "id") ?? "";
        bool checkedVal = GetBool(root, "checked") ?? false;
        if (id.Length == 0)
        {
            messages.Add(ToastJson("缺少 targetId。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        if (!checkedVal)
        {
            _selectedTargets.RemoveAll(t => t.Id == id);
            _routeOverrides.Clear();
            _simulation = null;
            SyncTargetsToSession();
            messages.Add(StateJson(reqId));
            return;
        }

        if (_selectedTargets.Any(t => t.Id == id))
        {
            messages.Add(StateJson(reqId));
            return;
        }

        var entry = ResolveTargetEntryById(id);
        if (entry is null)
        {
            messages.Add(ToastJson($"搵唔到目標詞綴：{id}", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        _selectedTargets.Add(entry);
        _routeOverrides.Clear();
        _simulation = null;
        SyncTargetsToSession();
        SetStatus($"已加入目標：{entry.Target.Name}", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleSetTargetTier(JsonElement root, List<string> messages, string? reqId)
    {
        string id = GetString(root, "id") ?? "";
        int? minTier = null;
        if (root.TryGetProperty("minTier", out var mtEl) && mtEl.ValueKind == JsonValueKind.Number && mtEl.TryGetInt32(out int mt) && mt >= 1)
            minTier = mt;

        var entry = _selectedTargets.FirstOrDefault(t => t.Id == id);
        if (entry is null)
        {
            messages.Add(ToastJson($"搵唔到已勾選目標：{id}", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        entry.Target = entry.Target with { MinTier = minTier };
        _routeOverrides.Clear();
        _simulation = null;
        RefreshAndSyncTargets();
        SetStatus($"已設定「{entry.Target.Name}」最低 Tier 為 {entry.Target.TierRequirementLabel}。", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleSetTargetProb(JsonElement root, List<string> messages, string? reqId)
    {
        string id = GetString(root, "id") ?? "";
        double? raw = GetDouble(root, "probPct");
        if (raw is null || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value))
        {
            messages.Add(ToastJson("機率數值無效。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        var entry = _selectedTargets.FirstOrDefault(t => t.Id == id);
        if (entry is null)
        {
            messages.Add(ToastJson($"搵唔到已勾選目標：{id}", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        double clamped = Math.Clamp(raw.Value, 0.01, 100);
        entry.ManualProbOverride = clamped;
        entry.ProbPct = clamped;
        _simulation = null;
        SyncTargetsToSession();
        SetStatus(entry.HasPoolProb
            ? $"已記錄「{entry.Target.Name}」後備／覆寫機率 {clamped:0.##}%（有詞綴池數據時路線計算仍會優先使用池公式）。"
            : $"已設定「{entry.Target.Name}」手填機率 {clamped:0.##}%。", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleAddMod(JsonElement root, List<string> messages, string? reqId)
    {
        string side = GetString(root, "side") == "Suffix" ? "Suffix" : "Prefix";
        string text = GetString(root, "text") ?? "";
        int? tier = GetNullablePositiveInt(root, "tier");
        string? family = GetString(root, "family");
        string? optText = GetString(root, "optionText");
        string? optSide = GetString(root, "optionSide");
        string? optFam = GetString(root, "optionFamily");
        bool isDesecrated = GetBool(root, "isDesecrated") ?? false;
        bool isEssence = GetBool(root, "isEssence") ?? false;

        var (resSide, resText, resFam) = CraftSession.ResolveActualInput(
            _session, side, optSide, optText, optFam ?? family, text);
        if (!string.IsNullOrWhiteSpace(family) && resFam.Length == 0)
            resFam = family.Trim();

        string? err = _session.ApplyResult(resSide, resText, tier, resFam, "新增詞綴", isDesecrated, isEssence);
        if (err is not null)
        {
            SetStatus(err, true);
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        _routeOverrides.Clear();
        _simulation = null;
        RefreshAndSyncTargets();
        SetStatus($"已新增詞綴：{_session.PresentMods[^1].Display}", false);
        messages.Add(ToastJson($"已加入：{_session.PresentMods[^1].Display}", warn: false));
        messages.Add(StateJson(reqId));
    }

    private void HandleUpdateMod(JsonElement root, List<string> messages, string? reqId)
    {
        int index = GetInt(root, "index") ?? -1;
        string text = GetString(root, "text") ?? "";
        int? tier = GetNullablePositiveInt(root, "tier");
        string? family = root.TryGetProperty("family", out _) ? GetString(root, "family") : null;
        string? err = _session.UpdateMod(index, text, tier, family);
        if (err is not null)
        {
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        _routeOverrides.Clear();
        _simulation = null;
        RefreshAndSyncTargets();
        SetStatus($"已更新詞綴 #{index + 1}：{_session.PresentMods[index].Display}", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleRemoveMod(JsonElement root, List<string> messages, string? reqId)
    {
        int index = GetInt(root, "index") ?? -1;
        string action = GetString(root, "action") ?? "無效石移除";
        string? err = _session.RemoveMod(index, action);
        if (err is not null)
        {
            SetStatus(err, true);
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        _routeOverrides.Clear();
        _simulation = null;
        RefreshAndSyncTargets();
        SetStatus("已移除詞綴並釋放 1 個空位，計劃與路線已重算。", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleToggleFractured(JsonElement root, List<string> messages, string? reqId)
    {
        int index = GetInt(root, "index") ?? -1;
        string? err = _session.ToggleFractured(index);
        if (err is not null)
        {
            SetStatus(err, true);
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        _routeOverrides.Clear();
        _simulation = null;
        SetStatus(_session.PresentMods[index].IsFractured ? "已標記破裂鎖定。" : "已解除破裂鎖定。", false);
        messages.Add(StateJson(reqId));
    }

    private void HandleReplaceMod(JsonElement root, List<string> messages, string? reqId)
    {
        int index = GetInt(root, "index") ?? -1;
        string text = GetString(root, "text") ?? "";
        int? tier = GetNullablePositiveInt(root, "tier");
        string family = GetString(root, "family") ?? "";
        bool markFractured = GetBool(root, "markFractured") ?? false;
        string action = GetString(root, "action") ?? (markFractured ? "Forgemark 重鑄替換" : "混沌石替換");
        string? err = _session.ReplaceMod(index, text, tier, family, markFractured, action);
        if (err is not null)
        {
            SetStatus(err, true);
            messages.Add(ToastJson(err, warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        _routeOverrides.Clear();
        _simulation = null;
        RefreshAndSyncTargets();
        SetStatus($"已替換詞綴：{_session.PresentMods[index].Display}", false);
        messages.Add(ToastJson("已替換詞綴。", warn: false));
        messages.Add(StateJson(reqId));
    }

    private void HandleSelectRoute(JsonElement root, List<string> messages, string? reqId)
    {
        int stepIndex = GetInt(root, "stepIndex") ?? -1;
        string? routeId = GetString(root, "routeId");
        if (stepIndex < 0)
        {
            messages.Add(ToastJson("無效步驟索引。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        if (string.IsNullOrWhiteSpace(routeId))
        {
            _routeOverrides.Remove(stepIndex);
            SetStatus($"步驟 {stepIndex + 1} 已恢復預設推薦路線。", false);
        }
        else
        {
            var plan = _session.CurrentDynamicPlan(_prices, _mode, _cheapestFinished, _routeOverrides);
            if (stepIndex >= plan.Steps.Count)
            {
                messages.Add(ToastJson("步驟索引超出範圍。", warn: true));
                messages.Add(StateJson(reqId));
                return;
            }
            var opt = plan.Steps[stepIndex].RouteOptions.FirstOrDefault(r => r.Id == routeId);
            if (opt is null || opt.IsReferenceOnly)
            {
                messages.Add(ToastJson("該路線只作參考或唔適用於此步。", warn: true));
                messages.Add(StateJson(reqId));
                return;
            }
            _routeOverrides[stepIndex] = routeId;
            SetStatus($"步驟 {stepIndex + 1} 已改用「{opt.Name}」。", false);
        }
        _simulation = null;
        messages.Add(StateJson(reqId));
    }

    private void HandleSetPrice(JsonElement root, List<string> messages, string? reqId)
    {
        string key = GetString(root, "key") ?? "";
        if (!PriceFieldByKey.TryGetValue(key, out var def))
        {
            messages.Add(ToastJson($"無效價格 key：{key}", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        double? raw = GetDouble(root, "value");
        if (raw is null || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value) || raw.Value < 0)
        {
            def.Setter(_prices, 0);
            _simulation = null;
            messages.Add(ToastJson($"價格只接受非負數值（已設「{def.Label}」為未填）。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }

        lock (_stateLock)
        {
            def.Setter(_prices, raw.Value);
            if (key is "divine-in-chaos" or "exalted-in-chaos" && _tradeResult is not null)
            {
                var chaosPrices = _tradeResult.Listings
                    .Select(l => TradeChecker.ToChaos(l, _prices))
                    .Where(c => c is > 0)
                    .Select(c => c!.Value)
                    .ToList();
                _cheapestFinished = chaosPrices.Count > 0 ? chaosPrices.Min() : null;
            }
            _simulation = null;
        }
        messages.Add(StateJson(reqId));
    }

    private async Task HandleFetchPricesAsync(List<string> messages, string? reqId)
    {
        if (!await _fetchGate.WaitAsync(0).ConfigureAwait(false))
        {
            messages.Add(ToastJson("正在查詢材料價，請稍候…", warn: false));
            messages.Add(StateJson(reqId));
            return;
        }
        try
        {
            var res = await _services.FetchPricesAsync(_league).ConfigureAwait(false);
            if (res.Error.Length > 0)
            {
                _priceSourceNote = $"材料價查詢失敗：{res.Error}";
                SetStatus(res.Error, true);
                messages.Add(ToastJson(res.Error, warn: true));
                messages.Add(StateJson(reqId));
                return;
            }

            int updated = 0;
            double divRate;
            lock (_stateLock)
            {
                foreach (var (id, chaos) in res.ChaosByMaterial)
                {
                    if (chaos > 0 && PriceFieldByKey.TryGetValue(id, out var def))
                    {
                        def.Setter(_prices, chaos);
                        updated++;
                    }
                }
                if (res.DivineInChaos > 0) _prices.DivineInChaos = res.DivineInChaos;
                if (res.ExaltedInChaos > 0) _prices.ExaltedInChaos = res.ExaltedInChaos;
                _pricesFetchedAt = res.FetchedAt;
                _priceSourceNote = MaterialPrices.PriceSourceNote;
                _simulation = null;
                divRate = _prices.DivineInChaos;
            }
            SetStatus($"已更新 {updated} 項材料參考價（1 Div ≈ {divRate:0.##}c）。", false);
            messages.Add(ToastJson($"已更新 {updated} 項材料參考價。", warn: false));
            messages.Add(StateJson(reqId));
        }
        finally
        {
            _fetchGate.Release();
        }
    }

    private async Task HandleCheckFinishedAsync(List<string> messages, string? reqId)
    {
        if (!await _tradeGate.WaitAsync(0).ConfigureAwait(false))
        {
            messages.Add(ToastJson("正在查詢官方成品價，請稍候…", warn: false));
            messages.Add(StateJson(reqId));
            return;
        }
        try
        {
            _tradeLoading = true;
            var filter = Catalog.BuildTradeFilters(_item, _session.Targets.Select(t => t.Mod));
            _lastFilterReport = filter;
            var res = await _services.SearchFinishedAsync(_league, _baseType, filter.StatIds).ConfigureAwait(false);
            _tradeResult = res;
            _cheapestFinishedAt = DateTimeOffset.Now;

            var chaosPrices = res.Listings
                .Select(l => TradeChecker.ToChaos(l, _prices))
                .Where(c => c is > 0)
                .Select(c => c!.Value)
                .ToList();
            _cheapestFinished = chaosPrices.Count > 0 ? chaosPrices.Min() : null;
            _tradeLoading = false;

            if (res.Error.Length > 0)
            {
                SetStatus(res.Error, true);
                messages.Add(ToastJson(res.Error, warn: true));
            }
            else
            {
                string summary = _cheapestFinished is { } fin
                    ? $"已查成品價（securable）：共 {res.Total} 件，最平約 {fin:0.#}c。"
                    : $"已查成品價：共 {res.Total} 件（請先查／填 Divine 匯率換算 chaos）。";
                SetStatus(summary, false);
                messages.Add(ToastJson(summary, warn: false));
            }
            messages.Add(StateJson(reqId));
        }
        finally
        {
            _tradeLoading = false;
            _tradeGate.Release();
        }
    }

    private async Task HandleRunSimulationAsync(List<string> messages, string? reqId)
    {
        if (_session.RemainingTargets.Count == 0)
        {
            messages.Add(ToastJson("未有剩餘目標詞綴，無需模擬成本。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        if (!await _simGate.WaitAsync(0).ConfigureAwait(false))
        {
            messages.Add(ToastJson("正在執行模擬，請稍候…", warn: false));
            messages.Add(StateJson(reqId));
            return;
        }
        try
        {
            CraftState stateSnap;
            List<(CraftTarget Mod, double ProbPct)> targetsSnap;
            CurrencyPrices pricesSnap;
            RouteMode modeSnap;
            double? finishedSnap;
            Dictionary<int, string> overridesSnap;
            lock (_stateLock)
            {
                stateSnap = _session.ToCraftState();
                targetsSnap = _session.RemainingTargets.Select(t => (t.Mod, t.ProbPct)).ToList();
                pricesSnap = _prices.Clone();
                modeSnap = _mode;
                finishedSnap = _cheapestFinished;
                overridesSnap = new Dictionary<int, string>(_routeOverrides);
            }
            var (median, p90, mean) = await Task.Run(() =>
                Planner.SimulateDynamicCost(stateSnap, targetsSnap, pricesSnap, modeSnap, finishedSnap, overridesSnap, trials: 20000, seed: 42))
                .ConfigureAwait(false);
            lock (_stateLock)
            {
                _simulation = new SimulationDto(
                    DateTimeOffset.Now.ToString("o"),
                    median, mean, p90,
                    Planner.CostDisclaimer,
                    $"20,000 次模擬（按目前 {(modeSnap == RouteMode.MaxChance ? "最大機率" : "成本優先")} 模式與手動路線覆寫，seed 42）。");
            }
            SetStatus($"模擬完成：中位數 {median:0.#}c｜平均 {mean:0.#}c｜90% {p90:0.#}c。", false);
            messages.Add(ToastJson($"模擬完成（中位數 {median:0.#}c / P90 {p90:0.#}c）。", warn: false));
            messages.Add(StateJson(reqId));
        }
        finally
        {
            _simGate.Release();
        }
    }

    private async Task HandleCheckUpdateAsync(List<string> messages, string? reqId)
    {
        if (!await _updateGate.WaitAsync(0).ConfigureAwait(false))
        {
            messages.Add(ToastJson("正在檢查更新…", warn: false));
            messages.Add(StateJson(reqId));
            return;
        }
        try
        {
            _updateStatus = "checking";
            var manifest = await _services.CheckUpdateAsync().ConfigureAwait(false);
            if (manifest is null)
            {
                _pendingUpdate = null;
                _updateStatus = "idle";
                _updateMessage = $"目前已係最新版本 v{UpdateLogic.CurrentVersion}（或暫時離線）。";
                messages.Add(ToastJson(_updateMessage, warn: false));
            }
            else
            {
                _pendingUpdate = manifest;
                _updateStatus = "available";
                _updateMessage = $"發現新版 v{manifest.Version}（目前 v{UpdateLogic.CurrentVersion}）。";
                messages.Add(ToastJson(_updateMessage, warn: false));
            }
            messages.Add(StateJson(reqId));
        }
        catch (Exception ex)
        {
            _updateStatus = "error";
            _updateMessage = $"檢查更新失敗：{ex.Message}";
            messages.Add(ToastJson(_updateMessage, warn: true));
            messages.Add(StateJson(reqId));
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private async Task HandleDownloadUpdateAsync(List<string> messages, string? reqId)
    {
        if (_pendingUpdate is null)
        {
            messages.Add(ToastJson("未有可下載嘅新版本，請先檢查更新。", warn: true));
            messages.Add(StateJson(reqId));
            return;
        }
        if (!await _updateGate.WaitAsync(0).ConfigureAwait(false))
        {
            messages.Add(ToastJson("正在下載更新…", warn: false));
            messages.Add(StateJson(reqId));
            return;
        }
        try
        {
            _updateStatus = "downloading";
            string lastProgress = "";
            string? bat = await _services.DownloadUpdateAsync(_pendingUpdate, msg => lastProgress = msg).ConfigureAwait(false);
            if (bat is null)
            {
                _updateStatus = "error";
                _updateMessage = lastProgress.Length > 0 ? lastProgress : "更新下載或 SHA256 核對失敗。";
                messages.Add(ToastJson(_updateMessage, warn: true));
            }
            else
            {
                _stagedBat = bat;
                _updateStatus = "staged";
                _updateMessage = lastProgress.Length > 0 ? lastProgress : $"v{_pendingUpdate.Version} 已下載核對完成。";
                messages.Add(ToastJson(_updateMessage, warn: false));
            }
            messages.Add(StateJson(reqId));
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private TargetEntry? ResolveTargetEntryById(string id)
    {
        if (_session.ClassKey.Length > 0 && _session.ItemLevel is { } ilvl && id.StartsWith("fam:", StringComparison.Ordinal))
        {
            string family = id[4..];
            var fam = AffixDb.FamilyOf(_session.ClassKey, family);
            if (fam is null) return null;
            var best = AffixDb.BestReachableTier(_session.ClassKey, ilvl, family);
            if (best is null) return null;
            string display = best.TextTw.Length > 0 ? best.TextTw : best.TextEn;
            var calc = AffixDb.PoolProbability(_session.ClassKey, ilvl, family, _session.PresentFamilies(),
                Math.Max(1, _session.OpenPrefix), Math.Max(1, _session.OpenSuffix), lockToTargetSide: true);
            string statId = Catalog.TradeStatIdForFamily(family, display);
            string note = calc is not null && !calc.WeightsAvailable ? "等機率估計值（缺權重）" : "";
            return new TargetEntry
            {
                Id = id,
                Target = new CraftTarget(display, fam.Side, statId, note, family),
                ProbPct = calc?.ProbPct ?? 5.0,
                HasPoolProb = calc is not null,
            };
        }
        if (id.StartsWith("cat:", StringComparison.Ordinal) && int.TryParse(id[4..], out int idx)
            && idx >= 0 && idx < Catalog.Targets.Length)
        {
            var cat = Catalog.Targets[idx];
            return new TargetEntry
            {
                Id = id,
                Target = CraftTarget.From(cat),
                ProbPct = cat.DefaultProbPct,
                HasPoolProb = false,
            };
        }
        return null;
    }

    private void RefreshTargetPoolProbs()
    {
        if (_session.ClassKey.Length == 0 || _session.ItemLevel is not { } ilvl)
        {
            foreach (var e in _selectedTargets) e.HasPoolProb = false;
            return;
        }
        var present = _session.PresentFamilies();
        foreach (var e in _selectedTargets)
        {
            if (e.Target.Family.Length == 0) { e.HasPoolProb = false; continue; }
            var calc = AffixDb.PoolProbability(_session.ClassKey, ilvl, e.Target.Family, present,
                Math.Max(1, _session.OpenPrefix), Math.Max(1, _session.OpenSuffix),
                lockToTargetSide: true, maxTier: e.Target.MinTier);
            e.HasPoolProb = calc is not null;
            if (calc is not null)
                e.ProbPct = calc.ProbPct;
            else if (e.ManualProbOverride is { } mp)
                e.ProbPct = mp;
        }
    }

    private List<(CraftTarget mod, double probPct)> BuildTargetTuples() =>
        _selectedTargets.Select(e => (e.Target, e.ProbPct)).ToList();

    private void RefreshAndSyncTargets()
    {
        lock (_stateLock)
        {
            RefreshTargetPoolProbs();
            SyncTargetsToSession();
        }
    }

    private void SyncTargetsToSession()
    {
        _session.SyncTargets(BuildTargetTuples());
    }

    private AppState BuildAppState()
    {
        lock (_stateLock)
        {
            long version = Interlocked.Increment(ref _stateVersion);
            var dynamicPlan = _session.CurrentDynamicPlan(_prices, _mode, _cheapestFinished, _routeOverrides);
            var available = BuildAvailableAffixes();
            var targetsDto = BuildTargetDtos();
            var activeRoutes = BuildActiveRoutes(dynamicPlan);
            var planDto = BuildPlanDto(dynamicPlan);
            var itemDto = BuildItemDto();
            var ilvlWarning = BuildIlvlWarning();
            var materials = BuildMaterialsDto();
            var pricesDto = BuildPricesDto();
            var tradeDto = BuildTradeDto(dynamicPlan.TotalExpectedChaos);
            var logDto = _session.Log.Select(l => new LogEntryDto(l.StepNo, l.Action, l.ResultText, l.HitTarget, l.Note)).ToList();
            var textReport = BuildTextReport(itemDto, targetsDto, activeRoutes, planDto, tradeDto);

            return new AppState(
                Meta: new MetaDto(
                    Version: UpdateLogic.CurrentVersion,
                    League: _league,
                    Mode: _mode == RouteMode.MaxChance ? "MaxChance" : "CostFirst",
                    BaseType: _baseType,
                    ClipboardWatch: _clipboardWatch,
                    Ready: true,
                    StatusText: _statusText,
                    StatusWarn: _statusWarn,
                    Banner: _banner,
                    Update: new UpdateDto(
                        _updateStatus,
                        _pendingUpdate?.Version,
                        _pendingUpdate?.Notes ?? "",
                        _stagedBat is not null,
                        _updateMessage),
                    StateVersion: version),
                Item: itemDto,
                IlvlWarning: ilvlWarning,
                AvailableAffixes: available,
                Targets: targetsDto,
                ActiveRoutes: activeRoutes,
                Plan: planDto,
                Log: logDto,
                CanUndo: _session.CanUndo,
                Materials: materials,
                Prices: pricesDto,
                Trade: tradeDto,
                Simulation: _simulation,
                TextReport: textReport);
        }
    }

    private ItemDto BuildItemDto()
    {
        string rarity = ItemParser.NormalizeRarity(_session.Rarity);
        var mods = new List<ItemModDto>();
        for (int i = 0; i < _session.PresentMods.Count; i++)
        {
            var m = _session.PresentMods[i];
            string matchStatus = "none";
            string matchedName = "";
            var hitTarget = _session.Targets.FirstOrDefault(t => t.Done && CraftSession.MatchesTarget(m, t.Mod));
            if (hitTarget is not null)
            {
                matchStatus = "hit";
                matchedName = hitTarget.Mod.Name;
            }
            else
            {
                var partialTarget = _session.Targets.FirstOrDefault(t => !t.Done && t.PartialMatchText.Length > 0 && CraftSession.MatchesTargetFamily(m, t.Mod));
                if (partialTarget is not null)
                {
                    matchStatus = "partialTier";
                    matchedName = partialTarget.Mod.Name;
                }
            }
            mods.Add(new ItemModDto(
                Index: i,
                Side: m.Side,
                Text: m.Text,
                Tier: m.Tier,
                Family: m.Family,
                IsDesecrated: m.IsDesecrated,
                IsFractured: m.IsFractured,
                IsEssence: m.IsEssence,
                MatchStatus: matchStatus,
                MatchedTargetName: matchedName,
                Display: m.Display));
        }

        return new ItemDto(
            HasItem: _item is not null,
            Name: _session.ItemName,
            Base: _session.ItemBase.Length > 0 ? _session.ItemBase : _baseType,
            ItemClass: _session.ItemClass,
            ClassKey: _session.ClassKey,
            Rarity: rarity,
            RarityTw: RarityTw(rarity),
            ItemLevel: _session.ItemLevel,
            ReqStr: _session.ReqStr,
            ReqDex: _session.ReqDex,
            ReqInt: _session.ReqInt,
            Corrupted: _session.Corrupted,
            HasSideInfo: _session.HasSideInfo,
            HasFractured: _session.HasFractured,
            HasEssenceMod: _session.HasEssenceMod,
            DesecratedCount: _session.DesecratedCount,
            OpenPrefix: _session.OpenPrefix,
            OpenSuffix: _session.OpenSuffix,
            MaxPrefix: _session.MaxPrefix,
            MaxSuffix: _session.MaxSuffix,
            TotalMods: _session.TotalMods,
            PrefixCount: _session.PrefixCount,
            SuffixCount: _session.SuffixCount,
            ImplicitMods: _session.ImplicitMods,
            RuneMods: _session.RuneMods,
            EnchantMods: _session.EnchantMods,
            Mods: mods);
    }

    private IlvlWarningDto? BuildIlvlWarning()
    {
        if (_session.ClassKey.Length == 0 || _session.ItemLevel is not { } ilvl || ilvl <= 0) return null;
        var focus = _selectedTargets.Select(t => t.Target.Family).Where(f => f.Length > 0).ToList();
        string? text = AffixDb.Ilvl64StrategyWarning(_session.ClassKey, ilvl, _prices, focus);
        if (text is null) return null;
        bool isJewel = _session.ClassKey.StartsWith("jewel");
        bool isOver64 = ilvl > 64;
        var losses = isJewel
            ? new List<IlvlLossDto>()
            : AffixDb.HighTiersLostAtIlvl64(_session.ClassKey, ilvl, focus.Count > 0 ? focus : null)
                .Select(l => new IlvlLossDto(l.Family, l.Side, l.DisplayText, l.BestAtItemTier, l.BestAtItemIlvl, l.BestAt64Tier, l.BestAt64Ilvl))
                .ToList();
        string level = isJewel
            ? (text.Contains("低 ilvl 提醒") ? "info" : "ok")
            : (isOver64 ? "warn" : "ok");
        return new IlvlWarningDto(text, level, isOver64, isJewel, losses);
    }

    private List<AvailableAffixDto> BuildAvailableAffixes()
    {
        var list = new List<AvailableAffixDto>();
        if (_session.ClassKey.Length > 0 && _session.ItemLevel is { } ilvl
            && AffixDb.Classes.TryGetValue(_session.ClassKey, out var cls))
        {
            var present = _session.PresentFamilies();
            var onItem = present.ToHashSet();
            foreach (var fam in cls.Families.OrderBy(f => f.Side).ThenBy(f => f.Family))
            {
                var allTiers = fam.Tiers.OrderBy(t => t.Tier).ToList();
                var reachable = allTiers.Where(t => t.Ilvl <= ilvl).ToList();
                if (reachable.Count == 0) continue;
                var best = reachable[0];
                string display = best.TextTw.Length > 0 ? best.TextTw : best.TextEn;
                var calc = AffixDb.PoolProbability(_session.ClassKey, ilvl, fam.Family, present, 1, 1, lockToTargetSide: true);
                string statId = Catalog.TradeStatIdForFamily(fam.Family, display);
                bool isEst = calc is null || !calc.WeightsAvailable;
                string note = isEst ? "無實測權重（等機率估計值）" : "poe2db 權重";
                var tierDtos = allTiers.Select(t => new AffixTierDto(
                    t.Tier,
                    t.Ilvl,
                    t.TextTw.Length > 0 ? t.TextTw : t.TextEn,
                    t.Ilvl <= ilvl,
                    cls.WeightsAvailable && t.Weight > 1 ? t.Weight : null)).ToList();
                list.Add(new AvailableAffixDto(
                    Id: "fam:" + fam.Family,
                    Family: fam.Family,
                    Side: fam.Side,
                    Name: display,
                    DisplayText: display,
                    BestTier: best.Tier,
                    BestTierIlvl: best.Ilvl,
                    ReachableTiers: reachable.Count,
                    ProbPct: calc?.ProbPct,
                    IsEstimated: isEst,
                    AlreadyOnItem: onItem.Contains(fam.Family),
                    Note: note,
                    TradeStatId: statId,
                    HasTradeStatId: statId.Length > 0,
                    Tiers: tierDtos));
            }
            return list;
        }

        for (int i = 0; i < Catalog.Targets.Length; i++)
        {
            var t = Catalog.Targets[i];
            bool onItem = _item is not null && Catalog.ItemHas(_item, t);
            list.Add(new AvailableAffixDto(
                Id: "cat:" + i,
                Family: "",
                Side: t.Side,
                Name: t.Name,
                DisplayText: t.Name,
                BestTier: null,
                BestTierIlvl: null,
                ReachableTiers: 0,
                ProbPct: t.DefaultProbPct,
                IsEstimated: true,
                AlreadyOnItem: onItem,
                Note: t.Note.Length > 0 ? t.Note : "通用後備估計值",
                TradeStatId: t.TradeStatId,
                HasTradeStatId: t.TradeStatId.Length > 0,
                Tiers: new List<AffixTierDto>()));
        }
        return list;
    }

    private List<TargetDto> BuildTargetDtos()
    {
        var list = new List<TargetDto>();
        foreach (var e in _selectedTargets)
        {
            var st = _session.Targets.FirstOrDefault(t =>
                (e.Target.Family.Length > 0 && t.Mod.Family == e.Target.Family) ||
                (t.Mod.Name == e.Target.Name && t.Mod.Side == e.Target.Side));
            string note = e.Target.Note;
            if (e.Target.MinTier is not null && _session.ClassKey.Length > 0
                && AffixDb.Classes.TryGetValue(_session.ClassKey, out var cls) && !cls.WeightsAvailable)
            {
                note = string.IsNullOrEmpty(note)
                    ? "無權重類別：以等階比例估算機率"
                    : note + "；無權重類別：以等階比例估算機率";
            }
            list.Add(new TargetDto(
                Id: e.Id,
                Family: e.Target.Family,
                Side: e.Target.Side,
                Name: e.Target.Name,
                MinTier: e.Target.MinTier,
                TierLabel: e.Target.TierRequirementLabel,
                ProbPct: st?.ProbPct ?? e.ProbPct,
                Done: st?.Done ?? false,
                DoneByText: st?.DoneByText ?? "",
                PartialMatchTier: st?.PartialMatchTier,
                PartialMatchText: st?.PartialMatchText ?? "",
                Note: note,
                HasTradeStatId: e.TradeStatId.Length > 0));
        }
        return list;
    }

    private string TargetIdForSessionTarget(SessionTarget st)
    {
        var entry = _selectedTargets.FirstOrDefault(e =>
            (st.Mod.Family.Length > 0 && e.Target.Family == st.Mod.Family) ||
            (e.Target.Name == st.Mod.Name && e.Target.Side == st.Mod.Side));
        return entry?.Id ?? (st.Mod.Family.Length > 0 ? "fam:" + st.Mod.Family : "");
    }

    private ActiveRoutesDto? BuildActiveRoutes(PlanResult dynamicPlan)
    {
        var firstRem = _session.RemainingTargets.FirstOrDefault();
        if (firstRem is null) return null;
        string targetId = TargetIdForSessionTarget(firstRem);
        var firstStep = dynamicPlan.Steps.FirstOrDefault(st => st.TargetIndex == 0);

        List<RouteOption> routes;
        string summary;
        string? recId;
        string? altId;
        if (firstStep is { RouteOptions.Count: > 0 })
        {
            routes = firstStep.RouteOptions.ToList();
            summary = firstStep.RouteSummary;
            recId = firstStep.SelectedRouteId.Length > 0 ? firstStep.SelectedRouteId : null;
            altId = firstStep.RouteBestValueAltId;
            if (ItemParser.NormalizeRarity(_session.Rarity) == "Magic" && !routes.Any(r => r.Id == "essence-greater"))
            {
                var magicCmp = RoutePlanner.Compare(_session.ToCraftState(), firstRem.Mod, firstRem.ProbPct, _prices, _mode, _cheapestFinished);
                var essGreater = magicCmp.Routes.FirstOrDefault(r => r.Id == "essence-greater");
                if (essGreater is not null) routes.Add(essGreater);
            }
        }
        else
        {
            var cmp = RoutePlanner.Compare(_session.ToCraftState(), firstRem.Mod, firstRem.ProbPct, _prices, _mode, _cheapestFinished);
            routes = cmp.Routes;
            summary = cmp.Summary;
            recId = cmp.Recommended?.Id;
            altId = cmp.BestValueAlternative?.Id;
        }

        var dtos = routes.Select(r => ToRouteDto(r, recId)).ToList();
        return new ActiveRoutesDto(
            TargetId: targetId,
            TargetName: firstRem.Mod.Name,
            TargetTierLabel: firstRem.Mod.TierRequirementLabel,
            Summary: summary,
            RecommendedId: recId,
            BestValueAltId: altId,
            Routes: dtos);
    }

    private static RouteOptionDto ToRouteDto(RouteOption r, string? recommendedId) => new(
        Id: r.Id,
        Name: r.Name,
        IconIds: r.IconIds,
        SuccessPct: r.SuccessPct,
        AttemptCostChaos: r.AttemptCostChaos,
        ExpectedCostChaos: r.ExpectedCostChaos,
        CostPerPercent: r.CostPerPercent,
        Risk: r.Risk,
        Detail: r.Detail,
        CostNote: r.CostNote,
        IsRestart: r.IsRestart,
        IsReferenceOnly: r.IsReferenceOnly,
        IsMaxChance: r.IsMaxChance,
        IsBestValue: r.IsBestValue,
        IsRecommended: recommendedId is not null && r.Id == recommendedId,
        TooExpensive: r.TooExpensive);

    private PlanDto BuildPlanDto(PlanResult plan)
    {
        var steps = new List<PlanStepDto>();
        var remTargets = _session.RemainingTargets;
        double remainingCum = 0;
        var remSums = new double[plan.Steps.Count];
        for (int i = plan.Steps.Count - 1; i >= 0; i--)
        {
            if (!plan.Steps[i].Optional) remainingCum += plan.Steps[i].ExpectedCostChaos;
            remSums[i] = remainingCum;
        }

        for (int i = 0; i < plan.Steps.Count; i++)
        {
            var st = plan.Steps[i];
            var cp = Planner.EvaluateStepCheckpoint(st.ExpectedCostChaos, remSums[i], _cheapestFinished, _cheapestFinishedAt);
            string targetId = st.TargetIndex is { } ti && ti >= 0 && ti < remTargets.Count
                ? TargetIdForSessionTarget(remTargets[ti])
                : "";
            double? expChaos = st.Optional
                ? NullIfZero(st.ExpectedCostChaos)
                : ((st.SelectedRouteId.Length == 0 || st.ProbPct is 0 || st.AttemptCostChaos is null) && st.TargetIndex is not null
                    ? null
                    : st.ExpectedCostChaos);
            string? recId = st.SelectedRouteId.Length > 0 ? st.SelectedRouteId : null;
            var failOpts = st.FailOptions.Select(fo => new FailOptionDto(
                Kind: fo.Kind.ToString(),
                Symbol: fo.Symbol,
                KindLabel: fo.KindLabel,
                Title: fo.Title,
                Detail: fo.Detail,
                MaterialIds: fo.MaterialIds,
                Glyph: fo.Glyph,
                CostChaos: fo.CostChaos)).ToList();

            steps.Add(new PlanStepDto(
                Index: i,
                TargetIndex: st.TargetIndex,
                TargetId: targetId,
                Title: st.Title,
                Detail: st.Detail,
                MaterialId: st.MaterialId,
                MaterialIds: st.MaterialIds.Length > 0 ? st.MaterialIds : (st.MaterialId.Length > 0 ? new[] { st.MaterialId } : Array.Empty<string>()),
                SelectedRouteId: recId,
                SelectedRouteName: st.SelectedRouteName,
                ProbPct: st.ProbPct,
                FailProbPct: st.FailProbPct,
                CumulativeSuccessPct: st.CumulativeSuccessPct,
                ExpectedAttempts: st.ExpectedAttempts,
                AttemptCostChaos: st.AttemptCostChaos,
                ExpectedCostChaos: expChaos,
                Optional: st.Optional,
                TooExpensive: st.TooExpensive,
                CostWarning: st.CostWarning,
                ProbDetail: st.ProbDetail,
                ProbShort: st.ProbShort,
                Checkpoint: new CheckpointDto(cp.ShouldStop, cp.HasFinishedPrice, cp.Summary),
                FailBranch: st.FailBranch,
                FailOptions: failOpts,
                RouteOptions: st.RouteOptions.Select(r => ToRouteDto(r, recId)).ToList()));
        }

        return new PlanDto(
            Steps: steps,
            TotalExpectedChaos: plan.TotalExpectedChaos,
            OverallSuccessPct: plan.OverallSuccessPct,
            OverallSuccessNote: plan.OverallSuccessNote,
            Warnings: plan.Warnings,
            CostDisclaimer: Planner.CostDisclaimer);
    }

    private Dictionary<string, MaterialDetailDto> BuildMaterialsDto()
    {
        var dict = new Dictionary<string, MaterialDetailDto>(StringComparer.Ordinal);
        double divRate = _prices.DivineInChaos;
        foreach (var m in MaterialCatalog.All)
        {
            double? chaos = null;
            if (m.PriceKey.Length > 0 && PriceFieldByKey.TryGetValue(m.PriceKey, out var def))
                chaos = NullIfZero(def.Getter(_prices));
            double? div = chaos is { } c && divRate > 0 ? c / divRate : null;
            dict[m.Id] = new MaterialDetailDto(
                Id: m.Id,
                Label: m.Label,
                NameEn: m.NameEn,
                Category: m.Category,
                Mechanics: m.Mechanics,
                Tags: m.Tags ?? Array.Empty<string>(),
                Tip: m.Tip,
                PriceKey: m.PriceKey,
                PriceChaos: chaos,
                PriceDiv: div,
                HasIcon: true,
                Related: m.Related);
        }

        // Graceful entry for removed Omen of Homogenising Exaltation (hasIcon: false)
        double? homoChaos = NullIfZero(_prices.OmenHomogenising);
        dict["omen-homogenising"] = new MaterialDetailDto(
            Id: "omen-homogenising",
            Label: "同類提升之兆",
            NameEn: "Omen of Homogenising Exaltation",
            Category: "兆象 Omen",
            Mechanics: "（歷史機制）下一粒崇高石只出同已有詞共享 tag 嘅詞綴。1.0.0c 後 poe.ninja 無報價無圖示。",
            Tags: new[] { "已停售/無報價", "可手動填價" },
            Tip: "如需評估舊價／私人交易價，可喺價格抽屜手動輸入。",
            PriceKey: "omen-homogenising",
            PriceChaos: homoChaos,
            PriceDiv: homoChaos is { } hc && divRate > 0 ? hc / divRate : null,
            HasIcon: false,
            Related: new[] { "exalted", "omen-sinistral", "omen-dextral" });
        return dict;
    }

    private PricesDto BuildPricesDto()
    {
        var groups = PriceGroups.Select(g => new PriceGroupDto(
            Id: g.Id,
            Label: g.Label,
            Items: PriceFields.Where(f => f.GroupId == g.Id)
                .Select(f => new PriceItemDto(
                    Key: f.Key,
                    MaterialId: f.MaterialId,
                    Label: f.Label,
                    NameEn: f.NameEn,
                    Value: NullIfZero(f.Getter(_prices)),
                    IsAutoOnly: false))
                .ToList())).ToList();

        return new PricesDto(
            SourceNote: _priceSourceNote,
            FetchedAt: _pricesFetchedAt?.ToString("o"),
            DivineInChaos: NullIfZero(_prices.DivineInChaos),
            ExaltedInChaos: NullIfZero(_prices.ExaltedInChaos),
            Groups: groups);
    }

    private TradeDto BuildTradeDto(double expectedChaos)
    {
        var filter = _lastFilterReport ?? Catalog.BuildTradeFilters(_item, _session.Targets.Select(t => t.Mod));
        var listings = (_tradeResult?.Listings ?? new List<Listing>())
            .Select(l => new TradeListingDto(
                l.Name, l.Amount, l.Currency, TradeChecker.ToChaos(l, _prices),
                l.Account, l.CharName, l.Whisper))
            .ToList();
        return new TradeDto(
            Loading: _tradeLoading,
            FetchedAt: _cheapestFinishedAt?.ToString("o"),
            Total: _tradeResult?.Total ?? 0,
            SearchUrl: _tradeResult?.SearchUrl ?? "",
            Error: _tradeResult?.Error ?? "",
            CheapestChaos: _cheapestFinished,
            IncludedFilters: filter.IncludedNames,
            MissingFilters: filter.MissingNames,
            HasMissingFilters: filter.HasMissing,
            Verdict: Planner.CompareVerdict(expectedChaos, _cheapestFinished),
            Listings: listings);
    }

    private string BuildTextReport(
        ItemDto item, List<TargetDto> targets, ActiveRoutesDto? activeRoutes, PlanDto plan, TradeDto trade)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== PoE2 做裝顧問 v{UpdateLogic.CurrentVersion} ===");
        sb.AppendLine($"聯盟：{_league}｜模式：{(_mode == RouteMode.MaxChance ? "最大機率優先" : "成本優先（最抵）")}");
        sb.AppendLine(_session.StatusSummary());
        if (item.ItemLevel is { } ilvl) sb.AppendLine($"物品等級：{ilvl}｜類型：{item.ClassKey}");
        sb.AppendLine();
        if (activeRoutes is not null)
        {
            sb.AppendLine($"【當前目標路線比較：{activeRoutes.TargetName}（{activeRoutes.TargetTierLabel}）】");
            sb.AppendLine(activeRoutes.Summary);
            foreach (var r in activeRoutes.Routes)
            {
                string mark = r.IsRecommended ? "★首選 " : (r.TooExpensive ? "⚠太貴 " : "  ");
                string sp = r.SuccessPct is { } p ? Planner.FormatPct(p) : "參考";
                string ec = r.ExpectedCostChaos is { } c ? $"{c:0.#}c" : "未計";
                sb.AppendLine($"  {mark}{r.Name}｜成功率 {sp}｜預期 {ec}｜{r.CostNote}");
            }
            sb.AppendLine();
        }
        sb.AppendLine($"【計劃步驟】（總預期下限約 {plan.TotalExpectedChaos:0.#}c）");
        foreach (var st in plan.Steps)
        {
            string prob = st.ProbPct is { } pp ? $"｜{Planner.FormatPct(pp)}" : "";
            string cost = st.ExpectedCostChaos is { } cc ? $"｜約 {cc:0.#}c" : "｜未計";
            sb.AppendLine($"  {st.Index + 1}. {st.Title}{prob}{cost}");
            if (st.CostWarning.Length > 0) sb.AppendLine($"     ⚠ {st.CostWarning}");
        }
        sb.AppendLine();
        sb.AppendLine($"對比成品：{trade.Verdict}");
        sb.AppendLine(plan.CostDisclaimer);
        if (_simulation is not null)
            sb.AppendLine($"模擬：中位數 {_simulation.Median:0.#}c｜平均 {_simulation.Mean:0.#}c｜P90 {_simulation.P90:0.#}c");
        return sb.ToString().TrimEnd();
    }

    private void SetStatus(string text, bool warn)
    {
        _statusText = text;
        _statusWarn = warn;
    }

    private string? SafeReadClipboard()
    {
        try { return _services.ReadClipboard(); }
        catch { return null; }
    }

    private string StateJson(string? reqId) =>
        JsonSerializer.Serialize(new StateMessage("state", reqId, BuildAppState()), JsonOpts);

    private static string ToastJson(string text, bool warn) =>
        JsonSerializer.Serialize(new ToastMessage("toast", text, warn), JsonOpts);

    private static double? NullIfZero(double v) => v > 0 ? v : null;

    private static string RarityTw(string rarity) => ItemParser.NormalizeRarity(rarity) switch
    {
        "Normal" => "白裝",
        "Magic" => "魔法",
        "Rare" => "稀有",
        "Unique" => "傳奇",
        var r => r,
    };

    private static string? GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool? GetBool(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el)
            ? el.ValueKind == JsonValueKind.True ? true : el.ValueKind == JsonValueKind.False ? false : null
            : null;

    private static int? GetInt(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) ? v : null;

    private static int? GetNullablePositiveInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) && v >= 1) return v;
        return null;
    }

    private static double? GetDouble(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v) ? v : null;

    // ---------- DTOs (all serialized camelCase via JsonOpts) ----------
    private sealed record StateMessage(string Type, string? ReqId, AppState State);
    private sealed record ToastMessage(string Type, string Text, bool Warn);

    private sealed record AppState(
        MetaDto Meta,
        ItemDto Item,
        IlvlWarningDto? IlvlWarning,
        List<AvailableAffixDto> AvailableAffixes,
        List<TargetDto> Targets,
        ActiveRoutesDto? ActiveRoutes,
        PlanDto Plan,
        List<LogEntryDto> Log,
        bool CanUndo,
        Dictionary<string, MaterialDetailDto> Materials,
        PricesDto Prices,
        TradeDto Trade,
        SimulationDto? Simulation,
        string TextReport);

    private sealed record BannerDto(string Text, string Kind);
    private sealed record UpdateDto(string Status, string? LatestVersion, string Notes, bool Staged, string Message);
    private sealed record MetaDto(string Version, string League, string Mode, string BaseType,
        bool ClipboardWatch, bool Ready, string StatusText, bool StatusWarn, BannerDto? Banner, UpdateDto Update, long StateVersion);

    private sealed record ItemModDto(int Index, string Side, string Text, int? Tier, string Family,
        bool IsDesecrated, bool IsFractured, bool IsEssence, string MatchStatus, string MatchedTargetName, string Display);
    private sealed record ItemDto(bool HasItem, string Name, string Base, string ItemClass, string ClassKey,
        string Rarity, string RarityTw, int? ItemLevel, int ReqStr, int ReqDex, int ReqInt,
        bool Corrupted, bool HasSideInfo, bool HasFractured, bool HasEssenceMod, int DesecratedCount,
        int OpenPrefix, int OpenSuffix, int MaxPrefix, int MaxSuffix, int TotalMods, int PrefixCount, int SuffixCount,
        List<string> ImplicitMods, List<string> RuneMods, List<string> EnchantMods, List<ItemModDto> Mods);

    private sealed record IlvlLossDto(string Family, string Side, string DisplayText,
        int BestAtItemTier, int BestAtItemIlvl, int? BestAt64Tier, int? BestAt64Ilvl);
    private sealed record IlvlWarningDto(string Text, string Level, bool IsIlvlOver64, bool IsJewel, List<IlvlLossDto> Losses);

    private sealed record AffixTierDto(int Tier, int Ilvl, string Text, bool Reachable, double? Weight);
    private sealed record AvailableAffixDto(string Id, string Family, string Side, string Name, string DisplayText,
        int? BestTier, int? BestTierIlvl, int ReachableTiers, double? ProbPct, bool IsEstimated,
        bool AlreadyOnItem, string Note, string TradeStatId, bool HasTradeStatId, List<AffixTierDto> Tiers);

    private sealed record TargetDto(string Id, string Family, string Side, string Name, int? MinTier, string TierLabel,
        double ProbPct, bool Done, string DoneByText, int? PartialMatchTier, string PartialMatchText,
        string Note, bool HasTradeStatId);

    private sealed record RouteOptionDto(string Id, string Name, string[] IconIds, double? SuccessPct,
        double? AttemptCostChaos, double? ExpectedCostChaos, double? CostPerPercent,
        string Risk, string Detail, string CostNote, bool IsRestart, bool IsReferenceOnly,
        bool IsMaxChance, bool IsBestValue, bool IsRecommended, bool TooExpensive);
    private sealed record ActiveRoutesDto(string TargetId, string TargetName, string TargetTierLabel,
        string Summary, string? RecommendedId, string? BestValueAltId, List<RouteOptionDto> Routes);

    private sealed record CheckpointDto(bool ShouldStop, bool HasFinishedPrice, string Summary);
    private sealed record FailOptionDto(string Kind, string Symbol, string KindLabel, string Title, string Detail,
        string[] MaterialIds, string Glyph, double? CostChaos);
    private sealed record PlanStepDto(int Index, int? TargetIndex, string TargetId, string Title, string Detail,
        string MaterialId, string[] MaterialIds, string? SelectedRouteId, string SelectedRouteName,
        double? ProbPct, double? FailProbPct, double? CumulativeSuccessPct, double ExpectedAttempts,
        double? AttemptCostChaos, double? ExpectedCostChaos, bool Optional, bool TooExpensive, string CostWarning,
        string ProbDetail, string ProbShort, CheckpointDto Checkpoint, string FailBranch,
        List<FailOptionDto> FailOptions, List<RouteOptionDto> RouteOptions);
    private sealed record PlanDto(List<PlanStepDto> Steps, double TotalExpectedChaos, double? OverallSuccessPct,
        string OverallSuccessNote, List<string> Warnings, string CostDisclaimer);

    private sealed record LogEntryDto(int StepNo, string Action, string ResultText, bool HitTarget, string Note);

    private sealed record MaterialDetailDto(string Id, string Label, string NameEn, string Category,
        string Mechanics, string[] Tags, string Tip, string PriceKey, double? PriceChaos, double? PriceDiv,
        bool HasIcon, string[] Related);

    private sealed record PriceItemDto(string Key, string MaterialId, string Label, string NameEn, double? Value, bool IsAutoOnly);
    private sealed record PriceGroupDto(string Id, string Label, List<PriceItemDto> Items);
    private sealed record PricesDto(string SourceNote, string? FetchedAt, double? DivineInChaos, double? ExaltedInChaos, List<PriceGroupDto> Groups);

    private sealed record TradeListingDto(string Name, double Amount, string Currency, double? Chaos,
        string Account, string CharName, string Whisper);
    private sealed record TradeDto(bool Loading, string? FetchedAt, int Total, string SearchUrl, string Error,
        double? CheapestChaos, List<string> IncludedFilters, List<string> MissingFilters, bool HasMissingFilters,
        string Verdict, List<TradeListingDto> Listings);

    private sealed record SimulationDto(string RanAt, double Median, double Mean, double P90, string Disclaimer, string Note);
}
