using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Persists local cache entries to avoid redundant local processing.
/// </summary>
public interface ICacheRepository : IRepository
{
    Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default);
    Task<CacheEntry?> GetAsync(string cacheKey, CancellationToken cancellationToken = default);
    Task RemoveAsync(string cacheKey, CancellationToken cancellationToken = default);
    Task PurgeExpiredAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default);
}
