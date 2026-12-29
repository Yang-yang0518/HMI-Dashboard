# 產線設備監控系統（MES / HMI Dashboard）

以 C# WPF 開發的產線監控模擬系統。從單機 HMI 人機介面出發，逐步擴充為 MES（製造執行系統）簡化版，涵蓋「基本資料、製程路線與進出站、工單派工、多機台監控、在製品（WIP）、批號追溯、停機管理、OEE 稼動分析、歷史查詢與報表」，模擬製造現場從派工、過站生產、異常警報、品質追溯到績效分析的核心流程。

> 所有機台資料皆為程式模擬，未連接實體設備。

## 技術堆疊
- C# WPF（.NET 8）
- MaterialDesignInXamlToolkit（深色主題）
- LiveChartsCore.SkiaSharpView.WPF（即時折線圖、OEE 趨勢圖）
- SQL Server + Microsoft.Data.SqlClient（全程使用參數化查詢）

## 功能說明

### 基本資料管理
- 六個主檔：**產品、機台、站點、製程路線、不良原因、停機原因**，主檔皆可新增、編輯、停用／啟用（不提供實體刪除，保留歷史資料完整）
- 即時搜尋（代碼或名稱）、可切換是否顯示已停用資料
- 驗證：代碼必填、不可重複、建立後不可修改；生產中的機台不可停用
- 機台可指定所屬站點；**製程路線**以產品為單位，設定依序經過的站點（例如 加工 → 檢驗 → 包裝），有生產中工單的產品不可修改路線
- 機台由主檔載入，新增或停用後產線總覽即時反映，不需重啟程式

### 產線總覽（MES）
- **KPI 卡片**：今日產量、今日良率、OEE（各機台依計畫生產時間加權）、今日異常次數，每秒更新
- **多機台即時狀態**：顯示狀態（運轉中／警告／異常／待機／停機）、溫度、壓力、目前工單與各機台今日 OEE
- **工單管理**：以下拉選單選擇產品建立工單，開始工單時可選擇指派機台（或自動指派第一台閒置機台），列表即時顯示產量、目標、完成進度、良品與不良
- **自動完成**：產量達到目標數量時，工單自動變為「已完成」，機台回到待機
- **異常處理**：機台溫度超過上限或隨機發生故障時進入「異常」，暫停產出、寫入事件紀錄，約 10 秒後自動恢復
- **斷電重啟恢復**：重新啟動程式時，自動恢復「生產中」的工單、機台指派、批號、停機狀態與已累積的產量
- **應用內 Toast 通知**＋ **Windows 系統警報通知**：警告與異常事件即時提示

### 製程路線與進出站（Track-In / Track-Out）
- **以批號為單位過站**：每個批號依產品的製程路線，依序經過各站點；每次過站都會建立進站（Track-In）與出站（Track-Out）紀錄
- 預設資料：站點為 加工、檢驗、包裝；機台 M01、M02 屬於加工站、M03 屬於檢驗站、M04 屬於包裝站；產品 P001、P002 設有「加工 → 檢驗 → 包裝」路線
- **先進先出派工**：各站點的機台依批號到站順序（FIFO）領取待進站批號；一台機台同時只處理一個批號，停機、異常中的機台不會進站
- **數量守恆**：下一站的投入數量等於上一站的良品數量，不良品不會往下流；各站的不良依原因記錄，並標註發生站點
- **相容舊流程**：沒有設定路線的產品維持原本的單站生產（開始工單時指派機台）
- **中斷與恢復**：程式關閉或工單被手動結束時，加工中的進站紀錄會標記為「中斷」，批號回到待進站；重啟後自動接續

### 在製品（WIP）看板與 Hold／Release
- **站點看板**：每個站點顯示機台運轉數／總數、待進站批數、加工中批數與在製品件數
- **在製品清單**：列出批號、工單、目前站點、站點狀態（待進站／加工中／已完成）、數量與 Hold 狀態，可依站點篩選
- **Hold／Release**：品管可將批號「Hold」並填寫原因，被 Hold 的批號不會進入下一站；Release 後恢復派工
- 批號追溯新增「**進出站履歷**」：每個批號在各站點的機台、進出站時間、加工時間、投入、良品與不良，可匯出 CSV
- 機台卡片顯示所屬站點與目前加工的批號，工單列表顯示目前站點

