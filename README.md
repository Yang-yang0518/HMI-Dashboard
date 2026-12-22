# 產線設備監控系統（MES / HMI Dashboard）

以 C# WPF 開發的產線監控模擬系統。從單機 HMI 人機介面出發，擴充為具備「工單、多機台、產量、良率、OEE」的 MES（製造執行系統）簡化版，模擬製造現場從派工、生產、異常警報到報表追溯的核心流程。

> 所有機台資料皆為程式模擬，未連接實體設備。

## 技術堆疊
- C# WPF（.NET 8）
- MaterialDesignInXamlToolkit（深色主題）
- LiveChartsCore.SkiaSharpView.WPF（即時折線圖）
- SQL Server + Microsoft.Data.SqlClient（全程使用參數化查詢）

## 功能說明

### 產線總覽（MES）
- **KPI 卡片**：今日產量、今日良率、OEE（簡化）、今日異常次數，每秒更新
- **多機台即時狀態**：4 台模擬機台，顯示狀態（運轉中／警告／異常／待機）、溫度、壓力與目前工單
- **工單管理**：建立工單、開始工單（自動指派閒置機台）、手動結束工單，列表即時顯示產量、目標、完成進度、良品與不良
- **自動完成**：產量達到目標數量時，工單自動變為「已完成」，機台回到待機
- **異常處理**：機台溫度超過上限或隨機發生故障時進入「異常」，暫停產出、寫入事件紀錄，約 10 秒後自動恢復
- **斷電重啟恢復**：重新啟動程式時，自動恢復「生產中」的工單、機台指派與已累積的產量
- **應用內 Toast 通知**＋ **Windows 系統警報通知**：警告與異常事件即時提示

### 單機 HMI
- 即時溫度／壓力數值與折線圖（每秒刷新）
- 三段狀態燈：正常（綠）／警告（黃）／異常（紅）
- 配方儲存：將溫度上限寫入資料庫，下次啟動自動載入

### 歷史查詢
- **警報事件**：日期範圍、機台、工單篩選，統計異常與警告筆數
- **生產紀錄**：依日期範圍、機台、工單查詢，顯示良品、不良、良率與整體統計
- **CSV 匯出**：檔名自動帶時間戳記，UTF-8（含 BOM），可直接用 Excel 開啟

### OEE 計算（簡化版）
```
OEE = 可用率 × 效能率 × 良率
可用率 = 機台運轉時間 ÷ 總監控時間
效能率 = 實際產出 ÷ 運轉時間的基準產能（每秒 4 件）
良率   = 良品 ÷ 總產量
```

## 系統架構
```mermaid
flowchart LR
    UI[MainWindow / HistoryWindow<br/>WPF 介面] --> SIM[ProductionSimulationService<br/>機台與產線模擬]
    UI --> REPO[HmiRepository<br/>資料存取]
    SIM --> REPO
    REPO --> DB[(SQL Server<br/>HMI)]
    CFG[appsettings.json] --> DBS[DatabaseService<br/>連線與資料表建立]
    DBS --> DB
    REPO --> DBS
```

| 元件 | 職責 |
|------|------|
| MainWindow | 產線總覽、單機 HMI、工單操作、KPI 與通知 |
| HistoryWindow | 警報事件與生產紀錄查詢、CSV 匯出 |
| ProductionSimulationService | 機台狀態、讀數、產出、異常與恢復、工單完成判斷 |
| HmiRepository | 所有資料庫讀寫（參數化 SQL） |
| DatabaseService | 讀取連線設定、啟動時自動建立或升級資料表 |
| DialogService | 統一的提示、確認與輸入對話框 |

## 資料庫結構
```mermaid
erDiagram
    WorkOrder ||--o{ ProductionRecord : "產出紀錄"
    WorkOrder ||--o{ EventLog : "發生事件"
    WorkOrder {
        nvarchar WorkOrderNo PK
        nvarchar Product
        int TargetQuantity
        nvarchar Status
        nvarchar MachineId
        datetime2 StartedAt
        datetime2 EndedAt
    }
    ProductionRecord {
        bigint Id PK
        nvarchar WorkOrderNo FK
        nvarchar MachineName
        int GoodQuantity
        int DefectQuantity
        datetime2 RecordedAt
    }
    EventLog {
        int Id PK
        nvarchar EventType
        float Value
        nvarchar MachineName
        nvarchar WorkOrderNo
        datetime2 OccurredAt
    }
    Recipe {
        int Id PK
        nvarchar MachineName
        float TempLimit
        float PressureLimit
        datetime2 SavedAt
    }
```

| 資料表 | 用途 |
|--------|------|
| WorkOrder | 工單（產品、目標數量、狀態、指派機台、起迄時間） |
| ProductionRecord | 產出紀錄（工單、機台、良品、不良、時間） |
| EventLog | 異常與警告事件（類型、溫度、機台、工單、時間） |
| Recipe | 機台配方設定（溫度上限、壓力上限） |

