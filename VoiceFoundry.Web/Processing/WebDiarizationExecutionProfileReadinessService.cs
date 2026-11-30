using VoiceFoundry.OrtAdapter;
using System.Collections.Concurrent;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;

namespace VoiceFoundry.Web.Processing;

/// <summary>Preflights and caches the exact Community-1 sessions selected by each Web M4 profile.</summary>
internal sealed class WebDiarizationExecutionProfileReadinessService : IDiarizationExecutionProfileReadinessService
{
    private readonly IOnnxSessionFactory _sessionFactory;
    private readonly DiarizationExecutionProfileCatalog _profiles;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly ConcurrentDictionary<string, CommunityOnnxReadinessProbe> _probes = new(StringComparer.Ordinal);

    public WebDiarizationExecutionProfileReadinessService(
        DiarizationExecutionProfileCatalog profiles,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        IOnnxSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory;
        _profiles = profiles;
        _configurationFactory = configurationFactory;
    }

    public async Task<DiarizationExecutionProfileReadiness> CheckAsync(
        PipelineJobDiarizationConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var profile = ResolveProfile(configuration.ExecutionProfileId);
        if (!string.Equals(configuration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            return Create(profile, true, "The selected diarization backend does not require ONNX sessions.", configuration);

        try
        {
            var probe = _probes.GetOrAdd(CreateCacheKey(configuration), _ => new CommunityOnnxReadinessProbe(
                configuration.SegmentationModelPath,
                configuration.EmbeddingModelPath,
                DiarizationSessionFactoryBuilder.Create(_sessionFactory, configuration)));
            var result = await probe.CheckAsync(cancellationToken).ConfigureAwait(false);
            return Create(profile, result.Ready, result.Message, configuration);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Create(profile, false, exception.Message, configuration);
        }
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

    private DiarizationExecutionProfile ResolveProfile(string? id)
    {
        try { return _profiles.Resolve(id); }
        catch (ArgumentException)
        {
            return new DiarizationExecutionProfile
            {
                Id = id ?? "legacy",
                DisplayName = id ?? "Legacy deployment profile",
            };
        }
    }

    private static string CreateCacheKey(PipelineJobDiarizationConfiguration configuration) => string.Join(
        "|",
        new[]
        {
            Path.GetFullPath(configuration.SegmentationModelPath ?? string.Empty),
            Path.GetFullPath(configuration.EmbeddingModelPath ?? string.Empty),
        }.Concat(configuration.ExecutionProviders
            .OrderBy(provider => provider.Role, StringComparer.OrdinalIgnoreCase)
            .Select(provider => $"{provider.Role}:{provider.Provider}:{provider.Device}")));

    private static DiarizationExecutionProfileReadiness Create(
        DiarizationExecutionProfile profile,
        bool ready,
        string message,
        PipelineJobDiarizationConfiguration configuration) => new()
        {
            Id = profile.Id,
            DisplayName = profile.DisplayName,
            IsDefault = profile.IsDefault,
            Ready = ready,
            Message = message,
            ExecutionProviders = configuration.ExecutionProviders,
            CheckedAt = DateTimeOffset.UtcNow,
        };
}