### 批號與品質追溯
- 工單開始時自動建立批號（格式 `LOT-yyMMdd-001`），每批預設 50 件，滿批自動結案並開下一批，最後一批可小於 50
- 不良品依原因代碼記錄（外觀瑕疵、尺寸不良、功能異常等），同批號同原因自動合併
- **批號追溯查詢**：輸入批號或工單號，查看批號清單、摘要、不良原因分布、期間警報與警告、產量紀錄與進出站履歷
- 工單列表可一鍵「查看批號」，直接跳到該工單的追溯結果
- 追溯結果可匯出 CSV

### 停機管理與 OEE 稼動分析
- **自動停機紀錄**：機台因溫度超限或故障進入異常時，自動建立「設備故障」停機紀錄，恢復後記錄結束時間與持續秒數
- **手動停機／復機**：機台卡片可選擇停機原因與備註，停機期間暫停產出，工單維持生產中
- **每台機台 OEE**：資料取自資料庫的工單期間、停機紀錄與產量紀錄，重啟程式後數字延續
- **稼動分析**：機台摘要（計畫生產時間、運轉時間、計畫與非計畫停機、可用率、效能率、良率、OEE）、停機明細、停機原因統計（次數、時間、占比）、OEE 日趨勢折線圖，可匯出 CSV

### 單機 HMI
- 即時溫度／壓力數值與折線圖（每秒刷新）
- 三段狀態燈：正常（綠）／警告（黃）／異常（紅）
- 只在進入警告或異常時寫入事件與通知，持續同一狀態不重複記錄
- 緩衝區間避免在門檻附近反覆切換：達「上限」進入異常，低於「上限 − 3」才解除；達「上限 − 10」進入警告，低於「上限 − 13」才恢復正常
- 溫度與壓力以前一秒數值為基礎小幅變動；警報溫度以一位小數顯示與匯出
- 配方儲存：將溫度上限寫入資料庫，下次啟動自動載入

### 歷史查詢
- **警報事件**：日期範圍、機台、工單篩選，統計異常與警告筆數
- **生產紀錄**：日期範圍、機台、工單、批號篩選，顯示良品、不良、良率與整體統計
- **批號追溯**、**稼動分析**：見上方說明
- **CSV 匯出**：檔名自動帶時間戳記，UTF-8（含 BOM），可直接用 Excel 開啟

### OEE 計算
```
有效工單期間 = 工單期間與 AppSession 執行區間的交集
計畫生產時間 = 有效工單期間 − 交集內的計畫停機時間
可用率 = 運轉時間 ÷ 計畫生產時間
效能率 = 實際產出 ÷ （運轉時間 × 基準產能，每秒 4 件）
良率   = 良品 ÷ 總產量
OEE    = 可用率 × 效能率 × 良率
全線 OEE = 各機台 OEE 依計畫生產時間加權平均
```
運轉時間為有效工單期間扣除所有停機時間。程式每 5 秒更新工作階段的 LastSeenAt，正常關閉時再更新一次，異常中止時以最後更新時間為準。第一筆 AppSession 開始前的舊資料維持原算法。重疊的工單、工作階段與停機區間會先合併再計算，避免重複計時。

## 系統架構
```mermaid
flowchart LR
    UI[MainWindow / HistoryWindow / WipWindow<br/>WPF 介面] --> SIM[ProductionSimulationService<br/>機台、批號、停機模擬]
    UI --> REPO[HmiRepository<br/>資料存取]
    SIM --> REPO
    REPO --> DB[(SQL Server<br/>HMI)]
    CFG[appsettings.json] --> DBS[DatabaseService<br/>連線與資料表升級]
    DBS --> DB
    REPO --> DBS
```

