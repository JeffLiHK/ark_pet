# 明日方舟全系列桌面家具與選擇介面重設計 — 實作計畫

## Goal Description

將 ArkPet 現有的桌面家具功能（目前僅內建 3 款寫死道具、上限 2 件、使用單一下拉選單新增）全面升級為**收錄《明日方舟》全部 2,920 件家具**的完整系統，並以《明日方舟》遊戲內的「先選系列 → 再選家具」邏輯重新設計 UI/UX：

1. **完整官方素材與資料管線**：從本機解包資料表 `ArknightsGameResource/gamedata/excel/building_data.json` 與官服 assetbundle 清單 `artifacts/ark-six-star-work/cn-hot.json` 取得全部 **141 個官方主題系列**（2,529 件）與 **391 件無所屬系列散件／紀念品**（共 **2,920 件家具**，涵蓋坐類、臥類、桌櫃、裝飾、牆飾、燈具、地毯、吊頂、壁紙與地板），提取全部 **141 張系列主題封面**與 **2,912 張唯一家具圖檔**，經自動化精準去背與緊密裁切後輸出至 `local-data/release-images/furniture/`（與傳送門素材架構一致，自動納入 `BuildArtworkAssetRelease.ps1` 打包發佈）。
2. **全新兩層式家具選擇介面（`FurniturePickerWindow`）**：沿用 ArkPet 羅德島深色主題與衣櫃的兩層下鑽體驗，提供**第一層「系列封面牆」→ 第二層「系列內家具列表」**，搭配全域搜尋（支援跨系列直接檢索單品家具）、官方主題分類與家具類型篩選標籤、虛擬化流暢捲動與非同步 LRU 縮圖載入，並支援連續放置與即時位置／尺寸預選。
3. **擴充桌面放置與互動體驗**：將桌面同時放置上限放寬至 **20 件**；依家具官方格數尺寸與比例自動計算合適的桌面大小；支援**坐類（308 件）坐下互動**與**臥類（48 件）睡覺互動**；為桌面上的每件家具新增**右鍵選單**（邀請休息、水平翻轉、調整大小、開啟家具選擇、移除）；並相容遷移既有 `settings.json` 與個人資料備份。

---

## User Review Required

> [!IMPORTANT]
> **與工作區既有未提交變更的關係**
> 目前 Git 工作區中有 14 個未提交檔案與 5 張新增的 `src/ArkPet/Desktop/PropIcons/*.png`（將小點心換成源石／理智液原圖、新增坐便器與家具拖曳功能）。本實作計畫將**直接建立在這些現有變更之上**，完整保留 `DIAMOND.png`、`ap_supply_lt_60.png`、既有拖曳邏輯與 3 張家具 PNG 作為無外部圖包時的內建備援。

> [!NOTE]
> **資源包發佈相容性（零破壞性變更）**
> `scripts/BuildArtworkAssetRelease.ps1` 與 `AssetReleaseUpdater.cs` 現行 Schema 5 已支援打包與解壓 `images/**/*.png`（檔案上限 100,000、大小上限 2 GB；目前 `ArtPet-assets.zip` 僅 1,922 檔 / 254.7 MB，加入 ~3,060 張家具與封面 PNG 後預估總計約 4,980 檔 / ~290 MB）。將精簡後的家具目錄 JSON 作為 `EmbeddedResource` 內嵌於程式本體（約 450–600 KB），圖檔置於 `local-data/release-images/furniture/`，可完全相容現有更新流程且不讓 `ArkPet.exe` 膨脹。

---

## Architecture & UX Flow

```mermaid
flowchart LR
    subgraph AssetPipeline["1. 解包與轉檔管線 (Python)"]
        BD["building_data.json<br/>(141 系列 · 2,920 家具)"]
        CN["cn-hot.json<br/>(fur_icon_0..10 + theme_ui)"]
        TW["繁中翻譯<br/>(TW gamedata + OpenCC s2twp)"]
        SCRIPT["ImportFurnitureAssets.py<br/>自動背景板建模去背 + 裁切"]
        BD & CN & TW --> SCRIPT
        SCRIPT -->|"~3,060 PNG (~30 MB)"| IMG["local-data/release-images/furniture/<br/>items/*.png & themes/*.png"]
        SCRIPT -->|"~500 KB JSON"| CAT["src/ArkPet/Media/FurnitureCatalog.json<br/>(EmbeddedResource)"]
    end

    subgraph Runtime["2. 執行期載入與管理"]
        LIB["FurnitureLibrary<br/>(目錄索引 + 路徑解析 + LRU 縮圖快取)"]
        IMG & CAT --> LIB
        SET["PetSettings<br/>(上限 20 件 + 舊 Kind 相容遷移)"]
        APP["App.Furniture.cs<br/>(差異更新視窗 + 坐/睡/裝飾互動)"]
        LIB & SET --> APP
        APP --> PROP["DesktopPropWindow (≤20)<br/>(比例縮放 + 翻轉 + 右鍵選單)"]
    end

    subgraph UIUX["3. 重新設計的 UI / UX"]
        MAIN["MainInterfaceWindow<br/>桌面配置 → 桌面家具卡片"]
        TRAY["TrayIcon<br/>右鍵「桌面家具…」"]
        PICKER["FurniturePickerWindow<br/>Level 1 系列封面牆 → Level 2 系列內家具"]
        MAIN & TRAY & PROP --> PICKER
        PICKER -->|"放置到桌面"| APP
    end
```

