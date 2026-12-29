/* Run after 002. The migration marker prevents newly created orders from receiving legacy lots. */
IF OBJECT_ID('dbo.SchemaMigration','U') IS NULL
    CREATE TABLE dbo.SchemaMigration (Version nvarchar(50) NOT NULL PRIMARY KEY, AppliedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF OBJECT_ID('dbo.Lot','U') IS NULL
    CREATE TABLE dbo.Lot (
        LotNo nvarchar(30) NOT NULL PRIMARY KEY,
        WorkOrderNo nvarchar(30) NOT NULL REFERENCES dbo.WorkOrder(WorkOrderNo),
        MachineId nvarchar(20) NULL,
        PlannedQuantity int NOT NULL,
        GoodQuantity int NOT NULL DEFAULT 0,
        DefectQuantity int NOT NULL DEFAULT 0,
        Status nvarchar(20) NOT NULL,
        StartedAt datetime2 NOT NULL,
        EndedAt datetime2 NULL);
IF OBJECT_ID('dbo.DefectRecord','U') IS NULL
    CREATE TABLE dbo.DefectRecord (
        Id bigint IDENTITY PRIMARY KEY,
        LotNo nvarchar(30) NOT NULL REFERENCES dbo.Lot(LotNo),
        WorkOrderNo nvarchar(30) NOT NULL,
        MachineName nvarchar(50) NOT NULL,
        ReasonCode nvarchar(20) NOT NULL REFERENCES dbo.DefectReason(ReasonCode),
        Quantity int NOT NULL,
        RecordedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.DefectRecord') AND name IN (N'UX_DefectRecord_LotReason',N'UX_DefectRecord_LotReasonStation'))
    CREATE UNIQUE INDEX UX_DefectRecord_LotReason ON dbo.DefectRecord(LotNo,ReasonCode);
IF COL_LENGTH('dbo.ProductionRecord','LotNo') IS NULL
    ALTER TABLE dbo.ProductionRecord ADD LotNo nvarchar(30) NULL;
IF COL_LENGTH('dbo.EventLog','LotNo') IS NULL
    ALTER TABLE dbo.EventLog ADD LotNo nvarchar(30) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigration WHERE Version=N'003_LotTrace')
BEGIN
    INSERT dbo.Lot(LotNo,WorkOrderNo,MachineId,PlannedQuantity,GoodQuantity,DefectQuantity,Status,StartedAt,EndedAt)
    SELECT CASE WHEN LEN(w.WorkOrderNo)<=19 THEN N'LOT-LEGACY-'+w.WorkOrderNo
                ELSE N'LOT-LEGACY-'+LEFT(CONVERT(varchar(64),HASHBYTES('SHA2_256',w.WorkOrderNo),2),19) END,
           w.WorkOrderNo, COALESCE(w.MachineId,m.MachineId), w.TargetQuantity,
           COALESCE(p.GoodQty,0),COALESCE(p.DefectQty,0),
           CASE WHEN COALESCE(p.GoodQty,0)+COALESCE(p.DefectQty,0)>=w.TargetQuantity THEN N'已完成'
                WHEN w.Status=N'生產中' THEN N'進行中' ELSE N'已中止' END,
           COALESCE(w.StartedAt,w.CreatedAt),
           CASE WHEN w.Status=N'生產中' AND COALESCE(p.GoodQty,0)+COALESCE(p.DefectQty,0)<w.TargetQuantity
                THEN NULL ELSE COALESCE(w.EndedAt,w.CreatedAt) END
    FROM dbo.WorkOrder w
    OUTER APPLY (SELECT SUM(GoodQuantity) GoodQty,SUM(DefectQuantity) DefectQty,MIN(MachineName) MachineName
                 FROM dbo.ProductionRecord WHERE WorkOrderNo=w.WorkOrderNo) p
    LEFT JOIN dbo.Machine m ON m.MachineName=p.MachineName
    WHERE NOT EXISTS (SELECT 1 FROM dbo.Lot l WHERE l.WorkOrderNo=w.WorkOrderNo);
    UPDATE p SET LotNo=l.LotNo FROM dbo.ProductionRecord p
    JOIN dbo.Lot l ON l.WorkOrderNo=p.WorkOrderNo
    WHERE p.LotNo IS NULL AND l.LotNo LIKE N'LOT-LEGACY-%';
    INSERT dbo.SchemaMigration(Version) VALUES(N'003_LotTrace');
END;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_ProductionRecord_Lot')
    ALTER TABLE dbo.ProductionRecord ADD CONSTRAINT FK_ProductionRecord_Lot FOREIGN KEY(LotNo) REFERENCES dbo.Lot(LotNo);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_EventLog_Lot')
    ALTER TABLE dbo.EventLog ADD CONSTRAINT FK_EventLog_Lot FOREIGN KEY(LotNo) REFERENCES dbo.Lot(LotNo);
