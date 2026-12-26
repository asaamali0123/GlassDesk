using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;

namespace GlassDesk.Web.Services.Validation;

/// <summary>
/// Shared validation rules for protected evidence uploads (complaint vault and case chat).
/// Validates extension allow-list, size limits, safe display filename, and magic bytes.
/// </summary>
public static class ProtectedFileValidation
{
    private static readonly Dictionary<string, string> AllowedExtensionsToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf"
    };

    public const string AllowedExtensionsLabel = ".jpg, .jpeg, .png, .webp, .pdf";

    public static WorkflowResult<bool> ValidateBatch(
        IReadOnlyList<IFormFile>? files,
        int maxFiles,
        long maxFileSizeBytes,
        string batchScope = "request")
    {
        if (files == null || files.Count == 0)
        {
            return WorkflowResult<bool>.Ok(true);
        }

        if (files.Count > maxFiles)
        {
            return WorkflowResult<bool>.Fail(
                $"Validation error: You can upload at most {maxFiles} evidence files per {batchScope}.");
        }

        foreach (var file in files)
        {
            var singleCheck = ValidateSingleFile(file, maxFileSizeBytes);
            if (!singleCheck.Success)
            {
                return WorkflowResult<bool>.Fail(singleCheck.ErrorMessage ?? "Invalid evidence file.");
            }
        }

        return WorkflowResult<bool>.Ok(true);
    }

    public static WorkflowResult<(string SanitizedName, string NormalizedExt, string VerifiedMime)> ValidateSingleFile(
        IFormFile? file,
        long maxFileSizeBytes)
    {
        if (file == null || file.Length <= 0)
        {
            return WorkflowResult<(string, string, string)>.Fail("Validation error: Empty files cannot be uploaded.");
        }

        if (file.Length > maxFileSizeBytes)
        {
            var maxMb = maxFileSizeBytes / (1024 * 1024);
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: File '{SanitizeDisplayFileName(file.FileName)}' exceeds the maximum allowed size of {maxMb} MB.");
        }

        if (string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Contains('\0'))
        {
            return WorkflowResult<(string, string, string)>.Fail("Validation error: Invalid filename.");
        }

        var sanitizedName = SanitizeDisplayFileName(file.FileName);
        var ext = Path.GetExtension(sanitizedName);

        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensionsToMime.TryGetValue(ext, out var expectedMime))
        {
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: File type '{(string.IsNullOrWhiteSpace(ext) ? "unknown" : ext)}' is not allowed. Permitted types: .jpg, .jpeg, .png, .webp, .pdf.");
        }

        var normalizedExt = ext.ToLowerInvariant();

        try
        {
            using var stream = file.OpenReadStream();
            var header = new byte[16];
            var bytesRead = ReadHeaderBytes(stream, header);

            if (!MatchesMagicBytes(normalizedExt, header, bytesRead))
            {
                return WorkflowResult<(string, string, string)>.Fail(
                    $"Security validation failed: The contents of '{sanitizedName}' do not match a valid {normalizedExt} file signature.");
            }
        }
        catch (Exception)
        {
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: Could not read file '{sanitizedName}'.");
        }

        return WorkflowResult<(string, string, string)>.Ok((sanitizedName, normalizedExt, expectedMime));
    }

    public static string SanitizeDisplayFileName(string? rawFileName)
    {
        var baseName = Path.GetFileName((rawFileName ?? string.Empty).Replace('\\', '/').Trim());
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return "evidence";
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Where(ch => !invalidChars.Contains(ch) && !char.IsControl(ch)).ToArray());

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "evidence";
        }

        if (cleaned.Length > 120)
        {
            var ext = Path.GetExtension(cleaned);
            var stem = Path.GetFileNameWithoutExtension(cleaned);
            var maxStem = Math.Max(1, 120 - ext.Length);
            cleaned = stem[..Math.Min(stem.Length, maxStem)] + ext;
        }

        return cleaned;
    }

    private static int ReadHeaderBytes(Stream stream, byte[] buffer)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read <= 0)
            {
                break;
            }
            totalRead += read;
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        return totalRead;
    }

    private static bool MatchesMagicBytes(string normalizedExt, byte[] header, int bytesRead)
    {
        return normalizedExt switch
        {
            ".jpg" or ".jpeg" => bytesRead >= 3 &&
                                 header[0] == 0xFF &&
                                 header[1] == 0xD8 &&
                                 header[2] == 0xFF,

            ".png" => bytesRead >= 8 &&
                      header[0] == 0x89 &&
                      header[1] == 0x50 &&
                      header[2] == 0x4E &&
                      header[3] == 0x47 &&
                      header[4] == 0x0D &&
                      header[5] == 0x0A &&
                      header[6] == 0x1A &&
                      header[7] == 0x0A,

            ".webp" => bytesRead >= 12 &&
                       header[0] == 0x52 &&
                       header[1] == 0x49 &&
                       header[2] == 0x46 &&
                       header[3] == 0x46 &&
                       header[8] == 0x57 &&
                       header[9] == 0x45 &&
                       header[10] == 0x42 &&
                       header[11] == 0x50,

            ".pdf" => bytesRead >= 5 &&
                      header[0] == 0x25 &&
                      header[1] == 0x50 &&
                      header[2] == 0x44 &&
                      header[3] == 0x46 &&
                      header[4] == 0x2D,

            _ => false
        };
    }
}
