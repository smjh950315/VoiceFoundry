using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

public sealed class DatasetExportService : IDatasetExportService
{
    private readonly ISegmentCatalog _segments;
    private readonly ISourceCatalog _sources;
    private readonly IDatasetCatalog _datasets;
    private readonly IExportWorker _worker;

    public DatasetExportService(ISegmentCatalog segments, ISourceCatalog sources, IDatasetCatalog datasets, IExportWorker worker)
    {
        _segments = segments;
        _sources = sources;
        _datasets = datasets;
        _worker = worker;
    }

    public async Task<ExportedDataset> ExportSelectedAsync(
        string datasetName, string outputRoot, string requestedBy, CancellationToken cancellationToken = default)
    {
        var name = NormalizeName(datasetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);

        var selected = new List<VoiceSegment>();
        var offset = 0;
        while (true)
        {
            var page = await _segments.QueryAsync(new SegmentQuery
            {
                EnrollmentSelected = true,
                SortBy = SegmentSortField.SourceId,
                Offset = offset,
                Limit = 200,
            }, cancellationToken).ConfigureAwait(false);
            selected.AddRange(page.Items);
            offset += page.Items.Count;
            if (offset >= page.TotalCount || page.Items.Count == 0)
                break;
        }
        if (selected.Count == 0)
            throw new InvalidOperationException("Select at least one eligible segment before exporting a dataset.");

        foreach (var segment in selected)
        {
            var gate = SegmentGateEvaluator.Evaluate(segment);
            if (!gate.Eligible)
                throw new InvalidOperationException($"Selected segment '{segment.Id}' is no longer eligible: {gate.Message}.");
        }

        var firstSource = await _sources.GetAsync(selected[0].SourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Source '{selected[0].SourceId}' is unavailable.");
        var datasetDirectory = Path.Combine(Path.GetFullPath(outputRoot), name);
        var result = await _worker.RunAsync(new ExportArguments
        {
            RunId = Guid.NewGuid().ToString("N"),
            Source = firstSource,
            Segments = selected,
            OutputDirectory = datasetDirectory,
            DatasetManifestPath = Path.Combine(datasetDirectory, "manifest.json"),
            ExportAudio = true,
            AudioFormat = "wav",
            RequireAuthorization = true,
            RequireReviewApproval = true,
            RequestedBy = requestedBy.Trim(),
        }, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccessful || result.Output is null)
            throw new InvalidOperationException(result.Message ?? "Dataset export failed.");

        await _datasets.UpsertAsync(result.Output, cancellationToken).ConfigureAwait(false);
        return result.Output;
    }

    private static string NormalizeName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var trimmed = value.Trim();
        if (trimmed.Length > 80)
            throw new ArgumentException("Dataset name cannot exceed 80 characters.", nameof(value));
        if (trimmed is "." or ".." || trimmed.Any(character => Path.GetInvalidFileNameChars().Contains(character)))
            throw new ArgumentException("Dataset name contains invalid path characters.", nameof(value));
        return trimmed;
    }
}
