using Microsoft.Data.SqlClient;
using System.IO;
using System.Text.Json;

namespace HMI_Dashboard;

/// <summary>SQL Server connection and idempotent schema setup.</summary>
public static class DatabaseService
{
    private static string? _connectionString;

    public static SqlConnection OpenConnection()
    {
        SqlConnection? connection = null;
        try
        {
            connection = new SqlConnection(_connectionString ??= LoadConnectionString());
            connection.Open();
            return connection;
        }
        catch (Exception ex)
        {
            connection?.Dispose();
            throw DatabaseErrors.Wrap(ex);
        }
    }

    private static string LoadConnectionString()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(path)) throw new FileNotFoundException("找不到 appsettings.json。", path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("ConnectionStrings").GetProperty("HMI").GetString()
            ?? throw new InvalidOperationException("ConnectionStrings:HMI 未設定。");
    }

    public static void EnsureSchema()
    {
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = @"
IF OBJECT_ID('dbo.Recipe','U') IS NULL CREATE TABLE dbo.Recipe (Id int IDENTITY PRIMARY KEY, MachineName nvarchar(50) NOT NULL, TempLimit float NOT NULL, PressureLimit float NOT NULL, SavedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF OBJECT_ID('dbo.EventLog','U') IS NULL CREATE TABLE dbo.EventLog (Id int IDENTITY PRIMARY KEY, EventType nvarchar(30) NOT NULL, Value float NOT NULL, OccurredAt datetime2 NOT NULL DEFAULT SYSDATETIME(), MachineName nvarchar(50) NULL, WorkOrderNo nvarchar(30) NULL);
IF COL_LENGTH('dbo.EventLog','MachineName') IS NULL ALTER TABLE dbo.EventLog ADD MachineName nvarchar(50) NULL;
IF COL_LENGTH('dbo.EventLog','WorkOrderNo') IS NULL ALTER TABLE dbo.EventLog ADD WorkOrderNo nvarchar(30) NULL;
IF OBJECT_ID('dbo.WorkOrder','U') IS NULL CREATE TABLE dbo.WorkOrder (WorkOrderNo nvarchar(30) PRIMARY KEY, Product nvarchar(100) NOT NULL, TargetQuantity int NOT NULL CHECK(TargetQuantity > 0), Status nvarchar(20) NOT NULL DEFAULT N'待開始', MachineId nvarchar(20) NULL, StartedAt datetime2 NULL, EndedAt datetime2 NULL, CreatedAt datetime2 NOT NULL DEFAULT SYSDATETIME());
IF COL_LENGTH('dbo.WorkOrder','MachineId') IS NULL ALTER TABLE dbo.WorkOrder ADD MachineId nvarchar(20) NULL;
IF OBJECT_ID('dbo.ProductionRecord','U') IS NULL CREATE TABLE dbo.ProductionRecord (Id bigint IDENTITY PRIMARY KEY, WorkOrderNo nvarchar(30) NOT NULL REFERENCES dbo.WorkOrder(WorkOrderNo), MachineName nvarchar(50) NOT NULL, GoodQuantity int NOT NULL, DefectQuantity int NOT NULL, RecordedAt datetime2 NOT NULL DEFAULT SYSDATETIME());";
            command.ExecuteNonQuery();
        }
        catch (Exception ex) { throw DatabaseErrors.Wrap(ex); }
    }
}

public sealed class DatabaseOperationException(string message, Exception innerException) : Exception(message, innerException);

public static class DatabaseErrors
{
    public static Exception Wrap(Exception exception)
    {
        if (exception is DatabaseOperationException) return exception;
        if (exception is SqlException { Number: 2601 or 2627 })
            return new DatabaseOperationException("工單號已存在，請改用其他工單號。", exception);
        return new DatabaseOperationException("資料庫目前無法使用，請確認 SQL Server 已啟動，且 appsettings.json 的連線設定正確。", exception);
    }
}