| 元件 | 職責 |
|------|------|
| MainWindow | 產線總覽、單機 HMI、基本資料、工單與停機操作、KPI 與通知 |
| HistoryWindow | 警報事件、生產紀錄、批號追溯、稼動分析與 CSV 匯出 |
| MasterDataView / DataEntryWindows | 基本資料的列表、搜尋、新增與編輯視窗 |
| RouteEditorView | 製程路線編輯（依序設定產品經過的站點） |
| WipView / WipWindow | 在製品看板、站點篩選、Hold／Release |
| ProductionSimulationService | 機台狀態、讀數、產出、異常與恢復、批號與不良原因、停機、進出站派工、工單完成判斷 |
| HmiRepository（partial：Lots、Downtime、Oee、Routing） | 所有資料庫讀寫（參數化 SQL）、批號、停機、OEE 與進出站、WIP 查詢 |
| DatabaseService | 讀取連線設定、啟動時自動建立或升級資料表（可重複執行） |
| DialogService | 統一的提示、確認與輸入對話框 |

## 資料庫結構
```mermaid
erDiagram
    Product ||--o{ WorkOrder : "產品"
    WorkOrder ||--o{ Lot : "分批"
    WorkOrder ||--o{ ProductionRecord : "產出"
    Lot ||--o{ ProductionRecord : "批號產出"
    Lot ||--o{ DefectRecord : "不良明細"
    Lot ||--o{ EventLog : "批號事件"
    DefectReason ||--o{ DefectRecord : "原因"
    Station ||--o{ Machine : "所屬機台"
    Product ||--o{ RouteStep : "製程路線"
    Station ||--o{ RouteStep : "站點"
    Lot ||--o{ TrackRecord : "進出站"
    Machine ||--o{ TrackRecord : "加工機台"
    Station ||--o{ TrackRecord : "站點"
    Machine ||--o{ DowntimeRecord : "停機"
    DowntimeReason ||--o{ DowntimeRecord : "原因"
    WorkOrder ||--o{ DowntimeRecord : "發生於"
    Product {
        nvarchar ProductCode PK
        nvarchar ProductName
        bit IsActive
    }
    Machine {
        nvarchar MachineId PK
        nvarchar MachineName
        nvarchar LineName
        nvarchar StationCode FK
        bit IsActive
    }
    Station {
        nvarchar StationCode PK
        nvarchar StationName
        int SortOrder
        bit IsActive
    }
    RouteStep {
        nvarchar ProductCode PK
        int Seq PK
        nvarchar StationCode FK
    }
    TrackRecord {
        bigint Id PK
        nvarchar LotNo FK
        nvarchar WorkOrderNo FK
        int Seq
        nvarchar StationCode FK
        nvarchar MachineId FK
        datetime2 TrackInAt
        datetime2 TrackOutAt
        int InQty
        int GoodQty
        int DefectQty
        bit Interrupted
    }
    WorkOrder {
        nvarchar WorkOrderNo PK
        nvarchar ProductCode FK
        int TargetQuantity
        nvarchar Status
        nvarchar MachineId
        datetime2 StartedAt
        datetime2 EndedAt
    }
    Lot {
        nvarchar LotNo PK
        nvarchar WorkOrderNo FK
        int PlannedQuantity
        int GoodQuantity
        int DefectQuantity
        nvarchar Status
        int CurrentSeq
        nvarchar CurrentStationCode FK
        nvarchar StationState
        bit IsHold
        nvarchar HoldReason
    }
    ProductionRecord {
        bigint Id PK
        nvarchar WorkOrderNo FK
        nvarchar LotNo FK
        int GoodQuantity
        int DefectQuantity
        datetime2 RecordedAt
    }
    DefectReason {
        nvarchar ReasonCode PK
        nvarchar ReasonName
    }
    DefectRecord {
        bigint Id PK
        nvarchar LotNo FK
        nvarchar ReasonCode FK
        int Quantity
    }
    DowntimeReason {
        nvarchar ReasonCode PK
        nvarchar ReasonName
        nvarchar Category
    }
    DowntimeRecord {
        bigint Id PK
        nvarchar MachineId FK
        nvarchar ReasonCode FK
        datetime2 StartedAt
        datetime2 EndedAt
        nvarchar Source
    }
    EventLog {
        int Id PK
        nvarchar EventType
        float Value
        nvarchar MachineName
        nvarchar LotNo FK
        datetime2 OccurredAt
    }
    Recipe {
        int Id PK
        nvarchar MachineName
        float TempLimit
        float PressureLimit
    }
    AppSession {
        bigint Id PK
        datetime2 StartedAt
        datetime2 LastSeenAt
    }
```

