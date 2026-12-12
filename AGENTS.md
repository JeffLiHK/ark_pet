# ArkPet 開發指南

ArkPet 是以 C# / .NET 10 WPF 開發的 Windows 桌面寵物。桌面功能可離線使用，下載資源和檢查更新需要網路連線。

## 專案結構

- `ArkPet.slnx` / `src/ArkPet/`：Windows 桌面應用程式（`net10.0-windows`）。
  - `Desktop/`：小人視窗、主介面與設定視窗、通知區圖示及 Win32 互動。
  - `Media/`：角色資源包、動畫播放、Spine 轉檔、配音與家具資源。
  - `Wardrobe/`：衣櫃、角色篩選與造型預覽。
- `docs/`：[程式架構](docs/architecture.md)、[測試與驗收](docs/testing-and-acceptance.md)、[語音與字幕](docs/hoolheyak-voice.md)。使用者功能與操作說明見 [README.md](README.md)。
- `scripts/`：幹員、敵方單位、傳送門與家具的素材匯入、驗證及資源包打包腳本（使用方式見 [程式架構](docs/architecture.md)）。
- `local-data/`（本機素材、模型快取與設定）與 `artifacts/`（發佈產出）皆為 Git 忽略目錄。

## 建置與執行

在 Windows 專案根目錄使用 `global.json` 指定的 .NET 10 SDK（`10.0.4xx`）執行：

- 建置檢查：`dotnet build ArkPet.slnx -c Release`
- 開發啟動：`dotnet run --project src/ArkPet/ArkPet.csproj -c Debug`
- 驗證角色資源包：`dotnet run --file scripts/ValidateHoolheyakPack.cs -- '<pack-directory>'`（傳入含 `character.json` 的目錄）
- 製作含本機霍爾海雅素材的測試包：
  `dotnet publish src/ArkPet/ArkPet.csproj -c Release -r win-x64 --self-contained true -p:BundleHoolheyak=true -o artifacts/ArkPet-win-x64`

正式版執行檔位於根目錄 `ArkPet.exe`，執行環境與相依元件在 `data/`，資源位於 `resource/`（受管資源在 `resource/managed-assets/`，手動匯入素材與配音在 `resource/imported-assets/` 與 `resource/voices/`）。

## 程式碼風格

- 使用 UTF-8 編碼、4 空格縮排，C# 大括號獨立換行。
- 型別、方法與公開成員使用 `PascalCase`，參數與區域變數使用 `camelCase`，私有欄位使用 `_camelCase`。
- 版面配置與樣式保留在 XAML；檔案讀取與影格解碼必須在非 UI 執行緒執行。
- 搜尋檔案與內容優先使用 `rg --files` 與 `rg`（可指定 `src`、`docs`、`scripts` 等目錄避免掃描大型本機素材）。

## 文件更新

- 新增或修改任何使用者可見的 ArkPet 功能時，須於同一次變更同步更新 [README.md](README.md)，說明功能用途、操作入口與行為變更。
- 尚未發佈的功能可寫入 README，但須標示目前公開下載版尚未提供。
- `README.md` 聚焦於使用說明；實作、匯入與建置細節寫入 `docs/`。

## 測試與驗收

- 從專案根目錄執行 `dotnet test ArkPet.slnx -c Release`，跑完 `tests/ArkPet.Core.Tests/` 和 `tests/ArkPet.Windows.Tests/` 的 MSTest 案例。程式碼變更後，須從原始碼建置並在 Windows 驗證相關行為（點擊穿透、焦點、拖曳、通知區、換裝、縮放與幀率等）。
- 測試規範、零畫面驗證原則與實機驗收紀錄見 [測試與驗收](docs/testing-and-acceptance.md)。

## 發佈 GitHub Releases

程式與美術資源為獨立通道，各有標籤與更新檢查，僅發佈有變動的通道。所有打包指令在 Windows 專案根目錄以 PowerShell 7 執行，每次發佈使用全新的 `artifacts/` 輸出目錄。

### 程式發佈（`JeffLiHK/ark_pet`）

