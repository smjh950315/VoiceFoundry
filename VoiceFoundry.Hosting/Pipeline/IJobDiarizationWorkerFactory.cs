using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Creates the M4 worker whose sessions match one immutable job snapshot.</summary>
public interface IJobDiarizationWorkerFactory
{
    IDiarizationWorker Create(PipelineJobDiarizationConfiguration? configuration);
}

internal sealed class DeploymentDiarizationWorkerFactory : IJobDiarizationWorkerFactory
{
    private readonly IDiarizationWorker _worker;
    private readonly IOnnxSessionFactory _sessionFactory;
    private readonly VoiceFoundryPipelineOptions _options;

    public DeploymentDiarizationWorkerFactory(
        IDiarizationWorker worker,
        IOnnxSessionFactory sessionFactory,
        VoiceFoundryPipelineOptions options)
    {
        _worker = worker;
        _sessionFactory = sessionFactory;
        _options = options;
    }

    public IDiarizationWorker Create(PipelineJobDiarizationConfiguration? configuration)
    {
        if (configuration is null)
            return _worker;
        if (!string.Equals(configuration.Backend, _options.DiarizationBackend, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The queued diarization backend is unavailable in this host.");
        if (!string.Equals(configuration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            return _worker;

        var current = new[]
        {
            Resolve(OnnxSessionProfiles.DiarizationSegmentation),
            Resolve(OnnxSessionProfiles.DiarizationEmbedding),
        };
        if (!ProvidersMatch(configuration.ExecutionProviders, current))
        {
            throw new InvalidOperationException(
                "This host does not provide job-scoped M4 sessions, and the queued execution profile differs from its deployment provider.");
        }
        return _worker;
    }

    private StageExecutionProvider Resolve(string role)
    {
        var options = _sessionFactory.GetOptions(role);
        return new StageExecutionProvider { Role = role, Provider = options.ProviderName, Device = options.Device };
    }

    private static bool ProvidersMatch(
        IReadOnlyList<StageExecutionProvider> left,
        IReadOnlyList<StageExecutionProvider> right) =>
        left.Count == right.Count && left.All(expected => right.Any(actual =>
            string.Equals(actual.Role, expected.Role, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(actual.Provider, expected.Provider, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(actual.Device, expected.Device, StringComparison.OrdinalIgnoreCase)));
}
