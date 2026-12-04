using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceEmployeeEditedTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'IsEditedByEmployee') IS NULL
                    ALTER TABLE [Attendances] ADD [IsEditedByEmployee] bit NOT NULL CONSTRAINT [DF_Attendances_IsEditedByEmployee] DEFAULT 0;

                IF COL_LENGTH('Attendances', 'EmployeeEditedAt') IS NULL
                    ALTER TABLE [Attendances] ADD [EmployeeEditedAt] datetime2 NULL;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'IsEditedByEmployee') IS NOT NULL
                BEGIN
                    IF OBJECT_ID('DF_Attendances_IsEditedByEmployee', 'D') IS NOT NULL
                        ALTER TABLE [Attendances] DROP CONSTRAINT [DF_Attendances_IsEditedByEmployee];
                    ALTER TABLE [Attendances] DROP COLUMN [IsEditedByEmployee];
                END

                IF COL_LENGTH('Attendances', 'EmployeeEditedAt') IS NOT NULL
                    ALTER TABLE [Attendances] DROP COLUMN [EmployeeEditedAt];
            ");
        }
    }
}
