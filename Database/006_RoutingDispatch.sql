/* Additive support for interrupted station runs. */
IF COL_LENGTH('dbo.TrackRecord','Interrupted') IS NULL
    ALTER TABLE dbo.TrackRecord ADD Interrupted bit NOT NULL CONSTRAINT DF_TrackRecord_Interrupted DEFAULT 0;
