using System.Reflection;
using System.Security.Claims;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Module4ResolutionAndDisputeTests
{
    private static readonly byte[] ValidJpegBytes =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public TestTimeProvider(DateTimeOffset initialUtc)
        {
            _utcNow = initialUtc;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private static ClaimsPrincipal CreateClaimsPrincipal(
        string userId,
        string name,
        string email,
        UserRole role,
        string? departmentId = null,
        string? departmentName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, role.ToString())
        };

        if (!string.IsNullOrEmpty(departmentId))
        {
            claims.Add(new Claim("DepartmentId", departmentId));
        }

        if (!string.IsNullOrEmpty(departmentName))
        {
            claims.Add(new Claim("DepartmentName", departmentName));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuthentication"));
    }

    private static IFormFile CreateJpegFormFile(string fileName)
    {
        var stream = new MemoryStream(ValidJpegBytes);
        return new FormFile(stream, 0, ValidJpegBytes.Length, "Files", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg"
        };
    }

    private static (
        ComplaintWorkflowService Workflow,
        NotificationService Notifications,
        EvidenceService Evidence,
        GlassDeskDbContext Context,
        TestTimeProvider Clock,
        string TempRoot) CreateModule4Stack(DateTimeOffset? initialUtc = null)
    {
        var mongoSettings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var tempRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_M4_Tests_{Guid.NewGuid():N}");
        var storageOptions = Options.Create(new EvidenceStorageSettings
        {
            RootPath = tempRoot,
            MaxFileSizeBytes = 10 * 1024 * 1024,
            MaxFilesPerRequest = 5,
            MaxFilesPerComplaint = 20
        });

        var context = new GlassDeskDbContext(mongoSettings);
        var loggerFactory = LoggerFactory.Create(b => { });
        var storage = new LocalProtectedEvidenceStorage(tempRoot);
        var clock = new TestTimeProvider(initialUtc ?? DateTimeOffset.UtcNow);

        var notificationService = new NotificationService(context, loggerFactory.CreateLogger<NotificationService>());
        var evidenceService = new EvidenceService(context, storage, storageOptions, loggerFactory.CreateLogger<EvidenceService>());
        var workflowService = new ComplaintWorkflowService(
            context,
            loggerFactory.CreateLogger<ComplaintWorkflowService>(),
            notificationService,
            evidenceService,
            clock);

        return (workflowService, notificationService, evidenceService, context, clock, tempRoot);
    }

    private static async Task CleanupAsync(GlassDeskDbContext context, string complaintId, string tempRoot)
    {
        await context.Complaints.DeleteOneAsync(c => c.Id == complaintId);
        await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaintId);
        await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaintId);
        await context.EvidenceAttachments.DeleteManyAsync(e => e.ComplaintId == complaintId);
        await context.ComplaintFeedbacks.DeleteManyAsync(f => f.ComplaintId == complaintId);

        if (Directory.Exists(tempRoot))
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Resolution_ValidSubmission_ByAssignedOfficer_ShouldTransitionToAwaitingCitizenReviewAndNotify()
    {
        var (workflow, notifications, evidence, context, clock, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var citizenId = $"cit_m4_res_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-RES-{Guid.NewGuid():N}"[..18],
            CitizenId = citizenId,
            Title = "Resolution Submission Test",
            Description = "Testing authorized Department Officer resolution submission.",
            ApproximateArea = "Sector F-8",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            AcknowledgedAtUtc = DateTime.UtcNow.AddHours(-2),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-4)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var officer = CreateClaimsPrincipal("off_res", "Lead Officer", "lead@glassdesk.local", UserRole.DepartmentOfficer, dept.Id, dept.Name);

            // Upload mandatory ResolutionEvidence
            var upload = await evidence.UploadEvidenceAsync(
                new UploadEvidenceInput(complaint.Id, EvidenceType.ResolutionEvidence, false, "Fixed site photo",
                    new[] { CreateJpegFormFile("resolution_proof.jpg") }),
                officer);
            Assert.True(upload.Success);

            var expectedSubmitTime = clock.GetUtcNow().UtcDateTime;
            var result = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "Replaced broken valve and verified water pressure.", "Internal sign-off #442"),
                officer);

            Assert.True(result.Success);
            Assert.Equal(ComplaintStatus.AwaitingCitizenReview, result.Value!.Status);
            Assert.Equal("Replaced broken valve and verified water pressure.", result.Value.ResolutionSummary);
            Assert.Equal(expectedSubmitTime.AddDays(7), result.Value.ReviewDeadlineUtc);

            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id && a.ActionType == "Resolution Submitted")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);
            Assert.Equal(ComplaintStatus.InProgress, action.FromStatus);
            Assert.Equal(ComplaintStatus.AwaitingCitizenReview, action.ToStatus);
            Assert.Equal("Internal sign-off #442", action.InternalNotes);

            var citizenPrincipal = CreateClaimsPrincipal(citizenId, "Citizen", "c@glassdesk.local", UserRole.Citizen);
            var citizenNotifs = await notifications.GetUserNotificationsAsync(citizenPrincipal);
            Assert.Single(citizenNotifs);
            Assert.Equal("ResolutionSubmitted", citizenNotifs[0].NotificationType);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Resolution_WrongDepartmentMissingSummaryOrMissingEvidence_ShouldBeRejected()
    {
        var (workflow, _, evidence, context, _, tempRoot) = CreateModule4Stack();
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);

        var assignedDept = depts[0];
        var otherDept = depts[1];

        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-VAL-{Guid.NewGuid():N}"[..18],
            CitizenId = "cit_val",
            Title = "Resolution Validation Guard Test",
            Description = "Ensuring wrong officer, short summary, and missing resolution evidence fail.",
            ApproximateArea = "Sector G-6",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = assignedDept.Id,
            AssignedDepartmentName = assignedDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var assignedOfficer = CreateClaimsPrincipal("off_ok", "Assigned", "ok@glassdesk.local", UserRole.DepartmentOfficer, assignedDept.Id, assignedDept.Name);
            var wrongOfficer = CreateClaimsPrincipal("off_bad", "Wrong", "bad@glassdesk.local", UserRole.DepartmentOfficer, otherDept.Id, otherDept.Name);

            // 1. Wrong department denied
            var wrongDeptResult = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "Valid resolution summary text from wrong dept."),
                wrongOfficer);
            Assert.False(wrongDeptResult.Success);
            Assert.Contains("another department", wrongDeptResult.ErrorMessage);

            // 2. Missing/short resolution summary rejected
            var shortSummaryResult = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "short"),
                assignedOfficer);
            Assert.False(shortSummaryResult.Success);
            Assert.Contains("at least 10 characters", shortSummaryResult.ErrorMessage);

            // 3. Missing resolution evidence rejected (even if operational evidence exists)
            await evidence.UploadEvidenceAsync(
                new UploadEvidenceInput(complaint.Id, EvidenceType.DepartmentOperational, false, "Operational only",
                    new[] { CreateJpegFormFile("operational.jpg") }),
                assignedOfficer);

            var missingEvidenceResult = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "Completed field work without attaching resolution proof."),
                assignedOfficer);
            Assert.False(missingEvidenceResult.Success);
            Assert.Contains("Resolution evidence is mandatory", missingEvidenceResult.ErrorMessage);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task CitizenReview_AcceptAndDispute_AuthorizationOwnershipValidationAndConcurrency_ShouldEnforceRules()
    {
        var (workflow, notifications, _, context, _, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var ownerId = $"cit_rev_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-REV-{Guid.NewGuid():N}"[..18],
            CitizenId = ownerId,
            Title = "Citizen Review Decision Test",
            Description = "Testing accept, dispute reason requirement, ownership, and duplicate protection.",
            ApproximateArea = "Sector I-8",
            Status = ComplaintStatus.AwaitingCitizenReview,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            ResolutionSummary = "Repaired street light circuit.",
            ResolutionSubmittedAtUtc = DateTime.UtcNow.AddHours(-1),
            ReviewDeadlineUtc = DateTime.UtcNow.AddDays(7),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-1)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var owner = CreateClaimsPrincipal(ownerId, "Owner", "own@glassdesk.local", UserRole.Citizen);
            var otherCitizen = CreateClaimsPrincipal("other_cit", "Other", "other@glassdesk.local", UserRole.Citizen);
            var officer = CreateClaimsPrincipal("off_01", "Officer", "o@glassdesk.local", UserRole.DepartmentOfficer, dept.Id, dept.Name);

            // 1. Unauthorized role & wrong citizen denied
            Assert.False((await workflow.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id), officer)).Success);
            Assert.False((await workflow.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id), otherCitizen)).Success);
            Assert.False((await workflow.DisputeResolutionAsync(new DisputeResolutionInput(complaint.Id, "Unauthorized dispute attempt."), otherCitizen)).Success);

            // 2. Citizen dispute requires >= 10 char reason
            var shortDispute = await workflow.DisputeResolutionAsync(new DisputeResolutionInput(complaint.Id, "bad fix"), owner);
            Assert.False(shortDispute.Success);
            Assert.Contains("at least 10 characters", shortDispute.ErrorMessage);

            // 3. Concurrent accept + dispute -> exactly 1 succeeds, 1 fails cleanly
            var acceptTask = workflow.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id, "Looks good"), owner);
            var disputeTask = workflow.DisputeResolutionAsync(new DisputeResolutionInput(complaint.Id, "Street light still flickers at night."), owner);
            var results = await Task.WhenAll(acceptTask, disputeTask);

            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));

            // 4. Subsequent duplicate decision fails
            var duplicateAccept = await workflow.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id), owner);
            Assert.False(duplicateAccept.Success);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task CitizenReview_AcceptResolution_ShouldCloseAndNotifyDepartment()
    {
        var (workflow, _, _, context, _, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var ownerId = $"cit_acc_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-ACC-{Guid.NewGuid():N}"[..18],
            CitizenId = ownerId,
            Title = "Accept Resolution Test",
            Description = "Verifying citizen acceptance transitions to ResolvedCitizenConfirmed.",
            ApproximateArea = "Sector G-11",
            Status = ComplaintStatus.AwaitingCitizenReview,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            ResolutionSummary = "Road pothole patched.",
            ResolutionSubmittedAtUtc = DateTime.UtcNow.AddHours(-2),
            ReviewDeadlineUtc = DateTime.UtcNow.AddDays(7),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-1)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var owner = CreateClaimsPrincipal(ownerId, "Owner", "own@glassdesk.local", UserRole.Citizen);
            var result = await workflow.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id, "Patch looks solid."), owner);

            Assert.True(result.Success);
            Assert.Equal(ComplaintStatus.ResolvedCitizenConfirmed, result.Value!.Status);
            Assert.NotNull(result.Value.ClosedAtUtc);

            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id && a.ActionType == "Resolution Accepted")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);
            Assert.Equal(ComplaintStatus.ResolvedCitizenConfirmed, action.ToStatus);

            var deptNotifs = await context.Notifications
                .Find(n => n.ComplaintId == complaint.Id && n.NotificationType == "ResolutionAccepted")
                .ToListAsync();
            Assert.NotEmpty(deptNotifs);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task NoResponseDeadline_ShouldNotCloseEarly_ShouldCloseAfter7Days_AndPreventDuplicates()
    {
        var startUtc = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var (workflow, _, evidence, context, clock, tempRoot) = CreateModule4Stack(startUtc);
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var citizenId = $"cit_exp_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-EXP-{Guid.NewGuid():N}"[..18],
            CitizenId = citizenId,
            Title = "7-Day Expiry Test",
            Description = "Testing deterministic TimeProvider 7-day auto-closure.",
            ApproximateArea = "Sector F-10",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            CreatedAtUtc = startUtc.UtcDateTime.AddDays(-1)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var officer = CreateClaimsPrincipal("off_exp", "Officer", "o@glassdesk.local", UserRole.DepartmentOfficer, dept.Id, dept.Name);
            await evidence.UploadEvidenceAsync(
                new UploadEvidenceInput(complaint.Id, EvidenceType.ResolutionEvidence, false, null,
                    new[] { CreateJpegFormFile("done.jpg") }),
                officer);

            var submitRes = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "Work finished and tested thoroughly."),
                officer);
            Assert.True(submitRes.Success);

            // 1. Before 7-day deadline (6 days, 23 hours) -> must NOT close
            clock.Advance(TimeSpan.FromDays(6) + TimeSpan.FromHours(23));
            var earlyClosed = await workflow.ProcessExpiredReviewsAsync();
            Assert.Equal(0, earlyClosed);

            var stillWaiting = await context.Complaints.Find(c => c.Id == complaint.Id).FirstOrDefaultAsync();
            Assert.Equal(ComplaintStatus.AwaitingCitizenReview, stillWaiting!.Status);

            // 2. Past 7-day deadline (+2 hours -> 7 days 1 hour total) -> closes exactly once
            clock.Advance(TimeSpan.FromHours(2));
            var closedCount = await workflow.ProcessExpiredReviewsAsync();
            Assert.True(closedCount >= 1);

            var closedDoc = await context.Complaints.Find(c => c.Id == complaint.Id).FirstOrDefaultAsync();
            Assert.Equal(ComplaintStatus.ClosedNoCitizenResponse, closedDoc!.Status);
            Assert.NotNull(closedDoc.ClosedAtUtc);

            // 3. Re-running sweep does not close again or duplicate history/notifications
            var secondSweep = await workflow.ProcessExpiredReviewsAsync();
            Assert.Equal(0, secondSweep);

            var autoCloseActions = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id && a.ActionType == "Auto-Closed (No Citizen Response)")
                .ToListAsync();
            Assert.Single(autoCloseActions);

            var citizenCloseNotifs = await context.Notifications
                .Find(n => n.ComplaintId == complaint.Id && n.NotificationType == "ClosedNoResponse" && n.TargetRole == UserRole.Citizen)
                .ToListAsync();
            Assert.Single(citizenCloseNotifs);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DisputeAndSupervisorReview_ApproveReopensAndRequiresAckAndFreshEvidence_RejectUpholds()
    {
        var (workflow, notifications, evidence, context, clock, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var citizenId = $"cit_dsp_{Guid.NewGuid():N}"[..20];
        var complaintApprove = new Complaint
        {
            PublicComplaintId = $"GD-M4-DSP1-{Guid.NewGuid():N}"[..18],
            CitizenId = citizenId,
            Title = "Dispute Approved Rework Test",
            Description = "Testing Disputed -> Reopened -> InProgress -> fresh ResolutionEvidence.",
            ApproximateArea = "Sector G-7",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-2)
        };
        var complaintReject = new Complaint
        {
            PublicComplaintId = $"GD-M4-DSP2-{Guid.NewGuid():N}"[..18],
            CitizenId = citizenId,
            Title = "Dispute Rejected Upheld Test",
            Description = "Testing Disputed -> ResolvedSupervisorUpheld.",
            ApproximateArea = "Sector G-8",
            Status = ComplaintStatus.Disputed,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            DisputeReason = "Citizen claims minor cosmetic mark remains.",
            DisputedAtUtc = DateTime.UtcNow.AddHours(-1),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-2)
        };
        await context.Complaints.InsertManyAsync(new[] { complaintApprove, complaintReject });

        try
        {
            var officer = CreateClaimsPrincipal("off_dsp", "Officer", "o@glassdesk.local", UserRole.DepartmentOfficer, dept.Id, dept.Name);
            var citizen = CreateClaimsPrincipal(citizenId, "Citizen", "c@glassdesk.local", UserRole.Citizen);
                        var supervisorUser = await context.Users.Find(u => u.Role == UserRole.Supervisor && u.IsActive).FirstOrDefaultAsync();
            var supervisor = supervisorUser != null
                ? CreateClaimsPrincipal(supervisorUser.Id, supervisorUser.FullName, supervisorUser.Email, UserRole.Supervisor)
                : CreateClaimsPrincipal("sup_dsp", "Supervisor", "s@glassdesk.local", UserRole.Supervisor);

            // Upload ResolutionEvidence #1 -> submit resolution -> citizen disputes
            await evidence.UploadEvidenceAsync(
                new UploadEvidenceInput(complaintApprove.Id, EvidenceType.ResolutionEvidence, false, "Initial proof",
                    new[] { CreateJpegFormFile("old_proof.jpg") }),
                officer);
            await workflow.SubmitResolutionAsync(new SubmitResolutionInput(complaintApprove.Id, "Initial repair claimed finished."), officer);
            var disputeRes = await workflow.DisputeResolutionAsync(
                new DisputeResolutionInput(complaintApprove.Id, "Leak returned within two hours after repair."),
                citizen);
            Assert.True(disputeRes.Success);
            Assert.Equal(ComplaintStatus.Disputed, disputeRes.Value!.Status);

            // Supervisor notification exists (without breaking Module 2 transfer rule)
            var supNotifs = await notifications.GetUserNotificationsAsync(supervisor);
            Assert.Contains(supNotifs, n => n.ComplaintId == complaintApprove.Id && n.NotificationType == "DisputeReviewRequired");

            // Non-Supervisor denied; empty decision reason denied
            Assert.False((await workflow.ReviewDisputeAsync(new ReviewDisputeInput(complaintApprove.Id, true, "Valid decision reason text."), officer)).Success);
            Assert.False((await workflow.ReviewDisputeAsync(new ReviewDisputeInput(complaintApprove.Id, true, "short"), supervisor)).Success);

            // Ensure ReopenedAtUtc is strictly after old_proof.jpg UploadedAtUtc
            await Task.Delay(30);
            clock.SetUtcNow(DateTimeOffset.UtcNow);

            // 1. Supervisor APPROVES dispute -> Reopened (clears AcknowledgedAtUtc, sets ReopenedAtUtc)
            var approveRes = await workflow.ReviewDisputeAsync(
                new ReviewDisputeInput(complaintApprove.Id, true, "Photo evidence confirms active seepage; department must rework."),
                supervisor);
            Assert.True(approveRes.Success);
            Assert.Equal(ComplaintStatus.Reopened, approveRes.Value!.Status);
            Assert.NotNull(approveRes.Value.ReopenedAtUtc);
            Assert.Null(approveRes.Value.AcknowledgedAtUtc);

            // Department cannot submit resolution or upload evidence before acknowledging Reopened
            var preAckResolution = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaintApprove.Id, "Trying to resolve before acknowledgment."),
                officer);
            Assert.False(preAckResolution.Success);

            // Department acknowledges Reopened -> InProgress
            var ackReopened = await workflow.AcknowledgeComplaintAsync(
                new AcknowledgeComplaintInput(complaintApprove.Id, "Reopened case acknowledged; crew dispatched."),
                officer);
            Assert.True(ackReopened.Success);
            Assert.Equal(ComplaintStatus.InProgress, ackReopened.Value!.Status);

            // Old pre-dispute ResolutionEvidence is NOT enough anymore
            var staleResAttempt = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaintApprove.Id, "Attempting resolution reusing old pre-dispute photo."),
                officer);
            Assert.False(staleResAttempt.Success);
            Assert.Contains("Fresh resolution evidence is mandatory", staleResAttempt.ErrorMessage);

            // Upload fresh ResolutionEvidence after ReopenedAtUtc -> resolution succeeds while preserving old evidence
            await Task.Delay(30);
            await evidence.UploadEvidenceAsync(
                new UploadEvidenceInput(complaintApprove.Id, EvidenceType.ResolutionEvidence, false, "Post-rework proof",
                    new[] { CreateJpegFormFile("fresh_proof.jpg") }),
                officer);

            clock.SetUtcNow(DateTimeOffset.UtcNow);
            var reworkRes = await workflow.SubmitResolutionAsync(
                new SubmitResolutionInput(complaintApprove.Id, "Re-excavated joint, installed new seal, and pressure-tested."),
                officer);
            Assert.True(reworkRes.Success);
            Assert.Equal(ComplaintStatus.AwaitingCitizenReview, reworkRes.Value!.Status);

            var preservedEvidence = await context.EvidenceAttachments
                .Find(e => e.ComplaintId == complaintApprove.Id && !e.IsDeleted)
                .ToListAsync();
            Assert.Equal(2, preservedEvidence.Count);

            // 2. Supervisor REJECTS dispute -> ResolvedSupervisorUpheld
            var rejectRes = await workflow.ReviewDisputeAsync(
                new ReviewDisputeInput(complaintReject.Id, false, "Submitted evidence confirms structural repair meets municipal standard."),
                supervisor);
            Assert.True(rejectRes.Success);
            Assert.Equal(ComplaintStatus.ResolvedSupervisorUpheld, rejectRes.Value!.Status);
            Assert.NotNull(rejectRes.Value.ClosedAtUtc);
        }
        finally
        {
            await CleanupAsync(context, complaintApprove.Id, tempRoot);
            await CleanupAsync(context, complaintReject.Id, tempRoot);
        }
    }

    [Theory]
    [InlineData(ComplaintStatus.ResolvedCitizenConfirmed)]
    [InlineData(ComplaintStatus.ClosedNoCitizenResponse)]
    [InlineData(ComplaintStatus.ResolvedSupervisorUpheld)]
    [Trait("Category", "Integration")]
    public async Task Reopening_RequestAndSupervisorDecision_ShouldPreservePreviousClosedStatusOnRejectAndReopenOnApprove(
        ComplaintStatus closedStatus)
    {
        var (workflow, _, _, context, _, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var ownerId = $"cit_rop_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-ROP-{Guid.NewGuid():N}"[..18],
            CitizenId = ownerId,
            Title = "Reopening Workflow Test",
            Description = "Testing reopening request from each closed status and rejection restoration.",
            ApproximateArea = "Sector E-7",
            Status = closedStatus,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            ClosedAtUtc = DateTime.UtcNow.AddDays(-2),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-5)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var owner = CreateClaimsPrincipal(ownerId, "Owner", "own@glassdesk.local", UserRole.Citizen);
            var otherCitizen = CreateClaimsPrincipal("other_cit", "Other", "other@glassdesk.local", UserRole.Citizen);
            var supervisor = CreateClaimsPrincipal("sup_rop", "Supervisor", "sup@glassdesk.local", UserRole.Supervisor);

            // Unauthorized citizen denied; short reason denied
            Assert.False((await workflow.RequestReopeningAsync(new RequestReopeningInput(complaint.Id, "Valid reopening reason text."), otherCitizen)).Success);
            Assert.False((await workflow.RequestReopeningAsync(new RequestReopeningInput(complaint.Id, "short"), owner)).Success);

            // Owner requests reopening
            var reqRes = await workflow.RequestReopeningAsync(
                new RequestReopeningInput(complaint.Id, "The drainage blockage recurred after heavy rainfall."),
                owner);
            Assert.True(reqRes.Success);
            Assert.Equal(ComplaintStatus.ReopeningRequested, reqRes.Value!.Status);
            Assert.Equal(closedStatus, reqRes.Value.PreviousClosedStatus);

            // Duplicate reopening request blocked
            Assert.False((await workflow.RequestReopeningAsync(
                new RequestReopeningInput(complaint.Id, "Duplicate reopening request attempt."), owner)).Success);

            // Non-supervisor denied on decision
            Assert.False((await workflow.ReviewReopeningAsync(
                new ReviewReopeningInput(complaint.Id, false, "Unauthorized rejection attempt."), owner)).Success);

            // Reject reopening -> restores EXACT previous closed status
            var rejectRes = await workflow.ReviewReopeningAsync(
                new ReviewReopeningInput(complaint.Id, false, "Inspection confirms recurring issue is in a separate private lot."),
                supervisor);
            Assert.True(rejectRes.Success);
            Assert.Equal(closedStatus, rejectRes.Value!.Status);

            // Citizen can request again -> Supervisor approves -> Reopened
            var secondReq = await workflow.RequestReopeningAsync(
                new RequestReopeningInput(complaint.Id, "Additional municipal storm drain collapse verified at curb."),
                owner);
            Assert.True(secondReq.Success);

            var approveRes = await workflow.ReviewReopeningAsync(
                new ReviewReopeningInput(complaint.Id, true, "Curb collapse confirmed; reopening for municipal repair."),
                supervisor);
            Assert.True(approveRes.Success);
            Assert.Equal(ComplaintStatus.Reopened, approveRes.Value!.Status);
            Assert.Equal(1, approveRes.Value.ReopenCount);
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Feedback_ValidationUniquenessAndPrivacy_ShouldKeepCommentsPrivateAndAggregateOnlyPublic()
    {
        var (workflow, _, _, context, _, tempRoot) = CreateModule4Stack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var ownerId = $"cit_fb_{Guid.NewGuid():N}"[..20];
        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M4-FB-{Guid.NewGuid():N}"[..18],
            CitizenId = ownerId,
            Title = "Feedback Privacy Test",
            Description = "Testing feedback validation, duplicate prevention, and aggregate-only public stats.",
            ApproximateArea = "Sector F-6",
            Status = ComplaintStatus.ResolvedCitizenConfirmed,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            ClosedAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-1)
        };
        await context.Complaints.InsertOneAsync(complaint);

        const string privateFeedbackComment = "PRIVATE_FEEDBACK_COMMENT_DO_NOT_PUBLISH_XYZ";

        try
        {
            var owner = CreateClaimsPrincipal(ownerId, "Owner", "own@glassdesk.local", UserRole.Citizen);
            var otherCitizen = CreateClaimsPrincipal("other_cit", "Other", "other@glassdesk.local", UserRole.Citizen);

            // Invalid rating (0 or 6) rejected
            Assert.False((await workflow.SubmitFeedbackAsync(new SubmitFeedbackInput(complaint.Id, 0, "Invalid"), owner)).Success);
            Assert.False((await workflow.SubmitFeedbackAsync(new SubmitFeedbackInput(complaint.Id, 6, "Invalid"), owner)).Success);

            // Wrong citizen rejected
            Assert.False((await workflow.SubmitFeedbackAsync(new SubmitFeedbackInput(complaint.Id, 5, "Other"), otherCitizen)).Success);

            // Valid feedback succeeds
            var fbResult = await workflow.SubmitFeedbackAsync(
                new SubmitFeedbackInput(complaint.Id, 5, privateFeedbackComment),
                owner);
            Assert.True(fbResult.Success);
            Assert.Equal(5, fbResult.Value!.Rating);

            // Duplicate feedback rejected
            var dupResult = await workflow.SubmitFeedbackAsync(
                new SubmitFeedbackInput(complaint.Id, 1, "Trying to overwrite"),
                owner);
            Assert.False(dupResult.Success);

            // Timeline action never exposes individual comment or rating
            var fbAction = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id && a.ActionType == "Citizen Feedback Submitted")
                .FirstOrDefaultAsync();
            Assert.NotNull(fbAction);
            Assert.DoesNotContain(privateFeedbackComment, fbAction.PublicSummary);
            Assert.DoesNotContain(privateFeedbackComment, fbAction.Reason);

            // HomeController public dashboard model contains aggregate stats only (zero Comment property)
            var homeController = new HomeController(workflow);
            var homeResult = await homeController.Index();
            var viewResult = Assert.IsType<ViewResult>(homeResult);
            var dashboardModel = Assert.IsType<HomeDashboardViewModel>(viewResult.Model);
            Assert.True(dashboardModel.TotalFeedbackResponses >= 1);
            Assert.True(dashboardModel.AverageRating > 0);
            Assert.Null(typeof(HomeDashboardViewModel).GetProperty("Comments"));
        }
        finally
        {
            await CleanupAsync(context, complaint.Id, tempRoot);
        }
    }
}