/* Run after 001_MES_Schema.sql. The application runs the same migration at startup. */
IF OBJECT_ID('dbo.Product','U') IS NULL CREATE TABLE dbo.Product (
    ProductCode nvarchar(20) NOT NULL PRIMARY KEY, ProductName nvarchar(100) NOT NULL,
    IsActive bit NOT NULL DEFAULT 1, CreatedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF OBJECT_ID('dbo.Machine','U') IS NULL CREATE TABLE dbo.Machine (
    MachineId nvarchar(20) NOT NULL PRIMARY KEY, MachineName nvarchar(50) NOT NULL UNIQUE,
    LineName nvarchar(50) NULL, IsActive bit NOT NULL DEFAULT 1, SortOrder int NOT NULL DEFAULT 0);
IF OBJECT_ID('dbo.DefectReason','U') IS NULL CREATE TABLE dbo.DefectReason (
    ReasonCode nvarchar(20) NOT NULL PRIMARY KEY, ReasonName nvarchar(50) NOT NULL, IsActive bit NOT NULL DEFAULT 1);
IF COL_LENGTH('dbo.WorkOrder','ProductCode') IS NULL ALTER TABLE dbo.WorkOrder ADD ProductCode nvarchar(20) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM dbo.Machine)
    INSERT dbo.Machine(MachineId,MachineName,LineName,IsActive,SortOrder) VALUES
    (N'M01',N'機台 A',N'L1',1,1),(N'M02',N'機台 B',N'L1',1,2),(N'M03',N'機台 C',N'L1',1,3),(N'M04',N'機台 D',N'L1',1,4);
IF NOT EXISTS (SELECT 1 FROM dbo.Product)
    INSERT dbo.Product(ProductCode,ProductName,IsActive) VALUES
    (N'P001',N'產品 A',1),(N'P002',N'產品 B',1),(N'P003',N'產品 C',1),(N'P004',N'產品 D',1);
IF NOT EXISTS (SELECT 1 FROM dbo.DefectReason)
    INSERT dbo.DefectReason(ReasonCode,ReasonName,IsActive) VALUES
    (N'D01',N'外觀瑕疵',1),(N'D02',N'尺寸不良',1),(N'D03',N'功能異常',1),(N'D04',N'材料不良',1),(N'D05',N'其他',1);
DECLARE @name nvarchar(100), @code nvarchar(20);
WHILE EXISTS (SELECT 1 FROM dbo.WorkOrder w WHERE w.ProductCode IS NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.Product p WHERE p.ProductName=w.Product))
BEGIN
    SELECT TOP (1) @name=w.Product FROM dbo.WorkOrder w WHERE w.ProductCode IS NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.Product p WHERE p.ProductName=w.Product) ORDER BY w.Product;
    SET @code=N'L'+LEFT(REPLACE(CONVERT(nvarchar(36),NEWID()),N'-',N''),19);
    WHILE EXISTS (SELECT 1 FROM dbo.Product WHERE ProductCode=@code)
        SET @code=N'L'+LEFT(REPLACE(CONVERT(nvarchar(36),NEWID()),N'-',N''),19);
    INSERT dbo.Product(ProductCode,ProductName,IsActive) VALUES(@code,@name,1);
END;
UPDATE w SET ProductCode=p.ProductCode FROM dbo.WorkOrder w
    CROSS APPLY (SELECT TOP (1) ProductCode FROM dbo.Product WHERE ProductName=w.Product ORDER BY ProductCode) p
    WHERE w.ProductCode IS NULL;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID('dbo.WorkOrder') AND name=N'FK_WorkOrder_Product')
    ALTER TABLE dbo.WorkOrder ADD CONSTRAINT FK_WorkOrder_Product FOREIGN KEY(ProductCode) REFERENCES dbo.Product(ProductCode);
