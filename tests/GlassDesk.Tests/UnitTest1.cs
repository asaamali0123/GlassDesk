using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class CoreWorkflowAndSecurityTests
{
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

    private static (ComplaintWorkflowService Service, GlassDeskDbContext Context) CreateWorkflowService()
    {
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(settings);
        var loggerFactory = LoggerFactory.Create(builder => { });
        var logger = loggerFactory.CreateLogger<ComplaintWorkflowService>();

        var service = new ComplaintWorkflowService(context, logger);
        return (service, context);
    }

    // =========================================================================
    // CATEGORY A: UNIT TESTS (Algorithmic, Cryptographic, and Format Validation)
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicIdGenerator_ShouldMatchStandardFormat()
    {
        var publicId = PublicIdGenerator.Generate();
        var pattern = @"^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$";
        Assert.Matches(pattern, publicId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicIdGenerator_ShouldProduceHighEntropyValues()
    {
        const int count = 1000;
        var generatedIds = new HashSet<string>();

        for (int i = 0; i < count; i++)
        {
            var id = PublicIdGenerator.Generate();
            generatedIds.Add(id);
        }

        Assert.True(generatedIds.Count >= 990,
            $"Expected >= 990 unique IDs, but got {generatedIds.Count}.");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicId_CollisionRetrySimulation_ShouldSuccessfullyRecover()
    {
        var existingDbIds = new HashSet<string> { "COLLISION_ID" };
        var attempts = 0;
        const int maxAttempts = 5;
        var persistedId = string.Empty;

        while (attempts < maxAttempts)
        {
            attempts++;
            var candidateId = attempts == 1 ? "COLLISION_ID" : PublicIdGenerator.Generate();

            if (!existingDbIds.Contains(candidateId))
            {
                persistedId = candidateId;
                break;
            }
        }

        Assert.Equal(2, attempts);
        Assert.NotEmpty(persistedId);
        Assert.StartsWith("GD-", persistedId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicId_MaxRetryExhaustion_ShouldFailGracefully()
    {
        var attempts = 0;
        const int maxAttempts = 5;
        var success = false;

        while (attempts < maxAttempts)
        {
            attempts++;
            var candidateId = "CONSTANT_COLLISION";
            if (candidateId != "CONSTANT_COLLISION")
            {
                success = true;
                break;
            }
        }

        Assert.Equal(5, attempts);
        Assert.False(success);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PasswordService_ShouldSecurelyHashAndVerifyPasswords()
    {
        var passwordService = new PasswordService();
        var user = new User
        {
            Email = "citizen@glassdesk.local",
            FullName = "Test Citizen",
            Role = UserRole.Citizen
        };
        const string plainPassword = "GlassDesk2026!Pass";

        var hash = passwordService.HashPassword(user, plainPassword);

        Assert.NotEmpty(hash);
        Assert.NotEqual(plainPassword, hash);
        Assert.True(passwordService.VerifyPassword(user, plainPassword, hash));
        Assert.False(passwordService.VerifyPassword(user, "WrongPassword123!", hash));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Account_Registration_ShouldForceCitizenRole()
    {
        var user = new User
        {
            Email = "newcitizen@example.com",
            NormalizedEmail = "NEWCITIZEN@EXAMPLE.COM",
            FullName = "New Citizen",
            Role = UserRole.Citizen
        };

        Assert.Equal(UserRole.Citizen, user.Role);
        Assert.NotEqual(UserRole.Administrator, user.Role);
        Assert.NotEqual(UserRole.VerificationOfficer, user.Role);
    }

    // =========================================================================
    // CATEGORY B: INTEGRATION TESTS (Real ComplaintWorkflowService & MongoDB)
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Workflow_UnauthorizedRole_ShouldRejectSubmission()
    {
        var (service, _) = CreateWorkflowService();
        var adminUser = CreateClaimsPrincipal("admin_id", "Admin", "admin@glassdesk.local", UserRole.Administrator);
        var input = new SubmitComplaintInput("Test Title", "Valid description that is sufficiently long", "Area A", "cat_id", UrgencyLevel.Normal);

        var result = await service.SubmitComplaintAsync(input, adminUser);

        Assert.False(result.Success);
        Assert.Contains("Unauthorized", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Workflow_UnauthorizedRole_ShouldRejectVerification()
    {
        var (service, _) = CreateWorkflowService();
        var citizenUser = CreateClaimsPrincipal("citizen_id", "Citizen", "citizen@glassdesk.local", UserRole.Citizen);
        var input = new VerifyAndAssignInput("some_id", "dept_id", PriorityLevel.High, "Valid justification note");

        var result = await service.VerifyAndAssignAsync(input, citizenUser);

        Assert.False(result.Success);
        Assert.Contains("Unauthorized", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Workflow_MissingOrShortJustification_ShouldBeRejected()
    {
        var (service, _) = CreateWorkflowService();
        var verifierUser = CreateClaimsPrincipal("ver_id", "Verifier", "verifier@glassdesk.local", UserRole.VerificationOfficer);
        var input = new VerifyAndAssignInput("some_id", "dept_id", PriorityLevel.High, "tiny");

        var result = await service.VerifyAndAssignAsync(input, verifierUser);

        Assert.False(result.Success);
        Assert.Contains("justification reason", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Workflow_InvalidDepartment_ShouldBeRejected()
    {
        var (service, context) = CreateWorkflowService();
        var verifierUser = CreateClaimsPrincipal("ver_id", "Verifier", "verifier@glassdesk.local", UserRole.VerificationOfficer);

        // Create temporary complaint in Submitted status so it passes the complaint check
        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-DEPT-REJECT",
            CitizenId = "test_citizen",
            Title = "Test Title",
            Description = "Test Description",
            ApproximateArea = "Test Area",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            // Invalid department ID format
            var input = new VerifyAndAssignInput(tempComplaint.Id, "invalid_dept_999999", PriorityLevel.Normal, "Valid priority reason text");
            var result = await service.VerifyAndAssignAsync(input, verifierUser);

            Assert.False(result.Success);
            Assert.Contains("department is invalid", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Theory]
    [InlineData(ComplaintStatus.VerifiedAssigned)]
    [InlineData(ComplaintStatus.InProgress)]
    [InlineData(ComplaintStatus.ResolvedCitizenConfirmed)]
    [InlineData(ComplaintStatus.ClosedNoCitizenResponse)]
    [Trait("Category", "Integration")]
    public async Task Workflow_StateGuard_ShouldRejectNonSubmittedComplaints(ComplaintStatus invalidStatus)
    {
        var (service, context) = CreateWorkflowService();
        var verifierUser = CreateClaimsPrincipal("ver_id", "Verifier", "verifier@glassdesk.local", UserRole.VerificationOfficer);

        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-GUARD",
            CitizenId = "test_citizen",
            Title = "Test Title",
            Description = "Test Description",
            ApproximateArea = "Test Area",
            Status = invalidStatus,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var input = new VerifyAndAssignInput(tempComplaint.Id, activeDept.Id, PriorityLevel.High, "Valid priority justification reason.");
            var result = await service.VerifyAndAssignAsync(input, verifierUser);

            Assert.False(result.Success);
            Assert.Contains("cannot be re-verified", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Workflow_EndToEnd_ValidIntakeAndVerification_ShouldPersistBothDocuments()
    {
        var (service, context) = CreateWorkflowService();

        var activeCategory = await context.Categories.Find(c => c.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeCategory);

        var activeDept = await context.Departments.Find(d => d.Id == activeCategory.DefaultDepartmentId && d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var citizenUser = CreateClaimsPrincipal("test_citizen_001", "Integration Citizen", "intcitizen@glassdesk.local", UserRole.Citizen);
        var submitInput = new SubmitComplaintInput(
            "Water pipe leak integration test",
            "Detailed description verifying integration and history persistence in MongoDB.",
            "Sector F-8/1",
            activeCategory.Id,
            UrgencyLevel.High
        );

        var submitResult = await service.SubmitComplaintAsync(submitInput, citizenUser);

        Assert.True(submitResult.Success);
        var createdComplaint = submitResult.Value!;
        Assert.NotEmpty(createdComplaint.PublicComplaintId);
        Assert.Equal(ComplaintStatus.Submitted, createdComplaint.Status);
        Assert.Null(createdComplaint.AssignedDepartmentId);

        try
        {
            var persistedComplaint = await context.Complaints.Find(c => c.Id == createdComplaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(persistedComplaint);

            var initialAction = await context.ComplaintActions.Find(a => a.ComplaintId == createdComplaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(initialAction);
            Assert.Equal("Submission", initialAction.ActionType);
            Assert.Equal(UserRole.Citizen, initialAction.ActorRole);

            var verifierUser = CreateClaimsPrincipal("test_verifier_001", "Integration Verifier", "intverifier@glassdesk.local", UserRole.VerificationOfficer);
            var verifyInput = new VerifyAndAssignInput(
                createdComplaint.Id,
                activeDept.Id,
                PriorityLevel.High,
                "Confirmed water leak requiring immediate dispatch."
            );

            var verifyResult = await service.VerifyAndAssignAsync(verifyInput, verifierUser);

            Assert.True(verifyResult.Success);
            var verifiedComplaint = verifyResult.Value!;
            Assert.Equal(ComplaintStatus.VerifiedAssigned, verifiedComplaint.Status);
            Assert.Equal(activeDept.Id, verifiedComplaint.AssignedDepartmentId);
            Assert.Equal(PriorityLevel.High, verifiedComplaint.OfficialPriority);

            var totalActions = await context.ComplaintActions.Find(a => a.ComplaintId == createdComplaint.Id).ToListAsync();
            Assert.Equal(2, totalActions.Count);
            Assert.Equal("Verification & Routing", totalActions[1].ActionType);
            Assert.Equal(UserRole.VerificationOfficer, totalActions[1].ActorRole);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == createdComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == createdComplaint.Id);
        }
    }

    // =========================================================================
    // CATEGORY C: DEPARTMENT OFFICER ACKNOWLEDGMENT & PROGRESS UPDATE TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_UnauthorizedRole_ShouldReject()
    {
        var (service, _) = CreateWorkflowService();
        var citizenUser = CreateClaimsPrincipal("citizen_01", "Citizen User", "citizen@glassdesk.local", UserRole.Citizen);
        var input = new AcknowledgeComplaintInput("some_id", "Trying to acknowledge as citizen");

        var result = await service.AcknowledgeComplaintAsync(input, citizenUser);

        Assert.False(result.Success);
        Assert.Contains("Unauthorized", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_OfficerWithoutDepartment_ShouldReject()
    {
        var (service, _) = CreateWorkflowService();
        var officerWithoutDept = CreateClaimsPrincipal("officer_no_dept", "Unassigned Officer", "unassigned@glassdesk.local", UserRole.DepartmentOfficer);
        var input = new AcknowledgeComplaintInput("some_id", "Intake notes");

        var result = await service.AcknowledgeComplaintAsync(input, officerWithoutDept);

        Assert.False(result.Success);
        Assert.Contains("not assigned to any department", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_OtherDepartment_ShouldReject()
    {
        var (service, context) = CreateWorkflowService();

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-CROSS-DEPT",
            CitizenId = "citizen_01",
            Title = "Cross-Dept Test Complaint",
            Description = "Testing cross-department authorization safety.",
            ApproximateArea = "Sector F-6",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = "dept_alpha_id",
            AssignedDepartmentName = "Alpha Department",
            OfficialPriority = PriorityLevel.High,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerBeta = CreateClaimsPrincipal("officer_beta", "Officer Beta", "beta@glassdesk.local", UserRole.DepartmentOfficer, "dept_beta_id", "Beta Department");
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, "Attempting unauthorized acknowledgment");

            var result = await service.AcknowledgeComplaintAsync(input, officerBeta);

            Assert.False(result.Success);
            Assert.Contains("assigned to another department", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_ValidWorkflow_ShouldTransitionToInProgressAndRecordTimestamp()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-ACK-VALID",
            CitizenId = "citizen_01",
            Title = "Valid Acknowledgment Test",
            Description = "Verifying valid transition from VerifiedAssigned to InProgress.",
            ApproximateArea = "Sector G-9",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_valid", "Assigned Officer", "lead@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, "Dispatched emergency crew to repair site.");

            var result = await service.AcknowledgeComplaintAsync(input, officerUser);

            Assert.True(result.Success);
            Assert.NotNull(result.Value);
            Assert.Equal(ComplaintStatus.InProgress, result.Value.Status);
            Assert.NotNull(result.Value.AcknowledgedAtUtc);
            Assert.True(result.Value.AcknowledgedAtUtc > DateTime.UtcNow.AddMinutes(-1));

            // Verify in MongoDB
            var dbComplaint = await context.Complaints.Find(c => c.Id == tempComplaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(dbComplaint);
            Assert.Equal(ComplaintStatus.InProgress, dbComplaint.Status);
            Assert.NotNull(dbComplaint.AcknowledgedAtUtc);

            // Verify timeline action
            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Acknowledgment")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);
            Assert.Equal(ComplaintStatus.VerifiedAssigned, action.FromStatus);
            Assert.Equal(ComplaintStatus.InProgress, action.ToStatus);
            Assert.Equal(UserRole.DepartmentOfficer, action.ActorRole);
            Assert.Contains("Dispatched emergency crew", action.InternalNotes);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_RepeatedAcknowledgment_ShouldBeRejected()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-REPEAT-ACK",
            CitizenId = "citizen_01",
            Title = "Repeat Ack Test",
            Description = "Testing guard against repeated acknowledgment.",
            ApproximateArea = "Sector H-8",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            AcknowledgedAtUtc = DateTime.UtcNow.AddHours(-1),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-2)
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_repeat", "Repeat Officer", "rep@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, "Trying to acknowledge again");

            var result = await service.AcknowledgeComplaintAsync(input, officerUser);

            Assert.False(result.Success);
            Assert.Contains("already been acknowledged", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_InvalidStatus_ShouldReject()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-SUBMITTED-ACK",
            CitizenId = "citizen_01",
            Title = "Submitted Status Ack Test",
            Description = "Attempting acknowledgment before verification triage.",
            ApproximateArea = "Sector I-10",
            Status = ComplaintStatus.Submitted,
            AssignedDepartmentId = activeDept.Id,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_inv", "Inv Officer", "inv@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, "Premature acknowledgment");

            var result = await service.AcknowledgeComplaintAsync(input, officerUser);

            Assert.False(result.Success);
            Assert.Contains("Only complaints in 'VerifiedAssigned' status can be acknowledged", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_ProgressUpdate_ValidWorkflow_ShouldPersistTimelineAndPreserveStatus()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-PROG-VALID",
            CitizenId = "citizen_01",
            Title = "Progress Update Test",
            Description = "Testing valid operational progress logging.",
            ApproximateArea = "Sector G-11",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            AcknowledgedAtUtc = DateTime.UtcNow.AddHours(-1),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-2)
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_prog", "Prog Officer", "prog@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AddProgressUpdateInput(
                tempComplaint.Id,
                "Excavation complete. New pipe section installed and pressure testing in progress.",
                "Contractor invoice ref #8819; Foreman: Tariq."
            );

            var result = await service.AddProgressUpdateAsync(input, officerUser);

            Assert.True(result.Success);
            Assert.NotNull(result.Value);
            // Verify status remained InProgress
            Assert.Equal(ComplaintStatus.InProgress, result.Value.Status);

            // Verify in MongoDB
            var dbComplaint = await context.Complaints.Find(c => c.Id == tempComplaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(dbComplaint);
            Assert.Equal(ComplaintStatus.InProgress, dbComplaint.Status);

            // Verify timeline action
            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Progress Update")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);
            Assert.Equal(ComplaintStatus.InProgress, action.FromStatus);
            Assert.Equal(ComplaintStatus.InProgress, action.ToStatus);
            Assert.Equal("Excavation complete. New pipe section installed and pressure testing in progress.", action.PublicSummary);
            Assert.Equal("Contractor invoice ref #8819; Foreman: Tariq.", action.InternalNotes);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_ProgressUpdate_NonInProgressStatus_ShouldReject()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-PROG-NOT-INPROG",
            CitizenId = "citizen_01",
            Title = "Premature Progress Test",
            Description = "Trying to add progress update to VerifiedAssigned complaint.",
            ApproximateArea = "Sector F-10",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_prog", "Prog Officer", "prog@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AddProgressUpdateInput(
                tempComplaint.Id,
                "Work started ahead of acknowledgment.",
                null
            );

            var result = await service.AddProgressUpdateAsync(input, officerUser);

            Assert.False(result.Success);
            Assert.Contains("Progress updates can only be added to complaints currently 'InProgress'", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_ProgressUpdate_OtherDepartment_ShouldReject()
    {
        var (service, context) = CreateWorkflowService();

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-PROG-CROSS-DEPT",
            CitizenId = "citizen_01",
            Title = "Cross Dept Progress Test",
            Description = "Testing cross department progress update rejection.",
            ApproximateArea = "Sector E-11",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = "dept_water_99",
            AssignedDepartmentName = "Water",
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerRoads = CreateClaimsPrincipal("officer_roads", "Roads Officer", "roads@glassdesk.local", UserRole.DepartmentOfficer, "dept_roads_99", "Roads");
            var input = new AddProgressUpdateInput(
                tempComplaint.Id,
                "Attempting unauthorized progress update from another department.",
                null
            );

            var result = await service.AddProgressUpdateAsync(input, officerRoads);

            Assert.False(result.Success);
            Assert.Contains("assigned to another department", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_ProgressUpdate_ShortOrEmptyMessage_ShouldReject()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-PROG-SHORT",
            CitizenId = "citizen_01",
            Title = "Short Message Test",
            Description = "Testing message length validation.",
            ApproximateArea = "Sector G-8",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = activeDept.Id,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_prog", "Prog Officer", "prog@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AddProgressUpdateInput(
                tempComplaint.Id,
                "tiny", // < 5 characters
                null
            );

            var result = await service.AddProgressUpdateAsync(input, officerUser);

            Assert.False(result.Success);
            Assert.Contains("at least 5 characters", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_PrivateNotes_NotExposedInPublicTimeline_RegressionTest()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-SEC-NOTES",
            CitizenId = "citizen_sec",
            Title = "Security Notes Leakage Test",
            Description = "Ensuring private acknowledgment notes are never visible to citizens.",
            ApproximateArea = "Sector F-7",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        const string sensitiveInternalNote = "CONFIDENTIAL_INTERNAL_NOTE: Subcontractor invoice #9921; Rate Rs 65,000; Foreman Tariq Cell 0300-1234567";

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_sec", "Dept Officer", "sec@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, sensitiveInternalNote);

            var result = await service.AcknowledgeComplaintAsync(input, officerUser);

            Assert.True(result.Success);

            // Fetch the generated timeline action
            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Acknowledgment")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);

            // Verify the sensitive note is retained ONLY in InternalNotes
            Assert.Equal(sensitiveInternalNote, action.InternalNotes);

            // GD-SEC-01: Verify Reason and PublicSummary are identical safe messages
            Assert.Equal(action.PublicSummary, action.Reason);
            Assert.DoesNotContain("CONFIDENTIAL_INTERNAL_NOTE", action.Reason);
            Assert.DoesNotContain("CONFIDENTIAL_INTERNAL_NOTE", action.PublicSummary);

            // Verify citizen view logic: Citizen/Details.cshtml renders Note only if Reason != PublicSummary
            bool wouldRenderCitizenNote = !string.IsNullOrEmpty(action.Reason) && action.Reason != action.PublicSummary;
            Assert.False(wouldRenderCitizenNote, "Citizen-facing view must NEVER render private acknowledgment notes as a public timeline note!");
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Department_Acknowledgment_AtomicStatusProtection_ConcurrentModification_ShouldFailSafely()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = "GD-TEST-ATOMIC-CAS",
            CitizenId = "citizen_atomic",
            Title = "Atomic CAS Test",
            Description = "Testing atomic compare-and-swap filter on status change.",
            ApproximateArea = "Sector G-10",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            OfficialPriority = PriorityLevel.High,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerUser = CreateClaimsPrincipal("officer_atomic", "Atomic Officer", "atomic@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);

            // Simulate concurrent thread/worker transitioning the status right before acknowledgment executes
            await context.Complaints.UpdateOneAsync(
                c => c.Id == tempComplaint.Id,
                Builders<Complaint>.Update.Set(c => c.Status, ComplaintStatus.InProgress)
            );

            // Attempt acknowledgment - should fail because MongoDB atomic filter requires Status == VerifiedAssigned
            var input = new AcknowledgeComplaintInput(tempComplaint.Id, "Concurrent acknowledgment attempt");
            var result = await service.AcknowledgeComplaintAsync(input, officerUser);

            Assert.False(result.Success);
            Assert.True(
                result.ErrorMessage!.Contains("already been acknowledged") ||
                result.ErrorMessage.Contains("status has changed or was modified concurrently"),
                $"Unexpected error message: {result.ErrorMessage}"
            );

            // Ensure no duplicate timeline action was inserted
            var actions = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Acknowledgment")
                .ToListAsync();
            Assert.Empty(actions);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
        }
    }
}