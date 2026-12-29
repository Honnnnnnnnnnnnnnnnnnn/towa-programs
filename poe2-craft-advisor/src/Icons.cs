namespace PoE2CraftAdvisor;

/// <summary>
/// 材料目錄：遊戲圖示（PoE2 遊戲美術，版權屬 Grinding Gear Games；
/// 經 poe2db.tw CDN 取得，個人工具用途，非官方工具）。
/// 圖示 PNG 嵌入程式資源（icons/&lt;id&gt;.png），離線可用，唔靠網絡顯示。
/// 註：Greater/Perfect 貨幣喺遊戲入面同普通版共用同一圖示（poe2db 核實：
/// Greater Exalted Orb、Perfect Chaos Orb 嘅 Icon 路徑同普通版相同），
/// 所以各階檔案內容相同，靠標籤文字分階。Essence 以肉體精髓圖示代表各階。
/// </summary>
internal sealed record MaterialInfo(string Id, string Label, string[] Related);

internal static class MaterialCatalog
{
    public static readonly MaterialInfo[] All =
    {
        new("transmutation", "蛻變石", new[] { "transmutation-greater", "transmutation-perfect" }),
        new("transmutation-greater", "高階蛻變石", Array.Empty<string>()),
        new("transmutation-perfect", "完美蛻變石", Array.Empty<string>()),
        new("augmentation", "增幅石", new[] { "augmentation-greater", "augmentation-perfect" }),
        new("augmentation-greater", "高階增幅石", Array.Empty<string>()),
        new("augmentation-perfect", "完美增幅石", Array.Empty<string>()),
        new("regal", "富豪石", new[] { "regal-greater", "regal-perfect", "essence-lesser", "essence", "essence-greater", "essence-perfect" }),
        new("regal-greater", "高階富豪石", Array.Empty<string>()),
        new("regal-perfect", "完美富豪石", Array.Empty<string>()),
        new("exalted", "崇高石", new[] { "exalted-greater", "exalted-perfect" }),
        new("exalted-greater", "高階崇高石", Array.Empty<string>()),
        new("exalted-perfect", "完美崇高石", Array.Empty<string>()),
        new("chaos", "混沌石", new[] { "chaos-greater", "chaos-perfect", "omen-whittling", "omen-sinistral-erasure", "omen-dextral-erasure" }),
        new("chaos-greater", "高階混沌石", Array.Empty<string>()),
        new("chaos-perfect", "完美混沌石", Array.Empty<string>()),
        new("annulment", "無效石", new[] { "omen-sinistral-annulment", "omen-dextral-annulment", "omen-light" }),
        new("divine", "神聖石", Array.Empty<string>()),
        new("omen-sinistral", "左旋提升之兆", new[] { "exalted", "exalted-greater", "exalted-perfect" }),
        new("omen-dextral", "右旋提升之兆", new[] { "exalted", "exalted-greater", "exalted-perfect" }),
        new("omen-whittling", "削切之兆", new[] { "chaos", "chaos-greater", "chaos-perfect" }),
        new("omen-sinistral-erasure", "左旋抺除之兆", new[] { "chaos" }),
        new("omen-dextral-erasure", "右旋抺除之兆", new[] { "chaos" }),
        new("omen-sinistral-annulment", "左旋廢止之兆", new[] { "annulment" }),
        new("omen-dextral-annulment", "右旋廢止之兆", new[] { "annulment" }),
        new("omen-light", "光明之兆", new[] { "annulment" }),
        new("essence-lesser", "次級精髓", Array.Empty<string>()),
        new("essence", "精髓", new[] { "essence-lesser", "essence-greater", "essence-perfect" }),
        new("essence-greater", "高階精髓", Array.Empty<string>()),
        new("essence-perfect", "完美精髓", Array.Empty<string>()),
        new("desecrated", "褻瀆 Bone（肋骨）", new[] { "bone-jawbone", "bone-collarbone", "bone-cranium", "fracturing", "omen-light" }),
        new("bone-jawbone", "保存良好的顎骨", Array.Empty<string>()),
        new("bone-collarbone", "保存良好的鎖骨", Array.Empty<string>()),
        new("bone-cranium", "保存良好的顱骨", Array.Empty<string>()),
        new("fracturing", "破裂石", Array.Empty<string>()),
    };

    private static readonly Dictionary<string, MaterialInfo> ById = All.ToDictionary(m => m.Id);

    public static MaterialInfo? Find(string id) => ById.TryGetValue(id, out var m) ? m : null;

    public static string Label(string id) => Find(id)?.Label ?? id;

    /// <summary>嵌入資源名（csproj 以 LogicalName icons/&lt;id&gt;.png 嵌入）。</summary>
    public static string ResourceName(string id) => $"icons/{id}.png";

    /// <summary>讀嵌入圖示 bytes；冇就 null（UI 用文字後備）。</summary>
    public static byte[]? IconBytes(string id)
    {
        if (IconsData.Base64.TryGetValue(id, out var b64))
            return Convert.FromBase64String(b64);
        var asm = typeof(MaterialCatalog).Assembly;
        using var s = asm.GetManifestResourceStream(ResourceName(id));
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static bool HasIcon(string id) => IconBytes(id) is { Length: > 0 };
}
