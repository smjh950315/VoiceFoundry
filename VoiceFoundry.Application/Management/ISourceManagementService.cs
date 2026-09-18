using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Coordinates management mutations for registered sources.</summary>
public interface ISourceManagementService
{
    /// <summary>Removes one source and optionally its related segments and processing metadata.</summary>
    Task<SourceDeletionResult> DeleteAsync(
        string sourceId,
        bool removeRelatedData,
        CancellationToken cancellationToken = default);
}