工單狀態：待開始 → 生產中 → 已完成（達標自動）／已結束（手動）。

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
3. 資料表會在程式啟動時自動建立或升級；也可手動執行 `Database/001_MES_Schema.sql`。
4. 用 Visual Studio 開啟 `HMI_Dashboard.sln` 並執行，或在專案資料夾執行 `dotnet run`。

**快速體驗**
1. 在「產線總覽」按「建立工單」，輸入工單號、產品與目標數量。
2. 選取「待開始」的工單按「開始選取」，觀察機台轉為運轉中、產量與進度條增加。
3. 切換到「單機 HMI」，把溫度上限調低（例如 70）並啟動模擬，產生警告與異常事件。
4. 開啟「歷史查詢」，查看警報事件與生產紀錄，並匯出 CSV。

## 模擬參數
可在 `ProductionSimulationService.cs` 頂部調整：

| 常數 | 預設 | 說明 |
|------|------|------|
| NominalUnitsPerSecond | 4 | 運轉中機台每秒產出件數 |
| DefectProbability | 4% | 單件不良機率 |
| SimulatedFaultProbabilityPerMachineSecond | 0.2% | 每台機台每秒隨機故障機率 |
| AlarmRecoverySeconds | 10 | 異常後自動恢復秒數 |
| ProductionRecordFlushIntervalSeconds | 5 | 產量批次寫入資料庫的間隔 |

## 設計重點
- **批次寫入**：產量先累積在記憶體，每 5 秒批次寫入，並在工單結束與程式關閉時補寫，避免每秒寫入資料庫。
- **狀態恢復**：工單狀態與機台指派存在資料庫，重啟後能接續生產，模擬工控設備斷電重啟。
- **錯誤處理**：資料庫連線失敗時不會閃退，畫面顯示離線提示，例外詳情寫入 `error.log`。
- **安全性**：所有 SQL 皆為參數化查詢，連線字串放在設定檔而非程式碼。
- **關注點分離**：模擬邏輯、資料存取與畫面分開，便於測試與擴充。

## 專案結構
```
HMI-Dashboard/
├─ Database/
│  └─ 001_MES_Schema.sql        資料表建立與升級腳本
├─ HMI_Dashboard/
│  ├─ MainWindow.xaml(.cs)      產線總覽與單機 HMI
│  ├─ HistoryWindow.xaml(.cs)   歷史查詢
│  ├─ ProductionSimulationService.cs
│  ├─ HmiRepository.cs
│  ├─ DatabaseService.cs
│  ├─ DialogService.cs
│  ├─ Models.cs
│  ├─ Resources/                主題與 Toast 樣式
│  └─ appsettings.json
└─ HMI_Dashboard.sln
```





### 單機 HMI（初版畫面）
<img width="1107" height="745" alt="HMI 實作" src="https://github.com/user-attachments/assets/07754ade-6c6e-48a4-bfd2-3a6987c107dc" />
<img width="971" height="526" alt="HMI歷史查詢" src="https://github.com/user-attachments/assets/f427b695-86df-403d-b184-69d8f92b25dc" />
<img width="967" height="607" alt="HMI 匯出CSV" src="https://github.com/user-attachments/assets/fa875f46-7491-4043-82b8-f3591dad9bbd" />
<img width="1733" height="852" alt="HMI 異常系統通知" src="https://github.com/user-attachments/assets/392cdc9e-f4aa-4f9d-a093-0155a69ac289" />


## 畫面截圖

### 產線總覽：工單運轉中
機台 A 運轉中並指派工單，KPI 卡片、工單進度條與良品／不良數即時更新。
<img src="docs/images/01-overview-running.png" alt="產線總覽" width="900" />

### 建立工單
<img src="docs/images/02-create-work-order.png" alt="建立工單" width="420" />

### 單機 HMI 與異常通知
溫度折線圖、狀態燈與事件記錄，警告與異常會在右上角跳出 Toast 通知。
<img src="docs/images/03-single-hmi-toast.png" alt="單機 HMI 與 Toast 通知" width="900" />

### 歷史查詢：警報事件
<img src="docs/images/04-history-alarm.png" alt="歷史查詢 警報事件" width="900" />

### 歷史查詢：生產紀錄
依工單、機台與日期查詢，並統計總良品、總不良與整體良率。
<img src="docs/images/05-history-production.png" alt="歷史查詢 生產紀錄" width="900" />

### CSV 匯出
<img src="docs/images/06-csv-export.png" alt="CSV 匯出完成" width="900" />

匯出的 CSV 以 Excel 開啟，中文顯示正常：
<img src="docs/images/07-csv-excel.png" alt="CSV 以 Excel 開啟" width="520" />
