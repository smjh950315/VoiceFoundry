using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed quality results and their exact alignment input.</summary>
public interface IQualityAssessmentCatalog
{
    Task<QualityEvaluationRecord?> GetAsync(string runId, CancellationToken cancellationToken = default);

    Task<QualityEvaluationRecord?> GetLatestBySourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Saves the worker result and updates its managed segments in one transaction.</summary>
    Task UpsertAsync(QualityEvaluationRecord quality, CancellationToken cancellationToken = default);
}
