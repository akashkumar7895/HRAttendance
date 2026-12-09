using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceBreakTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'IsOnBreak') IS NULL
                    ALTER TABLE [Attendances] ADD [IsOnBreak] bit NOT NULL CONSTRAINT [DF_Attendances_IsOnBreak] DEFAULT 0;

                IF COL_LENGTH('Attendances', 'BreakStartTime') IS NULL
                    ALTER TABLE [Attendances] ADD [BreakStartTime] time NULL;

                IF COL_LENGTH('Attendances', 'TotalBreakSeconds') IS NULL
                    ALTER TABLE [Attendances] ADD [TotalBreakSeconds] int NOT NULL CONSTRAINT [DF_Attendances_TotalBreakSeconds] DEFAULT 0;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'IsOnBreak') IS NOT NULL
                BEGIN
                    IF OBJECT_ID('DF_Attendances_IsOnBreak', 'D') IS NOT NULL
                        ALTER TABLE [Attendances] DROP CONSTRAINT [DF_Attendances_IsOnBreak];
                    ALTER TABLE [Attendances] DROP COLUMN [IsOnBreak];
                END

                IF COL_LENGTH('Attendances', 'BreakStartTime') IS NOT NULL
                    ALTER TABLE [Attendances] DROP COLUMN [BreakStartTime];

                IF COL_LENGTH('Attendances', 'TotalBreakSeconds') IS NOT NULL
                BEGIN
                    IF OBJECT_ID('DF_Attendances_TotalBreakSeconds', 'D') IS NOT NULL
                        ALTER TABLE [Attendances] DROP CONSTRAINT [DF_Attendances_TotalBreakSeconds];
                    ALTER TABLE [Attendances] DROP COLUMN [TotalBreakSeconds];
                END
            ");
        }
    }
}
