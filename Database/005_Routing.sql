/* Additive routing migration. Run after 005_AppSession.sql. */
IF OBJECT_ID('dbo.Station','U') IS NULL
    CREATE TABLE dbo.Station (StationCode nvarchar(20) PRIMARY KEY, StationName nvarchar(50) NOT NULL,
        SortOrder int NOT NULL DEFAULT 0, IsActive bit NOT NULL DEFAULT 1);
GO
IF COL_LENGTH('dbo.Machine','StationCode') IS NULL ALTER TABLE dbo.Machine ADD StationCode nvarchar(20) NULL;
IF COL_LENGTH('dbo.Lot','CurrentSeq') IS NULL ALTER TABLE dbo.Lot ADD CurrentSeq int NULL;
IF COL_LENGTH('dbo.Lot','CurrentStationCode') IS NULL ALTER TABLE dbo.Lot ADD CurrentStationCode nvarchar(20) NULL;
IF COL_LENGTH('dbo.Lot','StationState') IS NULL ALTER TABLE dbo.Lot ADD StationState nvarchar(20) NULL;
IF COL_LENGTH('dbo.Lot','IsHold') IS NULL ALTER TABLE dbo.Lot ADD IsHold bit NOT NULL CONSTRAINT DF_Lot_IsHold DEFAULT 0;
IF COL_LENGTH('dbo.Lot','HoldReason') IS NULL ALTER TABLE dbo.Lot ADD HoldReason nvarchar(100) NULL;
IF COL_LENGTH('dbo.ProductionRecord','StationCode') IS NULL ALTER TABLE dbo.ProductionRecord ADD StationCode nvarchar(20) NULL;
IF COL_LENGTH('dbo.DefectRecord','StationCode') IS NULL ALTER TABLE dbo.DefectRecord ADD StationCode nvarchar(20) NULL;
GO
IF OBJECT_ID('dbo.RouteStep','U') IS NULL
    CREATE TABLE dbo.RouteStep (ProductCode nvarchar(20) NOT NULL REFERENCES dbo.Product(ProductCode),
        Seq int NOT NULL CHECK (Seq>0), StationCode nvarchar(20) NOT NULL REFERENCES dbo.Station(StationCode),
        PRIMARY KEY(ProductCode,Seq));
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_Machine_Station')
    ALTER TABLE dbo.Machine ADD CONSTRAINT FK_Machine_Station FOREIGN KEY(StationCode) REFERENCES dbo.Station(StationCode);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_Lot_Station')
    ALTER TABLE dbo.Lot ADD CONSTRAINT FK_Lot_Station FOREIGN KEY(CurrentStationCode) REFERENCES dbo.Station(StationCode);
IF OBJECT_ID('dbo.TrackRecord','U') IS NULL
    CREATE TABLE dbo.TrackRecord (Id bigint IDENTITY PRIMARY KEY, LotNo nvarchar(30) NOT NULL REFERENCES dbo.Lot(LotNo),
        WorkOrderNo nvarchar(30) NOT NULL REFERENCES dbo.WorkOrder(WorkOrderNo), Seq int NOT NULL,
        StationCode nvarchar(20) NOT NULL REFERENCES dbo.Station(StationCode), MachineId nvarchar(20) NOT NULL REFERENCES dbo.Machine(MachineId),
        TrackInAt datetime2 NOT NULL, TrackOutAt datetime2 NULL, InQty int NOT NULL,
        GoodQty int NOT NULL DEFAULT 0, DefectQty int NOT NULL DEFAULT 0);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.TrackRecord') AND name=N'UX_TrackRecord_OpenLot')
    CREATE UNIQUE INDEX UX_TrackRecord_OpenLot ON dbo.TrackRecord(LotNo) WHERE TrackOutAt IS NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.TrackRecord') AND name=N'UX_TrackRecord_OpenMachine')
    CREATE UNIQUE INDEX UX_TrackRecord_OpenMachine ON dbo.TrackRecord(MachineId) WHERE TrackOutAt IS NULL;
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.DefectRecord') AND name=N'UX_DefectRecord_LotReason')
    DROP INDEX UX_DefectRecord_LotReason ON dbo.DefectRecord;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.DefectRecord') AND name=N'UX_DefectRecord_LotReasonStation')
    CREATE UNIQUE INDEX UX_DefectRecord_LotReasonStation ON dbo.DefectRecord(LotNo,ReasonCode,StationCode);
GO
IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigration WHERE Version=N'Routing')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.Station)
        INSERT dbo.Station(StationCode,StationName,SortOrder) VALUES (N'ST01',N'加工',1),(N'ST02',N'檢驗',2),(N'ST03',N'包裝',3);
    UPDATE dbo.Machine SET StationCode=CASE MachineId WHEN N'M01' THEN N'ST01' WHEN N'M02' THEN N'ST01'
        WHEN N'M03' THEN N'ST02' WHEN N'M04' THEN N'ST03' END
        WHERE StationCode IS NULL AND MachineId IN (N'M01',N'M02',N'M03',N'M04')
          AND EXISTS (SELECT 1 FROM dbo.Station WHERE StationCode=N'ST01')
          AND EXISTS (SELECT 1 FROM dbo.Station WHERE StationCode=N'ST02')
          AND EXISTS (SELECT 1 FROM dbo.Station WHERE StationCode=N'ST03');
    IF NOT EXISTS (SELECT 1 FROM dbo.RouteStep)
        INSERT dbo.RouteStep(ProductCode,Seq,StationCode)
        SELECT p.ProductCode,s.Seq,s.StationCode FROM dbo.Product p
        CROSS JOIN (VALUES (1,N'ST01'),(2,N'ST02'),(3,N'ST03')) s(Seq,StationCode)
        JOIN dbo.Station st ON st.StationCode=s.StationCode WHERE p.ProductCode IN (N'P001',N'P002');
    INSERT dbo.SchemaMigration(Version) VALUES(N'Routing');
END;
