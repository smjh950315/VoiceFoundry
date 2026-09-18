using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Coordinates management mutations for registered sources.</summary>
public sealed class SourceManagementService : ISourceManagementService
{
    private readonly ISourceCatalog _sources;

    public SourceManagementService(ISourceCatalog sources)
    {
        _sources = sources;
    }

    public Task<SourceDeletionResult> DeleteAsync(
        string sourceId,
        bool removeRelatedData,
        CancellationToken cancellationToken = default) =>
        _sources.DeleteAsync(sourceId, removeRelatedData, cancellationToken);
}
