# PoE2 做裝顧問 v2.0.1 使用說明

跟 PSYPOE 條片嘅概念（做裝模擬、詞綴概率、成本與市集比價）做嘅原創程式，全面升級為 WebView2 暗黑 PoE2 金屬風互動工作台。

> **系統要求**：Windows x64（Windows 11 內建 **Microsoft Edge WebView2 Runtime**；部分 Windows 10 若缺少，程式會彈繁中提示並提供 Microsoft Evergreen 官方下載頁）。

## v2.0.1 修正（2026-12-30）
- **修復拖拉／縮放視窗全黑**：針對 4K Windows 同時運行 PoE2（DX12／Vulkan）時 WebView2 拖拉或調整視窗大小會變全黑嘅問題，預設改用純 2D 軟體合成（`--disable-gpu --disable-gpu-compositing`）避開 DirectComposition／GPU 爭搶（如想切回硬體加速可加啟動參數 `--gpu` 或環境變數 `POE2_ADVISOR_USE_GPU=1`）。
- **DPI 與重繪加固**：對齊 `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` 與 `AutoScaleMode.None`，補齊 `ResizeEnd`／`DpiChanged`／`WM_DISPLAYCHANGE`／還原視窗嘅邊界同步與 `hostRepaint` 重繪通知。
- **異常診斷與自動復原**：新增 WebView2 `ProcessFailed` 記錄（寫入 `%LOCALAPPDATA%\PoE2CraftAdvisor\crash.log`，含 Runtime 版本、DPI 與錯誤碼）同有限次自動復原（重載／重建控制項，保留做裝進度）。
- **併入任務 0010 覆核跟進**：明文排除珠寶／Waystone／Tablet 使用 Greater/Perfect 崇高石，並清理 `.csproj` 空 glob。

## v2.0.0 重構亮點（2026-12-30）
1. **WebView2 單檔離線工作台**：薄 WinForms + WebView2 Host，全部 UI（HTML/CSS/JS）、詞綴庫與 **56 個真遊戲 PNG 圖示** 嵌入程式資源，經記憶體路由 `https://poe2craft.local/*` 離線供應（零外部 CDN、嚴格 CSP、`openUrl` 域名白名單防繞過）。
2. **Tier-aware 機率引擎**：目標詞可設定最低 Tier 門檻（任何 Tier / T1 / T2+…）；底材 ilvl 唔夠出要求嘅 Tier 時誠實回傳 `0%`（唔會跌回假估計）；無權重類別（雙手劍／珠寶等）以等階比例估算並清楚標示；褻瀆計算條件機率 `P(Tier ≤ mt | family)`；Essence 於指定具體 Tier 時誠實列為「固定階數保底參考」。
3. **動態路線規劃引擎與模式拍板（Round 2 A1）**：
   - `Planner.BuildDynamic` 與 `SimulateDynamicCost` 逐步呼叫 `RoutePlanner.Compare`，主線直接推薦真正材料（如 Perfect Exalt、Sanguine Iron Forgemark、Raw Bloodstone、Ancient Bone 等）並支援手動切換步驟路線（`selectRoute`）同步重算成本與模擬。
   - **最大機率模式**：選出真正最高成功率路線作首選，若成本超標則顯示紅色警告並提供「唔超標最抵替代」。
   - **成本優先模式**：嚴格排除超標路線；全部太貴則建議買成品（instant buyout）。
4. **互動裝備圖與嚴格達標判定**：支援原地修改詞綴／Tier（`updateMod`）、移除（`removeMod`，保護破裂詞）、切換破裂鎖定（`toggleFractured`，最多 1 條且褻瀆唔可破裂）、同邊替換重鑄（`replaceMod`），全部支援完整 `Undo`／`Reset`（保留 `IsFractured`/`IsEssence`/`ImplicitMods` 等資料）。已有弱階目標詞會標記 `△ 未達標` 並容許 Forgemark / 混沌石＋Erasure 替換升階。
5. **47 格獨立價格與 0009 收尾修復**：對齊 poe.ninja 5 個 canonical key（`exalted-greater`, `exalted-perfect`, `essence-perfect`, `omen-sinistral-erasure`, `omen-dextral-erasure`）並補齊 `Crystallisation` Omen 報價；10 種 Forgemark（含珠寶專用 `Raw Bloodstone`）同 10 種 Bone 全數獨立顯示，絕不交叉預填；珠寶 `ilvl` 提示加入低 ilvl 失去高 Tier 檢查；`parseItem` 必清舊成品價快取。

## 舊版相容與自動更新
- 支援 GitHub 自動更新檢查（`version.json` → 下載核對 SHA256 → staging 替換 `.exe`＋備份還原）。
- 建置單檔發佈已啟用 `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>`，與現有 `.update-apply.bat` 替換機制相容。
- 程式啟動例外與詳細錯誤寫入 `%LOCALAPPDATA%\PoE2CraftAdvisor\crash.log`。

## 點用
1. 解壓 zip，執行 `PoE2CraftAdvisor.exe`。
2. 遊戲內對住裝備撳 **Ctrl+Alt+C** 複製，切返程式貼上或按剪貼簿提示「解析」／「同步」。
3. 左側勾選目標詞綴並按需要設定 Tier 門檻（T1 / T2+…）；右上切換「最大機率優先」或「成本優先（最抵）」。
4. 打開價格抽屜撳「自動查材料價」（poe.ninja 參考價，單一參考價不含 spread / Gold fee），再按需要手動覆寫 47 格任意一格。
5. 撳「查成品價並對比」（官方 trade2 `securable` instant buyout）啟用每步停手檢查，並按「模擬成本分佈」跑 20,000 次動態蒙地卡羅模擬。

## 開發測試（Linux / 離線）
```bash
dotnet run --project poe2-craft-advisor/tests/Tests.csproj -p:UseAppHost=false -p:NuGetAudit=false -p:RestoreSources=/usr/lib/dotnet/library-packs -p:RestoreIgnoreFailedSources=true
# 啟動本地 UI 測試伺服器（只綁 127.0.0.1）：
dotnet run --project poe2-craft-advisor/tests/Tests.csproj -- --serve-ui 8765
```

## 機制與資料來源限制
- 詞綴池與權重來自 poe2db.tw（CC BY-NC-SA 3.0，2026-12-29），雙手劍／珠寶／力敏智胸甲無權重數據，均以估計值標示。
- 材料價來自 poe.ninja Currency Exchange 參考價（`omen-homogenising` 於 1.0.0c 後無報價無圖示，保留手動填價）。
- 成品查詢僅限已核實之官方 `TradeStatId`（不估假 ID），未核實詞綴會明確列為「漏篩詞」。
- 預期成本與模擬結果皆為下限估計（未計滿位救援疊加、Gold fee 與買賣差價 spread）。
- 圖示版權屬 Grinding Gear Games（個人工具用途，非官方工具）。
