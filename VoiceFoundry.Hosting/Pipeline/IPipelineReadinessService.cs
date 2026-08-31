namespace VoiceFoundry.Hosting.Pipeline;

public interface IPipelineReadinessService
{
    Task<PipelineReadinessReport> GetAsync(CancellationToken cancellationToken = default);
}
