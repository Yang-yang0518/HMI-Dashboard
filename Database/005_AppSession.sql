/* Additive application session tracking. */
IF OBJECT_ID('dbo.AppSession','U') IS NULL
    CREATE TABLE dbo.AppSession (
        Id bigint IDENTITY PRIMARY KEY,
        StartedAt datetime2 NOT NULL,
        LastSeenAt datetime2 NOT NULL);
