using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Persists application settings and the candidate's local profile.
/// </summary>
public interface ISettingsRepository : IRepository
{
    Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default);
    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default);
    Task RemoveSettingAsync(string key, CancellationToken cancellationToken = default);

    Task SaveProfileAsync(CandidateProfile profile, CancellationToken cancellationToken = default);
    Task<CandidateProfile?> GetProfileAsync(CancellationToken cancellationToken = default);
}