| 資料表 | 用途 |
|--------|------|
| Product / Machine / Station / DefectReason / DowntimeReason | 基本資料主檔（支援停用，不實體刪除） |
| RouteStep | 製程路線（產品、順序、站點） |
| TrackRecord | 進出站履歷（批號、站點、機台、進出站時間、投入、良品、不良、是否中斷） |
| WorkOrder | 工單（產品、目標數量、狀態、指派機台、起迄時間） |
| Lot | 批號（工單分批、批次數量、良品、不良、狀態、目前站點、站點狀態、Hold） |
| ProductionRecord | 產出紀錄（工單、批號、機台、站點、良品、不良、時間） |
| DefectRecord | 不良明細（批號、站點、不良原因、數量） |
| DowntimeRecord | 停機紀錄（機台、原因、起迄時間、持續秒數、來源：系統自動／手動） |
| EventLog | 異常與警告事件（類型、溫度、機台、工單、批號、時間） |
| Recipe | 機台配方設定（溫度上限、壓力上限） |
| AppSession | 程式執行區間與最後回報時間 |
| SchemaMigration | 一次性資料轉換的執行標記 |

工單狀態：待開始 → 生產中 → 已完成（達標自動）／已結束（手動）。
批號站點狀態：待進站 → 加工中 → （下一站）待進站 … → 已完成；任何時點可被 Hold。

## 如何執行
**環境需求**：Windows、.NET 8 SDK、SQL Server（Express 即可）、Visual Studio 2022。

1. 在 SQL Server 建立空的資料庫 `HMI`。
2. 修改 `HMI_Dashboard/appsettings.json` 的連線字串，改成你自己的 SQL Server 實例：
   ```json
   {
     "ConnectionStrings": {
       "HMI": "Server=.;Database=HMI;Trusted_Connection=True;TrustServerCertificate=True;"
     }
   }
   ```
3. 資料表與預設資料會在程式啟動時自動建立或升級（可重複執行、舊資料不會遺失）；也可依序手動執行 `Database/001` 到 `006` 的 SQL 腳本（兩個 `005` 先執行 `005_AppSession.sql`）。`001` 建立工單與產出等資料表，`002` 升級主檔，`003` 加入批號追溯，`004` 加入停機紀錄，`005_AppSession` 建立程式工作階段表，`005_Routing` 加入站點、製程路線與進出站，`006` 加入進站中斷標記。
4. 用 Visual Studio 開啟 `HMI_Dashboard.sln` 並執行，或在專案資料夾執行 `dotnet run`。

**快速體驗**
1. 在「基本資料」確認產品、機台、站點與製程路線（P001、P002 已設定 加工 → 檢驗 → 包裝），需要時新增或停用。
2. 在「產線總覽」按「建立工單」，選擇產品並輸入目標數量（例如 120）。
3. 選取「待開始」的工單按「開始選取」。**有路線的產品（P001、P002）**會依路線自動派工，批號依序過站；**沒有路線的產品**則選擇要使用的機台（或交給系統自動指派）。觀察機台運轉、產量與進度條增加，並依序產生 3 個批號（50、50、20）。
4. 按標題列的「在製品／站點」開啟 WIP 看板，觀察批號在各站點的待進站與加工中數量；選取批號按「Hold」並輸入原因，確認該批號停止流向下一站，再按「Release」恢復。
5. 在機台卡片按「停機」選擇原因，過一會再「復機」。
6. 開啟「歷史查詢」：在「批號追溯」輸入工單號查看不良原因分布與「進出站履歷」；在「稼動分析」查看 OEE、停機明細與趨勢；並匯出 CSV。
7. 切換到「單機 HMI」，把溫度上限調低（例如 70）並啟動模擬，產生警告與異常事件。

