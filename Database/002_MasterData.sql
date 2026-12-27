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
IF OBJECT_ID('dbo.SchemaMigration','U') IS NULL
    CREATE TABLE dbo.SchemaMigration (Version nvarchar(50) NOT NULL PRIMARY KEY, AppliedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
GO
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (SELECT 1 FROM dbo.Machine)
        INSERT dbo.Machine(MachineId,MachineName,LineName,IsActive,SortOrder) VALUES
        (N'M01',N'機台 A',N'L1',1,1),(N'M02',N'機台 B',N'L1',1,2),
        (N'M03',N'機台 C',N'L1',1,3),(N'M04',N'機台 D',N'L1',1,4);
    IF NOT EXISTS (SELECT 1 FROM dbo.Product)
        INSERT dbo.Product(ProductCode,ProductName,IsActive) VALUES
        (N'P001',N'產品 A',1),(N'P002',N'產品 B',1),(N'P003',N'產品 C',1),(N'P004',N'產品 D',1);
    IF NOT EXISTS (SELECT 1 FROM dbo.DefectReason)
        INSERT dbo.DefectReason(ReasonCode,ReasonName,IsActive) VALUES
        (N'D01',N'外觀瑕疵',1),(N'D02',N'尺寸不良',1),(N'D03',N'功能異常',1),(N'D04',N'材料不良',1),(N'D05',N'其他',1);

    DECLARE @repair bit = CASE WHEN EXISTS
        (SELECT 1 FROM dbo.SchemaMigration WITH (UPDLOCK,HOLDLOCK) WHERE Version=N'005_ProductCodeSequence') THEN 0 ELSE 1 END;
    DECLARE @next decimal(20,0), @name nvarchar(100), @code nvarchar(20), @active bit, @created datetime2;
    SELECT @next=COALESCE(MAX(TRY_CONVERT(decimal(20,0),SUBSTRING(ProductCode,2,19))),0)+1
    FROM dbo.Product WITH (UPDLOCK,HOLDLOCK)
    WHERE LEFT(ProductCode,1) COLLATE Latin1_General_100_BIN2=N'P' AND LEN(ProductCode)>1
      AND SUBSTRING(ProductCode,2,19) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%';

    DECLARE @names TABLE (ProductName nvarchar(100) NOT NULL PRIMARY KEY);
    INSERT @names(ProductName)
    SELECT ProductName FROM dbo.Product
    WHERE @repair=1 AND LEFT(ProductCode,1) COLLATE Latin1_General_100_BIN2=N'L' AND LEN(ProductCode)=20
    UNION
    SELECT w.Product FROM dbo.WorkOrder w
    WHERE w.ProductCode IS NULL AND NOT EXISTS (SELECT 1 FROM dbo.Product p WHERE p.ProductName=w.Product);

    WHILE EXISTS (SELECT 1 FROM @names)
    BEGIN
        SELECT TOP (1) @name=ProductName FROM @names ORDER BY ProductName;
        SET @code=NULL;
        SELECT TOP (1) @code=ProductCode FROM dbo.Product
        WHERE ProductName=@name AND LEFT(ProductCode,1) COLLATE Latin1_General_100_BIN2=N'P'
          AND LEN(ProductCode)>1 AND SUBSTRING(ProductCode,2,19) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%'
        ORDER BY ProductCode;
        IF @code IS NULL
        BEGIN
            IF LEN(CONVERT(nvarchar(20),@next))>19 THROW 50001, N'產品代碼已超過欄位長度。', 1;
            SET @code=N'P'+CASE WHEN @next<1000 THEN RIGHT(N'000'+CONVERT(nvarchar(20),@next),3)
                               ELSE CONVERT(nvarchar(20),@next) END;
            WHILE EXISTS (SELECT 1 FROM dbo.Product WHERE ProductCode=@code)
            BEGIN
                SET @next=@next+1;
                IF LEN(CONVERT(nvarchar(20),@next))>19 THROW 50001, N'產品代碼已超過欄位長度。', 1;
                SET @code=N'P'+CASE WHEN @next<1000 THEN RIGHT(N'000'+CONVERT(nvarchar(20),@next),3)
                                   ELSE CONVERT(nvarchar(20),@next) END;
            END;
            SELECT @active=CONVERT(bit,COALESCE(MAX(CONVERT(int,IsActive)),1)),
                   @created=COALESCE(MIN(CreatedAt),SYSDATETIME())
            FROM dbo.Product WHERE ProductName=@name AND @repair=1
              AND LEFT(ProductCode,1) COLLATE Latin1_General_100_BIN2=N'L' AND LEN(ProductCode)=20;
            INSERT dbo.Product(ProductCode,ProductName,IsActive,CreatedAt) VALUES(@code,@name,@active,@created);
            SET @next=@next+1;
        END;
        IF @repair=1
        BEGIN
            UPDATE w SET ProductCode=@code FROM dbo.WorkOrder w
            JOIN dbo.Product p ON p.ProductCode=w.ProductCode
            WHERE p.ProductName=@name AND LEFT(p.ProductCode,1) COLLATE Latin1_General_100_BIN2=N'L' AND LEN(p.ProductCode)=20;
            DELETE FROM dbo.Product WHERE ProductName=@name
              AND LEFT(ProductCode,1) COLLATE Latin1_General_100_BIN2=N'L' AND LEN(ProductCode)=20;
        END;
        DELETE FROM @names WHERE ProductName=@name;
    END;
    UPDATE w SET ProductCode=p.ProductCode FROM dbo.WorkOrder w
        CROSS APPLY (SELECT TOP (1) ProductCode FROM dbo.Product WHERE ProductName=w.Product ORDER BY ProductCode) p
        WHERE w.ProductCode IS NULL;
    IF @repair=1 INSERT dbo.SchemaMigration(Version) VALUES(N'005_ProductCodeSequence');
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID('dbo.WorkOrder') AND name=N'FK_WorkOrder_Product')
        ALTER TABLE dbo.WorkOrder ADD CONSTRAINT FK_WorkOrder_Product FOREIGN KEY(ProductCode) REFERENCES dbo.Product(ProductCode);
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
