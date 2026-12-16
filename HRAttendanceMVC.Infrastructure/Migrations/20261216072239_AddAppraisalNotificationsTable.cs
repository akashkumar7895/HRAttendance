using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAppraisalNotificationsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppraisalNotifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    HrUserId = table.Column<int>(type: "int", nullable: false),
                    AppraisalYear = table.Column<int>(type: "int", nullable: false),
                    DaysCompleted = table.Column<int>(type: "int", nullable: false),
                    JoiningDateSnapshot = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MilestoneDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EmployeeMessage = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    HrMessage = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    IsReadByEmployee = table.Column<bool>(type: "bit", nullable: false),
                    ReadByEmployeeAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsReadByHr = table.Column<bool>(type: "bit", nullable: false),
                    ReadByHrAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppraisalNotifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppraisalNotifications_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppraisalNotifications_EmployeeId_AppraisalYear",
                table: "AppraisalNotifications",
                columns: new[] { "EmployeeId", "AppraisalYear" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppraisalNotifications_HrUserId",
                table: "AppraisalNotifications",
                column: "HrUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AppraisalNotifications_MilestoneDate",
                table: "AppraisalNotifications",
                column: "MilestoneDate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppraisalNotifications");
        }
    }
}