## 模擬參數
可在 `ProductionSimulationService.cs` 頂部調整：

| 常數 | 預設 | 說明 |
|------|------|------|
| NominalUnitsPerSecond | 4 | 運轉中機台每秒產出件數（也是 OEE 的基準產能） |
| LotSize | 50 | 每個批號的件數 |
| DefectProbability | 4% | 單件不良機率 |
| SimulatedFaultProbabilityPerMachineSecond | 0.2% | 每台機台每秒隨機故障機率 |
| AlarmRecoverySeconds | 10 | 異常後自動恢復秒數 |
| ProductionRecordFlushIntervalSeconds | 5 | 產量批次寫入資料庫的間隔 |

## 設計重點
- **批次寫入**：產量先累積在記憶體，每 5 秒批次寫入，並在工單結束與程式關閉時補寫，避免每秒寫入資料庫。
- **狀態恢復**：工單、批號、停機狀態都存在資料庫，重啟後能接續生產，模擬工控設備斷電重啟。
- **以資料庫紀錄計算 OEE**：不依賴記憶體計數，歷史區間也能重算；區間先合併再計算，避免重複計時。
- **可重複執行的資料庫升級**：資料表、欄位、預設資料與舊資料轉換皆為「只增不減」，舊資料庫啟動時自動升級，並以 SchemaMigration 標記避免重複轉換。
- **以批號為單位的過站模型**：進站時以交易鎖定批號與機台，並以唯一索引確保「一個批號、一台機台同時只有一筆未出站紀錄」，避免重複進站；站間依 FIFO 派工、數量守恆。
- **主檔停用而非刪除**：保留歷史資料的完整與可追溯。
- **歷史資料的名稱快照**：產量與事件紀錄保存當時的機台名稱，機台改名後舊紀錄不被改寫；代價是跨名稱的彙整需要以代碼對應。
- **錯誤處理**：資料庫連線失敗時不會閃退，畫面顯示離線提示，例外詳情寫入 `error.log`。
- **安全性**：所有 SQL 皆為參數化查詢，連線字串放在設定檔而非程式碼。
- **關注點分離**：模擬邏輯、資料存取與畫面分開，便於測試與擴充。

## 專案結構
```
HMI-Dashboard/
├─ Database/
│  ├─ 001_MES_Schema.sql        工單與產出紀錄
│  ├─ 002_MasterData.sql        基本資料主檔與舊資料轉換
│  ├─ 003_LotTrace.sql          批號、不良明細與追溯欄位
│  ├─ 004_Downtime.sql          停機原因與停機紀錄
│  ├─ 005_AppSession.sql        程式工作階段
│  ├─ 005_Routing.sql           站點、製程路線、進出站與 Hold
│  └─ 006_RoutingDispatch.sql   進站中斷標記
├─ HMI_Dashboard/
│  ├─ MainWindow.xaml(.cs)      產線總覽、單機 HMI、基本資料
│  ├─ HistoryWindow.xaml(.cs)   歷史查詢（警報、生產、批號追溯）
│  ├─ HistoryWindow.Oee.cs      稼動分析
│  ├─ MasterDataView.cs / DataEntryWindows.cs
│  ├─ RouteEditorView.cs        製程路線編輯
│  ├─ WipView.cs / WipWindow.cs 在製品看板與 Hold／Release
│  ├─ ProductionSimulationService.cs
│  ├─ HmiRepository.cs / .Lots.cs / .Downtime.cs / .Oee.cs / .Routing.cs
│  ├─ DatabaseService.cs
│  ├─ DialogService.cs
│  ├─ Models.cs
│  ├─ Resources/                主題與 Toast 樣式
│  └─ appsettings.json
└─ HMI_Dashboard.sln
```

