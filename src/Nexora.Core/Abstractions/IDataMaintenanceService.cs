namespace Nexora.Core.Abstractions;

/// <summary>
/// Provides explicit privacy maintenance operations over all locally persisted user data.
/// </summary>
public interface IDataMaintenanceService
{
    /// <summary>
    /// Permanently deletes all stored user data (documents, sessions, transcripts, Q&amp;A, settings, cache, and backups).
    /// </summary>
    Task DeleteAllUserDataAsync(CancellationToken cancellationToken = default);
}
