using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<LeaveType> LeaveTypes => Set<LeaveType>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();
    public DbSet<Payroll> Payrolls => Set<Payroll>();
    public DbSet<CompanyAnnouncement> CompanyAnnouncements => Set<CompanyAnnouncement>();
    public DbSet<CompanyEvent> CompanyEvents => Set<CompanyEvent>();
    public DbSet<EngagementPost> EngagementPosts => Set<EngagementPost>();
    public DbSet<EmployeeCelebration> EmployeeCelebrations => Set<EmployeeCelebration>();
    public DbSet<OnboardingRecord> OnboardingRecords => Set<OnboardingRecord>();
    public DbSet<OffboardingRecord> OffboardingRecords => Set<OffboardingRecord>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<HrInvitation> HrInvitations => Set<HrInvitation>();
    public DbSet<DesktopWorkLog> DesktopWorkLogs => Set<DesktopWorkLog>();
    public DbSet<AppraisalNotification> AppraisalNotifications => Set<AppraisalNotification>();
    public DbSet<PerformanceAppraisal> PerformanceAppraisals => Set<PerformanceAppraisal>();
    public DbSet<LeaveCategoryPolicySetting> LeaveCategoryPolicySettings => Set<LeaveCategoryPolicySetting>();
    public DbSet<EmployeeLeaveBalance> EmployeeLeaveBalances => Set<EmployeeLeaveBalance>();
    public DbSet<LeaveBalanceTransaction> LeaveBalanceTransactions => Set<LeaveBalanceTransaction>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Employee>(entity =>
        {
            entity.HasIndex(x => x.EmployeeCode);
            entity.HasIndex(x => x.EmployeeSerialNumber);
            entity.HasIndex(x => x.HrUserId);
            entity.HasIndex(x => x.Email);
            entity.HasIndex(x => new { x.HrUserId, x.EmployeeCode }).IsUnique();
            entity.Property(x => x.EmployeeSerialNumber).HasMaxLength(50);
            entity.Property(x => x.Phone).HasMaxLength(20);
            entity.Property(x => x.EmployeeCategory)
                .HasMaxLength(50)
                .HasDefaultValue(DomainStatusNames.EmployeeCategoryPermanent);
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.HrUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaveType>(entity =>
        {
            entity.HasIndex(x => x.Name);
            entity.HasIndex(x => x.EmployeeCategory);
            entity.HasIndex(x => x.HrUserId);
            entity.HasIndex(x => new { x.HrUserId, x.EmployeeCategory, x.Name }).IsUnique();
            entity.Property(x => x.EmployeeCategory)
                .HasMaxLength(50)
                .HasDefaultValue(DomainStatusNames.EmployeeCategoryPermanent);
            entity.Property(x => x.Code).HasMaxLength(15).IsRequired().HasDefaultValue("");
            entity.Property(x => x.MonthlyAccrualDays).HasColumnType("decimal(6,2)").HasDefaultValue(0m);
            entity.Property(x => x.AccrualFrequency).HasMaxLength(20).HasDefaultValue(DomainStatusNames.AccrualFrequencyMonthly);
            entity.Property(x => x.AccrualStart).HasMaxLength(30).HasDefaultValue(DomainStatusNames.AccrualStartFromJoiningDate);
            entity.Property(x => x.AutoAccrual).HasDefaultValue(true);
            entity.Property(x => x.AdjustOnLeaveTaken).HasDefaultValue(true);
            entity.Property(x => x.CarryForward).HasDefaultValue(false);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.HrUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Attendance>(entity =>
        {
            entity.HasIndex(x => new { x.EmployeeId, x.AttendanceDate }).IsUnique();
            entity.HasIndex(x => x.AttendanceDate);
            entity.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<LeaveRequest>(entity =>
        {
            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.LeaveType)
                .WithMany()
                .HasForeignKey(x => x.LeaveTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => x.Status);
            entity.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(150).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(150).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(255).IsRequired();
            entity.Property(x => x.Role).HasMaxLength(50).IsRequired();
            entity.Property(x => x.CompanyName).HasMaxLength(150);
            entity.Property(x => x.Permissions).HasMaxLength(500);
            entity.Property(x => x.AllowEmployeeBiometric).HasDefaultValue(true);
            entity.Property(x => x.AllowEmployeeWebPunch).HasDefaultValue(true);
            entity.Property(x => x.AllowEmployeeDesktop).HasDefaultValue(true);
            entity.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
            entity.Property(x => x.RowVersion).IsRowVersion();
            entity.HasIndex(x => x.Email).IsUnique();
            entity.HasIndex(x => x.Role);
        });

        modelBuilder.Entity<ContactMessage>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(150).IsRequired();
            entity.Property(x => x.Phone).HasMaxLength(20);
            entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Message).IsRequired();
            entity.Property(x => x.CreatedAt).IsRequired();
        });

        modelBuilder.Entity<OnboardingRecord>(entity =>
        {
            entity.Property(x => x.Phone).HasMaxLength(20);
        });

        modelBuilder.Entity<Payroll>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => new { x.EmployeeId, x.Month, x.Year }).IsUnique();
            entity.HasIndex(x => x.HrUserId);

            entity.Property(x => x.BasicSalary).HasColumnType("decimal(18,2)");
            entity.Property(x => x.HRA).HasColumnType("decimal(18,2)");
            entity.Property(x => x.OtherAllowances).HasColumnType("decimal(18,2)");
            entity.Property(x => x.Deductions).HasColumnType("decimal(18,2)");
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Remarks).HasMaxLength(500);
            entity.Property(x => x.CustomFieldsJson).HasColumnType("nvarchar(max)");
            entity.Property(x => x.RowVersion).IsRowVersion();

            entity.Ignore(x => x.NetSalary);
            entity.Ignore(x => x.MonthName);
            entity.Ignore(x => x.SlipNo);
            entity.Ignore(x => x.CustomFields);
            entity.Ignore(x => x.CustomEarningsTotal);
            entity.Ignore(x => x.CustomDeductionsTotal);
            entity.Ignore(x => x.TotalEarnings);
            entity.Ignore(x => x.TotalDeductions);
        });

        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.CreatedAtUtc);
            entity.HasIndex(x => x.Action);
            entity.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<HrInvitation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.Email);
        });

        modelBuilder.Entity<DesktopWorkLog>(entity =>
        {
            entity.ToTable("DesktopWorkLogs", t => t.ExcludeFromMigrations());
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.WorkDate }).IsUnique();
        });

        modelBuilder.Entity<AppraisalNotification>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.EmployeeId, x.AppraisalYear }).IsUnique();
            entity.HasIndex(x => x.HrUserId);
            entity.HasIndex(x => x.MilestoneDate);
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
            entity.Property(x => x.EmployeeMessage).HasMaxLength(600).IsRequired();
            entity.Property(x => x.HrMessage).HasMaxLength(600).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
        });

        modelBuilder.Entity<PerformanceAppraisal>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne(x => x.AppraisalNotification)
                .WithMany()
                .HasForeignKey(x => x.AppraisalNotificationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => x.AppraisalNotificationId).IsUnique();
            entity.HasIndex(x => new { x.EmployeeId, x.AppraisalYear }).IsUnique();
            entity.HasIndex(x => x.HrUserId);
            entity.HasIndex(x => x.Status);
            entity.Property(x => x.Status).HasMaxLength(40).IsRequired();
            entity.Property(x => x.RecommendedIncrementPercent).HasColumnType("decimal(5,2)");
        });

        modelBuilder.Entity<LeaveCategoryPolicySetting>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.HrUserId, x.EmployeeCategory }).IsUnique();
            entity.Property(x => x.EmployeeCategory).HasMaxLength(50).IsRequired();
            entity.Property(x => x.AccrualFrequency).HasMaxLength(20).HasDefaultValue(DomainStatusNames.AccrualFrequencyMonthly);
            entity.Property(x => x.AccrualStart).HasMaxLength(30).HasDefaultValue(DomainStatusNames.AccrualStartFromJoiningDate);
            entity.Property(x => x.AutoAccrual).HasDefaultValue(true);
            entity.Property(x => x.AdjustOnLeaveTaken).HasDefaultValue(true);
            entity.Property(x => x.CarryForward).HasDefaultValue(false);
        });

        modelBuilder.Entity<EmployeeLeaveBalance>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.EmployeeId, x.LeaveTypeId, x.Year }).IsUnique();
            entity.HasIndex(x => x.LeaveTypeId);
            entity.Property(x => x.AccruedDays).HasColumnType("decimal(8,2)");
            entity.Property(x => x.CarriedForwardDays).HasColumnType("decimal(8,2)");
            entity.Property(x => x.ManualAdjustmentDays).HasColumnType("decimal(8,2)");
            entity.Property(x => x.UsedDays).HasColumnType("decimal(8,2)");
            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.LeaveType)
                .WithMany()
                .HasForeignKey(x => x.LeaveTypeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaveBalanceTransaction>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.EmployeeId, x.LeaveTypeId, x.Year });
            entity.HasIndex(x => new { x.EmployeeId, x.LeaveTypeId, x.Year, x.Month, x.TransactionType });
            entity.HasIndex(x => x.LeaveRequestId);
            entity.Property(x => x.TransactionType).HasMaxLength(40).IsRequired();
            entity.Property(x => x.DaysDelta).HasColumnType("decimal(8,2)");
            entity.Property(x => x.BalanceAfter).HasColumnType("decimal(8,2)");
            entity.Property(x => x.Notes).HasMaxLength(300);
            entity.Property(x => x.CreatedBy).HasMaxLength(120);
            entity.HasOne(x => x.Employee)
                .WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.LeaveType)
                .WithMany()
                .HasForeignKey(x => x.LeaveTypeId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
