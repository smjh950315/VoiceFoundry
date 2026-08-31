using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

public interface IDatasetExportService
{
    Task<ExportedDataset> ExportSelectedAsync(string datasetName, string outputRoot, string requestedBy, CancellationToken cancellationToken = default);
}
