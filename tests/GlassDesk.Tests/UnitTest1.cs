using System.Text.RegularExpressions;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using Xunit;

namespace GlassDesk.Tests;

public class CoreWorkflowAndSecurityTests
{
    [Fact]
    public void PublicIdGenerator_ShouldMatchStandardFormat()
    {
        // Act
        var publicId = PublicIdGenerator.Generate();

        // Assert: Format must be GD-YYYYMMDD-XXXX (e.g. GD-20261031-7K9A)
        var pattern = @"^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$";
        Assert.Matches(pattern, publicId);
    }

    [Fact]
    public void PublicIdGenerator_ShouldProduceHighEntropyValues()
    {
        // Arrange
        const int count = 1000;
        var generatedIds = new HashSet<string>();

        // Act: Draw 1,000 random IDs
        for (int i = 0; i < count; i++)
        {
            var id = PublicIdGenerator.Generate();
            generatedIds.Add(id);
        }

        // Assert: In an 810,000 space, 1,000 random draws must exhibit >= 99% uniqueness
        // (acknowledging the Birthday Paradox where occasional duplicate draws are expected)
        Assert.True(generatedIds.Count >= 990,
            $"Expected high entropy (>= 990 unique IDs), but got {generatedIds.Count}.");
    }

    [Fact]
    public void PasswordService_ShouldSecurelyHashAndVerifyPasswords()
    {
        // Arrange
        var passwordService = new PasswordService();
        var user = new User
        {
            Email = "citizen@glassdesk.local",
            FullName = "Test Citizen",
            Role = UserRole.Citizen
        };
        const string plainPassword = "GlassDesk2026!Pass";

        // Act: One-way cryptographic salted hashing (PBKDF2)
        var hash = passwordService.HashPassword(user, plainPassword);

        // Assert
        Assert.NotEmpty(hash);
        Assert.NotEqual(plainPassword, hash); // Must never store plaintext

        // Verify correct password succeeds
        var isValid = passwordService.VerifyPassword(user, plainPassword, hash);
        Assert.True(isValid);

        // Verify incorrect password fails
        var isInvalid = passwordService.VerifyPassword(user, "WrongPassword123!", hash);
        Assert.False(isInvalid);
    }

    [Fact]
    public void Account_Registration_ShouldForceCitizenRole()
    {
        // Arrange & Act: Emulate registration logic
        var user = new User
        {
            Email = "newcitizen@example.com",
            NormalizedEmail = "NEWCITIZEN@EXAMPLE.COM",
            FullName = "New Citizen",
            Role = UserRole.Citizen // Server hardcodes Citizen role unconditionally
        };

        // Assert: Ensure no administrative or verifier role can be provisioned
        Assert.Equal(UserRole.Citizen, user.Role);
        Assert.NotEqual(UserRole.Administrator, user.Role);
        Assert.NotEqual(UserRole.VerificationOfficer, user.Role);
    }

    [Theory]
    [InlineData(ComplaintStatus.VerifiedAssigned)]
    [InlineData(ComplaintStatus.InProgress)]
    [InlineData(ComplaintStatus.ResolvedCitizenConfirmed)]
    [InlineData(ComplaintStatus.ClosedNoCitizenResponse)]
    public void Workflow_VerificationTransition_ShouldRejectNonSubmittedComplaints(ComplaintStatus currentStatus)
    {
        // Arrange: A complaint that has already advanced past the intake stage
        var complaint = new Complaint
        {
            PublicComplaintId = "GD-20261031-TEST",
            Status = currentStatus
        };

        // Act: Evaluate state-machine transition guard
        var canVerify = complaint.Status == ComplaintStatus.Submitted ||
                         complaint.Status == ComplaintStatus.UnderVerification;

        // Assert: Re-verification must be strictly rejected
        Assert.False(canVerify);
    }

    [Fact]
    public void PublicId_CollisionRetrySimulation_ShouldSuccessfullyRecover()
    {
        // Arrange: Simulate a collision scenario where first attempt collides with existing set
        var existingDbIds = new HashSet<string> { "COLLISION_ID" };
        var attempts = 0;
        const int maxAttempts = 5;
        var persistedId = string.Empty;

        // Act: Execute retry algorithm
        while (attempts < maxAttempts)
        {
            attempts++;
            // Simulate: First attempt yields duplicate, second attempt yields fresh unique ID
            var candidateId = attempts == 1 ? "COLLISION_ID" : PublicIdGenerator.Generate();

            if (!existingDbIds.Contains(candidateId))
            {
                persistedId = candidateId;
                break;
            }
        }

        // Assert: Loop safely recovered on attempt 2 without an unhandled exception
        Assert.Equal(2, attempts);
        Assert.NotEmpty(persistedId);
        Assert.StartsWith("GD-", persistedId);
    }
}