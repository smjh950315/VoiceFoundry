using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed word-alignment results for exact downstream reruns.</summary>
public interface IWordAlignmentCatalog
{
    Task<WordAlignmentRecord?> GetAsync(string runId, CancellationToken cancellationToken = default);

    Task<WordAlignmentRecord?> GetLatestBySourceAsync(string sourceId, CancellationToken cancellationToken = default);

    Task UpsertAsync(WordAlignmentRecord alignment, CancellationToken cancellationToken = default);
}
