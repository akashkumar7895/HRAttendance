using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HRAttendanceMVC.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizationHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Users', 'OrganizationAdminId') IS NULL
                    ALTER TABLE [Users] ADD [OrganizationAdminId] int NULL;

                IF COL_LENGTH('HrInvitations', 'OrganizationAdminId') IS NULL
                    ALTER TABLE [HrInvitations] ADD [OrganizationAdminId] int NULL;
            ");

            migrationBuilder.Sql(@"
                UPDATE u
                SET u.[OrganizationAdminId] = COALESCE(creator.[OrganizationAdminId], creator.[Id])
                FROM [Users] u
                INNER JOIN [Users] creator ON u.[CreatedByUserId] = creator.[Id]
                WHERE u.[Role] = 'HR'
                  AND u.[OrganizationAdminId] IS NULL
                  AND creator.[Role] = 'Admin';
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Users', 'OrganizationAdminId') IS NOT NULL
                    ALTER TABLE [Users] DROP COLUMN [OrganizationAdminId];

                IF COL_LENGTH('HrInvitations', 'OrganizationAdminId') IS NOT NULL
                    ALTER TABLE [HrInvitations] DROP COLUMN [OrganizationAdminId];
            ");
        }
    }
}
