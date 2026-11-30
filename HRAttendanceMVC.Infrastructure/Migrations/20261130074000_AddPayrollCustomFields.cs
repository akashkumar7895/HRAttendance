using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPayrollCustomFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Payrolls', 'CustomFieldsJson') IS NULL
                    ALTER TABLE [Payrolls] ADD [CustomFieldsJson] nvarchar(max) NULL;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Payrolls', 'CustomFieldsJson') IS NOT NULL
                    ALTER TABLE [Payrolls] DROP COLUMN [CustomFieldsJson];
            ");
        }
    }
}