1. 將 `src/ArkPet/ArkPet.csproj` 的 `<Version>` 設為對應的三碼版本（例如 `v2.1` 對應 `2.1.0`）。審查與上一版的差異，按路徑暫存、提交並推送 commit 與 tag 至 `origin`，確認遠端 tag 指向目標 commit。
2. 確認符合內嵌 [Spine Runtime](https://github.com/EsotericSoftware/spine-runtimes/blob/8b4844bd4b193ba9e54487ed397a777993cbad56/LICENSE) 與 FFmpeg 授權規範後打包（產生 `ArkPet-win-x64.zip` 與 `release-manifest.json`）：

```powershell
pwsh -File scripts/BuildProgramRelease.ps1 -Version '<X.Y.Z>'
```

3. 檢查 `data/ArkPet.dll` 的組件版本，確認 `ArkPet-win-x64.zip` 根目錄僅含 `ArkPet.exe`、`data/` 與 `resource/`（不含隨附角色素材或 `local-data/`），並記錄兩個檔案的 SHA-256。
4. 建立公開穩定 Release（同時附上 ZIP 與 `release-manifest.json`，讓用戶端透過 `releases/latest/download/release-manifest.json` 檢查更新而不受匿名 API 限流影響）：
   `gh release create <tag> <zip> <release-manifest> --repo JeffLiHK/ark_pet --verify-tag --latest --title <title> --notes-file <file>`
5. 驗證 `https://github.com/JeffLiHK/ark_pet/releases/latest/download/release-manifest.json` 與 `https://api.github.com/repos/JeffLiHK/ark_pet/releases/latest`，核對標籤、下載檔與 SHA-256，並確認舊版能偵測更新且在程式內更新後保留本機資料。

### 美術資源發佈（`JeffLiHK/ark_pet_assets`）

1. 選定遞增的三碼資源版本與最低支援程式版本。若變更資源格式（schema 5/6），須先發佈可同時讀取新舊格式的程式版本，再發佈新格式資源包。
2. 使用 `scripts/BuildArtworkAssetRelease.ps1` 打包（幹員、敵方、家具與傳送門的準備方式及參數見 [程式架構](docs/architecture.md)）：

```powershell
pwsh -File scripts/BuildArtworkAssetRelease.ps1 -AssetVersion '<X.Y.Z>' -MinAppVersion '<X.Y.Z>'
```

輸出四個固定檔名的附件至 `artifacts/assets-v<version>/`，替換內容時須遞增版本號而非更改檔名：

- `ArtPet-assets.zip`：角色模型、立繪、圖片、圖示及日文與繁體中文字幕。
- `ArtPet-voice-ja.zip`：日語配音。
- `ArtPet-voice-zh-CN.zip`：普通話配音。
- `assets-manifest.json`：資源版本、格式版本、最低程式版本，以及各 ZIP 的檔案大小與 SHA-256 雜湊（供用戶端直接透過 `releases/latest/download/assets-manifest.json` 檢查更新）。

3. 在 `JeffLiHK/ark_pet_assets` 建立並推送 `vX.Y.Z` tag，附上四個檔案建立公開穩定 Release：
   `gh release create <tag> <models-zip> <ja-zip> <zh-CN-zip> <manifest> --repo JeffLiHK/ark_pet_assets --verify-tag --latest --title <title> --notes-file <file>`
4. 驗證 `https://github.com/JeffLiHK/ark_pet_assets/releases/latest/download/assets-manifest.json` 與 `https://api.github.com/repos/JeffLiHK/ark_pet_assets/releases/latest`，核對四個檔案的下載與 SHA-256。以乾淨的相容版本驗證「更新全部模型」、衣櫃套用、手動建置／刪除影格、普通話配音獨立下載與刪除，並確認低於最低程式版本的客戶端會拒絕下載。

### GitHub Actions 備援

本機無法直接上傳 Release 時，可在目標倉庫建立臨時分支（如 `codex/publish-vX.Y`）執行一次性 workflow：於 Windows runner 檢出確切 commit、給予 `contents: write` 權限並使用 `GITHUB_TOKEN` 作為 `GH_TOKEN`、核對上傳檔 SHA-256；完成公開檢查後刪除臨時分支。

## Commit 與 Pull Request

- 完成並驗證涉及倉庫檔案的任務後，提交該任務的變更並推送目前分支至上游遠端，再回報完成；未相關的工作區變更不要納入提交。若使用者明確指示跳過提交或推送，則依指示辦理。
- Commit 須保持聚焦，使用描述性英文摘要（如 `feat: add wardrobe outfit switching`、`fix: recover from invalid animation metadata`）。以明確路徑執行 `git add`，提交前檢視 `git diff --cached --name-status`。
- Pull Request 須摘要變更、記錄驗證結果、連結相關 issue（如有），可見 UI 變更應附截圖。

## Agent skills

### Issue tracker

Issues and specs are tracked as GitHub Issues in `JeffLiHK/art_pet` via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

Uses the five default canonical triage labels (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`). See `docs/agents/triage-labels.md`.

### Domain docs

Single-context layout (`GLOSSARY.md` and `docs/adr/` at the repo root). See `docs/agents/domain.md`.
