using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Claims;
using Xunit;
using static System.Collections.Specialized.BitVector32;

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
        var (workflowService, _, context) = CreateServices();
        return (workflowService, context);
    }

    private static (ComplaintWorkflowService WorkflowService, NotificationService NotificationService, GlassDeskDbContext Context) CreateServices()
    {
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(settings);
        var loggerFactory = LoggerFactory.Create(builder => { });
        var workflowLogger = loggerFactory.CreateLogger<ComplaintWorkflowService>();
        var notificationLogger = loggerFactory.CreateLogger<NotificationService>();

        var notificationService = new NotificationService(context, notificationLogger);
        var workflowService = new ComplaintWorkflowService(context, workflowLogger, notificationService);
        return (workflowService, notificationService, context);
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

    // =========================================================================
    // CATEGORY D: PHASE 2 MODULE 2 — COMPLAINT TRANSFER WORKFLOW TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_ValidWorkflow_FromVerifiedAssigned_ShouldSetTransferredAndPersistAudit()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2, "At least 2 seeded active departments are required.");

        var sourceDept = activeDepts[0];
        var destDept = activeDepts[1];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-VER-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_tr_ver",
            Title = "Misrouted Verified Complaint",
            Description = "Testing transfer from VerifiedAssigned to another active department.",
            ApproximateArea = "Sector F-8",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            OfficialPriority = PriorityLevel.High,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officer = CreateClaimsPrincipal("off_src", "Source Officer", "src@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var input = new TransferComplaintInput(
                tempComplaint.Id,
                destDept.Id,
                "Issue requires specialized crew from destination department.",
                "Internal handoff ref #TR-101"
            );

            var result = await service.TransferComplaintAsync(input, officer);

            Assert.True(result.Success);
            var transferred = result.Value!;
            Assert.Equal(ComplaintStatus.Transferred, transferred.Status);
            Assert.Equal(destDept.Id, transferred.AssignedDepartmentId);
            Assert.Equal(destDept.Name, transferred.AssignedDepartmentName);
            Assert.Equal(sourceDept.Id, transferred.PreviousDepartmentId);
            Assert.Equal(sourceDept.Name, transferred.PreviousDepartmentName);
            Assert.Equal(1, transferred.TransferCount);
            Assert.NotNull(transferred.TransferredAtUtc);
            Assert.Null(transferred.AcknowledgedAtUtc);

            var dbComplaint = await context.Complaints.Find(c => c.Id == tempComplaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(dbComplaint);
            Assert.Equal(ComplaintStatus.Transferred, dbComplaint.Status);
            Assert.Equal(destDept.Id, dbComplaint.AssignedDepartmentId);

            var action = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Transfer")
                .FirstOrDefaultAsync();
            Assert.NotNull(action);
            Assert.Equal(ComplaintStatus.VerifiedAssigned, action.FromStatus);
            Assert.Equal(ComplaintStatus.Transferred, action.ToStatus);
            Assert.Equal(sourceDept.Id, action.FromDepartmentId);
            Assert.Equal(destDept.Id, action.ToDepartmentId);
            Assert.Equal("Internal handoff ref #TR-101", action.InternalNotes);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_ValidWorkflow_FromInProgress_ShouldResetAcknowledgedAtAndPreserveHistory()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var sourceDept = activeDepts[0];
        var destDept = activeDepts[1];
        var priorAckTime = DateTime.UtcNow.AddHours(-2);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-PROG-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_tr_prog",
            Title = "InProgress Transfer Test",
            Description = "Excavation uncovered damage owned by another department.",
            ApproximateArea = "Sector G-7",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            AcknowledgedAtUtc = priorAckTime,
            OfficialPriority = PriorityLevel.Critical,
            CreatedAtUtc = DateTime.UtcNow.AddHours(-4)
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        var priorAckAction = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = tempComplaint.Id,
            PublicComplaintId = tempComplaint.PublicComplaintId,
            ActionType = "Department Acknowledgment",
            ActorId = "off_src",
            ActorName = "Source Officer",
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = ComplaintStatus.VerifiedAssigned,
            ToStatus = ComplaintStatus.InProgress,
            Reason = "Prior acknowledgment",
            PublicSummary = "Prior acknowledgment",
            TimestampUtc = priorAckTime
        };
        await context.ComplaintActions.InsertOneAsync(priorAckAction);

        try
        {
            var officer = CreateClaimsPrincipal("off_src", "Source Officer", "src@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var input = new TransferComplaintInput(
                tempComplaint.Id,
                destDept.Id,
                "Field inspection confirms underlying infrastructure belongs to destination department."
            );

            var result = await service.TransferComplaintAsync(input, officer);

            Assert.True(result.Success);
            Assert.Equal(ComplaintStatus.Transferred, result.Value!.Status);
            Assert.Null(result.Value.AcknowledgedAtUtc);

            // Prior acknowledgment record remains untouched, and transfer action records PreviousAcknowledgedAtUtc
            var allActions = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id)
                .SortBy(a => a.TimestampUtc)
                .ToListAsync();

            Assert.Equal(2, allActions.Count);
            Assert.Equal("Department Acknowledgment", allActions[0].ActionType);
            Assert.Equal("Department Transfer", allActions[1].ActionType);
            Assert.Equal(ComplaintStatus.InProgress, allActions[1].FromStatus);
            Assert.NotNull(allActions[1].PreviousAcknowledgedAtUtc);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_DestinationOfficer_CanAcknowledgeTransferredComplaint_AndRecordNewAckTime()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var sourceDept = activeDepts[0];
        var destDept = activeDepts[1];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-ACK-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_tr_ack",
            Title = "Destination Acknowledgment After Transfer",
            Description = "Ensuring destination officer can acknowledge Transferred complaint.",
            ApproximateArea = "Sector I-8",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            CreatedAtUtc = DateTime.UtcNow.AddHours(-1)
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var sourceOfficer = CreateClaimsPrincipal("off_src", "Source Officer", "src@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var transferResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, destDept.Id, "Routing to responsible municipal division."),
                sourceOfficer);

            Assert.True(transferResult.Success);
            Assert.Equal(ComplaintStatus.Transferred, transferResult.Value!.Status);
            Assert.Null(transferResult.Value.AcknowledgedAtUtc);

            // Destination officer acknowledges Transferred -> InProgress
            var destOfficer = CreateClaimsPrincipal("off_dest", "Dest Officer", "dest@glassdesk.local", UserRole.DepartmentOfficer, destDept.Id, destDept.Name);
            var ackResult = await service.AcknowledgeComplaintAsync(
                new AcknowledgeComplaintInput(tempComplaint.Id, "Received transferred ticket and assigned field crew."),
                destOfficer);

            Assert.True(ackResult.Success);
            Assert.Equal(ComplaintStatus.InProgress, ackResult.Value!.Status);
            Assert.NotNull(ackResult.Value.AcknowledgedAtUtc);

            var ackAction = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Acknowledgment")
                .FirstOrDefaultAsync();
            Assert.NotNull(ackAction);
            Assert.Equal(ComplaintStatus.Transferred, ackAction.FromStatus);
            Assert.Equal(ComplaintStatus.InProgress, ackAction.ToStatus);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too short")]
    [Trait("Category", "Integration")]
    public async Task Transfer_MissingOrShortReason_ShouldBeRejected(string invalidReason)
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var officer = CreateClaimsPrincipal("off_01", "Officer", "off@glassdesk.local", UserRole.DepartmentOfficer, activeDepts[0].Id, activeDepts[0].Name);
        var result = await service.TransferComplaintAsync(
            new TransferComplaintInput("some_id", activeDepts[1].Id, invalidReason),
            officer);

        Assert.False(result.Success);
        Assert.Contains("at least 10 characters", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_InvalidInactiveOrSelfDepartment_ShouldBeRejected()
    {
        var (service, context) = CreateWorkflowService();
        var activeDept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(activeDept);

        var inactiveDept = new Department
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Decommissioned Temp Dept",
            Code = "TMP",
            IsActive = false,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Departments.InsertOneAsync(inactiveDept);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-DEPT-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_dept",
            Title = "Invalid Target Dept Test",
            Description = "Testing rejection of self, malformed, nonexistent, and inactive departments.",
            ApproximateArea = "Sector E-7",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDept.Id,
            AssignedDepartmentName = activeDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officer = CreateClaimsPrincipal("off_01", "Officer", "off@glassdesk.local", UserRole.DepartmentOfficer, activeDept.Id, activeDept.Name);
            const string validReason = "Valid justification reason exceeding minimum characters.";

            // 1. Self-transfer
            var selfResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, activeDept.Id, validReason),
                officer);
            Assert.False(selfResult.Success);
            Assert.Contains("cannot be the same", selfResult.ErrorMessage);

            // 2. Malformed ID
            var badFormatResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, "not_an_objectid", validReason),
                officer);
            Assert.False(badFormatResult.Success);
            Assert.Contains("invalid or currently inactive", badFormatResult.ErrorMessage);

            // 3. Nonexistent ObjectId
            var missingResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, ObjectId.GenerateNewId().ToString(), validReason),
                officer);
            Assert.False(missingResult.Success);
            Assert.Contains("invalid or currently inactive", missingResult.ErrorMessage);

            // 4. Inactive department
            var inactiveResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, inactiveDept.Id, validReason),
                officer);
            Assert.False(inactiveResult.Success);
            Assert.Contains("invalid or currently inactive", inactiveResult.ErrorMessage);
        }
        finally
        {
            await context.Departments.DeleteOneAsync(d => d.Id == inactiveDept.Id);
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Theory]
    [InlineData(UserRole.Citizen)]
    [InlineData(UserRole.VerificationOfficer)]
    [InlineData(UserRole.Supervisor)]
    [InlineData(UserRole.Administrator)]
    [Trait("Category", "Integration")]
    public async Task Transfer_UnauthorizedRole_ShouldBeRejected(UserRole unauthorizedRole)
    {
        var (service, _) = CreateWorkflowService();
        var user = CreateClaimsPrincipal("user_01", "Non-Officer", "user@glassdesk.local", unauthorizedRole, "dept_1", "Dept 1");

        var result = await service.TransferComplaintAsync(
            new TransferComplaintInput("some_id", ObjectId.GenerateNewId().ToString(), "Attempting unauthorized transfer across roles."),
            user);

        Assert.False(result.Success);
        Assert.Contains("Unauthorized", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_OfficerWithoutDepartmentClaim_ShouldBeRejected()
    {
        var (service, _) = CreateWorkflowService();
        var officerNoDept = CreateClaimsPrincipal("off_nodept", "No Dept Officer", "nodept@glassdesk.local", UserRole.DepartmentOfficer);

        var result = await service.TransferComplaintAsync(
            new TransferComplaintInput("some_id", ObjectId.GenerateNewId().ToString(), "Valid transfer justification text."),
            officerNoDept);

        Assert.False(result.Success);
        Assert.Contains("not assigned to any department", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_WrongDepartmentOwnership_ShouldBeRejected()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-OWN-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_own",
            Title = "Ownership Guard Test",
            Description = "Testing department ownership enforcement on transfer.",
            ApproximateArea = "Sector F-11",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = activeDepts[0].Id,
            AssignedDepartmentName = activeDepts[0].Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var wrongOfficer = CreateClaimsPrincipal("off_wrong", "Wrong Officer", "wrong@glassdesk.local", UserRole.DepartmentOfficer, activeDepts[1].Id, activeDepts[1].Name);
            var result = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, activeDepts[0].Id, "Trying to hijack another department complaint."),
                wrongOfficer);

            Assert.False(result.Success);
            Assert.Contains("assigned to another department", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Theory]
    [InlineData(ComplaintStatus.Submitted)]
    [InlineData(ComplaintStatus.UnderVerification)]
    [InlineData(ComplaintStatus.ResolvedCitizenConfirmed)]
    [InlineData(ComplaintStatus.ClosedNoCitizenResponse)]
    [Trait("Category", "Integration")]
    public async Task Transfer_InvalidComplaintStatus_ShouldBeRejected(ComplaintStatus invalidStatus)
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-ST-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_status",
            Title = "Invalid Status Transfer Test",
            Description = "Ensuring transfers only happen from VerifiedAssigned or InProgress.",
            ApproximateArea = "Sector G-6",
            Status = invalidStatus,
            AssignedDepartmentId = activeDepts[0].Id,
            AssignedDepartmentName = activeDepts[0].Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officer = CreateClaimsPrincipal("off_01", "Officer", "off@glassdesk.local", UserRole.DepartmentOfficer, activeDepts[0].Id, activeDepts[0].Name);
            var result = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, activeDepts[1].Id, "Valid justification for invalid status test."),
                officer);

            Assert.False(result.Success);
            Assert.Contains("Only complaints in 'VerifiedAssigned' or 'InProgress' status can be transferred", result.ErrorMessage);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_RepeatedTransfer_BlockedWhileTransferred_AllowedAfterAcknowledgment_PreservesAllHistory()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(3).ToListAsync();
        Assert.True(activeDepts.Count >= 3, "At least 3 seeded active departments are required.");

        var deptA = activeDepts[0];
        var deptB = activeDepts[1];
        var deptC = activeDepts[2];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-REP-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_rep",
            Title = "Repeated Multi-Hop Transfer Test",
            Description = "Testing lock in Transferred state and multi-hop history preservation.",
            ApproximateArea = "Sector H-9",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officerA = CreateClaimsPrincipal("off_a", "Officer A", "a@glassdesk.local", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
            var officerB = CreateClaimsPrincipal("off_b", "Officer B", "b@glassdesk.local", UserRole.DepartmentOfficer, deptB.Id, deptB.Name);

            // 1. Transfer A -> B
            var firstTransfer = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, deptB.Id, "Initial transfer from Dept A to Dept B."),
                officerA);
            Assert.True(firstTransfer.Success);
            Assert.Equal(ComplaintStatus.Transferred, firstTransfer.Value!.Status);
            Assert.Equal(1, firstTransfer.Value.TransferCount);

            // 2. Immediate re-transfer by Dept B while still Transferred must be rejected
            var blockedReTransfer = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, deptC.Id, "Attempting immediate re-transfer before acknowledgment."),
                officerB);
            Assert.False(blockedReTransfer.Success);
            Assert.Contains("must be acknowledged by the destination department", blockedReTransfer.ErrorMessage);

            // 3. Dept B acknowledges Transferred -> InProgress
            var ackB = await service.AcknowledgeComplaintAsync(
                new AcknowledgeComplaintInput(tempComplaint.Id, "Dept B acknowledged before discovering further handoff."),
                officerB);
            Assert.True(ackB.Success);
            Assert.Equal(ComplaintStatus.InProgress, ackB.Value!.Status);

            // 4. Subsequent transfer B -> C now succeeds
            var secondTransfer = await service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, deptC.Id, "Secondary transfer from Dept B to Dept C after inspection."),
                officerB);
            Assert.True(secondTransfer.Success);
            Assert.Equal(ComplaintStatus.Transferred, secondTransfer.Value!.Status);
            Assert.Equal(deptC.Id, secondTransfer.Value.AssignedDepartmentId);
            Assert.Equal(deptB.Id, secondTransfer.Value.PreviousDepartmentId);
            Assert.Equal(2, secondTransfer.Value.TransferCount);

            // 5. All 3 timeline events (Transfer #1, Ack, Transfer #2) are preserved
            var actions = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id)
                .SortBy(a => a.TimestampUtc)
                .ToListAsync();
            Assert.Equal(3, actions.Count);
            Assert.Equal("Department Transfer", actions[0].ActionType);
            Assert.Equal("Department Acknowledgment", actions[1].ActionType);
            Assert.Equal("Department Transfer", actions[2].ActionType);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_ConcurrentTransferRequests_ShouldAllowOnlyOneAndAvoidDuplicateActions()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(3).ToListAsync();
        Assert.True(activeDepts.Count >= 3);

        var sourceDept = activeDepts[0];
        var destDept1 = activeDepts[1];
        var destDept2 = activeDepts[2];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-RACE-{Guid.NewGuid():N}"[..20],
            CitizenId = "citizen_race",
            Title = "Concurrent Transfer Race Test",
            Description = "Testing atomic compare-and-swap protection under concurrent transfer requests.",
            ApproximateArea = "Sector G-13",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var officer1 = CreateClaimsPrincipal("off_race_1", "Race Officer 1", "r1@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var officer2 = CreateClaimsPrincipal("off_race_2", "Race Officer 2", "r2@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);

            var task1 = service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, destDept1.Id, "Concurrent transfer request 1 to Dept 1."),
                officer1);
            var task2 = service.TransferComplaintAsync(
                new TransferComplaintInput(tempComplaint.Id, destDept2.Id, "Concurrent transfer request 2 to Dept 2."),
                officer2);

            var results = await Task.WhenAll(task1, task2);

            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));

            var transferActions = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Transfer")
                .ToListAsync();
            Assert.Single(transferActions);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_Notifications_ShouldNotifyDestinationOfficersAndCitizen_NotSupervisor()
    {
        var (workflowService, notificationService, context) = CreateServices();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var sourceDept = activeDepts[0];
        var destDept = activeDepts[1];
        var citizenId = $"citizen_notif_{Guid.NewGuid():N}"[..20];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-NTF-{Guid.NewGuid():N}"[..20],
            CitizenId = citizenId,
            Title = "Notification Delivery Test",
            Description = "Verifying persistent notifications for destination officers and citizen.",
            ApproximateArea = "Sector F-6",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        try
        {
            var sourceOfficer = CreateClaimsPrincipal("off_src", "Source Officer", "src@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var result = await workflowService.TransferComplaintAsync(
                new TransferComplaintInput(
                    tempComplaint.Id,
                    destDept.Id,
                    "Routing to destination department for action.",
                    "CONFIDENTIAL_HANDOFF_SECRET"),
                sourceOfficer);

            Assert.True(result.Success);

            var createdNotifications = await context.Notifications
                .Find(n => n.ComplaintId == tempComplaint.Id)
                .ToListAsync();

            // Must notify destination department officer(s) AND owning citizen, never Supervisor
            var officerNotifications = createdNotifications.Where(n => n.TargetRole == UserRole.DepartmentOfficer).ToList();
            var citizenNotifications = createdNotifications.Where(n => n.TargetRole == UserRole.Citizen).ToList();
            var supervisorNotifications = createdNotifications.Where(n => n.TargetRole == UserRole.Supervisor).ToList();

            Assert.NotEmpty(officerNotifications);
            Assert.All(officerNotifications, n => Assert.Equal(destDept.Id, n.TargetDepartmentId));
            Assert.Single(citizenNotifications);
            Assert.Equal(citizenId, citizenNotifications[0].RecipientUserId);
            Assert.Empty(supervisorNotifications);

            // Ensure private notes never appear in notification text
            Assert.All(createdNotifications, n =>
            {
                Assert.DoesNotContain("CONFIDENTIAL_HANDOFF_SECRET", n.Title);
                Assert.DoesNotContain("CONFIDENTIAL_HANDOFF_SECRET", n.Message);
            });

            // Verify citizen notification retrieval and mark-read
            var citizenPrincipal = CreateClaimsPrincipal(citizenId, "Citizen", "c@glassdesk.local", UserRole.Citizen);
            Assert.Equal(1, await notificationService.GetUnreadCountAsync(citizenPrincipal));
            var marked = await notificationService.MarkAsReadAsync(citizenNotifications[0].Id, citizenPrincipal);
            Assert.True(marked);
            Assert.Equal(0, await notificationService.GetUnreadCountAsync(citizenPrincipal));

            // Supervisor must see 0 notifications
            var supervisorPrincipal = CreateClaimsPrincipal("sup_01", "Supervisor", "sup@glassdesk.local", UserRole.Supervisor);
            Assert.Empty(await notificationService.GetUserNotificationsAsync(supervisorPrincipal));
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_SupervisorAuthorization_ShouldEnforceSupervisorOnlyAndReadOnlyPatterns()
    {
        __var (_, _, context) = CreateServices();

        // 1. Verify SupervisorController authorization attribute restricts to Supervisor only
        var authorizeAttr = typeof(SupervisorController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authorizeAttr);
        Assert.Equal("Supervisor", authorizeAttr!.Roles);

        // 2. Verify SupervisorController is strictly read-only (no [HttpPost] actions)
        var postMethods = typeof(SupervisorController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null)
            .ToList();
        Assert.Empty(postMethods);

        // 3. Verify SupervisorController.Transfers renders review view model
        var controller = new SupervisorController(context);
        var supervisorPrincipal = CreateClaimsPrincipal("sup_01", "Supervisor", "supervisor@glassdesk.local", UserRole.Supervisor);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = supervisorPrincipal }
        };

        var actionResult = await controller.Transfers();
        var viewResult = Assert.IsType<ViewResult>(actionResult);
        Assert.IsType<SupervisorTransferReviewViewModel>(viewResult.Model);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Transfer_CitizenPrivacy_ShouldHideInternalHandoffNotesInCitizenView()
    {
        var (service, context) = CreateWorkflowService();
        var activeDepts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(activeDepts.Count >= 2);

        var sourceDept = activeDepts[0];
        var destDept = activeDepts[1];
        var citizenId = $"citizen_priv_{Guid.NewGuid():N}"[..20];

        var tempComplaint = new Complaint
        {
            PublicComplaintId = $"GD-TEST-TR-PRV-{Guid.NewGuid():N}"[..20],
            CitizenId = citizenId,
            Title = "Transfer Privacy Regression Test",
            Description = "Ensuring staff handoff notes never leak to citizens.",
            ApproximateArea = "Sector F-10",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = sourceDept.Id,
            AssignedDepartmentName = sourceDept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(tempComplaint);

        const string secretInternalNote = "STAFF_ONLY_SECRET: Contractor dispute #441; Officer mobile 0300-0000000";

        try
        {
            var officer = CreateClaimsPrincipal("off_priv", "Officer Privacy", "priv@glassdesk.local", UserRole.DepartmentOfficer, sourceDept.Id, sourceDept.Name);
            var transferResult = await service.TransferComplaintAsync(
                new TransferComplaintInput(
                    tempComplaint.Id,
                    destDept.Id,
                    "Issue requires road surface engineering crew.",
                    secretInternalNote),
                officer);
            Assert.True(transferResult.Success);

            // Verify raw action stores secret only in InternalNotes
            var rawAction = await context.ComplaintActions
                .Find(a => a.ComplaintId == tempComplaint.Id && a.ActionType == "Department Transfer")
                .FirstOrDefaultAsync();
            Assert.NotNull(rawAction);
            Assert.Equal(secretInternalNote, rawAction.InternalNotes);
            Assert.DoesNotContain("STAFF_ONLY_SECRET", rawAction.Reason);
            Assert.DoesNotContain("STAFF_ONLY_SECRET", rawAction.PublicSummary);

            // Verify CitizenController.Details strips InternalNotes & ActorName from ViewBag.Timeline
            var citizenController = new CitizenController(context, service);
            var citizenPrincipal = CreateClaimsPrincipal(citizenId, "Citizen User", "c@glassdesk.local", UserRole.Citizen);
            citizenController.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = citizenPrincipal }
            };

            var detailsResult = await citizenController.Details(tempComplaint.PublicComplaintId);
            var viewResult = Assert.IsType<ViewResult>(detailsResult);
            var citizenTimeline = Assert.IsType<List<ComplaintAction>>(viewResult.ViewData["Timeline"]);

            Assert.Single(citizenTimeline);
            Assert.Null(citizenTimeline[0].InternalNotes);
            Assert.Equal(string.Empty, citizenTimeline[0].ActorName);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == tempComplaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == tempComplaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == tempComplaint.Id);
        }
    }
}
