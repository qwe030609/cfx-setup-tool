# CFX Setup Tool

依機台 JSON 設定 CFX 的 Windows 工具。目前完成階段 1：產生設定檔與 SIE 線體清單。

## 功能

- **產生設定檔**：批次加入平台匯出的 JSON，自動判斷機台類型與 SIE，輸出加上 `cfxSetup` 的檔案。原始檔不會被修改。
- **SIE 線體清單**：匯入 `sie_config.json`，先預覽新增、變更與保留的線體，再套用。更新前會自動備份。
- **視窗掃描**：列出目標視窗的所有元素與 AutomationId，供建立 recipe 使用。只讀取，不操作；密碼欄位不會讀出內容。
- 介面支援繁體中文與英文。文字在 `lang/*.json`，修改後重開程式即可，不需重新編譯。

## 需求

- 執行：Windows 10 或 11，不需另外安裝 .NET（使用 .NET Framework 4.6，所有版本皆已內建）
- 開發：Visual Studio 2022 或 .NET SDK 8

## 建置與測試

```powershell
dotnet build -c Release
dotnet test
```

執行檔在 `src/CfxSetup.App/bin/Release/net46/`，整個資料夾複製到其他電腦即可使用。

## 專案結構

| 專案 | 內容 |
|---|---|
| `CfxSetup.Core` | 讀檔、檢查、輸出、SIE 合併。不含任何介面 |
| `CfxSetup.ViewModels` | 每個畫面的狀態與按鈕行為。不依賴 WPF，可直接測試 |
| `CfxSetup.Automation` | 以 FlaUI 讀取其他程式的視窗 |
| `CfxSetup.App` | WPF 畫面與語言檔。`App.xaml.cs` 負責組裝所有物件 |
| `CfxSetup.Tests` | 自動化測試 |

## 內部資訊

真實的 `sie_config.json` 與 `CFX.*.json` 含內部網路資訊，已列入 `.gitignore`。`samples/` 內為虛構資料。
