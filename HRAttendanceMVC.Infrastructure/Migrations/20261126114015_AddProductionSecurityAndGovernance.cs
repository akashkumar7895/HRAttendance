using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionSecurityAndGovernance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Users', 'CompanyName') IS NULL
                    ALTER TABLE [Users] ADD [CompanyName] nvarchar(150) NULL;
                IF COL_LENGTH('Users', 'CreatedAt') IS NULL
                    ALTER TABLE [Users] ADD [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_Users_CreatedAt_Mig] DEFAULT GETUTCDATE();
                IF COL_LENGTH('Users', 'CreatedByUserId') IS NULL
                    ALTER TABLE [Users] ADD [CreatedByUserId] int NULL;
                IF COL_LENGTH('Users', 'FailedLoginAttempts') IS NULL
                    ALTER TABLE [Users] ADD [FailedLoginAttempts] int NOT NULL CONSTRAINT [DF_Users_FailedAttempts] DEFAULT 0;
                IF COL_LENGTH('Users', 'IsBlocked') IS NULL
                    ALTER TABLE [Users] ADD [IsBlocked] bit NOT NULL CONSTRAINT [DF_Users_IsBlocked_Mig] DEFAULT 0;
                IF COL_LENGTH('Users', 'LockoutEndUtc') IS NULL
                    ALTER TABLE [Users] ADD [LockoutEndUtc] datetime2 NULL;
                IF COL_LENGTH('Users', 'Permissions') IS NULL
                    ALTER TABLE [Users] ADD [Permissions] nvarchar(500) NULL;
                IF COL_LENGTH('Users', 'RowVersion') IS NULL
                    ALTER TABLE [Users] ADD [RowVersion] rowversion NULL;
                IF COL_LENGTH('Users', 'SecurityStamp') IS NULL
                    ALTER TABLE [Users] ADD [SecurityStamp] nvarchar(64) NOT NULL CONSTRAINT [DF_Users_SecurityStamp] DEFAULT '';

                IF COL_LENGTH('Payrolls', 'RowVersion') IS NULL
                    ALTER TABLE [Payrolls] ADD [RowVersion] rowversion NULL;

                IF COL_LENGTH('LeaveRequests', 'RowVersion') IS NULL
                    ALTER TABLE [LeaveRequests] ADD [RowVersion] rowversion NULL;

                IF COL_LENGTH('Attendances', 'CheckInSource') IS NULL
                    ALTER TABLE [Attendances] ADD [CheckInSource] nvarchar(50) NULL;
                IF COL_LENGTH('Attendances', 'CheckOutSource') IS NULL
                    ALTER TABLE [Attendances] ADD [CheckOutSource] nvarchar(50) NULL;
                IF COL_LENGTH('Attendances', 'DeviceId') IS NULL
                    ALTER TABLE [Attendances] ADD [DeviceId] nvarchar(100) NULL;
                IF COL_LENGTH('Attendances', 'PunchSource') IS NULL
                    ALTER TABLE [Attendances] ADD [PunchSource] nvarchar(50) NULL;
                IF COL_LENGTH('Attendances', 'RowVersion') IS NULL
                    ALTER TABLE [Attendances] ADD [RowVersion] rowversion NULL;

                IF OBJECT_ID(N'[AuditLogs]', N'U') IS NULL
                BEGIN
                    CREATE TABLE [AuditLogs] (
                        [Id] bigint IDENTITY(1,1) NOT NULL,
                        [UserId] int NULL,
                        [ActorEmail] nvarchar(150) NULL,
                        [ActorRole] nvarchar(50) NULL,
                        [Action] nvarchar(100) NOT NULL,
                        [EntityType] nvarchar(100) NULL,
                        [EntityId] nvarchar(100) NULL,
                        [Details] nvarchar(1000) NULL,
                        [IpAddress] nvarchar(64) NULL,
                        [CreatedAtUtc] datetime2 NOT NULL,
                        CONSTRAINT [PK_AuditLogs] PRIMARY KEY ([Id])
                    );
                END

                IF OBJECT_ID(N'[HrInvitations]', N'U') IS NULL
                BEGIN
                    CREATE TABLE [HrInvitations] (
                        [Id] int IDENTITY(1,1) NOT NULL,
                        [Name] nvarchar(150) NOT NULL,
                        [Email] nvarchar(150) NOT NULL,
                        [CompanyName] nvarchar(150) NULL,
                        [Role] nvarchar(50) NOT NULL,
                        [TokenHash] nvarchar(128) NOT NULL,
                        [ExpiresAtUtc] datetime2 NOT NULL,
                        [AcceptedAtUtc] datetime2 NULL,
                        [InvitedByUserId] int NOT NULL,
                        [CreatedAtUtc] datetime2 NOT NULL,
                        CONSTRAINT [PK_HrInvitations] PRIMARY KEY ([Id])
                    );
                END

                IF OBJECT_ID(N'[SystemSettings]', N'U') IS NULL
                BEGIN
                    CREATE TABLE [SystemSettings] (
                        [Id] int IDENTITY(1,1) NOT NULL,
                        [PlatformName] nvarchar(150) NOT NULL,
                        [SupportEmail] nvarchar(150) NOT NULL,
                        [FooterAddress] nvarchar(300) NOT NULL,
                        [AllowPublicHrSignup] bit NOT NULL,
                        [AllowPublicEmployeeSignup] bit NOT NULL,
                        [MaintenanceMode] bit NOT NULL,
                        [DefaultShiftStart] nvarchar(20) NOT NULL,
                        [DefaultShiftEnd] nvarchar(20) NOT NULL,
                        [MaxLeaveDaysPerRequest] int NOT NULL,
                        [UpdatedAt] datetime2 NOT NULL,
                        [RowVersion] rowversion NULL,
                        CONSTRAINT [PK_SystemSettings] PRIMARY KEY ([Id])
                    );
                END
                ELSE IF COL_LENGTH('SystemSettings', 'RowVersion') IS NULL
                BEGIN
                    ALTER TABLE [SystemSettings] ADD [RowVersion] rowversion NULL;
                END
            ");

            // Separate SQL batch so newly created tables/columns are visible at T-SQL compile time
            migrationBuilder.Sql(@"
                DECLARE @FallbackUserId INT = (SELECT TOP 1 [Id] FROM [Users] ORDER BY [Id]);
                IF @FallbackUserId IS NOT NULL
                BEGIN
                    UPDATE [Employees]
                    SET [HrUserId] = @FallbackUserId
                    WHERE NOT EXISTS (SELECT 1 FROM [Users] u WHERE u.[Id] = [Employees].[HrUserId]);

                    UPDATE [LeaveTypes]
                    SET [HrUserId] = @FallbackUserId
                    WHERE NOT EXISTS (SELECT 1 FROM [Users] u WHERE u.[Id] = [LeaveTypes].[HrUserId]);
                END

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Users_Role' AND object_id = OBJECT_ID(N'[Users]'))
                    CREATE INDEX [IX_Users_Role] ON [Users] ([Role]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Payrolls_HrUserId' AND object_id = OBJECT_ID(N'[Payrolls]'))
                    CREATE INDEX [IX_Payrolls_HrUserId] ON [Payrolls] ([HrUserId]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_LeaveTypes_HrUserId_Name' AND object_id = OBJECT_ID(N'[LeaveTypes]'))
                   AND NOT EXISTS (SELECT 1 FROM [LeaveTypes] GROUP BY [HrUserId], [Name] HAVING COUNT(*) > 1)
                    CREATE UNIQUE INDEX [IX_LeaveTypes_HrUserId_Name] ON [LeaveTypes] ([HrUserId], [Name]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_LeaveRequests_Status' AND object_id = OBJECT_ID(N'[LeaveRequests]'))
                    CREATE INDEX [IX_LeaveRequests_Status] ON [LeaveRequests] ([Status]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Employees_Email' AND object_id = OBJECT_ID(N'[Employees]'))
                    CREATE INDEX [IX_Employees_Email] ON [Employees] ([Email]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Employees_HrUserId_EmployeeCode' AND object_id = OBJECT_ID(N'[Employees]'))
                   AND NOT EXISTS (SELECT 1 FROM [Employees] GROUP BY [HrUserId], [EmployeeCode] HAVING COUNT(*) > 1)
                    CREATE UNIQUE INDEX [IX_Employees_HrUserId_EmployeeCode] ON [Employees] ([HrUserId], [EmployeeCode]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Attendances_AttendanceDate' AND object_id = OBJECT_ID(N'[Attendances]'))
                    CREATE INDEX [IX_Attendances_AttendanceDate] ON [Attendances] ([AttendanceDate]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLogs_Action' AND object_id = OBJECT_ID(N'[AuditLogs]'))
                    CREATE INDEX [IX_AuditLogs_Action] ON [AuditLogs] ([Action]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLogs_CreatedAtUtc' AND object_id = OBJECT_ID(N'[AuditLogs]'))
                    CREATE INDEX [IX_AuditLogs_CreatedAtUtc] ON [AuditLogs] ([CreatedAtUtc]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLogs_UserId' AND object_id = OBJECT_ID(N'[AuditLogs]'))
                    CREATE INDEX [IX_AuditLogs_UserId] ON [AuditLogs] ([UserId]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HrInvitations_Email' AND object_id = OBJECT_ID(N'[HrInvitations]'))
                    CREATE INDEX [IX_HrInvitations_Email] ON [HrInvitations] ([Email]);

                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HrInvitations_TokenHash' AND object_id = OBJECT_ID(N'[HrInvitations]'))
                    CREATE UNIQUE INDEX [IX_HrInvitations_TokenHash] ON [HrInvitations] ([TokenHash]);

                IF OBJECT_ID(N'[FK_Employees_Users_HrUserId]', N'F') IS NULL
                   AND NOT EXISTS (SELECT 1 FROM [Employees] e LEFT JOIN [Users] u ON e.[HrUserId] = u.[Id] WHERE u.[Id] IS NULL)
                    ALTER TABLE [Employees] ADD CONSTRAINT [FK_Employees_Users_HrUserId] FOREIGN KEY ([HrUserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION;

                IF OBJECT_ID(N'[FK_LeaveTypes_Users_HrUserId]', N'F') IS NULL
                   AND NOT EXISTS (SELECT 1 FROM [LeaveTypes] lt LEFT JOIN [Users] u ON lt.[HrUserId] = u.[Id] WHERE u.[Id] IS NULL)
                    ALTER TABLE [LeaveTypes] ADD CONSTRAINT [FK_LeaveTypes_Users_HrUserId] FOREIGN KEY ([HrUserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Employees_Users_HrUserId",
                table: "Employees");

            migrationBuilder.DropForeignKey(
                name: "FK_LeaveTypes_Users_HrUserId",
                table: "LeaveTypes");

            migrationBuilder.DropTable(
                name: "AuditLogs");

            migrationBuilder.DropTable(
                name: "HrInvitations");

            migrationBuilder.DropTable(
                name: "SystemSettings");

            migrationBuilder.DropIndex(
                name: "IX_Users_Role",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_Payrolls_HrUserId",
                table: "Payrolls");

            migrationBuilder.DropIndex(
                name: "IX_LeaveTypes_HrUserId_Name",
                table: "LeaveTypes");

            migrationBuilder.DropIndex(
                name: "IX_LeaveRequests_Status",
                table: "LeaveRequests");

            migrationBuilder.DropIndex(
                name: "IX_Employees_Email",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_HrUserId_EmployeeCode",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_AttendanceDate",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "CompanyName",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "FailedLoginAttempts",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IsBlocked",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "LockoutEndUtc",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Permissions",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Payrolls");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "LeaveRequests");

            migrationBuilder.DropColumn(
                name: "CheckInSource",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "CheckOutSource",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "DeviceId",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "PunchSource",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Attendances");
        }
    }
}
