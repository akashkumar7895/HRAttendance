using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceEmployeeEditPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'AllowEmployeeEdit') IS NULL
                    ALTER TABLE [Attendances] ADD [AllowEmployeeEdit] bit NOT NULL CONSTRAINT [DF_Attendances_AllowEmployeeEdit] DEFAULT 0;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Attendances', 'AllowEmployeeEdit') IS NOT NULL
                BEGIN
                    IF OBJECT_ID('DF_Attendances_AllowEmployeeEdit', 'D') IS NOT NULL
                        ALTER TABLE [Attendances] DROP CONSTRAINT [DF_Attendances_AllowEmployeeEdit];
                    ALTER TABLE [Attendances] DROP COLUMN [AllowEmployeeEdit];
                END
            ");
        }
    }
}
