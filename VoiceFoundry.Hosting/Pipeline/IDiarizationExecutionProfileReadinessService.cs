using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

public sealed record DiarizationExecutionProfileReadiness
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public bool IsDefault { get; init; }
    public bool Ready { get; init; }
    public required string Message { get; init; }
    public IReadOnlyList<StageExecutionProvider> ExecutionProviders { get; init; } = Array.Empty<StageExecutionProvider>();
    public DateTimeOffset CheckedAt { get; init; }
}

/// <summary>Preflights the exact M4 sessions represented by a job snapshot.</summary>
public interface IDiarizationExecutionProfileReadinessService
{
    Task<DiarizationExecutionProfileReadiness> CheckAsync(
        PipelineJobDiarizationConfiguration configuration,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiarizationExecutionProfileReadiness>> CheckAllAsync(
        CancellationToken cancellationToken = default);
}

internal sealed class DeploymentDiarizationExecutionProfileReadinessService : IDiarizationExecutionProfileReadinessService
{
    private readonly VoiceFoundryPipelineOptions _options;
    private readonly DiarizationExecutionProfileCatalog _profiles;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly IReadOnlyList<IPipelineStageReadinessProbe> _probes;

    public DeploymentDiarizationExecutionProfileReadinessService(
        VoiceFoundryPipelineOptions options,
        DiarizationExecutionProfileCatalog profiles,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        IEnumerable<IPipelineStageReadinessProbe> probes)
    {
        _options = options;
        _profiles = profiles;
        _configurationFactory = configurationFactory;
        _probes = probes.Where(probe => probe.Stage == PipelineStage.Diarize).ToArray();
    }

    public async Task<DiarizationExecutionProfileReadiness> CheckAsync(
        PipelineJobDiarizationConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var profile = ResolveProfile(configuration.ExecutionProfileId);
        if (!string.Equals(configuration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            return Create(profile, true, "The selected diarization backend does not require ONNX sessions.", configuration.ExecutionProviders);

        if (!MatchesDeployment(configuration))
        {
            return Create(
                profile,
                false,
                "This host can preflight only its deployment M4 provider; job-scoped profile probing is not registered.",
                configuration.ExecutionProviders);
        }
        if (_probes.Count == 0)
            return Create(profile, false, "No Community-1 ONNX readiness probe is registered.", configuration.ExecutionProviders);

        var messages = new List<string>(_probes.Count);
        foreach (var probe in _probes)
        {
            var result = await probe.CheckAsync(cancellationToken).ConfigureAwait(false);
            messages.Add(result.Message);
            if (!result.Ready)
                return Create(profile, false, string.Join(" ", messages), configuration.ExecutionProviders);
        }
        return Create(profile, true, string.Join(" ", messages), configuration.ExecutionProviders);
    }

    public async Task<IReadOnlyList<DiarizationExecutionProfileReadiness>> CheckAllAsync(
        CancellationToken cancellationToken = default)
    {
        var results = new List<DiarizationExecutionProfileReadiness>(_profiles.Profiles.Count);
        foreach (var profile in _profiles.Profiles)
        {
            results.Add(await CheckAsync(
                _configurationFactory.CreateForExecutionProfile(profile.Id),
                cancellationToken).ConfigureAwait(false));
        }
        return results;
    }

    private bool MatchesDeployment(PipelineJobDiarizationConfiguration configuration)
    {
        if (!string.Equals(configuration.Backend, _options.DiarizationBackend, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(configuration.SegmentationModelPath, _options.DiarizationSegmentationModelPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(configuration.EmbeddingModelPath, _options.DiarizationEmbeddingModelPath, StringComparison.OrdinalIgnoreCase))
            return false;

        var current = new[]
        {
            ResolveProvider(OnnxSessionProfiles.DiarizationSegmentation),
            ResolveProvider(OnnxSessionProfiles.DiarizationEmbedding),
        };
        return ProvidersMatch(configuration.ExecutionProviders, current);
    }

    private StageExecutionProvider ResolveProvider(string role)
    {
        var provider = _options.OnnxSessionPolicy.Resolve(role);
        return new StageExecutionProvider { Role = role, Provider = provider.ProviderName, Device = provider.Device };
    }

    private DiarizationExecutionProfile ResolveProfile(string? id)
    {
        try { return _profiles.Resolve(id); }
        catch (ArgumentException)
        {
            return new DiarizationExecutionProfile
            {
                Id = id ?? "legacy",
                DisplayName = id ?? "Legacy deployment profile",
                IsDefault = false,
            };
        }
    }

    private static bool ProvidersMatch(
        IReadOnlyList<StageExecutionProvider> left,
        IReadOnlyList<StageExecutionProvider> right) =>
        left.Count == right.Count && left.All(expected => right.Any(actual =>
            string.Equals(actual.Role, expected.Role, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(actual.Provider, expected.Provider, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(actual.Device, expected.Device, StringComparison.OrdinalIgnoreCase)));

    private static DiarizationExecutionProfileReadiness Create(
        DiarizationExecutionProfile profile,
        bool ready,
        string message,
        IReadOnlyList<StageExecutionProvider> providers) => new()
        {
            Id = profile.Id,
            DisplayName = profile.DisplayName,
            IsDefault = profile.IsDefault,
            Ready = ready,
            Message = message,
            ExecutionProviders = providers,
            CheckedAt = DateTimeOffset.UtcNow,
        };
}
