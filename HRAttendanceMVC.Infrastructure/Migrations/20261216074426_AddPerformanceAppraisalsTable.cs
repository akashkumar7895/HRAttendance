using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceAppraisalsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PerformanceAppraisals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AppraisalNotificationId = table.Column<int>(type: "int", nullable: false),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    HrUserId = table.Column<int>(type: "int", nullable: false),
                    AppraisalYear = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    KeyAchievements = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    GoalsCompleted = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Strengths = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: true),
                    AreasForImprovement = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: true),
                    FutureGoals = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: true),
                    SelfRating = table.Column<int>(type: "int", nullable: false),
                    EmployeeComments = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    HrReviewerUserId = table.Column<int>(type: "int", nullable: true),
                    HrReviewerName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    HrRating = table.Column<int>(type: "int", nullable: true),
                    HrReviewComments = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    AppraisalOutcome = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    RecommendedIncrementPercent = table.Column<decimal>(type: "decimal(5,2)", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PerformanceAppraisals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PerformanceAppraisals_AppraisalNotifications_AppraisalNotificationId",
                        column: x => x.AppraisalNotificationId,
                        principalTable: "AppraisalNotifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PerformanceAppraisals_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PerformanceAppraisals_AppraisalNotificationId",
                table: "PerformanceAppraisals",
                column: "AppraisalNotificationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PerformanceAppraisals_EmployeeId_AppraisalYear",
                table: "PerformanceAppraisals",
                columns: new[] { "EmployeeId", "AppraisalYear" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PerformanceAppraisals_HrUserId",
                table: "PerformanceAppraisals",
                column: "HrUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PerformanceAppraisals_Status",
                table: "PerformanceAppraisals",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PerformanceAppraisals");
        }
    }
}
