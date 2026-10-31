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
    public void PublicIdGenerator_ShouldProduceUniqueValuesUnderLoad()
    {
        // Arrange
        const int count = 1000;
        var generatedIds = new HashSet<string>();

        // Act
        for (int i = 0; i < count; i++)
        {
            var id = PublicIdGenerator.Generate();
            generatedIds.Add(id);
        }

        // Assert: 1,000 generated IDs must contain exactly 1,000 unique entries (0 collisions)
        Assert.Equal(count, generatedIds.Count);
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

        // Act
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
}