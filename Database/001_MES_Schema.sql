/* Run against the HMI database. The WPF application also runs these guarded
   table/column checks at startup through DatabaseService.EnsureSchema(). */
IF OBJECT_ID('dbo.WorkOrder','U') IS NULL
BEGIN
    CREATE TABLE dbo.WorkOrder (
        WorkOrderNo nvarchar(30) NOT NULL CONSTRAINT PK_WorkOrder PRIMARY KEY,
        Product nvarchar(100) NOT NULL,
        TargetQuantity int NOT NULL CHECK (TargetQuantity > 0),
        Status nvarchar(20) NOT NULL CONSTRAINT DF_WorkOrder_Status DEFAULT N'待開始',
        MachineId nvarchar(20) NULL,
        StartedAt datetime2 NULL,
        EndedAt datetime2 NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_WorkOrder_CreatedAt DEFAULT SYSDATETIME()
    );
END;
GO

/* Additive migration for installations that already have WorkOrder rows. */
IF COL_LENGTH('dbo.WorkOrder','MachineId') IS NULL
    ALTER TABLE dbo.WorkOrder ADD MachineId nvarchar(20) NULL;
GO

IF OBJECT_ID('dbo.ProductionRecord','U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductionRecord (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProductionRecord PRIMARY KEY,
        WorkOrderNo nvarchar(30) NOT NULL,
        MachineName nvarchar(50) NOT NULL,
        GoodQuantity int NOT NULL CHECK (GoodQuantity >= 0),
        DefectQuantity int NOT NULL CHECK (DefectQuantity >= 0),
        RecordedAt datetime2 NOT NULL CONSTRAINT DF_ProductionRecord_RecordedAt DEFAULT SYSDATETIME(),
        CONSTRAINT FK_ProductionRecord_WorkOrder FOREIGN KEY (WorkOrderNo) REFERENCES dbo.WorkOrder(WorkOrderNo)
    );
    CREATE INDEX IX_ProductionRecord_WorkOrderTime ON dbo.ProductionRecord(WorkOrderNo, RecordedAt);
END;
GO

/* Minimal legacy tables let a fresh HMI database start without a separate setup. */
IF OBJECT_ID('dbo.Recipe','U') IS NULL
    CREATE TABLE dbo.Recipe (Id int IDENTITY PRIMARY KEY, MachineName nvarchar(50) NOT NULL, TempLimit float NOT NULL, PressureLimit float NOT NULL, SavedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF OBJECT_ID('dbo.EventLog','U') IS NULL
    CREATE TABLE dbo.EventLog (Id int IDENTITY PRIMARY KEY, EventType nvarchar(30) NOT NULL, Value float NOT NULL, OccurredAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF COL_LENGTH('dbo.EventLog','MachineName') IS NULL ALTER TABLE dbo.EventLog ADD MachineName nvarchar(50) NULL;
IF COL_LENGTH('dbo.EventLog','WorkOrderNo') IS NULL ALTER TABLE dbo.EventLog ADD WorkOrderNo nvarchar(30) NULL;
GO
