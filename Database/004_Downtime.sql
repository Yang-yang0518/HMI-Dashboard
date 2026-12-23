/* Additive downtime migration. Run after 003. */
IF OBJECT_ID('dbo.DowntimeReason','U') IS NULL
    CREATE TABLE dbo.DowntimeReason (
        ReasonCode nvarchar(20) NOT NULL PRIMARY KEY,
        ReasonName nvarchar(50) NOT NULL,
        Category nvarchar(20) NOT NULL,
        IsActive bit NOT NULL DEFAULT 1);
GO
IF OBJECT_ID('dbo.DowntimeRecord','U') IS NULL
    CREATE TABLE dbo.DowntimeRecord (
        Id bigint IDENTITY PRIMARY KEY,
        MachineId nvarchar(20) NOT NULL REFERENCES dbo.Machine(MachineId),
        WorkOrderNo nvarchar(30) NULL REFERENCES dbo.WorkOrder(WorkOrderNo),
        ReasonCode nvarchar(20) NOT NULL REFERENCES dbo.DowntimeReason(ReasonCode),
        StartedAt datetime2 NOT NULL,
        EndedAt datetime2 NULL,
        DurationSeconds int NULL,
        Source nvarchar(20) NOT NULL,
        Note nvarchar(200) NULL);
GO
IF NOT EXISTS (SELECT 1 FROM dbo.DowntimeReason)
    INSERT dbo.DowntimeReason(ReasonCode,ReasonName,Category,IsActive) VALUES
    (N'DT01',N'換線換模',N'計畫停機',1),(N'DT02',N'設備保養',N'計畫停機',1),
    (N'DT03',N'待料',N'非計畫停機',1),(N'DT04',N'設備故障',N'非計畫停機',1),
    (N'DT05',N'品質異常',N'非計畫停機',1),(N'DT06',N'其他',N'非計畫停機',1);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.DowntimeRecord') AND name=N'UX_DowntimeRecord_OpenMachine')
    CREATE UNIQUE INDEX UX_DowntimeRecord_OpenMachine ON dbo.DowntimeRecord(MachineId) WHERE EndedAt IS NULL;
