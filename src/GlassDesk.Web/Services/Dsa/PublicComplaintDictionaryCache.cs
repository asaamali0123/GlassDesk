using System.Collections.Concurrent;
using GlassDesk.Web.Services.Interfaces;

namespace GlassDesk.Web.Services.Dsa;

public interface IPublicComplaintDictionaryCache
{
    int Count { get; }
    bool TryGet(string publicComplaintId, out PublicComplaintLookupDto? dto);
    void Set(PublicComplaintLookupDto dto);
    void Invalidate(string publicComplaintId);
    void Clear();
}

/// <summary>
/// In-memory dictionary cache for public complaint lookups.
/// Uses ConcurrentDictionary for thread-safe O(1) average lookup.
/// Strictly caches PublicComplaintLookupDto, NEVER raw entities, ObjectIds, or private notes.
/// </summary>
public class PublicComplaintDictionaryCache : IPublicComplaintDictionaryCache
{
    private class CacheEntry
    {
        public PublicComplaintLookupDto Dto { get; }
        public DateTime ExpiresAtUtc { get; set; }

        public CacheEntry(PublicComplaintLookupDto dto, DateTime expiresAtUtc)
        {
            Dto = dto;
            ExpiresAtUtc = expiresAtUtc;
        }
    }

    private readonly ConcurrentDictionary<string, CacheEntry> _cache;
    private readonly TimeProvider _timeProvider;
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);

    public int Count => _cache.Count;

    public PublicComplaintDictionaryCache(TimeProvider? timeProvider = null)
    {
        _cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryGet(string publicComplaintId, out PublicComplaintLookupDto? dto)
    {
        dto = null;
        if (string.IsNullOrWhiteSpace(publicComplaintId))
        {
            return false;
        }

        if (_cache.TryGetValue(publicComplaintId, out var entry))
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (entry.ExpiresAtUtc > now)
            {
                dto = entry.Dto;
                return true;
            }

            // Lazy expired removal
            _cache.TryRemove(publicComplaintId, out _);
        }

        return false;
    }

    public void Set(PublicComplaintLookupDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (string.IsNullOrWhiteSpace(dto.PublicComplaintId))
        {
            return;
        }

        var expiresAt = _timeProvider.GetUtcNow().UtcDateTime.Add(DefaultTtl);
        _cache.AddOrUpdate(
            dto.PublicComplaintId,
            new CacheEntry(dto, expiresAt),
            (_, _) => new CacheEntry(dto, expiresAt));
    }

    public void Invalidate(string publicComplaintId)
    {
        if (!string.IsNullOrWhiteSpace(publicComplaintId))
        {
            _cache.TryRemove(publicComplaintId, out _);
        }
    }

    public void Clear()
    {
        _cache.Clear();
    }
}