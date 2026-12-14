using HRAttendance.DesktopApi.Models;
using Microsoft.EntityFrameworkCore;

namespace HRAttendance.DesktopApi.Data;

public class DesktopApiDbContext : DbContext
{
    public DesktopApiDbContext(DbContextOptions<DesktopApiDbContext> options) : base(options) { }

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AppEmployee> Employees => Set<AppEmployee>();
    public DbSet<AppAttendance> Attendances => Set<AppAttendance>();

    public DbSet<DesktopSession> DesktopSessions => Set<DesktopSession>();
    public DbSet<DesktopWorkLog> DesktopWorkLogs => Set<DesktopWorkLog>();
    public DbSet<DesktopSyncEvent> DesktopSyncEvents => Set<DesktopSyncEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("Users");
            entity.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<AppEmployee>(entity =>
        {
            entity.ToTable("Employees");
        });

        modelBuilder.Entity<AppAttendance>(entity =>
        {
            entity.ToTable("Attendances");
            entity.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<DesktopSession>(entity =>
        {
            entity.ToTable("DesktopSessions");
            entity.HasIndex(x => x.SessionTokenHash).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.IsActive });
        });

        modelBuilder.Entity<DesktopWorkLog>(entity =>
        {
            entity.ToTable("DesktopWorkLogs");
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.WorkDate }).IsUnique();
        });

        modelBuilder.Entity<DesktopSyncEvent>(entity =>
        {
            entity.ToTable("DesktopSyncEvents");
            entity.HasIndex(x => x.ClientEventId).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.EventTimestampLocal });
        });
    }
}
