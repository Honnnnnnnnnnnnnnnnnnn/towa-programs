# towa-programs

Towa 為 Lam 整嘅 Windows 小程式，公開發佈同自動更新專用 repo。

| 程式 | 資料夾 | 說明 |
|---|---|---|
| PoE2 做裝顧問 | `poe2-craft-advisor/` | 一步一步做裝計劃、失敗分支、成品比價 |
| PoE2 裝備質素檢測 | `poe2-item-checker/` | 遊戲內即時裝備評分 |
| Airplus Pro3 Windows 助手 | `airplus-pro3-windows/` | 耳機電量彈窗、tray、入耳偵測（自動更新待加） |

## 點更新
每個程式資料夾有 `version.json` manifest。支援自動更新嘅程式開機背景查 manifest，有新版喺介面提示，用戶撳掣先下載 zip、核對 SHA256、重啟替換，失敗保留舊版。

## 發佈流程
Push 源碼 + 更新 `version.json` 版本號 → GitHub Actions（Windows runner）build self-contained single-file zip → 開 Release 上載 zip → 計 SHA256 寫返 manifest。
