using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Persists interview sessions, transcript segments, questions, and grounded answers.
/// </summary>
public interface ISessionRepository : IRepository
{
    Task SaveSessionAsync(InterviewSession session, CancellationToken cancellationToken = default);
    Task<InterviewSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InterviewSession>> GetAllSessionsAsync(CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task AddTranscriptSegmentAsync(TranscriptSegment segment, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TranscriptSegment>> GetTranscriptSegmentsAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task AddQuestionAsync(QuestionRecord question, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<QuestionRecord>> GetQuestionsAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task AddAnswerAsync(AnswerRecord answer, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AnswerRecord>> GetAnswersForQuestionAsync(Guid questionId, CancellationToken cancellationToken = default);
}
