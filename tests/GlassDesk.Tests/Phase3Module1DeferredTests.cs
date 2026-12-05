using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module1DeferredTests
{
    private static readonly byte[] ValidJpegBytes =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public TestTimeProvider(DateTimeOffset initialUtc) => _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private static ClaimsPrincipal CreatePrincipal(string id, string name, UserRole role, string? deptId = null, string? deptName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Email, $"{id}@glassdesk.local"),
            new(ClaimTypes.Role, role.ToString())
        };
        if (!string.IsNullOrEmpty(deptId)) claims.Add(new Claim("DepartmentId", deptId));
        if (!string.IsNullOrEmpty(deptName)) claims.Add(new Claim("DepartmentName", deptName));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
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
        AdminStaffService StaffService,
        PublicLookupService LookupService,
        SlaService SlaService,
        ReportService ReportService,
        ComplaintWorkflowService WorkflowService,
        NotificationService NotificationService,
        EvidenceService EvidenceService,
        GlassDeskDbContext Context,
        TestTimeProvider Clock,
        string TempRoot) CreateServices(DateTimeOffset? initialUtc = null)
    {
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(settings);
        var clock = new TestTimeProvider(initialUtc ?? DateTimeOffset.UtcNow);
        var loggerFactory = LoggerFactory.Create(b => { });
        var memCache = new MemoryCache(new MemoryCacheOptions());

        var tempRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_P3M1_{Guid.NewGuid():N}");
        var storageOptions = Options.Create(new EvidenceStorageSettings
        {
            RootPath = tempRoot,
            MaxFileSizeBytes = 10 * 1024 * 1024,
            MaxFilesPerRequest = 5,
            MaxFilesPerComplaint = 20
        });

        var storage = new LocalProtectedEvidenceStorage(tempRoot);
        var evidenceService = new EvidenceService(context, storage, storageOptions, loggerFactory.CreateLogger<EvidenceService>());
        var auditService = new SystemAuditService(context, clock);
        var notifService = new NotificationService(context, loggerFactory.CreateLogger<NotificationService>());
        var slaService = new SlaService(context, loggerFactory.CreateLogger<SlaService>(), notifService, auditService, clock);
        var staffService = new AdminStaffService(context, new PasswordService(), loggerFactory.CreateLogger<AdminStaffService>(), auditService, clock);
        var lookupService = new PublicLookupService(context, memCache, clock);
        var reportService = new ReportService(context, slaService, clock);
        var workflowService = new ComplaintWorkflowService(context, loggerFactory.CreateLogger<ComplaintWorkflowService>(), notifService, evidenceService, clock, slaService);

        return (staffService, lookupService, slaService, reportService, workflowService, notifService, evidenceService, context, clock, tempRoot);
    }

    // =========================================================================
    // SECTION A1: ADMINISTRATOR STAFF MANAGEMENT TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminStaff_CreateStaff_ValidAndInvalidInputs_ShouldEnforceRules()
    {
        var (staffService, _, _, _, _, _, _, context, _, tempRoot) = CreateServices();
        var admin = CreatePrincipal("adm_01", "Admin", UserRole.Administrator);
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var uniqueEmail = $"staff_{Guid.NewGuid():N}"[..18] + "@glassdesk.local";

        try
        {
            // Non-admin denied
            var officer = CreatePrincipal("off_01", "Officer", UserRole.DepartmentOfficer);
            var unauthResult = await staffService.CreateStaffAsync(
                new CreateStaffInput("New Staff", uniqueEmail, "GlassDesk2026!Pass", UserRole.VerificationOfficer, null),
                officer);
            Assert.False(unauthResult.Success);
            Assert.Contains("Unauthorized", unauthResult.ErrorMessage);

            // DepartmentOfficer requires valid active DepartmentId
            var missingDeptResult = await staffService.CreateStaffAsync(
                new CreateStaffInput("Dept Staff", uniqueEmail, "GlassDesk2026!Pass", UserRole.DepartmentOfficer, null),
                admin);
            Assert.False(missingDeptResult.Success);
            Assert.Contains("department must be assigned", missingDeptResult.ErrorMessage);

            // Short password (< 12 chars) rejected
            var shortPassResult = await staffService.CreateStaffAsync(
                new CreateStaffInput("Dept Staff", uniqueEmail, "ShortPass1!", UserRole.VerificationOfficer, null),
                admin);
            Assert.False(shortPassResult.Success);
            Assert.Contains("at least 12 characters", shortPassResult.ErrorMessage);

            // Valid staff creation succeeds
            var validResult = await staffService.CreateStaffAsync(
                new CreateStaffInput("Valid Staff Officer", uniqueEmail, "GlassDesk2026!Pass", UserRole.DepartmentOfficer, dept.Id),
                admin);
            Assert.True(validResult.Success);
            Assert.Equal(uniqueEmail, validResult.Value!.Email);
            Assert.Equal(dept.Id, validResult.Value.DepartmentId);
            Assert.True(validResult.Value.IsActive);

            // SystemAuditLog recorded
            var audit = await context.SystemAuditLogs
                .Find(a => a.TargetEntityId == validResult.Value.Id && a.EventType == "StaffCreated")
                .FirstOrDefaultAsync();
            Assert.NotNull(audit);
        }
        finally
        {
            await context.Users.DeleteManyAsync(u => u.Email == uniqueEmail);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminStaff_LastActiveAdminProtection_ShouldPreventDeactivationAndDemotion()
    {
        var (staffService, _, _, _, _, _, _, context, _, tempRoot) = CreateServices();
        var admin = CreatePrincipal("adm_01", "Admin", UserRole.Administrator);

        var tempAdmin = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FullName = "Temp Solo Admin",
            Email = $"solo_admin_{Guid.NewGuid():N}"[..18] + "@glassdesk.local",
            NormalizedEmail = $"SOLO_ADMIN_{Guid.NewGuid():N}"[..18] + "@GLASSDESK.LOCAL",
            Role = UserRole.Administrator,
            IsActive = true
        };
        await context.Users.InsertOneAsync(tempAdmin);

        var otherAdmins = await context.Users
            .Find(u => u.Role == UserRole.Administrator && u.IsActive && u.Id != tempAdmin.Id)
            .ToListAsync();

        try
        {
            if (otherAdmins.Count > 0)
            {
                var otherIds = otherAdmins.Select(a => a.Id).ToList();
                await context.Users.UpdateManyAsync(
                    u => otherIds.Contains(u.Id),
                    Builders<User>.Update.Set(u => u.IsActive, false));
            }

            var deactResult = await staffService.SetStaffActiveStatusAsync(tempAdmin.Id, false, admin);
            Assert.False(deactResult.Success);
            Assert.Contains("last active Administrator", deactResult.ErrorMessage);

            var demoteResult = await staffService.UpdateStaffRoleAndDepartmentAsync(
                new UpdateStaffInput(tempAdmin.Id, tempAdmin.FullName, UserRole.Supervisor, null),
                admin);
            Assert.False(demoteResult.Success);
            Assert.Contains("last active Administrator", demoteResult.ErrorMessage);
        }
        finally
        {
            if (otherAdmins.Count > 0)
            {
                var otherIds = otherAdmins.Select(a => a.Id).ToList();
                await context.Users.UpdateManyAsync(
                    u => otherIds.Contains(u.Id),
                    Builders<User>.Update.Set(u => u.IsActive, true));
            }
            await context.Users.DeleteOneAsync(u => u.Id == tempAdmin.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminStaff_SessionInvalidation_ShouldRejectDeactivatedOrModifiedPrincipal()
    {
        var (staffService, _, _, _, _, _, _, context, _, tempRoot) = CreateServices();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var email = $"temp_off_{Guid.NewGuid():N}"[..18] + "@glassdesk.local";
        var tempUser = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FullName = "Temp Officer",
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            Role = UserRole.DepartmentOfficer,
            DepartmentId = dept.Id,
            DepartmentName = dept.Name,
            IsActive = true
        };
        await context.Users.InsertOneAsync(tempUser);

        try
        {
            var validPrincipal = CreatePrincipal(tempUser.Id, tempUser.FullName, UserRole.DepartmentOfficer, dept.Id);
            Assert.True(await staffService.IsPrincipalStillValidAsync(validPrincipal));

            // Deactivate account in MongoDB -> session immediately invalid
            await context.Users.UpdateOneAsync(u => u.Id == tempUser.Id, Builders<User>.Update.Set(u => u.IsActive, false));
            Assert.False(await staffService.IsPrincipalStillValidAsync(validPrincipal));

            // Reactivate, but change Role to Supervisor in MongoDB -> old DepartmentOfficer session invalid
            await context.Users.UpdateOneAsync(u => u.Id == tempUser.Id,
                Builders<User>.Update.Set(u => u.IsActive, true).Set(u => u.Role, UserRole.Supervisor));
            Assert.False(await staffService.IsPrincipalStillValidAsync(validPrincipal));
        }
        finally
        {
            await context.Users.DeleteOneAsync(u => u.Id == tempUser.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // SECTION A2: PUBLIC COMPLAINT-ID LOOKUP TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PublicLookup_ValidId_ShouldExposeOnlyApprovedFields_AndNeverLeakPiiOrPrivateNotes()
    {
        var (_, lookupService, _, _, _, _, _, context, _, tempRoot) = CreateServices();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        const string sensitiveCitizenEmail = "private_citizen@example.com";
        const string sensitiveCitizenName = "Ahmad Private Citizen";
        const string sensitiveDescription = "RAW_CITIZEN_DESCRIPTION_CONTAINING_PERSONAL_DETAILS";
        const string internalNoteSecret = "INTERNAL_STAFF_SECRET_REF_8819";

        var publicId = PublicIdGenerator.Generate();
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_priv_123",
            CitizenFullName = sensitiveCitizenName,
            CitizenEmail = sensitiveCitizenEmail,
            Title = "Public Water Pipe Burst",
            Description = sensitiveDescription,
            ApproximateArea = "Sector F-8/1",
            Status = ComplaintStatus.InProgress,
            OfficialPriority = PriorityLevel.High,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Progress Update",
            ActorId = "officer_99",
            ActorName = "Officer Tariq",
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = ComplaintStatus.InProgress,
            ToStatus = ComplaintStatus.InProgress,
            Reason = "Operational work ongoing.",
            PublicSummary = "Crew completed trench excavation.",
            InternalNotes = internalNoteSecret,
            TimestampUtc = DateTime.UtcNow
        };
        await context.ComplaintActions.InsertOneAsync(action);

        try
        {
            var result = await lookupService.LookupByPublicIdAsync(complaint.PublicComplaintId);
            Assert.True(result.Success);
            var dto = result.Value!;

            // Allowed public fields present
            Assert.Equal(complaint.PublicComplaintId, dto.PublicComplaintId);
            Assert.Equal("Public Water Pipe Burst", dto.Title);
            Assert.Equal("Sector F-8/1", dto.ApproximateArea);
            Assert.Equal(ComplaintStatus.InProgress, dto.Status);
            Assert.Equal(dept.Name, dto.AssignedDepartmentName);

            // Sensitive fields stripped / not present on DTO
            Assert.Null(dto.GetType().GetProperty("Description"));
            Assert.Null(dto.GetType().GetProperty("CitizenFullName"));
            Assert.Null(dto.GetType().GetProperty("CitizenEmail"));
            Assert.Null(dto.GetType().GetProperty("CitizenId"));
            Assert.Null(dto.GetType().GetProperty("Id"));

            // Timeline items sanitized: zero ActorName or InternalNotes
            Assert.NotEmpty(dto.Timeline);
            Assert.Null(dto.Timeline[0].GetType().GetProperty("ActorName"));
            Assert.Null(dto.Timeline[0].GetType().GetProperty("InternalNotes"));
            Assert.Null(dto.Timeline[0].GetType().GetProperty("Reason"));
            Assert.DoesNotContain(internalNoteSecret, dto.Timeline[0].PublicSummary);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PublicLookup_InvalidOrMissingIds_ShouldReturnUniformNotFound()
    {
        var (_, lookupService, _, _, _, _, _, _, _, tempRoot) = CreateServices();
        try
        {
            var missing = await lookupService.LookupByPublicIdAsync("GD-20261206-ZZZZ");
            Assert.False(missing.Success);
            Assert.Equal("No complaint matching that Public Reference ID was found.", missing.ErrorMessage);

            var malformed = await lookupService.LookupByPublicIdAsync("not-a-valid-id");
            Assert.False(malformed.Success);
            Assert.Equal("No complaint matching that Public Reference ID was found.", malformed.ErrorMessage);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // SECTION A3: SLA & OVERDUE MONITORING TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sla_WorkflowLifecycle_ShouldCalculateDefaults_ResetOnTransfer_AndResetOnReopen()
    {
        var startUtc = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var (_, _, _, _, workflowService, _, evidenceService, context, clock, tempRoot) = CreateServices(startUtc);

        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        var verifier = CreatePrincipal("ver_01", "Verifier", UserRole.VerificationOfficer);
        var officerA = CreatePrincipal("off_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
        var officerB = CreatePrincipal("off_b", "Officer B", UserRole.DepartmentOfficer, deptB.Id, deptB.Name);
        var supervisor = CreatePrincipal("sup_01", "Supervisor", UserRole.Supervisor);

        var publicId = PublicIdGenerator.Generate();
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_sla",
            Title = "SLA Lifecycle Complaint",
            Description = "Testing SLA deadlines and periods across verification, ack, transfer, and reopen.",
            ApproximateArea = "Sector G-8",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = startUtc.UtcDateTime
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            // 1. Initial verification & assignment: Critical priority (default 2h ack, 24h resolution)
            var verifyResult = await workflowService.VerifyAndAssignAsync(
                new VerifyAndAssignInput(complaint.Id, deptA.Id, PriorityLevel.Critical, "Priority justified."),
                verifier);
            Assert.True(verifyResult.Success);
            var c = verifyResult.Value!;

            Assert.Equal(startUtc.UtcDateTime.AddHours(2), c.AckDeadlineUtc);
            Assert.Equal(startUtc.UtcDateTime.AddHours(24), c.ResolutionSlaDeadlineUtc);
            Assert.Equal(2, c.SlaPeriods.Count);

            // 2. Acknowledge within 1 hour -> Ack SLA Met
            clock.Advance(TimeSpan.FromHours(1));
            var ackResult = await workflowService.AcknowledgeComplaintAsync(new AcknowledgeComplaintInput(complaint.Id), officerA);
            Assert.True(ackResult.Success);
            Assert.True(ackResult.Value!.AckSlaMet);

            // 3. Transfer to Dept B: creates fresh 2h Ack SLA for Dept B; preserves original 24h Resolution SLA!
            clock.Advance(TimeSpan.FromHours(2));
            var transferResult = await workflowService.TransferComplaintAsync(
                new TransferComplaintInput(complaint.Id, deptB.Id, "Transferring to Dept B for specialized repair."),
                officerA);
            Assert.True(transferResult.Success);
            var transferred = transferResult.Value!;

            var transferTime = clock.GetUtcNow().UtcDateTime;
            Assert.Equal(transferTime.AddHours(2), transferred.AckDeadlineUtc);
            Assert.Equal(startUtc.UtcDateTime.AddHours(24), transferred.ResolutionSlaDeadlineUtc);
            Assert.Null(transferred.AckSlaMet);

            // 4. Dept B acknowledges
            clock.Advance(TimeSpan.FromHours(1));
            var ackBResult = await workflowService.AcknowledgeComplaintAsync(new AcknowledgeComplaintInput(complaint.Id), officerB);
            Assert.True(ackBResult.Success);
            Assert.True(ackBResult.Value!.AckSlaMet);

            // 5. Submit resolution at 18h total elapsed (within original 24h) -> Resolution SLA Met
            clock.Advance(TimeSpan.FromHours(14));
            var uploadResult = await evidenceService.UploadEvidenceAsync(
                new UploadEvidenceInput(
                    complaint.Id,
                    EvidenceType.ResolutionEvidence,
                    false,
                    "Resolution proof",
                    new[] { CreateJpegFormFile("res_proof.jpg") }),
                officerB);
            Assert.True(uploadResult.Success);

            var resResult = await workflowService.SubmitResolutionAsync(
                new SubmitResolutionInput(complaint.Id, "Repair completed and verified on site."),
                officerB);
            Assert.True(resResult.Success);
            Assert.True(resResult.Value!.ResolutionSlaMet);
            Assert.NotNull(resResult.Value.ResolutionSlaStoppedAtUtc);

            // 6. Citizen disputes, Supervisor approves -> Reopened: resets BOTH Ack (2h) and Res (24h) from ReopenedAtUtc!
            var citizen = CreatePrincipal("cit_sla", "Citizen", UserRole.Citizen);
            await workflowService.DisputeResolutionAsync(new DisputeResolutionInput(complaint.Id, "Valve still leaking slightly."), citizen);

            clock.Advance(TimeSpan.FromDays(2));
            var reopenTime = clock.GetUtcNow().UtcDateTime;

            var reopenResult = await workflowService.ReviewDisputeAsync(
                new ReviewDisputeInput(complaint.Id, true, "Dispute upheld; re-excavation required."),
                supervisor);
            Assert.True(reopenResult.Success);
            var reopened = reopenResult.Value!;

            Assert.Equal(reopenTime.AddHours(2), reopened.AckDeadlineUtc);
            Assert.Equal(reopenTime.AddHours(24), reopened.ResolutionSlaDeadlineUtc);
            Assert.Null(reopened.AckSlaMet);
            Assert.Null(reopened.ResolutionSlaStoppedAtUtc);
            Assert.Null(reopened.ResolutionSlaMet);

            // Historical periods preserved without loss
            Assert.True(reopened.SlaPeriods.Count >= 4);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
            await context.EvidenceAttachments.DeleteManyAsync(e => e.ComplaintId == complaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaint.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sla_OverdueSweep_ShouldFlagOverdueAndPreventDuplicateAlerts()
    {
        var startUtc = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var (_, _, slaService, _, _, _, _, context, clock, tempRoot) = CreateServices(startUtc);

        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var publicId = PublicIdGenerator.Generate();
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_od",
            Title = "Overdue SLA Test",
            Description = "Testing idempotent overdue alerting.",
            ApproximateArea = "Sector F-10",
            Status = ComplaintStatus.VerifiedAssigned,
            OfficialPriority = PriorityLevel.Critical,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            AssignedAtUtc = startUtc.UtcDateTime,
            AckDeadlineUtc = startUtc.UtcDateTime.AddHours(2),
            SlaPeriods = new List<SlaPeriodRecord>
            {
                new()
                {
                    PeriodId = Guid.NewGuid().ToString("N"),
                    CycleNumber = 0,
                    PeriodType = "Acknowledgment",
                    StartedAtUtc = startUtc.UtcDateTime,
                    DeadlineUtc = startUtc.UtcDateTime.AddHours(2)
                }
            },
            CreatedAtUtc = startUtc.UtcDateTime
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            // 1. Before deadline -> 0 overdue
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(0, await slaService.ProcessOverdueSlasAsync());

            // 2. Past deadline -> flagged overdue, alerts sent
            clock.Advance(TimeSpan.FromHours(2));
            var alerts = await slaService.ProcessOverdueSlasAsync();
            Assert.True(alerts >= 1);

            // 3. Second sweep -> idempotent, 0 duplicate alerts generated
            var secondSweep = await slaService.ProcessOverdueSlasAsync();
            Assert.Equal(0, secondSweep);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaint.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // SECTION A4: BASIC REPORTS & CSV EXPORT TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Reports_RoleScoping_And_CsvFormulaInjectionProtection_ShouldEnforceSecurity()
    {
        var (_, _, _, reportService, _, _, _, context, _, tempRoot) = CreateServices();
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        try
        {
            // 1. Citizens and Verification Officers denied
            var citizen = CreatePrincipal("cit_rep", "Citizen", UserRole.Citizen);
            var verifier = CreatePrincipal("ver_rep", "Verifier", UserRole.VerificationOfficer);
            Assert.False((await reportService.GenerateOperationalReportAsync(new ReportFilterInput(null, null, null), citizen)).Success);
            Assert.False((await reportService.GenerateOperationalReportAsync(new ReportFilterInput(null, null, null), verifier)).Success);

            // 2. Department Officer forced to own department on server (ignoring client filter)
            var officerA = CreatePrincipal("off_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
            var deptReport = await reportService.GenerateOperationalReportAsync(new ReportFilterInput(null, null, deptB.Id), officerA);
            Assert.True(deptReport.Success);
            Assert.False(deptReport.Value!.IsCrossDepartment);
            Assert.Equal(deptA.Name, deptReport.Value.ScopeLabel);

            // 3. Admin & Supervisor can view cross-department report
            var admin = CreatePrincipal("adm_01", "Admin", UserRole.Administrator);
            var adminReport = await reportService.GenerateOperationalReportAsync(new ReportFilterInput(null, null, null), admin);
            Assert.True(adminReport.Success);
            Assert.True(adminReport.Value!.IsCrossDepartment);

            // 4. CSV Export formula injection protection
            Assert.StartsWith("'", ReportService.SanitizeCsvCell("=1+1"));
            Assert.StartsWith("'", ReportService.SanitizeCsvCell("+cmd|' /C calc'!A0"));
            Assert.StartsWith("'", ReportService.SanitizeCsvCell("-2+3"));
            Assert.StartsWith("'", ReportService.SanitizeCsvCell("@SUM(A1:A10)"));
            Assert.StartsWith("'", ReportService.SanitizeCsvCell(" \t=DDE(...)"));
            Assert.Equal("Safe Standard Text", ReportService.SanitizeCsvCell("Safe Standard Text"));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}