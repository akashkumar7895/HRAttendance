using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEmployeeCategoryToLeaveTypesAndEmployees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LeaveTypes_HrUserId_Name",
                table: "LeaveTypes");

            migrationBuilder.AddColumn<string>(
                name: "EmployeeCategory",
                table: "LeaveTypes",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Permanent Employees");

            migrationBuilder.AddColumn<string>(
                name: "EmployeeCategory",
                table: "Employees",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Permanent Employees");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveTypes_EmployeeCategory",
                table: "LeaveTypes",
                column: "EmployeeCategory");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveTypes_HrUserId_EmployeeCategory_Name",
                table: "LeaveTypes",
                columns: new[] { "HrUserId", "EmployeeCategory", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LeaveTypes_EmployeeCategory",
                table: "LeaveTypes");

            migrationBuilder.DropIndex(
                name: "IX_LeaveTypes_HrUserId_EmployeeCategory_Name",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "EmployeeCategory",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "EmployeeCategory",
                table: "Employees");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveTypes_HrUserId_Name",
                table: "LeaveTypes",
                columns: new[] { "HrUserId", "Name" },
                unique: true);
        }
    }
}
