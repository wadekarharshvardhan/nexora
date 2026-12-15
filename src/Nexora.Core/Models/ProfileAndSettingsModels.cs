namespace Nexora.Core.Models;

/// <summary>
/// Stores the candidate's local profile preferences used to frame preparation sessions.
/// </summary>
public sealed record CandidateProfile(
    string DisplayName,
    string TargetRole,
    string? TargetCompany,
    string? Summary,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Represents a local key-value cache entry.
/// </summary>
public sealed record CacheEntry(
    string CacheKey,
    string PayloadJson,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc);
