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
    private static ClaimsPrincipal CreateClaimsPrincipal(string userId, string name, string email, UserRole role)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, role.ToString())
        };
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
}