## 畫面截圖

### 產線總覽
KPI 卡片（今日產量、良率、OEE、異常次數）、四台機台的即時狀態與今日 OEE，以及工單列表（含指派機台、產量、完成進度、良品與不良）。

<img src="docs/images/01-overview-running.png" alt="產線總覽" width="900" />

### 多機台狀態與停機
每台機台顯示狀態、溫度、壓力、目前工單與今日 OEE，並提供停機與復機操作；停機中的機台顯示停機原因。

<img src="docs/images/14-machine-cards.png" alt="機台卡片" width="900" />

運轉中的機台卡片：

<img src="docs/images/15-machine-running.png" alt="運轉中的機台卡片" width="320" />

### 建立工單與指派機台
以主檔選擇產品建立工單；開始工單時可選擇要使用的機台（只列出可用的待機機台），或交給系統自動指派。

<img src="docs/images/02-create-work-order.png" alt="建立工單" width="900" />

<img src="docs/images/13-assign-machine.png" alt="指派機台" width="900" />

### 手動停機
選擇停機原因並填寫備註，停機期間機台暫停產出，並計入稼動分析。

<img src="docs/images/12-downtime-dialog.png" alt="手動停機" width="520" />

### 基本資料管理
產品、機台、站點、製程路線、不良原因、停機原因主檔，支援搜尋、新增、編輯與停用。

<img src="docs/images/10-master-data.png" alt="基本資料管理" width="900" />

### 在製品（WIP）看板
各站點顯示機台運轉數、待進站與加工中批數、在製品件數，下方列出每個批號的目前站點與狀態，可依站點篩選。

<img src="docs/images/17-wip-board.png" alt="在製品看板" width="900" />

### Hold／Release
品管可對批號填寫原因並 Hold，被 Hold 的批號不會進入下一站，Release 後恢復流動。

<img src="docs/images/18-wip-hold.png" alt="批號 Hold" width="900" />

### 批號追溯
依批號或工單查詢，查看批號摘要、不良原因分布、期間警報與產量紀錄。

<img src="docs/images/08-lot-trace.png" alt="批號追溯" width="900" />

追溯結果匯出 CSV，以 Excel 開啟：

<img src="docs/images/09-lot-trace-csv.png" alt="批號追溯 CSV" width="700" />

進出站履歷（CSV）：每批號在各站點的機台、進出站時間、加工時間與投入／良品／不良，數量逐站守恆：

<img src="docs/images/19-track-history-csv.png" alt="進出站履歷 CSV" width="800" />

### 稼動分析
各機台計畫生產時間、運轉時間、停機時間、可用率、效能率、良率與 OEE，搭配 OEE 日趨勢圖與停機明細。

<img src="docs/images/11-oee-analysis.png" alt="稼動分析" width="900" />

### 單機 HMI 與異常通知
溫度折線圖、狀態燈與事件記錄，警告與異常會在右上角跳出 Toast 通知。

<img src="docs/images/03-single-hmi-toast.png" alt="單機 HMI 與 Toast 通知" width="900" />

同時推送 Windows 系統警報通知：

<img src="docs/images/16-windows-notification.png" alt="Windows 系統警報通知" width="380" />

### 歷史查詢：警報事件
依日期範圍、機台、工單篩選，列出事件類型、溫度數值、發生時間、機台、工單與批號。

<img src="docs/images/04-history-alarm.png" alt="歷史查詢 警報事件" width="900" />

### 歷史查詢：生產紀錄
依日期範圍、機台、工單與批號查詢，並統計總良品、總不良與整體良率。

<img src="docs/images/05-history-production.png" alt="歷史查詢 生產紀錄" width="900" />

### CSV 匯出
匯出的生產紀錄 CSV 以 Excel 開啟，中文顯示正常，並包含批號欄位：

<img src="docs/images/07-csv-excel.png" alt="CSV 以 Excel 開啟" width="700" />
