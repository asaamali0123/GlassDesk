using System.Security.Cryptography;

namespace GlassDesk.Web.Infrastructure;

public static class PublicIdGenerator
{
    private const string AllowedChars = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // Excludes easily confused chars (0, O, 1, I)

    public static string Generate()
    {
        var datePart = DateTime.UtcNow.ToString("yyyyMMdd");
        var randomPart = RandomNumberGenerator.GetString(AllowedChars, 4);
        return $"GD-{datePart}-{randomPart}";
    }
}