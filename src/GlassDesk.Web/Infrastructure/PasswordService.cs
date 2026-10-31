using GlassDesk.Web.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace GlassDesk.Web.Infrastructure;

public interface IPasswordService
{
    string HashPassword(User user, string plainPassword);
    bool VerifyPassword(User user, string plainPassword, string hashedPassword);
}

public class PasswordService : IPasswordService
{
    private readonly PasswordHasher<User> _hasher = new();

    public string HashPassword(User user, string plainPassword)
    {
        return _hasher.HashPassword(user, plainPassword);
    }

    public bool VerifyPassword(User user, string plainPassword, string hashedPassword)
    {
        var result = _hasher.VerifyHashedPassword(user, hashedPassword, plainPassword);
        return result == PasswordVerificationResult.Success ||
               result == PasswordVerificationResult.SuccessRehashNeeded;
    }
}