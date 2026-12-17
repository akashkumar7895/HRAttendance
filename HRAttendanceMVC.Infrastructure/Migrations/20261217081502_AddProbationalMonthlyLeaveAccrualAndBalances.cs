using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProbationalMonthlyLeaveAccrualAndBalances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccrualFrequency",
                table: "LeaveTypes",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Monthly");

            migrationBuilder.AddColumn<string>(
                name: "AccrualStart",
                table: "LeaveTypes",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "FromJoiningDate");

            migrationBuilder.AddColumn<bool>(
                name: "AdjustOnLeaveTaken",
                table: "LeaveTypes",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoAccrual",
                table: "LeaveTypes",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CarryForward",
                table: "LeaveTypes",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "LeaveTypes",
                type: "nvarchar(15)",
                maxLength: 15,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "LeaveTypes",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MonthlyAccrualDays",
                table: "LeaveTypes",
                type: "decimal(6,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "EmployeeLeaveBalances",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    LeaveTypeId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    AccruedDays = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    CarriedForwardDays = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    ManualAdjustmentDays = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    UsedDays = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    LastAccruedYear = table.Column<int>(type: "int", nullable: true),
                    LastAccruedMonth = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeLeaveBalances", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeLeaveBalances_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EmployeeLeaveBalances_LeaveTypes_LeaveTypeId",
                        column: x => x.LeaveTypeId,
                        principalTable: "LeaveTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeaveBalanceTransactions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    LeaveTypeId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    Month = table.Column<int>(type: "int", nullable: true),
                    TransactionType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    DaysDelta = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "decimal(8,2)", nullable: false),
                    LeaveRequestId = table.Column<int>(type: "int", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeaveBalanceTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeaveBalanceTransactions_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LeaveBalanceTransactions_LeaveTypes_LeaveTypeId",
                        column: x => x.LeaveTypeId,
                        principalTable: "LeaveTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeaveCategoryPolicySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    HrUserId = table.Column<int>(type: "int", nullable: false),
                    EmployeeCategory = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    AccrualFrequency = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, defaultValue: "Monthly"),
                    AccrualStart = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false, defaultValue: "FromJoiningDate"),
                    AutoAccrual = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AdjustOnLeaveTaken = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CarryForward = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeaveCategoryPolicySettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeLeaveBalances_EmployeeId_LeaveTypeId_Year",
                table: "EmployeeLeaveBalances",
                columns: new[] { "EmployeeId", "LeaveTypeId", "Year" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeLeaveBalances_LeaveTypeId",
                table: "EmployeeLeaveBalances",
                column: "LeaveTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveBalanceTransactions_EmployeeId_LeaveTypeId_Year",
                table: "LeaveBalanceTransactions",
                columns: new[] { "EmployeeId", "LeaveTypeId", "Year" });

            migrationBuilder.CreateIndex(
                name: "IX_LeaveBalanceTransactions_EmployeeId_LeaveTypeId_Year_Month_TransactionType",
                table: "LeaveBalanceTransactions",
                columns: new[] { "EmployeeId", "LeaveTypeId", "Year", "Month", "TransactionType" });

            migrationBuilder.CreateIndex(
                name: "IX_LeaveBalanceTransactions_LeaveRequestId",
                table: "LeaveBalanceTransactions",
                column: "LeaveRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveBalanceTransactions_LeaveTypeId",
                table: "LeaveBalanceTransactions",
                column: "LeaveTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_LeaveCategoryPolicySettings_HrUserId_EmployeeCategory",
                table: "LeaveCategoryPolicySettings",
                columns: new[] { "HrUserId", "EmployeeCategory" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeLeaveBalances");

            migrationBuilder.DropTable(
                name: "LeaveBalanceTransactions");

            migrationBuilder.DropTable(
                name: "LeaveCategoryPolicySettings");

            migrationBuilder.DropColumn(
                name: "AccrualFrequency",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "AccrualStart",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "AdjustOnLeaveTaken",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "AutoAccrual",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "CarryForward",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "Code",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "MonthlyAccrualDays",
                table: "LeaveTypes");
        }
    }
}
