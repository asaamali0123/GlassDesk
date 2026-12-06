using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Models.ViewModels;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Dsa;

public interface IComplaintSimilarityEngine
{
    Task<List<DuplicateSuggestionViewModel>> FindSimilarComplaintsAsync(Complaint targetComplaint);
}

/// <summary>
/// Advisory duplicate & recurring complaint suggestion engine.
/// Approved Weights:
/// - Category Match: 30%
/// - Approximate Area Match: 25%
/// - Title Jaccard Keyword Match: 25%
/// - Temporal Proximity: 20%
/// Thresholds:
/// - High (Candidate Duplicate): >= 70%
/// - Moderate (Potential Recurring): 50% - 69%
/// - Suppressed: < 50%
/// 
/// Privacy guarantee: Strictly uses category, area, title, timestamps.
/// ZERO citizen names, emails, phone numbers, or private internal notes are ever tokenized.
/// Human safety guarantee: Suggestions are advisory only; never modifies complaints.
/// </summary>
public class ComplaintSimilarityEngine : IComplaintSimilarityEngine
{
    private readonly GlassDesk.Web.Data.GlassDeskDbContext _context;
    private readonly TimeProvider _timeProvider;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "in", "on", "at", "to", "for", "of", "and", "or", "is", "are", "near", "near by",
        "ka", "ki", "ke", "ko", "se", "main", "par", "hai", "problem", "issue", "complaint"
    };

    public ComplaintSimilarityEngine(GlassDesk.Web.Data.GlassDeskDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<DuplicateSuggestionViewModel>> FindSimilarComplaintsAsync(Complaint targetComplaint)
    {
        if (targetComplaint == null || string.IsNullOrWhiteSpace(targetComplaint.Id))
        {
            return new List<DuplicateSuggestionViewModel>();
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var sixtyDaysAgo = now.AddDays(-60);

        var candidateFilter = Builders<Complaint>.Filter.And(
            Builders<Complaint>.Filter.Ne(c => c.Id, targetComplaint.Id),
            Builders<Complaint>.Filter.Or(
                Builders<Complaint>.Filter.Eq(c => c.CategoryId, targetComplaint.CategoryId),
                Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, targetComplaint.AssignedDepartmentId)),
            Builders<Complaint>.Filter.Or(
                Builders<Complaint>.Filter.Gte(c => c.CreatedAtUtc, sixtyDaysAgo),
                Builders<Complaint>.Filter.Ne(c => c.Status, Domain.Enums.ComplaintStatus.ResolvedCitizenConfirmed))
        );

        var candidates = await _context.Complaints
            .Find(candidateFilter)
            .Limit(150)
            .ToListAsync();

        var targetTokens = TokenizeTitle(targetComplaint.Title);
        var targetArea = (targetComplaint.ApproximateArea ?? string.Empty).Trim();

        var suggestions = new List<DuplicateSuggestionViewModel>();

        foreach (var candidate in candidates)
        {
            double catScore = string.Equals(candidate.CategoryId, targetComplaint.CategoryId, StringComparison.Ordinal) ? 1.0 : 0.0;
            double areaScore = ComputeAreaSimilarity(targetArea, candidate.ApproximateArea ?? string.Empty);
            var candidateTokens = TokenizeTitle(candidate.Title);
            double textScore = ComputeJaccardSimilarity(targetTokens, candidateTokens);

            var daysDiff = Math.Abs((targetComplaint.CreatedAtUtc - candidate.CreatedAtUtc).TotalDays);
            double timeScore = daysDiff <= 3.0 ? 1.0 : Math.Max(0.0, 1.0 - ((daysDiff - 3.0) / 27.0));

            double compositeScore = (0.30 * catScore) + (0.25 * areaScore) + (0.25 * textScore) + (0.20 * timeScore);
            int percentage = (int)Math.Round(compositeScore * 100.0);

            if (percentage >= 50)
            {
                var level = percentage >= 70 ? "High Similarity (Candidate Duplicate)" : "Moderate Similarity (Potential Recurring)";
                var reason = BuildExplanation(catScore > 0, areaScore, textScore, daysDiff);

                suggestions.Add(new DuplicateSuggestionViewModel
                {
                    CandidatePublicComplaintId = candidate.PublicComplaintId,
                    CandidateTitle = candidate.Title,
                    CategoryName = candidate.CategoryName,
                    ApproximateArea = candidate.ApproximateArea ?? string.Empty,
                    Status = candidate.Status,
                    SimilarityPercentage = percentage,
                    SimilarityLevel = level,
                    MatchReason = reason,
                    CreatedAtUtc = candidate.CreatedAtUtc
                });
            }
        }

        return CustomMergeSort.Sort(suggestions, (a, b) => b.SimilarityPercentage.CompareTo(a.SimilarityPercentage));
    }

    private static HashSet<string> TokenizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var words = title.Split(new[] { ' ', ',', '.', ';', ':', '-', '(', ')', '/', '\\', '\t' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return words
            .Where(w => w.Length >= 3 && !StopWords.Contains(w))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static double ComputeJaccardSimilarity(HashSet<string> s1, HashSet<string> s2)
    {
        if (s1.Count == 0 || s2.Count == 0)
        {
            return 0.0;
        }

        int intersection = s1.Count(s2.Contains);
        int union = s1.Count + s2.Count - intersection;
        return union > 0 ? (double)intersection / union : 0.0;
    }

    private static double ComputeAreaSimilarity(string a1, string a2)
    {
        if (string.IsNullOrWhiteSpace(a1) || string.IsNullOrWhiteSpace(a2))
        {
            return 0.0;
        }

        if (string.Equals(a1, a2, StringComparison.OrdinalIgnoreCase))
        {
            return 1.0;
        }

        var t1 = a1.Split(new[] { ' ', ',', '-', '/' }, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var t2 = a2.Split(new[] { ' ', ',', '-', '/' }, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ComputeJaccardSimilarity(t1, t2);
    }

    private static string BuildExplanation(bool catMatch, double areaScore, double textScore, double daysDiff)
    {
        var reasons = new List<string>();
        if (catMatch) reasons.Add("Same category");
        if (areaScore >= 0.5) reasons.Add("Overlapping locality");
        if (textScore >= 0.3) reasons.Add("Similar issue keywords");
        if (daysDiff <= 7) reasons.Add($"Filed within {Math.Round(daysDiff)} days");

        return reasons.Count > 0 ? string.Join(", ", reasons) : "Multiple partial attribute overlaps";
    }
}