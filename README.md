# CFX Setup Tool

依機台 JSON 設定 CFX 的 Windows 工具。目前完成階段 1：產生設定檔與 SIE 線體清單。

## 功能

- **產生設定檔**：批次加入平台匯出的 JSON，自動判斷機台類型與 SIE，輸出加上 `cfxSetup` 的檔案，預設存到工具資料夾的 `configs/`。產生後可直接前往執行。
- **建立機台 JSON**：平台上還沒有設備資料時，以其他線體同機台的 JSON 當範本，自動替換代號、設備編號、線體與電腦名稱。
- **重啟 CFX 程式**：3D AOI 的 CFXService 卡住時，關閉並以原本的路徑重新開啟；其他程式佔用埠時只回報，不關閉。
- **從共用資料夾執行**：recipe、設定檔與 SIE 清單共用；個人設定存在各台電腦，記錄依電腦名稱分開。共用資料夾唯讀時，備份與記錄改存 `%LOCALAPPDATA%\CfxSetup`。
- **SIE 線體清單**：匯入 `sie_config.json`，先預覽新增、變更與保留的線體，再套用。可右鍵複製、刪除，雙擊修改。每次變更前自動留下版本（保留最近 3 個），可預覽差異後還原。可發佈並鎖定為 R1、R2…，發佈版永久保存在 `sie_releases/`；匯入他人的發佈版會整份採用並保持鎖定。
- **執行設定**：比對機台程式的目前值與新值，填寫、讀回核對後才按按鈕。直接操作指定的元素，不使用滑鼠、鍵盤或座標。
- **建立 Recipe**：掃描機台視窗，自動推測欄位對應、執行步驟（儲存、斷線、重新連線、等待狀態）與開啟設定視窗的選單，確認後儲存，不需手寫 JSON。可在執行檔旁放 `field_labels.json` 提供已知的欄位標題，格式見 `samples/field_labels.sample.json`。
- **視窗掃描**：列出目標視窗的所有元素與 AutomationId，供建立 recipe 使用。只讀取，不操作；密碼欄位不會讀出內容。讀不到欄位時可用「診斷」收集原始檢視、滑鼠與焦點所在的元素，並尋找機台程式的設定檔；「追蹤存檔」可找出按下 Save 時寫入的檔案。
- **AE／T1B 模式**：設定密碼後，工具預設以 AE 模式開啟，只能執行設定與查看線體；輸入密碼才能使用其他功能。`t1b_password.json` 只存雜湊值。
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

## Recipe

每種機台一份，放在執行檔旁的 `recipes/`。格式見 `samples/recipe.sample.json`：

- `fields`：要設定的欄位，依順序處理。`type` 為 `text`（預設）或 `checkBox`（值為 `On` 或 `Off`）。文字的`value` 可用 `{handle}`、`{equipmentId}`、`{networkUri}`、`{localHost}`、`{localPort}`、`{sieUrl}`、`{sieHost}`、`{siePort}`
- `unlock`：欄位需要密碼時，數字鍵盤視窗的資訊。密碼以明文存放，請妥善保管 recipe；它不會出現在畫面或記錄
- `window.open`：設定視窗沒開時，要從哪個選單開啟
- `automationId`：除了 AutomationId，也可寫 `label:標題`（同列右側的欄位）或 `name:名稱`（按鈕）
- `before`：填寫欄位前的步驟，格式與 `actions` 相同
- `actions`：欄位全部核對正確後，依序執行的 `click`、`waitChecked`、`waitUnchecked`、`waitEnabled`

每次執行前會將原值備份到 `logs/`。

## 內部資訊

真實的 `sie_config.json`、`CFX.*.json`、`configs/`、`recipes/` 與 `logs/` 含內部資訊，已列入 `.gitignore`。`samples/` 內為虛構資料。
