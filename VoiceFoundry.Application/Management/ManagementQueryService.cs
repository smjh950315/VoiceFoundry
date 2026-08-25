using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Composes catalog reads without exposing storage details to the Web host.</summary>
public sealed class ManagementQueryService : IManagementQueryService
{
    private readonly ISourceCatalog _sourceCatalog;
    private readonly IDatasetCatalog _datasetCatalog;
    private readonly IPipelineJobCatalog _pipelineJobCatalog;

    public ManagementQueryService(
        ISourceCatalog sourceCatalog,
        IDatasetCatalog datasetCatalog,
        IPipelineJobCatalog pipelineJobCatalog)
    {
        _sourceCatalog = sourceCatalog;
        _datasetCatalog = datasetCatalog;
        _pipelineJobCatalog = pipelineJobCatalog;
    }

    public async Task<ManagementOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var sourcesTask = _sourceCatalog.ListAsync(cancellationToken);
        var datasetsTask = _datasetCatalog.ListAsync(cancellationToken);
        await Task.WhenAll(sourcesTask, datasetsTask).ConfigureAwait(false);

        return new ManagementOverview
        {
            Sources = await sourcesTask.ConfigureAwait(false),
            Datasets = await datasetsTask.ConfigureAwait(false),
            GeneratedAt = DateTimeOffset.UtcNow,
        };
    }

    public Task<IReadOnlyList<SourceMedia>> ListSourcesAsync(CancellationToken cancellationToken = default) =>
        _sourceCatalog.ListAsync(cancellationToken);

    public Task<SourceMedia?> GetSourceAsync(string sourceId, CancellationToken cancellationToken = default) =>
        _sourceCatalog.GetAsync(sourceId, cancellationToken);

    public Task<IReadOnlyList<ExportedDataset>> ListDatasetsAsync(CancellationToken cancellationToken = default) =>
        _datasetCatalog.ListAsync(cancellationToken);

    public Task<IReadOnlyList<PipelineJobRecord>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        _pipelineJobCatalog.ListAsync(cancellationToken);

    public Task<PipelineJobRecord?> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
        _pipelineJobCatalog.GetAsync(jobId, cancellationToken);
}