---

## Proposed Changes

### 1. 官方解包與自動化去背管線

透過一支獨立可重現的 Python 腳本提取所有家具與主題圖檔並產生繁體中文索引，遵循 [ImportPortalAssets.py](file:///c:/project/ark_pet/scripts/ImportPortalAssets.py) 與 [download-cn-bundles.py](file:///c:/project/ark_pet/artifacts/ark-six-star-work/download-cn-bundles.py) 的既有模式。

#### [NEW] [ImportFurnitureAssets.py](file:///c:/project/ark_pet/scripts/ImportFurnitureAssets.py)

1. **資料表解析與繁體中文化**：
   - 讀取 `ArknightsGameResource/gamedata/excel/building_data.json` 的 `customData.themes`（141 個系列）、`customData.furnitures`（2,920 件家具）、`customData.types`（14 大類）與 `customData.subTypes`（40 細類）。
   - 繁中名稱／描述處理：優先嘗試讀取／下載官方繁中服 `building_data.json`（支援 `--tw-building-data` 本機指定或從 `Kengxxiao/ArknightsGameData_YoStar` 抓取），缺失項目（官服較新內容）以環境既有的 `OpenCC('s2twp')` 轉換並套用方舟常用詞修正，確保全部 141 個系列名、2,920 個家具名與風味敘述均為自然繁體中文。
   - 新增虛擬系列 `furni_set_standalone`（名稱：「散件與紀念家具」，`themeType: "STANDALONE"`），收錄 391 件 `themeId` 為空的獨立單品（危機合約旗幟、剿滅作戰獎章、活動單品、通用設施等）。
2. **官方 AssetBundle 下載與解包**：
   - 依 `artifacts/ark-six-star-work/cn-hot.json` 索引（亦支援 `--bundle-dir` 讀取本機已有解包檔），平行下載並以 MD5／檔案大小驗證：
     - `spritepack/fur_icon_0.ab` ～ `spritepack/fur_icon_10.ab`（11 檔，合計 27.06 MB）
     - `spritepack/building_diy_theme_ui_h1_0.ab`（1 檔，5.55 MB，內含全部 141 張 `226×169` 系列主題封面）
   - 下載的原始 `.ab` 緩存於 Git 忽略的 `local-data/furniture-bundles/`，方便重跑而不重複下載。
   - 使用 `UnityPy` + `arkprts.assets.bundle.decompress_lz4ak`（參考 `artifacts/ark-six-star-work/bundle-libs`）抽取所有 `Sprite` 圖像。
3. **精準自動化去背與裁切演算法**（已驗證實測像素特性）：
   - **背景板重建**：實測確認所有標準家具圖示皆繪製於像素級完全一致的 `226×169` 灰白漸層背景 $B(x, y)$（邊界像素差異為 `0`）。腳本會對所有標準家具圖示逐像素取眾數／中位數，還原 100% 精確的參考背景板 $B(x, y)$。
   - **滿版磁磚識別**：對於 `category` 為 `WALL`（壁紙）或 `FLOOR`（地板），或四邊像素與 $B(x, y)$ 不吻合的圖示，標記 `isFullBleed = true` 並保留完整矩形紋理，不執行去背。
   - **標準家具精準去背**：
     - 自四邊邊界出發，對符合 $|I(x, y) - B(x, y)| \le \tau$ 的外圍背景執行連通域洪水填滿（Flood-Fill）設為全透明（因方舟家具圖示皆具完整深色漫畫外框，即使純白馬桶或白色沙發的內部也不會被誤清）。
     - 處理外圍的柔和接地陰影與反鋸齒邊緣：對緊鄰背景且屬於中性灰暗化（$I \le B$、低飽和度）的像素，套用精確黑色陰影逆向混合公式 $\alpha = \operatorname{clamp}(1 - L_I / L_B)$ 轉為純黑半透明通道，去除灰白毛邊並保留柔和接地感；同時濾除過遠的極淡霧邊（$\alpha < 0.12$）。
     - 對椅腳／桌腳之間的明顯封閉背景鏤空區域，檢查其與 $B(x, y)$ 的吻合度並清理鏤空透明區。
   - **緊密裁切與錨點記錄**：依可見像素（$\alpha \ge 24$）計算緊密邊界框並裁切輸出（保留 1px 安全邊距），在目錄 JSON 中記錄裁切後的 `cropWidth`、`cropHeight` 與估算的 `restAnchorRatio`（依 `type`/`subType`：例如高腳椅 ~0.46、坐便器 ~0.48、一般靠背椅／沙發／凳子 ~0.38、床鋪 ~0.35）。
   - **視覺抽驗拼圖**：腳本自動於 `local-data/furniture-bundles/preview-grid.png` 輸出一張 24 件代表性家具（含純白馬桶、多腿椅、沙發、雙層床、吊燈、海報、地毯、壁紙等）疊加在深色與淺色棋盤格上的檢視圖，供我們實際目視確認去背品質。
4. **輸出檔案**：
   - `local-data/release-images/furniture/items/<iconId>.png`（優化壓縮後的 RGBA PNG）
   - `local-data/release-images/furniture/themes/<themeId>.png`（141 張系列主題封面 PNG）
   - `src/ArkPet/Media/FurnitureCatalog.json`（內嵌目錄 JSON，結構精簡，確保大小在 ~500 KB 以內）

#### [MODIFY] [ArkPet.csproj](file:///c:/project/ark_pet/src/ArkPet/ArkPet.csproj)
- 將 `Media/FurnitureCatalog.json` 註冊為 `<EmbeddedResource Include="Media/FurnitureCatalog.json" LogicalName="ArkPet.FurnitureCatalog.json" />`（與 `CharacterProfessions.json`、`OutfitStyles.json` 一致）。
- 保留現有 `<Resource Include="Desktop/PropIcons/*.png" />` 作為內建小點心與 3 款預設家具的備援圖檔。

---

### 2. 家具資料模型、資源載入與快取層

建立獨立的資料模型與資源載入模組，將圖檔 I/O 與解碼完全移出 UI 執行緒（符合 `AGENTS.md` 編碼規範），並妥善管理 2,920 件圖檔的記憶體佔用。

#### [NEW] [FurnitureCatalog.cs](file:///c:/project/ark_pet/src/ArkPet/Media/FurnitureCatalog.cs)
- 定義強型別資料結構：
  - `FurnitureThemeType`：`Initial`, `Normal`, `Event`, `Lucky`, `Linkage`, `Standalone`（對應中文標籤：`初始套組`、`常駐主題`、`活動主題`、`幸運掉落`、`聯動特別`、`散件與紀念`）。
  - `FurnitureCategoryType`：對應遊戲內 14 類（`Floor`, `Carpet`, `Seating`, `Bedding`, `Table`, `Cabinet`, `Decoration`, `Wallpaper`, `WallDeco`, `WallLamp`, `Ceiling`, `CeilingLamp`, `Function`, `Interact`），並提供簡潔篩選群組名稱（例如「坐類」「臥類」「桌類」「櫃類」「裝飾」「牆飾」「燈具」「地毯」「吊頂」「壁紙與地板」）。
  - `FurnitureInteractionMode`：`Sit`（`type == 2` 坐類，308 件）、`Sleep`（`type == 3` 臥類，48 件）、`React`（其餘地面／地毯家具）、`None`（牆飾、壁燈、吊頂、吊燈、壁紙、地板）。
  - `FurnitureTheme`：`Id`, `Name`, `Description`, `ThemeType`, `SortId`, `FurnitureIds`, `IsStandalone`。
  - `FurnitureDefinition`：`Id`, `IconId`, `ThemeId`, `Name`, `Description`, `Type`, `SubType`, `SubTypeName`, `Location`, `Category`, `GridWidth`, `GridDepth`, `GridHeight`, `Comfort`, `SortId`, `CropWidth`, `CropHeight`, `IsFullBleed`, `Interaction`, `RestAnchorRatio`。
- 提供基準桌面尺寸計算公式 `ComputeBaseSizeDip(int petSizePercent, int itemScalePercent)`：
  - 依 `GridWidth / GridDepth / GridHeight` 結合裁切後的實際長寬比計算自然尺寸（100% 時小型凳子／紙箱約 `44–54 DIP`，中型椅／桌／坐便器約 `50–68 DIP`，大型沙發／雙層床／書櫃約 `76–112 DIP`，壁紙／地板磚約 `68×51 DIP`），再乘以小人縮放比 `petSizePercent / 100.0`（或獨立基準）與單品縮放 `itemScalePercent / 100.0`，並限制在合理範圍內避免過小或佔滿螢幕。
- 提供內建舊版 ID 對應表：
  - `FurnitureKind.Box` → `"furni_warehouse_boxes_02"`
  - `FurnitureKind.Chair` → `"furni_warehouse_chair_01"`
  - `FurnitureKind.Toilet` → `"furni_prison_toilet_01"`

#### [NEW] [FurnitureLibrary.cs](file:///c:/project/ark_pet/src/ArkPet/Media/FurnitureLibrary.cs)
- 啟動時從 `ArkPet.FurnitureCatalog.json` 載入完整目錄，建立 `ById`、`ByTheme` 與搜尋索引（同時正規化常見異體字／大小寫）。
- 圖檔根目錄解析（比照 [PortalArtwork.cs](file:///c:/project/ark_pet/src/ArkPet/Media/PortalArtwork.cs)）：
  1. 優先檢查 `Path.Combine(ProjectStorage.DataDirectory, "release-images", "furniture")`
  2. 其次檢查 `ManagedCharacterAssets.GetDirectory(installation)` 下的 `images/furniture`
  3. 記錄 `HasImagePack`（檢查 `items/` 是否存在有效圖檔）；若缺少完整圖包，對 3 款預設家具回退載入內嵌的 `PropIcons/furni_*.png`（保留原有裁切效果作為安全降級）。
- **執行緒安全有界 LRU 圖檔快取**（背景執行緒 `Task.Run` + `BitmapImage` `CacheOption = OnLoad` + `Freeze()`）：
  - `LoadThemeCoverAsync(string themeId, CancellationToken)`：縮圖上限寬度 `240px`，LRU 上限 160 張。
  - `LoadItemThumbnailAsync(FurnitureDefinition item, int decodeWidth, CancellationToken)`：供選擇器與已放置清單使用，LRU 上限 220 張，避免切換多個系列時記憶體累積。
  - `LoadDesktopSprite(FurnitureDefinition item)`：供桌面 `DesktopPropWindow` 使用的原解析度去背 PNG。
  - 提供 `ClearPreviewCaches()`，在 `FurniturePickerWindow` 關閉時釋放非使用中的預覽縮圖記憶體。

---

### 3. 設定持久化、上限放寬與備份相容性

#### [MODIFY] [PetSettings.cs](file:///c:/project/ark_pet/src/ArkPet/PetSettings.cs)
- 新增常數：
  - `internal const int MaxFurnitureCount = 20;`
  - `internal static ReadOnlySpan<int> FurnitureScales => [75, 100, 125, 150];`
- 更新 `PetSettingsStore.Normalize`：
  - 將上限從 `<= 2` 改為 `<= PetSettings.MaxFurnitureCount`（20 件），過濾無效項目而非整組清空（若單筆無效只略過該筆並保留其餘有效家具，且截斷至最多 20 件）。
  - 自動將舊格式（只有 `Kind` 而無 `FurnitureId`）正規化遷移為對應的新格式 `FurnitureId`，並補齊有效的 `InstanceId`、`ScalePercent`（預設 `100`）與 `Flipped`（預設 `false`），同時將遷移後的 `Kind` 設為 `null` 使後續寫檔格式乾淨。

#### [MODIFY] [PersonalBackup.cs](file:///c:/project/ark_pet/src/ArkPet/PersonalBackup.cs)
- 檢查並更新 `PersonalBackups.Validate`：
  - 確保新格式 `DesktopFurniture`（含 `FurnitureId`、`ScalePercent`、`Flipped`、`InstanceId`）能通過備份匯出與匯入驗證。
  - 同時相容匯入舊版僅含 `Kind` 的個人備份檔（在比較 `normalized` 時正確處理舊欄位遷移與 `InstanceId` 補齊）。

---

### 4. 桌面家具視窗、互動擴充與生命週期管理

#### [MODIFY] [DesktopPropWindow.xaml](file:///c:/project/ark_pet/src/ArkPet/Desktop/DesktopPropWindow.xaml) & [DesktopPropWindow.xaml.cs](file:///c:/project/ark_pet/src/ArkPet/Desktop/DesktopPropWindow.xaml.cs)
- 保留 `TreatKind` 建構子與 `Originium` / `Sanity` / `Snack` 元素（供投餵與逗貓棒追逐使用）。
- 將原本寫死的 3 個 `<Viewbox>` 替換為通用的動態家具顯示結構：
  - `<Border x:Name="FurnitureFrame">`（平時透明無框；當 `IsFullBleed == true` 如壁紙／地板磚時套用圓角裁切與 1px 細邊框 `UiLine`，讓磁磚預覽更像擺飾卡）。
  - `<Image x:Name="FurnitureImage" Stretch="Uniform" RenderOptions.BitmapScalingMode="HighQuality" RenderTransformOrigin="0.5,0.5">` 搭配 `ScaleTransform` 控制水平翻轉（`ScaleX = flipped ? -1 : 1`）。
  - 當找不到外部去背 PNG 且為 3 款舊道具之一時，回退套用內嵌 `PropIcons` 圖檔與原本的 `PathGeometry` 裁切。
- 動態套用尺寸 `ApplyFurnitureAppearance(BitmapSource? sprite, FurnitureDefinition def, int petSizePercent, int scalePercent, bool flipped)`：可在不重建視窗的情況下即時更新大小與翻轉狀態，並保持腳底錨點不偏移。
- **新增桌面家具右鍵 `ContextMenu`**（沿用 [PetWindow.xaml](file:///c:/project/ark_pet/src/ArkPet/Desktop/PetWindow.xaml) 的 Fluent Dark `MenuItem` 範本）：
  - 標題列（不可點）：`{家具名稱} · {系列名稱}`
  - 互動項目（依 `Interaction` 顯示）：`邀請小人坐下` 或 `邀請小人睡覺`
  - `水平翻轉`（可勾選）
  - `大小` 子選單：`75%` / `100%（標準）` / `125%` / `150%`
  - `新增家具…`（開啟 `FurniturePickerWindow`）
  - `移除此家具`
- 在 `SetFurnitureDragEnabled(bool enabled)` 同步設定 `ContextMenuService.SetIsEnabled(this, enabled)`，確保關閉互動模式或進入避讓穿透時右鍵也會正常穿透。

#### [MODIFY] [PetWindow.DesktopActivities.cs](file:///c:/project/ark_pet/src/ArkPet/Desktop/PetWindow.DesktopActivities.cs)
- 新增 `internal bool HasFurnitureSleepAnimation => _player.CanSleep || _player.CanSit;`。
- 將 `TrySitAtFurniture` 泛化為 `TryRestAtFurniture(RoamingAction action, double restHeightDip, int baseY)`：
  - `action == RoamingAction.Sit`：使用 `RoamingAction.Sit`（需 `_player.CanSit`）。
  - `action == RoamingAction.Sleep`：優先使用 `RoamingAction.Sleep`（若造型無 `Sleep` 影格則回退 `Sit`），並以床面高度對齊腳底偏移，讓小人自然躺上床鋪休息。
  - 保留原有 `_beforeFurnitureSeat` 與 `_furnitureSeatOffset` 還原機制，確保起身、拖曳、換裝或移除家具時位置無殘留偏移。

#### [MODIFY] [App.Furniture.cs](file:///c:/project/ark_pet/src/ArkPet/App.Furniture.cs) & [App.xaml.cs](file:///c:/project/ark_pet/src/ArkPet/App.xaml.cs)
- **資料紀錄演進**：
  ```csharp
  internal sealed record DesktopFurniture(
      string FurnitureId,
      DesktopPosition Position,
      int ScalePercent = 100,
      bool Flipped = false,
      Guid InstanceId = default,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
      FurnitureKind? Kind = null);
  ```
- **操作 API**：
  - `AddFurniture(string furnitureId, string display, double x, double y, int scalePercent = 100)`（上限 20 件，自動分配 `Guid.NewGuid()` 作為 `InstanceId`）
  - `RemoveFurniture(DesktopFurniture item)` / `ClearAllFurniture()`
  - `ToggleFurnitureFlip(DesktopFurniture item)`
  - `SetFurnitureScale(DesktopFurniture item, int scalePercent)`
- **無閃爍差異更新（Reconcile）**：
  - `ConfigureFurniture()` 改為依 `InstanceId` 比對現有 `_furniture`：已存在的視窗直接原地更新翻轉／縮放／位置；僅為新增項目建立視窗、僅為移除項目釋放認領並關閉視窗。
  - 在 `App.UpdateSettings` 偵測到 `SizePercent` 改變時，同步調整已放置家具的尺寸。
- **分級互動邏輯**：
  - `Sit`（308 件）：點擊立即邀請最近可用小人坐下；自由模式下路過機率 `30%` 坐下休息 6–10 秒。
  - `Sleep`（48 件）：點擊立即邀請最近可用小人睡覺；自由模式下路過機率 `30%` 躺下休息 8–12 秒。
  - `React`（其餘地面／地毯家具）：自由模式路過以較低機率（`15%`）且較長冷卻（`25s`）靠近互動，避免同時擺放 10+ 件裝飾品時小人反覆停下觸發反應。
  - `None`（牆飾、壁燈、吊頂、吊燈、壁紙、地板）：純粹視覺擺飾，不自動認領小人。
- **單實例 `FurniturePickerWindow` 生命週期**：
  - 在 `App.xaml.cs` 新增 `_furnitureLibrary`（啟動時初始化）、`_furniturePicker` 與 `OpenFurniturePicker()`，於 `OnExit` 關閉視窗，且家具清單變動時同步呼叫 `_mainInterface?.RefreshFurnitureControls()` 與 `_furniturePicker?.RefreshPlacementState()`。

---

### 5. 全新兩層式家具選擇介面與既有入口重設計

#### [NEW] [FurniturePickerWindow.xaml](file:///c:/project/ark_pet/src/ArkPet/Desktop/FurniturePickerWindow.xaml) & [FurniturePickerWindow.xaml.cs](file:///c:/project/ark_pet/src/ArkPet/Desktop/FurniturePickerWindow.xaml.cs)

視覺語言完全對齊 [InterfaceTheme.xaml](file:///c:/project/ark_pet/src/ArkPet/Desktop/InterfaceTheme.xaml) 與 [WardrobeWindow.xaml](file:///c:/project/ark_pet/src/ArkPet/Wardrobe/WardrobeWindow.xaml)（深色羅德島石墨底 `#101820`、卡片 `#182530`、青綠重點色 `#9CEBD6`、2 DIP 鍵盤焦點框與完整 `AutomationProperties`）：

```text
┌ 選擇桌面家具 · ArkPet ───────────────────────────────────────────── × ┐
│ [Level 1：系列列表]                                  已放置 3／20 件  │
│ ┌ 🔍 搜尋系列或家具名稱（Ctrl+F）────────────────────────────── [×] ┐ │
│ [全部 142] [常駐 47] [活動 69] [幸運 16] [聯動 7] [初始 2] [散件 1]   │
│ 排序：[遊戲內順序 ▼]   [重設篩選]   顯示 142 個系列 · 2,920 件家具     │
│ （輸入搜尋字時顯示切換列：[按系列瀏覽 (N)] [直接顯示符合家具 (M)]）    │
├───────────────────────────────────────────────────────────────────────┤
│ ┌──────────────────┐ ┌──────────────────┐ ┌──────────────────┐        │
│ │  [226×169 封面]  │ │  [226×169 封面]  │ │  [226×169 封面]  │  ▲     │
│ │  [初始]  [12 件] │ │  [常駐]  [15 件] │ │  [活動]  [20 件] │  │ 虛  │
│ │ 貨運倉庫         │ │ 邊線/純色簡約家居│ │ 快捷連鎖披萨店   │  │ 擬  │
│ │ 各物流公司倉庫…  │ │ 薩米知名家居…    │ │ 深受龍門市民…    │  │ 化  │
│ │ 含 1 可坐 · 1 睡 │ │ 含 2 可坐 · 1 睡 │ │ 含 4 可坐        │  ▼     │
│ └──────────────────┘ └──────────────────┘ └──────────────────┘        │
└───────────────────────────────────────────────────────────────────────┘

點擊任一系列卡片 ──▶ 進入 Level 2（保留 Level 1 捲動位置）

┌ 選擇桌面家具 · ArkPet ───────────────────────────────────────────── × ┐
│ [← 返回系列列表]  [封面縮圖] 貨運倉庫 [初始]         已放置 3／20 件  │
│                              各物流公司倉庫的基礎佈置。                │
│ ┌ 🔍 在「貨運倉庫」內搜尋家具… ──────────────────────────────── [×] ┐ │
│ [全部 12] [可坐下 1] [可睡覺 1] [桌類 1] [櫃類 1] [裝飾 5] [牆飾 3]   │
├───────────────────────────────────────────────────────────────────────┤
│ ┌─────────────┐ ┌─────────────┐ ┌─────────────┐ ┌─────────────┐       │
│ │ [可坐]      │ │ [可睡]      │ │             │ │ [牆飾]      │  ▲    │
│ │  [去背圖]   │ │  [去背圖]   │ │  [去背圖]   │ │  [去背圖]   │  │ 虛 │
│ │ 紙箱小凳    │ │ 實用氣墊    │ │ 一個紙箱    │ │ 簽到表      │  │ 擬 │
│ │ 凳子 · 3×2  │ │ 臥類 · 10×6 │ │ 收納 · 3×3  │ │ 牆飾 · 4×1  │  ▼    │
│ └─────────────┘ └─────────────┘ └─────────────┘ └─────────────┘       │
├───────────────────────────────────────────────────────────────────────┤
│ [56×56 預覽] 紙箱小凳 [可坐下]   螢幕：[螢幕 1 ▼] 位置：[下方中央 ▼]  │
│ 用紙箱改製的凳子，坐上去就會吱呀作響。  大小：[100% ▼]  [ 放置到桌面 ] │
│ 狀態提示：已將「紙箱小凳」放置到螢幕 1，可在桌面自由拖曳調整位置。     │
└───────────────────────────────────────────────────────────────────────┘
```

- **兩層導覽與鍵盤體驗**：
  - Level 1 → 點擊任一系列進入 Level 2，記住 Level 1 的捲動偏移與焦點。
  - Level 2 → 點擊「← 返回系列列表」、按 `Alt+Left` 或 `Esc` 回到 Level 1（在 Level 1 按 `Esc` 關閉視窗）；`Ctrl+F` 聚焦目前層級搜尋框。
  - Level 2 中**單擊**卡片選取並於底部列顯示完整名稱、風味敘述、互動能力與放置控制；**雙擊**或按 `Enter` 立即放置。
- **智慧預設位置**：
  - 若使用者未手動切換位置，選取不同類型家具時自動建議合理落點：`CEILING`／`CEILINGLAMP` 預設「上方中央」，`WALL`／`POSTER`／`WALLPAPER` 預設「螢幕中央」，其餘地面／地毯家具預設「下方中央」（放置到桌面後皆可自由拖曳至任何角落）。
- **虛擬化高效捲動**：
  - 因「散件與紀念家具」單一系列即有 391 件、全域搜尋更可能命中上千件，採用**行分組虛擬化 `ListBox`**（`VirtualizingStackPanel.IsVirtualizing="True"`、`VirtualizationMode="Recycling"`、`ScrollUnit="Pixel"`，視窗縮放時動態依欄數重切行陣列），搭配可視容器觸發的非同步縮圖載入與取消權杖，確保開啟與捲動全程流暢。
- **無圖包提示**：
  - 若 `FurnitureLibrary.HasImagePack == false`，在頂部顯示溫和提示條（說明目前僅顯示內建 3 款圖檔，附「前往資源管理」按鈕開啟設定的資源管理頁）。

#### [MODIFY] [MainInterfaceWindow.xaml](file:///c:/project/ark_pet/src/ArkPet/Desktop/MainInterfaceWindow.xaml) & [MainInterfaceWindow.DesktopActivities.cs](file:///c:/project/ark_pet/src/ArkPet/Desktop/MainInterfaceWindow.DesktopActivities.cs)
- 重設計「桌面配置 → 桌面家具」卡片：
  - 移除舊版 3 個寫死的下拉選單（`FurnitureType`、`FurnitureScreen`、`FurnitureSide`）。
  - 頂部列：標題 `桌面家具` + 計數 `已放置 X／20 件` + 主按鈕 **`選擇並新增家具…`**（`UiPrimaryButton`，呼叫 `_app.OpenFurniturePicker()`）+ 次要危險按鈕 `全部移除`（放置數 > 0 時顯示）。
  - 已放置清單（`FurnitureList`）：每筆改為精緻卡片列，包含 **48×48 去背縮圖**、**家具名稱**、**所屬系列＋互動標籤＋螢幕與座標（含翻轉／縮放標示）**，以及右側快捷按鈕 **`翻轉`** 與 **`移除`**。
  - 空狀態提示：`尚未放置桌面家具。點擊「選擇並新增家具…」可瀏覽《明日方舟》全部 141 個主題系列與散件。`

#### [MODIFY] [TrayIcon.cs](file:///c:/project/ark_pet/src/ArkPet/Desktop/TrayIcon.cs)
- 在通知區右鍵選單的互動區段（緊鄰「丟出小點心」「逗貓棒追逐」）加入 **`桌面家具…`** 項目，直接呼叫 `_app.OpenFurniturePicker()`。

---

### 6. 文件更新

#### [MODIFY] [README.md](file:///c:/project/ark_pet/README.md) & [docs/architecture.md](file:///c:/project/ark_pet/docs/architecture.md)
- 更新 `README.md` 的「桌面家具」功能說明：涵蓋全系列選擇介面（先選系列再選家具）、20 件上限、坐下／睡覺互動、桌面家具右鍵翻轉／縮放／移除，以及從通知區與主介面開啟家具庫的方式。
- 在 `docs/architecture.md` 補充家具素材匯入指令（`python scripts/ImportFurnitureAssets.py`）與 `local-data/release-images/furniture/` 結構說明（比照傳送門素材章節）。

---

## Verification Plan

### Automated & Scripted Verification

1. **解包與素材完整性驗證**（執行 `scripts/ImportFurnitureAssets.py` 後驗證）：
   - 驗證 `src/ArkPet/Media/FurnitureCatalog.json` 精確包含 **142 個系列**（141 官方系列 + 1 散件系列）與 **2,920 件家具**，所有 ID 唯一且均對應有效的繁體中文名稱與系列 ID。
   - 驗證 `local-data/release-images/furniture/themes/` 具齊全部 141 張主題封面 PNG，`items/` 具齊全部 2,920 件家具所參照的 `iconId` PNG，無 0 位元組或損壞圖片。
   - 目視檢查腳本產出的 `preview-grid.png`（24 件多類型家具在深／淺棋盤格上的去背結果），確認純白馬桶、多腿椅、沙發、吊燈、壁紙等皆無背景殘留或內框破損。
2. **專案編譯驗證**：
   ```powershell
   dotnet build ArkPet.slnx -c Release
   ```
   確認無任何編譯錯誤或 nullable 警告新增。
3. **資料邏輯、遷移與效能程式化檢查**（擴充隔離驗證工具）：
   - 驗證舊版 `settings.json`（含 `kind: 0/1/2`）與舊版 `PersonalBackup` 匯入後可無縫遷移為 `furni_warehouse_boxes_02` / `furni_warehouse_chair_01` / `furni_prison_toilet_01`。
   - 驗證新格式 `DesktopFurniture`（含 `ScalePercent`、`Flipped`、`InstanceId`）在 0 件、1 件、20 件與超限（25 件截斷至 20 件）下的 `PetSettingsStore.Normalize` 與 `PersonalBackups` 匯出／驗證往返。
   - 驗證 `FurnitureCatalog` 搜尋（系列名、家具名、類型篩選）與尺寸計算對全 2,920 件資料皆回傳合理有限值（無 `NaN`、無溢位）。

先不要進行任何實機驗收, 測試期間也不要影響到畫面, 這個是公司電腦, 不要在屏幕上面顯示任何這個程序相關的產物
<!-- ### Manual Verification (Windows Desktop App)

執行 `dotnet run --project src/ArkPet/ArkPet.csproj -c Debug` 進行實機驗收：

1. **兩層選擇介面流程（Level 1 → Level 2）**：
   - 從「我的小人 → 桌面配置 → 選擇並新增家具…」及通知區「桌面家具…」皆能開啟 `FurniturePickerWindow`（單實例不重複開窗）。
   - Level 1 正常顯示 142 張系列封面卡，切換主題分類標籤（常駐／活動／幸運／聯動／初始／散件）與排序正常，捲動流暢不卡頓。
   - 搜尋列輸入系列關鍵字（如「咖啡」）與家具關鍵字（如「坐便器」、「沙發」），測試「按系列瀏覽」與「直接顯示符合家具」切換。
   - 點擊任一系列進入 Level 2，確認返回按鈕與 `Esc` 能回到 Level 1 並保留原本捲動位置。
   - 進入「散件與紀念家具」（391 件），測試快速捲動與類型篩選標籤（如「牆飾」、「可坐下」）的流暢度。
2. **放置、上限與互動**：
   - 連續放置多件不同類型家具（坐類椅子／坐便器、臥類床鋪、普通裝飾、牆飾、吊燈、壁紙磚），確認比例合理、背景透明無灰邊且維持在桌面小人後方圖層。
   - 驗證放置達 20 件時「放置到桌面」正確停用並顯示上限提示；移除後可繼續新增。
   - 點擊坐類家具確認附近小人走過來坐下；點擊臥類家具確認附近小人走過來睡覺（無睡姿時回退坐姿）。
   - 拖曳家具至新位置／跨螢幕，並透過**桌面家具右鍵選單**測試水平翻轉、切換大小（75%–150%）與移除；確認重啟程式後所有家具、位置、翻轉與縮放設定完整保留。
3. **高 DPI 與主介面同步**：
   - 確認「我的小人 → 桌面配置」中的已放置清單即時同步縮圖、名稱、座標、翻轉狀態與移除操作，且在 100%／125% DPI 下排版清晰無截斷。 -->
