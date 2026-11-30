using System.Security.Cryptography;
using System.Text.Json;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Validates and snapshots the M4 settings that must remain stable for a queued job.</summary>
public sealed class PipelineJobDiarizationConfigurationFactory
{
    private readonly VoiceFoundryPipelineOptions _options;
    private readonly DiarizationExecutionProfileCatalog _executionProfiles;

    public PipelineJobDiarizationConfigurationFactory(
        VoiceFoundryPipelineOptions options,
        DiarizationExecutionProfileCatalog executionProfiles)
    {
        _options = options;
        _executionProfiles = executionProfiles;
    }

    public PipelineJobDiarizationConfigurationFactory(VoiceFoundryPipelineOptions options)
        : this(
            options,
            DiarizationExecutionProfileCatalog.Create(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                options.OnnxSessionPolicy))
    {
    }

    public PipelineJobDiarizationConfiguration Create(PipelineJobDiarizationOptions? requested = null)
    {
        var threshold = requested?.EmbeddingDistanceThreshold ?? _options.DiarizationEmbeddingDistanceThreshold;
        var expected = requested is null ? _options.ExpectedSpeakerCount : requested.ExpectedSpeakerCount;
        var minimum = requested is null ? _options.MinimumSpeakerCount : requested.MinimumSpeakerCount;
        var maximum = requested is null ? _options.MaximumSpeakerCount : requested.MaximumSpeakerCount;
        Validate(threshold, expected, minimum, maximum);

        var executionProfile = _executionProfiles.Resolve(requested?.ExecutionProfileId);
        var providers = string.Equals(_options.DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase)
            ? executionProfile.ExecutionProviders
            : Array.Empty<StageExecutionProvider>();
        var value = new PipelineJobDiarizationConfiguration
        {
            Backend = _options.DiarizationBackend,
            ExecutionProfileId = string.Equals(_options.DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase)
                ? executionProfile.Id
                : null,
            SegmentationModelPath = _options.DiarizationSegmentationModelPath,
            EmbeddingModelPath = _options.DiarizationEmbeddingModelPath,
            EmbeddingDistanceThreshold = threshold,
            ExpectedSpeakerCount = expected,
            MinimumSpeakerCount = minimum,
            MaximumSpeakerCount = maximum,
            ExecutionProviders = providers,
            ConfigurationHash = string.Empty,
        };
        return value with { ConfigurationHash = Hash(value) };
    }

    public PipelineJobDiarizationConfiguration CreateForExecutionProfile(string executionProfileId) =>
        Create(new PipelineJobDiarizationOptions
        {
            ExecutionProfileId = executionProfileId,
            EmbeddingDistanceThreshold = _options.DiarizationEmbeddingDistanceThreshold,
            ExpectedSpeakerCount = _options.ExpectedSpeakerCount,
            MinimumSpeakerCount = _options.MinimumSpeakerCount,
            MaximumSpeakerCount = _options.MaximumSpeakerCount,
        });

    private static void Validate(double threshold, int? expected, int? minimum, int? maximum)
    {
        if (double.IsNaN(threshold) || double.IsInfinity(threshold) || threshold is <= 0 or >= 2)
            throw new ArgumentOutOfRangeException(nameof(threshold), "M4 embedding-distance threshold must be greater than 0 and less than 2.");
        if (expected is <= 0 || minimum is <= 0 || maximum is <= 0)
            throw new ArgumentOutOfRangeException(nameof(expected), "Speaker-count values must be positive when supplied.");
        if (minimum is { } min && maximum is { } max && min > max)
            throw new ArgumentException("Minimum speaker count cannot exceed maximum speaker count.");
        if (expected is { } exact && minimum is { } lower && exact < lower)
            throw new ArgumentException("Expected speaker count cannot be lower than minimum speaker count.");
        if (expected is { } exactMaximum && maximum is { } upper && exactMaximum > upper)
            throw new ArgumentException("Expected speaker count cannot exceed maximum speaker count.");
    }

    private static string Hash(PipelineJobDiarizationConfiguration value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value with { ConfigurationHash = string.Empty });
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
