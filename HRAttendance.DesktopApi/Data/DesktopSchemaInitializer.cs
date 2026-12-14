using Microsoft.EntityFrameworkCore;

namespace HRAttendance.DesktopApi.Data;

public static class DesktopSchemaInitializer
{
    private const string CreateTablesSql = """
        IF OBJECT_ID(N'dbo.DesktopSessions', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.DesktopSessions (
                Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                SessionTokenHash NVARCHAR(128) NOT NULL,
                OrganizationId INT NOT NULL,
                EmployeeId INT NOT NULL,
                UserId INT NOT NULL,
                DeviceName NVARCHAR(150) NULL,
                OsPlatform NVARCHAR(50) NULL,
                AppVersion NVARCHAR(30) NULL,
                LoginUtc DATETIME2 NOT NULL,
                LastHeartbeatUtc DATETIME2 NOT NULL,
                ExpiresUtc DATETIME2 NOT NULL,
                LogoutUtc DATETIME2 NULL,
                IsActive BIT NOT NULL CONSTRAINT DF_DesktopSessions_IsActive DEFAULT(1)
            );
            CREATE UNIQUE INDEX IX_DesktopSessions_SessionTokenHash ON dbo.DesktopSessions(SessionTokenHash);
            CREATE INDEX IX_DesktopSessions_OrgEmpActive ON dbo.DesktopSessions(OrganizationId, EmployeeId, IsActive);
        END;

        IF OBJECT_ID(N'dbo.DesktopWorkLogs', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.DesktopWorkLogs (
                Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                OrganizationId INT NOT NULL,
                EmployeeId INT NOT NULL,
                WorkDate DATE NOT NULL,
                FirstLoginTime TIME NULL,
                LastActivityTime TIME NULL,
                ClockOutTime TIME NULL,
                CurrentState NVARCHAR(30) NOT NULL,
                ActiveSeconds INT NOT NULL CONSTRAINT DF_DesktopWorkLogs_ActiveSeconds DEFAULT(0),
                BreakSeconds INT NOT NULL CONSTRAINT DF_DesktopWorkLogs_BreakSeconds DEFAULT(0),
                IdleSeconds INT NOT NULL CONSTRAINT DF_DesktopWorkLogs_IdleSeconds DEFAULT(0),
                LastEventUtc DATETIME2 NOT NULL,
                LastDeviceName NVARCHAR(150) NULL
            );
            CREATE UNIQUE INDEX IX_DesktopWorkLogs_OrgEmpDate ON dbo.DesktopWorkLogs(OrganizationId, EmployeeId, WorkDate);
        END;

        IF OBJECT_ID(N'dbo.DesktopSyncEvents', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.DesktopSyncEvents (
                Id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                ClientEventId NVARCHAR(64) NOT NULL,
                OrganizationId INT NOT NULL,
                EmployeeId INT NOT NULL,
                EventType NVARCHAR(30) NOT NULL,
                EventTimestampLocal DATETIME2 NOT NULL,
                ActiveDeltaSeconds INT NOT NULL CONSTRAINT DF_DesktopSyncEvents_Active DEFAULT(0),
                BreakDeltaSeconds INT NOT NULL CONSTRAINT DF_DesktopSyncEvents_Break DEFAULT(0),
                IdleDeltaSeconds INT NOT NULL CONSTRAINT DF_DesktopSyncEvents_Idle DEFAULT(0),
                Notes NVARCHAR(300) NULL,
                SyncedAtUtc DATETIME2 NOT NULL
            );
            CREATE UNIQUE INDEX IX_DesktopSyncEvents_ClientEventId ON dbo.DesktopSyncEvents(ClientEventId);
            CREATE INDEX IX_DesktopSyncEvents_OrgEmpTime ON dbo.DesktopSyncEvents(OrganizationId, EmployeeId, EventTimestampLocal);
        END;
        """;

    public static async Task EnsureDesktopTablesAsync(DesktopApiDbContext db, ILogger logger)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync(CreateTablesSql);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize desktop tracking tables on HRAttendanceMVC database.");
            throw;
        }
    }
}
