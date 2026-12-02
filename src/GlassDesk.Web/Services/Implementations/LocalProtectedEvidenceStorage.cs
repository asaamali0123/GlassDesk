using System.Security.Cryptography;
using GlassDesk.Web.Data;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Options;
using MongoDB.Bson;

namespace GlassDesk.Web.Services.Implementations;

public class LocalProtectedEvidenceStorage : IProtectedEvidenceStorage
{
    public string ResolvedRootPath { get; }
    private readonly string _resolvedRootWithSeparator;

    public LocalProtectedEvidenceStorage(
        IOptions<EvidenceStorageSettings> settings,
        IWebHostEnvironment environment)
        : this(
            ResolveSafeRoot(settings.Value.RootPath, environment.ContentRootPath),
            environment.WebRootPath)
    {
    }

    public LocalProtectedEvidenceStorage(string explicitRootPath, string? forbiddenWebRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(explicitRootPath))
        {
            throw new InvalidOperationException("Evidence storage RootPath must be configured.");
        }

        var fullRoot = Path.GetFullPath(explicitRootPath);

        if (!string.IsNullOrWhiteSpace(forbiddenWebRootPath))
        {
            var fullWebRoot = Path.GetFullPath(forbiddenWebRootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedRoot = fullRoot
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (normalizedRoot.Equals(fullWebRoot, StringComparison.OrdinalIgnoreCase) ||
                normalizedRoot.StartsWith(fullWebRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Security violation: Protected evidence storage root cannot be located inside wwwroot.");
            }
        }

        Directory.CreateDirectory(fullRoot);
        ResolvedRootPath = fullRoot;
        _resolvedRootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
    }

    public async Task<(string StoredFileName, string RelativeStoragePath, string Sha256Hash)> SaveFileAsync(
        string complaintId,
        Stream contentStream,
        string normalizedExtension,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(complaintId, out _))
        {
            throw new ArgumentException("Complaint identifier must be a valid ObjectId.", nameof(complaintId));
        }

        if (string.IsNullOrWhiteSpace(normalizedExtension) || !normalizedExtension.StartsWith('.'))
        {
            throw new ArgumentException("Invalid file extension.", nameof(normalizedExtension));
        }

        var safeExtension = normalizedExtension.ToLowerInvariant();
        if (safeExtension.Contains('/') || safeExtension.Contains('\\') || safeExtension.Contains(".."))
        {
            throw new InvalidOperationException("Unsafe file extension rejected.");
        }

        var storedFileName = $"{Guid.NewGuid():N}{safeExtension}";
        var relativePath = Path.Combine(complaintId, storedFileName);
        var fullTargetPath = ResolveVerifiedChildPath(relativePath);

        var parentDir = Path.GetDirectoryName(fullTargetPath)!;
        Directory.CreateDirectory(parentDir);

        if (contentStream.CanSeek)
        {
            contentStream.Position = 0;
        }

        using var sha256 = SHA256.Create();
        await using (var fs = new FileStream(fullTargetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            int bytesRead;
            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                await fs.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }
            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            await fs.FlushAsync(cancellationToken);
        }

        var hashHex = Convert.ToHexString(sha256.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
        return (storedFileName, relativePath.Replace('\\', '/'), hashHex);
    }

    public Stream? OpenRead(string relativeStoragePath)
    {
        var fullPath = TryResolveVerifiedChildPath(relativeStoragePath);
        if (fullPath == null || !File.Exists(fullPath))
        {
            return null;
        }

        return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
    }

    public bool FileExists(string relativeStoragePath)
    {
        var fullPath = TryResolveVerifiedChildPath(relativeStoragePath);
        return fullPath != null && File.Exists(fullPath);
    }

    public void DeleteIfExists(string relativeStoragePath)
    {
        var fullPath = TryResolveVerifiedChildPath(relativeStoragePath);
        if (fullPath != null && File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    private string ResolveVerifiedChildPath(string relativeStoragePath)
    {
        return TryResolveVerifiedChildPath(relativeStoragePath)
            ?? throw new UnauthorizedAccessException("Unsafe or invalid evidence storage path rejected.");
    }

    private string? TryResolveVerifiedChildPath(string relativeStoragePath)
    {
        if (string.IsNullOrWhiteSpace(relativeStoragePath))
        {
            return null;
        }

        if (relativeStoragePath.Contains('\0') ||
            relativeStoragePath.Contains("..") ||
            Path.IsPathRooted(relativeStoragePath))
        {
            return null;
        }

        var normalizedRelative = relativeStoragePath.Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        var candidatePath = Path.GetFullPath(Path.Combine(ResolvedRootPath, normalizedRelative));
        if (!candidatePath.StartsWith(_resolvedRootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return candidatePath;
    }

    private static string ResolveSafeRoot(string configuredRootPath, string contentRootPath)
    {
        if (string.IsNullOrWhiteSpace(configuredRootPath))
        {
            return Path.GetFullPath(Path.Combine(contentRootPath, "..", "..", "evidence"));
        }

        return Path.IsPathRooted(configuredRootPath)
            ? Path.GetFullPath(configuredRootPath)
            : Path.GetFullPath(Path.Combine(contentRootPath, configuredRootPath));
    }
}