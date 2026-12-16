using System.Reflection;
using System.Security.Claims;
using Xunit;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Controllers;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Tests;

public class AppraisalNotificationTests
{
    [Fact]
    public async Task AppraisalService_TriggersAutomaticallyAtExact365Days_ForBothEmployeeAndHr_WithoutDuplicates()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.app@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        // Joining date = 2025-12-16
        var emp365 = new Employee
        {
            EmployeeCode = "EMP-APP-1",
            FirstName = "Neha",
            LastName = "Kapoor",
            Email = "neha.k@test.local",
            Department = "IT",
            Designation = "Developer",
            JoiningDate = new DateTime(2025, 12, 16),
            HrUserId = hr.Id,
            IsActive = true
        };
        var inactiveEmp = new Employee
        {
            EmployeeCode = "EMP-APP-2",
            FirstName = "Old",
            LastName = "User",
            Email = "old@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = new DateTime(2024, 1, 1),
            HrUserId = hr.Id,
            IsActive = false
        };
        db.Employees.AddRange(emp365, inactiveEmp);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);

        // Day 364 (2026-12-15 12:00 IST = 06:30 UTC) -> not yet 365 days
        var day364Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 6, 30, 0, TimeSpan.Zero));
        var svcDay364 = new AppraisalNotificationService(uow, day364Time);
        var created364 = await svcDay364.EnsureDueAppraisalNotificationsAsync(hr.Id);
        Assert.Equal(0, created364);
        Assert.Empty(db.AppraisalNotifications);

        // Day 365 (2026-12-16 12:00 IST = 06:30 UTC) -> automatically triggered!
        var day365Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var svcDay365 = new AppraisalNotificationService(uow, day365Time);
        var created365 = await svcDay365.EnsureDueAppraisalNotificationsAsync(hr.Id);
        Assert.Equal(1, created365);

        // Running again must not create duplicate notifications
        var duplicateRun = await svcDay365.EnsureDueAppraisalNotificationsAsync(hr.Id);
        Assert.Equal(0, duplicateRun);

        var empNotifications = await svcDay365.GetNotificationsForEmployeeAsync(emp365.Id);
        var hrNotifications = await svcDay365.GetNotificationsForHrAsync(hr.Id);

        var note = Assert.Single(empNotifications);
        Assert.Single(hrNotifications);
        Assert.Equal(1, note.AppraisalYear);
        Assert.Equal(365, note.DaysCompleted);
        Assert.Equal(new DateTime(2026, 12, 16), note.MilestoneDate);
        Assert.False(note.IsReadByEmployee);
        Assert.False(note.IsReadByHr);
        Assert.Contains("365 days", note.EmployeeMessage);
        Assert.Contains("Neha Kapoor", note.HrMessage);

        // Employee marks read -> HR still sees unread until HR reads
        var empReadRes = await svcDay365.MarkAsReadByEmployeeAsync(note.Id, emp365.Id);
        Assert.True(empReadRes.Success);
        Assert.Equal(0, await svcDay365.GetUnreadCountForEmployeeAsync(emp365.Id));
        Assert.Equal(1, await svcDay365.GetUnreadCountForHrAsync(hr.Id));

        // HR marks completed -> marks HR read + Completed status
        var hrDoneRes = await svcDay365.MarkAppraisalCompletedAsync(note.Id, hr.Id);
        Assert.True(hrDoneRes.Success);
        Assert.Equal(0, await svcDay365.GetUnreadCountForHrAsync(hr.Id));
        Assert.Equal(AppraisalNotificationService.StatusCompleted, note.Status);

        // Year 2 (730 days) triggers automatically when day 730 arrives
        var day730Time = new FakeTimeProvider(new DateTimeOffset(2027, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var svcDay730 = new AppraisalNotificationService(uow, day730Time);
        var created730 = await svcDay730.EnsureDueAppraisalNotificationsAsync(hr.Id);
        Assert.Equal(1, created730);
        Assert.Equal(2, (await svcDay730.GetNotificationsForEmployeeAsync(emp365.Id)).Count);
    }

    [Fact]
    public async Task AppraisalNotificationController_EnforcesTenantAndEmployeeIsolation_AndAuthorizesCompletion()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr1.appctrl@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr2.appctrl@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var emp1 = new Employee
        {
            EmployeeCode = "AC-1",
            FirstName = "Asha",
            LastName = "Patel",
            Email = "asha@test.local",
            Department = "Sales",
            Designation = "Exec",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr1.Id,
            IsActive = true
        };
        var emp2 = new Employee
        {
            EmployeeCode = "AC-2",
            FirstName = "Vikram",
            LastName = "Rao",
            Email = "vikram@test.local",
            Department = "Ops",
            Designation = "Lead",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr2.Id,
            IsActive = true
        };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var appraisalSvc = new AppraisalNotificationService(uow, fixedTime);
        var employeeSvc = new EmployeeService(uow);

        await appraisalSvc.EnsureDueAppraisalNotificationsAsync(null);
        var emp1Note = db.AppraisalNotifications.Single(x => x.EmployeeId == emp1.Id);
        var emp2Note = db.AppraisalNotifications.Single(x => x.EmployeeId == emp2.Id);

        var ctrl = new AppraisalNotificationController(appraisalSvc, employeeSvc, fixedTime);

        // Employee 1 sees only own notifications and cannot mark Employee 2's notification as read
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "501"),
                    new Claim(ClaimTypes.Email, "asha@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                    new Claim("OrgId", hr1.Id.ToString())
                }, "TestAuth"))
            }
        };

        var empView = Assert.IsType<ViewResult>(await ctrl.Index());
        var empList = Assert.IsAssignableFrom<IEnumerable<AppraisalNotification>>(empView.Model).ToList();
        Assert.Single(empList);
        Assert.Equal(emp1.Id, empList[0].EmployeeId);

        await ctrl.MarkRead(emp2Note.Id);
        Assert.False(db.AppraisalNotifications.Single(x => x.Id == emp2Note.Id).IsReadByEmployee);

        // HR 1 cannot mark HR 2's notification as completed
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, hr1.Id.ToString()),
                    new Claim(ClaimTypes.Email, hr1.Email),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
                    new Claim("OrgId", hr1.Id.ToString())
                }, "TestAuth"))
            }
        };

        var hrView = Assert.IsType<ViewResult>(await ctrl.Index());
        var hrList = Assert.IsAssignableFrom<IEnumerable<AppraisalNotification>>(hrView.Model).ToList();
        Assert.Single(hrList);
        Assert.Equal(emp1Note.Id, hrList[0].Id);

        await ctrl.MarkCompleted(emp2Note.Id);
        Assert.Equal(AppraisalNotificationService.StatusDue, db.AppraisalNotifications.Single(x => x.Id == emp2Note.Id).Status);

        var markCompletedMethod = typeof(AppraisalNotificationController).GetMethod(nameof(AppraisalNotificationController.MarkCompleted));
        var authAttr = markCompletedMethod?.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authAttr);
        Assert.Equal("Admin,HR", authAttr!.Roles);
    }

    [Fact]
    public async Task AppraisalService_ReturnsUpcomingMilestonesWithin30Days()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.up@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        // Reference today: 2026-12-16 -> joining 2025-12-26 is 355 days ago => 10 days remaining until 365 days!
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        db.Employees.Add(new Employee
        {
            EmployeeCode = "UP-1",
            FirstName = "Kabir",
            LastName = "Sen",
            Email = "kabir@test.local",
            Department = "Design",
            Designation = "Designer",
            JoiningDate = new DateTime(2025, 12, 26),
            HrUserId = hr.Id,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var svc = new AppraisalNotificationService(new UnitOfWork(db), fixedTime);
        var upcoming = await svc.GetUpcomingMilestonesForHrAsync(hr.Id, withinDays: 30);

        var item = Assert.Single(upcoming);
        Assert.Equal("Kabir Sen", item.EmployeeName);
        Assert.Equal(10, item.DaysRemaining);
        Assert.Equal(1, item.UpcomingYear);
    }

    [Fact]
    public async Task PerformanceAppraisalWorkflow_SupportsEmployeeDraftAndSubmit_HrReviewAndCompletion_AndStatusTracking()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.wf@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "WF-1",
            FirstName = "Meera",
            LastName = "Joshi",
            Email = "meera@test.local",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = new DateTime(2025, 12, 16),
            HrUserId = hr.Id,
            IsActive = true
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var notifSvc = new AppraisalNotificationService(uow, fixedTime);
        var workflowSvc = new PerformanceAppraisalService(uow, notifSvc, fixedTime);

        await notifSvc.EnsureDueAppraisalNotificationsAsync(hr.Id);
        var empWfInitial = Assert.Single(await workflowSvc.GetEmployeeWorkflowAsync(emp.Id));
        Assert.Equal(PerformanceAppraisalService.StatusPendingSubmission, empWfInitial.EffectiveStatus);
        var notifId = empWfInitial.Notification.Id;

        // 1. Save Draft
        var draftRes = await workflowSvc.SaveOrSubmitSelfAppraisalAsync(notifId, emp.Id, new PerformanceAppraisal
        {
            KeyAchievements = "Delivered attendance sync",
            GoalsCompleted = "Automated reports",
            SelfRating = 4
        }, submitFinal: false);
        Assert.True(draftRes.Success);
        Assert.Equal(PerformanceAppraisalService.StatusDraft, draftRes.Data!.Status);

        var wfDraft = Assert.Single(await workflowSvc.GetEmployeeWorkflowAsync(emp.Id));
        Assert.Equal(PerformanceAppraisalService.StatusDraft, wfDraft.EffectiveStatus);

        // HR cannot review a Draft before employee submits
        var prematureReview = await workflowSvc.SaveHrReviewAsync(draftRes.Data.Id, hr.Id, hr.Id, "HR", 4, "Too early", null, null, true);
        Assert.False(prematureReview.Success);

        // 2. Submit Self-Appraisal
        var submitRes = await workflowSvc.SaveOrSubmitSelfAppraisalAsync(notifId, emp.Id, new PerformanceAppraisal
        {
            KeyAchievements = "Delivered full biometric sync + payroll slips",
            GoalsCompleted = "Completed all Q1-Q4 deliverables",
            Strengths = "Ownership and debugging",
            AreasForImprovement = "System design scale",
            FutureGoals = "Lead backend architecture",
            SelfRating = 4,
            EmployeeComments = "Looking forward to feedback"
        }, submitFinal: true);
        Assert.True(submitRes.Success);
        Assert.Equal(PerformanceAppraisalService.StatusSubmitted, submitRes.Data!.Status);
        Assert.NotNull(submitRes.Data.SubmittedAtUtc);

        // Employee cannot modify after submission
        var lockedRes = await workflowSvc.SaveOrSubmitSelfAppraisalAsync(notifId, emp.Id, new PerformanceAppraisal
        {
            KeyAchievements = "Changed",
            GoalsCompleted = "Changed",
            SelfRating = 5
        }, submitFinal: true);
        Assert.False(lockedRes.Success);

        // 3. HR marks Under Review, then Completes Review
        var underReviewRes = await workflowSvc.SaveHrReviewAsync(
            submitRes.Data.Id, hr.Id, hr.Id, "HR Lead", 5, "Strong delivery this year.", "Exceeds Expectations", null, finalizeReview: false);
        Assert.True(underReviewRes.Success);
        Assert.Equal(PerformanceAppraisalService.StatusUnderReview, underReviewRes.Data!.Status);

        var hrWfReviewing = Assert.Single(await workflowSvc.GetHrWorkflowAsync(hr.Id, "review"));
        Assert.Equal(PerformanceAppraisalService.StatusUnderReview, hrWfReviewing.EffectiveStatus);

        var completedRes = await workflowSvc.SaveHrReviewAsync(
            submitRes.Data.Id, hr.Id, hr.Id, "HR Lead", 5, "Outstanding annual performance.", "Increment Recommended", 12.5m, finalizeReview: true);
        Assert.True(completedRes.Success);
        Assert.Equal(PerformanceAppraisalService.StatusCompleted, completedRes.Data!.Status);
        Assert.Equal(5, completedRes.Data.HrRating);
        Assert.Equal(12.5m, completedRes.Data.RecommendedIncrementPercent);

        // Both Employee and HR workflows now reflect Completed, and employee is notified of completion
        var empWfDone = Assert.Single(await workflowSvc.GetEmployeeWorkflowAsync(emp.Id));
        Assert.Equal(PerformanceAppraisalService.StatusCompleted, empWfDone.EffectiveStatus);
        Assert.True(empWfDone.IsCompleted);
        Assert.False(empWfDone.Notification.IsReadByEmployee);
    }

    [Fact]
    public async Task PerformanceAppraisalController_EnforcesEmployeeAndTenantIsolation()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr1.pa@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr2.pa@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var emp1 = new Employee
        {
            EmployeeCode = "PA-1", FirstName = "Emp", LastName = "One", Email = "emp1.pa@test.local",
            Department = "IT", Designation = "Dev", JoiningDate = new DateTime(2025, 1, 1), HrUserId = hr1.Id, IsActive = true
        };
        var emp2 = new Employee
        {
            EmployeeCode = "PA-2", FirstName = "Emp", LastName = "Two", Email = "emp2.pa@test.local",
            Department = "Sales", Designation = "Exec", JoiningDate = new DateTime(2025, 1, 1), HrUserId = hr2.Id, IsActive = true
        };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var notifSvc = new AppraisalNotificationService(uow, fixedTime);
        var wfSvc = new PerformanceAppraisalService(uow, notifSvc, fixedTime);
        var empSvc = new EmployeeService(uow);

        await notifSvc.EnsureDueAppraisalNotificationsAsync(null);
        var n1 = db.AppraisalNotifications.Single(x => x.EmployeeId == emp1.Id);
        var n2 = db.AppraisalNotifications.Single(x => x.EmployeeId == emp2.Id);

        // Submit appraisal for emp2
        var sub2 = await wfSvc.SaveOrSubmitSelfAppraisalAsync(n2.Id, emp2.Id, new PerformanceAppraisal
        {
            KeyAchievements = "Sales milestone",
            GoalsCompleted = "Hit quota",
            SelfRating = 4
        }, submitFinal: true);
        Assert.True(sub2.Success);

        var ctrl = new PerformanceAppraisalController(wfSvc, empSvc);

        // Employee 1 cannot submit on Employee 2's notification or view Employee 2's details
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "901"),
                    new Claim(ClaimTypes.Email, emp1.Email),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                    new Claim("OrgId", hr1.Id.ToString())
                }, "TestAuth"))
            }
        };

        var crossSubmit = await ctrl.Submit(n2.Id, new PerformanceAppraisal { KeyAchievements = "Hack", GoalsCompleted = "Hack", SelfRating = 5 });
        Assert.IsType<ViewResult>(crossSubmit);
        Assert.False(ctrl.ModelState.IsValid);

        var crossDetails = await ctrl.Details(sub2.Data!.Id);
        Assert.IsType<NotFoundResult>(crossDetails);

        // HR 1 cannot review HR 2's appraisal
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, hr1.Id.ToString()),
                    new Claim(ClaimTypes.Email, hr1.Email),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
                    new Claim("OrgId", hr1.Id.ToString())
                }, "TestAuth"))
            }
        };

        var crossReviewGet = await ctrl.Review(sub2.Data.Id);
        Assert.IsType<NotFoundResult>(crossReviewGet);

        var reviewAttr = typeof(PerformanceAppraisalController).GetMethod(nameof(PerformanceAppraisalController.Review), new[] { typeof(int) })?
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(reviewAttr);
        Assert.Equal("Admin,HR", reviewAttr!.Roles);
    }

    [Fact]
    public async Task AppraisalService_UsesLastAppraisalDate_AndSupportsHrIncreaseDecreaseSchedule()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr1.adj@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr2.adj@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        // Employee joined in 2023, but had LastAppraisalDate on 2026-06-01 (only 198 days ago on 2026-12-16)
        var emp1 = new Employee
        {
            EmployeeCode = "ADJ-1",
            FirstName = "Ritu",
            LastName = "Verma",
            Email = "ritu@test.local",
            Department = "Finance",
            Designation = "Analyst",
            JoiningDate = new DateTime(2023, 1, 10),
            LastAppraisalDate = new DateTime(2026, 6, 1),
            HrUserId = hr1.Id,
            IsActive = true
        };
        var emp2 = new Employee
        {
            EmployeeCode = "ADJ-2",
            FirstName = "Kunal",
            LastName = "Shah",
            Email = "kunal@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr2.Id,
            IsActive = true
        };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var notifSvc = new AppraisalNotificationService(uow, fixedTime);
        var empSvc = new EmployeeService(uow);
        var auditSvc = new AuditLogService(new AuditLogRepository(db), fixedTime);

        // 1. LastAppraisalDate 2026-06-01 -> next milestone is 2027-06-01, NOT due on 2026-12-16
        await notifSvc.EnsureDueAppraisalNotificationsAsync(hr1.Id);
        Assert.Empty(await notifSvc.GetNotificationsForHrAsync(hr1.Id));

        var empCtrl = new EmployeeController(empSvc, auditSvc, null, notifSvc);
        empCtrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, hr1.Id.ToString()),
                    new Claim(ClaimTypes.Email, hr1.Email),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
                    new Claim("Permissions", PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleHR)),
                    new Claim("OrgId", hr1.Id.ToString())
                }, "TestAuth"))
            }
        };

        // 2. HR decreases Appraisal Date to today (2026-12-16) -> notification triggers immediately!
        await empCtrl.AdjustAppraisalDate(emp1.Id, customAppraisalDate: new DateTime(2026, 12, 16));
        var triggeredNotes = await notifSvc.GetNotificationsForHrAsync(hr1.Id);
        var note = Assert.Single(triggeredNotes);
        Assert.Equal(new DateTime(2026, 12, 16), note.MilestoneDate);

        // 3. HR increases Appraisal Date by +7 days (2026-12-23) -> pending Due notification is postponed/cleared
        await empCtrl.AdjustAppraisalDate(emp1.Id, daysDelta: 7);
        var afterIncreaseEmp = await empSvc.GetEmployeeByIdAsync(emp1.Id);
        Assert.Equal(new DateTime(2026, 12, 23), afterIncreaseEmp!.NextAppraisalDate);
        Assert.Empty(await notifSvc.GetNotificationsForHrAsync(hr1.Id));

        // 4. HR decreases back by -7 days (2026-12-16) -> triggers again!
        await empCtrl.AdjustAppraisalDate(emp1.Id, daysDelta: -7);
        var reTriggered = await notifSvc.GetNotificationsForHrAsync(hr1.Id);
        Assert.Single(reTriggered);

        // 5. Cross-tenant HR1 cannot adjust Org 2 employee's appraisal date
        var crossRes = await empCtrl.AdjustAppraisalDate(emp2.Id, daysDelta: -5);
        Assert.IsType<NotFoundResult>(crossRes);
    }
}
