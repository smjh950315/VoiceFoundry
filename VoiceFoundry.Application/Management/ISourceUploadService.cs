using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Stores an uploaded media source and registers it in the source catalog.</summary>
public interface ISourceUploadService
{
    /// <summary>Validates, stores, hashes, and catalogs one uploaded media file.</summary>
    Task<SourceMedia> UploadAsync(
        Stream content,
        string fileName,
        long? declaredLength = null,
        CancellationToken cancellationToken = default);
}
